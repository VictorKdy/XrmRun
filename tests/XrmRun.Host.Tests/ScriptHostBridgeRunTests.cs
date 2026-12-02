using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Xrm.Sdk;
using Newtonsoft.Json.Linq;
using XrmRun.Core;
using XrmRun.Host.Fake;
using Xunit;

namespace XrmRun.Host.Tests
{
    // Spec 6.2, 7.3, 7.5, 7.6, 8.4, 10.7: a run of mode Bridge follows the Bridge column of the grid, the Bridge Custom API overrides
    // and the Bridge switches, never the Manual ones; it passes the code guard before its code loads, is never asked the Prod
    // confirmation, and its run.json says mode Bridge. Through ScriptHost.Run. Each test's Manual column says the opposite of its
    // Bridge column, so a run that read the wrong one fails. The requests a test lets through name records that do not exist.
    public class ScriptHostBridgeRunTests : IDisposable
    {
        readonly string _repo = Path.Combine(Path.GetTempPath(), "XrmRunTests", Guid.NewGuid().ToString("N"));

        public ScriptHostBridgeRunTests() => Directory.CreateDirectory(_repo);

        public void Dispose() => Directory.Delete(_repo, true);

        const string Missing = "3f2a0000-0000-0000-0000-000000000001";
        const string Usings = "using System;\nusing Microsoft.Xrm.Sdk;\nusing Microsoft.Xrm.Sdk.Messages;\nusing Microsoft.Xrm.Sdk.Query;\nusing XrmRun;\n";

        static string RequestOf(Category category)
        {
            switch (category)
            {
                case Category.Read: return "new RetrieveRequest { Target = new EntityReference(\"account\", new Guid(\"" + Missing + "\")), ColumnSet = new ColumnSet(\"name\") }";
                case Category.DataWrite: return "new DeleteRequest { Target = new EntityReference(\"account\", new Guid(\"" + Missing + "\")) }";
                case Category.MetadataWrite: return "new OrganizationRequest(\"DeleteAttribute\") { [\"EntityLogicalName\"] = \"account\", [\"LogicalName\"] = \"contoso_nosuchcolumn\" }";
                case Category.Solution: return "new OrganizationRequest(\"ExportSolution\") { [\"SolutionName\"] = \"contoso_nosuchsolution\", [\"Managed\"] = false }";
                case Category.Unknown: return "new OrganizationRequest(\"contoso_RecalculateEverything\")";
                default: throw new ArgumentOutOfRangeException(nameof(category));
            }
        }

        // Dataverse's refusal of the missing record is logged, so a request that went out ends Success.
        static string Send(string request) =>
            "try { ctx.Service.Execute(" + request + "); } catch (Exception e) when (e.GetType().Name.StartsWith(\"FaultException\")) { ctx.Log(\"refused by Dataverse\"); }";

        static string Script(string body, bool dryRun = false, string consts = "", string target = "dev") =>
            Usings + "public class S : IScript\n{\n    const string TargetEnv = \"" + target + "\"; // @host\n"
            + "    const bool DryRun = " + (dryRun ? "true" : "false") + "; // @host\n" + consts
            + "    [Step(1, \"Act\")] public void Act(Ctx ctx) { " + body + " }\n}";

        // A confirmed Dev connection: its Bridge column is the Data preset; the Manual one all Allow.
        static LayerAPolicy Dev() => LayerAPolicy.Defaults(EnvironmentTag.Dev).ConfirmedAs(EnvironmentTag.Dev);

        // Writes a cell the way a settings file could hold it, without Set's refusal of invalid cells.
        static LayerAPolicy With(LayerAPolicy policy, Category category, RunMode mode, GridValue value)
        {
            var rule = policy.Grid.Single(r => r.Category == category);
            if (mode == RunMode.Manual) rule.Manual = value;
            else rule.Bridge = value;
            return policy;
        }

