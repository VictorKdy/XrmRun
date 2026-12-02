using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using XrmRun.Core;
using XrmRun.Host.Fake;
using Xunit;

namespace XrmRun.Host.Tests
{
    // Spec 7.1, 7.3, 8.4: every request leaving the service wrapper is checked against the connection's category grid for the
    // run's mode; a request outside Layer A ends the run Blocked before it is sent, with the spec 7.3 message in the log and the
    // same data in run.json blocked. Through ScriptHost.Run. The requests a test lets through are ones Dataverse refuses (a record
    // or a column that does not exist), so nothing changes on a real environment either.
    public class ScriptHostLayerATests : IDisposable
    {
        readonly string _repo = Path.Combine(Path.GetTempPath(), "XrmRunTests", Guid.NewGuid().ToString("N"));

        public ScriptHostLayerATests() => Directory.CreateDirectory(_repo);

        public void Dispose() => Directory.Delete(_repo, true);

        const string Missing = "3f2a0000-0000-0000-0000-000000000001";

        // One request per category, each naming something that does not exist.
        static string RequestOf(Category category)
        {
            switch (category)
            {
                case Category.Read: return "new RetrieveRequest { Target = new EntityReference(\"account\", new Guid(\"" + Missing + "\")), ColumnSet = new ColumnSet(\"name\") }";
                case Category.DataWrite: return "new DeleteRequest { Target = new EntityReference(\"account\", new Guid(\"" + Missing + "\")) }";
                case Category.MetadataWrite: return "new OrganizationRequest(\"DeleteAttribute\") { [\"EntityLogicalName\"] = \"account\", [\"LogicalName\"] = \"contoso_nosuchcolumn\" }";
                case Category.Solution: return "new OrganizationRequest(\"ExportSolution\") { [\"SolutionName\"] = \"contoso_nosuchsolution\", [\"Managed\"] = false }";
                case Category.Unknown: return "new OrganizationRequest(\"contoso_RecalculateEverything\")";
                default: throw new ArgumentOutOfRangeException(nameof(category), "No message of this category yet.");
            }
        }

        // What run.json blocked.request and the message say for RequestOf(category).
        static string Described(Category category)
        {
            switch (category)
            {
                case Category.Read: return "Retrieve account " + Missing;
                case Category.DataWrite: return "Delete account " + Missing;
                case Category.MetadataWrite: return "DeleteAttribute";
                case Category.Solution: return "ExportSolution";
                default: return "contoso_RecalculateEverything";
            }
        }

        const string Usings = "using System;\nusing System.Linq;\nusing Microsoft.Xrm.Sdk;\nusing Microsoft.Xrm.Sdk.Messages;\nusing Microsoft.Xrm.Sdk.Query;\nusing XrmRun;\n";

        // Sends the request; Dataverse's refusal (a FaultException; scripts don't reference System.ServiceModel) is logged, so a
        // request that went out ends Success.
        static string Send(string request) =>
            "try { ctx.Service.Execute(" + request + "); } catch (Exception e) when (e.GetType().Name.StartsWith(\"FaultException\")) { ctx.Log(\"refused by Dataverse\"); }";

        static string Script(string body, string consts = "", string cleanup = null) =>
            Usings + "public class S : IScript\n{\n    " + TestScripts.TargetDev + "\n" + consts
            + "    [Step(1, \"Act\")] public void Act(Ctx ctx) { " + body + " }\n"
            + (cleanup == null ? "" : "    [Cleanup] public void Clean(Ctx ctx) { " + cleanup + " }\n") + "}";

        static string DryRun(bool on) => "    const bool DryRun = " + (on ? "true" : "false") + "; // @host\n";

        // A confirmed Dev connection (Manual: all Allow) with one Manual cell changed.
        static LayerAPolicy DevWith(Category category, GridValue value)
        {
            var policy = LayerAPolicy.Defaults(EnvironmentTag.Dev);
            policy.TagConfirmed = true;
            SetCell(policy, category, RunMode.Manual, value);
            return policy;
        }

