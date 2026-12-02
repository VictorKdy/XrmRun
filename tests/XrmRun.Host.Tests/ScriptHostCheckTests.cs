using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using XrmRun.Core;
using Xunit;

namespace XrmRun.Host.Tests
{
    // Spec 5 (ctx.Expect), 6.2, 8.4 (run.json checks) through ScriptHost.Run. The scripts create nothing, so the same tests can run
    // against a real environment.
    public class ScriptHostCheckTests : IDisposable
    {
        readonly string _repo = Path.Combine(Path.GetTempPath(), "XrmRunTests", Guid.NewGuid().ToString("N"));

        public ScriptHostCheckTests() => Directory.CreateDirectory(_repo);

        public void Dispose() => Directory.Delete(_repo, true);

        RunResult Run(string source, int? step = null, Action<IReadOnlyList<StepResult>> onSteps = null)
        {
            var request = new RunRequest(TestScripts.TargetingDev(source), _repo) { Alias = "dev", Service = TestTarget.Service(), Step = step, OnSteps = onSteps };
            var run = Task.Run(() => ScriptHost.Run(request));
            Assert.True(run.Wait(TestTiming.Hung), "The run did not end.");
            return run.Result;
        }

        static JObject RunJson(RunResult result) => JObject.Parse(File.ReadAllText(Path.Combine(result.RunFolder, "run.json")));

        static string[] Steps(RunResult result) => result.Steps.Select(s => s.Number + " " + s.Status).ToArray();

        static string[] JsonChecks(RunResult result) =>
            ((JArray)RunJson(result)["checks"]).Select(c => ((string)c["step"] ?? "null") + (c["cleanup"] == null ? "" : " cleanup") + " " + (string)c["message"] + " " + (bool)c["ok"]).ToArray();

        static string Script(string stepTwo, string cleanup = "ctx.Log(\"cleanup ran\");", string host = "") => @"
using System;
using Microsoft.Xrm.Sdk;
using XrmRun;

public class Outbox : IScript
{
    " + host + @"
    [Step(1, ""Arrange"")] public void Arrange(Ctx ctx) { ctx.Log(""step 1 ran""); }
    [Step(2, ""Assert"")] public void Assert(Ctx ctx) { " + stepTwo + @" }
    [Step(3, ""Report"")] public void Report(Ctx ctx) { ctx.Log(""step 3 ran""); }
    [Cleanup] public void Clean(Ctx ctx) { " + cleanup + @" }
}";

        const string ThreeChecks = @"ctx.Expect(true, ""a child outbox appears""); ctx.Expect(1 + 1 == 3, ""the child targets Outlook""); ctx.Expect(true, ""the child has a folder id"");";

        [Fact]
        public void Checks_that_all_hold_are_logged_and_listed_and_the_run_succeeds()
        {
            var result = Run(Script(@"ctx.Expect(true, ""a child outbox appears""); ctx.Expect(""Outlook"".Length == 7, ""the child targets Outlook"");"));

            Assert.Equal(RunStatus.Success, result.Status);
            Assert.Equal(new[] { "1 Success", "2 Success", "3 Success" }, Steps(result));
            Assert.Contains("✓ a child outbox appears", result.Log);
            Assert.Contains("✓ the child targets Outlook", result.Log);
            Assert.Equal(new[] { "a child outbox appears", "the child targets Outlook" }, result.Steps[1].Checks.Select(c => c.Message));
            Assert.Empty(result.Steps[0].Checks);
            Assert.Equal(new[] { "2 a child outbox appears True", "2 the child targets Outlook True" }, JsonChecks(result));
            Assert.Empty((JArray)RunJson(result)["errors"]);
        }

        [Fact]
        public void A_run_without_checks_has_an_empty_checks_list()
        {
            var result = Run(Script("ctx.Log(\"no checks\");"));

            Assert.Equal(RunStatus.Success, result.Status);
            Assert.Empty((JArray)RunJson(result)["checks"]);
        }

        [Fact]
        public void A_failed_check_goes_on_then_fails_the_step_at_its_end_skips_the_later_steps_and_the_cleanup_still_runs()
        {
            var result = Run(Script(ThreeChecks + @" ctx.Log(""after the checks"");"));

            Assert.Equal(RunStatus.Failed, result.Status);
            Assert.Equal("1 of 3 checks failed: the child targets Outlook", result.Message);
            Assert.Equal(new[] { "1 Success", "2 Failed", "3 Skipped" }, Steps(result));
            var log = result.Log.ToList();
            Assert.True(log.IndexOf("✗ the child targets Outlook") < log.IndexOf("✓ the child has a folder id"));
            Assert.Contains("after the checks", log);
            Assert.DoesNotContain("step 3 ran", log);
            Assert.Contains("cleanup ran", log);
            Assert.Equal(StepStatus.Success, result.Cleanup.Status);
            var error = Assert.Single(result.Errors);
            Assert.Equal(RunErrorType.Fail, error.Type);
            Assert.Equal(2, error.Step);
            Assert.Equal(new[] { "2 a child outbox appears True", "2 the child targets Outlook False", "2 the child has a folder id True" }, JsonChecks(result));
            Assert.Equal("1 of 3 checks failed: the child targets Outlook", (string)RunJson(result)["errors"][0]["message"]);
        }