        RunResult Run(string source, LayerAPolicy policy, IOrganizationService service, RunMode mode = RunMode.Bridge, Action<RunRequest> also = null)
        {
            var request = new RunRequest(source, _repo) { Alias = "dev", Service = service, ConnectionName = "Contoso Dev", Policy = policy, Mode = mode };
            also?.Invoke(request);
            var run = Task.Run(() => ScriptHost.Run(request));
            Assert.True(run.Wait(TimeSpan.FromSeconds(30)), "The run did not end within 30 s.");
            return run.Result;
        }

        static JObject RunJson(RunResult result) => JObject.Parse(File.ReadAllText(Path.Combine(result.RunFolder, "run.json")));

        static string[] BlockLines(RunResult result)
        {
            var start = result.Log.ToList().FindIndex(l => l.StartsWith("BLOCKED by"));
            Assert.True(start >= 0, "No block in the log: " + string.Join(" | ", result.Log));
            return result.Log.Skip(start).Take(4).ToArray();
        }

        public enum Expect { Sent, Simulated, Blocked }

        // Spec 7.3: each value a Bridge cell can hold, DryRun on and off, with the Manual cell set the other way.
        [Theory]
        [InlineData(GridValue.Allow, false, Expect.Sent, null)]
        [InlineData(GridValue.Allow, true, Expect.Simulated, null)]
        [InlineData(GridValue.DryRunOnly, true, Expect.Simulated, null)]
        [InlineData(GridValue.DryRunOnly, false, Expect.Blocked, "DataWrite = DryRun only for bridge runs; script set DryRun=false")]
        [InlineData(GridValue.Deny, true, Expect.Blocked, "DataWrite = Deny for bridge runs")]
        [InlineData(GridValue.Deny, false, Expect.Blocked, "DataWrite = Deny for bridge runs")]
        // With no one to ask (no Approve), a real request in an Approval cell is refused; ScriptHostApprovalTests asks.
        [InlineData(GridValue.Approval, true, Expect.Simulated, null)]
        [InlineData(GridValue.Approval, false, Expect.Blocked, "DataWrite = Approval for bridge runs, not approved in XrmRun")]
        public void A_bridge_run_follows_the_Bridge_cell_not_the_Manual_one(GridValue bridge, bool dryRun, Expect expect, string rule)
        {
            var service = TestTarget.Service();
            var manual = bridge == GridValue.Allow ? GridValue.Deny : GridValue.Allow;
            var policy = With(With(Dev(), Category.DataWrite, RunMode.Bridge, bridge), Category.DataWrite, RunMode.Manual, manual);

            var result = Run(Script(Send(RequestOf(Category.DataWrite)), dryRun), policy, service);

            Assert.Equal(expect == Expect.Blocked ? RunStatus.Blocked : RunStatus.Success, result.Status);
            Assert.Equal(expect == Expect.Sent ? 1 : 0, service.Requests.Count);
            Assert.Equal(expect == Expect.Simulated ? 1 : 0, result.SimulatedWrites);
            Assert.Equal(rule, result.Blocked?.Rule);
        }

        [Fact]
        public void A_real_write_in_a_DryRun_only_Bridge_cell_is_Blocked_with_the_spec_message_for_bridge_runs()
        {
            var service = TestTarget.Service();
            var policy = With(Dev(), Category.DataWrite, RunMode.Bridge, GridValue.DryRunOnly);

            var result = Run(Script(Send(RequestOf(Category.DataWrite))), policy, service);

            Assert.Empty(service.Requests);
            Assert.Equal(new[]
            {
                "BLOCKED by Layer A — connection \"Contoso Dev\" (dev)",
                "Request: Delete account " + Missing + "  (category DataWrite)",
                "Rule: DataWrite = DryRun only for bridge runs; script set DryRun=false",
                "Unblock: Policy › Data write › Bridge, or set DryRun=true, or run it manually"
            }, BlockLines(result));
            Assert.Equal(JToken.Parse("{ \"layer\": \"A\", \"rule\": \"DataWrite = DryRun only for bridge runs; script set DryRun=false\", \"category\": \"DataWrite\", \"request\": \"Delete account " + Missing + "\" }"),
                RunJson(result)["blocked"]);
        }

