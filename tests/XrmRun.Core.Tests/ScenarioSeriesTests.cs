using XrmRun.Core;
using Xunit;

namespace XrmRun.Core.Tests
{
    // Spec 4.6, 6.8, ADR-0006: Failed goes on; Blocked, Cancelled and CompileError stop the series; its status is the one that
    // stopped it, else Failed when any run failed, else Success.
    public class ScenarioSeriesTests
    {
        [Theory]
        [InlineData(RunStatus.Success, false)]
        [InlineData(RunStatus.Failed, false)]
        [InlineData(RunStatus.Blocked, true)]
        [InlineData(RunStatus.Cancelled, true)]
        [InlineData(RunStatus.CompileError, true)]
        public void Only_a_block_a_cancel_or_a_compile_error_stops_the_series(RunStatus status, bool stops) => Assert.Equal(stops, ScenarioSeries.Stops(status));

        [Fact]
        public void Every_run_passed_is_Success() => Assert.Equal(RunStatus.Success, ScenarioSeries.StatusOf(new[] { RunStatus.Success, RunStatus.Success }));

        [Fact]
        public void One_failed_run_among_passed_ones_is_Failed() =>
            Assert.Equal(RunStatus.Failed, ScenarioSeries.StatusOf(new[] { RunStatus.Success, RunStatus.Failed, RunStatus.Success }));

        [Theory]
        [InlineData(RunStatus.Blocked)]
        [InlineData(RunStatus.Cancelled)]
        public void The_run_that_stopped_the_series_gives_its_status_even_after_a_failed_one(RunStatus stopper) =>
            Assert.Equal(stopper, ScenarioSeries.StatusOf(new[] { RunStatus.Failed, stopper }));

        [Fact]
        public void No_run_is_Success() => Assert.Equal(RunStatus.Success, ScenarioSeries.StatusOf(new RunStatus[0]));

        [Fact]
        public void The_status_line_counts_passed_and_failed_runs() =>
            Assert.Equal("Failed · 3 scenarios: 2 passed, 1 failed", ScenarioSeries.StatusLine(new[] { RunStatus.Success, RunStatus.Failed, RunStatus.Success }, 3));

        [Fact]
        public void The_status_line_counts_the_scenarios_a_stop_left_out() =>
            Assert.Equal("Cancelled · 3 scenarios: 1 passed, 1 cancelled, 1 not run", ScenarioSeries.StatusLine(new[] { RunStatus.Success, RunStatus.Cancelled }, 3));

        [Fact]
        public void The_status_line_of_one_scenario_is_singular() =>
            Assert.Equal("Success · 1 scenario: 1 passed", ScenarioSeries.StatusLine(new[] { RunStatus.Success }, 1));

        [Fact]
        public void The_progress_names_the_run_and_the_scenario() => Assert.Equal("Scenario 2/3 · Outlook", ScenarioSeries.Progress(2, 3, "Outlook"));
    }
}
