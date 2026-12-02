using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using XrmRun.Core;
using Xunit;

namespace XrmRun.Host.Tests
{
    // Spec 6.1: validate parses consts and steps, checks the const grammar, compiles, checks TargetEnv against the alias and, for
    // the bridge, runs the code guard (spec 7.6). It runs no script code and sends nothing to Dataverse.
    public class ScriptHostValidateTests : IDisposable
    {
        readonly string _repo = Path.Combine(Path.GetTempPath(), "XrmRunTests", Guid.NewGuid().ToString("N"));

        public ScriptHostValidateTests() => Directory.CreateDirectory(_repo);

        public void Dispose() => Directory.Delete(_repo, true);

        const string TwoSteps =
            "using XrmRun;\npublic class Migrate : IScript\n{\n"
            + "    const string TargetEnv = \"dev\"; // @host\n"
            + "    const bool DryRun = true; // @host\n"
            + "    const int BatchSize = 50; // @param min=1 max=500\n"
            + "    [Step(1, \"Load\")] public void Load(Ctx ctx) { }\n"
            + "    [Step(2, \"Write\")] public void Write(Ctx ctx) { }\n"
            + "}";

        ValidateRequest Request(string source, RunMode mode = RunMode.Bridge) =>
            new ValidateRequest(source, mode) { Alias = "dev", ConnectionName = "Contoso Dev", RepoRoot = _repo, ScriptPath = Path.Combine(_repo, "scripts", "Migrate.cs") };

        [Fact]
        public void A_script_that_compiles_and_targets_the_alias_is_Valid_with_its_const_and_step_counts()
        {
            var result = ScriptHost.Validate(Request(TwoSteps));

            Assert.Equal(ValidateStatus.Valid, result.Status);
            Assert.Equal(3, result.ConstCount);
            Assert.Equal(new[] { "1 Load", "2 Write" }, result.Steps.Select(s => s.Number + " " + s.Title));
            Assert.Equal("Valid: 3 consts, 2 steps", result.Summary);
        }

        [Fact]
        public void A_Valid_result_s_json_names_the_script_its_counts_and_no_run_folder()
        {
            var json = JObject.Parse(ScriptHost.Validate(Request(TwoSteps)).ToJson());

            Assert.Equal(1, (int)json["v"]);
            Assert.Equal("Valid", (string)json["status"]);
            Assert.Equal("Migrate", (string)json["script"]);
            Assert.Equal("scripts/Migrate.cs", (string)json["file"]);
            Assert.Equal("dev", (string)json["env"]);
            Assert.Equal("Contoso Dev", (string)json["connection"]);
            Assert.Equal("Bridge", (string)json["mode"]);
            Assert.Equal(3, (int)json["constCount"]);
            Assert.Equal(2, (int)json["stepCount"]);
            Assert.Equal(JToken.Parse("[{\"n\":1,\"title\":\"Load\",\"status\":\"Pending\"},{\"n\":2,\"title\":\"Write\",\"status\":\"Pending\"}]"), json["steps"]);
            Assert.Equal(JTokenType.Null, json["reason"].Type);
            Assert.Equal(JTokenType.Null, json["blocked"].Type);
            Assert.Empty((JArray)json["errors"]);
            Assert.Empty((JArray)json["compileErrors"]);
            Assert.Equal(JTokenType.Null, json["runFolder"].Type);
        }

        [Fact]
        public void A_script_with_a_Run_method_and_no_steps_is_one_step()
        {
            var result = ScriptHost.Validate(Request("using XrmRun;\npublic class S : IScript\n{\n    const string TargetEnv = \"dev\"; // @host\n    public void Run(Ctx ctx) { }\n}"));

            Assert.Equal(ValidateStatus.Valid, result.Status);
            Assert.Equal("1 Run", result.Steps.Single().Number + " " + result.Steps.Single().Title);
        }

        [Fact]
        public void A_compile_error_gives_its_code_line_column_and_message()
        {
            var result = ScriptHost.Validate(Request("using XrmRun;\npublic class S : IScript\n{\n    const string TargetEnv = \"dev\"; // @host\n    public void Run(Ctx ctx) { int x = ; }\n}"));

            Assert.Equal(ValidateStatus.CompileError, result.Status);
            var error = result.CompileErrors.Single();
            Assert.Equal("CS1525", error.Code);
            Assert.Equal(5, error.Line);
            Assert.Equal(40, error.Column);
            Assert.Equal("Invalid expression term ';'", error.Message);
            var json = JObject.Parse(result.ToJson());
            Assert.Equal("CompileError", (string)json["status"]);
            Assert.Equal(JToken.Parse("[{\"code\":\"CS1525\",\"line\":5,\"column\":40,\"message\":\"Invalid expression term ';'\"}]"), json["compileErrors"]);
            Assert.Equal("CompileError: 1 error", result.Summary);
            Assert.Contains("ERROR " + error, result.Log);
        }

