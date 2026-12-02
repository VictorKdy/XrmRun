using System;
using System.IO;
using System.Linq;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using XrmRun.Core;
using XrmRun.Host;
using XrmRun.Host.Fake;
using Xunit;

namespace XrmRun.Host.Tests
{
    public class ScriptHostTests : IDisposable
    {
        // A throwaway repo root per test: the run folders go to <repo>/.xrmrun/runs.
        readonly string _repo = Path.Combine(Path.GetTempPath(), "XrmRunTests", Guid.NewGuid().ToString("N"));

        public ScriptHostTests() => Directory.CreateDirectory(_repo);

        public void Dispose() => Directory.Delete(_repo, true);

        // Every script targets the test alias dev (TestScripts.TargetingDev); TargetEnv itself is tested in ScriptHostTargetEnvTests.
        RunResult RunScript(string source, RecordingOrganizationService service = null, string scriptPath = null)
        {
            return ScriptHost.Run(new RunRequest(TestScripts.TargetingDev(source), _repo) { Alias = "dev", Service = service ?? TestTarget.Service(), ScriptPath = scriptPath });
        }

        // The first log line names the run folder; the script's own lines follow.
        static string[] ScriptLines(RunResult result) => result.Log.Skip(1).ToArray();

        // Dates stay as written, so the test sees the exact text of run.json.
        static JObject ReadJson(string path)
        {
            using (var reader = new JsonTextReader(new StringReader(File.ReadAllText(path))) { DateParseHandling = DateParseHandling.None })
                return JObject.Load(reader);
        }

        const string SuccessScript = @"
using XrmRun;

public class Hello : IScript
{
    const string TargetEnv = ""dev""; // @host
    public void Run(Ctx ctx)
    {
        ctx.Log(""Hello "", ""Contoso"");
        ctx.Log(""second line"");
    }
}";

        [Fact]
        public void Success_when_the_run_method_returns_and_the_log_lines_are_kept()
        {
            var result = RunScript(SuccessScript);

            Assert.Equal(RunStatus.Success, result.Status);
            Assert.Equal(new[] { "Hello Contoso", "second line" }, ScriptLines(result));
            Assert.Equal("dev", result.Alias);
        }

