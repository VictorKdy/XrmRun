using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Xrm.Sdk;
using Newtonsoft.Json.Linq;
using XrmRun.Core;
using XrmRun.Host.Fake;
using Xunit;

namespace XrmRun.Host.Tests
{
    // Spec 7.2, 7.3, 7.5: a message found in the connection's customapi table is classified CustomAPI (from the Custom API cache,
    // refreshable); its per-API override (Inherit / Allow / Deny) wins over the grid's Custom API cell. A message neither in the
    // SDK table nor in the cache stays Unknown. Through ScriptHost.Run. Each test creates the customapi rows it needs and deletes
    // them again; a Custom API without a plugin does nothing when it runs, so sending one changes no data.
    public class ScriptHostCustomApiTests : IDisposable
    {
        readonly string _repo = Path.Combine(Path.GetTempPath(), "XrmRunTests", Guid.NewGuid().ToString("N"));
        readonly RecordingOrganizationService _service = TestTarget.Service();
        readonly List<Guid> _created = new List<Guid>();

        public ScriptHostCustomApiTests() => Directory.CreateDirectory(_repo);

        public void Dispose()
        {
            foreach (var id in _created) _service.Delete("customapi", id);
            Directory.Delete(_repo, true);
        }

        const string Api = "contoso_RecalculateScore";

        // A customapi row as Dataverse needs it (spec 7.2): unbound, an action, any processing step.
        void AddApi(string uniqueName) => _created.Add(_service.Create(new Entity("customapi")
        {
            ["uniquename"] = uniqueName, ["name"] = uniqueName, ["displayname"] = uniqueName, ["isfunction"] = false,
            ["bindingtype"] = new OptionSetValue(0), ["allowedcustomprocessingsteptype"] = new OptionSetValue(0)
        }));

        static string Script(string body, bool dryRun) =>
            "using System;\nusing Microsoft.Xrm.Sdk;\nusing XrmRun;\npublic class S : IScript\n{\n    " + TestScripts.TargetDev + "\n"
            + "    const bool DryRun = " + (dryRun ? "true" : "false") + "; // @host\n"
            + "    [Step(1, \"Act\")] public void Act(Ctx ctx) { " + body + " ctx.Log(\"sent\"); }\n}";

        static string Call(string message) => "ctx.Service.Execute(new OrganizationRequest(\"" + message + "\"));";

        // A confirmed Dev connection (Manual: all Allow) with the Manual cell of Custom API and Unknown set.
        static LayerAPolicy Dev(GridValue customApi = GridValue.Allow, GridValue unknown = GridValue.Deny)
        {
            var policy = LayerAPolicy.Defaults(EnvironmentTag.Dev).ConfirmedAs(EnvironmentTag.Dev);
            policy.Set(Category.CustomAPI, RunMode.Manual, customApi);
            policy.Set(Category.Unknown, RunMode.Manual, unknown);
            return policy;
        }

        RunResult Run(string source, LayerAPolicy policy, CustomApiCache cache)
        {
            var request = new RunRequest(source, _repo) { Alias = "dev", Service = _service, ConnectionName = "Contoso Dev", Policy = policy, CustomApis = cache };
            var run = Task.Run(() => ScriptHost.Run(request));
            Assert.True(run.Wait(TimeSpan.FromSeconds(30)), "The run did not end within 30 s.");
            Assert.Empty(run.Result.CompileErrors);
            return run.Result;
        }

        bool Sent(string message) => _service.Requests.Any(r => r.RequestName == message);

        static JObject RunJson(RunResult result) => JObject.Parse(File.ReadAllText(Path.Combine(result.RunFolder, "run.json")));

        [Fact]
        public void A_message_in_the_Custom_API_cache_follows_the_Custom_API_cell()
        {
            AddApi(Api);

            var result = Run(Script(Call(Api), dryRun: false), Dev(customApi: GridValue.Deny, unknown: GridValue.Allow), new CustomApiCache(_service));

            Assert.Equal(RunStatus.Blocked, result.Status);
            Assert.False(Sent(Api));
            Assert.Equal("CustomAPI", (string)RunJson(result)["blocked"]["category"]);
            Assert.Contains("Request: " + Api + "  (category CustomAPI)", result.Log);
        }

