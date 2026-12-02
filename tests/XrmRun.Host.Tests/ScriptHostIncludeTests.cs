using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using XrmRun.Core;
using Xunit;

namespace XrmRun.Host.Tests
{
    // Spec 4.2 (// @include lines), 6.1, 7.6, 8.4 (run.json includes), 9 (included/ in the run folder); ADR-0007. The scripts folder
    // is <repo>/scripts. The scripts create nothing, so the same tests can run against a real environment.
    public class ScriptHostIncludeTests : IDisposable
    {
        readonly string _repo = Path.Combine(Path.GetTempPath(), "XrmRunTests", Guid.NewGuid().ToString("N"));
        readonly string _scripts;

        public ScriptHostIncludeTests()
        {
            _scripts = Path.Combine(_repo, "scripts");
            Directory.CreateDirectory(_scripts);
        }

        public void Dispose() => Directory.Delete(_repo, true);

        const string Finders = "namespace Contoso\n{\n    public static class Finders\n    {\n        public static string Outbox() => \"Contoso outbox\";\n    }\n}\n";

        // The @include lines go on line 1 and after; the step body on the line after the using lines.
        static string Script(string includes, string body = "ctx.Log(Contoso.Finders.Outbox());") =>
            includes
            + "using XrmRun;\n"
            + "public class Outbox : IScript\n"
            + "{\n"
            + "    " + TestScripts.TargetDev + "\n"
            + "    [Step(1, \"Find\")] public void Find(Ctx ctx) { " + body + " }\n"
            + "}\n";

        string Helper(string path, string content)
        {
            var full = Path.Combine(_scripts, path);
            Directory.CreateDirectory(Path.GetDirectoryName(full));
            File.WriteAllText(full, content, new UTF8Encoding(false));
            return full;
        }

        RunResult Run(string source, RunMode mode = RunMode.Manual)
        {
            var request = new RunRequest(source, _repo)
            {
                Alias = "dev", Service = TestTarget.Service(), ScriptsRoot = _scripts, ScriptPath = Path.Combine(_scripts, "Outbox.cs"), Mode = mode, Policy = Dev()
            };
            var run = Task.Run(() => ScriptHost.Run(request));
            Assert.True(run.Wait(TestTiming.Hung), "The run did not end.");
            return run.Result;
        }

        ValidateResult Validate(string source, RunMode mode = RunMode.Bridge) =>
            ScriptHost.Validate(new ValidateRequest(source, mode)
            {
                Alias = "dev", ConnectionName = "Contoso Dev", Policy = Dev(), RepoRoot = _repo, ScriptsRoot = _scripts, ScriptPath = Path.Combine(_scripts, "Outbox.cs")
            });

        static LayerAPolicy Dev()
        {
            var policy = LayerAPolicy.Defaults(EnvironmentTag.Dev);
            policy.TagConfirmed = true;
            return policy;
        }

        static JObject RunJson(RunResult result) => JObject.Parse(File.ReadAllText(Path.Combine(result.RunFolder, "run.json")));

        static string Sha256(byte[] bytes)
        {
            using (var sha = SHA256.Create()) return string.Concat(sha.ComputeHash(bytes).Select(b => b.ToString("x2")));
        }

        static CompileDiagnostic SingleError(ValidateResult result)
        {
            Assert.True(result.Status == ValidateStatus.CompileError, result.Summary);
            return Assert.Single(result.CompileErrors);
        }

