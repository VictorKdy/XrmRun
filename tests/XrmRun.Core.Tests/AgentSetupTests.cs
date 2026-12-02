using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using XrmRun.Core;
using Xunit;

namespace XrmRun.Core.Tests
{
    // Spec 8.3, 11: the installed CLI, Abstractions DLL and scripts csproj template, found from the tool's private folder, and the
    // agent snippet built from them.
    public class AgentSetupTests
    {
        const string Folder = @"C:\Tools\XrmToolBox\Plugins\XrmRun";

        [Fact]
        public void Paths_sit_in_the_private_folder_and_its_cli_folder()
        {
            var setup = new AgentSetup(Folder);
            Assert.Equal(Folder + @"\cli\xrmrun.ps1", setup.CliPath);
            Assert.Equal(Folder + @"\XrmRun.Abstractions.dll", setup.AbstractionsPath);
            Assert.Equal(Folder + @"\cli\XrmRun.Scripts.csproj.template", setup.CsprojTemplatePath);
            Assert.Equal(Folder + @"\cli\AGENT.md", setup.AgentGuidePath);
            Assert.Equal(Folder + @"\cli\skills\xrmrun\SKILL.md", setup.SkillPath);
        }

        [Fact]
        public void Snippet_gives_the_installed_skill_and_where_to_copy_it()
        {
            var line = Lines(new AgentSetup(Folder).Snippet).Single(l => l.Contains("SKILL.md"));
            Assert.Contains("\"" + Folder + "\\cli\\skills\\xrmrun\\SKILL.md\"", line);
            // The whole folder: SKILL.md links to its references\ files.
            Assert.Contains(@"copy its folder (SKILL.md and references\) into this repo as .claude\skills\xrmrun\.", line);
        }

        [Fact]
        public void Snippet_offers_Quiet_on_validate_and_run_and_says_where_the_log_goes()
        {
            var setup = new AgentSetup(Folder);
            Assert.EndsWith(" [-Quiet]", setup.SnippetCommand("validate"));
            Assert.EndsWith(" [-Quiet]", setup.SnippetCommand("run"));
            Assert.DoesNotContain("-Quiet", setup.SnippetCommand("status"));
            Assert.Contains(Lines(setup.Snippet), l => l.StartsWith("- -Quiet prints only the waiting lines and the result", StringComparison.Ordinal) && l.Contains("log.txt"));
        }

        [Fact]
        public void Snippet_points_to_the_installed_agent_guide_before_the_commands()
        {
            var lines = Lines(new AgentSetup(Folder).Snippet).ToList();
            var guide = lines.FindIndex(l => l.StartsWith("- Before writing a script, read the agent guide", StringComparison.Ordinal) && l.EndsWith("\"" + Folder + "\\cli\\AGENT.md\"", StringComparison.Ordinal));
            var validate = lines.FindIndex(l => l.Contains("\" validate <path>"));
            Assert.True(guide >= 0, "no line gives the agent guide's path");
            Assert.True(guide < validate, "the agent guide comes after the commands");
        }