        [Fact]
        public void An_exception_after_a_failed_check_gives_the_reason_and_the_checks_stay_listed()
        {
            var result = Run(Script(@"ctx.Expect(false, ""the child targets Outlook""); throw new InvalidOperationException(""No folder id"");"));

            Assert.Equal(RunStatus.Failed, result.Status);
            Assert.Equal("InvalidOperationException: No folder id", result.Message);
            Assert.Equal(new[] { "1 Success", "2 Failed", "3 Skipped" }, Steps(result));
            Assert.Equal(RunErrorType.Exception, Assert.Single(result.Errors).Type);
            Assert.Equal(new[] { "2 the child targets Outlook False" }, JsonChecks(result));
        }

        [Fact]
        public void Fail_after_a_failed_check_still_stops_at_once_with_its_reason()
        {
            var result = Run(Script(@"ctx.Expect(false, ""the child targets Outlook""); ctx.Fail(""No child outbox""); ctx.Expect(true, ""never reached"");"));

            Assert.Equal(RunStatus.Failed, result.Status);
            Assert.Equal("No child outbox", result.Message);
            Assert.DoesNotContain("✓ never reached", result.Log);
            Assert.Equal(new[] { "2 the child targets Outlook False" }, JsonChecks(result));
        }

        [Fact]
        public void Checks_in_the_cleanup_are_logged_and_listed_and_a_failed_one_fails_the_cleanup()
        {
            var result = Run(Script("ctx.Expect(true, \"the child appears\");", cleanup: @"ctx.Expect(true, ""the records are gone""); ctx.Expect(false, ""nothing left behind"");"));

            Assert.Equal(RunStatus.Failed, result.Status);
            Assert.Equal("Cleanup failed: 1 of 2 checks failed: nothing left behind", result.Message);
            Assert.Equal(new[] { "1 Success", "2 Success", "3 Success" }, Steps(result));
            Assert.Equal(StepStatus.Failed, result.Cleanup.Status);
            Assert.Contains("✗ nothing left behind", result.Log);
            Assert.Equal(new[] { "the records are gone", "nothing left behind" }, result.Cleanup.Checks.Select(c => c.Message));
            Assert.Equal(new[] { "2 the child appears True", "null cleanup the records are gone True", "null cleanup nothing left behind False" }, JsonChecks(result));
            var error = Assert.Single(result.Errors);
            Assert.True(error.Cleanup);
            Assert.Null(error.Step);
        }

        [Fact]
        public void A_cleanup_check_that_fails_after_a_failed_step_keeps_the_steps_reason()
        {
            var result = Run(Script(ThreeChecks, cleanup: @"ctx.Expect(false, ""nothing left behind"");"));

            Assert.Equal(RunStatus.Failed, result.Status);
            Assert.Equal("1 of 3 checks failed: the child targets Outlook", result.Message);
            Assert.Equal(StepStatus.Failed, result.Cleanup.Status);
            Assert.Equal(2, result.Errors.Count);
            Assert.Equal("null cleanup nothing left behind False", JsonChecks(result).Last());
        }

        [Fact]
        public void Checks_behave_the_same_in_DryRun_since_they_read_what_the_script_computed()
        {
            var result = Run(Script(@"var id = ctx.Service.Create(new Entity(""account"") { [""name""] = ""Contoso"" }); ctx.Expect(id != Guid.Empty, ""the account has an id""); ctx.Expect(ctx.Run.DryRun == false, ""the run is real"");",
                host: "const bool DryRun = true; // @host"));

            Assert.True(result.DryRun);
            Assert.Equal(0, result.RealWrites);
            Assert.Equal("1 of 2 checks failed: the run is real", result.Message);
            Assert.Equal(new[] { "2 the account has an id True", "2 the run is real False" }, JsonChecks(result));
        }

        [Fact]
        public void Each_check_reaches_the_steps_callback_while_its_step_runs()
        {
            var seen = new List<string>();
            var result = Run(Script(ThreeChecks), onSteps: steps =>
            {
                lock (seen) seen.Add(string.Join(", ", steps.Select(s => s.Number + " " + s.Status + " " + CheckResult.Count(s.Checks))));
            });

            Assert.Equal(RunStatus.Failed, result.Status);
            lock (seen)
            {
                Assert.Contains("1 Success , 2 Running 1/1 check, 3 Pending ", seen);
                Assert.Contains("1 Success , 2 Running 1/2 checks, 3 Pending ", seen);
                Assert.Contains("1 Success , 2 Failed 2/3 checks, 3 Pending ", seen);
            }
        }

        [Fact]
        public void A_one_step_run_lists_only_that_steps_checks()
        {
            var result = Run(Script(ThreeChecks), step: 2);

            Assert.Equal(new[] { "1 Skipped", "2 Failed", "3 Skipped" }, Steps(result));
            Assert.Equal(3, JsonChecks(result).Length);
        }

        [Fact]
        public void A_script_with_a_Run_method_records_its_checks_as_step_1()
        {
            var result = Run("using XrmRun;\npublic class Single : IScript\n{\n    public void Run(Ctx ctx) { ctx.Expect(false, \"the total is 3\"); }\n}");

            Assert.Equal(RunStatus.Failed, result.Status);
            Assert.Equal("1 of 1 check failed: the total is 3", result.Message);
            Assert.Equal(new[] { "1 the total is 3 False" }, JsonChecks(result));
        }
    }
}
