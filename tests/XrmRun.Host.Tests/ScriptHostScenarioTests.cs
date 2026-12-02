using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using XrmRun.Core;
using Xunit;

namespace XrmRun.Host.Tests
{
    // Spec 4.6, 6.1-6.3, 8.4, 9, ADR-0006: [Scenario] sets @param consts in the copy that runs, never in the file; each scenario has its
    // own run folder name and state file; a series runs them in turn, Failed goes on, Blocked or Cancelled stops it.
    public class ScriptHostScenarioTests : IDisposable
    {
        readonly string _repo = Path.Combine(Path.GetTempPath(), "XrmRunTests", Guid.NewGuid().ToString("N"));

        public ScriptHostScenarioTests() => Directory.CreateDirectory(_repo);

        public void Dispose() => Directory.Delete(_repo, true);

        string ScriptPath => Path.Combine(_repo, "scripts", "Outbox.cs");

        const string Scenarios = "[Scenario(\"Outlook\", \"Target=Outlook\", \"TimeoutSec=300\")]\n[Scenario(\"Slow flow\", \"TimeoutSec=600\")]\n";

        // Line 4 holds the first attribute, line 5 the second (with the default scenarios).
        static string Script(string scenarios = Scenarios, string step1 = "ctx.Log(\"target \", Target, \" timeout \", TimeoutSec);", string step2 = "", string extraConsts = "") =>
            "using Microsoft.Xrm.Sdk;\nusing Microsoft.Xrm.Sdk.Query;\nusing XrmRun;\n" + scenarios
            + "public class Outbox : IScript\n{\n"
            + "    const string ScriptName = \"Outbox\"; // @host\n"
            + "    " + TestScripts.TargetDev + "\n"
            + "    const int TimeoutSec = 120; // @param min=10 max=600\n"
            + "    const string Target = \"SharePoint\"; // @param options=SharePoint|Outlook|Teams\n"
            + extraConsts
            + "    [Step(1, \"Act\")] public void Act(Ctx ctx) { " + step1 + " }\n"
            + "    [Step(2, \"Assert\")] public void Assert(Ctx ctx) { " + step2 + " }\n"
            + "}";

        RunRequest Request(string source, string scenario = null, int? step = null, LayerAPolicy policy = null) => new RunRequest(source, _repo)
        {
            Alias = "dev", Service = TestTarget.Service(), ScriptPath = ScriptPath, Scenario = scenario, Step = step, Policy = policy ?? LayerAPolicy.Defaults(EnvironmentTag.Other)
        };

        RunResult Run(string source, string scenario = null, int? step = null) => ScriptHost.Run(Request(source, scenario, step));

        ValidateResult Validate(string source) => ScriptHost.Validate(new ValidateRequest(source, RunMode.Manual) { Alias = "dev", RepoRoot = _repo, ScriptPath = ScriptPath });

        static JObject RunJson(RunResult result) => JObject.Parse(File.ReadAllText(Path.Combine(result.RunFolder, "run.json")));

        static string[] ScriptLines(RunResult result) => result.Log.Where(l => l.StartsWith("target ") || l.StartsWith("saw ")).ToArray();

        static CompileDiagnostic SingleError(ValidateResult result)
        {
            Assert.Equal(ValidateStatus.CompileError, result.Status);
            return Assert.Single(result.CompileErrors);
        }

        [Fact]
        public void A_scenario_runs_with_its_values_and_the_file_keeps_its_own()
        {
            var source = Script();
            Directory.CreateDirectory(Path.GetDirectoryName(ScriptPath));
            File.WriteAllText(ScriptPath, source);
            var before = File.ReadAllBytes(ScriptPath);

            var result = Run(source, "Outlook");

            Assert.Equal(RunStatus.Success, result.Status);
            Assert.Equal(new[] { "target Outlook timeout 300" }, ScriptLines(result));
            Assert.Equal(before, File.ReadAllBytes(ScriptPath));
            var ran = File.ReadAllText(Path.Combine(result.RunFolder, "script.cs"));
            Assert.Contains("const string Target = \"Outlook\"; // @param options=SharePoint|Outlook|Teams", ran);
            Assert.Contains("const int TimeoutSec = 300; // @param min=10 max=600", ran);
            Assert.Equal(source.Replace("\"SharePoint\"; //", "\"Outlook\"; //").Replace("= 120;", "= 300;"), ran);
            var parameters = JObject.Parse(File.ReadAllText(Path.Combine(result.RunFolder, "params.json")));
            Assert.Equal(JToken.Parse("{\"TimeoutSec\":300,\"Target\":\"Outlook\"}"), parameters["params"]);
        }