        [Fact]
        public void A_const_that_breaks_the_grammar_is_a_CompileError_XR0001()
        {
            var result = ScriptHost.Validate(Request("using XrmRun;\npublic class S : IScript\n{\n    const string TargetEnv = \"dev\"; // @host\n    const bool DryRun = \"yes\"; // @host\n    public void Run(Ctx ctx) { }\n}"));

            Assert.Equal(ValidateStatus.CompileError, result.Status);
            Assert.Equal("XR0001", result.CompileErrors.Single().Code);
            Assert.Equal(5, result.CompileErrors.Single().Line);
        }

        [Fact]
        public void A_step_rule_broken_is_a_CompileError_XR0002()
        {
            var result = ScriptHost.Validate(Request("using XrmRun;\npublic class S : IScript\n{\n    const string TargetEnv = \"dev\"; // @host\n    [Step(1, \"A\")] public void A(Ctx ctx) { }\n    [Step(1, \"B\")] public void B(Ctx ctx) { }\n}"));

            Assert.Equal(ValidateStatus.CompileError, result.Status);
            Assert.Equal("XR0002", result.CompileErrors.Single().Code);
        }

        [Fact]
        public void A_source_without_a_script_class_is_Failed()
        {
            var result = ScriptHost.Validate(Request("public class NotAScript { const string TargetEnv = \"dev\"; // @host\n}"));

            Assert.Equal(ValidateStatus.Failed, result.Status);
            Assert.Equal("The script has no public class that implements IScript.", result.Message);
            var error = JObject.Parse(result.ToJson())["errors"].Single();
            Assert.Equal(JToken.Parse("{\"message\":\"The script has no public class that implements IScript.\",\"step\":null,\"type\":\"Fail\",\"exception\":null}"), error);
        }

        [Fact]
        public void A_script_without_steps_or_a_Run_method_is_Failed()
        {
            var result = ScriptHost.Validate(Request("using XrmRun;\npublic class S : IScript\n{\n    const string TargetEnv = \"dev\"; // @host\n    public void Go(Ctx ctx) { }\n}"));

            Assert.Equal(ValidateStatus.Failed, result.Status);
            Assert.Equal("The script has no public void Run(Ctx ctx) method.", result.Message);
        }

        [Fact]
        public void A_TargetEnv_that_names_another_alias_is_Blocked_by_the_TargetEnv_check()
        {
            var result = ScriptHost.Validate(Request(TwoSteps.Replace("\"dev\"; // @host", "\"prod\"; // @host")));

            Assert.Equal(ValidateStatus.Blocked, result.Status);
            Assert.Equal(BlockLayer.TargetEnv, result.Blocked.Layer);
            Assert.Equal("TargetEnv is \"prod\" but this connection's alias is \"dev\".", result.Message);
            var json = JObject.Parse(result.ToJson());
            Assert.Equal("TargetEnv", (string)json["blocked"]["layer"]);
            Assert.Equal(result.Message, (string)json["reason"]);
        }

        [Fact]
        public void A_missing_TargetEnv_is_Blocked()
        {
            var result = ScriptHost.Validate(Request("using XrmRun;\npublic class S : IScript\n{\n    public void Run(Ctx ctx) { }\n}"));

            Assert.Equal(ValidateStatus.Blocked, result.Status);
            Assert.Equal(BlockLayer.TargetEnv, result.Blocked.Layer);
        }

        [Fact]
        public void Validate_runs_no_script_code()
        {
            var key = "xrmrun-test-validate-" + Guid.NewGuid().ToString("N");
            // Its field initialiser and constructor would mark the AppDomain if anything created the script's object or touched its type.
            var source = "using XrmRun;\npublic class S : IScript\n{\n    const string TargetEnv = \"dev\"; // @host\n"
                + "    static readonly bool Touched = Mark();\n"
                + "    static bool Mark() { System.AppDomain.CurrentDomain.SetData(\"" + key + "\", true); return true; }\n"
                + "    public S() { Mark(); }\n"
                + "    public void Run(Ctx ctx) { Mark(); }\n}";

            var result = ScriptHost.Validate(Request(source, RunMode.Manual));

            Assert.Equal(ValidateStatus.Valid, result.Status);
            Assert.Null(AppDomain.CurrentDomain.GetData(key));
        }

