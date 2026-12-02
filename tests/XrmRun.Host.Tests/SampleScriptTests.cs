using System;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using Newtonsoft.Json.Linq;
using XrmRun.Core;
using XrmRun.Host.Fake;
using Xunit;

namespace XrmRun.Host.Tests
{
    // Spec 4.5, 13.3, 17: the samples under samples/scripts validate and run as shipped (DryRun) on the fake, and the two that
    // write also run with DryRun off, as an agent would after the dry run. They compile into this project too, so a change to the
    // script contract breaks the build. The tests seed made-up Contoso records or use the fake's sample users, so they run against
    // the fake only: a real environment holds other data.
    public class SampleScriptTests : IDisposable
    {
        readonly string _repo = Path.Combine(Path.GetTempPath(), "XrmRunTests", Guid.NewGuid().ToString("N"));

        public SampleScriptTests() => Directory.CreateDirectory(_repo);

        public void Dispose() => Directory.Delete(_repo, true);

        // The samples' scripts folder, copied to the output: their @include lines (spec 4.2) find helpers/ there.
        static readonly string Samples = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Samples");

        static string Sample(string name) => File.ReadAllText(Path.Combine(Samples, name + ".cs"));

        static LayerAPolicy ConfirmedDev()
        {
            var policy = LayerAPolicy.Defaults(EnvironmentTag.Dev);
            policy.TagConfirmed = true;
            return policy;
        }

        RunRequest Request(IOrganizationService service, string source, string scenario = null) =>
            new RunRequest(source, _repo) { Alias = "dev", ConnectionName = "Contoso Dev", Service = service, Policy = ConfirmedDev(), ScriptsRoot = Samples, Scenario = scenario };

        RunResult Run(IOrganizationService service, string source) => ScriptHost.Run(Request(service, source));

        static JObject RunJson(RunResult result) => JObject.Parse(File.ReadAllText(Path.Combine(result.RunFolder, "run.json")));

        static string Rewrite(string source, string name, object value) => ScriptHost.RewriteConst(source, name, value).Source;

        string[] CsvLines(string path) => File.ReadAllText(Path.Combine(_repo, path), Encoding.UTF8).TrimEnd('\r', '\n').Split(new[] { "\r\n" }, StringSplitOptions.None);

        static string[] Steps(JObject runJson) => runJson["steps"].Select(s => (int)s["n"] + " " + (string)s["status"]).ToArray();

        [Theory]
        [InlineData("MigrateAccounts", 5, 2)]
        [InlineData("OutboxSharePointTest", 8, 2)]
        [InlineData("CheckSalesRoles", 5, 2)]
        [InlineData("AccountNumberPluginTest", 6, 2)]
        public void Each_sample_is_Valid_for_a_bridge_validate_on_dev(string name, int consts, int steps)
        {
            var result = ScriptHost.Validate(new ValidateRequest(Sample(name), RunMode.Bridge)
            {
                Alias = "dev", ConnectionName = "Contoso Dev", Policy = ConfirmedDev(), RepoRoot = _repo, ScriptsRoot = Samples, ScriptPath = Path.Combine(_repo, "scripts", name + ".cs")
            });

            Assert.True(result.Status == ValidateStatus.Valid, string.Join(" | ", result.Log));
            Assert.Equal(name, result.ScriptName);
            Assert.Equal((consts, steps), (result.ConstCount, result.Steps.Count));
        }

