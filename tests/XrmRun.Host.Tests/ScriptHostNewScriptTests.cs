using System;
using System.IO;
using System.Linq;
using XrmRun.Core;
using Xunit;

namespace XrmRun.Host.Tests
{
    // Spec 10.4: New writes a script from a template (the standard @host block, one [Step], an empty [Cleanup]; ScriptName = file
    // name); New and Save As pick a file inside the repo folder; Save As takes the ScriptName along when it followed the file name.
    public class ScriptHostNewScriptTests : IDisposable
    {
        readonly string _repo = Path.Combine(Path.GetTempPath(), "XrmRunTests", Guid.NewGuid().ToString("N"));

        public ScriptHostNewScriptTests() => Directory.CreateDirectory(_repo);

        public void Dispose() => Directory.Delete(_repo, true);

        string InRepo(string relative) => Path.Combine(_repo, relative);

        [Fact]
        public void The_template_validates_with_its_host_consts_and_one_step()
        {
            var path = InRepo(@"scripts\MigrateAccounts.cs");
            var source = ScriptHost.NewScript(path, "dev");

            var result = ScriptHost.Validate(new ValidateRequest(source, RunMode.Manual) { Alias = "dev", ConnectionName = "Contoso Dev", RepoRoot = _repo, ScriptPath = path });

            Assert.Equal(ValidateStatus.Valid, result.Status);
            Assert.Equal(new[] { "1 First step" }, result.Steps.Select(s => s.Number + " " + s.Title));
            Assert.Equal("MigrateAccounts", result.ScriptName);
        }

        [Fact]
        public void The_template_consts_parse_with_ScriptName_from_the_file_name_and_the_TargetEnv_given()
        {
            var consts = ScriptHost.ReadConsts(ScriptHost.NewScript(InRepo("CheckAccess.cs"), "uat"));

            Assert.Empty(consts.Errors);
            Assert.Equal(
                new[] { "ScriptName=CheckAccess", "TargetEnv=uat", "DryRun=True", "BypassPlugins=False", "BypassFlows=False", "RunAs=", "Cleanup=Always" },
                consts.Consts.Select(c => c.Name + "=" + c.Value));
            Assert.All(consts.Consts, c => Assert.Equal(Consts.ConstTag.Host, c.Tag));
        }

        [Fact]
        public void The_template_has_one_step_and_an_empty_cleanup()
        {
            var source = ScriptHost.NewScript(InRepo("CheckAccess.cs"), "dev");

            Assert.Equal(new[] { "1 First step" }, ScriptHost.ReadSteps(source).Select(s => s.Number + " " + s.Title));
            Assert.NotNull(ScriptHost.ReadCleanup(source, EnvironmentTag.Dev));
            Assert.Contains("    [Cleanup]\r\n    public void Clean(Ctx ctx)\r\n    {\r\n    }\r\n", source);
        }

        [Fact]
        public void The_template_runs_on_the_fake_service()
        {
            var path = InRepo("Hello.cs");
            var service = TestTarget.Service();

            var result = ScriptHost.Run(new RunRequest(ScriptHost.NewScript(path, "dev"), _repo) { ScriptPath = path, Alias = "dev", Service = service, ConnectionName = "Contoso Dev" });

            Assert.Equal(RunStatus.Success, result.Status);
            Assert.Empty(service.Requests);
        }

        [Theory]
        [InlineData("MigrateAccounts.cs", "MigrateAccounts")]
        [InlineData("check-user access.cs", "checkuseraccess")]
        [InlineData("2026 cleanup.cs", "_2026cleanup")]
        [InlineData("class.cs", "@class")]
        [InlineData("--.cs", "NewScript")]
        public void The_class_is_named_after_the_file_as_a_valid_identifier(string file, string className)
        {
            var source = ScriptHost.NewScript(InRepo(file), "dev");

            Assert.Contains("public class " + className + " : IScript", source);
            Assert.Contains("const string ScriptName = \"" + Path.GetFileNameWithoutExtension(file) + "\";", source);
            Assert.Equal(ValidateStatus.Valid, ScriptHost.Validate(new ValidateRequest(source, RunMode.Manual) { Alias = "dev", RepoRoot = _repo, ScriptPath = InRepo(file) }).Status);
        }

        [Fact]
        public void A_TargetEnv_the_grammar_refuses_leaves_it_empty()
        {
            var consts = ScriptHost.ReadConsts(ScriptHost.NewScript(InRepo("A.cs"), "say \"hi\""));

            Assert.Equal("", consts.Consts.Single(c => c.Name == "TargetEnv").Value);
        }

        [Theory]
        [InlineData(@"scripts\New.cs")]
        [InlineData(@"New.cs")]
        [InlineData(@"deep\er\New.cs")]
        public void A_cs_file_inside_the_repo_folder_is_accepted(string relative)
        {
            Assert.Null(ScriptHost.CheckScriptPath(_repo, InRepo(relative)));
        }

        [Fact]
        public void A_file_outside_the_repo_folder_is_refused()
        {
            var outside = Path.Combine(Path.GetTempPath(), "XrmRunTests", "Elsewhere.cs");

            Assert.Equal("\"" + outside + "\" is outside the repo folder (" + _repo + ").", ScriptHost.CheckScriptPath(_repo, outside));
        }

