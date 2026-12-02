using System;
using System.Threading;

namespace XrmRun.Host
{
    /// <summary>
    /// Spec 8.2, 8.5: how a bridge run waits for its tab. One run per tab: a request that finds the tab busy waits, says so once,
    /// and tries again each time the tab is freed (and at least every second), until the tab takes it or the client leaves.
    /// </summary>
    public static class TabWait
    {
        static readonly TimeSpan Retry = TimeSpan.FromSeconds(1);

        /// <param name="tryTake">Called on this thread: what the tab answers (the run it took, or why it refuses), or null while it is busy.</param>
        /// <param name="tabFreed">Set while the tab is free; the wait wakes when it is set.</param>
        /// <param name="clientGone">Cancelled once the client left: the wait ends with nothing taken.</param>
        /// <param name="onFirstWait">Called once, the first time the tab is busy.</param>
        /// <returns>The tab's answer; null when the client left first.</returns>
        public static T Until<T>(Func<T> tryTake, WaitHandle tabFreed, CancellationToken clientGone, Action onFirstWait) where T : class
        {
            var waited = false;
            while (!clientGone.IsCancellationRequested)
            {
                var answer = tryTake();
                if (answer != null) return answer;
                if (!waited)
                {
                    waited = true;
                    onFirstWait?.Invoke();
                }
                WaitHandle.WaitAny(new[] { tabFreed, clientGone.WaitHandle }, Retry);
            }
            return null;
        }
    }
}
