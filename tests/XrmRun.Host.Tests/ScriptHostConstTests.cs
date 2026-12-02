using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using XrmRun.Core;
using Xunit;

namespace XrmRun.Host.Tests
{
    /// <summary>The script's consts (spec 4.2, 4.3) as a run shows them: the run folder name, params.json and CompileError entries.</summary>
    public class ScriptHostConstTests : IDisposable
    {
        readonly string _repo = Path.Combine(Path.GetTempPath(), "XrmRunTests", Guid.NewGuid().ToString("N"));

        public ScriptHostConstTests() => Directory.CreateDirectory(_repo);

        public void Dispose() => Directory.Delete(_repo, true);

        string ScriptFile => Path.Combine(_repo, "scripts", "MigrateAccounts.cs");

        // Every script targets the test alias dev (TestScripts.TargetingDev), added after its other members.
        RunResult RunScript(string source, string scriptPath = null) =>
            ScriptHost.Run(new RunRequest(TestScripts.TargetingDev(source), _repo) { Alias = "dev", Service = TestTarget.Service(), ScriptPath = scriptPath ?? ScriptFile });

        // A script with the given class members, otherwise valid.
        static string Script(params string[] members) =>
            "using XrmRun;\n\npublic class Migrate : IScript\n{\n" + string.Concat(members.Select(m => "    " + m + "\n")) + "    public void Run(Ctx ctx) { }\n}";

        // Members start on line 5 of Script(...).
        const int FirstMemberLine = 5;

        static JObject ReadJson(string path)
        {
            using (var reader = new JsonTextReader(new StringReader(File.ReadAllText(path))) { DateParseHandling = DateParseHandling.None })
                return JObject.Load(reader);
        }

        static JObject Params(RunResult result) => ReadJson(Path.Combine(result.RunFolder, "params.json"));

        static JObject HostValues(RunResult result) => (JObject)Params(result)["host"];

        static CompileDiagnostic SingleConstError(RunResult result)
        {
            Assert.Equal(RunStatus.CompileError, result.Status);
            var error = Assert.Single(result.CompileErrors);
            Assert.Equal("XR0001", error.Code);
            return error;
        }

        [Fact]
        public void The_ScriptName_host_const_names_the_run_folder()
        {
            var result = RunScript(Script("const string ScriptName = \"OutboxSharePointTest\"; // @host"));

            Assert.Equal(RunStatus.Success, result.Status);
            Assert.Equal(Path.Combine(_repo, ".xrmrun", "runs", "OutboxSharePointTest", result.RunId), result.RunFolder);
            Assert.Equal("OutboxSharePointTest", (string)ReadJson(Path.Combine(result.RunFolder, "run.json"))["script"]);
            Assert.Equal("OutboxSharePointTest", (string)HostValues(result)["ScriptName"]);
        }

        [Fact]
        public void Params_json_holds_every_host_const_default_when_the_script_sets_none()
        {
            // No TargetEnv either: the run is Blocked, after params.json is written.
            var result = ScriptHost.Run(new RunRequest(Script(), _repo) { Alias = "dev", Service = TestTarget.Service(), ScriptPath = ScriptFile });

            Assert.Equal(RunStatus.Blocked, result.Status);
            Assert.Equal(
                JToken.Parse(@"{ ""ScriptName"": ""MigrateAccounts"", ""TargetEnv"": null, ""DryRun"": true, ""BypassPlugins"": false,
                    ""BypassFlows"": false, ""RunAs"": """", ""Cleanup"": ""Always"", ""TrackChanges"": true }"),
                HostValues(result));
            Assert.Empty((JObject)Params(result)["params"]);
        }

        [Fact]
        public void Params_json_holds_the_host_and_param_values_the_script_sets()
        {
            var result = RunScript(Script(
                "const string ScriptName = \"OutboxSharePointTest\"; // @host",
                "const string TargetEnv = \"dev\";       // @host type=env",
                "const bool DryRun = false;            // @host desc=\"Real writes: the flow must fire\"",
                "const bool BypassPlugins = true;      // @host desc=\"Plugins create the child outbox\"",
                "const bool BypassFlows = true;        // @host",
                "const string RunAs = \"anna@contoso.com\"; // @host type=user",
                "const string Cleanup = \"OnSuccess\";  // @host options=Always|OnSuccess|Never",
                "const bool TrackChanges = false;      // @host",
                "const int TimeoutSec = 120;           // @param min=10 max=600 desc=\"PollUntil timeout\"",
                "const int Offset = -5;                // @param min=-10",
                "const string Target = \"SharePoint\";   // @param options=SharePoint|Outlook",
                "const bool Verbose = true;            // @param",
                "private const string Approver = \"\";  // @param type=user"));

            // params.json is written when the run folder is: before RunAs looks its user up (no anna in the fake, so the run fails).
            Assert.Equal("RunAs: no user with the email anna@contoso.com in this environment.", result.Message);
            Assert.Equal(
                JToken.Parse(@"{ ""ScriptName"": ""OutboxSharePointTest"", ""TargetEnv"": ""dev"", ""DryRun"": false, ""BypassPlugins"": true,
                    ""BypassFlows"": true, ""RunAs"": ""anna@contoso.com"", ""Cleanup"": ""OnSuccess"", ""TrackChanges"": false }"),
                HostValues(result));
            Assert.Equal(
                JToken.Parse(@"{ ""TimeoutSec"": 120, ""Offset"": -5, ""Target"": ""SharePoint"", ""Verbose"": true, ""Approver"": """" }"),
                Params(result)["params"]);
        }