        // Spec 7.4: on Dev the Bridge column is the Data preset (Read, DataWrite, CustomAPI), whatever the Manual column allows.
        [Theory]
        [InlineData(Category.Read, Expect.Sent)]
        [InlineData(Category.DataWrite, Expect.Sent)]
        [InlineData(Category.MetadataWrite, Expect.Blocked)]
        [InlineData(Category.Solution, Expect.Blocked)]
        [InlineData(Category.Unknown, Expect.Blocked)]
        public void A_bridge_run_on_the_Data_preset_sends_reads_and_data_writes_only(Category category, Expect expect)
        {
            var service = TestTarget.Service();
            var policy = Dev();

            var result = Run(Script(Send(RequestOf(category))), policy, service);

            Assert.Equal(expect == Expect.Sent ? RunStatus.Success : RunStatus.Blocked, result.Status);
            Assert.Equal(expect == Expect.Sent ? 1 : 0, service.Requests.Count);
            if (expect == Expect.Blocked)
            {
                Assert.Equal(category + " = Deny for bridge runs", result.Blocked.Rule);
                Assert.EndsWith("› Bridge, or run it manually", BlockLines(result)[3]);
            }
        }

        // Spec 7.5: the Bridge override of a Custom API wins over the cell, the Manual override plays no part.
        [Theory]
        [InlineData(ApiOverride.Deny, ApiOverride.Allow, GridValue.Allow, true)]
        [InlineData(ApiOverride.Allow, ApiOverride.Deny, GridValue.Deny, false)]
        [InlineData(ApiOverride.Inherit, ApiOverride.Allow, GridValue.Deny, true)]
        public void A_bridge_run_follows_the_Bridge_Custom_API_override(ApiOverride bridge, ApiOverride manual, GridValue cell, bool blocked)
        {
            const string api = "contoso_RecalculateScore";
            var service = TestTarget.Service();
            var created = service.Create(new Entity("customapi")
            {
                ["uniquename"] = api, ["name"] = api, ["displayname"] = api, ["isfunction"] = false,
                ["bindingtype"] = new OptionSetValue(0), ["allowedcustomprocessingsteptype"] = new OptionSetValue(0)
            });
            try
            {
                var policy = With(Dev(), Category.CustomAPI, RunMode.Bridge, cell);
                policy.SetOverride(api, RunMode.Bridge, bridge);
                policy.SetOverride(api, RunMode.Manual, manual);
                var before = service.Requests.Count;

                var result = Run(Script("ctx.Service.Execute(new OrganizationRequest(\"" + api + "\"));"), policy, service, also: r => r.CustomApis = new CustomApiCache(service));

                Assert.Equal(blocked ? RunStatus.Blocked : RunStatus.Success, result.Status);
                Assert.Equal(blocked ? 0 : 1, service.Requests.Skip(before).Count(r => r.RequestName == api));
                if (bridge == ApiOverride.Deny) Assert.Equal("Custom API " + api + " = Deny for bridge runs (override)", result.Blocked.Rule);
                if (cell == GridValue.Deny && bridge == ApiOverride.Inherit) Assert.Equal("CustomAPI = Deny for bridge runs", result.Blocked.Rule);
            }
            finally { service.Delete("customapi", created); }
        }

        [Fact]
        public void A_bridge_run_with_bypass_flags_follows_the_Bridge_switch()
        {
            var service = TestTarget.Service();
            var policy = Dev();
            policy.Bridge.BypassAllowed = false;
            policy.Manual.BypassAllowed = true;

            var result = Run(Script(Send(RequestOf(Category.Read)), consts: "    const bool BypassPlugins = true; // @host\n"), policy, service);

            Assert.Equal(RunStatus.Blocked, result.Status);
            Assert.Empty(service.Requests);
            Assert.Contains("Rule: Bypass flags are not allowed for bridge runs; script set BypassPlugins=true", result.Log);
            Assert.Contains("Unblock: Policy › Bypass flags › Bridge, or set them to false", result.Log);
        }

