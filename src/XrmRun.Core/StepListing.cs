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
        /// <summary>The steps just read from the buffer: the same steps keep the statuses shown, other steps start Pending.</summary>
        public static IReadOnlyList<StepResult> AfterBufferRead(IReadOnlyList<StepResult> shown, IReadOnlyList<StepResult> read) =>
            read.Select(step => StatusShown(shown, step) is StepStatus status ? step.With(status) : step.With(StepStatus.Pending)).ToList();

        /// <summary>As a run starts: every step Pending, or only <paramref name="onlyStep"/> for a one-step run.</summary>
        public static IReadOnlyList<StepResult> AtRunStart(IReadOnlyList<StepResult> shown, int? onlyStep) =>
            shown.Select(s => onlyStep == null || s.Number == onlyStep ? s.With(StepStatus.Pending) : s).ToList();

        /// <summary>A status change from the run: the run's statuses, or for a one-step run only that step's.</summary>
        public static IReadOnlyList<StepResult> AfterRunUpdate(IReadOnlyList<StepResult> shown, IReadOnlyList<StepResult> fromRun, int? onlyStep) =>
            onlyStep == null
                ? fromRun
                : fromRun.Select(s => s.Number == onlyStep ? s : s.With(StatusShown(shown, s) ?? StepStatus.Pending)).ToList();

        /// <summary>
        /// The cleanup just read from the buffer (null when it has none): it keeps the status shown, with the mode the buffer now
        /// sets; a cleanup not shown before starts Pending.
        /// </summary>
        public static CleanupResult CleanupAfterBufferRead(CleanupResult shown, CleanupResult read) =>
            read == null || shown == null ? read : read.With(shown.Status);

        // The status shown for the same step (same number and title), or null if it is not shown.
        static StepStatus? StatusShown(IReadOnlyList<StepResult> shown, StepResult step) =>
            shown.FirstOrDefault(s => s.Number == step.Number && s.Title == step.Title)?.Status;
    }
}
