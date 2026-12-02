using System;
using System.Collections.Generic;
using XrmRun.Core;
using Xunit;

namespace XrmRun.Core.Tests
{
    // Spec 9, 10.3: the run history's order, run ids and the lines it shows.
    public class RunHistoryTests
    {
        [Theory]
        [InlineData("20261130-115210-a3f9", true)]
        [InlineData("20261130-115210-A3F9", false)]
        [InlineData("20261130-115210", false)]
        [InlineData("notes", false)]
        [InlineData("20261130-115210-a3f9x", false)]
        [InlineData("20261130-115210-a3f9-Outlook", true)]
        [InlineData("20261130-115210-a3f9-", false)]
        [InlineData(null, false)]
        public void A_run_folder_is_named_after_a_run_id(string name, bool isRunId) => Assert.Equal(isRunId, RunHistory.IsRunId(name));

        [Fact]
        public void Newest_run_first_by_the_time_of_its_run_id_then_by_creation()
        {
            var t = new DateTime(2026, 11, 30, 10, 0, 0, DateTimeKind.Utc);
            var runs = new List<(string, DateTime)>
            {
                ("20261130-115210-ffff", t.AddSeconds(1)),
                ("20261130-115211-0000", t),
                ("20261130-115210-0000", t.AddSeconds(2))
            };

            runs.Sort(RunHistory.Newest);

            Assert.Equal(new[] { "20261130-115211-0000", "20261130-115210-0000", "20261130-115210-ffff" }, runs.ConvertAll(r => r.Item1));
        }

        [Theory]
        [InlineData(0, "0 ms")]
        [InlineData(420, "420 ms")]
        [InlineData(8312, "8.3 s")]
        [InlineData(59949, "59.9 s")]
        [InlineData(59999, "1 min 0 s")]
        [InlineData(125000, "2 min 5 s")]
        public void Duration_reads_as_ms_s_or_min(long ms, string text) => Assert.Equal(text, RunHistory.Duration(ms));

        [Fact]
        public void Details_give_alias_mode_dry_run_and_duration()
        {
            Assert.Equal("dev · Bridge · DryRun · 8.3 s", RunHistoryEntry.Read("id", "f", "Success", "dev", "Bridge", true, 8312).Details);
            Assert.Equal("uat · Manual · DryRun off · 420 ms", RunHistoryEntry.Read("id", "f", "Failed", "uat", "Manual", false, 420).Details);
            Assert.Equal("Manual", RunHistoryEntry.Read("id", "f", "Failed", null, "Manual", null, null).Details);
        }

        [Theory]
        [InlineData("20261130-115210-a3f9-Slowflow", "20261130-115210-a3f9")]
        [InlineData("20261130-115210-a3f9", "20261130-115210-a3f9")]
        public void The_run_id_alone_drops_the_scenario_of_the_folder_name(string folder, string runId) =>
            Assert.Equal(runId, RunHistoryEntry.Read(folder, "f", "Success", null, null, null, null).RunIdOnly);

        [Fact]
        public void Checks_read_as_passed_of_total_and_a_failed_one_shows()
        {
            var entry = RunHistoryEntry.Read("id", "f", "Failed", null, null, null, null, "Outlook", (2, 3));

            Assert.Equal("Outlook", entry.ScenarioText);
            Assert.Equal("2/3", entry.ChecksText);
            Assert.True(entry.AnyCheckFailed);
            Assert.Equal("(file values)", RunHistoryEntry.Read("id", "f", "Success", null, null, null, null).ScenarioText);
        }

        [Fact]
        public void An_unreadable_run_shows_its_problem()
        {
            var entry = RunHistoryEntry.Unreadable("id", "f", "run.json has no status.");

            Assert.Equal(RunHistoryEntry.UnreadableStatus, entry.Status);
            Assert.Equal("run.json has no status.", entry.Details);
        }

        [Fact]
        public void An_empty_history_says_no_runs_yet_unless_told_why()
        {
            Assert.Equal(RunHistory.NoRuns, new RunHistory(new RunHistoryEntry[0], 0).Note);
            Assert.Equal("No repo folder yet.", RunHistory.Empty("No repo folder yet.").Note);
            Assert.Null(new RunHistory(new[] { RunHistoryEntry.Unfinished("id", "f") }, 1).Note);
        }