        [Theory]
        [InlineData(@".xrmrun\New.cs", ".xrmrun")]
        [InlineData(@".git\New.cs", ".git")]
        public void A_file_in_a_folder_XrmRun_keeps_is_refused(string relative, string folder)
        {
            Assert.Equal("\"" + InRepo(relative) + "\" is inside " + folder + ", which XrmRun keeps for itself.", ScriptHost.CheckScriptPath(_repo, InRepo(relative)));
        }

        [Fact]
        public void An_existing_file_is_refused_for_New_and_accepted_for_Save_As()
        {
            var existing = InRepo("Taken.cs");
            File.WriteAllText(existing, "// a script");

            Assert.Equal("Taken.cs already exists. Open it, or pick another name.", ScriptHost.CheckScriptPath(_repo, existing, mustBeNew: true));
            Assert.Null(ScriptHost.CheckScriptPath(_repo, existing));
            Assert.Null(ScriptHost.CheckScriptPath(_repo, InRepo("Free.cs"), mustBeNew: true));
        }

        [Fact]
        public void A_file_that_is_not_cs_is_refused()
        {
            Assert.Equal("A script file ends with .cs.", ScriptHost.CheckScriptPath(_repo, InRepo("notes.txt")));
        }

        [Fact]
        public void No_repo_folder_is_refused()
        {
            Assert.Equal("Pick the repo folder first.", ScriptHost.CheckScriptPath(null, InRepo("New.cs")));
        }

        [Fact]
        public void New_suggests_NewScript_beside_the_shown_file_then_the_next_free_number()
        {
            var shown = InRepo(@"scripts\Hello.cs");
            Directory.CreateDirectory(InRepo("scripts"));

            Assert.Equal(InRepo(@"scripts\NewScript.cs"), ScriptHost.SuggestNewScriptPath(_repo, null, shown));
            File.WriteAllText(InRepo(@"scripts\NewScript.cs"), "");
            File.WriteAllText(InRepo(@"scripts\NewScript2.cs"), "");
            Assert.Equal(InRepo(@"scripts\NewScript3.cs"), ScriptHost.SuggestNewScriptPath(_repo, null, shown));
        }

        [Fact]
        public void New_suggests_the_scripts_folder_when_the_shown_file_is_outside_the_repo_or_there_is_none()
        {
            var scripts = InRepo("scripts");
            var outside = Path.Combine(Path.GetTempPath(), "XrmRunTests", "Elsewhere.cs");

            Assert.Equal(Path.Combine(scripts, "NewScript.cs"), ScriptHost.SuggestNewScriptPath(_repo, scripts, outside));
            Assert.Equal(Path.Combine(scripts, "NewScript.cs"), ScriptHost.SuggestNewScriptPath(_repo, scripts, null));
            Assert.Equal(InRepo("NewScript.cs"), ScriptHost.SuggestNewScriptPath(_repo, null, null));
        }

        [Fact]
        public void Save_As_suggests_the_tab_file_when_it_is_in_the_repo_else_what_New_would()
        {
            var own = InRepo(@"scripts\Hello.cs");

            Assert.Equal(own, ScriptHost.SuggestSaveAsPath(_repo, null, own, InRepo(@"other\Shown.cs")));
            Assert.Equal(InRepo(@"other\NewScript.cs"), ScriptHost.SuggestSaveAsPath(_repo, null, null, InRepo(@"other\Shown.cs")));
            Assert.Equal(InRepo("NewScript.cs"), ScriptHost.SuggestSaveAsPath(_repo, null, InRepo(@".xrmrun\Copy.cs"), null));
        }

        [Fact]
        public void Save_As_takes_along_a_ScriptName_that_followed_the_file_name()
        {
            var source = ScriptHost.NewScript(InRepo("Old.cs"), "dev");

            Assert.Equal(source.Replace("ScriptName = \"Old\";", "ScriptName = \"Renamed\";"), ScriptHost.FollowScriptName(source, InRepo("Old.cs"), InRepo(@"sub\Renamed.cs")));
        }

        [Fact]
        public void Save_As_keeps_a_ScriptName_chosen_apart_from_the_file_name()
        {
            var source = ScriptHost.NewScript(InRepo("Old.cs"), "dev").Replace("ScriptName = \"Old\";", "ScriptName = \"Nightly\";");

            Assert.Equal(source, ScriptHost.FollowScriptName(source, InRepo("Old.cs"), InRepo("Renamed.cs")));
        }

        [Fact]
        public void Save_As_of_a_script_without_ScriptName_changes_nothing()
        {
            const string source = "using XrmRun;\npublic class A : IScript\n{\n    const string TargetEnv = \"dev\"; // @host\n    public void Run(Ctx ctx) { }\n}";

            Assert.Equal(source, ScriptHost.FollowScriptName(source, null, InRepo("A.cs")));
            Assert.Equal(source, ScriptHost.FollowScriptName(source, InRepo("B.cs"), InRepo("A.cs")));
        }
    }
}
