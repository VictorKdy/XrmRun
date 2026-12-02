using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using XrmRun.Core;
using Xunit;

namespace XrmRun.Host.Tests
{
    // Spec 8.1, 8.2, ADR-0003: one named pipe per alias, user-only ACL, discovery file, one bridge per alias, newline-delimited JSON.
    // Each test uses its own alias, so no test ever meets another's pipe.
    public class BridgeServerTests : IDisposable
    {
        readonly string _folder = Path.Combine(Path.GetTempPath(), "XrmRunTests", Guid.NewGuid().ToString("N"));
        readonly string _repo;
        readonly string _alias = "test-" + Guid.NewGuid().ToString("N").Substring(0, 12);
        readonly List<BridgeServer> _servers = new List<BridgeServer>();
        static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);

        public BridgeServerTests()
        {
            _repo = Path.Combine(_folder, "repo");
            Directory.CreateDirectory(_repo);
        }

        public void Dispose()
        {
            foreach (var server in _servers) server.Stop();
            Directory.Delete(_folder, true);
        }

        string Discovery => Path.Combine(_folder, "bridges");
        string Script => Path.Combine(_repo, "Hello.cs");

        BridgeServer Server(BridgeHandler handler = null, string alias = null)
        {
            var server = new BridgeServer(alias ?? _alias, "Contoso Dev", "https://dev.crm4.dynamics.com.example/", EnvironmentTag.Dev, Discovery, () => _repo,
                handler ?? ((request, channel) => "{\"v\":1,\"status\":\"Success\",\"errors\":[]}"));
            _servers.Add(server);
            return server;
        }

        BridgeServer Started(BridgeHandler handler = null)
        {
            var server = Server(handler);
            Assert.Null(server.Start());
            return server;
        }

        static readonly int Deadline = TestTiming.Deadline;

        NamedPipeClientStream Connect(string alias = null)
        {
            var client = new NamedPipeClientStream(".", BridgeAlias.PipeName(alias ?? _alias), PipeDirection.InOut);
            client.Connect(Deadline);
            return client;
        }

        static void Send(Stream pipe, string line)
        {
            var bytes = Utf8.GetBytes(line + "\n");
            pipe.Write(bytes, 0, bytes.Length);
            pipe.Flush();
        }

        // Every line the bridge sends until it closes the connection.
        static List<string> ReadAll(Stream pipe)
        {
            var lines = new List<string>();
            var reader = new StreamReader(pipe, Utf8);
            var read = TestThread.Start(() => { string line; while ((line = reader.ReadLine()) != null) lines.Add(line); });
            Assert.True(read.Ended(Deadline), "The bridge did not close the connection.");
            return lines;
        }

        List<string> Ask(string line, string alias = null)
        {
            using (var client = Connect(alias))
            {
                Send(client, line);
                return ReadAll(client);
            }
        }

        string RunLine => new BridgeRequest(BridgeCommand.Run, Script, null, true).ToLine();

        [Fact]
        public void A_request_gets_the_handler_s_lines_as_they_come_then_its_result_last()
        {
            BridgeRequest seen = null;
            Started((request, channel) =>
            {
                seen = request;
                channel.Log("Step 1 · Load");
                channel.Waiting(BridgeWait.Approval);
                channel.Log("Step 1 done");
                return "{\"v\":1,\"status\":\"Success\",\"errors\":[]}";
            });

            var lines = Ask(new BridgeRequest(BridgeCommand.Run, Script, 2, false).ToLine());

            Assert.Equal(new[]
            {
                "{\"type\":\"log\",\"line\":\"Step 1 · Load\"}",
                "{\"type\":\"waiting\",\"reason\":\"approval\"}",
                "{\"type\":\"log\",\"line\":\"Step 1 done\"}",
                "{\"type\":\"result\",\"result\":{\"v\":1,\"status\":\"Success\",\"errors\":[]}}"
            }, lines);
            Assert.Equal(BridgeCommand.Run, seen.Command);
            Assert.Equal(Script, seen.Path);
            Assert.Equal(2, seen.Step);
        }

        [Fact]
        public void Start_writes_the_discovery_file_of_the_alias()
        {
            var before = DateTime.UtcNow.AddSeconds(-1);
            Started();

            var file = BridgeDiscovery.Parse(File.ReadAllText(Path.Combine(Discovery, _alias + ".json")));

            Assert.Equal(_alias, file.Alias);
            Assert.Equal(@"\\.\pipe\xrmrun-" + _alias, file.Pipe);
            Assert.Equal("Contoso Dev", file.ConnectionName);
            Assert.Equal("https://dev.crm4.dynamics.com.example/", file.Url);
            Assert.Equal("Dev", file.Tag);
            Assert.Equal(System.Diagnostics.Process.GetCurrentProcess().Id, file.Pid);
            Assert.InRange(file.StartedUtc, before, DateTime.UtcNow.AddSeconds(1));
        }

