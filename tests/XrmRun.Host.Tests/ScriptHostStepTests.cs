using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using XrmRun.Core;
using Xunit;

namespace XrmRun.Host.Tests
{
    // Spec 4.4, 6.2 step 6: [Step(n, "title")] methods run in ascending order; a script with only Run(Ctx) is one step.
    public class ScriptHostStepTests : IDisposable
    {
        readonly string _repo = Path.Combine(Path.GetTempPath(), "XrmRunTests", Guid.NewGuid().ToString("N"));

        public ScriptHostStepTests() => Directory.CreateDirectory(_repo);

        public void Dispose() => Directory.Delete(_repo, true);

        RunResult RunScript(string source, int? step = null) =>
            ScriptHost.Run(new RunRequest(TestScripts.TargetingDev(source), _repo) { Alias = "dev", Service = TestTarget.Service(), Step = step });

        // The script's own lines, without the run folder header and the "Step n · title" lines.
        static string[] ScriptLines(RunResult result) => result.Log.Skip(1).Where(l => !l.StartsWith("Step ")).ToArray();

        // Declared out of order, on purpose.
        const string ThreeSteps = @"
using XrmRun;

public class Outbox : IScript
{
    [Step(3, ""Assert"")]
    public void Check(Ctx ctx) { ctx.Log(""assert""); }

    [Step(1, ""Arrange"")]
    public void Prepare(Ctx ctx) { ctx.Log(""arrange""); }

    [Step(2, ""Act"")]
    public void Act(Ctx ctx) { ctx.Log(""act""); }
}";

        [Fact]
        public void Steps_run_in_ascending_order_whatever_the_order_they_are_declared_in()
        {
            var result = RunScript(ThreeSteps);

            Assert.Equal(RunStatus.Success, result.Status);
            Assert.Equal(new[] { "arrange", "act", "assert" }, ScriptLines(result));
            Assert.Equal(new[] { "1 Arrange Success", "2 Act Success", "3 Assert Success" }, Steps(result));
        }

        static string[] Steps(RunResult result) => result.Steps.Select(s => s.Number + " " + s.Title + " " + s.Status).ToArray();

        [Fact]
        public void A_script_with_only_a_Run_method_is_one_step()
        {
            var result = RunScript("using XrmRun;\npublic class Hello : IScript\n{\n    public void Run(Ctx ctx) { ctx.Log(\"hello\"); }\n}");

            Assert.Equal(RunStatus.Success, result.Status);
            Assert.Equal(new[] { "hello" }, ScriptLines(result));
            Assert.Equal(new[] { "1 Run Success" }, Steps(result));
        }

        // Step 2 runs the given body; steps 1 and 3 only log.
        static string StepTwo(string body, string usings = "") => usings + @"
using XrmRun;

public class Outbox : IScript
{
    const bool DryRun = false; // @host
    [Step(1, ""Arrange"")] public void Arrange(Ctx ctx) { ctx.Log(""arrange""); }
    [Step(2, ""Act"")] public void Act(Ctx ctx) { " + body + @" }
    [Step(3, ""Assert"")] public void Check(Ctx ctx) { ctx.Log(""assert""); }
}";

        [Fact]
        public void A_failed_step_ends_the_run_the_steps_after_it_are_Skipped_and_the_error_names_the_step()
        {
            var result = RunScript(StepTwo("ctx.Fail(\"No child outbox after 120s\");"));

            Assert.Equal(RunStatus.Failed, result.Status);
            Assert.Equal(new[] { "arrange" }, ScriptLines(result));
            Assert.Equal(new[] { "1 Arrange Success", "2 Act Failed", "3 Assert Skipped" }, Steps(result));
            var error = Assert.Single(result.Errors);
            Assert.Equal(2, error.Step);
            Assert.Equal(RunErrorType.Fail, error.Type);
        }

        [Fact]
        public void An_exception_in_a_step_names_that_step()
        {
            var result = RunScript(StepTwo("throw new System.InvalidOperationException(\"Contoso account not found\");"));

            Assert.Equal(new[] { "1 Arrange Success", "2 Act Failed", "3 Assert Skipped" }, Steps(result));
            Assert.Equal(2, Assert.Single(result.Errors).Step);
            Assert.Equal(RunErrorType.Exception, result.Errors[0].Type);
        }

