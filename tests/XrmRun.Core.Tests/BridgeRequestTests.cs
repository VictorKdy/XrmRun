using XrmRun.Core;
using Xunit;

namespace XrmRun.Core.Tests
{
    public class BridgeRequestTests
    {
        const string Repo = @"C:\repos\contoso";

        static string Refusal(string line, string repoRoot = Repo)
        {
            Assert.False(BridgeRequest.TryParse(line, repoRoot, out var request, out var error));
            Assert.Null(request);
            return error;
        }

        static BridgeRequest Parsed(string line)
        {
            Assert.True(BridgeRequest.TryParse(line, Repo, out var request, out var error), error);
            return request;
        }

        [Fact]
        public void A_run_request_of_one_step_survives_a_round_trip()
        {
            var sent = new BridgeRequest(BridgeCommand.Run, Repo + @"\scripts\MigrateAccounts.cs", step: 2, all: false);

            var got = Parsed(sent.ToLine());

            Assert.Equal(1, got.Version);
            Assert.Equal(BridgeCommand.Run, got.Command);
            Assert.Equal(Repo + @"\scripts\MigrateAccounts.cs", got.Path);
            Assert.Equal(2, got.Step);
            Assert.False(got.All);
        }

        [Fact]
        public void A_validate_request_survives_a_round_trip()
        {
            var got = Parsed(new BridgeRequest(BridgeCommand.Validate, Repo + @"\Hello.cs", null, false).ToLine());

            Assert.Equal(BridgeCommand.Validate, got.Command);
            Assert.Null(got.Step);
        }

        [Fact]
        public void Parses_the_line_the_cli_sends()
        {
            var got = Parsed("{\"v\":1,\"cmd\":\"run\",\"path\":\"C:\\\\repos\\\\contoso\\\\a.cs\",\"step\":null,\"all\":true}");

            Assert.Equal(BridgeCommand.Run, got.Command);
            Assert.Equal(@"C:\repos\contoso\a.cs", got.Path);
            Assert.Null(got.Step);
            Assert.True(got.All);
        }

        [Fact]
        public void A_missing_all_and_step_mean_every_step()
        {
            var got = Parsed("{\"v\":1,\"cmd\":\"run\",\"path\":\"C:\\\\repos\\\\contoso\\\\a.cs\"}");

            Assert.Null(got.Step);
            Assert.False(got.All);
        }

        [Fact]
        public void Fields_XrmRun_does_not_know_are_ignored()
        {
            Assert.Equal(BridgeCommand.Validate, Parsed("{\"v\":1,\"cmd\":\"validate\",\"path\":\"C:\\\\repos\\\\contoso\\\\a.cs\",\"client\":\"xrmrun.ps1\"}").Command);
        }

        [Theory]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData(null)]
        public void An_empty_line_is_refused(string line)
        {
            Assert.Equal("The request is empty. Send one JSON object on one line: {\"v\":1,\"cmd\":\"validate\",\"path\":\"<full path>\"}.", Refusal(line));
        }

        [Theory]
        [InlineData("run C:\\repos\\contoso\\a.cs")]
        [InlineData("{\"v\":1,\"cmd\":\"run\"")]
        [InlineData("{\"v\":1,\"cmd\":\"run\",\"path\":\"C:\\\\repos\\\\contoso\\\\a.cs\"} {\"v\":1}")]
        [InlineData("[1,2]")]
        [InlineData("42")]
        [InlineData("{\"v\":\"one\",\"cmd\":\"run\",\"path\":\"C:\\\\repos\\\\contoso\\\\a.cs\"}")]
        [InlineData("{\"v\":1,\"cmd\":\"run\",\"path\":\"C:\\\\repos\\\\contoso\\\\a.cs\",\"step\":\"two\"}")]
        public void A_line_that_is_not_a_request_object_is_refused(string line)
        {
            Assert.StartsWith("The request isn't valid JSON for protocol v1", Refusal(line));
        }

        [Theory]
        [InlineData("{\"v\":2,\"cmd\":\"run\",\"path\":\"C:\\\\repos\\\\contoso\\\\a.cs\"}", "Protocol version 2 isn't supported. This XrmRun speaks v1.")]
        [InlineData("{\"cmd\":\"run\",\"path\":\"C:\\\\repos\\\\contoso\\\\a.cs\"}", "The request has no protocol version. Send \"v\":1.")]
        public void An_unknown_or_missing_version_is_refused(string line, string expected)
        {
            Assert.Equal(expected, Refusal(line));
        }

        [Theory]
        [InlineData("{\"v\":1,\"cmd\":\"delete\",\"path\":\"C:\\\\repos\\\\contoso\\\\a.cs\"}", "Unknown command \"delete\". Use validate or run.")]
        [InlineData("{\"v\":1,\"cmd\":\"Run\",\"path\":\"C:\\\\repos\\\\contoso\\\\a.cs\"}", "Unknown command \"Run\". Use validate or run.")]
        [InlineData("{\"v\":1,\"path\":\"C:\\\\repos\\\\contoso\\\\a.cs\"}", "The request has no command. Use validate or run.")]
        public void An_unknown_or_missing_command_is_refused(string line, string expected)
        {
            Assert.Equal(expected, Refusal(line));
        }

        [Fact]
        public void A_request_without_a_path_is_refused()
        {
            Assert.Equal("The request has no path. Send the script's full path.", Refusal("{\"v\":1,\"cmd\":\"validate\"}"));
        }

