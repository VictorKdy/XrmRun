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
    // Spec 4.3 (Cleanup host const), 4.4, 5 (ctx.Run inside Cleanup), 6.2 step 7, 6.7, 8.4 through ScriptHost.Run. Every script
    // deletes what it really creates, so the same tests can run against a real environment.
    public class ScriptHostCleanupTests : IDisposable
    {
        readonly string _repo = Path.Combine(Path.GetTempPath(), "XrmRunTests", Guid.NewGuid().ToString("N"));

        public ScriptHostCleanupTests() => Directory.CreateDirectory(_repo);

        public void Dispose() => Directory.Delete(_repo, true);

        // The script logs "cancel now" when it wants the user to click Cancel: the test cancels from the log callback, on the run's
        // thread. Each "cancel now" is one click.
        RunResult Run(string source, RecordingOrganizationService service = null, RunCancel cancel = null, int? step = null, Action<CleanupResult> onCleanup = null)
        {
            cancel = cancel ?? new RunCancel();
            var request = new RunRequest(TestScripts.TargetingDev(source), _repo)
            {
                Alias = "dev",
                Service = service ?? TestTarget.Service(),
                Cancel = cancel,
                Step = step,
                OnLog = line => { if (line == "cancel now") cancel.Cancel(); },
                OnCleanup = onCleanup
            };
            var run = Task.Run(() => ScriptHost.Run(request));
            Assert.True(run.Wait(TestTiming.Hung), "The run did not end.");
            return run.Result;
        }

        static JObject RunJson(RunResult result) => JObject.Parse(File.ReadAllText(Path.Combine(result.RunFolder, "run.json")));

        static string[] Steps(RunResult result) => result.Steps.Select(s => s.Number + " " + s.Status).ToArray();

        const string LogRun = @"ctx.Log(""cleanup · "", ctx.Run.Status, "" · steps "", string.Join("","", ctx.Run.CompletedSteps), "" · checkpoint "", ctx.Run.LastCheckpoint ?? ""none"");";

        static string Script(string stepOne = "", string cleanup = LogRun, string mode = null, string stepTwo = "", string targetEnv = "dev") => @"
using System;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using XrmRun;

public class Outbox : IScript
{
    const string TargetEnv = """ + targetEnv + @"""; // @host
    " + (mode == null ? "" : "const string Cleanup = \"" + mode + "\"; // @host options=Always|OnSuccess|Never") + @"
    const bool DryRun = false; // @host
    [Step(1, ""Load"")] public void Load(Ctx ctx) { " + stepOne + @" }
    [Step(2, ""Write"")] public void Write(Ctx ctx) { ctx.Log(""step 2 ran""); " + stepTwo + @" }
    [Cleanup] public void Clean(Ctx ctx) { " + cleanup + @" }
}";

        [Fact]
        public void Cleanup_runs_after_the_steps_by_default_and_sees_the_run_so_far()
        {
            var result = Run(Script(stepOne: @"ctx.Checkpoint(""loaded"");"));

            Assert.Equal(RunStatus.Success, result.Status);
            Assert.Equal("cleanup · Success · steps 1,2 · checkpoint loaded", result.Log.Last());
            Assert.True(result.Log.ToList().IndexOf("step 2 ran") < result.Log.ToList().IndexOf(result.Log.Last()));
            Assert.Equal(CleanupMode.Always, result.Cleanup.Mode);
            Assert.Equal(StepStatus.Success, result.Cleanup.Status);
            var cleanup = (JObject)RunJson(result)["cleanup"];
            Assert.Equal("Always", (string)cleanup["mode"]);
            Assert.Equal("Success", (string)cleanup["status"]);
            Assert.Null(cleanup["besideSurvivingScript"]);
            Assert.False(result.Cleanup.BesideSurvivingScript);
        }

        [Theory]
        [InlineData("Always", RunStatus.Success, true)]
        [InlineData("Always", RunStatus.Failed, true)]
        [InlineData("Always", RunStatus.Cancelled, true)]
        [InlineData("OnSuccess", RunStatus.Success, true)]
        [InlineData("OnSuccess", RunStatus.Failed, false)]
        [InlineData("OnSuccess", RunStatus.Cancelled, false)]
        [InlineData("Never", RunStatus.Success, false)]
        [InlineData("Never", RunStatus.Failed, false)]
        [InlineData("Never", RunStatus.Cancelled, false)]
        public void The_Cleanup_const_decides_whether_cleanup_runs_and_the_run_keeps_its_status(string mode, RunStatus status, bool runs)
        {
            var stepOne = status == RunStatus.Failed ? @"ctx.Fail(""No legacy accounts"");" : status == RunStatus.Cancelled ? @"ctx.Log(""cancel now""); ctx.CheckCancel();" : "";

            var result = Run(Script(stepOne, mode: mode));

            Assert.Equal(status, result.Status);
            Assert.Equal(runs, result.Log.Any(l => l.StartsWith("cleanup · ")));
            if (runs) Assert.Contains("cleanup · " + status + " · steps " + (status == RunStatus.Success ? "1,2" : "") + " · checkpoint none", result.Log);
            Assert.Equal(runs ? StepStatus.Success : StepStatus.Skipped, result.Cleanup.Status);
            Assert.Equal(mode, (string)RunJson(result)["cleanup"]["mode"]);
        }

        const string CreateTwo = @"ctx.Service.Create(new Entity(""account"") { [""name""] = ""Contoso"" }); ctx.Service.Create(new Entity(""account"") { [""name""] = ""Fabrikam"" });";

        [Fact]
        public void DeleteTracked_in_the_cleanup_deletes_the_records_created_before_a_failed_step()
        {
            var service = TestTarget.Service();

            var result = Run(Script(CreateTwo, cleanup: "ctx.DeleteTracked();", stepTwo: @"ctx.Fail(""Outbox not found"");"), service);

            Assert.Equal(RunStatus.Failed, result.Status);
            Assert.Equal("Outbox not found", result.Message);
            Assert.Equal(new[] { "1 Success", "2 Failed" }, Steps(result));
            Assert.Equal(StepStatus.Success, result.Cleanup.Status);
            var created = service.Requests.OfType<Microsoft.Xrm.Sdk.Messages.CreateRequest>().Count();
            var deleted = service.Requests.OfType<Microsoft.Xrm.Sdk.Messages.DeleteRequest>().Count();
            Assert.Equal(2, created);
            Assert.Equal(2, deleted);
            Assert.Equal(2, result.Writes.Count(w => w.Message == "Delete" && !w.Simulated));
        }

        [Fact]
        public void A_cleanup_that_fails_keeps_the_original_status_and_is_reported()
        {
            var result = Run(Script(@"ctx.Fail(""No legacy accounts"");", cleanup: @"throw new InvalidOperationException(""Folder is locked"");"));

            Assert.Equal(RunStatus.Failed, result.Status);
            Assert.Equal("No legacy accounts", result.Message);
            Assert.Equal(StepStatus.Failed, result.Cleanup.Status);
            Assert.Contains("Cleanup failed: InvalidOperationException: Folder is locked", result.Log);
            var errors = (JArray)RunJson(result)["errors"];
            Assert.Equal(2, errors.Count);
            Assert.Equal(1, (int)errors[0]["step"]);
            Assert.Null(errors[0]["cleanup"]);
            Assert.Equal("Folder is locked", (string)errors[1]["message"]);
            Assert.Equal(JTokenType.Null, errors[1]["step"].Type);
            Assert.True((bool)errors[1]["cleanup"]);
            Assert.Equal("System.InvalidOperationException", (string)errors[1]["exception"]);
            Assert.Equal("Failed", (string)RunJson(result)["cleanup"]["status"]);
        }

        [Fact]
        public void A_cleanup_that_fails_after_steps_that_all_passed_fails_the_run()
        {
            var result = Run(Script(cleanup: @"ctx.Fail(""Folder is locked"");"));

            Assert.Equal(RunStatus.Failed, result.Status);
            Assert.Equal("Cleanup failed: Folder is locked", result.Message);
            Assert.Equal(new[] { "1 Success", "2 Success" }, Steps(result));
            var error = Assert.Single(result.Errors);
            Assert.True(error.Cleanup);
            Assert.Null(error.Step);
        }

        [Fact]
        public void A_second_Cleanup_method_is_a_compile_error_on_its_line()
        {
            var result = Run(@"
using XrmRun;

public class Outbox : IScript
{
    [Step(1, ""Load"")] public void Load(Ctx ctx) { }
    [Cleanup] public void Clean(Ctx ctx) { }
    [Cleanup] public void CleanAgain(Ctx ctx) { }
}");

            Assert.Equal(RunStatus.CompileError, result.Status);
            var error = Assert.Single(result.CompileErrors);
            Assert.Equal("XR0002", error.Code);
            Assert.Equal(8, error.Line);
            Assert.Contains("at most one [Cleanup]", error.Message);
        }

        [Fact]
        public void A_Cleanup_method_with_a_wrong_signature_is_a_compile_error()
        {
            var result = Run(@"
using XrmRun;

public class Outbox : IScript
{
    [Step(1, ""Load"")] public void Load(Ctx ctx) { }
    [Cleanup] public bool Clean(Ctx ctx) { return true; }
}");

            Assert.Equal(RunStatus.CompileError, result.Status);
            var error = Assert.Single(result.CompileErrors);
            Assert.Equal("XR0002", error.Code);
            Assert.Equal(7, error.Line);
            Assert.Equal("The cleanup must be declared public void Clean(Ctx ctx).", error.Message);
        }

        [Fact]
        public void After_a_Cancel_the_cleanup_still_sends_requests_and_deletes_what_the_steps_created()
        {
            var service = TestTarget.Service();
            var cancel = new RunCancel();
            var cleanupStarted = false;
            cancel.CleanupStarted += () => cleanupStarted = true;

            var result = Run(Script(CreateTwo + @" ctx.Checkpoint(""created""); ctx.Log(""cancel now""); ctx.CheckCancel();", cleanup: LogRun + " ctx.DeleteTracked();"), service, cancel);

            Assert.Equal(RunStatus.Cancelled, result.Status);
            Assert.Equal(new[] { "1 Cancelled", "2 Skipped" }, Steps(result));
            Assert.True(cleanupStarted);
            Assert.Contains("cleanup · Cancelled · steps  · checkpoint created", result.Log);
            Assert.Equal(StepStatus.Success, result.Cleanup.Status);
            Assert.Equal(2, service.Requests.OfType<Microsoft.Xrm.Sdk.Messages.DeleteRequest>().Count());
        }

        [Fact]
        public void A_Cancel_during_the_cleanup_stops_it_at_its_next_safe_point()
        {
            var service = TestTarget.Service();

            var result = Run(Script(@"ctx.Log(""cancel now""); ctx.CheckCancel();",
                cleanup: @"ctx.Log(""cancel now""); ctx.Service.Create(new Entity(""account"") { [""name""] = ""Northwind"" });"), service);

            Assert.Equal(RunStatus.Cancelled, result.Status);
            Assert.Equal(StepStatus.Cancelled, result.Cleanup.Status);
            Assert.Empty(service.Requests);
            Assert.Contains("Cleanup cancelled.", result.Log);
        }

        [Fact]
        public void A_Cancel_during_the_cleanup_of_steps_that_passed_ends_the_run_Cancelled()
        {
            var result = Run(Script(cleanup: @"ctx.Log(""cancel now""); ctx.CheckCancel();"));

            Assert.Equal(RunStatus.Cancelled, result.Status);
            Assert.Equal(new[] { "1 Success", "2 Success" }, Steps(result));
            Assert.Equal(StepStatus.Cancelled, result.Cleanup.Status);
            Assert.Equal("Cleanup cancelled.", result.Message);
        }

        // Force stop is offered after this delay (10 s in XrmRun); the test clicks it as soon as it is offered.
        static RunCancel ForceStopWhenOffered()
        {
            var cancel = new RunCancel(TimeSpan.FromMilliseconds(100));
            cancel.ForceStopAvailable += () => cancel.ForceStop();
            return cancel;
        }

        [Fact]
        public void After_a_Force_stop_the_cleanup_still_runs_and_reads_how_far_the_run_got()
        {
            var service = TestTarget.Service();

            var result = Run(Script(CreateTwo + @" ctx.Checkpoint(""created""); ctx.Log(""cancel now""); long n = 0; while (true) n++;", cleanup: LogRun + " ctx.DeleteTracked();"),
                service, ForceStopWhenOffered());

            Assert.Equal(RunStatus.Cancelled, result.Status);
            Assert.Contains("may have stopped in the middle of a write", result.Message);
            Assert.Contains("cleanup · Cancelled · steps  · checkpoint created", result.Log);
            Assert.Equal(StepStatus.Success, result.Cleanup.Status);
            Assert.Equal(2, service.Requests.OfType<Microsoft.Xrm.Sdk.Messages.DeleteRequest>().Count());
        }

        [Fact]
        public void The_Force_stop_of_a_Cancel_during_the_steps_is_not_offered_during_the_cleanup()
        {
            // The steps stop at once and the cleanup outlasts the delay by a second: an offer would come during the cleanup. (With a 100 ms
            // delay, a busy machine could reach the offer before the cleanup started.)
            var offered = 0;
            // Scaled (XRMRUN_TEST_TIME_SCALE): on a slow machine the steps' stop alone may take over a second.
            var cancel = new RunCancel(TimeSpan.FromMilliseconds(TestTiming.Scale(3000)));
            cancel.ForceStopAvailable += () => { offered++; cancel.ForceStop(); };

            var result = Run(Script(@"ctx.Log(""cancel now""); ctx.CheckCancel();", cleanup: @"System.Threading.Thread.Sleep(" + TestTiming.Scale(4000) + @"); ctx.Log(""cleanup done"");"), cancel: cancel);

            Assert.Equal(RunStatus.Cancelled, result.Status);
            Assert.Equal(0, offered);
            Assert.Contains("cleanup done", result.Log);
            Assert.Equal(StepStatus.Success, result.Cleanup.Status);
        }

        [Fact]
        public void A_cleanup_that_will_not_stop_can_be_Force_stopped_too()
        {
            var result = Run(Script(@"ctx.Log(""cancel now""); ctx.CheckCancel();", cleanup: @"ctx.Log(""cancel now""); long n = 0; while (true) n++;"), cancel: ForceStopWhenOffered());

            Assert.Equal(RunStatus.Cancelled, result.Status);
            Assert.Equal(StepStatus.Cancelled, result.Cleanup.Status);
            Assert.Contains(result.Log, l => l.StartsWith("Force stop in the cleanup."));
            Assert.Equal("Cancelled", (string)RunJson(result)["cleanup"]["status"]);
        }

        [Fact]
        public void After_a_blocked_step_the_cleanup_can_still_delete_and_an_Unknown_message_is_still_refused()
        {
            var service = TestTarget.Service();

            var result = Run(Script(CreateTwo + @" ctx.Service.Execute(new OrganizationRequest(""new_Mystery""));",
                cleanup: @"ctx.DeleteTracked(); ctx.Service.Execute(new OrganizationRequest(""new_Other""));"), service);

            Assert.Equal(RunStatus.Blocked, result.Status);
            Assert.Contains("new_Mystery", result.Message);
            Assert.Equal(2, service.Requests.OfType<Microsoft.Xrm.Sdk.Messages.DeleteRequest>().Count());
            Assert.Equal(StepStatus.Blocked, result.Cleanup.Status);
            Assert.Contains(result.Log, l => l.StartsWith("Cleanup blocked: ") && l.Contains("new_Other"));
            Assert.DoesNotContain(service.Requests, r => r.RequestName.StartsWith("new_"));
        }

        [Fact]
        public void A_run_refused_before_its_steps_skips_the_cleanup()
        {
            var result = Run(Script(targetEnv: "prod"));

            Assert.Equal(RunStatus.Blocked, result.Status);
            Assert.DoesNotContain(result.Log, l => l.StartsWith("cleanup · "));
            Assert.Equal(StepStatus.Skipped, result.Cleanup.Status);
        }

        [Fact]
        public void A_one_step_run_runs_the_cleanup_too()
        {
            var result = Run(Script(), step: 2);

            Assert.Equal(RunStatus.Success, result.Status);
            Assert.Contains("cleanup · Success · steps 2 · checkpoint none", result.Log);
        }

        [Fact]
        public void The_cleanup_status_is_reported_live()
        {
            var seen = new System.Collections.Concurrent.ConcurrentQueue<string>();

            Run(Script(), onCleanup: c => seen.Enqueue(c.Mode + " " + c.Status));

            Assert.Equal(new[] { "Always Pending", "Always Running", "Always Success" }, seen);
        }

        [Fact]
        public void The_state_is_saved_after_the_cleanup()
        {
            Run(Script(@"ctx.State[""outboxId""] = ""A-1"";", cleanup: @"ctx.State.Remove(""outboxId""); ctx.State[""cleaned""] = true;"));

            var state = JObject.Parse(File.ReadAllText(Path.Combine(_repo, ".xrmrun", "runs", "Untitled", "state@dev.json")));
            Assert.Null(state["outboxId"]);
            Assert.True((bool)state["cleaned"]);
        }

        [Fact]
        public void ReadCleanup_gives_the_cleanup_of_a_source_Pending_with_its_mode_even_when_it_does_not_compile()
        {
            var cleanup = ScriptHost.ReadCleanup(Script(mode: "OnSuccess", stepTwo: "int x = "), EnvironmentTag.Dev);

            Assert.Equal(CleanupMode.OnSuccess, cleanup.Mode);
            Assert.Equal(StepStatus.Pending, cleanup.Status);
            Assert.Equal(CleanupMode.Always, ScriptHost.ReadCleanup(Script(), EnvironmentTag.Dev).Mode);
        }

        [Fact]
        public void ReadCleanup_of_a_source_without_cleanup_is_null()
        {
            Assert.Null(ScriptHost.ReadCleanup(Script().Replace("[Cleanup]", ""), EnvironmentTag.Dev));
            Assert.Null(ScriptHost.ReadCleanup("public class Plain { }", EnvironmentTag.Dev));
        }

        [Fact]
        public void A_script_without_cleanup_reports_none()
        {
            var result = Run(Script().Replace("[Cleanup]", ""));

            Assert.Equal(RunStatus.Success, result.Status);
            Assert.Null(result.Cleanup);
        }
    }
}