        // Writes a cell the way a settings file could hold it, without Set's refusal of invalid cells.
        static void SetCell(LayerAPolicy policy, Category category, RunMode mode, GridValue value)
        {
            var rule = policy.Grid.Single(r => r.Category == category);
            if (mode == RunMode.Manual) rule.Manual = value;
            else rule.Bridge = value;
        }

        RunResult Run(string source, LayerAPolicy policy, RecordingOrganizationService service)
        {
            // Real writes on Prod need the confirmation (spec 6.2 step 5): the user types the right name here.
            var request = new RunRequest(source, _repo) { Alias = "dev", Service = service, ConnectionName = "Contoso Dev", Policy = policy, ConfirmProd = confirmation => confirmation.ExpectedName };
            var run = Task.Run(() => ScriptHost.Run(request));
            Assert.True(run.Wait(TestTiming.Hung), "The run did not end.");
            Assert.Empty(run.Result.CompileErrors);
            return run.Result;
        }

        static JObject RunJson(RunResult result) => JObject.Parse(File.ReadAllText(Path.Combine(result.RunFolder, "run.json")));

        static string[] BlockLines(RunResult result)
        {
            var start = result.Log.ToList().FindIndex(l => l.StartsWith("BLOCKED by Layer A"));
            Assert.True(start >= 0, "No Layer A block in the log: " + string.Join(" | ", result.Log));
            return result.Log.Skip(start).Take(4).ToArray();
        }

        [Fact]
        public void A_request_in_a_Deny_category_is_Blocked_before_it_is_sent_with_the_spec_message()
        {
            var service = TestTarget.Service();

            var result = Run(Script("ctx.Log(\"before\"); " + Send(RequestOf(Category.DataWrite)) + " ctx.Log(\"after\");", DryRun(false)), DevWith(Category.DataWrite, GridValue.Deny), service);

            Assert.Equal(RunStatus.Blocked, result.Status);
            Assert.Empty(service.Requests);
            Assert.Contains("before", result.Log);
            Assert.DoesNotContain("after", result.Log);
            Assert.Equal(new[]
            {
                "BLOCKED by Layer A — connection \"Contoso Dev\" (dev)",
                "Request: Delete account " + Missing + "  (category DataWrite)",
                "Rule: DataWrite = Deny for manual runs",
                "Unblock: Policy › Data write › Manual"
            }, BlockLines(result));
            Assert.Equal("DataWrite = Deny for manual runs: Delete account " + Missing + ".", result.Message);
            Assert.Equal(
                JToken.Parse("{ \"layer\": \"A\", \"rule\": \"DataWrite = Deny for manual runs\", \"category\": \"DataWrite\", \"request\": \"Delete account " + Missing + "\" }"),
                RunJson(result)["blocked"]);
            Assert.Equal("DataWrite = Deny for manual runs: Delete account " + Missing + ".", (string)RunJson(result)["reason"]);
            Assert.Equal(StepStatus.Blocked, result.Steps.Single().Status);
        }

        public enum Expect { Sent, Simulated, Blocked }