        [Fact]
        public void The_log_names_the_scenario_and_its_values_after_the_run_header()
        {
            var result = Run(Script(), "Outlook");

            Assert.Equal("Run " + result.RunId + " · scenario Outlook → " + result.RunFolder, result.Log[0]);
            Assert.Equal(result.RunFolder, RunHeader.FolderOf(result.Log[0]));
            Assert.Equal("Scenario: Outlook · Target=Outlook, TimeoutSec=300", result.Log[1]);
        }

        [Fact]
        public void Without_a_scenario_the_file_values_run()
        {
            var result = Run(Script());

            Assert.Equal(new[] { "target SharePoint timeout 120" }, ScriptLines(result));
            Assert.Equal(JTokenType.Null, RunJson(result)["scenario"].Type);
        }

        [Fact]
        public void Run_json_names_the_scenario_and_the_run_folder_ends_with_it_without_spaces()
        {
            var result = Run(Script(), "Slow flow");

            Assert.Equal("Slow flow", (string)RunJson(result)["scenario"]);
            Assert.Equal(result.RunId + "-Slowflow", Path.GetFileName(result.RunFolder));
            Assert.Equal(Path.Combine(_repo, ".xrmrun", "runs", "Outbox"), Path.GetDirectoryName(result.RunFolder));
        }

        [Fact]
        public void The_run_history_lists_the_runs_of_scenarios()
        {
            var plain = Run(Script());
            var outlook = Run(Script(), "Outlook");

            var history = ScriptHost.ReadRunHistory(_repo, "Outbox", null);

            Assert.Equal(new[] { Path.GetFileName(plain.RunFolder), Path.GetFileName(outlook.RunFolder) }.OrderBy(n => n), history.Entries.Select(e => e.RunId).OrderBy(n => n));
        }

        [Fact]
        public void An_unknown_scenario_fails_the_run_naming_the_known_ones()
        {
            var result = Run(Script(), "Teams");

            Assert.Equal(RunStatus.Failed, result.Status);
            Assert.Equal("The script has no scenario \"Teams\". Its scenarios: Outlook, Slow flow.", result.Message);
            Assert.Equal("Teams", (string)RunJson(result)["scenario"]);
            Assert.Empty(ScriptLines(result));
        }

        [Fact]
        public void Scenario_names_are_matched_with_their_case()
        {
            Assert.Equal(RunStatus.Failed, Run(Script(), "outlook").Status);
        }

        // Spec 6.3: each scenario reads and writes its own state file, the file's values state.json.
        [Fact]
        public void Each_scenario_keeps_its_own_state()
        {
            var source = Script(step1: "ctx.State[\"target\"] = Target;", step2: "ctx.Log(\"saw \", ctx.State.ContainsKey(\"target\") ? ctx.State[\"target\"] : \"nothing\");");
            Run(source, "Outlook", step: 1);
            Run(source, step: 1);

            var outlook = Run(source, "Outlook", step: 2);
            var slow = Run(source, "Slow flow", step: 2);
            var plain = Run(source, step: 2);

            Assert.Equal(new[] { "saw Outlook" }, ScriptLines(outlook));
            Assert.Equal(new[] { "saw nothing" }, ScriptLines(slow));
            Assert.Equal(new[] { "saw SharePoint" }, ScriptLines(plain));
            var folder = Path.Combine(_repo, ".xrmrun", "runs", "Outbox");
            Assert.True(File.Exists(Path.Combine(folder, "state@dev.json")));
            Assert.True(File.Exists(Path.Combine(folder, "state.Outlook@dev.json")));
        }

        [Fact]
        public void Reset_state_of_a_scenario_deletes_only_its_state_file()
        {
            var source = Script(step1: "ctx.State[\"target\"] = Target;");
            Run(source, "Slow flow");
            Run(source);
            var folder = Path.Combine(_repo, ".xrmrun", "runs", "Outbox");

            var deleted = ScriptHost.ResetState(_repo, source, ScriptPath, "dev", scenario: "Slow flow");

            Assert.Equal(new[] { Path.Combine(folder, "state.Slowflow@dev.json") }, deleted);
            Assert.False(File.Exists(deleted[0]));
            Assert.True(File.Exists(Path.Combine(folder, "state@dev.json")));
        }

        [Fact]
        public void Validate_lists_the_scenarios()
        {
            var result = Validate(Script());

            Assert.Equal(ValidateStatus.Valid, result.Status);
            Assert.Equal(new[] { "Outlook", "Slow flow" }, result.Scenarios);
            Assert.Equal(new[] { "Outlook", "Slow flow" }, JObject.Parse(result.ToJson())["scenarios"].Select(t => (string)t));
            Assert.Equal("Valid: 4 consts, 2 steps, 2 scenarios", result.Summary);
        }

