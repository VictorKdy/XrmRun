using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using XrmRun.Core;

namespace XrmRun.Host
{
    /// <summary>
    /// Serves one request on the handler's thread: stream log and waiting lines through the channel, then return the run.json the
    /// result line carries.
    /// </summary>
    public delegate string BridgeHandler(BridgeRequest request, BridgeChannel channel);

    /// <summary>The lines a handler streams to its client as they happen (spec 8.2). A client that left makes them do nothing.</summary>
    public sealed class BridgeChannel
    {
        readonly Action<string> _send;

        internal BridgeChannel(Action<string> send, CancellationToken clientGone)
        {
            _send = send;
            ClientGone = clientGone;
        }

        /// <summary>
        /// Cancelled once the client closed its end of the pipe (it gave up, timed out or was killed): a run it asked for stops at its
        /// next safe point (spec 8.2). The pipe instance is already closed then, so lines sent after it go nowhere.
        /// </summary>
        public CancellationToken ClientGone { get; }

        public void Log(string line) => _send(BridgeResponse.LogLine(line));

        public void Waiting(BridgeWait reason) => _send(BridgeResponse.WaitingLine(reason));
    }

    /// <summary>
    /// The bridge of one alias (spec 8.1, ADR-0003): the named pipe <c>\\.\pipe\xrmrun-&lt;alias&gt;</c>, open to the current Windows
    /// user only (network logons denied), its discovery file, and a per-session lock so a second bridge on the same alias, in this
    /// XrmToolBox or another, reports the conflict instead of starting. It runs on its own threads: one accepts connections, one
    /// per client reads its request line, calls the handler and writes the lines back, while a task per client notices it leave
    /// (<see cref="BridgeChannel.ClientGone"/>). One request per connection. Started once, stopped once: a new start takes a new
    /// instance.
    /// </summary>
    public sealed class BridgeServer : IDisposable
    {
        /// <summary><c>%LOCALAPPDATA%\XrmRun\bridges</c>, where clients look for bridges.</summary>
        public static string DefaultDiscoveryFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "XrmRun", "bridges");

