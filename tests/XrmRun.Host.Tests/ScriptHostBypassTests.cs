using System;
using System.IO;
using System.Linq;
using System.ServiceModel;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using Newtonsoft.Json.Linq;
using XrmRun.Core;
using XrmRun.Host.Fake;
using Xunit;

namespace XrmRun.Host.Tests
{
    // Spec 4.3: BypassPlugins and BypassFlows add Dataverse's optional parameters to every write the run sends; reads never get them.
    // Each script deletes what it really creates, so the same tests can run against a real environment.
    public class ScriptHostBypassTests : IDisposable
    {
        const string BusinessLogic = "BypassBusinessLogicExecution";
        const string Flows = "SuppressCallbackRegistrationExpanderJob";
        const string SyncPlugins = "BypassCustomPluginExecution";

        readonly string _repo = Path.Combine(Path.GetTempPath(), "XrmRunTests", Guid.NewGuid().ToString("N"));

        public ScriptHostBypassTests() => Directory.CreateDirectory(_repo);

        public void Dispose() => Directory.Delete(_repo, true);

        // Reads, writes through the shortcut methods, and a batch mixing a write and a read.
        const string Body = @"
        ctx.Service.RetrieveMultiple(new QueryExpression(""account"") { TopCount = 1 });
        var id = ctx.Service.Create(new Entity(""account"") { [""name""] = ""Contoso"" });
        ctx.Service.Update(new Entity(""account"", id) { [""name""] = ""Contoso Ltd"" });
        ctx.Service.Retrieve(""account"", id, new ColumnSet(""name""));
        var batch = (ExecuteMultipleResponse)ctx.Service.Execute(new ExecuteMultipleRequest
        {
            Settings = new ExecuteMultipleSettings { ReturnResponses = true },
            Requests = new OrganizationRequestCollection
            {
                new CreateRequest { Target = new Entity(""contact"") { [""lastname""] = ""Contoso"" } },
                new RetrieveMultipleRequest { Query = new QueryExpression(""account"") { TopCount = 1 } }
            }
        });
        ctx.Service.Delete(""contact"", ((CreateResponse)batch.Responses[0].Response).id);
        ctx.Service.Delete(""account"", id);";

        RunResult Run(IOrganizationService service, bool dryRun, bool bypassPlugins, bool bypassFlows, string body = Body)
        {
            var source = "using System;\nusing Microsoft.Xrm.Sdk;\nusing Microsoft.Xrm.Sdk.Messages;\nusing Microsoft.Xrm.Sdk.Query;\nusing XrmRun;\n"
                + "public class S : IScript\n{\n    " + TestScripts.TargetDev + "\n"
                + "    const bool DryRun = " + Literal(dryRun) + "; // @host\n"
                + "    const bool BypassPlugins = " + Literal(bypassPlugins) + "; // @host\n"
                + "    const bool BypassFlows = " + Literal(bypassFlows) + "; // @host\n"
                + "    public void Run(Ctx ctx)\n    {\n" + body + "\n    }\n}";
            var result = ScriptHost.Run(new RunRequest(source, _repo) { Alias = "dev", Service = service });
            Assert.True(result.Status == RunStatus.Success, result.Summary() + string.Join(" | ", result.CompileErrors));
            return result;
        }

        static string Literal(bool value) => value ? "true" : "false";

        static JArray WritesJson(RunResult result) => JArray.Parse(File.ReadAllText(Path.Combine(result.RunFolder, "writes.json")));

        // Every request the service received, with the requests inside a batch in place of the batch.
        static OrganizationRequest[] Sent(RecordingOrganizationService service) =>
            service.Requests.SelectMany(r => r is ExecuteMultipleRequest batch ? batch.Requests.ToArray() : new[] { r }).ToArray();

        static bool IsRead(OrganizationRequest request) => request is RetrieveRequest || request is RetrieveMultipleRequest;

