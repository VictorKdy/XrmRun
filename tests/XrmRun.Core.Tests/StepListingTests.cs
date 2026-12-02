using System.Linq;
using XrmRun.Core;
using Xunit;

namespace XrmRun.Core.Tests
{
    // Spec 10.5: what the Steps tab shows as the buffer changes and runs go.
    public class StepListingTests
    {
        static StepResult[] Steps(params string[] rows) => rows.Select(r =>
        {
            var parts = r.Split(' ');
            return new StepResult(int.Parse(parts[0]), parts[1], (StepStatus)System.Enum.Parse(typeof(StepStatus), parts[2]));
        }).ToArray();

        static string[] Text(System.Collections.Generic.IReadOnlyList<StepResult> steps) => steps.Select(s => s.Number + " " + s.Title + " " + s.Status).ToArray();

        static readonly StepResult[] LastRun = Steps("1 Arrange Success", "2 Act Failed", "3 Assert Skipped");

        [Fact]
        public void A_buffer_with_the_same_steps_keeps_the_last_run_statuses()
        {
            var shown = StepListing.AfterBufferRead(LastRun, Steps("1 Arrange Pending", "2 Act Pending", "3 Assert Pending"));

            Assert.Equal(new[] { "1 Arrange Success", "2 Act Failed", "3 Assert Skipped" }, Text(shown));
        }

        [Fact]
        public void A_buffer_shows_a_new_or_renamed_step_Pending_and_the_others_keep_their_status()
        {
            var shown = StepListing.AfterBufferRead(LastRun, Steps("1 Arrange Pending", "2 Write Pending"));

            Assert.Equal(new[] { "1 Arrange Success", "2 Write Pending" }, Text(shown));
        }

        [Fact]
        public void A_run_of_all_steps_starts_with_every_step_Pending_and_then_shows_the_run()
        {
            Assert.Equal(new[] { "1 Arrange Pending", "2 Act Pending", "3 Assert Pending" }, Text(StepListing.AtRunStart(LastRun, null)));
            var update = Steps("1 Arrange Running", "2 Act Pending", "3 Assert Pending");
            Assert.Equal(Text(update), Text(StepListing.AfterRunUpdate(LastRun, update, null)));
        }

        [Fact]
        public void A_run_of_one_step_changes_only_that_step_and_the_others_keep_their_last_status()
        {
            Assert.Equal(new[] { "1 Arrange Success", "2 Act Pending", "3 Assert Skipped" }, Text(StepListing.AtRunStart(LastRun, 2)));

            var shown = StepListing.AfterRunUpdate(LastRun, Steps("1 Arrange Skipped", "2 Act Success", "3 Assert Skipped"), 2);

            Assert.Equal(new[] { "1 Arrange Success", "2 Act Success", "3 Assert Skipped" }, Text(shown));
        }

        [Fact]
        public void A_run_of_one_step_of_a_changed_script_shows_the_new_steps_Pending()
        {
            var shown = StepListing.AfterRunUpdate(LastRun, Steps("1 Load Skipped", "2 Act Success"), 2);

            Assert.Equal(new[] { "1 Load Pending", "2 Act Success" }, Text(shown));
        }

        [Fact]
        public void A_buffer_that_still_has_its_cleanup_keeps_the_last_cleanup_status_with_the_mode_it_now_has()
        {
            var shown = StepListing.CleanupAfterBufferRead(new CleanupResult(CleanupMode.Always, StepStatus.Failed), new CleanupResult(CleanupMode.OnSuccess, StepStatus.Pending));

            Assert.Equal(CleanupMode.OnSuccess, shown.Mode);
            Assert.Equal(StepStatus.Failed, shown.Status);
        }

        static readonly CheckResult[] TwoChecks = { new CheckResult("a child outbox appears", true), new CheckResult("the child targets Outlook", false) };

        [Fact]
        public void The_checks_of_the_last_run_stay_while_the_buffer_keeps_the_step_and_go_when_it_runs_again()
        {
            var lastRun = new[] { new StepResult(1, "Arrange", StepStatus.Success), new StepResult(2, "Act", StepStatus.Failed, TwoChecks) };

            var shown = StepListing.AfterBufferRead(lastRun, Steps("1 Arrange Pending", "2 Act Pending"));
            Assert.Equal(TwoChecks, shown[1].Checks);
            Assert.Empty(StepListing.AfterBufferRead(lastRun, Steps("1 Arrange Pending", "2 Write Pending"))[1].Checks);
            Assert.Empty(StepListing.AtRunStart(lastRun, null)[1].Checks);
            Assert.Equal(TwoChecks, StepListing.AtRunStart(lastRun, 1)[1].Checks);
            Assert.Equal(TwoChecks, StepListing.AfterRunUpdate(lastRun, Steps("1 Arrange Success", "2 Act Skipped"), 1)[1].Checks);
        }

        [Fact]
        public void The_cleanup_keeps_its_checks_while_the_buffer_keeps_it_and_drops_them_when_it_runs_again()
        {
            var lastRun = new CleanupResult(CleanupMode.Always, StepStatus.Failed, checks: TwoChecks);

            Assert.Equal(TwoChecks, StepListing.CleanupAfterBufferRead(lastRun, new CleanupResult(CleanupMode.OnSuccess, StepStatus.Pending)).Checks);
            Assert.Equal(TwoChecks, lastRun.With(StepStatus.Success).Checks);
            Assert.Empty(lastRun.Reset().Checks);
            Assert.Equal(StepStatus.Pending, lastRun.Reset().Status);
        }

        [Fact]
        public void A_buffer_that_gains_or_loses_its_cleanup_shows_it_Pending_or_not_at_all()
        {
            Assert.Equal(StepStatus.Pending, StepListing.CleanupAfterBufferRead(null, new CleanupResult(CleanupMode.Always, StepStatus.Pending)).Status);
            Assert.Null(StepListing.CleanupAfterBufferRead(new CleanupResult(CleanupMode.Always, StepStatus.Success), null));
        }
    }
}
