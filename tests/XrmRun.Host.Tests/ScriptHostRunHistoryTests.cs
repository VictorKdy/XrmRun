using System;
using System.IO;
using System.Linq;
using XrmRun.Core;
using Xunit;

namespace XrmRun.Host.Tests
{
    // Spec 9, 10.3: the run history of a script, read from its run folders under the run root.
    public class ScriptHostRunHistoryTests : IDisposable
    {
        readonly string _repo = Path.Combine(Path.GetTempPath(), "XrmRunTests", Guid.NewGuid().ToString("N"));

        public ScriptHostRunHistoryTests() => Directory.CreateDirectory(_repo);

        public void Dispose()
        {
            try { Directory.Delete(_repo, true); } catch (IOException) { }
        }

        const string Hello = "using XrmRun;\npublic class Hello : IScript\n{\n    const string ScriptName = \"Hello\"; // @host\n    public void Run(Ctx ctx) { ctx.Log(\"hello\"); }\n}";

        string ScriptFolder => Path.Combine(_repo, ".xrmrun", "runs", "Hello");

        RunResult RunHello(bool dryRun = true) => ScriptHost.Run(new RunRequest(TestScripts.TargetingDev(dryRun ? Hello : Hello.Replace("public void Run", "const bool DryRun = false; // @host\n    public void Run")), _repo)
        {
            Alias = "dev", Service = TestTarget.Service()
        });

        // A run folder written by hand, with this run.json (null: none).
        string RunFolder(string runId, string runJson)
        {
            var folder = Path.Combine(ScriptFolder, runId);
            Directory.CreateDirectory(folder);
            if (runJson != null) File.WriteAllText(Path.Combine(folder, "run.json"), runJson);
            return folder;
        }

        static string RunJson(string status, string env = "dev", string mode = "Manual") =>
            "{\"v\":1,\"status\":\"" + status + "\",\"env\":\"" + env + "\",\"mode\":\"" + mode + "\",\"dryRun\":true,\"durationMs\":8312}";

        [Fact]
        public void Two_runs_are_listed_newest_first_with_their_run_json()
        {
            var first = RunHello();
            var second = RunHello(dryRun: false);

            var history = ScriptHost.ReadRunHistory(_repo, "Hello", null);

            Assert.Equal(new[] { second.RunId, first.RunId }, history.Entries.Select(e => e.RunId));
            Assert.Equal(2, history.Total);
            Assert.False(history.HasMore);
            Assert.Null(history.Note);
            var newest = history.Entries[0];
            Assert.Equal("Success", newest.Status);
            Assert.Equal(second.RunFolder, newest.Folder);
            Assert.StartsWith("dev · Manual · DryRun off · ", newest.Details);
            Assert.StartsWith("dev · Manual · DryRun · ", history.Entries[1].Details);
        }

        [Fact]
        public void Runs_are_ordered_by_the_time_their_run_id_names()
        {
            RunFolder("20261130-115210-ffff", RunJson("Success"));
            RunFolder("20261201-090000-0000", RunJson("Failed"));
            RunFolder("20261130-120000-1234", RunJson("Blocked"));

            var history = ScriptHost.ReadRunHistory(_repo, "Hello", null);

            Assert.Equal(new[] { "20261201-090000-0000", "20261130-120000-1234", "20261130-115210-ffff" }, history.Entries.Select(e => e.RunId));
            Assert.Equal(new[] { "Failed", "Blocked", "Success" }, history.Entries.Select(e => e.Status));
        }

        [Fact]
        public void A_run_json_that_cannot_be_read_is_listed_as_such()
        {
            RunFolder("20261130-115210-0001", "{ not json");
            RunFolder("20261130-115211-0002", "[1, 2]");
            RunFolder("20261130-115212-0003", "{\"v\":1}");
            RunFolder("20261130-115213-0004", RunJson("Success"));

            var history = ScriptHost.ReadRunHistory(_repo, "Hello", null);

            Assert.Equal(new[] { "Success", RunHistoryEntry.UnreadableStatus, RunHistoryEntry.UnreadableStatus, RunHistoryEntry.UnreadableStatus }, history.Entries.Select(e => e.Status));
            Assert.Equal("run.json has no status.", history.Entries[1].Problem);
            Assert.Equal("run.json is not a JSON object.", history.Entries[2].Problem);
            Assert.StartsWith("run.json can't be read: ", history.Entries[3].Problem);
            Assert.Equal(history.Entries[3].Problem, history.Entries[3].Details);
        }