        [Fact]
        public void An_allowed_Custom_API_is_sent_and_listed_as_a_CustomAPI_write()
        {
            AddApi(Api);

            var result = Run(Script(Call(Api), dryRun: false), Dev(), new CustomApiCache(_service));

            Assert.Equal(RunStatus.Success, result.Status);
            Assert.True(Sent(Api));
            var write = Assert.Single(JArray.Parse(File.ReadAllText(Path.Combine(result.RunFolder, "writes.json"))));
            Assert.Equal("CustomAPI", (string)write["category"]);
            Assert.False((bool)write["simulated"]);
        }

        [Fact]
        public void A_message_not_in_the_cache_stays_Unknown()
        {
            AddApi(Api);

            var result = Run(Script(Call("contoso_NotACustomApi"), dryRun: false), Dev(), new CustomApiCache(_service));

            Assert.Equal(RunStatus.Blocked, result.Status);
            Assert.Equal("Unknown", (string)RunJson(result)["blocked"]["category"]);
        }

        [Fact]
        public void Without_a_cache_every_message_the_SDK_does_not_list_is_Unknown()
        {
            AddApi(Api);

            var result = Run(Script(Call(Api), dryRun: false), Dev(), null);

            Assert.Equal(RunStatus.Blocked, result.Status);
            Assert.Equal("Unknown", (string)RunJson(result)["blocked"]["category"]);
            Assert.False(Sent(Api));
        }

        [Fact]
        public void The_cache_is_read_once_and_a_refresh_picks_up_a_new_Custom_API()
        {
            AddApi(Api);
            var cache = new CustomApiCache(_service);
            Assert.Equal(RunStatus.Success, Run(Script(Call(Api), dryRun: false), Dev(), cache).Status);
            AddApi("contoso_ArchiveOldCases");

            var stale = Run(Script(Call("contoso_ArchiveOldCases"), dryRun: false), Dev(), cache);
            cache.Refresh();
            var refreshed = Run(Script(Call("contoso_ArchiveOldCases"), dryRun: false), Dev(), cache);

            Assert.Equal(RunStatus.Blocked, stale.Status);
            Assert.Equal("Unknown", stale.Blocked.Category?.ToString());
            Assert.Equal(RunStatus.Success, refreshed.Status);
            Assert.True(Sent("contoso_ArchiveOldCases"));
            Assert.Equal(2, _service.Requests.Count(r => r.RequestName == "RetrieveMultiple"));
        }

        [Fact]
        public void A_Custom_API_in_DryRun_is_simulated_not_sent()
        {
            AddApi(Api);

            var result = Run(Script(Call(Api), dryRun: true), Dev(), new CustomApiCache(_service));

            Assert.Equal(RunStatus.Success, result.Status);
            Assert.False(Sent(Api));
            Assert.Contains("[dry-run] " + Api + " (CustomAPI)", result.Log);
        }

        [Theory]
        [InlineData(ApiOverride.Inherit, GridValue.Allow, true)]
        [InlineData(ApiOverride.Inherit, GridValue.DryRunOnly, false)]
        [InlineData(ApiOverride.Inherit, GridValue.Deny, false)]
        [InlineData(ApiOverride.Allow, GridValue.Allow, true)]
        [InlineData(ApiOverride.Allow, GridValue.DryRunOnly, true)]
        [InlineData(ApiOverride.Allow, GridValue.Deny, true)]
        [InlineData(ApiOverride.Deny, GridValue.Allow, false)]
        [InlineData(ApiOverride.Deny, GridValue.DryRunOnly, false)]
        [InlineData(ApiOverride.Deny, GridValue.Deny, false)]
        public void An_override_wins_over_the_Custom_API_cell(ApiOverride value, GridValue cell, bool sent)
        {
            AddApi(Api);
            var policy = Dev(customApi: cell);
            policy.SetOverride(Api, RunMode.Manual, value);

            var result = Run(Script(Call(Api), dryRun: false), policy, new CustomApiCache(_service));

            Assert.Equal(sent ? RunStatus.Success : RunStatus.Blocked, result.Status);
            Assert.Equal(sent, Sent(Api));
        }

