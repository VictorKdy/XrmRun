using System.Collections.Generic;
using System.Linq;

namespace XrmRun.Core
{
    /// <summary>
    /// The rules of a series of scenarios (spec 4.6, 6.8, ADR-0006): which run stops it, and the status that sums it up, from which the
    /// CLI takes its exit code.
    /// </summary>
    public static class ScenarioSeries
    {
        /// <summary>What the file's own values are called where a scenario could be chosen (spec 4.6).</summary>
        public const string FileValues = "(file values)";

        /// <summary>
        /// True when a run ending with <paramref name="status"/> stops the series: Blocked, Cancelled, or CompileError (no later
        /// scenario would compile either). A Failed run lets it go on.
        /// </summary>
        public static bool Stops(RunStatus status) => status == RunStatus.Blocked || status == RunStatus.Cancelled || status == RunStatus.CompileError;

        /// <summary>
        /// The series' status from its runs' statuses, in run order: the status of the run that stopped it, else Failed when any run
        /// failed, else Success (also for no run at all).
        /// </summary>
        public static RunStatus StatusOf(IReadOnlyList<RunStatus> statuses)
        {
            var stopper = statuses.Where(Stops).Select(s => (RunStatus?)s).FirstOrDefault();
            if (stopper != null) return stopper.Value;
            return statuses.Contains(RunStatus.Failed) ? RunStatus.Failed : RunStatus.Success;
        }

        /// <summary>
        /// The status line of a series that ran (spec 10.1): <c>Failed · 3 scenarios: 2 passed, 1 failed</c>; the scenarios a stop
        /// left out count as not run.
        /// </summary>
        /// <param name="statuses">The statuses of the runs, in run order.</param>
        /// <param name="scenarios">How many scenarios the series had.</param>
        public static string StatusLine(IReadOnlyList<RunStatus> statuses, int scenarios)
        {
            var parts = new List<string>();
            foreach (var status in new[] { RunStatus.Success, RunStatus.Failed, RunStatus.Blocked, RunStatus.Cancelled, RunStatus.CompileError, RunStatus.TimedOut })
            {
                var count = statuses.Count(s => s == status);
                if (count > 0) parts.Add(count + " " + Word(status));
            }
            if (scenarios > statuses.Count) parts.Add(scenarios - statuses.Count + " not run");
            return StatusOf(statuses) + " · " + scenarios + (scenarios == 1 ? " scenario" : " scenarios") + (parts.Count == 0 ? "" : ": " + string.Join(", ", parts));
        }

        /// <summary>The progress part of the status line while a series runs: <c>Scenario 2/3 · Outlook</c>.</summary>
        /// <param name="index">The run in progress, from 1.</param>
        public static string Progress(int index, int scenarios, string name) => "Scenario " + index + "/" + scenarios + " · " + name;

        static string Word(RunStatus status)
        {
            switch (status)
            {
                case RunStatus.Success: return "passed";
                case RunStatus.Failed: return "failed";
                case RunStatus.Blocked: return "blocked";
                case RunStatus.Cancelled: return "cancelled";
                case RunStatus.CompileError: return "compile error";
                default: return "timed out";
            }
        }
    }
}
