using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using XrmRun.Core;
using Xunit;

namespace XrmRun.Host.Tests
{
    // Spec 5 (State), 6.3: ctx.State is loaded from <run root>/<ScriptName>/state.json before the first step and saved after each step.
    public class ScriptHostStateTests : IDisposable
    {
        readonly string _repo = Path.Combine(Path.GetTempPath(), "XrmRunTests", Guid.NewGuid().ToString("N"));

        public ScriptHostStateTests() => Directory.CreateDirectory(_repo);

        public void Dispose() => Directory.Delete(_repo, true);

        string StatePath => Path.Combine(_repo, ".xrmrun", "runs", "Outbox", "state.json");

        RunResult RunScript(string source, int? step = null, Action<IReadOnlyList<StepResult>> onSteps = null) =>
            ScriptHost.Run(new RunRequest(TestScripts.TargetingDev(source), _repo) { Alias = "dev", Service = TestTarget.Service(), Step = step, OnSteps = onSteps });

        // The script's own lines, without the run folder header and the "Step n · title" lines.
        static string[] ScriptLines(RunResult result) => result.Log.Skip(1).Where(l => !l.StartsWith("Step ")).ToArray();

        static string Steps(string step1, string step2) => @"
using System;
using System.Collections.Generic;
using Microsoft.Xrm.Sdk;
using XrmRun;

public class Outbox : IScript
{
    const string ScriptName = ""Outbox""; // @host
    [Step(1, ""Arrange"")] public void Arrange(Ctx ctx) { " + step1 + @" }
    [Step(2, ""Act"")] public void Act(Ctx ctx) { " + step2 + @" }
}";

        [Fact]
        public void State_is_saved_after_each_step_so_it_can_be_read_while_the_run_goes_on()
        {
            string afterStep1 = null;
            RunScript(Steps("ctx.State[\"account\"] = \"Contoso\";", ""), onSteps: steps =>
            {
                if (afterStep1 == null && steps[0].Status == StepStatus.Success) afterStep1 = File.ReadAllText(StatePath);
            });

            Assert.NotNull(afterStep1);
            Assert.Equal("Contoso", (string)JObject.Parse(afterStep1)["account"]);
        }

        [Fact]
        public void A_later_run_starts_with_the_state_the_earlier_run_saved()
        {
            const string count = "ctx.State[\"runs\"] = ctx.State.ContainsKey(\"runs\") ? (int)ctx.State[\"runs\"] + 1 : 1; ctx.Log(\"runs \", ctx.State[\"runs\"]);";

            RunScript(Steps(count, ""));
            var second = RunScript(Steps(count, ""));

            Assert.Equal(RunStatus.Success, second.Status);
            Assert.Equal(new[] { "runs 2" }, ScriptLines(second));
        }

        [Fact]
        public void A_run_of_one_step_sees_what_an_earlier_run_of_the_step_before_stored()
        {
            var source = Steps(
                "ctx.State[\"accountId\"] = new Guid(\"3f2504e0-4f89-11d3-9a0c-0305e82c3301\");",
                "ctx.Log(\"account \", (Guid)ctx.State[\"accountId\"]);");
            RunScript(source, step: 1);

            var result = RunScript(source, step: 2);

            Assert.Equal(RunStatus.Success, result.Status);
            Assert.Equal(new[] { "account 3f2504e0-4f89-11d3-9a0c-0305e82c3301" }, ScriptLines(result));
        }