        [Fact]
        public void Stop_closes_the_pipe_and_deletes_the_discovery_file()
        {
            var server = Started();

            server.Stop();

            Assert.False(File.Exists(Path.Combine(Discovery, _alias + ".json")));
            using (var client = new NamedPipeClientStream(".", BridgeAlias.PipeName(_alias), PipeDirection.InOut))
                Assert.Throws<TimeoutException>(() => client.Connect(300));
        }

        [Fact]
        public void The_pipe_lets_only_the_current_user_in_and_denies_network_logons()
        {
            Started();
            var rights = PipeAccessRights.ReadData | PipeAccessRights.WriteData | PipeAccessRights.ReadPermissions;

            using (var client = new NamedPipeClientStream(".", BridgeAlias.PipeName(_alias), rights, PipeOptions.None, TokenImpersonationLevel.Impersonation, HandleInheritability.None))
            {
                client.Connect(2000);
                var rules = client.GetAccessControl().GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<PipeAccessRule>().ToList();

                var allow = rules.Where(r => r.AccessControlType == AccessControlType.Allow).ToList();
                Assert.Single(allow);
                Assert.Equal(WindowsIdentity.GetCurrent().User, allow[0].IdentityReference);
                Assert.Contains(rules, r => r.AccessControlType == AccessControlType.Deny && r.IdentityReference.Value == "S-1-5-2");
            }
        }

        [Fact]
        public void A_second_bridge_on_the_same_alias_reports_the_conflict_and_the_first_keeps_serving()
        {
            Started();
            var discovery = File.ReadAllText(Path.Combine(Discovery, _alias + ".json"));

            var problem = Server(alias: _alias.ToUpperInvariant()).Start();

            Assert.Equal("Another XrmRun tab in this XrmToolBox already serves the alias \"" + _alias + "\".", problem);
            Assert.Equal(discovery, File.ReadAllText(Path.Combine(Discovery, _alias + ".json")));
            Assert.EndsWith("\"status\":\"Success\",\"errors\":[]}}", Ask(RunLine).Last());
        }

        [Fact]
        public void A_conflict_names_the_other_XrmToolBox_from_its_discovery_file()
        {
            Started();
            // The discovery file as another process would have written it.
            File.WriteAllText(Path.Combine(Discovery, _alias + ".json"), new BridgeDiscovery(_alias, "Contoso Dev", null, EnvironmentTag.Dev, 4242, DateTime.UtcNow).ToJson());

            Assert.Equal("XrmToolBox (process 4242) already serves the alias \"" + _alias + "\". Close the bridge there, or give this connection another alias.", Server().Start());
        }

        [Fact]
        public async Task A_stop_off_the_calling_thread_frees_the_alias_once_done()
        {
            var stopping = Started().StopAsync();

            await stopping;

            Assert.False(File.Exists(Path.Combine(Discovery, _alias + ".json")));
            Assert.Null(Server().Start());
        }

        [Fact]
        public void Once_the_first_bridge_stops_another_one_can_serve_the_alias()
        {
            Started().Stop();

            Assert.Null(Server().Start());
            Assert.EndsWith("\"status\":\"Success\",\"errors\":[]}}", Ask(RunLine).Last());
        }

        [Fact]
        public void Two_aliases_get_two_pipes_at_once()
        {
            var other = _alias + "-b";
            Started((r, c) => "{\"status\":\"Success\",\"from\":\"a\"}");
            Assert.Null(Server((r, c) => "{\"status\":\"Success\",\"from\":\"b\"}", other).Start());

            Assert.Contains("\"from\":\"a\"", Ask(RunLine).Last());
            Assert.Contains("\"from\":\"b\"", Ask(RunLine, other).Last());
        }

        [Fact]
        public void An_alias_that_cannot_name_a_pipe_starts_nothing()
        {
            var server = Server(alias: "my env");

            Assert.Equal(BridgeAlias.Check("my env"), server.Start());
            Assert.False(Directory.Exists(Discovery) && Directory.GetFiles(Discovery).Length > 0);
        }

        [Fact]
        public void A_malformed_line_gets_a_Failed_result_and_the_bridge_keeps_serving()
        {
            var called = false;
            Started((r, c) => { called = true; return "{\"status\":\"Success\"}"; });

            var reply = BridgeResponse.Parse(Ask("run Hello.cs").Single());

            Assert.Equal("result", reply.Type);
            Assert.Equal("Failed", reply.Status);
            Assert.StartsWith("The request isn't valid JSON for protocol v1", reply.Error);
            Assert.False(called);
            Assert.Equal("Success", BridgeResponse.Parse(Ask(RunLine).Last()).Status);
        }

