using System;
using System.IO;
using System.Linq;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Messages;
using Newtonsoft.Json.Linq;
using XrmRun.Core;
using XrmRun.Host.Fake;
using Xunit;

namespace XrmRun.Host.Tests
{
    // Spec 7.2 (external-send marker), 6.5 (DryRun), 8.4 (run.json externalSends) through ScriptHost.Run. Messages that act outside
    // Dataverse (emails, AI calls) are flagged in the log, the status line and run.json, real or simulated. A real send uses
    // IssueSend = false, which marks the email sent without delivering it, and deletes its email again.
    public class ScriptHostExternalSendTests : IDisposable
    {
        readonly string _repo = Path.Combine(Path.GetTempPath(), "XrmRunTests", Guid.NewGuid().ToString("N"));

        public ScriptHostExternalSendTests() => Directory.CreateDirectory(_repo);

        public void Dispose() => Directory.Delete(_repo, true);

        RunResult RunScript(string body, RecordingOrganizationService service, bool dryRun, LayerAPolicy policy = null, bool trackChanges = false)
        {
            var source = "using System;\nusing System.Linq;\nusing Microsoft.Xrm.Sdk;\nusing Microsoft.Xrm.Sdk.Messages;\nusing Microsoft.Crm.Sdk.Messages;\nusing XrmRun;\n"
                + "public class S : IScript\n{\n    " + TestScripts.TargetDev + "\n    const bool DryRun = " + (dryRun ? "true" : "false") + "; // @host\n"
                + (trackChanges ? "    const bool TrackChanges = true; // @host\n" : "")
                + "    public void Run(Ctx ctx)\n    {\n" + body + "\n    }\n}";
            var request = new RunRequest(source, _repo) { Alias = "dev", Service = service };
            if (policy != null) request.Policy = policy;
            return ScriptHost.Run(request);
        }

        static JObject RunJson(RunResult result) => JObject.Parse(File.ReadAllText(Path.Combine(result.RunFolder, "run.json")));

        static string LogFile(RunResult result) => File.ReadAllText(Path.Combine(result.RunFolder, "log.txt"));

