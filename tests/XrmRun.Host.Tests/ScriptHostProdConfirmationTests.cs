using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using XrmRun.Core;
using XrmRun.Host.Fake;
using Xunit;

namespace XrmRun.Host.Tests
{
    // Spec 6.2 step 5, 7.4, 10.7: a manual run with real writes on a Prod connection asks for the environment name once compiled and
    // checked, before any step. A wrong name or Cancel ends it Cancelled ("Prod confirmation refused") with its run folder, and
    // nothing sent. Through ScriptHost.Run; every script deletes what it really creates.
    public class ScriptHostProdConfirmationTests : IDisposable
    {
        readonly string _repo = Path.Combine(Path.GetTempPath(), "XrmRunTests", Guid.NewGuid().ToString("N"));
        readonly List<ProdConfirmation> _asked = new List<ProdConfirmation>();

        public ScriptHostProdConfirmationTests() => Directory.CreateDirectory(_repo);

        public void Dispose() => Directory.Delete(_repo, true);

        const string CreateDelete = "var id = ctx.Service.Create(new Entity(\"account\") { [\"name\"] = \"Contoso\" }); ctx.Service.Delete(\"account\", id);";

        static string Script(bool? dryRun, string target = TestScripts.TargetDev) =>
            "using Microsoft.Xrm.Sdk;\nusing XrmRun;\npublic class MigrateAccounts : IScript\n{\n    " + target + "\n"
            + (dryRun == null ? "" : "    const bool DryRun = " + (dryRun.Value ? "true" : "false") + "; // @host\n")
            + "    [Step(1, \"Write\")] public void Write(Ctx ctx) { ctx.Log(\"step ran\"); " + CreateDelete + " }\n"
            + "    [Cleanup] public void Clean(Ctx ctx) { ctx.Log(\"cleanup ran\"); }\n}";

        static LayerAPolicy Prod() => LayerAPolicy.Defaults(EnvironmentTag.Prod).ConfirmedAs(EnvironmentTag.Prod);

        // answer: what the user types, null for Cancel; noDialog: the caller gives no way to ask.
        RunResult Run(string source, LayerAPolicy policy, RecordingOrganizationService service, string answer, bool noDialog = false, int? step = null, CustomApiCache apis = null)
        {
            var request = new RunRequest(source, _repo)
            {
                Alias = "dev", Service = service, Policy = policy, ConnectionName = "Contoso Prod", WebUrl = "https://contoso.crm4.example/", Step = step,
                ScriptPath = Path.Combine(_repo, "scripts", "MigrateAccounts.cs"), CustomApis = apis
            };
            if (!noDialog) request.ConfirmProd = confirmation => { _asked.Add(confirmation); return answer; };
            var run = Task.Run(() => ScriptHost.Run(request));
            Assert.True(run.Wait(TimeSpan.FromSeconds(30)), "The run did not end within 30 s.");
            Assert.Empty(run.Result.CompileErrors);
            return run.Result;
        }

        static JObject RunJson(RunResult result) => JObject.Parse(File.ReadAllText(Path.Combine(result.RunFolder, "run.json")));

        // The fake's made-up customapi rows: an override of an API no longer among them is not counted (it does nothing).
        [Fact]
        public void The_summary_leaves_out_overrides_of_APIs_no_longer_in_the_connection()
        {
            var store = new InMemoryOrganizationService().AddSampleCustomApis();
            var policy = Prod();
            policy.SetOverride("contoso_RecalculateScore", RunMode.Manual, ApiOverride.Allow);
            policy.SetOverride("contoso_RemovedLastWeek", RunMode.Manual, ApiOverride.Deny);

            Run(Script(dryRun: false), policy, new RecordingOrganizationService(store), null, apis: new CustomApiCache(store));

            Assert.EndsWith(" Custom API overrides: 1 Allow.", Assert.Single(_asked).Summary);
        }

        // The list is read for the confirmation only: a run that needs none reads it only when a message the SDK doesn't list asks.
        [Fact]
        public void A_run_that_needs_no_confirmation_does_not_read_the_Custom_API_list()
        {
            var apiSource = new RecordingOrganizationService(new InMemoryOrganizationService().AddSampleCustomApis());

            Run(Script(dryRun: true), Prod(), TestTarget.Service(), null, apis: new CustomApiCache(apiSource));

            Assert.Empty(apiSource.Requests);
            Assert.Empty(_asked);
        }