        [Theory]
        [InlineData("../../Contoso:Dev*", "ContosoDev")]
        [InlineData("Contoso|Dev<1>", "ContosoDev1")]
        [InlineData("C:/Temp/Evil", "CTempEvil")]
        [InlineData(" .Hidden. ", "Hidden")]
        [InlineData("a...b", "a.b")]
        public void The_ScriptName_const_loses_path_characters_and_dot_dot(string written, string folder)
        {
            var result = RunScript(Script("const string ScriptName = \"" + written + "\"; // @host"));

            Assert.Equal(Path.Combine(_repo, ".xrmrun", "runs", folder, result.RunId), result.RunFolder);
            Assert.Equal(folder, (string)HostValues(result)["ScriptName"]);
        }

        [Theory]
        [InlineData("")]
        [InlineData("..")]
        [InlineData("/:*")]
        public void A_ScriptName_const_with_nothing_left_after_sanitising_falls_back_to_the_file_name(string written)
        {
            var result = RunScript(Script("const string ScriptName = \"" + written + "\"; // @host"));

            Assert.Equal(Path.Combine(_repo, ".xrmrun", "runs", "MigrateAccounts", result.RunId), result.RunFolder);
        }

        [Fact]
        public void The_ScriptName_const_names_the_run_folder_of_a_buffer_never_saved()
        {
            var result = ScriptHost.Run(new RunRequest(Script("const string ScriptName = \"Scratch\"; // @host", TestScripts.TargetDev), _repo) { Alias = "dev", Service = TestTarget.Service() });

            Assert.Equal(Path.Combine(_repo, ".xrmrun", "runs", "Scratch", result.RunId), result.RunFolder);
        }