        // Spec 7.3, every value a Manual cell can hold for each category that has messages, with DryRun on and off. Reads are
        // never simulated; a write category's DryRun only lets simulated writes through.
        [Theory]
        [InlineData(Category.Read, GridValue.Allow, false, Expect.Sent, null)]
        [InlineData(Category.Read, GridValue.Allow, true, Expect.Sent, null)]
        [InlineData(Category.Read, GridValue.Deny, false, Expect.Blocked, "Read = Deny for manual runs")]
        [InlineData(Category.Read, GridValue.Deny, true, Expect.Blocked, "Read = Deny for manual runs")]
        [InlineData(Category.DataWrite, GridValue.Allow, false, Expect.Sent, null)]
        [InlineData(Category.DataWrite, GridValue.Allow, true, Expect.Simulated, null)]
        [InlineData(Category.DataWrite, GridValue.DryRunOnly, false, Expect.Blocked, "DataWrite = DryRun only for manual runs; script set DryRun=false")]
        [InlineData(Category.DataWrite, GridValue.DryRunOnly, true, Expect.Simulated, null)]
        [InlineData(Category.DataWrite, GridValue.Deny, false, Expect.Blocked, "DataWrite = Deny for manual runs")]
        [InlineData(Category.DataWrite, GridValue.Deny, true, Expect.Blocked, "DataWrite = Deny for manual runs")]
        [InlineData(Category.MetadataWrite, GridValue.Allow, false, Expect.Sent, null)]
        [InlineData(Category.MetadataWrite, GridValue.Allow, true, Expect.Simulated, null)]
        [InlineData(Category.MetadataWrite, GridValue.DryRunOnly, false, Expect.Blocked, "MetadataWrite = DryRun only for manual runs; script set DryRun=false")]
        [InlineData(Category.MetadataWrite, GridValue.DryRunOnly, true, Expect.Simulated, null)]
        [InlineData(Category.MetadataWrite, GridValue.Deny, false, Expect.Blocked, "MetadataWrite = Deny for manual runs")]
        [InlineData(Category.MetadataWrite, GridValue.Deny, true, Expect.Blocked, "MetadataWrite = Deny for manual runs")]
        [InlineData(Category.Solution, GridValue.Allow, false, Expect.Sent, null)]
        [InlineData(Category.Solution, GridValue.Allow, true, Expect.Simulated, null)]
        [InlineData(Category.Solution, GridValue.DryRunOnly, false, Expect.Blocked, "Solution = DryRun only for manual runs; script set DryRun=false")]
        [InlineData(Category.Solution, GridValue.DryRunOnly, true, Expect.Simulated, null)]
        [InlineData(Category.Solution, GridValue.Deny, false, Expect.Blocked, "Solution = Deny for manual runs")]
        [InlineData(Category.Solution, GridValue.Deny, true, Expect.Blocked, "Solution = Deny for manual runs")]
        [InlineData(Category.Unknown, GridValue.Allow, false, Expect.Sent, null)]
        [InlineData(Category.Unknown, GridValue.Allow, true, Expect.Simulated, null)]
        [InlineData(Category.Unknown, GridValue.DryRunOnly, false, Expect.Blocked, "Unknown = DryRun only for manual runs; script set DryRun=false")]
        [InlineData(Category.Unknown, GridValue.DryRunOnly, true, Expect.Simulated, null)]
        [InlineData(Category.Unknown, GridValue.Deny, false, Expect.Blocked, "Unknown = Deny for manual runs")]
        [InlineData(Category.Unknown, GridValue.Deny, true, Expect.Blocked, "Unknown = Deny for manual runs")]
        public void Each_Manual_value_of_each_category_sends_simulates_or_blocks(Category category, GridValue value, bool dryRun, Expect expect, string rule)
        {
            var service = TestTarget.Service();

            var result = Run(Script(Send(RequestOf(category)), DryRun(dryRun)), DevWith(category, value), service);

            var writes = JArray.Parse(File.ReadAllText(Path.Combine(result.RunFolder, "writes.json")));
            switch (expect)
            {
                case Expect.Sent:
                    Assert.Equal(RunStatus.Success, result.Status);
                    Assert.Equal(Described(category).Split(' ')[0], Assert.Single(service.Requests).RequestName);
                    Assert.Contains("refused by Dataverse", result.Log);
                    break;
                case Expect.Simulated:
                    Assert.Equal(RunStatus.Success, result.Status);
                    Assert.Empty(service.Requests);
                    Assert.True((bool)Assert.Single(writes)["simulated"]);
                    break;
                default:
                    Assert.Equal(RunStatus.Blocked, result.Status);
                    Assert.Empty(service.Requests);
                    Assert.Empty(writes);
                    Assert.Equal(
                        JToken.Parse("{ \"layer\": \"A\", \"rule\": \"" + rule + "\", \"category\": \"" + category + "\", \"request\": \"" + Described(category) + "\" }"),
                        RunJson(result)["blocked"]);
                    Assert.Equal("Rule: " + rule, BlockLines(result)[2]);
                    break;
            }
        }