        [Fact]
        public void The_right_name_lets_the_run_go_on()
        {
            var service = TestTarget.Service();

            var result = Run(Script(dryRun: false), Prod(), service, "contoso");

            Assert.Equal(RunStatus.Success, result.Status);
            Assert.Equal(2, service.Requests.Count);
            var asked = Assert.Single(_asked);
            Assert.Equal("Contoso Prod", asked.ConnectionName);
            Assert.Equal("https://contoso.crm4.example/", asked.WebUrl);
            Assert.Equal("MigrateAccounts", asked.ScriptName);
            Assert.Equal("contoso", asked.ExpectedName);
            Assert.Contains("Data write", asked.Summary);
        }

        [Theory]
        [InlineData("contoso-dev")]
        [InlineData("Contoso")]
        [InlineData(null)] // Cancel
        public void A_wrong_name_or_Cancel_ends_the_run_Cancelled_before_any_step(string answer)
        {
            var service = TestTarget.Service();

            var result = Run(Script(dryRun: false), Prod(), service, answer);

            Assert.Equal(RunStatus.Cancelled, result.Status);
            Assert.Equal(ProdConfirmation.RefusedReason, result.Message);
            Assert.Equal("Cancelled: Prod confirmation refused", result.Summary());
            Assert.Empty(service.Requests);
            Assert.DoesNotContain("step ran", result.Log);
            Assert.DoesNotContain("cleanup ran", result.Log);
            Assert.Contains(result.Log, line => line.StartsWith("Prod confirmation refused"));
            Assert.Equal(StepStatus.Skipped, Assert.Single(result.Steps).Status);
            var json = RunJson(result);
            Assert.Equal("Cancelled", (string)json["status"]);
            Assert.Equal("Prod confirmation refused", (string)json["reason"]);
            Assert.Equal("Skipped", (string)json["steps"][0]["status"]);
            Assert.True(File.ReadAllText(Path.Combine(result.RunFolder, "log.txt")).Contains("Prod confirmation refused"));
        }

        [Fact]
        public void Without_a_way_to_ask_the_run_is_refused()
        {
            var service = TestTarget.Service();

            var result = Run(Script(dryRun: false), Prod(), service, null, noDialog: true);

            Assert.Equal(RunStatus.Cancelled, result.Status);
            Assert.Equal(ProdConfirmation.RefusedReason, result.Message);
            Assert.Empty(service.Requests);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(null)] // Prod: DryRun true when the script leaves it out (spec 4.3)
        public void A_DryRun_run_on_Prod_is_not_asked(bool? dryRun)
        {
            var result = Run(Script(dryRun), Prod(), TestTarget.Service(), null);

            Assert.Equal(RunStatus.Success, result.Status);
            Assert.Empty(_asked);
        }

        [Theory]
        [InlineData(EnvironmentTag.Dev)]
        [InlineData(EnvironmentTag.UAT)]
        [InlineData(EnvironmentTag.Sandbox)]
        [InlineData(EnvironmentTag.Other)]
        public void A_run_off_Prod_is_not_asked(EnvironmentTag tag)
        {
            var policy = LayerAPolicy.Defaults(tag).ConfirmedAs(tag);

            var result = Run(Script(dryRun: false), policy, TestTarget.Service(), null);

            Assert.Equal(RunStatus.Success, result.Status);
            Assert.Empty(_asked);
        }

        [Fact]
        public void An_unconfirmed_Prod_guess_is_asked_too()
        {
            var service = TestTarget.Service();

            var result = Run(Script(dryRun: false), LayerAPolicy.Defaults(EnvironmentTag.Prod), service, null);

            Assert.Equal(RunStatus.Cancelled, result.Status);
            Assert.Single(_asked);
            Assert.Empty(service.Requests);
        }

        [Fact]
        public void One_step_run_is_asked_too()
        {
            var result = Run(Script(dryRun: false), Prod(), TestTarget.Service(), null, step: 1);

            Assert.Equal(RunStatus.Cancelled, result.Status);
            Assert.Single(_asked);
        }

        // Spec 6.2: the TargetEnv check (step 4) comes before the confirmation (step 5); a run it blocks is never asked.
        [Fact]
        public void A_run_blocked_by_TargetEnv_is_not_asked()
        {
            var result = Run(Script(dryRun: false, target: "const string TargetEnv = \"prod\"; // @host"), Prod(), TestTarget.Service(), "contoso");

            Assert.Equal(RunStatus.Blocked, result.Status);
            Assert.Empty(_asked);
        }
    }
}