        [Fact]
        public void A_blocked_step_ends_the_run_Blocked_and_the_steps_after_it_are_Skipped()
        {
            // Unknown messages with DryRun off are Blocked (layer A) until Layer A exists.
            var service = TestTarget.Service();
            var result = ScriptHost.Run(new RunRequest(TestScripts.TargetingDev(StepTwo("ctx.Service.Execute(new OrganizationRequest(\"new_ContosoAction\"));", "using Microsoft.Xrm.Sdk;")), _repo)
            {
                Alias = "dev",
                Service = service
            });

            Assert.Equal(RunStatus.Blocked, result.Status);
            Assert.Equal(new[] { "1 Arrange Success", "2 Act Blocked", "3 Assert Skipped" }, Steps(result));
            Assert.Empty(service.Requests);
        }

        [Fact]
        public void A_run_Blocked_by_TargetEnv_skips_every_step()
        {
            var result = ScriptHost.Run(new RunRequest(ThreeSteps, _repo) { Alias = "dev", Service = TestTarget.Service() });

            Assert.Equal(RunStatus.Blocked, result.Status);
            Assert.Equal(new[] { "1 Arrange Skipped", "2 Act Skipped", "3 Assert Skipped" }, Steps(result));
        }

        [Fact]
        public void A_run_of_one_step_runs_only_that_step_and_skips_the_others()
        {
            var result = RunScript(ThreeSteps, step: 2);

            Assert.Equal(RunStatus.Success, result.Status);
            Assert.Equal(new[] { "act" }, ScriptLines(result));
            Assert.Equal(new[] { "1 Arrange Skipped", "2 Act Success", "3 Assert Skipped" }, Steps(result));
        }

        [Fact]
        public void A_run_of_a_step_the_script_does_not_have_fails_and_runs_nothing()
        {
            var result = RunScript(ThreeSteps, step: 4);

            Assert.Equal(RunStatus.Failed, result.Status);
            Assert.Equal("The script has no step 4. Its steps are 1, 2, 3.", result.Message);
            Assert.Empty(ScriptLines(result));
            Assert.Equal(new[] { "1 Arrange Skipped", "2 Act Skipped", "3 Assert Skipped" }, Steps(result));
        }

        [Fact]
        public void A_step_number_used_twice_is_a_CompileError_XR0002_on_the_second_one_and_nothing_runs()
        {
            var service = TestTarget.Service();
            var result = ScriptHost.Run(new RunRequest(TestScripts.TargetingDev(
                "using XrmRun;\npublic class Twice : IScript\n{\n    [Step(1, \"Arrange\")] public void Arrange(Ctx ctx) { ctx.Log(\"arrange\"); }\n    [Step(1, \"Act\")] public void Act(Ctx ctx) { }\n}"), _repo)
            { Alias = "dev", Service = service });

            Assert.Equal(RunStatus.CompileError, result.Status);
            var error = Assert.Single(result.CompileErrors);
            Assert.Equal("XR0002", error.Code);
            Assert.Equal(5, error.Line);
            Assert.Equal(6, error.Column);
            Assert.Equal("Step 1 is used twice, by Arrange and Act. Each step needs its own number.", error.Message);
            Assert.Empty(ScriptLines(result));
            Assert.Empty(result.Steps);
        }

        [Theory]
        [InlineData("public static void Act(Ctx ctx) { }")]
        [InlineData("public int Act(Ctx ctx) { return 0; }")]
        [InlineData("public void Act() { }")]
        [InlineData("public void Act(Ctx ctx, int retries) { }")]
        [InlineData("public void Act(string ctx) { }")]
        [InlineData("void Act(Ctx ctx) { }")]
        [InlineData("public void Act<T>(Ctx ctx) { }")]
        public void A_step_method_with_another_signature_is_a_CompileError_XR0002_on_its_line(string method)
        {
            var result = RunScript("using XrmRun;\npublic class Wrong : IScript\n{\n    [Step(1, \"Arrange\")] public void Arrange(Ctx ctx) { }\n    [Step(2, \"Act\")]\n    " + method + "\n}");

            Assert.Equal(RunStatus.CompileError, result.Status);
            var error = Assert.Single(result.CompileErrors);
            Assert.Equal("XR0002", error.Code);
            Assert.Equal(6, error.Line);
            Assert.Equal("Step 2 must be declared public void Act(Ctx ctx).", error.Message);
        }

