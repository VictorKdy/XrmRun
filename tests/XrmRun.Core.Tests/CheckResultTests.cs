using XrmRun.Core;
using Xunit;

namespace XrmRun.Core.Tests
{
    // Spec 5, 10.5: how a step's ctx.Expect checks read in the log, the Steps tab and a failed step's reason.
    public class CheckResultTests
    {
        static readonly CheckResult Held = new CheckResult("a child outbox appears", true);
        static readonly CheckResult Missed = new CheckResult("the child targets Outlook", false);
        static readonly CheckResult AlsoMissed = new CheckResult("the child has a folder id", false);

        [Fact]
        public void A_check_logs_with_a_tick_or_a_cross()
        {
            Assert.Equal("✓ a child outbox appears", Held.LogLine);
            Assert.Equal("✗ the child targets Outlook", Missed.LogLine);
        }

        [Fact]
        public void The_count_says_how_many_held_and_is_null_without_checks()
        {
            Assert.Equal("1/3 checks", CheckResult.Count(new[] { Held, Missed, AlsoMissed }));
            Assert.Equal("1/1 check", CheckResult.Count(new[] { Held }));
            Assert.Null(CheckResult.Count(new CheckResult[0]));
        }

        [Fact]
        public void The_reason_counts_the_failed_checks_and_names_the_first()
        {
            Assert.Equal("2 of 3 checks failed: the child targets Outlook", CheckResult.FailedReason(new[] { Held, Missed, AlsoMissed }));
            Assert.Equal("1 of 1 check failed: the child targets Outlook", CheckResult.FailedReason(new[] { Missed }));
        }

        [Fact]
        public void There_is_no_reason_when_every_check_held()
        {
            Assert.Null(CheckResult.FailedReason(new[] { Held }));
            Assert.Null(CheckResult.FailedReason(new CheckResult[0]));
            Assert.False(CheckResult.AnyFailed(new[] { Held }));
            Assert.True(CheckResult.AnyFailed(new[] { Held, Missed }));
        }
    }
}
