using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Xrm.Sdk;
using Newtonsoft.Json.Linq;
using XrmRun.Core;
using XrmRun.Host.Fake;
using Xunit;

namespace XrmRun.Host.Tests
{
    // Spec 7.3, 8.2, 8.3: a bridge run pauses before its first real request in an Approval category and asks the user. Approve lets
    // that category's requests go for the rest of the run; Refuse ends it Blocked (layer Approval); no answer in time ends it
    // Cancelled "Approval timed out"; a Cancel while it waits ends it Cancelled. A write DryRun simulates goes without asking.
    // Through ScriptHost.Run; the answers come from the request's Approve, as XrmRun's dialog gives them.
    public class ScriptHostApprovalTests : IDisposable
    {
        readonly string _repo = Path.Combine(Path.GetTempPath(), "XrmRunTests", Guid.NewGuid().ToString("N"));

        public ScriptHostApprovalTests() => Directory.CreateDirectory(_repo);

        public void Dispose() => Directory.Delete(_repo, true);

        const string Api = "contoso_RecalculateScore";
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
                case Category.CustomAPI: return "new OrganizationRequest(\"" + Api + "\")";
                case Category.Unknown: return "new OrganizationRequest(\"contoso_RecalculateEverything\")";
                default: throw new ArgumentOutOfRangeException(nameof(category));
            }
        }

        // Dataverse's refusal of the missing record is logged, so a request that went out ends Success.
        static string Send(Category category) =>
            "try { ctx.Service.Execute(" + RequestOf(category) + "); } catch (Exception e) when (e.GetType().Name.StartsWith(\"FaultException\")) { ctx.Log(\"refused by Dataverse\"); }";

        static string Script(string body, bool dryRun = false, string cleanup = null) =>
            Usings + "public class S : IScript\n{\n    const string TargetEnv = \"dev\"; // @host\n"
            + "    const bool DryRun = " + (dryRun ? "true" : "false") + "; // @host\n"
            + "    [Step(1, \"Act\")] public void Act(Ctx ctx) { " + body + " }\n"
            + (cleanup == null ? "" : "    [Cleanup] public void Clean(Ctx ctx) { " + cleanup + " }\n") + "}";

        // A confirmed Dev connection (Bridge column: the Data preset) with the given Bridge cells set to Approval.
        static LayerAPolicy DevWithApproval(params Category[] categories)
        {
            var policy = LayerAPolicy.Defaults(EnvironmentTag.Dev).ConfirmedAs(EnvironmentTag.Dev);
            foreach (var category in categories) policy.Set(category, RunMode.Bridge, GridValue.Approval);
            return policy;
        }

        // The fake with the Custom API the scripts call.
        static RecordingOrganizationService Service()
        {
            var service = TestTarget.Service();
            service.Create(new Entity("customapi")
            {
                ["uniquename"] = Api, ["name"] = Api, ["displayname"] = Api, ["isfunction"] = false,
                ["bindingtype"] = new OptionSetValue(0), ["allowedcustomprocessingsteptype"] = new OptionSetValue(0)
            });
            return service;
        }

        // Answers each question at once with <paramref name="answer"/>, and notes what was asked and how many requests had left then.
        sealed class Asker
        {
            readonly RecordingOrganizationService _service;
            readonly bool _answer;
            readonly int _before;
            public readonly List<ApprovalRequest> Asked = new List<ApprovalRequest>();
            public readonly List<int> SentBefore = new List<int>();

            public Asker(RecordingOrganizationService service, bool answer)
            {
                _service = service;
                _answer = answer;
                _before = service.Requests.Count;
            }

            // The script's requests sent so far: the Custom API cache's read aside.
            int Sent => _service.Requests.Skip(_before).Count(r => r.RequestName != "RetrieveMultiple");

            public Task<bool> Ask(ApprovalRequest question, CancellationToken withdrawn)
            {
                lock (Asked)
                {
                    Asked.Add(question);
                    SentBefore.Add(Sent);
                }
                return Task.FromResult(_answer);
            }
        }

        RunResult Run(string source, LayerAPolicy policy, IOrganizationService service, Action<RunRequest> also = null)
        {
            var request = new RunRequest(source, _repo)
            {
                Alias = "dev", Service = service, ConnectionName = "Contoso Dev", Policy = policy, Mode = RunMode.Bridge, ScriptPath = Path.Combine(_repo, "Recalculate.cs"),
                CustomApis = new CustomApiCache(service)
            };
            also?.Invoke(request);
            var run = Task.Run(() => ScriptHost.Run(request));
            Assert.True(run.Wait(TestTiming.Hung), "The run did not end.");
            return run.Result;
        }

        static JObject RunJson(RunResult result) => JObject.Parse(File.ReadAllText(Path.Combine(result.RunFolder, "run.json")));

        static int Sent(RecordingOrganizationService service, string message) => service.Requests.Count(r => r.RequestName == message);

        static string MessageOf(Category category) =>
            category == Category.Read ? "Retrieve" : category == Category.DataWrite ? "Delete" : category == Category.MetadataWrite ? "DeleteAttribute"
            : category == Category.Solution ? "ExportSolution" : category == Category.CustomAPI ? Api : "contoso_RecalculateEverything";

        [Theory]
        [InlineData(Category.Read)]
        [InlineData(Category.DataWrite)]
        [InlineData(Category.MetadataWrite)]
        [InlineData(Category.Solution)]
        [InlineData(Category.CustomAPI)]
        [InlineData(Category.Unknown)]
        public void Approved_the_request_goes_out_after_the_answer(Category category)
        {
            var service = Service();
            var asker = new Asker(service, true);

            var result = Run(Script(Send(category)), DevWithApproval(category), service, r => r.Approve = asker.Ask);

            Assert.Equal(RunStatus.Success, result.Status);
            var asked = Assert.Single(asker.Asked);
            Assert.Equal(category, asked.Category);
            Assert.Equal(0, asker.SentBefore.Single());
            Assert.Equal(1, Sent(service, MessageOf(category)));
            Assert.Contains(result.Log, l => l.StartsWith("Waiting for approval in XrmRun: " + MessageOf(category)) && l.EndsWith("(category " + category + ")."));
            Assert.Contains("Approved in XrmRun: every " + PolicyLabels.Of(category) + " request of this run goes out.", result.Log);
        }

        [Theory]
        [InlineData(Category.Read)]
        [InlineData(Category.DataWrite)]
        [InlineData(Category.CustomAPI)]
        [InlineData(Category.Unknown)]
        public void Refused_the_run_is_Blocked_by_the_approval_layer_and_nothing_goes_out(Category category)
        {
            var service = Service();
            var asker = new Asker(service, false);

            var result = Run(Script(Send(category)), DevWithApproval(category), service, r => r.Approve = asker.Ask);

            Assert.Equal(RunStatus.Blocked, result.Status);
            Assert.Equal(0, Sent(service, MessageOf(category)));
            Assert.Contains("Approval refused in XrmRun.", result.Log);
            Assert.Contains("BLOCKED by approval — connection \"Contoso Dev\" (dev)", result.Log);
            Assert.Contains("Unblock: approve it when XrmRun asks, Policy › " + PolicyLabels.Of(category) + " › Bridge, or run it manually", result.Log);
            var json = RunJson(result);
            Assert.Equal("Approval", (string)json["blocked"]["layer"]);
            Assert.Equal(category + " = Approval for bridge runs, not approved in XrmRun", (string)json["blocked"]["rule"]);
            Assert.Equal(category.ToString(), (string)json["blocked"]["category"]);
            Assert.StartsWith(category + " = Approval for bridge runs, not approved in XrmRun: " + MessageOf(category), (string)json["reason"]);
            Assert.Equal("Blocked", (string)json["status"]);
        }

        [Fact]
        public void Without_an_answer_in_time_the_run_is_Cancelled_Approval_timed_out_and_the_dialog_is_withdrawn()
        {
            var service = Service();
            var withdrawn = new ManualResetEventSlim();

            var result = Run(Script(Send(Category.DataWrite)), DevWithApproval(Category.DataWrite), service, r =>
            {
                r.ApprovalTimeout = TimeSpan.FromMilliseconds(300);
                r.Approve = (question, token) =>
                {
                    token.Register(withdrawn.Set);
                    return new TaskCompletionSource<bool>().Task; // never answered
                };
            });

            Assert.Equal(RunStatus.Cancelled, result.Status);
            Assert.Equal("Approval timed out", result.Reason);
            Assert.Equal("Approval timed out", (string)RunJson(result)["reason"]);
            Assert.Contains("Approval timed out: no answer in XrmRun within 0.3 seconds.", result.Log);
            Assert.Contains("Cancelled: Approval timed out", result.Log);
            Assert.Equal(0, Sent(service, "Delete"));
            Assert.True(withdrawn.IsSet);
            Assert.Equal(StepStatus.Cancelled, result.Steps.Single().Status);
        }

        [Fact]
        public void A_Cancel_while_it_waits_ends_the_run_Cancelled_at_once_and_withdraws_the_dialog()
        {
            var service = Service();
            var cancel = new RunCancel();
            var withdrawn = new ManualResetEventSlim();

            var result = Run(Script(Send(Category.DataWrite)), DevWithApproval(Category.DataWrite), service, r =>
            {
                r.Cancel = cancel;
                r.Approve = (question, token) =>
                {
                    token.Register(withdrawn.Set);
                    Task.Run(() => cancel.Cancel("The agent's client closed the connection."));
                    return new TaskCompletionSource<bool>().Task;
                };
            });

            Assert.Equal(RunStatus.Cancelled, result.Status);
            Assert.Equal("The agent's client closed the connection.", result.Reason);
            // Far under the approval timeout it would otherwise wait (ApprovalRequest.DefaultTimeout); the time covers the compile too.
            Assert.True(result.ElapsedMs < TestTiming.Scale(30000) && result.ElapsedMs < ApprovalRequest.DefaultTimeout.TotalMilliseconds / 2, "The run waited " + result.ElapsedMs + " ms.");
            Assert.Equal(0, Sent(service, "Delete"));
            Assert.True(withdrawn.IsSet);
        }

        [Fact]
        public void The_client_is_told_the_run_waits_for_approval()
        {
            var waits = new List<BridgeWait>();
            var service = Service();

            Run(Script(Send(Category.DataWrite)), DevWithApproval(Category.DataWrite), service, r =>
            {
                r.OnWaiting = waits.Add;
                r.Approve = new Asker(service, true).Ask;
            });

            Assert.Equal(new[] { BridgeWait.Approval }, waits);
        }

        [Fact]
        public void The_question_names_the_connection_the_script_the_request_and_DryRun()
        {
            var service = Service();
            var asker = new Asker(service, true);

            Run(Script(Send(Category.Read), dryRun: true), DevWithApproval(Category.Read), service, r => r.Approve = asker.Ask);

            var asked = asker.Asked.Single();
            Assert.Equal("Contoso Dev (dev)", asked.Connection);
            Assert.Equal("Recalculate.cs", asked.ScriptFile);
            Assert.Equal(Path.Combine(_repo, "Recalculate.cs"), asked.ScriptPath);
            Assert.Equal("Retrieve account " + Missing, asked.Request);
            Assert.True(asked.DryRun);
            Assert.Equal(ApprovalRequest.DefaultTimeout, asked.Timeout);
        }

        // Spec 6.5: DryRun never sends a write, so a simulated one goes without asking; a read is still sent, so it asks.
        [Theory]
        [InlineData(Category.DataWrite)]
        [InlineData(Category.MetadataWrite)]
        [InlineData(Category.Solution)]
        [InlineData(Category.CustomAPI)]
        [InlineData(Category.Unknown)]
        public void A_write_DryRun_simulates_is_let_through_without_asking(Category category)
        {
            var service = Service();
            var asker = new Asker(service, false);

            var result = Run(Script(Send(category), dryRun: true), DevWithApproval(category), service, r => r.Approve = asker.Ask);

            Assert.Equal(RunStatus.Success, result.Status);
            Assert.Empty(asker.Asked);
            Assert.Equal(0, Sent(service, MessageOf(category)));
            Assert.DoesNotContain(result.Log, l => l.StartsWith("Waiting for approval"));
        }

        [Fact]
        public void One_answer_covers_its_category_for_the_rest_of_the_run_and_each_category_asks_once()
        {
            var service = Service();
            var asker = new Asker(service, true);
            var body = Send(Category.DataWrite) + " " + Send(Category.DataWrite) + " " + Send(Category.CustomAPI) + " " + Send(Category.DataWrite) + " " + Send(Category.CustomAPI);

            var result = Run(Script(body), DevWithApproval(Category.DataWrite, Category.CustomAPI), service, r => r.Approve = asker.Ask);

            Assert.Equal(RunStatus.Success, result.Status);
            Assert.Equal(new[] { Category.DataWrite, Category.CustomAPI }, asker.Asked.Select(a => a.Category));
            Assert.Equal(new[] { 0, 2 }, asker.SentBefore);
            Assert.Equal(3, Sent(service, "Delete"));
            Assert.Equal(2, Sent(service, Api));
        }

        [Fact]
        public void Two_requests_of_one_category_sent_at_once_get_one_question()
        {
            var service = Service();
            var asked = 0;
            var both = "var a = System.Threading.Tasks.Task.Run(() => { " + Send(Category.DataWrite) + " }); var b = System.Threading.Tasks.Task.Run(() => { " + Send(Category.DataWrite) + " });"
                + " System.Threading.Tasks.Task.WaitAll(a, b);";

            var result = Run(Script(both), DevWithApproval(Category.DataWrite), service, r => r.Approve = (question, token) =>
            {
                Interlocked.Increment(ref asked);
                return Task.Delay(300).ContinueWith(_ => true); // both requests wait meanwhile
            });

            Assert.Equal(RunStatus.Success, result.Status);
            Assert.Equal(1, asked);
            Assert.Equal(2, Sent(service, "Delete"));
            Assert.Single(result.Log, l => l.StartsWith("Waiting for approval"));
        }

        [Fact]
        public void An_approval_from_the_steps_holds_in_the_cleanup()
        {
            var service = Service();
            var asker = new Asker(service, true);

            var result = Run(Script(Send(Category.DataWrite), cleanup: Send(Category.DataWrite)), DevWithApproval(Category.DataWrite), service, r => r.Approve = asker.Ask);

            Assert.Equal(RunStatus.Success, result.Status);
            Assert.Single(asker.Asked);
            Assert.Equal(2, Sent(service, "Delete"));
        }

        [Fact]
        public void A_category_refused_in_the_steps_is_not_asked_again_in_the_cleanup()
        {
            var service = Service();
            var asker = new Asker(service, false);

            var result = Run(Script(Send(Category.DataWrite), cleanup: Send(Category.DataWrite)), DevWithApproval(Category.DataWrite), service, r => r.Approve = asker.Ask);

            Assert.Equal(RunStatus.Blocked, result.Status);
            Assert.Single(asker.Asked);
            Assert.Equal(StepStatus.Blocked, result.Cleanup.Status);
            Assert.Equal(0, Sent(service, "Delete"));
        }

        // Spec 7.3, 7.5: a Bridge Custom API override wins over the Approval cell.
        [Theory]
        [InlineData(ApiOverride.Inherit, 1, RunStatus.Success)]
        [InlineData(ApiOverride.Allow, 0, RunStatus.Success)]
        [InlineData(ApiOverride.Deny, 0, RunStatus.Blocked)]
        public void A_Bridge_Custom_API_override_decides_whether_its_Approval_cell_asks(ApiOverride value, int asks, RunStatus status)
        {
            var service = Service();
            var asker = new Asker(service, true);
            var policy = DevWithApproval(Category.CustomAPI);
            policy.SetOverride(Api, RunMode.Bridge, value);

            var result = Run(Script(Send(Category.CustomAPI)), policy, service, r => r.Approve = asker.Ask);

            Assert.Equal(status, result.Status);
            Assert.Equal(asks, asker.Asked.Count);
            Assert.Equal(status == RunStatus.Success ? 1 : 0, Sent(service, Api));
        }

        // Spec 7.3: a batch is checked whole before any of its requests leaves; the approval comes first, a Deny inside blocks it unasked.
        [Fact]
        public void A_batch_asks_for_its_Approval_requests_before_any_of_them_leaves()
        {
            var service = Service();
            var asker = new Asker(service, true);
            var batch = "var batch = new ExecuteMultipleRequest { Settings = new ExecuteMultipleSettings { ContinueOnError = true, ReturnResponses = true }, Requests = new OrganizationRequestCollection() };"
                + " batch.Requests.Add(" + RequestOf(Category.Read) + "); batch.Requests.Add(" + RequestOf(Category.DataWrite) + ");"
                + " ctx.Service.Execute(batch);";

            var approved = Run(Script(batch), DevWithApproval(Category.DataWrite), service, r => r.Approve = asker.Ask);

            Assert.Equal(RunStatus.Success, approved.Status);
            Assert.Equal(0, asker.SentBefore.Single());
            Assert.Equal("Delete account " + Missing + " inside ExecuteMultiple", asker.Asked.Single().Request);
            Assert.Equal(1, Sent(service, "ExecuteMultiple"));

            var denied = DevWithApproval(Category.DataWrite);
            denied.Set(Category.Read, RunMode.Bridge, GridValue.Deny);
            var other = new Asker(service, true);
            var blocked = Run(Script(batch), denied, service, r => r.Approve = other.Ask);

            Assert.Equal(RunStatus.Blocked, blocked.Status);
            Assert.Equal(BlockLayer.A, blocked.Blocked.Layer);
            Assert.Empty(other.Asked);
        }

        [Fact]
        public void With_no_one_to_ask_the_request_is_refused()
        {
            var service = Service();

            var result = Run(Script(Send(Category.DataWrite)), DevWithApproval(Category.DataWrite), service);

            Assert.Equal(RunStatus.Blocked, result.Status);
            Assert.Equal(BlockLayer.Approval, result.Blocked.Layer);
            Assert.Contains("Approval refused: there was no one to ask.", result.Log);
            Assert.Equal(0, Sent(service, "Delete"));
        }

        [Fact]
        public void A_manual_run_is_never_asked()
        {
            var service = Service();
            var asker = new Asker(service, true);

            var result = Run(Script(Send(Category.DataWrite)), DevWithApproval(Category.DataWrite), service, r =>
            {
                r.Mode = RunMode.Manual;
                r.Approve = asker.Ask;
            });

            Assert.Equal(RunStatus.Success, result.Status);
            Assert.Empty(asker.Asked);
        }
    }
}