        [Fact]
        public void A_bridge_run_with_RunAs_follows_the_Bridge_switch_and_its_allowed_users()
        {
            var service = new RecordingOrganizationService(new InMemoryOrganizationService().AddSampleUsers());
            var consts = "    const string RunAs = \"rep.test@contoso.com\"; // @host type=user\n";
            var off = Dev();
            off.Bridge.RunAsAllowed = false;
            off.Manual.RunAsAllowed = true;
            var outsideList = Dev();
            outsideList.Bridge.RunAsAllowed = true;
            outsideList.Bridge.AllowedUsers.Add("manager.test@contoso.com");
            outsideList.Manual.AllowedUsers.Add("rep.test@contoso.com");

            var notAllowed = Run(Script(Send(RequestOf(Category.Read)), consts: consts), off, service);
            var notListed = Run(Script(Send(RequestOf(Category.Read)), consts: consts), outsideList, service);

            Assert.Equal(RunStatus.Blocked, notAllowed.Status);
            Assert.Contains("Rule: RunAs is not allowed for bridge runs; script set RunAs=\"rep.test@contoso.com\"", notAllowed.Log);
            Assert.Equal(RunStatus.Blocked, notListed.Status);
            Assert.Contains("Rule: \"rep.test@contoso.com\" is not in the RunAs allowed users for bridge runs; script set RunAs=\"rep.test@contoso.com\"", notListed.Log);
            Assert.Contains("Unblock: Policy › RunAs › Allowed users › Bridge, or leave RunAs empty", notListed.Log);
            Assert.Empty(service.Requests);
        }

        [Fact]
        public void A_bridge_run_s_run_json_says_mode_Bridge_and_a_manual_one_says_Manual()
        {
            var bridge = Run(Script("ctx.Log(\"hello\");"), Dev(), TestTarget.Service());
            var manual = Run(Script("ctx.Log(\"hello\");"), Dev(), TestTarget.Service(), RunMode.Manual);

            Assert.Equal("Bridge", (string)RunJson(bridge)["mode"]);
            Assert.Equal("Manual", (string)RunJson(manual)["mode"]);
        }

        [Fact]
        public void The_run_result_carries_the_run_json_it_wrote()
        {
            var result = Run(Script("ctx.Log(\"hello\");"), Dev(), TestTarget.Service());

            Assert.Equal(File.ReadAllText(Path.Combine(result.RunFolder, "run.json")), result.RunJson);
        }

        [Fact]
        public void A_bridge_run_on_Prod_with_real_writes_is_never_asked_the_Prod_confirmation()
        {
            var service = TestTarget.Service();
            var policy = With(LayerAPolicy.Defaults(EnvironmentTag.Prod).ConfirmedAs(EnvironmentTag.Prod), Category.DataWrite, RunMode.Bridge, GridValue.Allow);
            var asked = 0;

            var result = Run(Script(Send(RequestOf(Category.DataWrite))), policy, service, also: r => r.ConfirmProd = c => { asked++; return null; });

            Assert.Equal(RunStatus.Success, result.Status);
            Assert.Equal(0, asked);
            Assert.Single(service.Requests);
        }

        // Spec 7.6: the guard refuses before the script's assembly loads, so none of its code can run.
        [Fact]
        public void A_bridge_run_the_code_guard_refuses_is_Blocked_before_its_assembly_loads()
        {
            var service = TestTarget.Service();
            var name = "Guarded" + Guid.NewGuid().ToString("N");
            var source = Usings + "public class " + name + " : IScript\n{\n    const string TargetEnv = \"dev\"; // @host\n"
                + "    public void Run(Ctx ctx)\n    {\n        System.Diagnostics.Process.Start(\"notepad.exe\");\n    }\n}";

            var result = Run(source, Dev(), service);

            Assert.Equal(RunStatus.Blocked, result.Status);
            Assert.Equal(BlockLayer.Guard, result.Blocked.Layer);
            Assert.Equal("line 11, System.Diagnostics.Process.Start(\"notepad.exe\")", result.Blocked.Request);
            Assert.DoesNotContain(AppDomain.CurrentDomain.GetAssemblies(), a => !a.IsDynamic && a.GetName().Name.StartsWith("XrmRunScript_") && a.GetType(name) != null);
            Assert.Empty(service.Requests);
            Assert.Equal("Guard", (string)RunJson(result)["blocked"]["layer"]);
            Assert.Equal(StepStatus.Skipped, result.Steps.Single().Status);
        }