        [Fact]
        public void The_documented_types_come_back_as_the_same_type_in_a_later_run()
        {
            var source = Steps(@"
        ctx.State[""text""] = ""Contoso"";
        ctx.State[""flag""] = true;
        ctx.State[""int""] = 42;
        ctx.State[""long""] = 5000000000L;
        ctx.State[""double""] = 1.5;
        ctx.State[""decimal""] = 12.30m;
        ctx.State[""guid""] = new Guid(""3f2504e0-4f89-11d3-9a0c-0305e82c3301"");
        ctx.State[""date""] = new DateTime(2026, 12, 1, 9, 30, 0, DateTimeKind.Utc);
        ctx.State[""account""] = new EntityReference(""account"", new Guid(""9a0c0305-4f89-11d3-9a0c-0305e82c3301"")) { Name = ""Contoso Ltd"" };
        ctx.State[""ids""] = new List<Guid> { new Guid(""3f2504e0-4f89-11d3-9a0c-0305e82c3301"") };
        ctx.State[""counts""] = new Dictionary<string, int> { { ""accounts"", 3 } };
        ctx.State[""nothing""] = null;", @"
        foreach (var key in new[] { ""text"", ""flag"", ""int"", ""long"", ""double"", ""decimal"", ""guid"", ""date"" })
            ctx.Log(key, "" "", ctx.State[key].GetType().Name, "" "", Convert.ToString(ctx.State[key], System.Globalization.CultureInfo.InvariantCulture));
        ctx.Log(""date kind "", ((DateTime)ctx.State[""date""]).Kind);
        var account = (EntityReference)ctx.State[""account""];
        ctx.Log(""account "", account.LogicalName, "" "", account.Id, "" "", account.Name);
        var ids = (List<object>)ctx.State[""ids""];
        ctx.Log(""ids "", ids[0].GetType().Name, "" "", ids[0]);
        var counts = (Dictionary<string, object>)ctx.State[""counts""];
        ctx.Log(""counts "", counts[""accounts""].GetType().Name, "" "", counts[""accounts""]);
        ctx.Log(""nothing "", ctx.State.ContainsKey(""nothing""), "" "", ctx.State[""nothing""] == null);");
            RunScript(source, step: 1);

            var result = RunScript(source, step: 2);

            Assert.Equal(RunStatus.Success, result.Status);
            Assert.Equal(new[]
            {
                "text String Contoso", "flag Boolean True", "int Int32 42", "long Int64 5000000000", "double Double 1.5", "decimal Decimal 12.30",
                "guid Guid 3f2504e0-4f89-11d3-9a0c-0305e82c3301", "date DateTime 12/01/2026 09:30:00", "date kind Utc",
                "account account 9a0c0305-4f89-11d3-9a0c-0305e82c3301 Contoso Ltd", "ids Guid 3f2504e0-4f89-11d3-9a0c-0305e82c3301", "counts Int32 3", "nothing True True"
            }, ScriptLines(result));
        }

        [Fact]
        public void The_next_step_of_the_same_run_reads_the_values_as_a_later_run_would()
        {
            // An object of the script's own class is saved as its JSON, so step 2 reads that JSON whether or not step 1 ran in this run.
            var result = RunScript(Steps(
                "ctx.State[\"plan\"] = new Plan { Name = \"Contoso\", Size = 3 };",
                "var plan = (Dictionary<string, object>)ctx.State[\"plan\"]; ctx.Log(plan[\"Name\"], \" \", plan[\"Size\"].GetType().Name, \" \", plan[\"Size\"]);")
                .Replace("public class Outbox", "public class Plan { public string Name { get; set; } public int Size { get; set; } }\npublic class Outbox"));

            Assert.Equal(RunStatus.Success, result.Status);
            Assert.Equal(new[] { "Contoso Int64 3" }, ScriptLines(result));
        }

        [Fact]
        public void A_value_that_does_not_serialize_fails_its_step_naming_the_key_and_keeps_the_state_saved_before()
        {
            var source = Steps("ctx.State[\"account\"] = \"Contoso\";", "ctx.State[\"loop\"] = new Loop();")
                .Replace("public class Outbox", "public class Loop { public Loop Self => this; }\npublic class Outbox");

            var result = RunScript(source);

            Assert.Equal(RunStatus.Failed, result.Status);
            Assert.StartsWith("State \"loop\" can't be saved: Self referencing loop detected", result.Message);
            var error = Assert.Single(result.Errors);
            Assert.Equal(2, error.Step);
            Assert.Equal(RunErrorType.Fail, error.Type);
            Assert.Equal(new[] { StepStatus.Success, StepStatus.Failed }, result.Steps.Select(s => s.Status));
            var saved = JObject.Parse(File.ReadAllText(StatePath));
            Assert.Equal("Contoso", (string)saved["account"]);
            Assert.Null(saved["loop"]);
        }

        [Fact]
        public void A_list_that_holds_itself_fails_its_step_naming_the_key()
        {
            var result = RunScript(Steps("var items = new List<object>(); items.Add(items); ctx.State[\"items\"] = items;", ""));

            Assert.Equal(RunStatus.Failed, result.Status);
            Assert.StartsWith("State \"items\" can't be saved: ", result.Message);
        }

        [Fact]
        public void A_value_that_does_not_serialize_after_a_failed_step_is_a_second_error_in_run_json()
        {
            var source = Steps("ctx.State[\"loop\"] = new Loop(); ctx.Fail(\"No child outbox after 120s\");", "")
                .Replace("public class Outbox", "public class Loop { public Loop Self => this; }\npublic class Outbox");

            var result = RunScript(source);

            Assert.Equal(RunStatus.Failed, result.Status);
            Assert.Equal("No child outbox after 120s", result.Message);
            Assert.Equal(2, result.Errors.Count);
            Assert.StartsWith("State \"loop\" can't be saved: ", result.Errors[1].Message);
            Assert.Equal(1, result.Errors[1].Step);
            var run = JObject.Parse(File.ReadAllText(Path.Combine(result.RunFolder, "run.json")));
            Assert.Equal(2, ((JArray)run["errors"]).Count);
        }

        [Theory]
        [InlineData("{ \"account\": { \"$type\": \"EntityReference\", \"value\": \"Contoso\" } }")]
        [InlineData("{ \"account\": { \"$type\": \"EntityReference\", \"value\": { \"logicalName\": \"account\" } } }")]
        [InlineData("{ \"count\": { \"$type\": \"Int32\", \"value\": { \"n\": 1 } } }")]
        public void A_state_json_with_a_malformed_value_fails_the_run_with_the_reset_hint(string json)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(StatePath));
            File.WriteAllText(StatePath, json);

