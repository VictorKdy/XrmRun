using System;
using System.Threading;

namespace XrmRun.Host
{
    /// <summary>
    /// The Cancel and Force stop of one run (spec 6.7). <see cref="Cancel"/> asks the run to stop at its next safe point: before each
    /// Dataverse request, between steps, at <c>ctx.Checkpoint</c> or <c>ctx.CheckCancel</c>. If the run is still going a delay after
    /// Cancel, <see cref="ForceStopAvailable"/> is raised and <see cref="ForceStop"/> aborts the thread the script runs on (never the
    /// caller's). Use one per run. Thread-safe.
    /// </summary>
    public sealed class RunCancel
    {
        /// <summary>How long after Cancel a run that hasn't stopped offers Force stop.</summary>
        public static readonly TimeSpan DefaultForceStopDelay = TimeSpan.FromSeconds(10);

        readonly TimeSpan _forceStopDelay;
        readonly object _gate = new object();
        // Set by Cancel: wakes a PollUntil wait at once.
        readonly ManualResetEventSlim _cancelled = new ManualResetEventSlim();
        Timer _timer;
        bool _ended, _offered;
        // Set once CancelSteps came during the cleanup, which went on.
        bool _cleanupSpared;
        // 0 during the steps, 1 once the cleanup started.
        int _phase;
        int _requested, _reached, _forceStopped, _surviving;

        public RunCancel() : this(DefaultForceStopDelay) { }

        /// <param name="forceStopDelay">How long after Cancel Force stop is offered, if the run is still going.</param>
        public RunCancel(TimeSpan forceStopDelay) => _forceStopDelay = forceStopDelay;

        /// <summary>
        /// Raised once, on a timer thread, when the run is still going <c>forceStopDelay</c> after Cancel. Never raised for a run that
        /// stopped before.
        /// </summary>
        public event Action ForceStopAvailable;

        /// <summary>True once <see cref="Cancel()"/> was called.</summary>
        public bool IsRequested => Volatile.Read(ref _requested) == 1;

        /// <summary>The reason given with <see cref="Cancel(string)"/>; null when none was.</summary>
        public string Reason
        {
            get => Volatile.Read(ref _reason);
            private set => Volatile.Write(ref _reason, value);
        }

        string _reason;

        /// <summary>
        /// Asks the run to stop at its next safe point. Any thread; later calls do nothing, until the cleanup starts: it has its own
        /// Cancel (see <see cref="CleanupStarted"/>).
        /// </summary>
        public void Cancel() => Cancel(null);

        /// <summary>
        /// <see cref="Cancel()"/>, with the reason run.json and the status line give when the run stops at a safe point (spec 8.4),
        /// in place of "Cancelled by the user". The first Cancel wins: a reason given after a Cancel without one changes nothing.
        /// </summary>
        public void Cancel(string reason)
        {
            lock (_gate) CancelNow(reason);
        }

        void CancelNow(string reason)
        {
            if (Volatile.Read(ref _requested) == 1) return;
            if (Reason == null && !string.IsNullOrEmpty(reason)) Reason = reason;
            Volatile.Write(ref _requested, 1);
            _cancelled.Set();
            var phase = _phase;
            if (!_ended) _timer = new Timer(_ => Offer(phase), null, _forceStopDelay, Timeout.InfiniteTimeSpan);
        }

        /// <summary>
        /// Spec 8.2: a Cancel of the steps only, as a bridge client that left gives it. During the steps it is
        /// <see cref="Cancel(string)"/>. Once the cleanup started, the cleanup goes on to its end (the user's own Cancel and Force stop
        /// still stop it), and a run whose steps and cleanup passed then ends Cancelled with <paramref name="reason"/>.
        /// </summary>
        /// <returns>True when the run stops at its next safe point; false when its cleanup goes on to its end.</returns>
        public bool CancelSteps(string reason)
        {
            lock (_gate)
            {
                if (_phase == 0)
                {
                    CancelNow(reason);
                    return true;
                }
                if (Reason == null && !string.IsNullOrEmpty(reason)) Reason = reason;
                _cleanupSpared = true;
                return false;
            }
        }