        [Fact]
        public void A_script_without_scenarios_lists_none()
        {
            var result = Validate(Script(scenarios: ""));

            Assert.Empty(result.Scenarios);
            Assert.Equal("Valid: 4 consts, 2 steps", result.Summary);
            Assert.Empty(JObject.Parse(result.ToJson())["scenarios"]);
        }

        [Fact]
        public void ReadScenarios_gives_each_scenario_with_its_values()
        {
            var scenarios = ScriptHost.ReadScenarios(Script());

            Assert.Equal(new[] { "Outlook", "Slow flow" }, scenarios.Select(s => s.Name));
            Assert.Equal(new object[] { "Outlook", 300 }, scenarios[0].Values.Select(v => v.Value));
            Assert.Equal(4, scenarios[0].Line);
        }

        [Theory]
        [InlineData("[Scenario(\"Prod check\", \"DryRun=false\")]\n", "XR0003 (4,25): Scenario \"Prod check\" sets DryRun: a scenario sets @param consts only.")]
        [InlineData("[Scenario(\"Other env\", \"TargetEnv=prod\")]\n", "XR0003 (4,24): Scenario \"Other env\" sets TargetEnv: a scenario sets @param consts only.")]
        [InlineData("[Scenario(\"Typo\", \"Targte=Outlook\")]\n", "XR0003 (4,19): Scenario \"Typo\" sets Targte, but the script has no @param const Targte.")]
        [InlineData("[Scenario(\"A\")]\n[Scenario(\"a\")]\n", "XR0003 (5,2): Scenario \"a\" is declared twice.")]
        [InlineData("[Scenario(\"\")]\n", "XR0003 (4,11): A scenario needs a name.")]
        [InlineData("[Scenario(\"  \", \"Target=Outlook\")]\n", "XR0003 (4,11): A scenario needs a name.")]
        [InlineData("[Scenario(\"(file values)\")]\n", "XR0003 (4,11): (file values) stands for the file's own values: give the scenario another name.")]
        [InlineData("[Scenario(\"Slow flow\")]\n[Scenario(\"Slowflow\")]\n", "XR0003 (5,2): Scenarios \"Slow flow\" and \"Slowflow\" would share the run folder name Slowflow: give them names that differ in letters or digits.")]
        [InlineData("[Scenario(\"A\", \"Target\")]\n", "XR0003 (4,16): Scenario \"A\": \"Target\" isn't a Name=value pair.")]
        [InlineData("[Scenario(\"A\", \"Target=Outlook\", \"Target=Teams\")]\n", "XR0003 (4,34): Scenario \"A\" sets Target twice.")]
        [InlineData("[Scenario(\"A\", nameof(Outbox))]\n", "XR0003 (4,2): [Scenario] takes plain strings: a name, then Name=value pairs, like [Scenario(\"Outlook\", \"Target=Outlook\")].")]
        [InlineData("[Scenario(\"Slow flow\", \"TimeoutSec=900\")]\n", "XR0001 (4,24): Scenario \"Slow flow\": TimeoutSec=900 is outside min=10 max=600.")]
        [InlineData("[Scenario(\"Fast\", \"TimeoutSec=five\")]\n", "XR0001 (4,19): Scenario \"Fast\": TimeoutSec takes a whole number, not \"five\".")]
        [InlineData("[Scenario(\"Fax\", \"Target=Fax\")]\n", "XR0001 (4,18): Scenario \"Fax\": Target=Fax isn't one of the options SharePoint|Outlook|Teams.")]
        public void A_broken_scenario_is_a_compile_error_on_its_attribute(string scenarios, string error)
        {
            Assert.Equal(error, SingleError(Validate(Script(scenarios))).ToString());
        }

        [Fact]
        public void A_bool_scenario_value_takes_true_or_false()
        {
            var source = Script("[Scenario(\"Loud\", \"Verbose=yes\")]\n", extraConsts: "    const bool Verbose = false; // @param\n");

            Assert.Equal("XR0001 (4,19): Scenario \"Loud\": Verbose takes true or false, not \"yes\".", SingleError(Validate(source)).ToString());
        }

        [Fact]
        public void A_scenario_on_another_class_than_the_script_is_refused()
        {
            var source = Script(scenarios: "") + "\n[Scenario(\"A\")]\npublic class Helper { }";

            Assert.Equal("XR0003", SingleError(Validate(source)).Code);
        }

