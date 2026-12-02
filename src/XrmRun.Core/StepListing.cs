using System.Collections.Generic;
using System.Linq;

namespace XrmRun.Core
{
    /// <summary>
    /// What the Steps tab shows (spec 10.5): the buffer's steps, each with the status the last run gave it. A one-step run changes
    /// only that step, so "run step 3 alone tomorrow" (spec 6.3) keeps what steps 1 and 2 did.
    /// </summary>
    public static class StepListing
    {
        /// <summary>
        /// The steps just read from the buffer: the same steps keep the statuses and checks shown, other steps start Pending.
        /// </summary>
        public static IReadOnlyList<StepResult> AfterBufferRead(IReadOnlyList<StepResult> shown, IReadOnlyList<StepResult> read) =>
            read.Select(step => Shown(shown, step) ?? step.Reset()).ToList();

        /// <summary>As a run starts: every step Pending without checks, or only <paramref name="onlyStep"/> for a one-step run.</summary>
        public static IReadOnlyList<StepResult> AtRunStart(IReadOnlyList<StepResult> shown, int? onlyStep) =>
            shown.Select(s => onlyStep == null || s.Number == onlyStep ? s.Reset() : s).ToList();

        /// <summary>A status change from the run: the run's statuses and checks, or for a one-step run only that step's.</summary>
        public static IReadOnlyList<StepResult> AfterRunUpdate(IReadOnlyList<StepResult> shown, IReadOnlyList<StepResult> fromRun, int? onlyStep) =>
            onlyStep == null
                ? fromRun
                : fromRun.Select(s => s.Number == onlyStep ? s : Shown(shown, s) ?? s.Reset()).ToList();

        /// <summary>
        /// The cleanup just read from the buffer (null when it has none): it keeps the status and checks shown, with the mode the
        /// buffer now sets; a cleanup not shown before starts Pending.
        /// </summary>
        public static CleanupResult CleanupAfterBufferRead(CleanupResult shown, CleanupResult read) =>
            read == null || shown == null ? read : read.With(shown.Status).WithChecksOf(shown);

        // The same step as shown (same number and title), with its status and checks, or null if it is not shown.
        static StepResult Shown(IReadOnlyList<StepResult> shown, StepResult step) =>
            shown.FirstOrDefault(s => s.Number == step.Number && s.Title == step.Title);
    }
}