        static string Batch(string kind, params Category[] categories)
        {
            var requests = "new OrganizationRequestCollection { " + string.Join(", ", categories.Select(RequestOf)) + " }";
            return kind == "ExecuteMultiple"
                ? "new ExecuteMultipleRequest { Settings = new ExecuteMultipleSettings { ContinueOnError = true, ReturnResponses = true }, Requests = " + requests + " }"
                : "new ExecuteTransactionRequest { ReturnResponses = true, Requests = " + requests + " }";
        }

        // Spec 7.3 on a batch: checked as a whole before any of its requests leaves, the read included.
        [Theory]
        [InlineData("ExecuteMultiple", false)]
        [InlineData("ExecuteMultiple", true)]
        [InlineData("ExecuteTransaction", false)]
        [InlineData("ExecuteTransaction", true)]
        public void A_batch_holding_a_request_in_a_Deny_category_is_Blocked_before_any_of_its_requests_is_sent(string kind, bool dryRun)
        {
            var service = TestTarget.Service();

            var result = Run(Script(Send(Batch(kind, Category.Read, Category.DataWrite)), DryRun(dryRun)), DevWith(Category.DataWrite, GridValue.Deny), service);

            Assert.Equal(RunStatus.Blocked, result.Status);
            Assert.Empty(service.Requests);
            Assert.Equal(new[]
            {
                "BLOCKED by Layer A — connection \"Contoso Dev\" (dev)",
                "Request: Delete account " + Missing + " inside " + kind + "  (category DataWrite)",
                "Rule: DataWrite = Deny for manual runs",
                "Unblock: Policy › Data write › Manual"
            }, BlockLines(result));
            Assert.Equal("Delete account " + Missing + " inside " + kind, (string)RunJson(result)["blocked"]["request"]);
        }

        [Fact]
        public void A_batch_is_Blocked_by_its_read_when_reads_are_denied()
        {
            var service = TestTarget.Service();

            var result = Run(Script(Send(Batch("ExecuteMultiple", Category.DataWrite, Category.Read)), DryRun(false)), DevWith(Category.Read, GridValue.Deny), service);

            Assert.Equal(RunStatus.Blocked, result.Status);
            Assert.Empty(service.Requests);
            Assert.Equal("Retrieve account " + Missing + " inside ExecuteMultiple", (string)RunJson(result)["blocked"]["request"]);
            Assert.Equal("Read = Deny for manual runs", (string)RunJson(result)["blocked"]["rule"]);
        }

        [Fact]
        public void A_batch_with_a_real_write_in_a_DryRun_only_category_is_Blocked_whole()
        {
            var service = TestTarget.Service();

            var result = Run(Script(Send(Batch("ExecuteMultiple", Category.Read, Category.DataWrite)), DryRun(false)), DevWith(Category.DataWrite, GridValue.DryRunOnly), service);

            Assert.Equal(RunStatus.Blocked, result.Status);
            Assert.Empty(service.Requests);
            Assert.Equal("DataWrite = DryRun only for manual runs; script set DryRun=false", (string)RunJson(result)["blocked"]["rule"]);
        }