        [Fact]
        public void A_script_runs_with_its_included_file_which_the_run_folder_copies_and_run_json_lists_with_its_sha256()
        {
            var helper = Helper("helpers/Finders.cs", Finders);

            var result = Run(Script("// @include helpers/Finders.cs\n"));

            Assert.True(result.Status == RunStatus.Success, result.Message);
            Assert.Contains("Contoso outbox", result.Log);
            Assert.Contains("Included: helpers/Finders.cs", result.Log);
            var bytes = File.ReadAllBytes(helper);
            Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(result.RunFolder, "included", "helpers", "Finders.cs")));
            Assert.Equal(JToken.Parse("[{\"path\":\"helpers/Finders.cs\",\"sha256\":\"" + Sha256(bytes) + "\"}]"), RunJson(result)["includes"]);
            Assert.Equal("helpers/Finders.cs", Assert.Single(result.Includes).Path);
        }

        [Fact]
        public void A_run_without_include_lines_lists_no_includes_and_has_no_included_folder()
        {
            var result = Run(Script("", "ctx.Log(\"no helpers\");"));

            Assert.Equal(RunStatus.Success, result.Status);
            Assert.Empty((JArray)RunJson(result)["includes"]);
            Assert.False(Directory.Exists(Path.Combine(result.RunFolder, "included")));
        }

        [Fact]
        public void Back_slashes_and_quotes_name_the_same_file_and_the_bom_is_hashed_as_read()
        {
            var helper = Path.Combine(_scripts, "helpers", "Finders.cs");
            Directory.CreateDirectory(Path.GetDirectoryName(helper));
            File.WriteAllText(helper, Finders, new UTF8Encoding(true));

            var result = Run(Script("// @include \"helpers\\Finders.cs\"\n"));

            Assert.True(result.Status == RunStatus.Success, result.Message);
            Assert.Equal(Sha256(File.ReadAllBytes(helper)), Assert.Single(result.Includes).Sha256);
            Assert.Equal(0xEF, File.ReadAllBytes(Path.Combine(result.RunFolder, "included", "helpers", "Finders.cs"))[0]);
        }

        [Fact]
        public void Each_run_reads_the_included_file_fresh()
        {
            Helper("helpers/Finders.cs", Finders);
            var first = Run(Script("// @include helpers/Finders.cs\n"));
            Helper("helpers/Finders.cs", Finders.Replace("Contoso outbox", "Fabrikam outbox"));

            var second = Run(Script("// @include helpers/Finders.cs\n"));

            Assert.Contains("Fabrikam outbox", second.Log);
            Assert.NotEqual(first.Includes.Single().Sha256, second.Includes.Single().Sha256);
        }

        [Fact]
        public void Validate_lists_the_included_files_and_counts_them_in_its_summary()
        {
            var helper = Helper("helpers/Finders.cs", Finders);
            Helper("helpers/Names.cs", "public static class Names { public const string Contoso = \"Contoso\"; }\n");

            var result = Validate(Script("// Outbox checks\n// @include helpers/Finders.cs\n// @include helpers/Names.cs\n", "ctx.Log(Contoso.Finders.Outbox() + Names.Contoso);"));

            Assert.True(result.Status == ValidateStatus.Valid, result.Summary);
            Assert.Equal("Valid: 1 const, 1 step, 2 included files", result.Summary);
            var json = JObject.Parse(result.ToJson());
            Assert.Equal(new[] { "helpers/Finders.cs", "helpers/Names.cs" }, json["includes"].Select(i => (string)i["path"]));
            Assert.Equal(Sha256(File.ReadAllBytes(helper)), (string)json["includes"][0]["sha256"]);
        }

        [Fact]
        public void A_missing_file_is_a_CompileError_XR0004_on_its_include_line_and_nothing_runs()
        {
            var result = Run(Script("// helpers\n// @include helpers/Missing.cs\n"));

            Assert.Equal(RunStatus.CompileError, result.Status);
            var error = Assert.Single(result.CompileErrors);
            Assert.Equal("XR0004 (2,1): @include helpers/Missing.cs: no such file in the scripts folder.", error.ToString());
            Assert.Empty(result.Steps);
            Assert.Equal(JToken.Parse("[{\"code\":\"XR0004\",\"line\":2,\"column\":1,\"message\":\"@include helpers/Missing.cs: no such file in the scripts folder.\"}]"), RunJson(result)["compileErrors"]);
            Assert.Empty((JArray)RunJson(result)["includes"]);
        }

        [Theory]
        [InlineData("../Shared.cs")]
        [InlineData("helpers/../../Shared.cs")]
        public void A_file_outside_the_scripts_folder_is_refused(string path)
        {
            File.WriteAllText(Path.Combine(_repo, "Shared.cs"), "public static class Shared { }\n");

            var error = SingleError(Validate(Script("// @include " + path + "\n", "ctx.Log(\"x\");")));

            Assert.Equal("XR0004", error.Code);
            Assert.Equal(1, error.Line);
            Assert.Equal("@include " + path + ": the file is outside the scripts folder (" + _scripts + ").", error.Message);
        }

        [Fact]
        public void A_full_path_is_refused()
        {
            var full = Helper("helpers/Finders.cs", Finders);

            var error = SingleError(Validate(Script("// @include " + full + "\n")));

            Assert.Equal("@include " + full + ": the path must be relative to the scripts folder.", error.Message);
        }

        [Theory]
        [InlineData(".xrmrun")]
        [InlineData(".git")]
        [InlineData("bin")]
        [InlineData("obj")]
        [InlineData("helpers/obj")]
        public void A_file_inside_xrmrun_git_bin_or_obj_is_refused(string folder)
        {
            Helper(folder + "/Finders.cs", Finders);

            var error = SingleError(Validate(Script("// @include " + folder + "/Finders.cs\n")));

            Assert.Equal("@include " + folder + "/Finders.cs: a file inside " + folder.Split('/').Last() + " can't be included.", error.Message);
        }

        [Fact]
        public void A_file_that_is_not_cs_or_is_the_script_itself_is_refused()
        {
            Helper("helpers/notes.txt", "notes");
            Helper("Outbox.cs", "// the script's own file\n");

            var result = Validate(Script("// @include helpers/notes.txt\n// @include Outbox.cs\n"));

            Assert.Equal(new[] { "@include helpers/notes.txt: an included file is a .cs file.", "@include Outbox.cs: that is the script itself." },
                result.CompileErrors.Select(e => e.Message));
        }

        [Fact]
        public void A_file_included_twice_is_refused_on_the_second_line()
        {
            Helper("helpers/Finders.cs", Finders);

            var error = SingleError(Validate(Script("// @include helpers/Finders.cs\n// @include helpers\\Finders.cs\n")));

            Assert.Equal(2, error.Line);
            Assert.Equal("@include helpers\\Finders.cs: already included on line 1.", error.Message);
        }

        [Fact]
        public void An_include_line_with_no_path_is_refused()
        {
            var error = SingleError(Validate(Script("// @include\n", "ctx.Log(\"x\");")));

            Assert.Equal("@include : the line needs a path relative to the scripts folder, such as // @include helpers/Finders.cs.", error.Message);
        }

        [Fact]
        public void An_include_line_below_the_top_is_refused_on_its_line()
        {
            Helper("helpers/Finders.cs", Finders);
            var source = Script("// @include helpers/Finders.cs\n").Replace("[Step(1", "// @include helpers/Finders.cs\n    [Step(1");

            var error = SingleError(Validate(source));

            Assert.Equal("XR0004", error.Code);
            Assert.Equal(6, error.Line);
            Assert.Equal("An @include line goes at the top of the script, before the first using or declaration.", error.Message);
        }

        [Fact]
        public void An_include_line_in_an_included_file_is_refused_on_that_file_s_line()
        {
            Helper("helpers/Names.cs", "public static class Names { }\n");
            Helper("helpers/Finders.cs", "// @include helpers/Names.cs\n" + Finders);

            var error = SingleError(Validate(Script("// @include helpers/Finders.cs\n")));

            Assert.Equal("XR0004 helpers/Finders.cs (1,1): An included file can't include another file: put the @include line in the script.", error.ToString());
        }

        [Theory]
        [InlineData("public class Other : XrmRun.IScript { public void Run(XrmRun.Ctx ctx) { } }", 1, 14, "An included file holds helpers only: the IScript class goes in the script.")]
        [InlineData("public static class Steps\n{\n    [XrmRun.Step(2, \"More\")] public static void More(XrmRun.Ctx ctx) { }\n}", 3, 6, "An included file holds helpers only: [Step] goes in the script.")]
        [InlineData("public class Clean { [XrmRun.CleanupAttribute] public void Undo(XrmRun.Ctx ctx) { } }", 1, 23, "An included file holds helpers only: [Cleanup] goes in the script.")]
        [InlineData("public static class Settings\n{\n    public const int BatchSize = 50; // @param min=1\n}", 3, 5, "An included file holds helpers only: @host and @param consts go in the script.")]
        public void What_belongs_to_the_script_is_refused_in_an_included_file_on_its_line(string content, int line, int column, string message)
        {
            Helper("helpers/Bad.cs", content + "\n");

            var error = SingleError(Validate(Script("// @include helpers/Bad.cs\n", "ctx.Log(\"x\");")));

            Assert.Equal("XR0004", error.Code);
            Assert.Equal("helpers/Bad.cs", error.File);
            Assert.Equal(line, error.Line);
            Assert.Equal(column, error.Column);
            Assert.Equal(message, error.Message);
        }

        [Fact]
        public void A_compiler_error_in_an_included_file_names_the_file_and_its_line()
        {
            Helper("helpers/Broken.cs", "public static class Broken\n{\n    public static int Count() => missing;\n}\n");

            var result = Run(Script("// @include helpers/Broken.cs\n", "ctx.Log(Broken.Count().ToString());"));

            Assert.Equal(RunStatus.CompileError, result.Status);
            var error = Assert.Single(result.CompileErrors);
            Assert.Equal("CS0103", error.Code);
            Assert.Equal("helpers/Broken.cs", error.File);
            Assert.Equal(3, error.Line);
            var json = (JObject)((JArray)RunJson(result)["compileErrors"]).Single();
            Assert.Equal("helpers/Broken.cs", (string)json["file"]);
            Assert.Equal(3, (int)json["line"]);
            // The files were read, so the run folder keeps them, even though the compile failed.
            Assert.Equal("helpers/Broken.cs", (string)RunJson(result)["includes"][0]["path"]);
            Assert.True(File.Exists(Path.Combine(result.RunFolder, "included", "helpers", "Broken.cs")));
        }

        [Fact]
        public void The_code_guard_checks_an_included_file_and_names_it_with_the_line()
        {
            Helper("helpers/Web.cs", "public static class Web\n{\n    public static string Get(string url)\n    {\n        return new System.Net.WebClient().DownloadString(url);\n    }\n}\n");
            var source = Script("// @include helpers/Web.cs\n", "ctx.Log(\"x\");");

            var result = Validate(source);

            Assert.True(result.Status == ValidateStatus.Blocked, result.Summary);
            Assert.Equal(BlockLayer.Guard, result.Blocked.Layer);
            Assert.Equal("helpers/Web.cs line 5, return new System.Net.WebClient().DownloadString(url)", result.Blocked.Request);
            Assert.Equal("helpers/Web.cs", (string)JObject.Parse(result.ToJson())["includes"][0]["path"]);
            // A bridge run is refused the same way before any of its code loads; a manual run has no guard.
            var bridge = Run(source, RunMode.Bridge);
            Assert.Equal(RunStatus.Blocked, bridge.Status);
            Assert.Equal(result.Blocked.Request, bridge.Blocked.Request);
            Assert.Equal(ValidateStatus.Valid, Validate(source, RunMode.Manual).Status);
        }

        // Spec 7.6: an included file may catch a Dataverse fault like the script itself; the System.ServiceModel rule spares faults.
        const string Faults = "using System;\nusing System.ServiceModel;\nusing Microsoft.Xrm.Sdk;\n"
            + "public static class Faults\n{\n"
            + "    public static string Caught(Action act)\n    {\n"
            + "        try { act(); return \"none\"; }\n"
            + "        catch (FaultException<OrganizationServiceFault> fault) { return \"caught \" + (fault.Detail != null); }\n"
            + "    }\n}\n";

        [Fact]
        public void An_included_file_that_catches_FaultException_passes_the_code_guard_and_reads_the_fault()
        {
            Helper("helpers/Faults.cs", Faults);
            var source = Script("// @include helpers/Faults.cs\n",
                "ctx.Log(Faults.Caught(() => ctx.Service.Retrieve(\"account\", System.Guid.NewGuid(), new Microsoft.Xrm.Sdk.Query.ColumnSet(\"name\"))));");

            var result = Validate(source);
            Assert.True(result.Status == ValidateStatus.Valid, result.Summary + " " + string.Join(" | ", result.Log));
            var bridge = Run(source, RunMode.Bridge);
            Assert.Equal(RunStatus.Success, bridge.Status);
            Assert.Contains("caught True", bridge.Log);
        }

        [Fact]
        public void An_included_file_that_opens_a_WCF_channel_is_refused_by_the_code_guard()
        {
            Helper("helpers/Channel.cs", "public static class Channel\n{\n    public static object Open()\n    {\n"
                + "        return new System.ServiceModel.ChannelFactory<Microsoft.Xrm.Sdk.IOrganizationService>(\"endpoint\");\n    }\n}\n");
            var source = Script("// @include helpers/Channel.cs\n", "ctx.Log(Channel.Open() != null);");

            var result = Validate(source);

            Assert.True(result.Status == ValidateStatus.Blocked, result.Summary);
            Assert.Equal("System.ServiceModel (WCF channels and clients) is not allowed in bridge runs", result.Blocked.Rule);
            Assert.Equal("helpers/Channel.cs line 5, return new System.ServiceModel.ChannelFactory<Microsoft.Xrm.Sdk.IOrganizationService>(\"endpoint\")", result.Blocked.Request);
            var bridge = Run(source, RunMode.Bridge);
            Assert.Equal(RunStatus.Blocked, bridge.Status);
            Assert.Equal(result.Blocked.Request, bridge.Blocked.Request);
        }

        [Fact]
        public void Without_a_scripts_folder_the_repo_root_is_the_one_paths_are_relative_to()
        {
            Helper("helpers/Finders.cs", Finders);
            var request = new RunRequest(Script("// @include scripts/helpers/Finders.cs\n"), _repo) { Alias = "dev", Service = TestTarget.Service(), Policy = Dev() };

            var result = ScriptHost.Run(request);

            Assert.True(result.Status == RunStatus.Success, result.Message);
            Assert.Equal("scripts/helpers/Finders.cs", result.Includes.Single().Path);
        }
    }
}