        [Fact]
        public void Lines_that_do_not_match_the_grammar_are_ignored_and_compiled_normally()
        {
            var result = RunScript(@"using XrmRun;

public class Migrate : IScript
{
    const double Ratio = 1.5; // just a note
    const int Untagged = 7;
    const string Hostile = ""x""; // @hostile
    const int Later = 3; // see @param below
    static readonly string NotConst = ""y""; // @param
    public void Run(Ctx ctx)
    {
        const int Local = 2; // @param
        ctx.Log(Ratio > 1, "" "", Untagged, "" "", Hostile, "" "", Later, "" "", NotConst, "" "", Local);
    }
}");

            Assert.Equal(RunStatus.Success, result.Status);
            Assert.Equal("True 7 x 3 y 2", result.Log[1]);
            Assert.Empty((JObject)Params(result)["params"]);
        }

        [Fact]
        public void An_ignored_line_that_does_not_compile_gives_the_compiler_error()
        {
            var result = RunScript(Script("const int Count = \"three\"; // count of accounts"));

            Assert.Equal(RunStatus.CompileError, result.Status);
            Assert.Equal("CS0029", Assert.Single(result.CompileErrors).Code);
        }

        [Fact]
        public void An_invalid_const_ends_the_run_before_compiling_with_the_const_error_in_run_json()
        {
            // The C# error on the next line is never reported: the run stops at the const line.
            var result = RunScript(Script("const bool DryRun = \"yes\"; // @host", "int broken = ;"));

            var error = SingleConstError(result);
            Assert.Equal(FirstMemberLine, error.Line);
            Assert.Equal(25, error.Column);
            Assert.Equal("DryRun: the value must be true or false.", error.Message);
            Assert.Equal(new[] { result.Log[0] }, File.ReadAllLines(Path.Combine(result.RunFolder, "log.txt")));
            var run = ReadJson(Path.Combine(result.RunFolder, "run.json"));
            Assert.Equal("CompileError", (string)run["status"]);
            Assert.Empty((JArray)run["errors"]);
            Assert.Equal(
                JToken.Parse(@"[{ ""code"": ""XR0001"", ""line"": 5, ""column"": 25, ""message"": ""DryRun: the value must be true or false."" }]"),
                run["compileErrors"]);
        }

        [Fact]
        public void Each_invalid_const_line_gets_its_own_error_and_the_valid_ScriptName_still_names_the_folder()
        {
            var result = RunScript(Script(
                "const string ScriptName = \"Named\"; // @host",
                "const int TimeoutSec = 1.5; // @param",
                "const string Target = \"a\\tb\"; // @param"));

            Assert.Equal(RunStatus.CompileError, result.Status);
            Assert.Equal(new[] { FirstMemberLine + 1, FirstMemberLine + 2 }, result.CompileErrors.Select(e => e.Line));
            Assert.All(result.CompileErrors, e => Assert.Equal("XR0001", e.Code));
            Assert.Equal(Path.Combine(_repo, ".xrmrun", "runs", "Named", result.RunId), result.RunFolder);
        }

        [Theory]
        [InlineData("const bool Verbose = 1; // @param", "Verbose: the value must be true or false.")]
        [InlineData("const bool Verbose = !false; // @param", "Verbose: the value must be true or false.")]
        [InlineData("const int TimeoutSec = \"120\"; // @param", "TimeoutSec: the value must be a whole number, like 120.")]
        [InlineData("const int TimeoutSec = 1.5; // @param", "TimeoutSec: the value must be a whole number, like 120.")]
        [InlineData("const int TimeoutSec = 0x10; // @param", "TimeoutSec: the value must be a whole number, like 120.")]
        [InlineData("const int TimeoutSec = 60 * 2; // @param", "TimeoutSec: the value must be a whole number, like 120.")]
        [InlineData("const int TimeoutSec = 99999999999; // @param", "TimeoutSec: the value must be a whole number, like 120.")]
        [InlineData("const string Target = \"Share\" + \"Point\"; // @param", "Target: the value must be a plain \"string\" with no escape sequences such as \\n or \\\".")]
        [InlineData("const string Target = nameof(Migrate); // @param", "Target: the value must be a plain \"string\" with no escape sequences such as \\n or \\\".")]
        public void A_bad_literal_is_refused(string line, string message)
        {
            var error = SingleConstError(RunScript(Script(line)));

            Assert.Equal(message, error.Message);
            Assert.Equal(FirstMemberLine, error.Line);
        }

        [Theory]
        [InlineData(@"const string Folder = ""C:\\temp""; // @param")]
        [InlineData(@"const string Greeting = ""say \""hi\""""; // @param")]
        [InlineData(@"const string Line = ""a\nb""; // @param")]
        [InlineData(@"const string Folder = @""C:\temp""; // @param")]
        [InlineData(@"const string Folder = $""temp""; // @param")]
        [InlineData(@"const string Folder = """"""temp""""""; // @param")]
        public void A_string_with_escape_sequences_or_not_a_plain_string_is_refused(string line)
        {
            var error = SingleConstError(RunScript(Script(line)));

            Assert.StartsWith(line.Split(' ')[2] + ": the value must be a plain \"string\"", error.Message);
        }

        [Theory]
        [InlineData("const int TimeoutSec = 120; // @param step=5", "step=", "TimeoutSec: unknown key 'step'. Keys: desc, options, min, max, type.")]
        [InlineData("const int TimeoutSec = 120; // @param min=10 the timeout", "the", "TimeoutSec: 'the' isn't a key=value pair.")]
        [InlineData("const int TimeoutSec = 120; // @param min=10 min=20", "min=20", "TimeoutSec: the key min appears twice.")]
        [InlineData("const int TimeoutSec = 120; // @param desc=\"PollUntil timeout", "desc=", "TimeoutSec: the quote after desc= is never closed.")]
        [InlineData("const int TimeoutSec = 120; // @param options=60|120", "options=", "TimeoutSec: options applies to string consts only.")]
        [InlineData("const string Target = \"Outlook\"; // @param min=1", "min=", "Target: min applies to int consts only.")]
        [InlineData("const bool Verbose = true; // @param type=user", "type=", "Verbose: type applies to string consts only.")]
        [InlineData("const int TimeoutSec = 120; // @param min=ten", "min=", "TimeoutSec: min must be a whole number, like 10.")]
        [InlineData("const int TimeoutSec = 120; // @param max=600 min=700", "min=", "TimeoutSec: min is greater than max.")]
        [InlineData("const int TimeoutSec = 5; // @param min=10", "min=", "TimeoutSec: 5 is below min=10.")]
        [InlineData("const int TimeoutSec = 900; // @param max=600", "max=", "TimeoutSec: 900 is above max=600.")]
        [InlineData("const string Target = \"Teams\"; // @param options=SharePoint|Outlook", "options=", "Target: \"Teams\" isn't one of the options SharePoint|Outlook.")]
        [InlineData("const string Target = \"Outlook\"; // @param options=SharePoint||Outlook", "options=", "Target: options takes values separated by |, like A|B|C.")]
        [InlineData("const string Approver = \"\"; // @param type=group", "type=", "Approver: type must be user or env.")]
        public void A_bad_key_is_refused_at_the_key(string line, string at, string message)
        {
            var error = SingleConstError(RunScript(Script(line)));

            Assert.Equal(message, error.Message);
            Assert.Equal(FirstMemberLine, error.Line);
            Assert.Equal(4 + line.LastIndexOf(at, StringComparison.Ordinal) + 1, error.Column); // Script(...) indents members by four spaces
        }

        [Fact]
        public void A_const_declared_twice_is_refused_at_the_second()
        {
            var result = RunScript(Script(
                "const int TimeoutSec = 120; // @param",
                "class Nested { const int TimeoutSec = 60; // @param",
                "}"));

            var error = SingleConstError(result);
            Assert.Equal("TimeoutSec is declared twice.", error.Message);
            Assert.Equal(FirstMemberLine + 1, error.Line);
        }

        [Theory]
        [InlineData("const int Retries = 3; // @host", "Retries isn't a host const. Host consts: ScriptName, TargetEnv, DryRun, BypassPlugins, BypassFlows, RunAs, Cleanup, TrackChanges. Tag your own values // @param.")]
        [InlineData("const int DryRun = 0; // @host", "DryRun must be a bool const.")]
        [InlineData("const bool RunAs = false; // @host", "RunAs must be a string const.")]
        [InlineData("const string Cleanup = \"Sometimes\"; // @host", "Cleanup must be Always, OnSuccess or Never.")]
        [InlineData("const bool DryRun = false; // @param", "DryRun is a host const: tag it // @host.")]
        public void A_line_that_breaks_the_host_const_rules_is_refused(string line, string message)
        {
            Assert.Equal(message, SingleConstError(RunScript(Script(line))).Message);
        }

        [Theory]
        [InlineData("const double Ratio = 1.5; // @param", "Ratio: a // @param const must be bool, int or string.")]
        [InlineData("const System.Int32 Count = 1; // @param", "Count: a // @param const must be bool, int or string.")]
        [InlineData("const int A = 1, B = 2; // @param", "Declare one const per // @param line.")]
        public void A_tagged_line_outside_the_grammar_is_refused(string line, string message)
        {
            Assert.Equal(message, SingleConstError(RunScript(Script(line))).Message);
        }

        [Fact]
        public void A_tagged_const_split_over_two_lines_is_refused()
        {
            var error = SingleConstError(RunScript(Script("const int TimeoutSec =", "    120; // @param")));

            Assert.Equal("A // @param const must fit on one line.", error.Message);
            Assert.Equal(FirstMemberLine, error.Line);
        }

        [Theory]
        [InlineData("//@param")]
        [InlineData("//    @param   ")]
        [InlineData("// @param\tdesc=x")]
        public void The_tag_may_follow_any_spacing(string comment)
        {
            var result = RunScript(Script("const int TimeoutSec = 120; " + comment));

            Assert.Equal(120, (int)Params(result)["params"]["TimeoutSec"]);
        }

        [Theory]
        [InlineData("\n", false)]
        [InlineData("\r\n", false)]
        [InlineData("\n", true)]
        [InlineData("\r\n", true)]
        public void Consts_read_the_same_with_LF_CRLF_and_a_BOM(string newLine, bool bom)
        {
            var source = (bom ? "\uFEFF" : "") + Script(
                "const string Cleanup = \"Never\"; // @host options=Always|OnSuccess|Never",
                "const string Target = \"Outlook\"; // @param desc=\"Where the folder goes\"").Replace("\n", newLine);

            var result = RunScript(source);
            Assert.Equal(RunStatus.Success, result.Status);
            Assert.Equal("Never", (string)HostValues(result)["Cleanup"]);
            Assert.Equal("Outlook", (string)Params(result)["params"]["Target"]);

            var broken = RunScript(source.Replace("\"Outlook\"", "\"Teams\"").Replace("desc=", "options=SharePoint|Outlook desc="));
            var error = SingleConstError(broken);
            Assert.Equal(FirstMemberLine + 1, error.Line);
            Assert.Equal("    const string Target = \"Teams\"; // @param ".Length + 1, error.Column);
        }
    }
}