        // MigrateAccounts: three active accounts with a legacy number and no account number, one already migrated, one inactive.
        static InMemoryOrganizationService LegacyAccounts()
        {
            var fake = new InMemoryOrganizationService();
            void Account(string id, string name, string legacy, string number = null, int state = 0) =>
                fake.Create(new Entity("account", new Guid(id))
                {
                    ["name"] = name, ["contoso_legacynumber"] = legacy, ["accountnumber"] = number, ["statecode"] = new OptionSetValue(state)
                });
            Account("6f1c2b9e-3a4d-4e5f-8a7b-0c1d2e3f5a01", "Contoso Pharma", "L-003");
            Account("6f1c2b9e-3a4d-4e5f-8a7b-0c1d2e3f5a02", "Contoso Bikes", "L-001");
            Account("6f1c2b9e-3a4d-4e5f-8a7b-0c1d2e3f5a03", "Contoso Foods", "L-002");
            Account("6f1c2b9e-3a4d-4e5f-8a7b-0c1d2e3f5a04", "Contoso Cars", "L-004", number: "CTS-L-004");
            Account("6f1c2b9e-3a4d-4e5f-8a7b-0c1d2e3f5a05", "Contoso Old", "L-005", state: 1);
            return fake;
        }

        [Fact]
        public void MigrateAccounts_dry_run_reads_the_accounts_writes_the_plan_and_simulates_one_update_each()
        {
            var service = new RecordingOrganizationService(LegacyAccounts());

            var result = Run(service, Sample("MigrateAccounts"));

            Assert.True(result.Status == RunStatus.Success, result.Summary());
            Assert.All(service.Requests, r => Assert.IsType<RetrieveMultipleRequest>(r));
            Assert.Equal(new[] { "Update", "Update", "Update" }, result.Writes.Select(w => w.Message));
            Assert.All(result.Writes, w => Assert.True(w.Simulated));
            var json = RunJson(result);
            Assert.True((bool)json["dryRun"]);
            Assert.Equal(new[] { "1 Success", "2 Success" }, Steps(json));
            Assert.Equal(JToken.Parse("{\"real\":0,\"simulated\":3}"), json["writes"]);
            Assert.Equal("Batch 1/1", (string)json["lastCheckpoint"]);
            Assert.Equal(JToken.Parse("[{\"path\":\"out/migrate-accounts.csv\",\"separator\":\",\"}]"), json["files"]);
            Assert.Equal(new[]
            {
                "id,name,legacyNumber,accountNumber",
                "6f1c2b9e-3a4d-4e5f-8a7b-0c1d2e3f5a02,Contoso Bikes,L-001,CTS-L-001",
                "6f1c2b9e-3a4d-4e5f-8a7b-0c1d2e3f5a03,Contoso Foods,L-002,CTS-L-002",
                "6f1c2b9e-3a4d-4e5f-8a7b-0c1d2e3f5a01,Contoso Pharma,L-003,CTS-L-003"
            }, CsvLines("out/migrate-accounts.csv"));
            Assert.Contains("3 account updates simulated (DryRun)", result.Log);
        }

        [Fact]
        public void MigrateAccounts_with_DryRun_off_writes_the_account_numbers_in_batches()
        {
            var fake = LegacyAccounts();
            var source = Rewrite(Rewrite(Sample("MigrateAccounts"), "DryRun", false), "BatchSize", 2);

            var result = Run(new RecordingOrganizationService(fake), source);

            Assert.True(result.Status == RunStatus.Success, result.Summary());
            Assert.Equal(JToken.Parse("{\"real\":3,\"simulated\":0}"), RunJson(result)["writes"]);
            Assert.Equal("Batch 2/2", result.LastCheckpoint);
            Assert.Contains(result.Log, l => l.Contains("Batch 1/2"));
            var numbers = fake.RetrieveMultiple(new QueryExpression("account") { ColumnSet = new ColumnSet("name", "accountnumber") }).Entities
                .OrderBy(a => a.GetAttributeValue<string>("name")).Select(a => a.GetAttributeValue<string>("name") + " " + a.GetAttributeValue<string>("accountnumber"));
            Assert.Equal(new[] { "Contoso Bikes CTS-L-001", "Contoso Cars CTS-L-004", "Contoso Foods CTS-L-002", "Contoso Old ", "Contoso Pharma CTS-L-003" }, numbers);
        }