        [Fact]
        public void A_simulated_batch_in_a_DryRun_only_category_sends_its_read_and_simulates_its_write()
        {
            var service = TestTarget.Service();

            var result = Run(Script(Send(Batch("ExecuteMultiple", Category.Read, Category.DataWrite)), DryRun(true)), DevWith(Category.DataWrite, GridValue.DryRunOnly), service);

            Assert.Equal(RunStatus.Success, result.Status);
            Assert.Equal("Retrieve", Assert.Single(service.Requests).RequestName);
            Assert.Equal(1, result.SimulatedWrites);
        }

        [Fact]
        public void A_batch_whose_requests_are_all_allowed_is_sent()
        {
            var service = TestTarget.Service();

            var result = Run(Script(Send(Batch("ExecuteMultiple", Category.Read, Category.DataWrite)), DryRun(false)), DevWith(Category.DataWrite, GridValue.Allow), service);

            Assert.Equal(RunStatus.Success, result.Status);
            Assert.Equal("ExecuteMultiple", service.Requests.First().RequestName);
        }

        // P3-01 decision: a stored cell that can't hold its value counts as the stricter Deny, and the log says so.
        [Theory]
        [InlineData(Category.DataWrite, GridValue.Approval, "Layer A: DataWrite › Manual holds Approval, which it can't, so it counts as Deny. Fix it in the Policy tab.")]
        [InlineData(Category.Read, GridValue.DryRunOnly, "Layer A: Read › Manual holds DryRunOnly, which it can't, so it counts as Deny. Fix it in the Policy tab.")]
        [InlineData(Category.Unknown, (GridValue)7, "Layer A: Unknown › Manual holds 7, which it can't, so it counts as Deny. Fix it in the Policy tab.")]
        public void A_Manual_cell_that_cannot_hold_its_value_counts_as_Deny_and_the_log_says_so(Category category, GridValue value, string fix)
        {
            var service = TestTarget.Service();

            var result = Run(Script(Send(RequestOf(category)), DryRun(true)), DevWith(category, value), service);

            Assert.Equal(fix, result.Log[1]);
            Assert.Equal(RunStatus.Blocked, result.Status);
            Assert.Empty(service.Requests);
            Assert.Equal(category + " = Deny for manual runs", (string)RunJson(result)["blocked"]["rule"]);
        }

        [Fact]
        public void A_category_listed_twice_in_the_stored_grid_takes_its_strictest_value()
        {
            var service = TestTarget.Service();
            var policy = DevWith(Category.DataWrite, GridValue.Allow);
            policy.Grid.Add(new CategoryRule { Category = Category.DataWrite, Manual = GridValue.Deny, Bridge = GridValue.Deny });

            var result = Run(Script(Send(RequestOf(Category.DataWrite)), DryRun(false)), policy, service);

            Assert.Equal(RunStatus.Blocked, result.Status);
            Assert.Empty(service.Requests);
        }

        [Fact]
        public void A_category_missing_from_the_stored_grid_is_denied()
        {
            var service = TestTarget.Service();
            var policy = DevWith(Category.DataWrite, GridValue.Allow);
            policy.Grid.RemoveAll(r => r.Category == Category.Solution);

            var result = Run(Script(Send(RequestOf(Category.Solution)), DryRun(true)), policy, service);

            Assert.Equal(RunStatus.Blocked, result.Status);
            Assert.Equal("Solution = Deny for manual runs", (string)RunJson(result)["blocked"]["rule"]);
        }

        // Spec 7.4: Unknown is denied for manual runs on every tag but Dev (it replaces phase 1's "Unknown refused with DryRun off").
        [Theory]
        [InlineData(EnvironmentTag.Dev, Expect.Sent)]
        [InlineData(EnvironmentTag.UAT, Expect.Blocked)]
        [InlineData(EnvironmentTag.Sandbox, Expect.Blocked)]
        [InlineData(EnvironmentTag.Prod, Expect.Blocked)]
        [InlineData(EnvironmentTag.Other, Expect.Blocked)]
        public void An_unknown_message_in_a_manual_run_is_sent_only_on_a_Dev_connection(EnvironmentTag tag, Expect expect)
        {
            var service = TestTarget.Service();
            var policy = LayerAPolicy.Defaults(tag);
            policy.TagConfirmed = true;

            var result = Run(Script(Send(RequestOf(Category.Unknown)), DryRun(false)), policy, service);

            Assert.Equal(expect == Expect.Sent ? RunStatus.Success : RunStatus.Blocked, result.Status);
            Assert.Equal(expect == Expect.Sent ? 1 : 0, service.Requests.Count);
        }

