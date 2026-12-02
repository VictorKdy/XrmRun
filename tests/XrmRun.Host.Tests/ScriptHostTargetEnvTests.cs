using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using XrmRun.Core;
using Xunit;

namespace XrmRun.Host.Tests
{
    // Spec 4.3, 6.2 step 3, 7.7: the TargetEnv host const must name the alias of the connection the run targets.
    // A missing or different value ends the run as Blocked before any request is sent (spec 6.8, 8.4 blocked).
    public class ScriptHostTargetEnvTests : IDisposable
    {
        readonly string _repo = Path.Combine(Path.GetTempPath(), "XrmRunTests", Guid.NewGuid().ToString("N"));

        public ScriptHostTargetEnvTests() => Directory.CreateDirectory(_repo);

        public void Dispose() => Directory.Delete(_repo, true);

        // A script that reads, then writes for real: if the check let it through, the fake would see both requests.
        static string Script(string targetEnvLine) =>
            "using Microsoft.Xrm.Sdk;\nusing Microsoft.Xrm.Sdk.Query;\nusing XrmRun;\npublic class S : IScript\n{\n"
            + (targetEnvLine == null ? "" : "    " + targetEnvLine + "\n")
            + "    const bool DryRun = false; // @host\n"
            + "    public void Run(Ctx ctx)\n    {\n"
            + "        ctx.Log(\"started\");\n"
            + "        ctx.Service.RetrieveMultiple(new QueryExpression(\"account\") { TopCount = 1 });\n"
            + "        var id = ctx.Service.Create(new Entity(\"account\") { [\"name\"] = \"Contoso\" });\n"
            + "        ctx.Service.Delete(\"account\", id);\n"
            + "    }\n}";

        static JObject RunJson(RunResult result) => JObject.Parse(File.ReadAllText(Path.Combine(result.RunFolder, "run.json")));

        [Fact]
        public void A_run_without_TargetEnv_is_Blocked_and_sends_nothing()
        {
            var service = TestTarget.Service();

            var result = ScriptHost.Run(new RunRequest(Script(null), _repo) { Alias = "dev", Service = service });

            Assert.Equal(RunStatus.Blocked, result.Status);
            Assert.Empty(service.Requests);
            Assert.DoesNotContain("started", result.Log);
            Assert.Equal("TargetEnv is missing. Add const string TargetEnv = \"dev\"; // @host to run against dev.", result.Message);
            Assert.Equal("Blocked: " + result.Message, result.Summary());
            Assert.Contains("Blocked: " + result.Message, result.Log);
            var run = RunJson(result);
            Assert.Equal("Blocked", (string)run["status"]);
            Assert.Equal(JToken.Parse("{ \"layer\": \"TargetEnv\", \"rule\": \"" + result.Message.Replace("\"", "\\\"") + "\", \"category\": null, \"request\": null }"), run["blocked"]);
            Assert.Empty((JArray)run["errors"]);
        }

        [Fact]
        public void A_run_whose_TargetEnv_names_another_alias_is_Blocked_with_both_values()
        {
            var service = TestTarget.Service();

            var result = ScriptHost.Run(new RunRequest(Script("const string TargetEnv = \"prod\"; // @host type=env"), _repo) { Alias = "dev", Service = service });

            Assert.Equal(RunStatus.Blocked, result.Status);
            Assert.Empty(service.Requests);
            Assert.Equal("TargetEnv is \"prod\" but this connection's alias is \"dev\".", result.Message);
            var blocked = RunJson(result)["blocked"];
            Assert.Equal("TargetEnv", (string)blocked["layer"]);
            Assert.Equal(result.Message, (string)blocked["rule"]);
        }

        [Fact]
        public void A_connection_without_an_alias_blocks_every_run()
        {
            var service = TestTarget.Service();

            var result = ScriptHost.Run(new RunRequest(Script("const string TargetEnv = \"dev\"; // @host"), _repo) { Alias = "", Service = service });

            Assert.Equal(RunStatus.Blocked, result.Status);
            Assert.Empty(service.Requests);
            Assert.Equal("This connection has no alias yet, so no TargetEnv can match it. Set its alias first.", result.Message);
        }