        [Fact]
        public void A_broken_scenario_ends_any_run_as_CompileError_before_anything_runs()
        {
            var result = Run(Script("[Scenario(\"Prod check\", \"DryRun=false\")]\n"));

            Assert.Equal(RunStatus.CompileError, result.Status);
            Assert.Equal("XR0003", Assert.Single(result.CompileErrors).Code);
            Assert.Empty(ScriptLines(result));
        }

        // Spec 4.1: the file compiles with dotnet build, so the attribute comes from XrmRun.Abstractions.
        [Fact]
        public void The_attribute_compiles_with_its_full_name()
        {
            var source = Script("[XrmRun.ScenarioAttribute(\"Outlook\", \"Target=Outlook\")]\n");

            Assert.Equal(new[] { "target Outlook timeout 120" }, ScriptLines(Run(source, "Outlook")));
        }

        // --- Series ---

        // Target=Teams fails the step, Target=Outlook reads (Read = Deny blocks it), the others pass.
        static string SeriesScript(string scenarios) => Script(scenarios,
            step1: "if (Target == \"Teams\") ctx.Fail(\"Teams is not ready\"); if (Target == \"Outlook\") ctx.Service.RetrieveMultiple(new QueryExpression(\"account\")); ctx.Log(\"target \", Target, \" timeout \", TimeoutSec);");

        static LayerAPolicy ReadDenied()
        {
            var policy = LayerAPolicy.Defaults(EnvironmentTag.Dev);
            policy.TagConfirmed = true;
            policy.Grid.Single(r => r.Category == Category.Read).Manual = GridValue.Deny;
            return policy;
        }

        SeriesResult Series(string source, LayerAPolicy policy = null, Func<RunRequest> next = null, Func<ProdConfirmation, string> confirm = null)
        {
            var request = Request(source, policy: policy);
            request.ConfirmProd = confirm;
            var run = Task.Run(() => ScriptHost.RunSeries(request, next));
            Assert.True(run.Wait(TestTiming.Hung), "The series did not end.");
            return run.Result;
        }

        [Fact]
        public void A_series_runs_every_scenario_in_turn_each_with_its_folder()
        {
            var series = Series(Script());

            Assert.Equal(RunStatus.Success, series.Status);
            Assert.Equal(new[] { "Outlook", "Slow flow" }, series.Runs.Select(r => r.Scenario));
            Assert.Equal(new[] { "target Outlook timeout 300" }, ScriptLines(series.Runs[0].Result));
            Assert.Equal(new[] { "target SharePoint timeout 600" }, ScriptLines(series.Runs[1].Result));
            Assert.EndsWith("-Outlook", series.Runs[0].Result.RunFolder);
            Assert.EndsWith("-Slowflow", series.Runs[1].Result.RunFolder);
            Assert.Equal("All scenarios: Success · Outlook Success, Slow flow Success", series.Summary);
        }

        [Fact]
        public void A_failed_scenario_lets_the_series_go_on_and_fails_it()
        {
            var series = Series(SeriesScript("[Scenario(\"Teams\", \"Target=Teams\")]\n[Scenario(\"Slow flow\", \"TimeoutSec=600\")]\n"));

            Assert.Equal(RunStatus.Failed, series.Status);
            Assert.Equal(new[] { RunStatus.Failed, RunStatus.Success }, series.Runs.Select(r => r.Result.Status));
            var json = JObject.Parse(series.ToJson());
            Assert.Equal("Failed", (string)json["status"]);
            Assert.Equal("Teams is not ready", (string)json["scenarios"][0]["reason"]);
            Assert.Equal(JTokenType.Null, json["scenarios"][1]["reason"].Type);
            Assert.Equal(".xrmrun/runs/Outbox/" + Path.GetFileName(series.Runs[1].Result.RunFolder), (string)json["scenarios"][1]["runFolder"]);
            Assert.Equal(series.Runs[1].Result.RunId, (string)json["scenarios"][1]["runId"]);
        }

        [Fact]
        public void A_blocked_scenario_stops_the_series_even_after_a_failed_one()
        {
            var series = Series(SeriesScript("[Scenario(\"Teams\", \"Target=Teams\")]\n[Scenario(\"Outlook\", \"Target=Outlook\")]\n[Scenario(\"Slow flow\", \"TimeoutSec=600\")]\n"), ReadDenied());

            Assert.Equal(RunStatus.Blocked, series.Status);
            Assert.Equal(new[] { "Teams", "Outlook" }, series.Runs.Select(r => r.Scenario));
            var json = JObject.Parse(series.ToJson());
            Assert.Equal("Blocked", (string)json["status"]);
            Assert.StartsWith("Read = Deny for manual runs", (string)json["scenarios"][1]["reason"]);
        }

