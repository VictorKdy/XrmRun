using System.Collections.Generic;
using System.Linq;

namespace XrmRun.Core
{
    /// <summary>
    /// The script's [Cleanup] method in a run (spec 4.4, 8.4 <c>cleanup</c>): the <c>Cleanup</c> host const and how far it got.
    /// Pending: not reached yet. Running: in progress. Success, Failed, Blocked, Cancelled: how it ended. Skipped: not run (the mode
    /// said no, or the run never started its steps).
    /// </summary>
    public sealed class CleanupResult
    {
        static readonly CheckResult[] NoChecks = new CheckResult[0];

        public CleanupResult(CleanupMode mode, StepStatus status, bool besideSurvivingScript = false, IReadOnlyList<CheckResult> checks = null)
        {
            Mode = mode;
            Status = status;
            BesideSurvivingScript = besideSurvivingScript;
            Checks = checks ?? NoChecks;
        }

        public CleanupMode Mode { get; }
        public StepStatus Status { get; }
        /// <summary>The cleanup's <c>ctx.Expect</c> checks, in the order made; empty when it made none or has not run.</summary>
        public IReadOnlyList<CheckResult> Checks { get; }

        /// <summary>
        /// True when the cleanup ran while the steps' script was still running: a Force stop could not end its thread (spec 6.7,
        /// run.json <c>cleanup.besideSurvivingScript</c>).
        /// </summary>
        public bool BesideSurvivingScript { get; }

        /// <summary>The same cleanup with another status; its checks stay.</summary>
        public CleanupResult With(StepStatus status) => new CleanupResult(Mode, status, BesideSurvivingScript, Checks);

        /// <summary>The same cleanup, running while the steps' script survives a Force stop.</summary>
        public CleanupResult AsBesideSurvivingScript() => new CleanupResult(Mode, Status, true, Checks);

        /// <summary>The same cleanup with one more check.</summary>
        public CleanupResult WithCheck(CheckResult check) => new CleanupResult(Mode, Status, BesideSurvivingScript, Checks.Concat(new[] { check }).ToList());

        /// <summary>The same cleanup with the checks of <paramref name="shown"/> (null keeps none).</summary>
        public CleanupResult WithChecksOf(CleanupResult shown) => new CleanupResult(Mode, Status, BesideSurvivingScript, shown?.Checks);

        /// <summary>The same cleanup about to run again: Pending, without checks.</summary>
        public CleanupResult Reset() => new CleanupResult(Mode, StepStatus.Pending);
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