        // Spec 6.1, 7.5: validate checks the @host consts against the connection's Layer A switches for its mode, as a run does.
        static LayerAPolicy Uat()
        {
            var policy = LayerAPolicy.Defaults(EnvironmentTag.UAT);
            policy.TagConfirmed = true;
            return policy;
        }

        static string WithHost(string hostLines) =>
            "using XrmRun;\npublic class S : IScript\n{\n    const string TargetEnv = \"dev\"; // @host\n" + hostLines + "    public void Run(Ctx ctx) { }\n}";

        ValidateResult ValidateWith(string source, LayerAPolicy policy, RunMode mode = RunMode.Bridge)
        {
            var request = Request(source, mode);
            request.Policy = policy;
            return ScriptHost.Validate(request);
        }

        [Fact]
        public void A_bridge_validate_with_BypassPlugins_while_bypass_is_not_allowed_for_bridge_runs_is_Blocked_by_Layer_A()
        {
            var result = ValidateWith(WithHost("    const bool BypassPlugins = true; // @host\n"), Uat());

            Assert.Equal(ValidateStatus.Blocked, result.Status);
            Assert.Equal(BlockLayer.A, result.Blocked.Layer);
            Assert.Equal("Bypass flags are not allowed for bridge runs; script set BypassPlugins=true", result.Blocked.Rule);
            Assert.Contains("Unblock: Policy › " + PolicyLabels.BypassFlags + " › Bridge, or set them to false", result.Log);
            Assert.Equal("A", (string)JObject.Parse(result.ToJson())["blocked"]["layer"]);
        }

        [Fact]
        public void A_manual_validate_follows_the_Manual_switches()
        {
            // UAT allows bypass for manual runs and not for bridge runs.
            var source = WithHost("    const bool BypassFlows = true; // @host\n");

            Assert.Equal(ValidateStatus.Valid, ValidateWith(source, Uat(), RunMode.Manual).Status);
            Assert.Equal(ValidateStatus.Blocked, ValidateWith(source, Uat()).Status);
        }

        [Fact]
        public void A_RunAs_while_RunAs_is_not_allowed_for_bridge_runs_is_Blocked()
        {
            var result = ValidateWith(WithHost("    const string RunAs = \"anna@contoso.example\"; // @host type=user\n"), Uat());

            Assert.Equal(ValidateStatus.Blocked, result.Status);
            Assert.Equal("RunAs is not allowed for bridge runs; script set RunAs=\"anna@contoso.example\"", result.Blocked.Rule);
        }

        [Fact]
        public void A_RunAs_user_outside_the_allowed_users_is_Blocked_and_one_inside_is_Valid()
        {
            var policy = Uat();
            policy.Bridge.RunAsAllowed = true;
            policy.Bridge.AllowedUsers.Add("ben@contoso.example");

            var outside = ValidateWith(WithHost("    const string RunAs = \"anna@contoso.example\"; // @host type=user\n"), policy);
            var inside = ValidateWith(WithHost("    const string RunAs = \"BEN@contoso.example\"; // @host type=user\n"), policy);

            Assert.Equal(ValidateStatus.Blocked, outside.Status);
            Assert.Equal("\"anna@contoso.example\" is not in the RunAs allowed users for bridge runs; script set RunAs=\"anna@contoso.example\"", outside.Blocked.Rule);
            Assert.Equal(ValidateStatus.Valid, inside.Status);
        }

        [Fact]
        public void The_code_guard_blocks_before_the_switches_as_in_a_run()
        {
            var result = ValidateWith(WithHost("    const bool BypassPlugins = true; // @host\n    System.Net.WebClient Web;\n"), Uat());

            Assert.Equal(BlockLayer.Guard, result.Blocked.Layer);
        }

        [Fact]
        public void A_Valid_result_says_the_grid_is_checked_when_the_script_runs()
        {
            var result = ScriptHost.Validate(Request(TwoSteps));

            Assert.Contains("The category grid is checked when the script runs: a request in a Deny category still blocks it then.", result.Log);
            Assert.Equal("Valid: 3 consts, 2 steps", result.Log.Last());
        }

        [Fact]
        public void A_manual_validate_has_mode_Manual_in_its_json()
        {
            var json = JObject.Parse(ScriptHost.Validate(Request(TwoSteps, RunMode.Manual)).ToJson());

            Assert.Equal("Manual", (string)json["mode"]);
        }
    }
}