        [Fact]
        public void A_cancelled_scenario_stops_the_series()
        {
            var source = Script("[Scenario(\"A\")]\n[Scenario(\"B\")]\n[Scenario(\"C\")]\n");
            var made = 0;
            RunRequest Next()
            {
                made++;
                var next = Request(source);
                next.Cancel = new RunCancel();
                next.Cancel.Cancel();
                return next;
            }

            var series = Series(source, next: Next);

            Assert.Equal(RunStatus.Cancelled, series.Status);
            Assert.Equal(new[] { RunStatus.Success, RunStatus.Cancelled }, series.Runs.Select(r => r.Result.Status));
            Assert.Equal("B", series.Runs[1].Result.Scenario);
            Assert.Equal(1, made);
        }

        [Fact]
        public void A_broken_scenario_runs_nothing()
        {
            var series = Series(Script("[Scenario(\"Outlook\", \"Target=Outlook\")]\n[Scenario(\"Slow flow\", \"TimeoutSec=900\")]\n"));

            Assert.Equal(RunStatus.CompileError, series.Status);
            Assert.Empty(series.Runs);
            Assert.False(Directory.Exists(Path.Combine(_repo, ".xrmrun")));
            var json = JObject.Parse(series.ToJson());
            Assert.Equal("CompileError", (string)json["status"]);
            Assert.Equal("XR0001", (string)json["compileErrors"][0]["code"]);
            Assert.Empty(json["scenarios"]);
            Assert.Equal("All scenarios: CompileError: 1 error. No scenario ran.", series.Summary);
        }

        [Fact]
        public void A_compile_error_in_the_code_runs_nothing()
        {
            var series = Series(Script(step1: "missing();"));

            Assert.Equal(RunStatus.CompileError, series.Status);
            Assert.Empty(series.Runs);
        }

        [Fact]
        public void A_series_of_a_script_without_scenarios_is_refused()
        {
            var series = Series(Script(scenarios: ""));

            Assert.Equal(RunStatus.Failed, series.Status);
            Assert.Empty(series.Runs);
            var json = JObject.Parse(series.ToJson());
            Assert.Equal("This script has no scenarios.", (string)json["reason"]);
            Assert.Equal("This script has no scenarios.", (string)json["errors"][0]["message"]);
        }

        [Fact]
        public void A_series_logs_its_summary_last()
        {
            var lines = new List<string>();
            var request = Request(Script());
            request.OnLog = line => { lock (lines) lines.Add(line); };

            ScriptHost.RunSeries(request);

            Assert.Equal("All scenarios: Success · Outlook Success, Slow flow Success", lines.Last());
            Assert.Equal(2, lines.Count(l => l.StartsWith("Run ")));
        }

        // Spec 6.2 step 5: the Prod confirmation is asked once for the series; its answer stands for every run.
        [Fact]
        public void A_series_asks_the_Prod_confirmation_once()
        {
            var asked = new List<ProdConfirmation>();
            var prod = LayerAPolicy.Defaults(EnvironmentTag.Prod).ConfirmedAs(EnvironmentTag.Prod);
            var source = Script(extraConsts: "    const bool DryRun = false; // @host\n");

            var series = Series(source, prod, confirm: c => { asked.Add(c); return c.ExpectedName; });

            Assert.Single(asked);
            Assert.Equal(new[] { RunStatus.Success, RunStatus.Success }, series.Runs.Select(r => r.Result.Status));
        }

        [Fact]
        public void A_refused_Prod_confirmation_stops_the_series()
        {
            var asked = 0;
            var prod = LayerAPolicy.Defaults(EnvironmentTag.Prod).ConfirmedAs(EnvironmentTag.Prod);
            var source = Script(extraConsts: "    const bool DryRun = false; // @host\n");

            var series = Series(source, prod, confirm: c => { asked++; return null; });

            Assert.Equal(1, asked);
            Assert.Equal(RunStatus.Cancelled, series.Status);
            Assert.Single(series.Runs);
        }

        [Fact]
        public void A_series_of_one_step_runs_that_step_of_each_scenario()
        {
            var request = Request(Script(step2: "ctx.Log(\"saw step 2\");"), step: 2);

            var series = ScriptHost.RunSeries(request);

            Assert.All(series.Runs, r => Assert.Equal(new[] { StepStatus.Skipped, StepStatus.Success }, r.Result.Steps.Select(s => s.Status)));
        }
    }
}