        [Fact]
        public void OutboxSharePointTest_dry_run_simulates_the_outbox_waits_for_nothing_and_cleans_up()
        {
            var service = new RecordingOrganizationService(new FlowStandIn(new InMemoryOrganizationService()));

            var result = Run(service, Sample("OutboxSharePointTest"));

            Assert.True(result.Status == RunStatus.Success, result.Summary());
            Assert.Empty(service.Requests);
            var write = Assert.Single(result.Writes);
            Assert.Equal(("Create", "new_outbox", true), (write.Message, write.TargetTable, write.Simulated));
            var json = RunJson(result);
            Assert.Equal(new[] { "1 Success", "2 Success" }, Steps(json));
            Assert.Equal(JToken.Parse("{\"mode\":\"Always\",\"status\":\"Success\"}"), json["cleanup"]);
            Assert.Empty((JArray)json["files"]);
            Assert.Contains("DryRun: the outbox was not created, so no flow runs and there is no child to wait for.", result.Log);
            // Its helper file (spec 4.2) is copied into the run folder and listed with the sha256 of its bytes.
            var helper = File.ReadAllBytes(Path.Combine(Samples, "helpers", "OutboxFinders.cs"));
            string sha;
            using (var sha256 = System.Security.Cryptography.SHA256.Create()) sha = string.Concat(sha256.ComputeHash(helper).Select(b => b.ToString("x2")));
            Assert.Equal(JToken.Parse("[{\"path\":\"helpers/OutboxFinders.cs\",\"sha256\":\"" + sha + "\"}]"), json["includes"]);
            Assert.Equal(helper, File.ReadAllBytes(Path.Combine(result.RunFolder, "included", "helpers", "OutboxFinders.cs")));
        }

        [Fact]
        public void OutboxSharePointTest_with_DryRun_off_finds_the_child_saves_its_response_and_deletes_both_records()
        {
            var fake = new InMemoryOrganizationService();
            var service = new RecordingOrganizationService(new FlowStandIn(fake));

            var result = Run(service, Rewrite(Sample("OutboxSharePointTest"), "DryRun", false));

            Assert.True(result.Status == RunStatus.Success, result.Summary());
            Assert.Equal(new[] { "Create", "RetrieveMultiple", "Delete", "Delete" }, service.Requests.Select(r => r.RequestName));
            Assert.Empty(fake.RetrieveMultiple(new QueryExpression("new_outbox")).Entities);
            var json = RunJson(result);
            Assert.Equal(JToken.Parse("{\"mode\":\"Always\",\"status\":\"Success\"}"), json["cleanup"]);
            Assert.Equal(JToken.Parse("{\"real\":3,\"simulated\":0}"), json["writes"]);
            Assert.Equal("out/outbox-response.json", (string)json["files"].Single()["path"]);
            var response = JObject.Parse(File.ReadAllText(Path.Combine(_repo, "out", "outbox-response.json")));
            Assert.Equal("{\"status\":\"created\"}", (string)response["attributes"]["new_response"]);
            Assert.Contains("Delete the SharePoint folder contoso-folder-01 by hand: XrmRun can't undo it.", result.Log);
        }

        [Fact]
        public void CheckSalesRoles_lists_roles_and_access_without_writing_anything()
        {
            var service = new RecordingOrganizationService(new InMemoryOrganizationService().AddSampleUsers());

            var result = Run(service, Sample("CheckSalesRoles"));

            Assert.True(result.Status == RunStatus.Success, result.Summary());
            Assert.Empty(result.Writes);
            Assert.All(service.Requests, r => Assert.IsType<RetrieveMultipleRequest>(r));
            var json = RunJson(result);
            Assert.Equal(new[] { "1 Success", "2 Success" }, Steps(json));
            Assert.Equal(JToken.Parse("{\"real\":0,\"simulated\":0}"), json["writes"]);
            Assert.Contains("rep.test@contoso.com: Salesperson", result.Log);
            Assert.Contains("manager.test@contoso.com: Sales Manager, Salesperson", result.Log);
            Assert.Equal(new[]
            {
                "user,roles,account,contact,opportunity",
                "rep.test@contoso.com,Salesperson,Allowed,Allowed,Denied (prvReadOpportunity)",
                "manager.test@contoso.com,\"Sales Manager, Salesperson\",Allowed,Allowed,Denied (prvReadOpportunity)"
            }, CsvLines("out/sales-roles.csv"));
        }