        [Fact]
        public void A_run_folder_without_run_json_is_listed_as_unfinished()
        {
            RunFolder("20261130-115210-0001", null);

            var entry = Assert.Single(ScriptHost.ReadRunHistory(_repo, "Hello", null).Entries);

            Assert.Equal(RunHistoryEntry.UnfinishedStatus, entry.Status);
            Assert.NotNull(entry.Problem);
        }

        [Fact]
        public void Only_the_first_runs_up_to_the_limit_are_read_and_the_total_counts_them_all()
        {
            for (var i = 0; i < 7; i++) RunFolder("20261130-1152" + i.ToString("00") + "-000" + i, RunJson("Success"));

            var history = ScriptHost.ReadRunHistory(_repo, "Hello", null, limit: 5);

            Assert.Equal(5, history.Entries.Count);
            Assert.Equal(7, history.Total);
            Assert.True(history.HasMore);
            Assert.Equal("20261130-115206-0006", history.Entries[0].RunId);
            Assert.Equal("20261130-115202-0002", history.Entries[4].RunId);
        }

        [Fact]
        public void Folders_and_files_that_are_not_runs_are_left_out()
        {
            RunFolder("20261130-115210-0001", RunJson("Success"));
            Directory.CreateDirectory(Path.Combine(ScriptFolder, "notes"));
            File.WriteAllText(Path.Combine(ScriptFolder, "state.json"), "{}");
            File.WriteAllText(Path.Combine(ScriptFolder, "latest.json"), RunJson("Success"));

            var history = ScriptHost.ReadRunHistory(_repo, "Hello", null);

            Assert.Equal(new[] { "20261130-115210-0001" }, history.Entries.Select(e => e.RunId));
        }

        [Fact]
        public void A_script_without_runs_says_so()
        {
            var history = ScriptHost.ReadRunHistory(_repo, "Hello", null);

            Assert.Empty(history.Entries);
            Assert.Equal(RunHistory.NoRuns, history.Note);
        }

        [Fact]
        public void The_history_follows_the_run_root_of_the_policy()
        {
            var policy = LayerAPolicy.Defaults(EnvironmentTag.Dev);
            policy.RunRoot = "runs-elsewhere";
            ScriptHost.Run(new RunRequest(TestScripts.TargetingDev(Hello), _repo) { Alias = "dev", Service = TestTarget.Service(), Policy = policy });

            Assert.Single(ScriptHost.ReadRunHistory(_repo, "Hello", policy).Entries);
            Assert.Empty(ScriptHost.ReadRunHistory(_repo, "Hello", null).Entries);
        }

        [Fact]
        public void A_run_root_that_cannot_be_used_says_why()
        {
            var policy = LayerAPolicy.Defaults(EnvironmentTag.Dev);
            policy.RunRoot = ".git/runs";

            var history = ScriptHost.ReadRunHistory(_repo, "Hello", policy);

            Assert.Empty(history.Entries);
            Assert.Contains("is inside .git", history.Note);
        }

        [Fact]
        public void No_repo_folder_says_so()
        {
            var history = ScriptHost.ReadRunHistory(null, "Hello", null);

            Assert.Empty(history.Entries);
            Assert.NotNull(history.Note);
        }

        [Fact]
        public void A_past_run_log_gives_its_last_lines_and_how_many_it_has()
        {
            var folder = RunFolder("20261130-115210-0001", RunJson("Success"));
            File.WriteAllLines(Path.Combine(folder, "log.txt"), Enumerable.Range(1, 10).Select(i => "line " + i));

            var lines = ScriptHost.ReadRunLog(folder, 3, out var total);

            Assert.Equal(new[] { "line 8", "line 9", "line 10" }, lines);
            Assert.Equal(10, total);
        }

        [Fact]
        public void A_past_run_log_is_the_log_the_run_wrote()
        {
            var result = RunHello();

            var lines = ScriptHost.ReadRunLog(result.RunFolder, 100, out var total);

            Assert.Equal(result.Log, lines);
            Assert.Equal(result.Log.Count, total);
        }

        [Fact]
        public void The_script_name_is_the_const_else_the_file_name()
        {
            Assert.Equal("Hello", ScriptHost.ScriptName(ScriptHost.ReadConsts(Hello), @"C:\repo\Other.cs"));
            Assert.Equal("Other", ScriptHost.ScriptName(ScriptHost.ReadConsts("public class X { }"), @"C:\repo\Other.cs"));
            Assert.Equal("Other", ScriptHost.ScriptName(null, @"C:\repo\Other.cs"));
        }
    }
}
