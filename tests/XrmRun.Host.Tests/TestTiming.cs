using System;
using System.Runtime.ExceptionServices;
using System.Threading;

namespace XrmRun.Host.Tests
{
    // Timing for tests that wait on threads, pipes or signals while the suite runs many tests at once. The rule: wait on a signal
    // (an event, a task, a log line), never a fixed delay. Deadline only stops a hung test, so it is generous. Where a duration is
    // what a test checks, it goes through Scale, which XRMRUN_TEST_TIME_SCALE multiplies (default 1; e.g. 3 on a slow or loaded PC).
    static class TestTiming
    {
        /// <summary>XRMRUN_TEST_TIME_SCALE, at least 1; 1 when unset or not a number.</summary>
        public static readonly double Factor = ReadFactor();

        static double ReadFactor()
        {
            var text = Environment.GetEnvironmentVariable("XRMRUN_TEST_TIME_SCALE");
            return double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var factor) && factor > 1 ? factor : 1;
        }

        /// <summary>A duration a test checks or a limit it sets, scaled by <see cref="Factor"/>.</summary>
        public static int Scale(int milliseconds) => (int)Math.Min(int.MaxValue, milliseconds * Factor);

        public static TimeSpan Scale(TimeSpan duration) => TimeSpan.FromMilliseconds(Scale((int)duration.TotalMilliseconds));

        /// <summary>
        /// Scheduling slack: how long a test waits for what it asserts (a run ending, a signal), never a time budget it checks. Long,
        /// since a passing test never waits it out: on a loaded PC, a run that compiles its script may take tens of seconds.
        /// </summary>
        public static readonly int Deadline = Scale(120000);

        /// <summary><see cref="Deadline"/> as a duration.</summary>
        public static readonly TimeSpan Hung = TimeSpan.FromMilliseconds(Deadline);

        /// <summary>Polls until the condition holds; false if it still doesn't after <see cref="Deadline"/>.</summary>
        public static bool Eventually(Func<bool> condition)
        {
            var until = DateTime.UtcNow.AddMilliseconds(Deadline);
            while (!condition())
            {
                if (DateTime.UtcNow > until) return false;
                Thread.Sleep(50);
            }
            return true;
        }
    }

    /// <summary>
    /// Work on a thread of its own, started at once: the thread pool, busy with the rest of the suite, could start it late.
    /// What it throws comes back on the test's thread, since one escaping a thread would end the test run.
    /// </summary>
    sealed class TestThread
    {
        readonly Thread _thread;
        Exception _failed;

        TestThread(Action work)
        {
            _thread = new Thread(() =>
            {
                try { work(); }
                catch (Exception e) { _failed = e; }
            }) { IsBackground = true };
            _thread.Start();
        }

        public static TestThread Start(Action work) => new TestThread(work);

        /// <summary>True once the work ended within the time given; rethrows what it threw.</summary>
        public bool Ended(int milliseconds)
        {
            if (!_thread.Join(milliseconds)) return false;
            if (_failed != null) ExceptionDispatchInfo.Capture(_failed).Throw();
            return true;
        }
    }
}