        [Fact]
        public void A_script_with_both_step_methods_and_a_Run_method_is_a_CompileError_XR0002_on_the_Run_line_and_nothing_runs()
        {
            var result = RunScript("using XrmRun;\npublic class Both : IScript\n{\n    [Step(1, \"Arrange\")] public void Arrange(Ctx ctx) { ctx.Log(\"arrange\"); }\n    public void Run(Ctx ctx) { ctx.Log(\"run\"); }\n}");

            Assert.Equal(RunStatus.CompileError, result.Status);
            var error = Assert.Single(result.CompileErrors);
            Assert.Equal("XR0002", error.Code);
            Assert.Equal(5, error.Line);
            Assert.Equal("This script has [Step] methods and a Run method. XrmRun runs either the steps or Run: make Run a step or remove it.", error.Message);
            Assert.Empty(ScriptLines(result));
        }

        [Fact]
        public void A_Run_method_marked_as_a_step_is_one_of_the_steps()
        {
            var result = RunScript("using XrmRun;\npublic class Marked : IScript\n{\n    [Step(1, \"Arrange\")] public void Arrange(Ctx ctx) { ctx.Log(\"arrange\"); }\n    [Step(2, \"Run\")] public void Run(Ctx ctx) { ctx.Log(\"run\"); }\n}");

            Assert.Equal(RunStatus.Success, result.Status);
            Assert.Equal(new[] { "arrange", "run" }, ScriptLines(result));
        }

