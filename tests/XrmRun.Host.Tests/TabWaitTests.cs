using System.Threading;
using Xunit;

namespace XrmRun.Host.Tests
{
    // Spec 8.2, 8.5: a bridge run that finds its tab busy waits, says so once, and runs when the tab is freed, unless its client
    // leaves first or the tab refuses it (its bridge stopped meanwhile).
    public class TabWaitTests
    {
        [Fact]
        public void A_free_tab_takes_the_run_at_once_and_nothing_says_it_waited()
        {
            using (var free = new ManualResetEvent(true))
            {
                var waits = 0;

                var answer = TabWait.Until(() => "taken", free, CancellationToken.None, () => waits++);

                Assert.Equal("taken", answer);
                Assert.Equal(0, waits);
            }
        }

        static readonly int Deadline = TestTiming.Deadline;

        [Fact]
        public void A_busy_tab_makes_the_run_wait_with_one_line_until_it_is_freed()
        {
            using (var free = new ManualResetEvent(false))
            using (var waiting = new ManualResetEventSlim())
            {
                var busy = 1;
                var waits = 0;
                string answer = null;
                var thread = TestThread.Start(() => answer = TabWait.Until(() => Volatile.Read(ref busy) == 1 ? null : "taken", free, CancellationToken.None,
                    () => { Interlocked.Increment(ref waits); waiting.Set(); }));
                Assert.True(waiting.Wait(Deadline), "The run never found the tab busy.");
                Assert.False(thread.Ended(300), "The run stopped waiting while the tab was still busy.");

                Volatile.Write(ref busy, 0);
                free.Set();

                Assert.True(thread.Ended(Deadline), "The run did not take the freed tab.");
                Assert.Equal("taken", answer);
                Assert.Equal(1, waits);
            }
        }

        [Fact]
        public void A_client_that_leaves_while_its_run_waits_ends_the_wait_with_nothing_taken()
        {
            using (var free = new ManualResetEvent(false))
            using (var gone = new CancellationTokenSource())
            using (var tried = new ManualResetEventSlim())
            {
                var answer = "not ended";
                var thread = TestThread.Start(() => answer = TabWait.Until<string>(() => { tried.Set(); return null; }, free, gone.Token, null));
                Assert.True(tried.Wait(Deadline), "The run never asked the tab.");
                Assert.False(thread.Ended(300), "The run stopped waiting while the tab was still busy.");

                gone.Cancel();

                Assert.True(thread.Ended(Deadline), "The wait did not end once the client left.");
                Assert.Null(answer);
            }
        }

        [Fact]
        public void A_refusal_while_waiting_ends_the_wait_with_it()
        {
            using (var free = new ManualResetEvent(false))
            {
                var tries = 0;

                var answer = TabWait.Until(() => Interlocked.Increment(ref tries) < 2 ? null : "refused: the bridge stopped", free, CancellationToken.None, null);

                Assert.Equal("refused: the bridge stopped", answer);
            }
        }
    }
}