        [Fact]
        public void BypassPlugins_adds_BypassBusinessLogicExecution_to_every_write_sent_and_to_no_read()
        {
            var service = TestTarget.Service();

            Run(service, dryRun: false, bypassPlugins: true, bypassFlows: false);

            var sent = Sent(service);
            // The Retrieve before the Update reads its old values (TrackChanges, on by default): a read, so no bypass.
            Assert.Equal(new[] { "RetrieveMultiple", "Create", "Retrieve", "Update", "Retrieve", "Create", "RetrieveMultiple", "Delete", "Delete" }, sent.Select(r => r.RequestName));
            Assert.All(sent.Where(r => !IsRead(r)), r => Assert.Equal("CustomSync,CustomAsync", r.Parameters[BusinessLogic]));
            Assert.All(sent.Where(r => !IsRead(r)), r => Assert.False(r.Parameters.ContainsKey(Flows)));
            Assert.All(sent.Where(IsRead), r => Assert.False(r.Parameters.ContainsKey(BusinessLogic)));
        }

        [Fact]
        public void BypassFlows_adds_SuppressCallbackRegistrationExpanderJob_to_every_write_sent_and_to_no_read()
        {
            var service = TestTarget.Service();

            Run(service, dryRun: false, bypassPlugins: false, bypassFlows: true);

            var sent = Sent(service);
            Assert.Equal(5, sent.Count(r => !IsRead(r)));
            Assert.All(sent.Where(r => !IsRead(r)), r => Assert.Equal(true, r.Parameters[Flows]));
            Assert.All(sent.Where(r => !IsRead(r)), r => Assert.False(r.Parameters.ContainsKey(BusinessLogic)));
            Assert.All(sent.Where(IsRead), r => Assert.False(r.Parameters.ContainsKey(Flows)));
        }

        [Fact]
        public void Without_bypass_no_request_carries_a_bypass_parameter()
        {
            var service = TestTarget.Service();

            var result = Run(service, dryRun: false, bypassPlugins: false, bypassFlows: false);

            Assert.All(service.Requests.Concat(Sent(service)), r => Assert.DoesNotContain(r.Parameters.Keys, k => k == BusinessLogic || k == Flows || k == SyncPlugins));
            Assert.All(WritesJson(result), w => Assert.Empty((JObject)w["parameters"]));
        }

        [Fact]
        public void Writes_json_lists_the_bypass_parameters_each_real_write_carried()
        {
            var result = Run(TestTarget.Service(), dryRun: false, bypassPlugins: true, bypassFlows: true);

            var writes = WritesJson(result);
            Assert.Equal(new[] { "Create", "Update", "Create", "Delete", "Delete" }, writes.Select(w => (string)w["message"]));
            Assert.All(writes, w => Assert.Equal(JToken.Parse("{ \"BypassBusinessLogicExecution\": \"CustomSync,CustomAsync\", \"SuppressCallbackRegistrationExpanderJob\": true }"), w["parameters"]));
        }

        [Fact]
        public void In_DryRun_simulated_writes_record_the_parameters_that_would_have_been_sent()
        {
            var service = TestTarget.Service();
            const string body = @"
        var id = ctx.Service.Create(new Entity(""account""));
        ctx.Service.Update(new Entity(""account"", id) { [""name""] = ""Contoso Ltd"" });
        ctx.Service.RetrieveMultiple(new QueryExpression(""account"") { TopCount = 1 });";

            var result = Run(service, dryRun: true, bypassPlugins: true, bypassFlows: true, body: body);

            Assert.False(Assert.IsType<RetrieveMultipleRequest>(Assert.Single(service.Requests)).Parameters.ContainsKey(BusinessLogic));
            var writes = WritesJson(result);
            Assert.Equal(2, writes.Count);
            Assert.All(writes, w => Assert.True((bool)w["simulated"]));
            Assert.All(writes, w => Assert.Equal(JToken.Parse("{ \"BypassBusinessLogicExecution\": \"CustomSync,CustomAsync\", \"SuppressCallbackRegistrationExpanderJob\": true }"), w["parameters"]));
        }

