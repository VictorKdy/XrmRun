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
    // Spec 6.7: Cancel stops the run at the next safe point; Force stop aborts the script's thread once Cancel did not stop it.
    public class ScriptHostCancelTests : IDisposable
    {
        readonly string _repo = Path.Combine(Path.GetTempPath(), "XrmRunTests", Guid.NewGuid().ToString("N"));

        public ScriptHostCancelTests() => Directory.CreateDirectory(_repo);

        public void Dispose() => Directory.Delete(_repo, true);

        // The script logs "cancel now" when it wants the user to click Cancel: the test cancels from the log callback, on the run's thread.
        RunResult RunCancelledAt(string source, RecordingOrganizationService service = null, RunCancel cancel = null)
        {
            cancel = cancel ?? new RunCancel();
            var request = new RunRequest(TestScripts.TargetingDev(source), _repo)
            {
                Alias = "dev",
                Service = service ?? TestTarget.Service(),
                Cancel = cancel,
                OnLog = line => { if (line == "cancel now") cancel.Cancel(); }
            };
            return Within(TestTiming.Hung, () => ScriptHost.Run(request));
        }

        // A run that hangs fails the test instead of hanging the suite.
        static RunResult Within(TimeSpan limit, Func<RunResult> run)
        {
            var task = Task.Run(run);
            Assert.True(task.Wait(limit), "The run did not end within " + limit.TotalSeconds + " s.");
            return task.Result;
        }

        static string[] Steps(RunResult result) => result.Steps.Select(s => s.Number + " " + s.Title + " " + s.Status).ToArray();

        static JObject RunJson(RunResult result) => JObject.Parse(File.ReadAllText(Path.Combine(result.RunFolder, "run.json")));

        static string TwoSteps(string stepOne) => @"
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using XrmRun;

public class Outbox : IScript
{
    [Step(1, ""Load"")] public void Load(Ctx ctx) { " + stepOne + @" }
    [Step(2, ""Write"")] public void Write(Ctx ctx) { ctx.Log(""step 2 ran""); }
}";

        [Fact]
        public void Cancel_before_a_request_stops_the_run_and_the_request_never_reaches_Dataverse()
        {
            var service = TestTarget.Service();

            var result = RunCancelledAt(TwoSteps(@"ctx.Log(""cancel now""); ctx.Service.RetrieveMultiple(new QueryExpression(""account""));"), service);

            Assert.Equal(RunStatus.Cancelled, result.Status);
            Assert.Empty(service.Requests);
            Assert.Equal(new[] { "1 Load Cancelled", "2 Write Skipped" }, Steps(result));
            Assert.DoesNotContain("step 2 ran", result.Log);
            Assert.Equal("Cancelled", (string)RunJson(result)["status"]);
            Assert.Equal("Cancelled by the user", (string)RunJson(result)["reason"]);
        }

        [Fact]
        public void A_run_that_is_neither_Cancelled_nor_Blocked_has_no_reason()
        {
            var result = RunCancelledAt("using XrmRun;\npublic class Quiet : IScript\n{\n    public void Run(Ctx ctx) { ctx.Log(\"done\"); }\n}");

            Assert.Equal(RunStatus.Success, result.Status);
            Assert.Equal(JTokenType.Null, RunJson(result)["reason"].Type);
        }

        [Fact]
        public void Cancel_during_a_step_without_safe_points_stops_the_run_before_the_next_step()
        {
            var result = RunCancelledAt(TwoSteps(@"ctx.Log(""cancel now""); ctx.Log(""step 1 done"");"));

            Assert.Equal(RunStatus.Cancelled, result.Status);
            Assert.Contains("step 1 done", result.Log);
            Assert.DoesNotContain("step 2 ran", result.Log);
            Assert.Equal(new[] { "1 Load Success", "2 Write Skipped" }, Steps(result));
            Assert.Equal(new[] { "1 Load Success", "2 Write Skipped" }, RunJson(result)["steps"].Select(s => s["n"] + " " + s["title"] + " " + s["status"]).ToArray());
        }

        [Fact]
        public void Cancel_after_the_last_safe_point_of_the_last_step_ends_Success_and_the_log_says_it_came_too_late()
        {
            var result = RunCancelledAt(@"
using XrmRun;
public class Report : IScript
{
    public void Run(Ctx ctx) { ctx.Log(""cancel now""); ctx.Log(""report written""); }
}");

            Assert.Equal(RunStatus.Success, result.Status);
            Assert.Equal("report written", result.Log[result.Log.Count - 2]);
            Assert.Equal("Cancel came too late: the script had passed its last safe point and finished.", result.Log.Last());
            Assert.Equal("Success", (string)RunJson(result)["status"]);
        }

        [Fact]
        public void A_run_that_was_not_cancelled_does_not_say_the_cancel_came_too_late()
        {
            var result = RunCancelledAt(TwoSteps(@"ctx.Log(""no cancel"");"));

            Assert.Equal(RunStatus.Success, result.Status);
            Assert.DoesNotContain(result.Log, l => l.Contains("too late"));
        }

        [Fact]
        public void Cancel_stops_at_the_next_Checkpoint_whose_label_is_logged_and_kept_as_lastCheckpoint()
        {
            var result = RunCancelledAt(TwoSteps(@"ctx.Checkpoint(""Batch 1/3""); ctx.Log(""cancel now""); ctx.Checkpoint(""Batch 2/3""); ctx.Log(""batch 2 sent"");"));

            Assert.Equal(RunStatus.Cancelled, result.Status);
            Assert.Equal(new[] { "1 Load Cancelled", "2 Write Skipped" }, Steps(result));
            Assert.DoesNotContain("batch 2 sent", result.Log);
            Assert.Contains(result.Log, l => l.Contains("Batch 1/3"));
            Assert.Contains(result.Log, l => l.Contains("Batch 2/3"));
            Assert.Equal("Batch 2/3", (string)RunJson(result)["lastCheckpoint"]);
        }

        [Fact]
        public void A_script_reads_its_last_checkpoint_from_ctx_Run_and_a_run_without_one_has_a_null_lastCheckpoint()
        {
            var withOne = RunCancelledAt(TwoSteps(@"ctx.Log(""before: "", ctx.Run.LastCheckpoint ?? ""none""); ctx.Checkpoint(""Accounts loaded""); ctx.Log(""after: "", ctx.Run.LastCheckpoint);"));
            var withoutOne = RunCancelledAt(TwoSteps(@"ctx.Log(""no checkpoint"");"));

            Assert.Equal(RunStatus.Success, withOne.Status);
            Assert.Contains("before: none", withOne.Log);
            Assert.Contains("after: Accounts loaded", withOne.Log);
            Assert.Equal("Accounts loaded", (string)RunJson(withOne)["lastCheckpoint"]);
            Assert.Equal(JTokenType.Null, RunJson(withoutOne)["lastCheckpoint"].Type);
        }

        [Fact]
        public void Cancel_stops_a_loop_at_CheckCancel_which_logs_nothing()
        {
            var result = RunCancelledAt(TwoSteps(@"for (var i = 1; i <= 10; i++) { if (i == 3) ctx.Log(""cancel now""); ctx.CheckCancel(); ctx.Log(""row "", i); }"));

            Assert.Equal(RunStatus.Cancelled, result.Status);
            Assert.Equal(new[] { "1 Load Cancelled", "2 Write Skipped" }, Steps(result));
            Assert.Equal(new[] { "row 1", "row 2", "cancel now" }, result.Log.Skip(2).Take(3).ToArray());
            Assert.Equal(JTokenType.Null, RunJson(result)["lastCheckpoint"].Type);
        }

        [Fact]
        public void A_script_that_catches_the_cancel_still_ends_Cancelled_and_sends_nothing_after_it()
        {
            var service = TestTarget.Service();

            var result = RunCancelledAt(TwoSteps(@"ctx.Log(""cancel now"");
                try { ctx.CheckCancel(); } catch (System.Exception) { ctx.Log(""caught""); }
                try { ctx.Service.Create(new Entity(""account"")); } catch (System.Exception) { ctx.Log(""caught again""); }"), service);

            Assert.Equal(RunStatus.Cancelled, result.Status);
            Assert.Equal(new[] { "1 Load Cancelled", "2 Write Skipped" }, Steps(result));
            Assert.Contains("caught again", result.Log);
            Assert.Empty(service.Requests);
        }

        // Force stop is offered after this delay (10 s in XrmRun); the test clicks it as soon as it is offered.
        static RunCancel ForceStopWhenOffered(Action offered = null, int delayMs = 100)
        {
            var cancel = new RunCancel(TimeSpan.FromMilliseconds(delayMs));
            cancel.ForceStopAvailable += () => { offered?.Invoke(); cancel.ForceStop(); };
            return cancel;
        }

        [Fact]
        public void Force_stop_ends_a_script_stuck_in_a_tight_loop_Cancelled_with_a_warning_and_the_next_run_works()
        {
            var offered = false;
            var result = RunCancelledAt(TwoSteps(@"ctx.State[""batch""] = ""6/6""; ctx.Log(""cancel now""); long n = 0; while (true) n++;"), cancel: ForceStopWhenOffered(() => offered = true));

            Assert.True(offered);
            Assert.Equal(RunStatus.Cancelled, result.Status);
            Assert.Equal(new[] { "1 Load Cancelled", "2 Write Skipped" }, Steps(result));
            Assert.Contains("may have stopped in the middle of a write", result.Message);
            Assert.Contains(result.Log, l => l.Contains("may have stopped in the middle of a write"));
            Assert.Contains(File.ReadAllLines(Path.Combine(result.RunFolder, "log.txt")), l => l.Contains("may have stopped in the middle of a write"));
            Assert.Equal("Cancelled", (string)RunJson(result)["status"]);
            Assert.Equal("6/6", (string)JObject.Parse(File.ReadAllText(Path.Combine(_repo, ".xrmrun", "runs", "Untitled", "state@dev.json")))["batch"]);

            var next = RunCancelledAt(TwoSteps(@"ctx.Log(""batch "", ctx.State[""batch""]);"));
            Assert.Equal(RunStatus.Success, next.Status);
            Assert.Contains("batch 6/6", next.Log);
            Assert.Contains("step 2 ran", next.Log);
        }

        [Fact]
        public void Force_stop_is_not_offered_when_Cancel_stopped_the_run_and_does_nothing_before_it_is_offered()
        {
            // The delay leaves the run, stopped at its next safe point, ample time to end before Force stop would be offered (with a
            // 100 ms delay, a busy machine could reach the offer first); the test then waits past it. Scaled (XRMRUN_TEST_TIME_SCALE).
            var offered = false;
            var delay = TestTiming.Scale(3000);
            var cancel = ForceStopWhenOffered(() => offered = true, delayMs: delay);
            Assert.False(cancel.ForceStop());

            var clicked = new System.Diagnostics.Stopwatch();
            var request = new RunRequest(TestScripts.TargetingDev(TwoSteps(@"ctx.Log(""cancel now""); ctx.CheckCancel();")), _repo)
            {
                Alias = "dev", Service = TestTarget.Service(), Cancel = cancel,
                OnLog = line => { if (line == "cancel now") { clicked.Start(); cancel.Cancel(); } }
            };
            var result = Within(TestTiming.Hung, () => ScriptHost.Run(request));
            // The run ended before the offer was due (else Force stop's offer was right): the test is moot on so slow a machine.
            Assert.True(clicked.ElapsedMilliseconds < delay, "The run took " + clicked.ElapsedMilliseconds + " ms to end after Cancel; set XRMRUN_TEST_TIME_SCALE.");
            // Then waits past the moment the offer would have come.
            System.Threading.Thread.Sleep(Math.Max(0, delay + 500 - (int)clicked.ElapsedMilliseconds));

            Assert.Equal(RunStatus.Cancelled, result.Status);
            Assert.False(offered);
            Assert.Equal(string.Empty, result.Message);
        }

        [Fact]
        public void Force_stop_of_a_script_that_will_not_stop_still_ends_the_run_and_says_so()
        {
            // An abort waits for a finally block to end: this one holds the thread until the test opens the gate, longer than XrmRun
            // waits for it.
            var gate = new ReleaseGate();
            var result = RunCancelledAt(TwoSteps(@"long n = 0;
                try { ctx.Log(""cancel now""); while (true) n++; }
                finally { " + gate.Wait + " }"), cancel: ForceStopWhenOffered());
            gate.Open();

            Assert.Equal(RunStatus.Cancelled, result.Status);
            Assert.Contains(result.Log, l => l.Contains("did not stop"));
            Assert.Equal("Cancelled", (string)RunJson(result)["status"]);
        }

        [Fact]
        public void A_surviving_script_is_reported_until_its_thread_ends()
        {
            var ended = new System.Threading.ManualResetEventSlim();
            var cancel = ForceStopWhenOffered();
            cancel.SurvivingScriptEnded += ended.Set;
            var gate = new ReleaseGate();

            var result = RunCancelledAt(TwoSteps(@"long n = 0;
                try { ctx.Log(""cancel now""); while (true) n++; }
                finally { " + gate.Wait + " }"), cancel: cancel);

            Assert.Equal(RunStatus.Cancelled, result.Status);
            Assert.True(cancel.IsScriptSurviving);
            Assert.False(ended.IsSet);
            gate.Open();
            Assert.True(ended.Wait(TestTiming.Hung), "SurvivingScriptEnded was not raised.");
            Assert.False(cancel.IsScriptSurviving);
        }

        [Fact]
        public void A_script_that_Force_stop_ended_is_not_a_surviving_script()
        {
            var cancel = ForceStopWhenOffered();

            var result = RunCancelledAt(TwoSteps(@"ctx.Log(""cancel now""); long n = 0; while (true) n++;"), cancel: cancel);

            Assert.Equal(RunStatus.Cancelled, result.Status);
            Assert.False(cancel.IsScriptSurviving);
        }

        [Fact]
        public void A_script_that_goes_on_after_its_run_ended_writes_nothing_more_to_the_run()
        {
            var cancel = ForceStopWhenOffered();
            var ended = new System.Threading.ManualResetEventSlim();
            cancel.SurvivingScriptEnded += ended.Set;
            var gate = new ReleaseGate();
            var seen = new System.Collections.Concurrent.ConcurrentQueue<string>();
            var request = new RunRequest(TestScripts.TargetingDev(TwoSteps(@"long n = 0;
                try { ctx.Log(""cancel now""); while (true) n++; }
                finally { " + gate.Wait + @" ctx.Log(""late line""); }")), _repo)
            {
                Alias = "dev", Service = TestTarget.Service(), Cancel = cancel,
                OnLog = line => { seen.Enqueue(line); if (line == "cancel now") cancel.Cancel(); },
                OnSteps = steps => seen.Enqueue(string.Join(", ", steps.Select(s => s.Number + " " + s.Status)))
            };

            var result = Within(TestTiming.Hung, () => ScriptHost.Run(request));
            var atEnd = seen.Count;
            gate.Open(); // the finally block ends and logs "late line"
            Assert.True(ended.Wait(TestTiming.Hung), "The surviving script did not end.");

            Assert.Equal(RunStatus.Cancelled, result.Status);
            Assert.Equal(atEnd, seen.Count);
            Assert.DoesNotContain("late line", File.ReadAllLines(Path.Combine(result.RunFolder, "log.txt")));
        }
    }
}
