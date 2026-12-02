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
        public void A_run_of_a_scenario_with_checks_lists_its_scenario_and_how_many_checks_held()
        {
            var source = TestScripts.TargetingDev("using XrmRun;\n[Scenario(\"Slow flow\", \"TimeoutSec=300\")]\npublic class Hello : IScript\n{\n"
                + "    const string ScriptName = \"Hello\"; // @host\n    const int TimeoutSec = 120; // @param\n"
                + "    public void Run(Ctx ctx) { ctx.Expect(TimeoutSec == 300, \"the scenario's timeout\"); ctx.Expect(false, \"a check that fails\"); ctx.Expect(true, \"one more\"); }\n}");
            var withScenario = ScriptHost.Run(new RunRequest(source, _repo) { Alias = "dev", Service = TestTarget.Service(), Scenario = "Slow flow" });
            RunHello();

            var history = ScriptHost.ReadRunHistory(_repo, "Hello", null);

            var scenario = history.Entries.Single(e => e.RunId == withScenario.RunId + "-Slowflow");
            Assert.Equal("Slow flow", scenario.Scenario);
            Assert.Equal("Slow flow", scenario.ScenarioText);
            Assert.Equal("2/3", scenario.ChecksText);
            Assert.True(scenario.AnyCheckFailed);
            var plain = history.Entries.Single(e => e != scenario);
            Assert.Null(plain.Scenario);
            Assert.Equal("(file values)", plain.ScenarioText);
            Assert.Equal("", plain.ChecksText);
            Assert.False(plain.AnyCheckFailed);
        }

        [Fact]
        public void Checks_that_all_held_are_not_in_the_error_colour()
        {
            RunFolder("20261130-115210-0001", "{\"v\":1,\"status\":\"Success\",\"checks\":[{\"step\":1,\"message\":\"a\",\"ok\":true},{\"step\":1,\"message\":\"b\",\"ok\":true}]}");

            var entry = Assert.Single(ScriptHost.ReadRunHistory(_repo, "Hello", null).Entries);

            Assert.Equal("2/2", entry.ChecksText);
            Assert.False(entry.AnyCheckFailed);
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

        // Spec 10.3 (P7-12): a tab's history lists the runs of its alias; All environments lists the others too, with their tag.
        static string TaggedRunJson(string status, string env, string tag) =>
            "{\"v\":1,\"status\":\"" + status + "\",\"env\":\"" + env + "\",\"tag\":\"" + tag + "\",\"mode\":\"Manual\",\"dryRun\":true,\"durationMs\":8312}";

        void ThreeEnvironments()
        {
            RunFolder("20261130-115210-0001", TaggedRunJson("Success", "dev", "Dev"));
            RunFolder("20261130-115211-0002", TaggedRunJson("Failed", "prod", "Prod"));
            RunFolder("20261130-115212-0003", TaggedRunJson("Success", "DEV", "Dev"));
            RunFolder("20261130-115213-0004", TaggedRunJson("Success", "uat", "UAT"));
            RunFolder("20261130-115214-0005", null); // still going: its alias isn't known yet
        }

        [Fact]
        public void A_tabs_history_lists_only_its_aliass_runs_ignoring_case_and_counts_the_others()
        {
            ThreeEnvironments();

            var history = ScriptHost.ReadRunHistory(_repo, "Hello", null, alias: "dev");

            Assert.Equal(new[] { "20261130-115214-0005", "20261130-115212-0003", "20261130-115210-0001" }, history.Entries.Select(e => e.RunId));
            Assert.Equal(3, history.Total);
            Assert.Equal(2, history.OtherEnvironments);
            Assert.False(history.HasMore);
        }

        [Fact]
        public void All_environments_lists_every_run_with_its_tag_and_still_counts_the_others()
        {
            ThreeEnvironments();

            var history = ScriptHost.ReadRunHistory(_repo, "Hello", null, alias: "dev", allEnvironments: true);

            Assert.Equal(5, history.Entries.Count);
            Assert.Equal(5, history.Total);
            Assert.Equal(2, history.OtherEnvironments);
            var prod = history.Entries.Single(e => e.RunId == "20261130-115211-0002");
            Assert.Equal("Prod", prod.Tag);
            Assert.Equal("prod · Prod · Manual · DryRun · 8.3 s", prod.DetailsWithTag);
            Assert.True(prod.HasOtherTag("Dev"));
            Assert.False(history.Entries.Single(e => e.RunId == "20261130-115212-0003").HasOtherTag("Dev"));
        }

        [Fact]
        public void A_history_without_an_alias_lists_every_run_and_counts_nothing()
        {
            ThreeEnvironments();

            var history = ScriptHost.ReadRunHistory(_repo, "Hello", null);

            Assert.Equal(5, history.Entries.Count);
            Assert.Equal(0, history.OtherEnvironments);
        }

        [Fact]
        public void Paging_counts_only_the_aliass_runs()
        {
            for (var i = 0; i < 55; i++) RunFolder("20260101-0000" + i.ToString("00") + "-" + i.ToString("x4"), TaggedRunJson("Success", "uat", "UAT"));
            for (var i = 0; i < 3; i++) RunFolder("20260102-0000" + i.ToString("00") + "-" + i.ToString("x4"), TaggedRunJson("Success", "dev", "Dev"));

            var uat = ScriptHost.ReadRunHistory(_repo, "Hello", null, alias: "uat");
            var dev = ScriptHost.ReadRunHistory(_repo, "Hello", null, alias: "dev");

            Assert.Equal(50, uat.Entries.Count);
            Assert.Equal(55, uat.Total);
            Assert.True(uat.HasMore);
            Assert.All(uat.Entries, e => Assert.Equal("uat", e.Alias));
            Assert.Equal(3, dev.Entries.Count);
            Assert.Equal(55, dev.OtherEnvironments);
        }

        [Fact]
        public void A_history_with_only_other_aliases_runs_says_so()
        {
            RunFolder("20261130-115210-0001", TaggedRunJson("Success", "prod", "Prod"));

            var history = ScriptHost.ReadRunHistory(_repo, "Hello", null, alias: "dev");

            Assert.Empty(history.Entries);
            Assert.Equal(RunHistory.NoRunsHere, history.Note);
        }

        [Fact]
        public void A_run_json_written_again_is_read_again()
        {
            var folder = RunFolder("20261130-115210-0001", TaggedRunJson("Success", "dev", "Dev"));
            ScriptHost.ReadRunHistory(_repo, "Hello", null, alias: "dev");
            File.WriteAllText(Path.Combine(folder, "run.json"), TaggedRunJson("Cancelled", "prod", "Prod"));

            var history = ScriptHost.ReadRunHistory(_repo, "Hello", null, alias: "dev");

            Assert.Empty(history.Entries);
            Assert.Equal(1, history.OtherEnvironments);
        }

        [Fact]
        public void A_real_runs_history_entry_carries_its_tag()
        {
            RunHello();

            var entry = Assert.Single(ScriptHost.ReadRunHistory(_repo, "Hello", null, alias: "dev").Entries);

            Assert.Equal("Other", entry.Tag);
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