        [Fact]
        public void A_path_outside_the_repo_folder_never_reaches_the_handler()
        {
            var called = false;
            Started((r, c) => { called = true; return "{}"; });
            var outside = Path.Combine(_folder, "elsewhere.cs");

            var reply = BridgeResponse.Parse(Ask(new BridgeRequest(BridgeCommand.Run, outside, null, false).ToLine()).Single());

            Assert.Equal("Failed", reply.Status);
            Assert.Equal("The path " + outside + " is outside the repo folder " + _repo + ". XrmRun runs only scripts inside it.", reply.Error);
            Assert.False(called);
        }

        [Fact]
        public void A_request_that_arrives_after_the_bridge_was_turned_off_is_refused()
        {
            var called = false;
            var server = Started((r, c) => { called = true; return "{}"; });
            using (var client = Connect())
            {
                server.Stop();
                Send(client, RunLine);

                var reply = BridgeResponse.Parse(ReadAll(client).Single());

                Assert.Equal("Failed", reply.Status);
                Assert.Equal("The bridge for \"" + _alias + "\" stopped in XrmRun (its switch, alias or connection changed). Check the Policy tab, then retry.", reply.Error);
            }
            Assert.False(called);
        }

        [Fact]
        public void Turning_the_bridge_off_cancels_nothing_running()
        {
            using (var inHandler = new ManualResetEventSlim())
            using (var release = new ManualResetEventSlim())
            {
                var server = Started((r, c) => { inHandler.Set(); release.Wait(Deadline); c.Log("still going"); return "{\"status\":\"Success\"}"; });
                using (var client = Connect())
                {
                    Send(client, RunLine);
                    Assert.True(inHandler.Wait(Deadline));
                    server.Stop();
                    release.Set();

                    var lines = ReadAll(client);

                    Assert.Equal("still going", BridgeResponse.Parse(lines[0]).Line);
                    Assert.Equal("Success", BridgeResponse.Parse(lines[1]).Status);
                }
            }
        }

        [Fact]
        public void A_handler_that_throws_gets_a_Failed_result_and_the_bridge_keeps_serving()
        {
            var calls = 0;
            Started((r, c) => { if (++calls == 1) throw new InvalidOperationException("Boom"); return "{\"status\":\"Success\"}"; });

            var reply = BridgeResponse.Parse(Ask(RunLine).Single());

            Assert.Equal("Failed", reply.Status);
            Assert.Equal("XrmRun hit an unexpected error: InvalidOperationException: Boom", reply.Error);
            Assert.Equal("Success", BridgeResponse.Parse(Ask(RunLine).Last()).Status);
        }

        [Fact]
        public void A_client_that_leaves_without_a_request_leaves_the_bridge_serving()
        {
            var server = Started();
            Connect().Dispose();

            Assert.Equal("Success", BridgeResponse.Parse(Ask(RunLine).Last()).Status);
            Assert.Equal(1, server.Requests);
        }

        [Fact]
        public void A_client_that_leaves_in_the_middle_of_a_stream_leaves_the_bridge_serving()
        {
            using (var gone = new ManualResetEventSlim())
            {
                var first = true;
                Started((r, c) =>
                {
                    if (!first) return "{\"status\":\"Success\"}";
                    first = false;
                    gone.Wait(Deadline);
                    for (var i = 0; i < 50; i++) c.Log("line " + i); // writes to a closed pipe
                    return "{\"status\":\"Success\"}";
                });
                using (var client = Connect()) Send(client, RunLine);
                gone.Set();

                Assert.Equal("Success", BridgeResponse.Parse(Ask(RunLine).Last()).Status);
            }
        }

