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
    // Spec 4.3: on a Prod-tagged connection, the host consts a script leaves out default to DryRun true, Cleanup Never and
    // TrackChanges false; a value the script sets still wins (Layer B chooses within Layer A). Through ScriptHost.Run. Every script
    // deletes what it really creates.
    public class ScriptHostTagTests : IDisposable
    {
        readonly string _repo = Path.Combine(Path.GetTempPath(), "XrmRunTests", Guid.NewGuid().ToString("N"));

        public ScriptHostTagTests() => Directory.CreateDirectory(_repo);

        public void Dispose() => Directory.Delete(_repo, true);

        const string CreateUpdateDelete = @"
        var id = ctx.Service.Create(new Entity(""account"") { [""name""] = ""Contoso"" });
        ctx.Service.Update(new Entity(""account"", id) { [""name""] = ""Contoso Ltd"" });
        ctx.Service.Delete(""account"", id);";

        RunResult Run(EnvironmentTag? tag, string consts = "", string body = "", RecordingOrganizationService service = null)
        {
            var source = "using System;\nusing Microsoft.Xrm.Sdk;\nusing XrmRun;\n"
                + "public class Outbox : IScript\n{\n    " + TestScripts.TargetDev + "\n" + consts
                + "    [Step(1, \"Write\")] public void Write(Ctx ctx) { " + body + " }\n"
                + "    [Cleanup] public void Clean(Ctx ctx) { ctx.Log(\"cleanup ran\"); }\n}";
            // Real writes on Prod need the confirmation (spec 6.2 step 5): the user types the right name here.
            var request = new RunRequest(source, _repo) { Alias = "dev", Service = service ?? TestTarget.Service(), ConfirmProd = confirmation => confirmation.ExpectedName };
            if (tag != null) request.Policy = LayerAPolicy.Defaults(tag.Value);
            var run = Task.Run(() => ScriptHost.Run(request));
            Assert.True(run.Wait(TimeSpan.FromSeconds(30)), "The run did not end within 30 s.");
            Assert.True(run.Result.Status == RunStatus.Success, run.Result.Summary() + string.Join(" | ", run.Result.CompileErrors));
            return run.Result;
        }

        static JObject HostParams(RunResult result) => (JObject)JObject.Parse(File.ReadAllText(Path.Combine(result.RunFolder, "params.json")))["host"];

        static string[] TrackedActions(RunResult result) =>
            JArray.Parse(File.ReadAllText(Path.Combine(result.RunFolder, "tracked.json"))).Select(e => (string)e["action"]).ToArray();

        [Fact]
        public void On_Prod_a_script_that_omits_them_gets_DryRun_true_Cleanup_Never_and_TrackChanges_false()
        {
            var service = TestTarget.Service();

            var result = Run(EnvironmentTag.Prod, body: CreateUpdateDelete, service: service);

            var host = HostParams(result);
            Assert.True((bool)host["DryRun"]);
            Assert.Equal("Never", (string)host["Cleanup"]);
            Assert.False((bool)host["TrackChanges"]);
            Assert.Empty(service.Requests); // DryRun: the writes were simulated
            Assert.DoesNotContain("cleanup ran", result.Log);
            Assert.Equal(CleanupMode.Never, result.Cleanup.Mode);
            Assert.Equal(StepStatus.Skipped, result.Cleanup.Status);
        }

        [Fact]
        public void On_Prod_with_real_writes_an_update_keeps_no_old_values_unless_the_script_asks()
        {
            var service = TestTarget.Service();

            var result = Run(EnvironmentTag.Prod, "    const bool DryRun = false; // @host\n", CreateUpdateDelete, service);

            Assert.Equal(new[] { "Create", "Update", "Delete" }, service.Requests.Select(r => r.RequestName));
            Assert.Equal(new[] { "Create" }, TrackedActions(result));
        }

        [Fact]
        public void On_Prod_the_values_a_script_sets_still_win()
        {
            var service = TestTarget.Service();
            const string consts = "    const bool DryRun = false; // @host\n"
                + "    const string Cleanup = \"Always\"; // @host options=Always|OnSuccess|Never\n"
                + "    const bool TrackChanges = true; // @host\n";

            var result = Run(EnvironmentTag.Prod, consts, CreateUpdateDelete, service);

            var host = HostParams(result);
            Assert.False((bool)host["DryRun"]);
            Assert.Equal("Always", (string)host["Cleanup"]);
            Assert.True((bool)host["TrackChanges"]);
            Assert.Contains("cleanup ran", result.Log);
            Assert.Equal(new[] { "Create", "Update" }, TrackedActions(result));
        }

        [Theory]
        [InlineData(EnvironmentTag.Dev)]
        [InlineData(EnvironmentTag.UAT)]
        [InlineData(EnvironmentTag.Sandbox)]
        [InlineData(EnvironmentTag.Other)]
        [InlineData(null)] // no policy given
        public void Off_Prod_a_script_that_omits_them_gets_DryRun_true_Cleanup_Always_and_TrackChanges_true(EnvironmentTag? tag)
        {
            var result = Run(tag);

            var host = HostParams(result);
            Assert.True((bool)host["DryRun"]);
            Assert.Equal("Always", (string)host["Cleanup"]);
            Assert.True((bool)host["TrackChanges"]);
            Assert.Contains("cleanup ran", result.Log);
        }

        [Fact]
        public void The_Steps_tab_shows_the_Prod_cleanup_default_before_a_run()
        {
            const string source = "public class S : XrmRun.IScript { [XrmRun.Cleanup] public void C(XrmRun.Ctx ctx) { } public void Run(XrmRun.Ctx ctx) { } }";

            Assert.Equal(CleanupMode.Never, ScriptHost.ReadCleanup(source, EnvironmentTag.Prod).Mode);
            Assert.Equal(CleanupMode.Always, ScriptHost.ReadCleanup(source, EnvironmentTag.Dev).Mode);
            Assert.Equal(CleanupMode.Always, ScriptHost.ReadCleanup(source, EnvironmentTag.Other).Mode);
        }
    }
}