        [Fact]
        public void A_trailing_backslash_is_dropped_so_the_quoted_folder_stays_valid()
        {
            var setup = new AgentSetup(Folder + @"\");
            Assert.Equal(Folder, setup.PrivateFolder);
            Assert.Contains("-p:XrmRunFolder=\"" + Folder + "\"", setup.Snippet);
        }

        [Fact]
        public void Command_runs_the_cli_in_Windows_PowerShell_with_its_full_path_quoted()
        {
            var setup = new AgentSetup(Folder);
            Assert.Equal("powershell -NoProfile -ExecutionPolicy RemoteSigned -File \"" + Folder + "\\cli\\xrmrun.ps1\" status", setup.Command("status"));
        }

        // Agents in auto mode refuse a command holding -ExecutionPolicy Bypass but accept RemoteSigned (for that process only, needed
        // since Windows PowerShell defaults to Restricted), so the snippet and every file quoting it set RemoteSigned and nothing else.
        [Fact]
        public void The_snippet_the_guide_and_the_skill_set_no_execution_policy_but_RemoteSigned()
        {
            var guide = File.ReadAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Data", "AGENT.md"));
            foreach (var (name, text) in new[] { ("snippet", new AgentSetup(Folder).Snippet), ("AGENT.md", guide) }.Concat(SkillFiles))
            {
                foreach (Match m in Regex.Matches(text, @"-ExecutionPolicy\s+(\w+)", RegexOptions.IgnoreCase))
                    Assert.True(m.Groups[1].Value == "RemoteSigned", name + " sets the execution policy " + m.Groups[1].Value);
                Assert.True(!Regex.IsMatch(text, @"\b(Bypass|Unrestricted)\b"), name + " names Bypass or Unrestricted");
            }
        }

        [Fact]
        public void Snippet_gives_validate_run_and_status_with_the_installed_path()
        {
            var lines = Lines(new AgentSetup(Folder).Snippet);
            Assert.Contains(lines, l => l.EndsWith(" powershell -NoProfile -ExecutionPolicy RemoteSigned -File \"" + Folder + "\\cli\\xrmrun.ps1\" validate <path> [-Quiet]", StringComparison.Ordinal));
            Assert.Contains(lines, l => l.Contains("xrmrun.ps1\" run <path> [-All | -Step N] [-Scenario <name> | -AllScenarios] [-TimeoutSec 1800] [-Quiet]"));
            Assert.Contains(lines, l => l.EndsWith("xrmrun.ps1\" status", StringComparison.Ordinal));
        }

        [Fact]
        public void Snippet_lists_the_result_line_and_every_exit_code()
        {
            var snippet = new AgentSetup(Folder).Snippet;
            Assert.Contains("XRMRUN-RESULT", snippet);
            foreach (var code in new[] { "0 Success or Valid", "1 Failed", "2 CompileError", "3 Blocked", "4 Cancelled", "5 TimedOut", "10 no result" })
                Assert.Contains(code, snippet);
        }

        [Fact]
        public void Snippet_exit_codes_follow_the_run_status_exit_codes()
        {
            var line = Lines(new AgentSetup(Folder).Snippet).Single(l => l.Contains("Exit codes: "));
            foreach (RunStatus status in Enum.GetValues(typeof(RunStatus)))
                Assert.Contains(" " + status.ExitCode() + " " + status, line);
            Assert.Contains(", " + RunStatusExtensions.NoResultExitCode + " no result (", line);
        }

        [Fact]
        public void Snippet_says_where_the_csproj_template_is_and_how_to_build_with_it()
        {
            var snippet = new AgentSetup(Folder).Snippet;
            Assert.Contains("\"" + Folder + "\\cli\\XrmRun.Scripts.csproj.template\"", snippet);
            Assert.Contains("dotnet build XrmRun.Scripts.csproj -p:XrmRunFolder=\"" + Folder + "\"", snippet);
        }

        [Fact]
        public void Status_command_of_the_snippet_is_the_command_itself()
        {
            var setup = new AgentSetup(Folder);
            Assert.Equal(setup.Command("status"), setup.SnippetCommand("status"));
        }

        [Fact]
        public void Snippet_command_is_null_for_a_command_the_snippet_does_not_give()
        {
            Assert.Null(new AgentSetup(Folder).SnippetCommand("delete"));
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("   ")]
        public void A_missing_folder_is_refused(string folder)
        {
            Assert.Throws<ArgumentException>(() => new AgentSetup(folder));
        }

        // Spec 17: docs/AGENT.md quotes the snippet with <XrmRun folder> for the installed path, so the two can't drift apart.
        [Fact]
        public void Agent_guide_quotes_the_snippet_as_the_Settings_window_copies_it()
        {
            var guide = File.ReadAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Data", "AGENT.md")).Replace("\r\n", "\n");
            var snippet = new AgentSetup("<XrmRun folder>").Snippet.Replace("\r\n", "\n");
            Assert.Contains("```text\n" + snippet + "```", guide);
        }

        // The xrmrun agent skill (skills/xrmrun/SKILL.md) quotes the snippet's commands in short form; each must be one the snippet gives.
        static readonly string Skill = File.ReadAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Data", "xrmrun-skill.md")).Replace("\r\n", "\n");
        static readonly AgentSetup Placeholder = new AgentSetup("<XrmRun folder>");

        // Its reference files (skills/xrmrun/references/*.md), by file name, which quote commands the same way.
        static readonly string ReferencesFolder = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Data", "xrmrun-skill-references");
        static readonly (string Name, string Text)[] References = Directory.GetFiles(ReferencesFolder, "*.md").OrderBy(f => f, StringComparer.Ordinal)
            .Select(f => (Path.GetFileName(f), File.ReadAllText(f).Replace("\r\n", "\n"))).ToArray();
        static readonly (string Name, string Text)[] SkillFiles = new[] { ("SKILL.md", Skill) }.Concat(References).ToArray();

        [Fact]
        public void Skill_quotes_only_cli_commands_and_options_the_snippet_gives()
        {
            var inSkill = Regex.Matches(Skill, "`xrmrun\\.ps1 ([^`]+)`").Cast<Match>().Select(m => m.Groups[1].Value).ToList();
            Assert.Contains("status", inSkill);
            Assert.Contains("validate <path> -Quiet", inSkill);
            Assert.Contains("run <path> -Quiet", inSkill);
            foreach (var (name, text) in SkillFiles)
                foreach (var arguments in Regex.Matches(text, "`xrmrun\\.ps1 ([^`]+)`").Cast<Match>().Select(m => m.Groups[1].Value))
                {
                    var tokens = Tokens(arguments);
                    var given = Placeholder.SnippetCommand(tokens[0]);
                    Assert.True(given != null, "the snippet gives no '" + tokens[0] + "' command, quoted in " + name + " as: " + arguments);
                    var options = Tokens(given.Substring(Placeholder.Command("").Length));
                    foreach (var token in tokens)
                        Assert.True(options.Contains(token), "the snippet's '" + tokens[0] + "' command has no '" + token + "', quoted in " + name + " as: " + arguments);
                }
        }

        // A command outside backticks (a code block line) would escape the check above.
        [Fact]
        public void Skill_files_quote_cli_commands_only_inline()
        {
            foreach (var (name, text) in SkillFiles)
            {
                var bare = Regex.Matches(text, @"(?m)^[ \t>]*(?:PS[^>]*> )?xrmrun\.ps1 .*$").Cast<Match>().Select(m => m.Value).FirstOrDefault();
                Assert.True(bare == null, name + " quotes a command outside backticks: " + bare);
            }
        }

        // SKILL.md sends the agent to each reference file, one level deep, and every relative link of the skill reaches a shipped file.
        [Fact]
        public void Skill_links_every_reference_file_and_each_link_resolves()
        {
            Assert.NotEmpty(References);
            foreach (var (name, _) in References)
                Assert.Contains("](references/" + name + ")", Skill);
            var shipped = SkillFiles.Select(f => f.Name == "SKILL.md" ? "SKILL.md" : "references/" + f.Name).ToList();
            foreach (var (name, text) in SkillFiles)
            {
                var dir = name == "SKILL.md" ? "" : "references/";
                foreach (Match m in Regex.Matches(text, @"\]\(([^)#\s]+)(#[^)]*)?\)"))
                {
                    var target = m.Groups[1].Value;
                    if (Regex.IsMatch(target, "^[a-z][a-z0-9+.-]*:")) continue;
                    var resolved = target.StartsWith("../", StringComparison.Ordinal) ? target.Substring(3) : dir + target;
                    Assert.True(shipped.Contains(resolved), name + " links to " + target + ", which the skill folder doesn't hold");
                }
            }
        }

        [Fact]
        public void Skill_spells_out_the_snippet_prefix_its_heading_the_guide_and_the_build_line()
        {
            Assert.Contains("`" + Placeholder.Command("").TrimEnd() + "`", Skill);
            Assert.Contains("`" + Lines(Placeholder.Snippet)[0] + "`", Skill);
            Assert.Contains("`" + AgentSetup.CliFolder + "\\" + AgentSetup.AgentGuideFile + "`", Skill);
            var build = "dotnet build " + AgentSetup.CsprojFile + " -p:XrmRunFolder=\"<XrmRun folder>\"";
            Assert.Contains("`" + build + "`", Skill);
            Assert.Contains(build, Placeholder.Snippet);
        }

        [Fact]
        public void Skill_names_each_exit_code_as_the_snippet_does()
        {
            var line = Lines(Placeholder.Snippet).Single(l => l.Contains("Exit codes: "));
            var codes = Regex.Matches(line.Substring(line.IndexOf("Exit codes: ", StringComparison.Ordinal)), @"(\d+) ([A-Za-z ]+)").Cast<Match>()
                .ToDictionary(m => m.Groups[1].Value, m => m.Groups[2].Value.Trim());
            var named = SkillFiles.SelectMany(f => Regex.Matches(f.Text, @"exit (\d+) \(([^)]+)\)").Cast<Match>()).ToList();
            Assert.NotEmpty(named);
            foreach (var m in named)
            {
                var status = m.Groups[2].Value.Trim('`');
                Assert.True(codes.ContainsKey(m.Groups[1].Value), "the snippet has no exit code " + m.Groups[1].Value);
                Assert.True(codes[m.Groups[1].Value].Split(new[] { " or " }, StringSplitOptions.None).Contains(status), "the snippet's exit " + m.Groups[1].Value + " is '" + codes[m.Groups[1].Value] + "', the skill says " + status);
            }
        }

        [Fact]
        public void Skill_is_named_xrmrun_with_a_description()
        {
            Assert.StartsWith("---\nname: xrmrun\ndescription: XrmRun ", Skill);
        }

        static string[] Tokens(string arguments) => arguments.Split(new[] { ' ', '[', ']', '|' }, StringSplitOptions.RemoveEmptyEntries);

        static string[] Lines(string text) => text.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None).ToArray();
    }
}