        [Fact]
        public void Ctx_Run_tells_the_script_its_run_id_alias_mode_status_completed_steps_and_DryRun()
        {
            // Spec 4.5 uses CompletedSteps.Contains with only these usings: it must compile without System.Linq.
            var result = RunScript(@"
using XrmRun;

public class Info : IScript
{
    [Step(1, ""Arrange"")] public void Arrange(Ctx ctx) { }
    [Step(2, ""Act"")] public void Act(Ctx ctx) { }
    [Step(3, ""Assert"")]
    public void Check(Ctx ctx)
    {
        ctx.Log(ctx.Run.RunId, "" "", ctx.Run.Env, "" "", ctx.Run.Mode, "" "", ctx.Run.Status, "" "", ctx.Run.DryRun);
        ctx.Log(""completed "", string.Join("","", ctx.Run.CompletedSteps), "" has 2: "", ctx.Run.CompletedSteps.Contains(2));
    }
}");

            Assert.Equal(RunStatus.Success, result.Status);
            Assert.Equal(new[] { result.RunId + " dev Manual Success True", "completed 1,2 has 2: True" }, ScriptLines(result));
        }

        [Fact]
        public void Ctx_Run_completed_steps_of_a_one_step_run_hold_only_what_this_run_completed()
        {
            var result = RunScript("using XrmRun;\npublic class Info : IScript\n{\n    [Step(1, \"Arrange\")] public void Arrange(Ctx ctx) { }\n    [Step(2, \"Act\")] public void Act(Ctx ctx) { ctx.Log(\"completed [\", string.Join(\",\", ctx.Run.CompletedSteps), \"]\"); }\n}", step: 2);

            Assert.Equal(new[] { "completed []" }, ScriptLines(result));
        }

        [Fact]
        public void Run_json_lists_the_steps_with_their_status_and_the_error_names_its_step()
        {
            var result = RunScript(StepTwo("ctx.Fail(\"No child outbox after 120s\");"));

            var run = JObject.Parse(File.ReadAllText(Path.Combine(result.RunFolder, "run.json")));
            Assert.Equal(
                "[{\"n\":1,\"title\":\"Arrange\",\"status\":\"Success\"},{\"n\":2,\"title\":\"Act\",\"status\":\"Failed\"},{\"n\":3,\"title\":\"Assert\",\"status\":\"Skipped\"}]",
                run["steps"].ToString(Formatting.None));
            Assert.Equal(2, (int)run["errors"][0]["step"]);
        }

        [Fact]
        public void Run_json_steps_are_empty_when_the_script_did_not_compile()
        {
            var result = RunScript("using XrmRun;\npublic class Broken : IScript\n{\n    [Step(1, \"Arrange\")] public void Arrange(Ctx ctx) { int x = 0 }\n}");

            var run = JObject.Parse(File.ReadAllText(Path.Combine(result.RunFolder, "run.json")));
            Assert.Equal("CompileError", (string)run["status"]);
            Assert.Empty((JArray)run["steps"]);
        }

        [Fact]
        public void The_steps_callback_receives_every_status_change_as_the_run_goes()
        {
            var seen = new System.Collections.Generic.List<string>();

            ScriptHost.Run(new RunRequest(TestScripts.TargetingDev(StepTwo("ctx.Fail(\"stop\");")), _repo)
            {
                Alias = "dev",
                Service = TestTarget.Service(),
                OnSteps = steps => seen.Add(string.Join(", ", steps.Select(s => s.Number + " " + s.Status)))
            });

            Assert.Equal(new[]
            {
                "1 Pending, 2 Pending, 3 Pending",
                "1 Running, 2 Pending, 3 Pending",
                "1 Success, 2 Pending, 3 Pending",
                "1 Success, 2 Running, 3 Pending",
                "1 Success, 2 Failed, 3 Pending",
                "1 Success, 2 Failed, 3 Skipped"
            }, seen);
        }

        [Fact]
        public void A_steps_callback_that_throws_still_ends_the_run_with_run_json()
        {
            var result = ScriptHost.Run(new RunRequest(TestScripts.TargetingDev(ThreeSteps), _repo)
            {
                Alias = "dev",
                Service = TestTarget.Service(),
                OnSteps = steps => throw new IOException("Contoso steps pane closed")
            });

            Assert.Equal(RunStatus.Failed, result.Status);
            Assert.Equal("XrmRun hit an unexpected error. IOException: Contoso steps pane closed", result.Message);
            Assert.Equal(new[] { "1 Arrange Skipped", "2 Act Skipped", "3 Assert Skipped" }, Steps(result));
            Assert.True(File.Exists(Path.Combine(result.RunFolder, "run.json")));
        }

        // Spec 10.5: the Steps tab lists the steps of the editor buffer before any run, without compiling it.
        static string[] Read(string source) => ScriptHost.ReadSteps(source).Select(s => s.Number + " " + s.Title + " " + s.Status).ToArray();

        [Fact]
        public void ReadSteps_lists_the_steps_of_a_source_in_ascending_order_all_Pending()
        {
            Assert.Equal(new[] { "1 Arrange Pending", "2 Act Pending", "3 Assert Pending" }, Read(ThreeSteps));
        }

        [Fact]
        public void ReadSteps_lists_a_script_with_only_Run_as_one_step()
        {
            Assert.Equal(new[] { "1 Run Pending" }, Read("using XrmRun;\npublic class Hello : IScript\n{\n    public void Run(Ctx ctx) { }\n}"));
        }

        [Fact]
        public void ReadSteps_still_lists_the_steps_of_a_source_that_does_not_compile()
        {
            Assert.Equal(new[] { "2 Act Pending" }, Read("using XrmRun;\npublic class Half : IScript\n{\n    [Step(2, \"Act\")] public void Act(Ctx ctx) { int x = }\n}"));
        }

        [Fact]
        public void ReadSteps_lists_the_steps_of_the_public_class_that_runs()
        {
            Assert.Equal(new[] { "1 Load Pending" }, Read("using XrmRun;\nclass Helper : IScript\n{\n    [Step(9, \"Hidden\")] public void H(Ctx ctx) { }\n}\npublic class Real : IScript\n{\n    [Step(1, \"Load\")] public void Load(Ctx ctx) { }\n}"));
        }

        [Fact]
        public void ReadSteps_of_a_source_without_steps_or_Run_is_empty()
        {
            Assert.Empty(Read("public class Plain { }"));
        }

        [Fact]
        public void TargetEnv_is_checked_before_the_step_a_one_step_run_asks_for()
        {
            // Spec 6.2: the TargetEnv check (step 4) comes before the steps (step 6).
            var result = ScriptHost.Run(new RunRequest(ThreeSteps, _repo) { Alias = "dev", Service = TestTarget.Service(), Step = 4 });

            Assert.Equal(RunStatus.Blocked, result.Status);
        }

        [Fact]
        public void Each_step_starts_with_a_log_line_naming_it()
        {
            var result = RunScript(ThreeSteps);

            Assert.Equal(new[] { "Step 1 · Arrange", "arrange", "Step 2 · Act", "act", "Step 3 · Assert", "assert" }, result.Log.Skip(1));
        }
    }
}
