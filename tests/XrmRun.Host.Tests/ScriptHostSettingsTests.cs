using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using XrmRun.Core;
using XrmRun.Host.Fake;
using Xunit;

namespace XrmRun.Host.Tests
{
    // The user's settings a run follows (Settings window): message overrides change the category Layer A judges (spec 7.2), and
    // ctx.Csv writes the chosen separator, which run.json files records per CSV (spec 5, 8.4). Through ScriptHost.Run. The requests a
    // test lets through are ones Dataverse refuses (a record that does not exist, a message it does not know).
    public class ScriptHostSettingsTests : IDisposable
    {
        readonly string _repo = Path.Combine(Path.GetTempPath(), "XrmRunTests", Guid.NewGuid().ToString("N"));

        public ScriptHostSettingsTests() => Directory.CreateDirectory(_repo);

        public void Dispose() => Directory.Delete(_repo, true);

        const string Missing = "3f2a0000-0000-0000-0000-000000000001";

        // Sends the request; Dataverse's refusal is logged, so a request that went out ends Success.
        static string Send(string request) =>
            "try { ctx.Service.Execute(" + request + "); } catch (Exception e) when (e.GetType().Name.StartsWith(\"FaultException\")) { ctx.Log(\"refused by Dataverse\"); }";

        const string DeleteMissing = "new DeleteRequest { Target = new EntityReference(\"account\", new Guid(\"" + Missing + "\")) }";

        static string Script(string body, bool dryRun) =>
            "using System;\nusing System.Collections.Generic;\nusing Microsoft.Xrm.Sdk;\nusing Microsoft.Xrm.Sdk.Messages;\nusing XrmRun;\n"
            + "public class S : IScript\n{\n    " + TestScripts.TargetDev + "\n    const bool DryRun = " + (dryRun ? "true" : "false") + "; // @host\n"
            + "    public void Run(Ctx ctx)\n    {\n        " + body + "\n    }\n}";

        // A confirmed UAT connection: Data write allowed for manual runs, Unknown denied.
        static LayerAPolicy Uat()
        {
            var policy = LayerAPolicy.Defaults(EnvironmentTag.UAT);
            policy.TagConfirmed = true;
            return policy;
        }

        static MessageOverrides Overrides(string message, Category category) =>
            new MessageOverrides(new[] { new MessageOverride { Message = message, Category = category } });

        RunResult Run(string source, RecordingOrganizationService service, MessageOverrides overrides = null, char? csvSeparator = null)
        {
            var request = new RunRequest(source, _repo) { Alias = "dev", Service = service, ConnectionName = "Contoso UAT", Policy = Uat() };
            if (overrides != null) request.MessageOverrides = overrides;
            if (csvSeparator != null) request.CsvSeparator = csvSeparator.Value;
            var run = Task.Run(() => ScriptHost.Run(request));
            Assert.True(run.Wait(TimeSpan.FromSeconds(30)), "The run did not end within 30 s.");
            Assert.Empty(run.Result.CompileErrors);
            return run.Result;
        }

        static JObject RunJson(RunResult result) => JObject.Parse(File.ReadAllText(Path.Combine(result.RunFolder, "run.json")));

        [Fact]
        public void A_data_write_the_user_reclassified_as_Unknown_is_Blocked_before_it_is_sent()
        {
            var service = TestTarget.Service();

            var result = Run(Script(Send(DeleteMissing), dryRun: false), service, Overrides("Delete", Category.Unknown));

            Assert.Equal(RunStatus.Blocked, result.Status);
            Assert.Empty(service.Requests);
            Assert.Equal("Unknown = Deny for manual runs: Delete account " + Missing + ".", result.Message);
            Assert.Contains("Request: Delete account " + Missing + "  (category Unknown, from Settings › SDK messages)", result.Log);
            Assert.Equal("Unknown", (string)RunJson(result)["blocked"]["category"]);
        }

        [Fact]
        public void Without_the_override_the_same_data_write_is_sent()
        {
            var service = TestTarget.Service();

            var result = Run(Script(Send(DeleteMissing), dryRun: false), service);

            Assert.Equal(RunStatus.Success, result.Status);
            Assert.Equal(new[] { "Delete" }, service.Requests.Select(r => r.RequestName));
        }

        [Fact]
        public void A_message_the_tool_does_not_list_runs_once_the_user_classifies_it_Read_even_in_DryRun()
        {
            var body = Send("new OrganizationRequest(\"contoso_GetForecast\")");
            var blocked = TestTarget.Service();
            Assert.Equal(RunStatus.Blocked, Run(Script(body, dryRun: true), blocked).Status);
            Assert.Empty(blocked.Requests);

            var service = TestTarget.Service();
            var result = Run(Script(body, dryRun: true), service, Overrides("contoso_GetForecast", Category.Read));

            Assert.Equal(RunStatus.Success, result.Status);
            Assert.Equal(new[] { "contoso_GetForecast" }, service.Requests.Select(r => r.RequestName));
        }