        // P3-01 decision: a tag that is only XrmRun's guess counts as Other until the user confirms it.
        [Fact]
        public void An_unconfirmed_Dev_guess_is_enforced_as_Other()
        {
            var service = TestTarget.Service();
            var guessed = LayerAPolicy.Defaults(EnvironmentTag.Dev); // TagConfirmed false

            var result = Run(Script(Send(RequestOf(Category.Unknown)), DryRun(false)), guessed, service);

            Assert.Equal(RunStatus.Blocked, result.Status);
            Assert.Empty(service.Requests);
            Assert.Equal("Unknown = Deny for manual runs", (string)RunJson(result)["blocked"]["rule"]);
        }

        [Fact]
        public void An_unconfirmed_Prod_guess_keeps_the_Prod_defaults()
        {
            var service = TestTarget.Service();
            var guessed = LayerAPolicy.Defaults(EnvironmentTag.Prod); // TagConfirmed false

            var result = Run(Script(Send(RequestOf(Category.DataWrite))), guessed, service);

            Assert.Equal(RunStatus.Success, result.Status);
            Assert.True(result.DryRun); // Prod: DryRun true when the script leaves it out (spec 4.3)
            Assert.Empty(service.Requests);
        }

        // Spec 7.1, 7.5: bypass flags outside Layer A end the run Blocked before any call; they are never dropped silently.
        [Theory]
        [InlineData(true, false, "BypassPlugins=true")]
        [InlineData(false, true, "BypassFlows=true")]
        [InlineData(true, true, "BypassPlugins=true and BypassFlows=true")]
        public void Bypass_flags_while_bypass_is_not_allowed_block_the_run_before_any_call(bool plugins, bool flows, string set)
        {
            var service = TestTarget.Service();
            var policy = DevWith(Category.DataWrite, GridValue.Allow);
            policy.Manual.BypassAllowed = false;
            var consts = DryRun(false) + "    const bool BypassPlugins = " + (plugins ? "true" : "false") + "; // @host\n    const bool BypassFlows = " + (flows ? "true" : "false") + "; // @host\n";

            var result = Run(Script("ctx.Log(\"step ran\"); " + Send(RequestOf(Category.Read)), consts), policy, service);

            Assert.Equal(RunStatus.Blocked, result.Status);
            Assert.Empty(service.Requests);
            Assert.DoesNotContain("step ran", result.Log);
            var rule = "Bypass flags are not allowed for manual runs; script set " + set;
            Assert.Equal(new[]
            {
                "BLOCKED by Layer A — connection \"Contoso Dev\" (dev)",
                "Rule: " + rule,
                "Unblock: Policy › Bypass flags › Manual, or set them to false"
            }, BlockLines(result).Take(3));
            Assert.Equal(JToken.Parse("{ \"layer\": \"A\", \"rule\": \"" + rule + "\", \"category\": null, \"request\": null }"), RunJson(result)["blocked"]);
        }

        [Fact]
        public void Bypass_flags_while_bypass_is_allowed_run()
        {
            var service = TestTarget.Service();

            var result = Run(Script(Send(RequestOf(Category.DataWrite)), DryRun(false) + "    const bool BypassPlugins = true; // @host\n"), DevWith(Category.DataWrite, GridValue.Allow), service);

            Assert.Equal(RunStatus.Success, result.Status);
            Assert.Equal("CustomSync,CustomAsync", Assert.Single(service.Requests).Parameters["BypassBusinessLogicExecution"]);
        }