        bool PipeListed() => Directory.GetFiles(@"\\.\pipe\").Any(p => p.EndsWith(@"\" + BridgeAlias.PipeName(_alias), StringComparison.OrdinalIgnoreCase));

        // Spec 8.2: a client that closes its end mid-request cancels the request's ClientGone, and its pipe instance closes at once,
        // while the handler still runs (a run then stops at its next safe point).
        [Fact]
        public void A_client_that_leaves_mid_request_cancels_ClientGone_and_frees_its_pipe_instance()
        {
            using (var inHandler = new ManualResetEventSlim())
            using (var release = new ManualResetEventSlim())
            using (var sawGone = new ManualResetEventSlim())
            {
                var server = Started((r, c) =>
                {
                    inHandler.Set();
                    if (c.ClientGone.WaitHandle.WaitOne(Deadline)) sawGone.Set();
                    release.Wait(2 * Deadline);
                    c.Log("to nobody");
                    return "{\"status\":\"Cancelled\"}";
                });
                using (var client = Connect())
                {
                    Send(client, RunLine);
                    Assert.True(inHandler.Wait(Deadline));
                }
                try
                {
                    Assert.True(sawGone.Wait(Deadline), "The handler did not see the client leave.");

                    // With the handler still running, stopping the bridge leaves no pipe instance behind. Polled: the bridge closes
                    // the request's instance just after cancelling ClientGone, and the empty connection Stop makes to wake its
                    // accept loop is closed on that connection's own thread.
                    server.Stop();
                    Assert.True(TestTiming.Eventually(() => !PipeListed()), "The pipe of the request whose client left is still open.");
                }
                finally { release.Set(); }
            }
        }

        [Fact]
        public void A_client_that_waits_for_its_result_never_cancels_ClientGone()
        {
            var cancelled = true;
            Started((r, c) =>
            {
                cancelled = c.ClientGone.WaitHandle.WaitOne(500);
                return "{\"status\":\"Success\"}";
            });

            Assert.Equal("Success", BridgeResponse.Parse(Ask(RunLine).Last()).Status);
            Assert.False(cancelled);
        }

        [Fact]
        public async Task Several_clients_are_served_at_once()
        {
            using (var both = new CountdownEvent(2))
            {
                // Each handler waits for the other: one client at a time would never get an answer.
                Started((r, c) => { both.Signal(); return both.Wait(Deadline) ?"{\"status\":\"Success\"}" : "{\"status\":\"Failed\"}"; });

                var replies = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => Task.Run(() => Ask(RunLine).Last())));

                Assert.All(replies, line => Assert.Equal("Success", BridgeResponse.Parse(line).Status));
            }
        }

        // Spec 6.1, 7.6: a bridge validate reads the file from disk and answers Valid, CompileError or Blocked (layer Guard).
        BridgeServer ValidatingBridge()
        {
            var policy = LayerAPolicy.Defaults(EnvironmentTag.Dev);
            policy.TagConfirmed = true;
            return Started((request, channel) =>
                ScriptHost.ValidateFile(request.Path, _alias, "Contoso Dev", policy, _repo, channel.Log));
        }

        string ValidateLine => new BridgeRequest(BridgeCommand.Validate, Script, null, false).ToLine();

        void WriteScript(string body) =>
            File.WriteAllText(Script, "using XrmRun;\npublic class Hello : IScript\n{\n    const string TargetEnv = \"" + _alias + "\"; // @host\n    public void Run(Ctx ctx)\n    {\n        " + body + "\n    }\n}", Utf8);

        [Fact]
        public void A_bridge_validate_of_a_valid_file_answers_Valid_with_no_run_folder()
        {
            WriteScript("ctx.Log(\"hello\");");
            ValidatingBridge();

            var lines = Ask(ValidateLine);

            Assert.Equal("{\"type\":\"log\",\"line\":\"" + ValidateResult.GridCheckedAtRunTime + "\"}", lines[0]);
            Assert.Equal("{\"type\":\"log\",\"line\":\"Valid: 1 const, 1 step\"}", lines[1]);
            var result = Newtonsoft.Json.Linq.JObject.Parse(lines.Last())["result"];
            Assert.Equal("Valid", (string)result["status"]);
            Assert.Equal("Hello.cs", (string)result["file"]);
            Assert.Equal("Bridge", (string)result["mode"]);
            Assert.Equal(Newtonsoft.Json.Linq.JTokenType.Null, result["runFolder"].Type);
        }

        [Fact]
        public void A_bridge_validate_reads_the_file_as_it_is_on_disk_at_each_request()
        {
            WriteScript("ctx.Log(\"hello\");");
            ValidatingBridge();
            Assert.Equal("Valid", BridgeResponse.Parse(Ask(ValidateLine).Last()).Status);

            WriteScript("int x = ;");

            Assert.Equal("CompileError", BridgeResponse.Parse(Ask(ValidateLine).Last()).Status);
        }

        [Fact]
        public void A_bridge_validate_of_a_guarded_file_streams_the_block_and_answers_Blocked_by_the_guard()
        {
            WriteScript("System.Diagnostics.Process.Start(\"notepad.exe\");");
            ValidatingBridge();

            var lines = Ask(ValidateLine);

            Assert.Equal("{\"type\":\"log\",\"line\":\"BLOCKED by the code guard — connection \\\"Contoso Dev\\\" (" + _alias + ")\"}", lines[0]);
            var blocked = Newtonsoft.Json.Linq.JObject.Parse(lines.Last())["result"]["blocked"];
            Assert.Equal("Guard", (string)blocked["layer"]);
            Assert.Equal("line 7, System.Diagnostics.Process.Start(\"notepad.exe\")", (string)blocked["request"]);
        }

        [Fact]
        public void A_bridge_validate_of_a_file_that_isn_t_there_is_a_Failed_result()
        {
            ValidatingBridge();

            var reply = BridgeResponse.Parse(Ask(ValidateLine).Single());

            Assert.Equal("Failed", reply.Status);
            Assert.StartsWith("XrmRun can't read the script " + Script + ": ", reply.Error);
        }
    }
}
