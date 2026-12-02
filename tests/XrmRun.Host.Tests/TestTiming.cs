using System;
using System.Runtime.ExceptionServices;
using System.Threading;

namespace XrmRun.Host.Tests
{
    // Timing for tests that wait on threads, pipes or signals while the suite runs many tests at once.
    static class TestTiming
    {
        /// <summary>Scheduling slack: how long a test waits for what it asserts, never a time budget it checks.</summary>
        public const int Deadline = 15000;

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