        [Fact]
        public void A_relative_path_is_refused()
        {
            Assert.Equal("The path scripts\\a.cs isn't a full path. Send the script's full path.", Refusal(new BridgeRequest(BridgeCommand.Run, @"scripts\a.cs", null, false).ToLine()));
        }

        [Theory]
        [InlineData(@"C:\repos\other\a.cs")]
        [InlineData(@"C:\repos\contoso-old\a.cs")]
        [InlineData(@"C:\repos\contoso\..\other\a.cs")]
        [InlineData(@"D:\a.cs")]
        public void A_path_outside_the_repo_root_is_refused(string path)
        {
            Assert.Equal("The path " + path + " is outside the repo folder " + Repo + ". XrmRun runs only scripts inside it.",
                Refusal(new BridgeRequest(BridgeCommand.Run, path, null, false).ToLine()));
        }

        [Fact]
        public void The_repo_root_itself_is_refused()
        {
            Assert.StartsWith("The path " + Repo + " is outside the repo folder", Refusal(new BridgeRequest(BridgeCommand.Run, Repo, null, false).ToLine()));
        }

        [Theory]
        [InlineData(@"c:\REPOS\Contoso\scripts\a.cs")]
        [InlineData(@"C:\repos\contoso\scripts\..\a.cs")]
        public void A_path_inside_the_repo_root_is_taken_whatever_its_case_or_dots(string path)
        {
            Assert.Equal(path, Parsed(new BridgeRequest(BridgeCommand.Run, path, null, false).ToLine()).Path);
        }

        [Fact]
        public void A_repo_root_given_with_a_trailing_backslash_still_holds_its_scripts()
        {
            Assert.True(BridgeRequest.TryParse(new BridgeRequest(BridgeCommand.Run, Repo + @"\a.cs", null, false).ToLine(), Repo + @"\", out _, out var error), error);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        public void Without_a_repo_folder_every_path_is_refused(string repoRoot)
        {
            Assert.Equal("XrmRun has no repo folder yet. Pick it in XrmRun's Settings window, then retry.",
                Refusal(new BridgeRequest(BridgeCommand.Run, Repo + @"\a.cs", null, false).ToLine(), repoRoot));
        }

        [Fact]
        public void A_path_with_characters_a_path_cannot_hold_is_refused()
        {
            Assert.Equal("The path C:\\repos\\contoso\\a|b.cs isn't a valid file path.", Refusal(new BridgeRequest(BridgeCommand.Run, Repo + @"\a|b.cs", null, false).ToLine()));
        }

        [Theory]
        [InlineData(0)]
        [InlineData(-1)]
        public void A_step_below_one_is_refused(int step)
        {
            Assert.Equal("Step " + step + " doesn't exist: steps are numbered from 1.", Refusal(new BridgeRequest(BridgeCommand.Run, Repo + @"\a.cs", step, false).ToLine()));
        }

        [Fact]
        public void A_step_and_all_together_are_refused()
        {
            Assert.Equal("The request asks for step 2 and for all steps. Send one of them.", Refusal(new BridgeRequest(BridgeCommand.Run, Repo + @"\a.cs", 2, true).ToLine()));
        }

        [Fact]
        public void A_run_of_one_scenario_survives_a_round_trip()
        {
            var got = Parsed(new BridgeRequest(BridgeCommand.Run, Repo + @"\a.cs", 2, false, "Slow flow").ToLine());

            Assert.Equal("Slow flow", got.Scenario);
            Assert.False(got.AllScenarios);
            Assert.Equal(2, got.Step);
        }

        [Fact]
        public void A_run_of_every_scenario_survives_a_round_trip()
        {
            var got = Parsed(new BridgeRequest(BridgeCommand.Run, Repo + @"\a.cs", null, true, allScenarios: true).ToLine());

            Assert.Null(got.Scenario);
            Assert.True(got.AllScenarios);
        }

        // Old clients never send them: the line stays the one every XrmRun took.
        [Fact]
        public void A_request_without_scenarios_has_no_scenario_fields()
        {
            Assert.Equal("{\"v\":1,\"cmd\":\"run\",\"path\":\"C:\\\\repos\\\\contoso\\\\a.cs\",\"step\":null,\"all\":true}", new BridgeRequest(BridgeCommand.Run, Repo + @"\a.cs", null, true).ToLine());
        }

        [Fact]
        public void A_scenario_and_all_scenarios_together_are_refused()
        {
            Assert.Equal("The request asks for scenario \"Outlook\" and for all scenarios. Send one of them.",
                Refusal("{\"v\":1,\"cmd\":\"run\",\"path\":\"C:\\\\repos\\\\contoso\\\\a.cs\",\"scenario\":\"Outlook\",\"allScenarios\":true}"));
        }

        [Theory]
        [InlineData("")]
        [InlineData("  ")]
        public void An_empty_scenario_is_refused(string scenario)
        {
            Assert.Equal("The request's scenario is empty. Send a scenario's name, or leave scenario out for the file's values.",
                Refusal("{\"v\":1,\"cmd\":\"run\",\"path\":\"C:\\\\repos\\\\contoso\\\\a.cs\",\"scenario\":\"" + scenario + "\"}"));
        }

        [Fact]
        public void A_validate_leaves_the_scenario_fields_out()
        {
            var got = Parsed("{\"v\":1,\"cmd\":\"validate\",\"path\":\"C:\\\\repos\\\\contoso\\\\a.cs\",\"scenario\":\"Outlook\",\"allScenarios\":true}");

            Assert.Null(got.Scenario);
            Assert.False(got.AllScenarios);
        }
    }
}