        [Fact]
        public void RunAs_while_RunAs_is_not_allowed_blocks_the_run_before_any_call()
        {
            var service = TestTarget.Service();
            var policy = DevWith(Category.DataWrite, GridValue.Allow);
            policy.Manual.RunAsAllowed = false;

            var result = Run(Script("ctx.Log(\"step ran\");", "    const string RunAs = \"alex@contoso.example\"; // @host type=user\n"), policy, service);

            Assert.Equal(RunStatus.Blocked, result.Status);
            Assert.DoesNotContain("step ran", result.Log);
            Assert.Equal("RunAs is not allowed for manual runs; script set RunAs=\"alex@contoso.example\"", (string)RunJson(result)["blocked"]["rule"]);
            Assert.Equal("Unblock: Policy › RunAs › Manual, or leave RunAs empty", BlockLines(result)[2]);
        }

        // Spec 9, P3-01 decision: the stored run root is used when set; inside the repo (not .git, not the repo itself) or a full
        // path the user chose; an unusable one blocks the run, whose folder then goes to the default run root.
        [Theory]
        [InlineData("logs/runs", "logs/runs/Untitled/")]
        [InlineData(".xrmrun/other", ".xrmrun/other/Untitled/")]
        [InlineData("", ".xrmrun/runs/Untitled/")]
        public void The_stored_run_root_inside_the_repo_holds_the_run_folders(string runRoot, string expectedStart)
        {
            var policy = DevWith(Category.DataWrite, GridValue.Allow);
            policy.RunRoot = runRoot;

            var result = Run(Script("ctx.State[\"n\"] = 1;"), policy, TestTarget.Service());

            Assert.Equal(RunStatus.Success, result.Status);
            Assert.StartsWith(expectedStart, (string)RunJson(result)["runFolder"]);
            Assert.True(File.Exists(Path.Combine(_repo, expectedStart.Replace('/', Path.DirectorySeparatorChar), "state@dev.json")));
            Assert.True(File.Exists(Path.Combine(_repo, expectedStart.Replace('/', Path.DirectorySeparatorChar), "latest.json")));
        }

        [Fact]
        public void Reset_state_deletes_the_state_under_the_stored_run_root()
        {
            var policy = DevWith(Category.DataWrite, GridValue.Allow);
            policy.RunRoot = "logs/runs";
            var source = Script("ctx.State[\"n\"] = 1;");
            Run(source, policy, TestTarget.Service());

            var deleted = ScriptHost.ResetState(_repo, source, null, "dev", policy);

            Assert.Equal(new[] { Path.Combine(_repo, "logs", "runs", "Untitled", "state@dev.json") }, deleted);
            Assert.False(File.Exists(deleted[0]));
        }

        [Fact]
        public void A_full_path_outside_the_repo_as_run_root_holds_the_run_folders()
        {
            var outside = Path.Combine(Path.GetTempPath(), "XrmRunTests", Guid.NewGuid().ToString("N"));
            try
            {
                var policy = DevWith(Category.DataWrite, GridValue.Allow);
                policy.RunRoot = outside;

                var result = Run(Script("ctx.Log(\"ran\");"), policy, TestTarget.Service());

                Assert.Equal(RunStatus.Success, result.Status);
                Assert.StartsWith(Path.Combine(outside, "Untitled") + Path.DirectorySeparatorChar, result.RunFolder);
                Assert.Equal(result.RunFolder, (string)RunJson(result)["runFolder"]);
                Assert.Equal(RunHeader.Format(result.RunId, result.RunFolder), result.Log[0]);
            }
            finally
            {
                if (Directory.Exists(outside)) Directory.Delete(outside, true);
            }
        }