        /// <summary>How long a client that connected may take to send its request line before the bridge closes the connection.</summary>
        static readonly TimeSpan RequestWait = TimeSpan.FromSeconds(30);
        static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);

        readonly string _alias, _connectionName, _url, _discoveryFolder;
        readonly EnvironmentTag _tag;
        readonly Func<string> _repoRoot;
        readonly BridgeHandler _handler;
        readonly object _gate = new object();
        PipeSecurity _security;
        Mutex _aliasLock;
        NamedPipeServerStream _listening;
        Thread _acceptor;
        bool _started, _stopped;
        int _requests;

        /// <param name="tag">The tag runs follow on the connection, for the discovery file.</param>
        /// <param name="discoveryFolder">Where the discovery file goes: <see cref="DefaultDiscoveryFolder"/>, or a test's own folder.</param>
        /// <param name="repoRoot">The repo folder a request's path must be inside, read at each request; null or empty when none is set.</param>
        /// <param name="handler">Called on the client's thread for each request XrmRun takes.</param>
        public BridgeServer(string alias, string connectionName, string url, EnvironmentTag tag, string discoveryFolder, Func<string> repoRoot, BridgeHandler handler)
        {
            _alias = alias?.Trim();
            _connectionName = connectionName;
            _url = url;
            _tag = tag;
            _discoveryFolder = discoveryFolder;
            _repoRoot = repoRoot;
            _handler = handler;
        }

        public string Alias => _alias;

        /// <summary>The pipe, as clients open it: <c>\\.\pipe\xrmrun-&lt;alias&gt;</c>.</summary>
        public string PipePath => BridgeAlias.PipePath(_alias);

        /// <summary>The request lines read so far (a connection that sent nothing doesn't count).</summary>
        public int Requests => Volatile.Read(ref _requests);

        string DiscoveryFile => Path.Combine(_discoveryFolder, BridgeDiscovery.FileName(_alias));

        /// <summary>Opens the pipe and writes the discovery file.</summary>
        /// <returns>Why the bridge did not start (an alias that can't name it, another bridge on the alias, a pipe error); null once it serves.</returns>
        public string Start()
        {
            lock (_gate)
            {
                if (_started) throw new InvalidOperationException("A bridge starts once; make a new one.");
                _started = true;
                var unusable = BridgeAlias.Check(_alias);
                if (unusable != null) { _stopped = true; return unusable; }
                _aliasLock = new Mutex(false, BridgeAlias.LockName(_alias), out var mine);
                if (!mine)
                {
                    Release();
                    return Conflict();
                }
                try
                {
                    var me = WindowsIdentity.GetCurrent().User;
                    _security = new PipeSecurity();
                    // FullControl also lets this process create the next instances; .NET Framework can't refuse remote clients, so the Deny stands in.
                    _security.AddAccessRule(new PipeAccessRule(me, PipeAccessRights.FullControl, AccessControlType.Allow));
                    _security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
                    _listening = NewInstance();
                    WriteDiscovery();
                }
                catch (Exception failed) // whatever kept the pipe or the file from being made, no bridge is left half started
                {
                    try { _listening?.Dispose(); } catch (Exception) { }
                    Release();
                    return "The bridge could not open its pipe " + PipePath + ": " + failed.Message;
                }
                _acceptor = new Thread(AcceptLoop) { IsBackground = true, Name = "XrmRun bridge " + _alias };
                _acceptor.Start();
                return null;
            }
        }

        // Spec 8.1: the second bridge on an alias names the first, from its discovery file when there is one.
        string Conflict()
        {
            BridgeDiscovery other = null;
            try { if (File.Exists(DiscoveryFile)) other = BridgeDiscovery.Parse(File.ReadAllText(DiscoveryFile, Utf8)); }
            catch (Exception failed) when (failed is IOException || failed is UnauthorizedAccessException) { }
            var alias = other?.Alias ?? _alias;
            if (other == null) return "Another XrmToolBox already serves the alias \"" + alias + "\". Close the bridge there, or give this connection another alias.";
            if (other.Pid == Process.GetCurrentProcess().Id) return "Another XrmRun tab in this XrmToolBox already serves the alias \"" + alias + "\".";
            return "XrmToolBox (process " + other.Pid + ") already serves the alias \"" + alias + "\". Close the bridge there, or give this connection another alias.";
        }

        /// <summary>
        /// Closes the pipe to new connections, deletes the discovery file and frees the alias. A request already being served goes on
        /// to its result; one that arrives on a connection opened before is refused. New requests are refused at once; the rest
        /// (it waits on the pipe, up to about 2.5 s at worst) runs off the calling thread, so the UI thread never waits on it.
        /// </summary>
        /// <returns>Done once the alias is free for another bridge.</returns>
        public System.Threading.Tasks.Task StopAsync()
        {
            Thread acceptor;
            lock (_gate)
            {
                if (_stopped || !_started) { _stopped = true; return System.Threading.Tasks.Task.CompletedTask; }
                _stopped = true;
                acceptor = _acceptor;
            }
            return System.Threading.Tasks.Task.Run(() => Close(acceptor));
        }

        /// <summary><see cref="StopAsync"/>, waiting until the alias is free.</summary>
        public void Stop() => StopAsync().Wait();

        void Close(Thread acceptor)
        {
            // An empty connection of its own wakes the accept loop, so an instance a client has just connected to is always served.
            if (acceptor != null && acceptor.IsAlive)
            {
                try { using (var wake = new NamedPipeClientStream(".", BridgeAlias.PipeName(_alias), PipeDirection.InOut)) wake.Connect(500); }
                catch (Exception failed) when (failed is TimeoutException || failed is IOException || failed is UnauthorizedAccessException) { }
            }
            acceptor?.Join(TimeSpan.FromSeconds(2));
            lock (_gate)
            {
                try { _listening?.Dispose(); } catch (Exception) { }
                _listening = null;
            }
            try { File.Delete(DiscoveryFile); }
            catch (Exception failed) when (failed is IOException || failed is UnauthorizedAccessException) { }
            lock (_gate) Release();
        }

        public void Dispose() => Stop();

        void Release()
        {
            _aliasLock?.Dispose();
            _aliasLock = null;
        }

        NamedPipeServerStream NewInstance() =>
            new NamedPipeServerStream(BridgeAlias.PipeName(_alias), PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous, 4096, 4096, _security);

        // Written whole under a temporary name first, so a client never reads half a file.
        void WriteDiscovery()
        {
            Directory.CreateDirectory(_discoveryFolder);
            var json = new BridgeDiscovery(_alias, _connectionName, _url, _tag, Process.GetCurrentProcess().Id, DateTime.UtcNow).ToJson();
            var temporary = DiscoveryFile + ".tmp";
            File.WriteAllText(temporary, json, Utf8);
            if (File.Exists(DiscoveryFile)) File.Delete(DiscoveryFile); // a file left by an XrmToolBox that was killed
            File.Move(temporary, DiscoveryFile);
        }

        // Nothing may escape a thread of its own: an exception there would end XrmToolBox.
        void AcceptLoop()
        {
            try { Accept(); }
            catch (Exception) { } // the pipe can take no more connections; the toolbar still shows the bridge until it is turned off
        }

        void Accept()
        {
            while (true)
            {
                NamedPipeServerStream server;
                lock (_gate) server = _listening;
                if (server == null) return;
                try { server.WaitForConnection(); }
                catch (Exception failed) when (failed is IOException || failed is ObjectDisposedException || failed is InvalidOperationException)
                {
                    // A client that left at once: wait for the next one.
                    try { server.Dispose(); } catch (Exception) { }
                    lock (_gate) _listening = null;
                    if (!Renew()) return;
                    continue;
                }
                lock (_gate) _listening = null;
                // Served on its own thread even once stopped: a request that comes after the switch went off gets its refusal.
                new Thread(() => Serve(server)) { IsBackground = true, Name = "XrmRun bridge " + _alias + " client" }.Start();
                if (!Renew()) return;
            }
        }

        // A new listening instance, so the next client never finds the pipe missing; false once the bridge is stopped or the pipe can't take one.
        bool Renew()
        {
            lock (_gate)
            {
                if (_stopped) return false;
                for (var attempt = 0; attempt < 5; attempt++)
                {
                    try { _listening = NewInstance(); return true; }
                    catch (Exception failed) when (failed is IOException || failed is UnauthorizedAccessException) { Thread.Sleep(100); }
                }
                return false;
            }
        }

        void Serve(NamedPipeServerStream pipe)
        {
            var client = new ClientWatch(pipe);
            using (pipe)
            {
                try
                {
                    var reader = new StreamReader(pipe, Utf8);
                    var writer = new StreamWriter(pipe, Utf8) { AutoFlush = true, NewLine = "\n" };
                    var read = reader.ReadLineAsync();
                    if (!read.Wait(RequestWait)) return;
                    var line = read.Result;
                    if (line == null) return; // a probe that sent nothing, such as an ACL read-back
                    Interlocked.Increment(ref _requests);
                    client.Watch(reader);
                    var answer = Answer(line, writer, client.Gone);
                    lock (writer) writer.WriteLine(answer);
                }
                catch (Exception) { } // the client left, or the pipe broke: nothing to answer, and nothing may escape this thread
                finally { client.Served(); }
            }
        }

        // Spec 8.2: the client sends one line, then only reads. Reading on tells when it closes its end (it gave up, timed out or was
        // killed): the request's Gone token is cancelled and its pipe instance closed at once, whatever the handler is doing.
        sealed class ClientWatch
        {
            readonly NamedPipeServerStream _pipe;
            readonly CancellationTokenSource _gone = new CancellationTokenSource();
            readonly object _gate = new object();
            bool _served;

            public ClientWatch(NamedPipeServerStream pipe) => _pipe = pipe;

            public CancellationToken Gone => _gone.Token;

            public void Watch(StreamReader reader) => System.Threading.Tasks.Task.Run(async () =>
            {
                try { while (await reader.ReadLineAsync().ConfigureAwait(false) != null) { } } // further lines are ignored
                catch (Exception) { } // a broken pipe is a client that left too
                lock (_gate)
                {
                    // Once the result is written the bridge closes the pipe itself, which ends this read too: nothing to cancel.
                    if (_served) return;
                    try { _gone.Cancel(); } catch (Exception) { } // a handler's callback must not end this watch
                }
                try { _pipe.Dispose(); } catch (Exception) { }
            });

            public void Served()
            {
                lock (_gate) _served = true;
            }
        }

        string Answer(string line, StreamWriter writer, CancellationToken clientGone)
        {
            lock (_gate)
                if (_stopped) return BridgeResponse.RefusedLine(_alias, null, Stopped(_alias));
            BridgeRequest request;
            try
            {
                if (!BridgeRequest.TryParse(line, _repoRoot(), out request, out var refusal)) return BridgeResponse.RefusedLine(_alias, null, refusal);
            }
            catch (Exception failed) { return Unexpected(null, failed); }
            var channel = new BridgeChannel(text =>
            {
                // A run writes from its own thread and its script's: one line at a time.
                try { lock (writer) writer.WriteLine(text); }
                catch (Exception failed) when (failed is IOException || failed is ObjectDisposedException || failed is InvalidOperationException) { } // the client left; the handler goes on
            }, clientGone);
            try { return BridgeResponse.ResultLine(_handler(request, channel)); }
            catch (Exception failed) { return Unexpected(request.Path, failed); }
        }

        string Unexpected(string path, Exception failed) =>
            BridgeResponse.RefusedLine(_alias, path, "XrmRun hit an unexpected error: " + failed.GetType().Name + ": " + failed.Message);

        /// <summary>What a request gets once the bridge stopped: its switch went off, or its alias, tag or connection changed.</summary>
        public static string Stopped(string alias) =>
            "The bridge for \"" + alias + "\" stopped in XrmRun (its switch, alias or connection changed). Check the Policy tab, then retry.";
    }
}