        [Fact]
        public void Failed_with_the_exception_message_when_the_script_throws_and_the_log_before_it_is_kept()
        {
            var result = RunScript(@"
using System;
using XrmRun;

public class Boom : IScript
{
    public void Run(Ctx ctx)
    {
        ctx.Log(""before"");
        throw new InvalidOperationException(""Contoso account not found"");
    }
}");

            Assert.Equal(RunStatus.Failed, result.Status);
            Assert.Equal("InvalidOperationException: Contoso account not found", result.Message);
            Assert.Equal(new[] { "before" }, ScriptLines(result));
        }

        [Fact]
        public void Failed_with_the_reason_when_the_script_calls_ctx_fail()
        {
            var result = RunScript(@"
using XrmRun;

public class Stop : IScript
{
    public void Run(Ctx ctx)
    {
        ctx.Fail(""No child outbox after 120s"");
        ctx.Log(""never written"");
    }
}");

            Assert.Equal(RunStatus.Failed, result.Status);
            Assert.Equal("No child outbox after 120s", result.Message);
            Assert.Empty(ScriptLines(result));
        }

        [Fact]
        public void CompileError_lists_every_error_with_code_line_column_and_message()
        {
            var result = RunScript("using XrmRun;\n\npublic class Broken : IScript\n{\n    public void Run(Ctx ctx)\n    {\n        int sum = 0\n        logg(\"x\");\n    }\n}");

            Assert.Equal(RunStatus.CompileError, result.Status);
            Assert.Equal(2, result.CompileErrors.Count);
            var missingSemicolon = result.CompileErrors[0];
            Assert.Equal("CS1002", missingSemicolon.Code);
            Assert.Equal(7, missingSemicolon.Line);
            Assert.Equal(20, missingSemicolon.Column);
            Assert.Contains(";", missingSemicolon.Message);
            var unknownName = result.CompileErrors[1];
            Assert.Equal("CS0103", unknownName.Code);
            Assert.Equal(8, unknownName.Line);
            Assert.Equal(9, unknownName.Column);
            Assert.Contains("logg", unknownName.Message);
            Assert.Empty(ScriptLines(result));
        }

        [Fact]
        public void A_script_can_call_ctx_service_and_the_fake_records_the_request()
        {
            var service = TestTarget.Service();

            // The script deletes what it creates, so the same test can run against a real environment.
            var result = RunScript(@"
using Microsoft.Xrm.Sdk;
using XrmRun;

public class CreateAccount : IScript
{
    const bool DryRun = false; // @host
    public void Run(Ctx ctx)
    {
        var account = new Entity(""account"");
        account[""name""] = ""Contoso"";
        var id = ctx.Service.Create(account);
        ctx.Log(""created "", id != System.Guid.Empty);
        ctx.Service.Delete(""account"", id);
    }
}", service);

            Assert.Equal(RunStatus.Success, result.Status);
            Assert.Equal(new[] { "created True" }, ScriptLines(result));
            Assert.Equal(2, service.Requests.Count);
            var create = Assert.IsType<CreateRequest>(service.Requests[0]);
            Assert.Equal("account", create.Target.LogicalName);
            Assert.Equal("Contoso", create.Target["name"]);
            var delete = Assert.IsType<DeleteRequest>(service.Requests[1]);
            Assert.Equal("account", delete.Target.LogicalName);
        }

        [Fact]
        public void Failed_when_the_service_refuses_a_request_and_the_refused_request_is_still_recorded()
        {
            var service = TestTarget.Service();

            var result = RunScript(@"
using Microsoft.Xrm.Sdk;
using XrmRun;

public class UpdateWithoutId : IScript
{
    const bool DryRun = false; // @host
    public void Run(Ctx ctx)
    {
        var account = new Entity(""account"");
        account[""name""] = ""Contoso"";
        ctx.Service.Update(account);
    }
}", service);

            Assert.Equal(RunStatus.Failed, result.Status);
            Assert.Contains("requires the record id", result.Message);
            Assert.IsType<UpdateRequest>(Assert.Single(service.Requests));
        }

        [Fact]
        public void Failed_when_a_script_sends_a_request_type_the_service_does_not_model()
        {
            var result = RunScript(@"
using Microsoft.Crm.Sdk.Messages;
using XrmRun;

public class Who : IScript
{
    public void Run(Ctx ctx)
    {
        ctx.Service.Execute(new WhoAmIRequest());
    }
}");

            Assert.Equal(RunStatus.Failed, result.Status);
            Assert.Contains("does not model the request WhoAmI", result.Message);
        }

        [Fact]
        public void Failed_with_a_clear_message_when_there_is_no_connection()
        {
            var result = ScriptHost.Run(new RunRequest(SuccessScript, _repo) { Alias = "dev" });

            Assert.Equal(RunStatus.Failed, result.Status);
            Assert.Equal("No connection to run against. Connect to an environment first.", result.Message);
            Assert.Empty(ScriptLines(result));
        }

        [Fact]
        public void Failed_when_the_script_has_no_run_method()
        {
            var result = RunScript(@"
using XrmRun;

public class Empty : IScript
{
}");

            Assert.Equal(RunStatus.Failed, result.Status);
            Assert.Equal("The script has no public void Run(Ctx ctx) method.", result.Message);
        }

        [Fact]
        public void Failed_when_no_class_implements_IScript()
        {
            var result = RunScript("public class Plain { }");

            Assert.Equal(RunStatus.Failed, result.Status);
            Assert.Equal("The script has no public class that implements IScript.", result.Message);
        }

        [Fact]
        public void The_log_callback_receives_each_line_as_it_is_written()
        {
            var seen = new System.Collections.Generic.List<string>();

            ScriptHost.Run(new RunRequest(SuccessScript, _repo) { Alias = "dev", Service = TestTarget.Service(), OnLog = seen.Add });

            Assert.Equal(new[] { "Hello Contoso", "second line" }, seen.Skip(1));
        }

        [Fact]
        public void A_run_writes_its_run_folder_under_the_repo_with_the_source_the_log_and_the_result()
        {
            var result = RunScript(SuccessScript, scriptPath: Path.Combine(_repo, "scripts", "migrations", "MigrateAccounts.cs"));

            Assert.Matches(@"^\d{8}-\d{6}-[0-9a-f]{4}$", result.RunId);
            Assert.Equal(Path.Combine(_repo, ".xrmrun", "runs", "MigrateAccounts", result.RunId), result.RunFolder);
            Assert.Equal(SuccessScript, File.ReadAllText(Path.Combine(result.RunFolder, "script.cs")));
            Assert.Equal("MigrateAccounts", (string)ReadJson(Path.Combine(result.RunFolder, "params.json"))["host"]["ScriptName"]);
            var header = "Run " + result.RunId + " → " + result.RunFolder;
            Assert.Equal(header, result.Log[0]);
            Assert.Equal(new[] { header, "Hello Contoso", "second line" }, File.ReadAllLines(Path.Combine(result.RunFolder, "log.txt")));

            var run = ReadJson(Path.Combine(result.RunFolder, "run.json"));
            Assert.Equal(
                new[] { "v", "runId", "script", "file", "env", "connection", "tag", "mode", "scenario", "status", "reason", "startedUtc", "durationMs", "dryRun", "steps", "lastCheckpoint", "cleanup", "checks", "writes", "externalSends", "blocked", "errors", "compileErrors", "includes", "files", "runFolder" },
                run.Properties().Select(p => p.Name));
            Assert.Equal(1, (int)run["v"]);
            Assert.Equal(result.RunId, (string)run["runId"]);
            Assert.Equal("MigrateAccounts", (string)run["script"]);
            Assert.Equal("scripts/migrations/MigrateAccounts.cs", (string)run["file"]);
            Assert.Equal("Success", (string)run["status"]);
            // runId is the start time in UTC: 20261130-105210-xxxx starts at 2026-11-30T10:52:10Z.
            var id = result.RunId;
            var expectedStart = id.Substring(0, 4) + "-" + id.Substring(4, 2) + "-" + id.Substring(6, 2) + "T" + id.Substring(9, 2) + ":" + id.Substring(11, 2) + ":" + id.Substring(13, 2) + "Z";
            Assert.Equal(expectedStart, (string)run["startedUtc"]);
            Assert.InRange((long)run["durationMs"], 0, 60000);
            Assert.Equal(JTokenType.Null, run["cleanup"].Type);
            Assert.Empty((JArray)run["errors"]);
            Assert.Empty((JArray)run["compileErrors"]);
            Assert.Empty((JArray)run["files"]);
            Assert.Equal(".xrmrun/runs/MigrateAccounts/" + result.RunId, (string)run["runFolder"]);
        }

        [Fact]
        public void Run_json_names_the_alias_the_connection_and_the_mode()
        {
            var result = ScriptHost.Run(new RunRequest(TestScripts.TargetingDev(SuccessScript), _repo) { Alias = "dev", ConnectionName = "Contoso Dev", Service = TestTarget.Service() });

            var run = ReadJson(Path.Combine(result.RunFolder, "run.json"));
            Assert.Equal("dev", (string)run["env"]);
            Assert.Equal("Contoso Dev", (string)run["connection"]);
            Assert.Equal("Manual", (string)run["mode"]);
        }

        // Spec 8.4: run.json tag is the tag the run enforced; an unconfirmed guess counts as Other, or Prod when Prod is the guess.
        [Theory]
        [InlineData(EnvironmentTag.UAT, true, "UAT")]
        [InlineData(EnvironmentTag.Dev, true, "Dev")]
        [InlineData(EnvironmentTag.Dev, false, "Other")]
        [InlineData(EnvironmentTag.Prod, false, "Prod")]
        public void Run_json_tag_is_the_tag_the_run_enforced(EnvironmentTag tag, bool confirmed, string expected)
        {
            var policy = LayerAPolicy.Defaults(tag);
            policy.TagConfirmed = confirmed;
            var result = ScriptHost.Run(new RunRequest(TestScripts.TargetingDev(SuccessScript), _repo) { Alias = "dev", ConnectionName = "Contoso Dev", Policy = policy, Service = TestTarget.Service() });

            var run = ReadJson(Path.Combine(result.RunFolder, "run.json"));
            Assert.Equal(expected, (string)run["tag"]);
            Assert.Equal(new[] { "env", "connection", "tag", "mode" }, run.Properties().Select(p => p.Name).SkipWhile(n => n != "env").Take(4));
        }

        [Fact]
        public void Run_json_connection_is_null_without_a_connection()
        {
            var result = ScriptHost.Run(new RunRequest(TestScripts.TargetingDev(SuccessScript), _repo) { Alias = "dev" });

            Assert.Equal(JTokenType.Null, ReadJson(Path.Combine(result.RunFolder, "run.json"))["connection"].Type);
        }

        [Fact]
        public void Latest_json_next_to_the_run_folders_is_a_copy_of_the_last_run_json()
        {
            var scriptPath = Path.Combine(_repo, "scripts", "Hello.cs");
            RunScript(SuccessScript, scriptPath: scriptPath);

            var last = RunScript("public class Plain { }", scriptPath: scriptPath);

            var latest = File.ReadAllText(Path.Combine(_repo, ".xrmrun", "runs", "Hello", "latest.json"));
            Assert.Equal(File.ReadAllText(Path.Combine(last.RunFolder, "run.json")), latest);
            Assert.Equal("Failed", (string)ReadJson(Path.Combine(_repo, ".xrmrun", "runs", "Hello", "latest.json"))["status"]);
        }

        // run.json errors (spec 8.4): {message, step, type, exception}. A script with only Run(Ctx) is step 1; XrmRun itself
        // ends a run outside any step (step null).
        static JObject SingleError(RunResult result, int? step)
        {
            var run = ReadJson(Path.Combine(result.RunFolder, "run.json"));
            Assert.Equal("Failed", (string)run["status"]);
            Assert.Empty((JArray)run["compileErrors"]);
            var error = (JObject)Assert.Single((JArray)run["errors"]);
            Assert.Equal(new[] { "message", "step", "type", "exception" }, error.Properties().Select(p => p.Name));
            Assert.Equal(step, (int?)error["step"]);
            return error;
        }

        [Fact]
        public void A_run_ended_by_ctx_fail_lists_a_Fail_error_with_no_exception()
        {
            var result = RunScript("using XrmRun;\npublic class Stop : IScript\n{\n    public void Run(Ctx ctx) { ctx.Fail(\"No child outbox after 120s\"); }\n}");

            var error = SingleError(result, 1);
            Assert.Equal("No child outbox after 120s", (string)error["message"]);
            Assert.Equal("Fail", (string)error["type"]);
            Assert.Equal(JTokenType.Null, error["exception"].Type);
        }

        [Fact]
        public void A_run_ended_by_an_exception_lists_an_Exception_error_with_the_exception_type()
        {
            var result = RunScript("using System;\nusing XrmRun;\npublic class Boom : IScript\n{\n    public void Run(Ctx ctx) { throw new InvalidOperationException(\"Contoso account not found\"); }\n}");

            var error = SingleError(result, 1);
            Assert.Equal("Contoso account not found", (string)error["message"]);
            Assert.Equal("Exception", (string)error["type"]);
            Assert.Equal("System.InvalidOperationException", (string)error["exception"]);
        }

        [Fact]
        public void A_run_ended_by_a_refused_request_lists_a_Dataverse_error()
        {
            var result = RunScript("using Microsoft.Xrm.Sdk;\nusing XrmRun;\npublic class UpdateWithoutId : IScript\n{\n    const bool DryRun = false; // @host\n    public void Run(Ctx ctx) { ctx.Service.Update(new Entity(\"account\")); }\n}");

            var error = SingleError(result, 1);
            Assert.Equal("Update requires the record id.", (string)error["message"]);
            Assert.Equal("Dataverse", (string)error["type"]);
            Assert.Equal("System.ServiceModel.FaultException<Microsoft.Xrm.Sdk.OrganizationServiceFault>", (string)error["exception"]);
        }

        [Fact]
        public void A_run_XrmRun_itself_ends_lists_a_Fail_error_with_the_reason()
        {
            var result = ScriptHost.Run(new RunRequest(SuccessScript, _repo) { Alias = "dev" });

            var error = SingleError(result, null);
            Assert.Equal("No connection to run against. Connect to an environment first.", (string)error["message"]);
            Assert.Equal("Fail", (string)error["type"]);
            Assert.Equal(JTokenType.Null, error["exception"].Type);
        }

        [Fact]
        public void A_CompileError_run_writes_its_folder_with_the_compile_errors()
        {
            const string broken = "using XrmRun;\npublic class Broken : IScript\n{\n    public void Run(Ctx ctx)\n    {\n        int sum = 0\n    }\n}";

            var result = RunScript(broken, scriptPath: Path.Combine(_repo, "Broken.cs"));

            Assert.Equal(TestScripts.TargetingDev(broken), File.ReadAllText(Path.Combine(result.RunFolder, "script.cs")));
            Assert.Equal(new[] { result.Log[0] }, File.ReadAllLines(Path.Combine(result.RunFolder, "log.txt")));
            var run = ReadJson(Path.Combine(result.RunFolder, "run.json"));
            Assert.Equal("CompileError", (string)run["status"]);
            Assert.Empty((JArray)run["errors"]);
            var error = (JObject)Assert.Single((JArray)run["compileErrors"]);
            Assert.Equal(new[] { "code", "line", "column", "message" }, error.Properties().Select(p => p.Name));
            Assert.Equal("CS1002", (string)error["code"]);
            Assert.Equal(6, (int)error["line"]);
            Assert.Equal(20, (int)error["column"]);
            Assert.Equal("; expected", (string)error["message"]);
        }

        [Fact]
        public void Log_txt_holds_each_line_as_soon_as_it_is_written_before_the_run_ends()
        {
            string runFolder = null;
            var seenInFile = new System.Collections.Generic.List<string[]>();

            var result = ScriptHost.Run(new RunRequest(SuccessScript, _repo)
            {
                Alias = "dev",
                Service = TestTarget.Service(),
                OnLog = line =>
                {
                    runFolder = runFolder ?? RunHeader.FolderOf(line);
                    using (var reader = new StreamReader(new FileStream(Path.Combine(runFolder, "log.txt"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite)))
                        seenInFile.Add(reader.ReadToEnd().Split(new[] { Environment.NewLine }, StringSplitOptions.RemoveEmptyEntries));
                    Assert.False(File.Exists(Path.Combine(runFolder, "run.json")), "the run has not ended yet");
                }
            });

            Assert.Equal(result.RunFolder, runFolder);
            Assert.Equal(new[] { 1, 2, 3 }, seenInFile.Select(lines => lines.Length));
            Assert.Equal("Hello Contoso", seenInFile[1].Last());
        }

        [Fact]
        public void An_unsaved_buffer_runs_as_Untitled_with_no_file()
        {
            var result = RunScript(SuccessScript);

            Assert.Equal(Path.Combine(_repo, ".xrmrun", "runs", "Untitled", result.RunId), result.RunFolder);
            var run = ReadJson(Path.Combine(result.RunFolder, "run.json"));
            Assert.Equal("Untitled", (string)run["script"]);
            Assert.Equal(JTokenType.Null, run["file"].Type);
            Assert.Equal(SuccessScript, File.ReadAllText(Path.Combine(result.RunFolder, "script.cs")));
        }

        [Fact]
        public void Failed_with_the_given_reason_when_the_caller_has_no_service_to_offer()
        {
            var result = ScriptHost.Run(new RunRequest(SuccessScript, _repo) { NoServiceReason = "Running against a real connection isn't available yet." });

            Assert.Equal(RunStatus.Failed, result.Status);
            Assert.Equal("Running against a real connection isn't available yet.", result.Message);
            Assert.True(File.Exists(Path.Combine(result.RunFolder, "run.json")));
        }

        [Fact]
        public void An_unexpected_error_outside_the_script_still_ends_the_run_with_run_json()
        {
            var result = ScriptHost.Run(new RunRequest(SuccessScript, _repo)
            {
                Service = TestTarget.Service(),
                OnLog = line => throw new IOException("Contoso log pane closed")
            });

            Assert.Equal(RunStatus.Failed, result.Status);
            Assert.Equal("XrmRun hit an unexpected error. IOException: Contoso log pane closed", result.Message);
            var error = SingleError(result, null);
            Assert.Equal("XrmRun hit an unexpected error. IOException: Contoso log pane closed", (string)error["message"]);
            Assert.Equal("Exception", (string)error["type"]);
            Assert.Equal("System.IO.IOException", (string)error["exception"]);
        }

        [Fact]
        public void A_relative_repo_root_is_refused_so_no_run_lands_in_the_working_folder()
        {
            Assert.Throws<ArgumentException>(() => new RunRequest(SuccessScript, @".\repo"));
        }
    }
}