        [Fact]
        public void With_Unrestricted_code_on_a_bridge_run_passes_the_guard()
        {
            var policy = Dev();
            policy.UnrestrictedCodeViaBridge = true;

            var result = Run(Script("var id = System.Diagnostics.Process.GetCurrentProcess().Id; ctx.Log(\"pid known\");"), policy, TestTarget.Service());

            Assert.Equal(RunStatus.Success, result.Status);
            Assert.Contains("pid known", result.Log);
        }

        [Fact]
        public void A_manual_run_never_meets_the_code_guard()
        {
            var result = Run(Script("var id = System.Diagnostics.Process.GetCurrentProcess().Id; ctx.Log(\"pid known\");"), Dev(), TestTarget.Service(), RunMode.Manual);

            Assert.Equal(RunStatus.Success, result.Status);
        }

        [Fact]
        public void A_bridge_run_aimed_at_another_alias_is_Blocked_by_TargetEnv_before_the_guard()
        {
            var result = Run(Script("System.Diagnostics.Process.Start(\"notepad.exe\");", target: "prod"), Dev(), TestTarget.Service());

            Assert.Equal(RunStatus.Blocked, result.Status);
            Assert.Equal(BlockLayer.TargetEnv, result.Blocked.Layer);
        }

        // Spec 8.2: the bridge cancels a run whose client left, with a reason of its own.
        [Fact]
        public void A_Cancel_with_a_reason_ends_the_run_Cancelled_with_that_reason()
        {
            var cancel = new RunCancel();
            var source = Usings + "public class S : IScript\n{\n    const string TargetEnv = \"dev\"; // @host\n"
                + "    [Step(1, \"Wait\")] public void Wait(Ctx ctx) { for (var i = 0; i < 200; i++) { ctx.CheckCancel(); System.Threading.Thread.Sleep(50); } }\n"
                + "    [Step(2, \"After\")] public void After(Ctx ctx) { }\n}";

            var result = Run(source, Dev(), TestTarget.Service(), also: r =>
            {
                r.Cancel = cancel;
                r.OnSteps = steps => { if (steps[0].Status == StepStatus.Running) cancel.Cancel("The agent's client closed the connection."); };
            });

            Assert.Equal(RunStatus.Cancelled, result.Status);
            Assert.Equal("The agent's client closed the connection.", result.Reason);
            Assert.Equal("The agent's client closed the connection.", (string)RunJson(result)["reason"]);
            Assert.Contains("Cancelled: The agent's client closed the connection.", result.Log);
            Assert.Equal(new[] { StepStatus.Cancelled, StepStatus.Skipped }, result.Steps.Select(s => s.Status));
        }

        const string ClientLeft = "The agent's client closed the connection.";

        static string WithCleanup(string step, string cleanup) =>
            Usings + "public class S : IScript\n{\n    const string TargetEnv = \"dev\"; // @host\n"
            + "    [Step(1, \"Act\")] public void Act(Ctx ctx) { " + step + " }\n"
            + "    [Cleanup] public void Clean(Ctx ctx) { " + cleanup + " }\n}";

