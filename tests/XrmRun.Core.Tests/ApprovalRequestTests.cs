using System;
using XrmRun.Core;
using Xunit;

namespace XrmRun.Core.Tests
{
    // Spec 7.3, 8.3: what the approval dialog shows a bridge run's user.
    public class ApprovalRequestTests
    {
        static ApprovalRequest Ask(Category category = Category.CustomAPI, bool dryRun = false, TimeSpan? timeout = null) =>
            new ApprovalRequest("Contoso Stage", "stage", "Recalculate", @"C:\repo\scripts\Recalculate.cs", "contoso_RecalculateScore", category, dryRun, timeout ?? ApprovalRequest.DefaultTimeout);

        [Fact]
        public void It_names_the_connection_the_script_the_request_and_its_category()
        {
            var ask = Ask();

            Assert.Equal("Contoso Stage (stage)", ask.Connection);
            Assert.Equal("Recalculate.cs", ask.ScriptFile);
            Assert.Equal(@"C:\repo\scripts\Recalculate.cs", ask.ScriptPath);
            Assert.Equal("contoso_RecalculateScore", ask.Request);
            Assert.Equal("Custom API", ask.CategoryLabel);
            Assert.Equal("false", ask.DryRunText);
        }

        [Fact]
        public void It_says_what_each_answer_does_and_when_the_run_is_cancelled()
        {
            Assert.Equal("Approve lets every Custom API request of this run go out. Refuse blocks the run. With no answer within 10 minutes, the run is cancelled.", Ask().Note);
            Assert.Equal("Approve lets every Data write request of this run go out. Refuse blocks the run. With no answer within 3 seconds, the run is cancelled.",
                Ask(Category.DataWrite, timeout: TimeSpan.FromSeconds(3)).Note);
        }

        [Fact]
        public void A_read_asked_in_DryRun_says_reads_are_still_sent()
        {
            Assert.Equal("true (reads are still sent)", Ask(Category.Read, dryRun: true).DryRunText);
        }

        [Fact]
        public void The_timeout_is_ten_minutes_by_default()
        {
            Assert.Equal(TimeSpan.FromMinutes(10), ApprovalRequest.DefaultTimeout);
            Assert.Equal("Approval timed out", ApprovalRequest.TimedOutReason);
        }

        [Theory]
        [InlineData(600000, "10 minutes")]
        [InlineData(60000, "1 minute")]
        [InlineData(1000, "1 second")]
        [InlineData(2500, "2.5 seconds")]
        public void A_wait_is_written_in_words(int ms, string expected)
        {
            Assert.Equal(expected, ApprovalRequest.Words(TimeSpan.FromMilliseconds(ms)));
        }

        [Fact]
        public void A_connection_without_a_name_shows_its_alias()
        {
            var ask = new ApprovalRequest(null, "stage", "S", null, "Update account", Category.DataWrite, false, ApprovalRequest.DefaultTimeout);

            Assert.Equal("stage", ask.Connection);
            Assert.Equal("S", ask.ScriptFile);
        }
    }
}
