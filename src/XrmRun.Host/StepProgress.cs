using System;
using System.Collections.Generic;
using System.Linq;
using XrmRun.Core;

namespace XrmRun.Host
{
    /// <summary>
    /// The steps and the cleanup of one run and their status as the run goes; each change goes to the caller's callback.
    /// </summary>
    sealed class StepProgress
    {
        readonly Action<IReadOnlyList<StepResult>> _changed;
        readonly Action<CleanupResult> _cleanupChanged;
        readonly object _gate = new object();
        StepResult[] _steps = new StepResult[0];
        CleanupResult _cleanup;
        // Once finished, a script thread a Force stop could not end changes nothing any more.
        bool _finished;

        public StepProgress(Action<IReadOnlyList<StepResult>> changed, Action<CleanupResult> cleanupChanged)
        {
            _changed = changed;
            _cleanupChanged = cleanupChanged;
        }

        public IReadOnlyList<StepResult> Steps => _steps;

        /// <summary>The script's [Cleanup] method and its status; null when it has none.</summary>
        public CleanupResult Cleanup
        {
            get { lock (_gate) return _cleanup; }
        }

        /// <summary>Lists the steps the run will go through, all Pending, and its cleanup, Pending, if it has one.</summary>
        public void Start(IEnumerable<StepResult> steps, CleanupResult cleanup)
        {
            Change(_ => steps.ToArray());
            if (cleanup != null) ChangeCleanup(_ => cleanup);
        }

        public void Set(int number, StepStatus status) => Change(steps => steps.Select(s => s.Number == number ? s.With(status) : s).ToArray());

        public void SetCleanup(StepStatus status) => ChangeCleanup(cleanup => cleanup?.With(status));

        /// <summary>Adds a check to step <paramref name="number"/> while it runs; a step that has ended takes none.</summary>
        public void AddCheck(int number, CheckResult check) =>
            Change(steps => steps.Any(s => s.Number == number && s.Status == StepStatus.Running)
                ? steps.Select(s => s.Number == number ? s.WithCheck(check) : s).ToArray()
                : null);

        /// <summary>Adds a check to the cleanup while it runs.</summary>
        public void AddCleanupCheck(CheckResult check) => ChangeCleanup(cleanup => cleanup?.Status == StepStatus.Running ? cleanup.WithCheck(check) : null);

        /// <summary>The cleanup is about to run while the steps' script survives a Force stop (spec 6.7).</summary>
        public void SetCleanupBesideSurvivingScript() => ChangeCleanup(cleanup => cleanup?.AsBesideSurvivingScript());

        /// <summary>
        /// Marks every step the run never started as Skipped (spec 6.2 step 6), and a step XrmRun itself stopped in the middle
        /// (an unexpected error) as Failed. The cleanup the same way.
        /// </summary>
        /// <param name="notify">False after an unexpected error, which the callback itself may have thrown.</param>
        public void Finish(bool notify = true)
        {
            Change(steps => steps.Any(s => s.Status == StepStatus.Pending || s.Status == StepStatus.Running)
                ? steps.Select(s => s.With(Finished(s.Status))).ToArray()
                : null, notify);
            ChangeCleanup(cleanup => cleanup == null || Finished(cleanup.Status) == cleanup.Status ? null : cleanup.With(Finished(cleanup.Status)), notify);
            lock (_gate) _finished = true;
        }

        static StepStatus Finished(StepStatus status) =>
            status == StepStatus.Pending ? StepStatus.Skipped : status == StepStatus.Running ? StepStatus.Failed : status;

        // Called from the script's thread and the run's own thread. A null change leaves the steps as they are.
        void Change(Func<StepResult[], StepResult[]> change, bool notify = true)
        {
            StepResult[] steps;
            lock (_gate)
            {
                if (_finished) return;
                steps = change(_steps);
                if (steps == null) return;
                _steps = steps;
            }
            if (notify) _changed?.Invoke(steps);
        }

        void ChangeCleanup(Func<CleanupResult, CleanupResult> change, bool notify = true)
        {
            CleanupResult cleanup;
            lock (_gate)
            {
                if (_finished) return;
                cleanup = change(_cleanup);
                if (cleanup == null) return;
                _cleanup = cleanup;
            }
            if (notify) _cleanupChanged?.Invoke(cleanup);
        }
    }
}
