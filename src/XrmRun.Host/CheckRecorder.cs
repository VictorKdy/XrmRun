using System;
using System.Collections.Generic;
using XrmRun.Core;

namespace XrmRun.Host
{
    /// <summary>
    /// The checks of the step or cleanup a run is in (<c>ctx.Expect</c>, spec 5): each one is logged and shown as it comes, and the
    /// runner asks at the step's end whether one failed.
    /// </summary>
    sealed class CheckRecorder
    {
        readonly StepProgress _progress;
        readonly Action<string> _writeLine;
        readonly object _gate = new object();
        List<CheckResult> _checks = new List<CheckResult>();
        int? _step;
        bool _cleanup, _closed;

        public CheckRecorder(StepProgress progress, Action<string> writeLine)
        {
            _progress = progress;
            _writeLine = writeLine;
        }

        /// <summary>The checks from now on belong to step <paramref name="number"/>.</summary>
        public void BeginStep(int number) => Begin(number, false);

        /// <summary>The checks from now on belong to the [Cleanup] method.</summary>
        public void BeginCleanup() => Begin(null, true);

        void Begin(int? step, bool cleanup)
        {
            lock (_gate)
            {
                _step = step;
                _cleanup = cleanup;
                _checks = new List<CheckResult>();
            }
        }

        /// <summary>
        /// Ends the step or cleanup the checks belonged to. Returns why it fails for them (<c>1 of 3 checks failed: …</c>), or null
        /// when every check held.
        /// </summary>
        public string End()
        {
            lock (_gate)
            {
                _step = null;
                _cleanup = false;
                return CheckResult.FailedReason(_checks);
            }
        }

        /// <summary>
        /// Spec 6.7: the steps' script survived a Force stop. Its checks no longer count; the cleanup records its own on the recorder
        /// returned.
        /// </summary>
        public CheckRecorder HandOver()
        {
            lock (_gate) _closed = true;
            return new CheckRecorder(_progress, _writeLine);
        }

        public void Record(bool condition, string message)
        {
            var check = new CheckResult(string.IsNullOrWhiteSpace(message) ? NoMessage : message, condition);
            int? step;
            bool cleanup;
            lock (_gate)
            {
                if (_closed) return;
                if (_step == null && !_cleanup) throw new InvalidOperationException(OutsideStep);
                _checks.Add(check);
                step = _step;
                cleanup = _cleanup;
            }
            _writeLine(check.LogLine);
            if (cleanup) _progress.AddCleanupCheck(check);
            else _progress.AddCheck(step.Value, check);
        }

        const string NoMessage = "(no message)";
        const string OutsideStep = "ctx.Expect works inside a step or the cleanup only.";
    }
}