        [Fact]
        public void Past_log_header_gives_run_status_details_and_folder()
        {
            var entry = RunHistoryEntry.Read("20261130-115210-a3f9", @"C:\repo\.xrmrun\runs\Hello\20261130-115210-a3f9", "Success", "dev", "Bridge", true, 8312);

            Assert.Equal(
                new[] { "Past run 20261130-115210-a3f9 · Success · dev · Bridge · DryRun · 8.3 s", @"Run folder: C:\repo\.xrmrun\runs\Hello\20261130-115210-a3f9" },
                entry.PastLogHeader(12, 12));
        }

        [Fact]
        public void Past_log_header_drops_empty_details()
        {
            var entry = RunHistoryEntry.Read("20261130-115210-a3f9", "f", "Failed", null, null, null, null);

            Assert.Equal("Past run 20261130-115210-a3f9 · Failed", entry.PastLogHeader(0, 0)[0]);
        }

        [Fact]
        public void Past_log_header_says_when_the_log_is_cut()
        {
            var header = RunHistoryEntry.Unfinished("20261130-115210-a3f9", "f").PastLogHeader(5000, 7200);

            Assert.Equal(3, header.Count);
            Assert.Equal("Showing the last 5000 of 7200 lines. The whole log is in log.txt.", header[2]);
        }

        // Spec 10.3: a run of another alias than the tab's says so in its band; one of the tab's alias (any case) or of none doesn't.
        [Fact]
        public void Past_log_header_names_another_environment()
        {
            var entry = RunHistoryEntry.Read("20261130-115210-a3f9", "f", "Success", "prod", "Manual", false, 900, tag: "Prod");

            var header = entry.PastLogHeader(1, 1, "dev");

            Assert.Equal(new[] { "Past run 20261130-115210-a3f9 · Success · prod · Manual · DryRun off · 900 ms",
                "Another environment: this run was on prod (Prod), not on this tab's dev.", "Run folder: f" }, header);
            Assert.Equal(2, entry.PastLogHeader(1, 1, "PROD").Count);
            Assert.Equal(2, RunHistoryEntry.Unfinished("20261130-115210-a3f9", "f").PastLogHeader(1, 1, "dev").Count);
        }

        [Theory]
        [InlineData("dev", "dev", true)]
        [InlineData(" Dev ", "DEV", true)]
        [InlineData("prod", "dev", false)]
        [InlineData(null, "dev", true)]
        [InlineData("prod", null, true)]
        public void A_tab_lists_its_aliass_runs_and_those_without_one(string runAlias, string tabAlias, bool listed)
        {
            var entry = RunHistoryEntry.Read("20261130-115210-a3f9", "f", "Success", runAlias, "Manual", true, 1);

            Assert.Equal(listed, RunHistory.Lists(entry, tabAlias));
        }

        [Fact]
        public void A_run_of_another_tag_is_marked_and_one_without_a_tag_is_not()
        {
            Assert.True(RunHistoryEntry.Read("id", "f", "Success", "prod", "Manual", true, 1, tag: "Prod").HasOtherTag("Dev"));
            Assert.False(RunHistoryEntry.Read("id", "f", "Success", "dev", "Manual", true, 1, tag: "Dev").HasOtherTag("Dev"));
            Assert.False(RunHistoryEntry.Read("id", "f", "Success", "dev", "Manual", true, 1).HasOtherTag("Dev"));
        }

        [Fact]
        public void An_empty_history_with_other_aliases_runs_says_where_they_are()
        {
            Assert.Equal(RunHistory.NoRunsHere, new RunHistory(new RunHistoryEntry[0], 0, otherEnvironments: 2).Note);
            Assert.Equal(RunHistory.NoRuns, new RunHistory(new RunHistoryEntry[0], 0).Note);
        }

        [Fact]
        public void More_runs_than_read_can_be_shown()
        {
            Assert.True(new RunHistory(new[] { RunHistoryEntry.Unfinished("id", "f") }, 2).HasMore);
            Assert.False(new RunHistory(new[] { RunHistoryEntry.Unfinished("id", "f") }, 1).HasMore);
        }
    }
}
