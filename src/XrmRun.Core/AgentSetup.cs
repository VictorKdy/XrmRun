using System;
using System.Linq;

namespace XrmRun.Core
{
    /// <summary>
    /// Spec 8.3, 11, 17: where the installed XrmRun keeps the agent CLI (<c>cli\xrmrun.ps1</c>), the Abstractions DLL scripts compile
    /// against (spec 4.1), the scripts csproj template, the agent guide (<c>cli\AGENT.md</c>) and the agent skill (<c>cli\skills\xrmrun\SKILL.md</c>), all in the tool's private folder (<c>Plugins\XrmRun\</c>, ADR-0001), and
    /// the agent snippet: the lines a user pastes into their repo's CLAUDE.md or AGENTS.md, with those paths. The folder comes from
    /// the loaded assembly, never a fixed path.
    /// </summary>
    public sealed class AgentSetup
    {
        public const string CliFolder = "cli";
        public const string CliFile = "xrmrun.ps1";
        public const string AbstractionsFile = "XrmRun.Abstractions.dll";
        public const string CsprojTemplateFile = "XrmRun.Scripts.csproj.template";
        public const string CsprojFile = "XrmRun.Scripts.csproj";
        public const string AgentGuideFile = "AGENT.md";
        /// <summary>The xrmrun agent skill, under the cli folder, in the folder a repo copies to .claude\skills\.</summary>
        public const string SkillFile = @"skills\xrmrun\SKILL.md";
        public const string SkillTarget = @".claude\skills\xrmrun\SKILL.md";

        public AgentSetup(string privateFolder)
        {
            if (string.IsNullOrWhiteSpace(privateFolder)) throw new ArgumentException("The tool's private folder is needed.", nameof(privateFolder));
            // A trailing backslash would escape the closing quote of -p:XrmRunFolder="...".
            PrivateFolder = privateFolder.TrimEnd('\\', '/');
            string InCli(string file) => PrivateFolder + @"\" + CliFolder + @"\" + file;
            CliPath = InCli(CliFile);
            AbstractionsPath = PrivateFolder + @"\" + AbstractionsFile;
            CsprojTemplatePath = InCli(CsprojTemplateFile);
            AgentGuidePath = InCli(AgentGuideFile);
            SkillPath = InCli(SkillFile);
            Snippet = string.Join(Environment.NewLine, new[]
            {
                "## XrmRun scripts",
                "",
                "The C# scripts in this repo run in XrmToolBox through XrmRun, on the connection their TargetEnv const names. Run them only with the XrmRun CLI. The user turns the bridge on in XrmRun and decides there what runs may do.",
                "",
                "- Before writing a script, read the agent guide (script contract, reading the result, what to do when Blocked): \"" + AgentGuidePath + "\"",
                "- The agent skill (the loop and its safety rules), same version as the CLI: \"" + SkillPath + "\". For Claude Code, copy it into this repo as " + SkillTarget + ".",
                "- Check a script (compiles it, runs nothing): " + Command("validate <path> [-Quiet]"),
                "- Run a script: " + Command("run <path> [-All | -Step N] [-TimeoutSec 1800] [-Quiet]"),
                "- List the bridges XrmRun serves: " + Command("status"),
                "- -Quiet prints only the waiting lines and the result; the whole log stays in the run folder's log.txt.",
                "- The last line printed is the result: XRMRUN-RESULT {...} (the run.json). Exit codes: 0 Success or Valid, 1 Failed, 2 CompileError, 3 Blocked, 4 Cancelled, 5 TimedOut, 10 no result (no bridge for the TargetEnv, the bridge gone before its result, no TargetEnv, the script unreadable, bad arguments).",
                "- Compile the scripts locally: copy \"" + CsprojTemplatePath + "\" once into the scripts folder as " + CsprojFile + ", then run there: dotnet build " + CsprojFile + " -p:XrmRunFolder=\"" + PrivateFolder + "\"",
                ""
            });
        }

        /// <summary>The folder holding XrmRun's DLLs, without a trailing backslash.</summary>
        public string PrivateFolder { get; }

        public string CliPath { get; }

        public string AbstractionsPath { get; }

        public string CsprojTemplatePath { get; }

        /// <summary>The agent guide (docs/AGENT.md of the repo), shipped beside the CLI so it matches the installed version.</summary>
        public string AgentGuidePath { get; }

        /// <summary>The xrmrun agent skill (skills/xrmrun/SKILL.md of the repo), shipped beside the CLI so it matches the installed version.</summary>
        public string SkillPath { get; }

        /// <summary>The lines for a repo's CLAUDE.md or AGENTS.md (the Settings window's Copy agent snippet).</summary>
        public string Snippet { get; }

        /// <summary>The terminal command that runs the CLI with these arguments, in Windows PowerShell 5.1.</summary>
        public string Command(string arguments) => "powershell -NoProfile -ExecutionPolicy Bypass -File \"" + CliPath + "\" " + arguments;

        /// <summary>
        /// The command the snippet gives for a CLI command (validate, run, status), as written there, up to the end of its line; null
        /// when the snippet gives none. The self-test runs the status one.
        /// </summary>
        public string SnippetCommand(string command)
        {
            var start = Command(command);
            var line = Snippet.Split(new[] { Environment.NewLine }, StringSplitOptions.None).FirstOrDefault(l => l.Contains(start + " ") || l.EndsWith(start, StringComparison.Ordinal));
            return line?.Substring(line.IndexOf(start, StringComparison.Ordinal));
        }
    }
}