        [Fact]
        public void In_DryRun_the_script_s_own_request_is_left_as_it_wrote_it()
        {
            const string body = @"
        var create = new CreateRequest { Target = new Entity(""account"") };
        ctx.Service.Execute(create);
        ctx.Log(""parameters "", create.Parameters.Count);";

            var result = Run(TestTarget.Service(), dryRun: true, bypassPlugins: true, bypassFlows: true, body: body);

            Assert.Contains("parameters 1", result.Log); // Target only
        }

        // Dataverse refuses BypassBusinessLogicExecution to a user without prvBypassCustomBusinessLogic (real error text checked in
        // ticket 06). This stand-in refuses it the same way; anything else goes on to the test target.
        sealed class WithoutBypassPrivilege : IOrganizationService
        {
            readonly IOrganizationService _inner;
            public WithoutBypassPrivilege(IOrganizationService inner) { _inner = inner; }
            public int Refused { get; private set; }

            public OrganizationResponse Execute(OrganizationRequest request)
            {
                if (request.Parameters.ContainsKey(BusinessLogic))
                {
                    Refused++;
                    const string message = "Principal user (Id=5a1e0000-0000-0000-0000-00000000c0de, type=8, roleCount=1) is missing prvBypassCustomBusinessLogic privilege.";
                    throw new FaultException<OrganizationServiceFault>(new OrganizationServiceFault { ErrorCode = -2147220960, Message = message }, new FaultReason(message));
                }
                return _inner.Execute(request);
            }

            public Guid Create(Entity entity) => throw new NotSupportedException();
            public Entity Retrieve(string entityName, Guid id, ColumnSet columnSet) => throw new NotSupportedException();
            public void Update(Entity entity) => throw new NotSupportedException();
            public void Delete(string entityName, Guid id) => throw new NotSupportedException();
            public void Associate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) => throw new NotSupportedException();
            public void Disassociate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) => throw new NotSupportedException();
            public EntityCollection RetrieveMultiple(QueryBase query) => throw new NotSupportedException();
        }

        [Fact]
        public void Without_the_bypass_privilege_BypassPlugins_falls_back_to_sync_only_and_the_log_warns_once()
        {
            var target = TestTarget.Service();
            var service = new WithoutBypassPrivilege(target);
            const string body = @"
        var id = ctx.Service.Create(new Entity(""account"") { [""name""] = ""Contoso"" });
        ctx.Service.Update(new Entity(""account"", id) { [""name""] = ""Contoso Ltd"" });
        ctx.Service.Delete(""account"", id);";

            var result = Run(service, dryRun: false, bypassPlugins: true, bypassFlows: true, body: body);

            Assert.Equal(1, service.Refused); // the first write only: the rest of the run uses the fallback directly
            // The Retrieve reads the Update's old values (TrackChanges, on by default).
            Assert.Equal(new[] { "Create", "Retrieve", "Update", "Delete" }, target.Requests.Select(r => r.RequestName));
            var writes = target.Requests.Where(r => !IsRead(r)).ToList();
            Assert.All(writes, r => Assert.Equal(true, r.Parameters[SyncPlugins]));
            Assert.All(writes, r => Assert.False(r.Parameters.ContainsKey(BusinessLogic)));
            Assert.All(writes, r => Assert.Equal(true, r.Parameters[Flows]));
            Assert.Single(result.Log, l => l.StartsWith("Warning: "));
            Assert.Contains("asynchronous", result.Log.Single(l => l.StartsWith("Warning: ")));
            Assert.All(WritesJson(result), w => Assert.Equal(JToken.Parse("{ \"BypassCustomPluginExecution\": true, \"SuppressCallbackRegistrationExpanderJob\": true }"), w["parameters"]));
        }
    }
}