        [Fact]
        public void A_batch_is_judged_by_the_overridden_categories_of_its_requests()
        {
            var service = TestTarget.Service();
            var batch = "new ExecuteMultipleRequest { Settings = new ExecuteMultipleSettings { ContinueOnError = false, ReturnResponses = true }, Requests = new OrganizationRequestCollection { "
                + DeleteMissing + " } }";

            var result = Run(Script(Send(batch), dryRun: false), service, Overrides("Delete", Category.Unknown));

            Assert.Equal(RunStatus.Blocked, result.Status);
            Assert.Empty(service.Requests);
            Assert.Contains("Request: Delete account " + Missing + " inside ExecuteMultiple  (category Unknown, from Settings › SDK messages)", result.Log);
            Assert.Contains(result.Log, l => l.StartsWith("Unblock: ") && l.EndsWith(", or Settings › SDK messages › Delete"));
        }

        [Fact]
        public void An_ExecuteAsync_blocked_by_the_override_of_its_background_request_names_the_setting()
        {
            var service = TestTarget.Service();

            var result = Run(Script(Send("new ExecuteAsyncRequest { Request = " + DeleteMissing + " }"), dryRun: false), service, Overrides("Delete", Category.Unknown));

            Assert.Equal(RunStatus.Blocked, result.Status);
            Assert.Empty(service.Requests);
            Assert.Contains("Request: Delete account " + Missing + " inside ExecuteAsync  (category Unknown, from Settings › SDK messages)", result.Log);
        }

        [Fact]
        public void The_sdkmessage_table_is_read_for_the_settings_window_and_only_unknown_names_are_shown_as_found()
        {
            var service = new InMemoryOrganizationService().AddSampleSdkMessages().AddSampleCustomApis();

            var names = ScriptHost.ReadSdkMessages(service);
            var list = new SdkMessageList(null, names, new CustomApiCache(service).Get().Contains);

            Assert.Equal(new[] { "contoso_RecalculateScore", "Create", "RetrieveContosoInsights", "SendEmail", "SyncContosoFeatures" }, names.OrderBy(n => n, StringComparer.OrdinalIgnoreCase));
            Assert.Equal(new[] { "RetrieveContosoInsights", "SyncContosoFeatures" }, list.All.Where(r => r.FoundInEnvironment).Select(r => r.Message));
        }

        static readonly byte[] Bom = { 0xEF, 0xBB, 0xBF };

        string CsvText(string path)
        {
            var bytes = File.ReadAllBytes(Path.Combine(_repo, path));
            Assert.Equal(Bom, bytes.Take(3));
            return new UTF8Encoding(false).GetString(bytes, 3, bytes.Length - 3);
        }

        const string WriteCsvAndJson = "ctx.Csv(\"out/people.csv\", new List<object> { new { Name = \"Ana; Bo\", City = \"Lyon, FR\", Score = 1.5m } }); ctx.Json(\"out/people.json\", new { n = 1 });";

        [Fact]
        public void Csv_uses_the_separator_of_the_settings_and_quotes_fields_that_hold_it()
        {
            var result = Run(Script(WriteCsvAndJson, dryRun: true), TestTarget.Service(), csvSeparator: ';');

            Assert.Equal(RunStatus.Success, result.Status);
            Assert.Equal("Name;City;Score\r\n\"Ana; Bo\";Lyon, FR;1.5\r\n", CsvText(@"out\people.csv"));
        }

        [Fact]
        public void Run_json_records_the_separator_of_each_csv_and_none_for_other_files()
        {
            var result = Run(Script(WriteCsvAndJson, dryRun: true), TestTarget.Service(), csvSeparator: '\t');

            Assert.Equal("Name\tCity\tScore\r\nAna; Bo\tLyon, FR\t1.5\r\n", CsvText(@"out\people.csv"));
            Assert.Equal(JToken.Parse("[{ \"path\": \"out/people.csv\", \"separator\": \"\\t\" }, { \"path\": \"out/people.json\", \"separator\": null }]"), RunJson(result)["files"]);
            Assert.Equal(new[] { "out/people.csv \t", "out/people.json " }, result.Files.Select(f => f.Path + " " + f.Separator));
        }

        [Fact]
        public void Without_a_separator_from_the_settings_csv_uses_a_comma()
        {
            Run(Script(WriteCsvAndJson, dryRun: true), TestTarget.Service());

            Assert.Equal("Name,City,Score\r\nAna; Bo,\"Lyon, FR\",1.5\r\n", CsvText(@"out\people.csv"));
        }
    }
}