            var result = RunScript(Steps("ctx.Log(\"arrange\");", ""));

            Assert.StartsWith("state.json can't be read: ", result.Message);
            Assert.EndsWith(" Reset state in the Steps tab to start again.", result.Message);
        }

        [Fact]
        public void State_stored_before_a_step_fails_is_saved_and_read_by_the_next_run()
        {
            var source = Steps(
                "ctx.State[\"accountId\"] = new Guid(\"3f2504e0-4f89-11d3-9a0c-0305e82c3301\"); ctx.Fail(\"No child outbox after 120s\");",
                "ctx.Log(\"account \", ctx.State[\"accountId\"]);");
            var failed = RunScript(source);

            var later = RunScript(source, step: 2);

            Assert.Equal(RunStatus.Failed, failed.Status);
            Assert.Equal(new[] { "account 3f2504e0-4f89-11d3-9a0c-0305e82c3301" }, ScriptLines(later));
        }

        [Fact]
        public void State_is_saved_while_another_program_holds_state_json_open()
        {
            // A virus scanner or an editor reading the file, sharing read and write but not delete.
            var source = Steps("ctx.State[\"account\"] = \"Contoso\";", "ctx.State[\"contact\"] = \"Yvonne\";");
            RunScript(source, step: 1);
            RunResult result;
            using (new FileStream(StatePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                result = RunScript(source, step: 2);

            Assert.Equal(RunStatus.Success, result.Status);
            Assert.Equal("Yvonne", (string)JObject.Parse(File.ReadAllText(StatePath))["contact"]);
        }

        [Fact]
        public void A_script_that_never_uses_state_writes_no_state_json()
        {
            RunScript(Steps("ctx.Log(\"arrange\");", ""));

            Assert.False(File.Exists(StatePath));
        }

        [Fact]
        public void ResetState_deletes_the_saved_state_so_the_next_run_starts_empty()
        {
            var source = Steps("ctx.State[\"account\"] = \"Contoso\";", "ctx.Log(\"has account \", ctx.State.ContainsKey(\"account\"));");
            RunScript(source, step: 1);

            var deleted = ScriptHost.ResetState(_repo, TestScripts.TargetingDev(source), null);
            var existsAfterReset = File.Exists(StatePath);
            var result = RunScript(source, step: 2);

            Assert.Equal(StatePath, deleted);
            Assert.False(existsAfterReset);
            Assert.Equal(new[] { "has account False" }, ScriptLines(result));
        }

        [Fact]
        public void ResetState_of_a_script_without_saved_state_deletes_nothing()
        {
            Assert.Null(ScriptHost.ResetState(_repo, Steps("", ""), null));
        }

        [Fact]
        public void A_state_json_that_is_not_valid_fails_the_run_before_the_first_step()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(StatePath));
            File.WriteAllText(StatePath, "{ \"account\": ");

            var result = RunScript(Steps("ctx.Log(\"arrange\");", ""));

            Assert.Equal(RunStatus.Failed, result.Status);
            Assert.StartsWith("state.json can't be read: ", result.Message);
            Assert.EndsWith(" Reset state in the Steps tab to start again.", result.Message);
            Assert.Empty(ScriptLines(result));
            Assert.Equal(new[] { StepStatus.Skipped, StepStatus.Skipped }, result.Steps.Select(s => s.Status));
        }
    }
}