        [Fact]
        public void CheckSalesRoles_fails_naming_a_user_without_the_expected_role()
        {
            var source = Rewrite(Sample("CheckSalesRoles"), "Users", "rep.test@contoso.com;support.test@contoso.com");

            var result = Run(new RecordingOrganizationService(new InMemoryOrganizationService().AddSampleUsers()), source);

            Assert.Equal(RunStatus.Failed, result.Status);
            Assert.Equal("Missing the Salesperson role: support.test@contoso.com", result.Message);
            Assert.Contains("support.test@contoso.com,Customer Service Representative,Allowed,Allowed,Denied (prvReadOpportunity)", CsvLines("out/sales-roles.csv"));
        }

        // AccountNumberPluginTest (spec 4.2, 4.6, 5), the sample that uses an included file, scenarios and checks: in DryRun it passes
        // with the file's values and in every scenario, one check each, each scenario with its own run folder and state file.
        [Fact]
        public void AccountNumberPluginTest_dry_run_passes_with_the_file_values_and_in_every_scenario()
        {
            var service = new RecordingOrganizationService(new InMemoryOrganizationService());
            var source = Sample("AccountNumberPluginTest");

            var fileValues = ScriptHost.Run(Request(service, source));
            var series = ScriptHost.RunSeries(Request(service, source));

            Assert.True(fileValues.Status == RunStatus.Success, fileValues.Summary());
            Assert.True(series.Status == RunStatus.Success, series.Summary);
            Assert.Equal(new[] { "US Success", "APAC Success" }, series.Runs.Select(r => r.Scenario + " " + r.Result.Status));
            Assert.Empty(service.Requests);
            foreach (var result in new[] { fileValues }.Concat(series.Runs.Select(r => r.Result)))
            {
                var json = RunJson(result);
                Assert.Equal(new[] { "1 Success", "2 Success" }, Steps(json));
                Assert.Equal(JToken.Parse("[{\"step\":1,\"message\":\"the account got an id\",\"ok\":true}]"), json["checks"]);
                Assert.Equal("helpers/AccountNumbers.cs", (string)json["includes"].Single()["path"]);
                Assert.Equal(JToken.Parse("{\"mode\":\"Always\",\"status\":\"Success\"}"), json["cleanup"]);
                Assert.Contains("DryRun: the account was not created, so the plugin did not run and there is no number to check.", result.Log);
            }
            Assert.Equal(JTokenType.Null, RunJson(fileValues)["scenario"].Type);
            var apac = series.Runs[1].Result;
            Assert.Equal("APAC", (string)RunJson(apac)["scenario"]);
            Assert.EndsWith("-APAC", apac.RunFolder);
            Assert.Contains("Scenario: APAC · Region=APAC, Digits=7", apac.Log);
            var scriptFolder = Path.Combine(_repo, ".xrmrun", "runs", "AccountNumberPluginTest");
            Assert.All(new[] { "state@dev.json", "state.US@dev.json", "state.APAC@dev.json" }, f => Assert.True(File.Exists(Path.Combine(scriptFolder, f)), f));
        }

