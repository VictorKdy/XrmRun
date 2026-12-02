namespace XrmRun.Core
{
    /// <summary>One step of a run and how far it got (spec 8.4 <c>steps</c>).</summary>
    public sealed class StepResult
    {
        public StepResult(int number, string title, StepStatus status)
        {
            Number = number;
            Title = title;
            Status = status;
        }

        public int Number { get; }
        public string Title { get; }
        public StepStatus Status { get; }

        public StepResult With(StepStatus status) => new StepResult(Number, Title, status);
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