        [Theory]
        [InlineData("../elsewhere", "is outside the repo root")]
        [InlineData(".git/runs", "is inside .git")]
        [InlineData(".", "is the repo root itself")]
        [InlineData("runs/NUL", "names a Windows device")]
        [InlineData("C:runs", "is neither relative to the repo nor a full path")]
        [InlineData("\\runs", "is neither relative to the repo nor a full path")]
        public void An_unusable_run_root_blocks_the_run_and_its_folder_goes_to_the_default_run_root(string runRoot, string reason)
        {
            var service = TestTarget.Service();
            var policy = DevWith(Category.DataWrite, GridValue.Allow);
            policy.RunRoot = runRoot;

            var result = Run(Script("ctx.Log(\"step ran\"); " + Send(RequestOf(Category.Read))), policy, service);

            Assert.Equal(RunStatus.Blocked, result.Status);
            Assert.Empty(service.Requests);
            Assert.DoesNotContain("step ran", result.Log);
            Assert.StartsWith(".xrmrun/runs/Untitled/", (string)RunJson(result)["runFolder"]);
            var blocked = RunJson(result)["blocked"];
            Assert.Equal("A", (string)blocked["layer"]);
            Assert.StartsWith("Run root \"" + runRoot + "\" " + reason, (string)blocked["rule"]);
            Assert.EndsWith("Change it in the Policy tab.", (string)blocked["rule"]);
        }

        // The Policy tab checks a run root before storing it, with the rules a run applies.
        [Theory]
        [InlineData("")]
        [InlineData("logs/runs")]
        public void A_usable_run_root_passes_the_Policy_tab_check(string runRoot)
        {
            Assert.Null(ScriptHost.CheckRunRoot(_repo, runRoot));
        }

        [Theory]
        [InlineData(".git/runs", "is inside .git")]
        [InlineData("../elsewhere", "is outside the repo root")]
        public void An_unusable_run_root_fails_the_Policy_tab_check_with_the_reason(string runRoot, string reason)
        {
            Assert.StartsWith("Run root \"" + runRoot + "\" " + reason, ScriptHost.CheckRunRoot(_repo, runRoot));
        }

        // P2-06: the cleanup's requests are checked like the steps' (a block in the steps no longer refuses everything).
        [Fact]
        public void A_cleanup_request_in_a_Deny_category_is_Blocked_with_the_spec_message()
        {
            var service = TestTarget.Service();

            var result = Run(Script("ctx.Log(\"step ran\");", DryRun(false), cleanup: Send(RequestOf(Category.DataWrite))), DevWith(Category.DataWrite, GridValue.Deny), service);

            Assert.Equal(RunStatus.Blocked, result.Status);
            Assert.Equal(StepStatus.Blocked, result.Cleanup.Status);
            Assert.Empty(service.Requests);
            Assert.Contains(result.Log, l => l.StartsWith("Cleanup blocked: DataWrite = Deny for manual runs"));
            Assert.Equal("Rule: DataWrite = Deny for manual runs", BlockLines(result)[2]);
        }

        [Fact]
        public void After_a_Layer_A_block_in_the_steps_DeleteTracked_in_the_cleanup_still_deletes_what_the_grid_allows()
        {
            // On Other, an Unknown message blocks the steps after their Create; the cleanup's Delete is a DataWrite, allowed.
            var service = TestTarget.Service();
            var policy = LayerAPolicy.Defaults(EnvironmentTag.Other);
            policy.TagConfirmed = true;

            var result = Run(Script("ctx.Service.Create(new Entity(\"account\") { [\"name\"] = \"Contoso\" }); " + Send(RequestOf(Category.Unknown)), DryRun(false), cleanup: "ctx.DeleteTracked();"), policy, service);

            Assert.Equal(RunStatus.Blocked, result.Status);
            Assert.Equal(StepStatus.Success, result.Cleanup.Status);
            Assert.Equal(new[] { "Create", "Delete" }, service.Requests.Select(r => r.RequestName));
        }
    }
}