        /// <summary>True once <see cref="CancelSteps"/> came during the cleanup, which went on.</summary>
        internal bool CleanupSpared
        {
            get { lock (_gate) return _cleanupSpared; }
        }

        /// <summary>Set once Cancel is asked (reset when the cleanup starts), for a wait that must end at once on Cancel.</summary>
        internal WaitHandle Requested => _cancelled.WaitHandle;

        /// <summary>
        /// Raised on the run's thread when the script's [Cleanup] method is about to run (spec 6.7). The cleanup has its own Cancel:
        /// a Cancel asked during the steps does not stop it, and a new <see cref="Cancel"/> stops it at its next safe point, with Force
        /// stop offered again after the delay. Not raised for a script without cleanup, or when the Cleanup const skips it.
        /// </summary>
        public event Action CleanupStarted;

        /// <summary>
        /// The steps are over and the cleanup starts: forgets the steps' Cancel and Force stop, so the cleanup gets a Cancel of its own.
        /// </summary>
        internal void BeginCleanup()
        {
            lock (_gate)
            {
                _phase++;
                _timer?.Dispose();
                _timer = null;
                _offered = false;
                Volatile.Write(ref _requested, 0);
                Volatile.Write(ref _reached, 0);
                Volatile.Write(ref _forceStopped, 0);
                _cancelled.Reset();
            }
            // After the lock: an offer for the steps raised under it has already reached the handlers.
            CleanupStarted?.Invoke();
        }

        /// <summary>
        /// Aborts the script's thread (.NET Framework only): the run ends Cancelled with a warning that the script may have stopped
        /// in the middle of a write. Does nothing and returns false until <see cref="ForceStopAvailable"/> was raised, or once the
        /// run ended.
        /// </summary>
        public bool ForceStop()
        {
            lock (_gate)
            {
                if (!_offered || _ended) return false;
                Volatile.Write(ref _forceStopped, 1);
            }
            return true;
        }

        /// <summary>True once <see cref="ForceStop"/> was accepted.</summary>
        internal bool IsForceStopped => Volatile.Read(ref _forceStopped) == 1;

        /// <summary>
        /// True while the script's thread is still running after a Force stop could not end it (it was in a finally block or outside
        /// .NET): a surviving script. The run has ended; the thread writes nothing more to it.
        /// </summary>
        public bool IsScriptSurviving => Volatile.Read(ref _surviving) > 0;

        /// <summary>Raised on a background thread when the last surviving script thread of this run ends.</summary>
        public event Action SurvivingScriptEnded;

        /// <summary>The Force stop could not end <paramref name="script"/>: it survives until it ends on its own.</summary>
        internal void Survived(Thread script)
        {
            Interlocked.Increment(ref _surviving);
            new Thread(() =>
            {
                script.Join();
                if (Interlocked.Decrement(ref _surviving) == 0) SurvivingScriptEnded?.Invoke();
            })
            { IsBackground = true, Name = "XrmRun surviving script watch" }.Start();
        }

        /// <summary>True once a safe point threw, even if the script caught the exception.</summary>
        internal bool Reached => Volatile.Read(ref _reached) == 1;

        /// <summary>A safe point: throws <see cref="RunCancelledException"/> when Cancel was asked.</summary>
        internal void ThrowIfRequested()
        {
            if (!IsRequested) return;
            Volatile.Write(ref _reached, 1);
            throw new RunCancelledException();
        }

        /// <summary>A safe point that waits: returns after <paramref name="duration"/>, or throws as soon as Cancel is asked.</summary>
        internal void Wait(TimeSpan duration)
        {
            _cancelled.Wait(duration);
            ThrowIfRequested();
        }

        /// <summary>The run ended: Force stop is no longer offered.</summary>
        internal void End()
        {
            lock (_gate)
            {
                _ended = true;
                _timer?.Dispose();
            }
        }

        // A timer of the steps' Cancel that fires once the cleanup started offers nothing. Raised under the lock, so an offer for the
        // steps always reaches the handlers before CleanupStarted withdraws it (handlers only post to the UI; ForceStop may re-enter).
        void Offer(int phase)
        {
            lock (_gate)
            {
                if (_ended || _offered || phase != _phase) return;
                _offered = true;
                _timer.Dispose();
                ForceStopAvailable?.Invoke();
            }
        }
    }
}