        [Fact]
        public void A_Deny_override_blocks_with_the_API_named_and_the_APIs_tab_to_unblock()
        {
            AddApi(Api);
            var policy = Dev();
            policy.SetOverride(Api, RunMode.Manual, ApiOverride.Deny);

            var result = Run(Script(Call(Api), dryRun: true), policy, new CustomApiCache(_service));

            Assert.Equal(RunStatus.Blocked, result.Status);
            var start = result.Log.ToList().FindIndex(l => l.StartsWith("BLOCKED by Layer A"));
            Assert.Equal(new[]
            {
                "BLOCKED by Layer A — connection \"Contoso Dev\" (dev)",
                "Request: " + Api + "  (category CustomAPI)",
                "Rule: Custom API " + Api + " = Deny for manual runs (override)",
                "Unblock: APIs › " + Api + " › Manual"
            }, result.Log.Skip(start).Take(4));
            Assert.Equal("Custom API " + Api + " = Deny for manual runs (override)", (string)RunJson(result)["blocked"]["rule"]);
        }

        [Fact]
        public void A_Deny_override_blocks_a_batch_holding_the_API()
        {
            AddApi(Api);
            var policy = Dev();
            policy.SetOverride(Api, RunMode.Manual, ApiOverride.Deny);
            var batch = "var batch = new Microsoft.Xrm.Sdk.Messages.ExecuteMultipleRequest { Settings = new Microsoft.Xrm.Sdk.ExecuteMultipleSettings { ContinueOnError = false, ReturnResponses = true }, Requests = new OrganizationRequestCollection() };"
                + " batch.Requests.Add(new OrganizationRequest(\"" + Api + "\")); ctx.Service.Execute(batch);";

            var result = Run(Script(batch, dryRun: false), policy, new CustomApiCache(_service));

            Assert.Equal(RunStatus.Blocked, result.Status);
            Assert.False(Sent("ExecuteMultiple"));
            Assert.Equal(Api + " inside ExecuteMultiple", (string)RunJson(result)["blocked"]["request"]);
        }

        [Fact]
        public void A_customapi_table_that_cannot_be_read_leaves_the_message_Unknown_and_says_so()
        {
            AddApi(Api);

            var result = Run(Script(Call(Api), dryRun: false), Dev(), new CustomApiCache(new NoCustomApiPrivilege()));

            Assert.Equal(RunStatus.Blocked, result.Status);
            Assert.Equal("Unknown", (string)RunJson(result)["blocked"]["category"]);
            Assert.Contains(result.Log, l => l.StartsWith("Warning: the Custom API list could not be read (No read privilege on customapi.)"));
        }

        // A user without read access to the customapi table: Dataverse refuses the read.
        sealed class NoCustomApiPrivilege : IOrganizationService
        {
            public EntityCollection RetrieveMultiple(Microsoft.Xrm.Sdk.Query.QueryBase query) =>
                throw new System.ServiceModel.FaultException<OrganizationServiceFault>(new OrganizationServiceFault { Message = "No read privilege on customapi." },
                    new System.ServiceModel.FaultReason("No read privilege on customapi."));
            public Guid Create(Entity entity) => throw new NotSupportedException();
            public Entity Retrieve(string entityName, Guid id, Microsoft.Xrm.Sdk.Query.ColumnSet columnSet) => throw new NotSupportedException();
            public void Update(Entity entity) => throw new NotSupportedException();
            public void Delete(string entityName, Guid id) => throw new NotSupportedException();
            public OrganizationResponse Execute(OrganizationRequest request) => throw new NotSupportedException();
            public void Associate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) => throw new NotSupportedException();
            public void Disassociate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) => throw new NotSupportedException();
        }

        [Fact]
        public void An_override_is_matched_without_case()
        {
            AddApi(Api);
            var policy = Dev();
            policy.SetOverride("CONTOSO_recalculatescore", RunMode.Manual, ApiOverride.Deny);

            Assert.Equal(RunStatus.Blocked, Run(Script(Call(Api), dryRun: false), policy, new CustomApiCache(_service)).Status);
        }
    }
}
