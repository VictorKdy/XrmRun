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
        public void More_runs_than_read_can_be_shown()
        {
            Assert.True(new RunHistory(new[] { RunHistoryEntry.Unfinished("id", "f") }, 2).HasMore);
            Assert.False(new RunHistory(new[] { RunHistoryEntry.Unfinished("id", "f") }, 1).HasMore);
        }
    }
}
