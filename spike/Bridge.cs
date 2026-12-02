using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace XrmRun.Spike
{
    // Spec 8.1 and 8.2, transport only: a named pipe \\.\pipe\xrmrun-<alias> limited to the current Windows user, served from
    // its own threads (not WorkAsync), newline-delimited JSON, and the discovery file %LOCALAPPDATA%\XrmRun\bridges\<alias>.json.
    // The run is canned: no compile, no Dataverse. The file name of the request path picks the outcome:
    // *-fail* Failed, *-compile* CompileError, *-blocked* Blocked, *-cancel* Cancelled, *-slow* 120 s of log lines, else Success.
    public sealed class Bridge
    {
        public const string Alias = "spike";
        public static string PipeName => "xrmrun-" + Alias;
        public static string DiscoveryFile => Path.Combine(Environment.GetEnvironmentVariable("LOCALAPPDATA"), "XrmRun", "bridges", Alias + ".json");

        static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);
        readonly object _gate = new object();
        Thread _acceptor;
        volatile bool _stopping;
        PipeSecurity _security;

        public bool IsOn { get; private set; }
        public int Requests;
        public string AclSddl { get; private set; }
        public string Error { get; private set; }

        public bool Start()
        {
            lock (_gate)
            {
                if (IsOn) return true;
                try
                {
                    var me = WindowsIdentity.GetCurrent().User;
                    _security = new PipeSecurity();
                    // Only the current user (FullControl also lets the server create further instances). Network logons denied too.
                    _security.AddAccessRule(new PipeAccessRule(me, PipeAccessRights.FullControl, AccessControlType.Allow));
                    _security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
                    AclSddl = _security.GetSecurityDescriptorSddlForm(AccessControlSections.Access);
                    _stopping = false;
                    var first = NewServer(); // created now so a conflict (another instance owns the name) shows at once
                    _acceptor = new Thread(() => AcceptLoop(first)) { IsBackground = true, Name = "XrmRun bridge accept" };
                    _acceptor.Start();
                    WriteDiscovery();
                    IsOn = true;
                    Error = null;
                }
                catch (Exception ex) { Error = ex.Message; IsOn = false; }
                return IsOn;
            }
        }

        public void Stop()
        {
            lock (_gate)
            {
                if (!IsOn) return;
                _stopping = true;
                IsOn = false;
                try { File.Delete(DiscoveryFile); } catch { }
                try { using (var c = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut)) c.Connect(500); } catch { } // wakes the accept loop
            }
        }

        NamedPipeServerStream NewServer() =>
            new NamedPipeServerStream(PipeName, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte, PipeOptions.None, 4096, 4096, _security);

        void WriteDiscovery()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(DiscoveryFile));
            var json = new JavaScriptSerializer().Serialize(new Dictionary<string, object>
            {
                { "alias", Alias }, { "pipe", @"\\.\pipe\" + PipeName }, { "connectionName", "(spike, no connection)" }, { "url", "" }, { "tag", "Dev" },
                { "pid", System.Diagnostics.Process.GetCurrentProcess().Id }, { "startedUtc", DateTime.UtcNow.ToString("o") }
            });
            File.WriteAllText(DiscoveryFile, json, Utf8);
        }

        void AcceptLoop(NamedPipeServerStream server)
        {
            while (!_stopping)
            {
                try
                {
                    server.WaitForConnection();
                    if (_stopping) { server.Dispose(); break; }
                    var client = server;
                    server = NewServer(); // next instance first, so a second CLI call never finds the pipe missing
                    new Thread(() => Serve(client)) { IsBackground = true, Name = "XrmRun bridge client" }.Start();
                }
                catch (Exception ex)
                {
                    Error = ex.Message;
                    try { server.Dispose(); } catch { }
                    if (_stopping) break;
                    Thread.Sleep(200);
                    try { server = NewServer(); } catch { break; }
                }
            }
            try { server.Dispose(); } catch { }
        }

        void Serve(NamedPipeServerStream pipe)
        {
            using (pipe)
            {
                try
                {
                    var reader = new StreamReader(pipe, Utf8);
                    var writer = new StreamWriter(pipe, Utf8) { AutoFlush = true, NewLine = "\n" };
                    var line = reader.ReadLine();
                    if (line == null) return; // a probe that sent nothing (ACL read-back)
                    Interlocked.Increment(ref Requests);
                    var js = new JavaScriptSerializer();
                    Dictionary<string, object> req;
                    try { req = js.Deserialize<Dictionary<string, object>>(line); }
                    catch { Send(writer, js, new Dictionary<string, object> { { "type", "result" }, { "result", Result("Failed", "bad request") } }); return; }
                    var cmd = Convert.ToString(req.ContainsKey("cmd") ? req["cmd"] : null);
                    var path = Convert.ToString(req.ContainsKey("path") ? req["path"] : null) ?? "";
                    var name = Path.GetFileName(path).ToLowerInvariant();
                    if (cmd == "validate")
                    {
                        Send(writer, js, new Dictionary<string, object> { { "type", "result" }, { "result", Result("Valid", "canned validate of " + name) } });
                        return;
                    }
                    if (cmd != "run")
                    {
                        Send(writer, js, new Dictionary<string, object> { { "type", "result" }, { "result", Result("Failed", "unknown cmd " + cmd) } });
                        return;
                    }
                    var count = name.Contains("-slow") ? 120 : 5;
                    for (var i = 1; i <= count; i++)
                    {
                        if (i == 3 && count == 5) Send(writer, js, new Dictionary<string, object> { { "type", "waiting" }, { "reason", "approval" } });
                        Send(writer, js, new Dictionary<string, object> { { "type", "log" }, { "line", "[canned " + i + "/" + count + "] " + name + " at " + DateTime.UtcNow.ToString("HH:mm:ss.fff") } });
                        Thread.Sleep(1000);
                    }
                    var status = name.Contains("-fail") ? "Failed" : name.Contains("-compile") ? "CompileError" : name.Contains("-blocked") ? "Blocked" : name.Contains("-cancel") ? "Cancelled" : "Success";
                    Send(writer, js, new Dictionary<string, object> { { "type", "result" }, { "result", Result(status, "canned run of " + name) } });
                }
                catch (IOException) { } // the client went away
            }
        }

        static Dictionary<string, object> Result(string status, string message) =>
            new Dictionary<string, object> { { "status", status }, { "message", message }, { "canned", true }, { "endedUtc", DateTime.UtcNow.ToString("o") } };

        static void Send(StreamWriter w, JavaScriptSerializer js, Dictionary<string, object> msg) => w.WriteLine(js.Serialize(msg));
    }
}