        // With DryRun off, a stand-in for the numbering plugin that always writes six digits: the file's values (EU) and US pass,
        // APAC expects seven digits, so one of its checks fails, its step 2 ends Failed and the series ends Failed. Every cleanup
        // deletes its account.
        [Fact]
        public void AccountNumberPluginTest_with_DryRun_off_fails_the_scenario_whose_number_the_plugin_gets_wrong()
        {
            var fake = new InMemoryOrganizationService();
            var service = new RecordingOrganizationService(new NumberingPluginStandIn(fake));
            var source = Rewrite(Sample("AccountNumberPluginTest"), "DryRun", false);

            var fileValues = ScriptHost.Run(Request(service, source));
            var series = ScriptHost.RunSeries(Request(service, source));

            Assert.True(fileValues.Status == RunStatus.Success, fileValues.Summary());
            Assert.Contains("Account number: EU-000001", fileValues.Log);
            Assert.Equal(RunStatus.Failed, series.Status);
            Assert.Equal(new[] { "US Success", "APAC Failed" }, series.Runs.Select(r => r.Scenario + " " + r.Result.Status));
            var apac = RunJson(series.Runs[1].Result);
            Assert.Equal(new[] { "1 Success", "2 Failed" }, Steps(apac));
            Assert.Equal(new[] { "1 True", "2 True", "2 False" }, apac["checks"].Select(c => (int)c["step"] + " " + (bool)c["ok"]));
            Assert.Equal("1 of 2 checks failed: the number has 7 digits after AP-", (string)apac["errors"].Single()["message"]);
            Assert.Equal(JToken.Parse("{\"mode\":\"Always\",\"status\":\"Success\"}"), apac["cleanup"]);
            Assert.Equal("1 of 2 checks failed: the number has 7 digits after AP-", (string)JObject.Parse(series.ToJson())["scenarios"][1]["reason"]);
            Assert.Empty(fake.RetrieveMultiple(new QueryExpression("account")).Entities);
        }

        // Hands each create to the fake through OnCreate, which may change the record first or add records after it, as a plugin or a
        // flow on the server would; everything else goes straight to the fake.
        abstract class CreateStandIn : IOrganizationService
        {
            protected readonly IOrganizationService Inner;
            protected CreateStandIn(IOrganizationService inner) => Inner = inner;

            protected abstract Guid OnCreate(Entity entity);

            public Guid Create(Entity entity) => OnCreate(entity);

            public OrganizationResponse Execute(OrganizationRequest request)
            {
                if (!(request is CreateRequest create)) return Inner.Execute(request);
                var response = new CreateResponse();
                response.Results["id"] = Create(create.Target);
                return response;
            }

            public Entity Retrieve(string entityName, Guid id, ColumnSet columnSet) => Inner.Retrieve(entityName, id, columnSet);
            public void Update(Entity entity) => Inner.Update(entity);
            public void Delete(string entityName, Guid id) => Inner.Delete(entityName, id);
            public void Associate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) => Inner.Associate(entityName, entityId, relationship, relatedEntities);
            public void Disassociate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) => Inner.Disassociate(entityName, entityId, relationship, relatedEntities);
            public EntityCollection RetrieveMultiple(QueryBase query) => Inner.RetrieveMultiple(query);
        }

        // Stands in for the numbering plugin AccountNumberPluginTest checks: each account created gets the prefix of its
        // contoso_region and the next number on six digits, whatever the region.
        sealed class NumberingPluginStandIn : CreateStandIn
        {
            int _next;
            public NumberingPluginStandIn(IOrganizationService inner) : base(inner) { }

            protected override Guid OnCreate(Entity entity)
            {
                if (entity.LogicalName == "account")
                    entity["accountnumber"] = AccountNumbers.PrefixOf(entity.GetAttributeValue<string>("contoso_region")) + (++_next).ToString("D6");
                return Inner.Create(entity);
            }
        }

        // Stands in for the flow OutboxSharePointTest waits on: each new_outbox record created without a parent gets a child holding
        // the flow's response, as the flow would write it once the SharePoint folder exists.
        sealed class FlowStandIn : CreateStandIn
        {
            public FlowStandIn(IOrganizationService inner) : base(inner) { }

            protected override Guid OnCreate(Entity entity)
            {
                var id = Inner.Create(entity);
                if (entity.LogicalName == "new_outbox" && !entity.Contains("new_parentoutboxid"))
                    Inner.Create(new Entity("new_outbox")
                    {
                        ["new_parentoutboxid"] = new EntityReference("new_outbox", id), ["new_folderid"] = "contoso-folder-01", ["new_response"] = "{\"status\":\"created\"}"
                    });
                return id;
            }
        }
    }
}