        // Spec 8.2: the client leaving during [Cleanup] lets the cleanup run to its end; the run ends Cancelled with the client's reason.
        [Fact]
        public void A_client_that_leaves_during_the_cleanup_lets_it_finish_and_the_run_ends_Cancelled_with_its_reason()
        {
            var cancel = new RunCancel();
            bool? stopsAtSafePoint = null;
            var source = WithCleanup("ctx.Log(\"step done\");",
                "ctx.Log(\"cleanup started\"); for (var i = 0; i < 5; i++) { ctx.CheckCancel(); System.Threading.Thread.Sleep(20); } ctx.Log(\"cleanup finished\");");

            var result = Run(source, Dev(), TestTarget.Service(), also: r =>
            {
                r.Cancel = cancel;
                r.OnLog = line => { if (line == "cleanup started") stopsAtSafePoint = cancel.CancelSteps(ClientLeft); };
            });

            Assert.False(stopsAtSafePoint);
            Assert.Equal(RunStatus.Cancelled, result.Status);
            Assert.Equal(ClientLeft, result.Reason);
            Assert.Equal(ClientLeft, (string)RunJson(result)["reason"]);
            Assert.Equal(StepStatus.Success, result.Steps.Single().Status);
            Assert.Equal(StepStatus.Success, result.Cleanup.Status);
            Assert.Contains("cleanup finished", result.Log);
            Assert.Contains(ClientLeft + " The cleanup went on to its end.", result.Log);
            Assert.Contains("Cancelled: " + ClientLeft, result.Log);
        }

        [Fact]
        public void A_client_that_leaves_during_the_steps_cancels_them_and_the_cleanup_still_runs()
        {
            var cancel = new RunCancel();
            bool? stopsAtSafePoint = null;
            var source = WithCleanup("ctx.Log(\"leave now\"); for (var i = 0; i < 200; i++) { ctx.CheckCancel(); System.Threading.Thread.Sleep(20); }", "ctx.Log(\"cleanup finished\");");

            var result = Run(source, Dev(), TestTarget.Service(), also: r =>
            {
                r.Cancel = cancel;
                r.OnLog = line => { if (line == "leave now") stopsAtSafePoint = cancel.CancelSteps(ClientLeft); };
            });

            Assert.True(stopsAtSafePoint);
            Assert.Equal(RunStatus.Cancelled, result.Status);
            Assert.Equal(ClientLeft, result.Reason);
            Assert.Equal(StepStatus.Cancelled, result.Steps.Single().Status);
            Assert.Equal(StepStatus.Success, result.Cleanup.Status);
            Assert.Contains("cleanup finished", result.Log);
        }

        // The user's own Cancel still stops a cleanup the client left, as it stops any cleanup (spec 6.7).
        [Fact]
        public void The_user_s_Cancel_still_stops_a_cleanup_the_client_left()
        {
            var cancel = new RunCancel();
            var source = WithCleanup("ctx.Log(\"step done\");", "ctx.Log(\"cleanup started\"); for (var i = 0; i < 200; i++) { ctx.CheckCancel(); System.Threading.Thread.Sleep(20); }");

            var result = Run(source, Dev(), TestTarget.Service(), also: r =>
            {
                r.Cancel = cancel;
                r.OnLog = line =>
                {
                    if (line != "cleanup started") return;
                    cancel.CancelSteps(ClientLeft);
                    cancel.Cancel();
                };
            });

            Assert.Equal(RunStatus.Cancelled, result.Status);
            Assert.Equal(StepStatus.Cancelled, result.Cleanup.Status);
            Assert.Contains("Cleanup cancelled.", result.Log);
        }

        // The user's Cancel came first: the client leaving after it changes nothing.
        [Fact]
        public void The_first_Cancel_gives_the_reason()
        {
            var cancel = new RunCancel();
            var source = Usings + "public class S : IScript\n{\n    const string TargetEnv = \"dev\"; // @host\n"
                + "    [Step(1, \"Wait\")] public void Wait(Ctx ctx) { for (var i = 0; i < 200; i++) { ctx.CheckCancel(); System.Threading.Thread.Sleep(50); } }\n}";

            var result = Run(source, Dev(), TestTarget.Service(), also: r =>
            {
                r.Cancel = cancel;
                r.OnSteps = steps =>
                {
                    if (steps[0].Status != StepStatus.Running) return;
                    cancel.Cancel();
                    cancel.Cancel("The agent's client closed the connection.");
                };
            });

            Assert.Equal(RunResult.CancelledByUser, result.Reason);
        }
    }
}
