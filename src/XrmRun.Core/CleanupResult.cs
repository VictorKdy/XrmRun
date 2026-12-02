namespace XrmRun.Core
{
    /// <summary>
    /// The script's [Cleanup] method in a run (spec 4.4, 8.4 <c>cleanup</c>): the <c>Cleanup</c> host const and how far it got.
    /// Pending: not reached yet. Running: in progress. Success, Failed, Blocked, Cancelled: how it ended. Skipped: not run (the mode
    /// said no, or the run never started its steps).
    /// </summary>
    public sealed class CleanupResult
    {
        public CleanupResult(CleanupMode mode, StepStatus status, bool besideSurvivingScript = false)
        {
            Mode = mode;
            Status = status;
            BesideSurvivingScript = besideSurvivingScript;
        }

        public CleanupMode Mode { get; }
        public StepStatus Status { get; }

        /// <summary>
        /// True when the cleanup ran while the steps' script was still running: a Force stop could not end its thread (spec 6.7,
        /// run.json <c>cleanup.besideSurvivingScript</c>).
        /// </summary>
        public bool BesideSurvivingScript { get; }

        public CleanupResult With(StepStatus status) => new CleanupResult(Mode, status, BesideSurvivingScript);

        /// <summary>The same cleanup, running while the steps' script survives a Force stop.</summary>
        public CleanupResult AsBesideSurvivingScript() => new CleanupResult(Mode, Status, true);
    }

    /// <summary>The <c>Cleanup</c> host const (spec 4.3): when the [Cleanup] method runs.</summary>
    public enum CleanupMode
    {
        /// <summary>After the steps, whatever the run's status.</summary>
        Always,
        /// <summary>Only when every step succeeded.</summary>
        OnSuccess,
        /// <summary>Never.</summary>
        Never
    }
}
