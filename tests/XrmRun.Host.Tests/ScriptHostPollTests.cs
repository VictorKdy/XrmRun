using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using XrmRun.Core;
using Xunit;

namespace XrmRun.Host.Tests
{
    // Spec 5, 6.7: ctx.PollUntil calls a probe until it returns something, the timeout expires or Cancel is asked.
    public class ScriptHostPollTests : IDisposable
    {
        readonly string _repo = Path.Combine(Path.GetTempPath(), "XrmRunTests", Guid.NewGuid().ToString("N"));

        public ScriptHostPollTests() => Directory.CreateDirectory(_repo);

        public void Dispose() => Directory.Delete(_repo, true);

        // The script logs "cancel now" when it wants the user to click Cancel.
        RunResult Run(string body, Action onCancel = null)
        {
            var cancel = new RunCancel();
            var request = new RunRequest(TestScripts.TargetingDev(Script(body)), _repo)
            {
                Alias = "dev",
                Service = TestTarget.Service(),
                Cancel = cancel,
                OnLog = line =>
                {
                    if (line != "cancel now") return;
                    onCancel?.Invoke();
                    cancel.Cancel();
                }
            };
            var task = Task.Run(() => ScriptHost.Run(request));
            Assert.True(task.Wait(TestTiming.Hung), "The run did not end.");
            return task.Result;
        }

        static string Script(string stepOne) => @"
using System;
using Microsoft.Xrm.Sdk;
using XrmRun;

public class WaitForChild : IScript
{
    int _attempts;
    [Step(1, ""Wait"")] public void Wait(Ctx ctx) { " + stepOne + @" }
    [Step(2, ""Report"")] public void Report(Ctx ctx) { ctx.Log(""step 2 ran""); }
}";

        static string[] Steps(RunResult result) => result.Steps.Select(s => s.Number + " " + s.Status).ToArray();

        static string[] PollLines(RunResult result) => result.Log.Where(l => l.StartsWith("PollUntil")).ToArray();

        [Fact]
        public void PollUntil_returns_what_the_probe_found_on_the_third_attempt_and_logs_each_attempt()
        {
            var result = Run(@"var child = ctx.PollUntil(() => ++_attempts == 3 ? ""child outbox"" : null, 10, 1); ctx.Log(""found: "", child);");

            Assert.Equal(RunStatus.Success, result.Status);
            Assert.Contains("found: child outbox", result.Log);
            var lines = PollLines(result);
            Assert.Equal(3, lines.Length);
            Assert.StartsWith("PollUntil · attempt 1 · 0.0 s · nothing yet", lines[0]);
            // Each attempt comes at least one interval after the one before; a loaded PC may add to it, never take from it.
            Assert.True(SecondsOf(lines[1], @"^PollUntil · attempt 2 · (\d+\.\d) s · nothing yet$") >= 1.0, lines[1]);
            Assert.True(SecondsOf(lines[2], @"^PollUntil · attempt 3 · (\d+\.\d) s · found$") >= 2.0, lines[2]);
        }

        static double SecondsOf(string line, string pattern)
        {
            var match = System.Text.RegularExpressions.Regex.Match(line, pattern);
            Assert.True(match.Success, line);
            return double.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        }

        [Fact]
        public void PollUntil_returns_null_after_the_timeout_tries_once_more_at_the_deadline_and_logs_the_timeout()
        {
            var result = Run(@"var child = ctx.PollUntil<string>(() => { _attempts++; return null; }, 2, 1); ctx.Log(""child null: "", child == null, "", attempts "", _attempts);");

            Assert.Equal(RunStatus.Success, result.Status);
            Assert.Contains("child null: True, attempts 3", result.Log);
            var lines = PollLines(result);
            Assert.Equal(4, lines.Length);
            Assert.Equal("PollUntil · timed out after 2 s (3 attempts)", lines[3]);
            Assert.Equal(new[] { "1 Success", "2 Success" }, Steps(result));
        }

        [Fact]
        public void Cancel_during_a_PollUntil_wait_ends_the_run_Cancelled_without_waiting_the_interval()
        {
            var clicked = new System.Diagnostics.Stopwatch();
            var result = Run(@"ctx.PollUntil<string>(() => { if (++_attempts == 2) ctx.Log(""cancel now""); return null; }, 120, 5); ctx.Log(""after poll"");",
                onCancel: clicked.Start);
            clicked.Stop();

            Assert.Equal(RunStatus.Cancelled, result.Status);
            // Well under the 5 s interval the wait would have taken (the time also covers the run's end: run folder, log).
            Assert.True(clicked.ElapsedMilliseconds < TestTiming.Scale(4000), "The run took " + clicked.ElapsedMilliseconds + " ms to stop after Cancel.");
            Assert.Equal(2, PollLines(result).Length);
            Assert.DoesNotContain("after poll", result.Log);
            Assert.DoesNotContain("step 2 ran", result.Log);
            Assert.Equal(new[] { "1 Cancelled", "2 Skipped" }, Steps(result));
        }

        [Fact]
        public void PollUntil_is_a_safe_point_even_when_the_probe_sends_no_request()
        {
            var result = Run(@"ctx.Log(""cancel now""); var found = ctx.PollUntil(() => ""ready"", 10, 1); ctx.Log(""found "", found);");

            Assert.Equal(RunStatus.Cancelled, result.Status);
            Assert.DoesNotContain("found ready", result.Log);
            Assert.Empty(PollLines(result));
            Assert.Equal(new[] { "1 Cancelled", "2 Skipped" }, Steps(result));
        }

        [Fact]
        public void An_exception_from_the_probe_fails_the_step_and_is_not_retried()
        {
            var result = Run(@"ctx.PollUntil<string>(() => { _attempts++; throw new InvalidOperationException(""Contoso query failed""); }, 10, 1);");

            Assert.Equal(RunStatus.Failed, result.Status);
            Assert.Equal("InvalidOperationException: Contoso query failed", result.Message);
            Assert.Equal(1, result.Errors.Single().Step);
            Assert.Equal(1, PollLines(result).Length);
            Assert.StartsWith("PollUntil · attempt 1 · 0.0 s · the probe threw InvalidOperationException", PollLines(result)[0]);
            Assert.Equal(new[] { "1 Failed", "2 Skipped" }, Steps(result));
        }

        [Fact]
        public void PollUntil_with_an_interval_under_one_second_fails_the_step_and_calls_no_probe()
        {
            var result = Run(@"ctx.PollUntil<string>(() => { ctx.Log(""probe called""); return null; }, 10, 0);");

            Assert.Equal(RunStatus.Failed, result.Status);
            Assert.Contains("intervalSec must be 1 or more", result.Message);
            Assert.DoesNotContain("probe called", result.Log);
        }
    }
}