        const string CreateAndSendEmail = @"
        var email = ctx.Service.Create(new Entity(""email"") { [""subject""] = ""Contoso welcome"" });
        ctx.Log(""email "", email);
        ctx.Service.Execute(new SendEmailRequest { EmailId = email, IssueSend = false, TrackingToken = """" });";

        [Fact]
        public void A_SendEmail_in_DryRun_is_not_sent_and_is_flagged_as_an_email_it_would_send()
        {
            var service = TestTarget.Service();

            var result = RunScript(CreateAndSendEmail, service, dryRun: true);

            Assert.Equal(RunStatus.Success, result.Status);
            Assert.Empty(service.Requests);
            var email = result.Log.Single(l => l.StartsWith("email ")).Substring(6);
            Assert.Contains("[dry-run] SendEmail email " + email + " (DataWrite)", result.Log);
            Assert.Equal("⚠ would send 1 email", result.Log.Last());
            Assert.Equal("Success (writes: 0 real, 2 simulated)", result.Summary());
            var sends = RunJson(result)["externalSends"];
            Assert.Equal(1, (int)sends["count"]);
            var send = (JObject)Assert.Single(sends["list"]);
            Assert.Equal(new[] { "message", "kind", "target", "simulated" }, send.Properties().Select(p => p.Name));
            Assert.Equal("SendEmail", (string)send["message"]);
            Assert.Equal("email", (string)send["kind"]);
            Assert.Equal("email", (string)send["target"]["logicalName"]);
            Assert.Equal(email, (string)send["target"]["id"]);
            Assert.True((bool)send["simulated"]);
        }

        [Fact]
        public void A_real_SendEmail_is_sent_and_flagged_in_the_status_line_the_log_and_run_json()
        {
            var service = TestTarget.Service();

            var result = RunScript(CreateAndSendEmail + @"
        ctx.Service.Delete(""email"", email);", service, dryRun: false);

            Assert.True(result.Status == RunStatus.Success, result.Summary());
            var sent = Assert.Single(service.Requests.OfType<SendEmailRequest>());
            Assert.False(sent.IssueSend);
            Assert.Equal("Success (writes: 3 real, 0 simulated) ⚠ sent 1 email", result.Summary());
            Assert.Equal("⚠ sent 1 email", result.Log.Last());
            Assert.Contains("⚠ sent 1 email", LogFile(result));
            var sends = RunJson(result)["externalSends"];
            Assert.Equal(1, (int)sends["count"]);
            Assert.False((bool)sends["list"][0]["simulated"]);
            Assert.Equal(sent.EmailId.ToString(), (string)sends["list"][0]["target"]["id"]);
        }

        [Fact]
        public void A_Predict_in_DryRun_is_not_sent_answers_empty_and_is_flagged_as_an_AI_call()
        {
            var service = TestTarget.Service();
            var model = new Guid("a1000000-0000-0000-0000-00000000a1a1");

            var result = RunScript(@"
        var response = ctx.Service.Execute(new OrganizationRequest(""Predict"") { [""Target""] = new EntityReference(""msdyn_aimodel"", new Guid(""" + model + @""")) });
        ctx.Log(""response "", response.ResponseName, "" "", response.Results.Count);", service, dryRun: true);

            Assert.Equal(RunStatus.Success, result.Status);
            Assert.Empty(service.Requests);
            Assert.Contains("response Predict 0", result.Log);
            Assert.Equal("⚠ would make 1 AI call", result.Log.Last());
            var send = RunJson(result)["externalSends"]["list"][0];
            Assert.Equal("AI call", (string)send["kind"]);
            Assert.Equal("msdyn_aimodel", (string)send["target"]["logicalName"]);
        }

        [Fact]
        public void The_log_has_one_highlighted_line_per_kind_of_external_send()
        {
            var result = RunScript(@"
        for (var i = 0; i < 3; i++) ctx.Service.Execute(new SendEmailRequest { EmailId = Guid.NewGuid(), IssueSend = true, TrackingToken = """" });
        ctx.Service.Execute(new OrganizationRequest(""Predict"") { [""Target""] = new EntityReference(""msdyn_aimodel"", Guid.NewGuid()) });", TestTarget.Service(), dryRun: true);

            Assert.Equal(new[] { "⚠ would send 3 emails", "⚠ would make 1 AI call" }, result.Log.Where(l => l.StartsWith(ExternalSendKind.Marker)));
            Assert.Equal(4, (int)RunJson(result)["externalSends"]["count"]);
        }

        [Fact]
        public void An_ExecuteAsync_takes_the_category_and_the_marker_of_its_inner_request()
        {
            var service = TestTarget.Service();

            var result = RunScript(@"
        var email = Guid.NewGuid();
        ctx.Log(""email "", email);
        var response = (ExecuteAsyncResponse)ctx.Service.Execute(new ExecuteAsyncRequest { Request = new SendEmailRequest { EmailId = email, IssueSend = true, TrackingToken = """" } });
        ctx.Log(""job "", response.AsyncJobId != Guid.Empty);", service, dryRun: true);

            Assert.True(result.Status == RunStatus.Success, result.Summary());
            Assert.Empty(service.Requests);
            var email = result.Log.Single(l => l.StartsWith("email ")).Substring(6);
            Assert.Contains("[dry-run] SendEmail email " + email + " inside ExecuteAsync (DataWrite)", result.Log);
            Assert.Contains("job True", result.Log);
            Assert.Equal("⚠ would send 1 email", result.Log.Last());
            var write = Assert.Single(result.Writes);
            Assert.Equal("ExecuteAsync", write.Message);
            Assert.Equal(Category.DataWrite, write.Category);
            Assert.Same(ExternalSendKind.Email, write.ExternalSend);
        }

        [Fact]
        public void A_real_ExecuteAsync_is_sent_whole_and_flagged_with_the_kind_of_its_inner_request()
        {
            var service = TestTarget.Service();

            var result = RunScript(@"
        var email = ctx.Service.Create(new Entity(""email"") { [""subject""] = ""Contoso welcome"" });
        ctx.Service.Execute(new ExecuteAsyncRequest { Request = new SendEmailRequest { EmailId = email, IssueSend = false, TrackingToken = """" } });
        ctx.Service.Delete(""email"", email);", service, dryRun: false);

            Assert.True(result.Status == RunStatus.Success, result.Summary());
            Assert.IsType<SendEmailRequest>(Assert.Single(service.Requests.OfType<ExecuteAsyncRequest>()).Request);
            Assert.Equal("Success (writes: 3 real, 0 simulated) ⚠ sent 1 email", result.Summary());
            Assert.Equal("email", (string)RunJson(result)["externalSends"]["list"][0]["target"]["logicalName"]);
        }

        [Fact]
        public void A_real_ExecuteAsync_of_an_update_with_TrackChanges_warns_that_XrmRun_cannot_undo_it()
        {
            var service = TestTarget.Service();

            var result = RunScript(@"
        var id = ctx.Service.Create(new Entity(""account"") { [""name""] = ""Contoso"" });
        ctx.Service.Execute(new ExecuteAsyncRequest { Request = new UpdateRequest { Target = new Entity(""account"", id) { [""name""] = ""Contoso Ltd"" } } });
        ctx.Service.Delete(""account"", id);", service, dryRun: false, trackChanges: true);

            Assert.True(result.Status == RunStatus.Success, result.Summary());
            Assert.Contains(result.Log, l => l.StartsWith("Warning: Update account ") && l.EndsWith(" inside ExecuteAsync runs in the background, so XrmRun can't undo it."));
        }

        [Fact]
        public void An_ExecuteAsync_is_checked_against_Layer_A_by_its_inner_request()
        {
            var policy = LayerAPolicy.Defaults(EnvironmentTag.Dev);
            policy.TagConfirmed = true;
            policy.Grid.Single(r => r.Category == Category.DataWrite).Manual = GridValue.Deny;
            var service = TestTarget.Service();

            var result = RunScript(@"
        ctx.Service.Execute(new ExecuteAsyncRequest { Request = new SendEmailRequest { EmailId = new Guid(""e0000000-0000-0000-0000-00000000e0e0""), IssueSend = true, TrackingToken = """" } });", service, dryRun: false, policy: policy);

            Assert.Equal(RunStatus.Blocked, result.Status);
            Assert.Empty(service.Requests);
            Assert.Equal(Category.DataWrite, result.Blocked.Category);
            Assert.Equal("SendEmail email e0000000-0000-0000-0000-00000000e0e0 inside ExecuteAsync", result.Blocked.Request);
        }

        [Fact]
        public void An_ExecuteAsync_of_a_message_left_Unknown_is_blocked_outside_Dev()
        {
            var service = TestTarget.Service();

            var result = RunScript(@"
        ctx.Service.Execute(new ExecuteAsyncRequest { Request = new ExecuteWorkflowRequest { WorkflowId = Guid.NewGuid(), EntityId = Guid.NewGuid() } });", service, dryRun: false);

            Assert.Equal(RunStatus.Blocked, result.Status);
            Assert.Empty(service.Requests);
            Assert.Equal(Category.Unknown, result.Blocked.Category);
        }

        [Fact]
        public void A_SendEmail_inside_a_simulated_batch_is_flagged()
        {
            var result = RunScript(@"
        var batch = new ExecuteMultipleRequest { Settings = new ExecuteMultipleSettings { ReturnResponses = true }, Requests = new OrganizationRequestCollection() };
        batch.Requests.Add(new SendEmailRequest { EmailId = Guid.NewGuid(), IssueSend = true, TrackingToken = """" });
        batch.Requests.Add(new SendEmailRequest { EmailId = Guid.NewGuid(), IssueSend = true, TrackingToken = """" });
        ctx.Service.Execute(batch);", TestTarget.Service(), dryRun: true);

            Assert.True(result.Status == RunStatus.Success, result.Summary());
            Assert.Equal("⚠ would send 2 emails", result.Log.Last());
        }

        [Fact]
        public void A_run_without_external_sends_has_an_empty_list_and_no_highlighted_line()
        {
            var result = RunScript(@"
        ctx.Service.Create(new Entity(""account"") { [""name""] = ""Contoso"" });", TestTarget.Service(), dryRun: true);

            Assert.DoesNotContain(result.Log, l => l.StartsWith(ExternalSendKind.Marker));
            var sends = RunJson(result)["externalSends"];
            Assert.Equal(0, (int)sends["count"]);
            Assert.Empty(sends["list"]);
        }
    }
}