        [Fact]
        public void A_run_whose_TargetEnv_matches_the_alias_runs_and_run_json_blocked_is_null()
        {
            var service = TestTarget.Service();

            var result = ScriptHost.Run(new RunRequest(Script("const string TargetEnv = \"dev\"; // @host type=env"), _repo) { Alias = "dev", Service = service });

            Assert.Equal(RunStatus.Success, result.Status);
            Assert.Equal(3, service.Requests.Count);
            Assert.Equal(JTokenType.Null, RunJson(result)["blocked"].Type);
        }

        [Theory]
        [InlineData("\"Dev\"", "dev")]
        [InlineData("\" dev \"", "DEV")]
        public void A_TargetEnv_that_differs_from_the_alias_only_by_case_or_surrounding_spaces_runs(string literal, string alias)
        {
            var service = TestTarget.Service();

            var result = ScriptHost.Run(new RunRequest(Script("const string TargetEnv = " + literal + "; // @host type=env"), _repo) { Alias = alias, Service = service });

            Assert.Equal(RunStatus.Success, result.Status);
            Assert.Equal(3, service.Requests.Count);
        }

        // Spec 7.7: the TargetEnv mismatch bar a tab shows for its script, and its fix button's rewrite.
        [Fact]
        public void A_script_aimed_at_another_alias_shows_the_mismatch_bar()
        {
            var bar = ScriptHost.ReadConsts(Script("const string TargetEnv = \"dev\"; // @host type=env")).TargetEnvMismatch("uat", "Contoso UAT");

            Assert.Equal("TargetEnv is \"dev\" but this tab runs on Contoso UAT (alias \"uat\"). XrmRun blocks runs here until they match.", bar.Message);
            Assert.Equal("uat", bar.FixValue);
        }

        [Theory]
        [InlineData("const string TargetEnv = \"UAT\"; // @host type=env")]
        [InlineData(null)]
        [InlineData("const string TargetEnv = \"dev\"; // a comment, not a host const")]
        [InlineData("const string TargetEnv = \"dev\"; // @host options=prod")]
        public void No_bar_for_a_matching_missing_or_unreadable_TargetEnv(string line)
        {
            Assert.Null(ScriptHost.ReadConsts(Script(line)).TargetEnvMismatch("uat", "Contoso UAT"));
        }

        [Theory]
        [InlineData("\n", false)]
        [InlineData("\r\n", true)]
        public void The_fix_rewrites_only_the_TargetEnv_literal(string newLine, bool bom)
        {
            var source = (bom ? "﻿" : "") + Script("const string TargetEnv = \"dev\";   // @host type=env desc=\"Where it runs\"").Replace("\n", newLine)
                + newLine + "// const string TargetEnv = \"dev\"; // @host";

            var fixedSource = ScriptHost.FixTargetEnv(source, " uat ").Source;

            Assert.Equal(source.Replace("TargetEnv = \"dev\";   //", "TargetEnv = \"uat\";   //"), fixedSource);
            Assert.Null(ScriptHost.ReadConsts(fixedSource).TargetEnvMismatch("uat", "Contoso UAT"));
        }

        [Fact]
        public void A_fixed_script_runs_on_the_tab_connection()
        {
            var service = TestTarget.Service();
            var source = ScriptHost.FixTargetEnv(Script("const string TargetEnv = \"dev\"; // @host type=env"), "uat").Source;

            var result = ScriptHost.Run(new RunRequest(source, _repo) { Alias = "uat", Service = service });

            Assert.Equal(RunStatus.Success, result.Status);
            Assert.Equal(3, service.Requests.Count);
        }

        [Fact]
        public void The_fix_refuses_an_alias_a_string_literal_cannot_hold()
        {
            var rewrite = ScriptHost.FixTargetEnv(Script("const string TargetEnv = \"dev\"; // @host"), "u\"at");

            Assert.Null(rewrite.Source);
            Assert.Equal("TargetEnv: the value can't hold a quote (\"), a backslash (\\) or a line break.", rewrite.Error);
        }

        [Fact]
        public void A_compile_error_wins_over_a_missing_TargetEnv()
        {
            var result = ScriptHost.Run(new RunRequest("using XrmRun;\npublic class S : IScript { public void Run(Ctx ctx) { int x = } }", _repo) { Alias = "dev", Service = TestTarget.Service() });

            Assert.Equal(RunStatus.CompileError, result.Status);
        }
    }
}
