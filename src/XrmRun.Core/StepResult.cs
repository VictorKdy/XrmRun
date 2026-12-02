using System.Collections.Generic;
using System.Linq;

namespace XrmRun.Core
{
    /// <summary>One step of a run and how far it got (spec 8.4 <c>steps</c>), with the checks it made (<c>checks</c>).</summary>
    public sealed class StepResult
    {
        static readonly CheckResult[] NoChecks = new CheckResult[0];

        public StepResult(int number, string title, StepStatus status, IReadOnlyList<CheckResult> checks = null)
        {
            Number = number;
            Title = title;
            Status = status;
            Checks = checks ?? NoChecks;
        }

        public int Number { get; }
        public string Title { get; }
        public StepStatus Status { get; }
        /// <summary>The step's <c>ctx.Expect</c> checks, in the order made; empty when it made none or has not run.</summary>
        public IReadOnlyList<CheckResult> Checks { get; }

        /// <summary>The same step with another status; its checks stay.</summary>
        public StepResult With(StepStatus status) => new StepResult(Number, Title, status, Checks);

        /// <summary>The same step with one more check.</summary>
        public StepResult WithCheck(CheckResult check) => new StepResult(Number, Title, Status, Checks.Concat(new[] { check }).ToList());

        /// <summary>The same step about to run again: Pending, without checks.</summary>
        public StepResult Reset() => new StepResult(Number, Title, StepStatus.Pending);
    }

    /// <summary>
    /// Pending: not started yet. Running: in progress. Success, Failed, Blocked: how it ended. Cancelled: stopped by Cancel or Force
    /// stop while it ran. Skipped: not run, because an earlier step ended the run or the run targeted another step.
    /// </summary>
    public enum StepStatus
    {
        Pending,
        Running,
        Success,
        Failed,
        Blocked,
        Skipped,
        Cancelled
    }
}
