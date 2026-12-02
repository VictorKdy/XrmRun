using System;
using System.IO;
using System.Linq;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Newtonsoft.Json.Linq;
using XrmRun.Core;
using XrmRun.Host.Fake;
using Xunit;

namespace XrmRun.Host.Tests
{
    // Spec 4.3 (RunAs), 5 (As, TryAs, RolesOf), 6.4, 7.5: impersonation sets CallerId on the run's own service, never on another.
    // The tests that name the fake's sample users (made-up Contoso people with made-up roles) run against the fake only: a real
    // environment has other users. The Layer A refusals send nothing, so they hold on both targets.
    public class ScriptHostImpersonationTests : IDisposable
    {
        const string RepId = "3d9f6c11-8a2b-4c55-b0e1-5f2a7d9c0b01";
        const string ManagerId = "7c1e9a40-2b5d-4f0e-9d33-0a8b6e21f4c7";

        readonly string _repo = Path.Combine(Path.GetTempPath(), "XrmRunTests", Guid.NewGuid().ToString("N"));

        public ScriptHostImpersonationTests() => Directory.CreateDirectory(_repo);

        public void Dispose() => Directory.Delete(_repo, true);

        static RecordingOrganizationService SampleService() => new RecordingOrganizationService(new InMemoryOrganizationService().AddSampleUsers());

        const string Usings = "using System;\nusing System.Linq;\nusing Microsoft.Xrm.Sdk;\nusing Microsoft.Xrm.Sdk.Messages;\nusing Microsoft.Xrm.Sdk.Query;\nusing XrmRun;\n";

        static string Script(string body, string runAs = "", bool dryRun = false, string cleanup = null) =>
            Usings + "public class S : IScript\n{\n    " + TestScripts.TargetDev + "\n"
            + "    const bool DryRun = " + (dryRun ? "true" : "false") + "; // @host\n"
            + "    const string RunAs = \"" + runAs + "\"; // @host type=user\n"
            + "    [Step(1, \"Act\")] public void Act(Ctx ctx) { " + body + " }\n"
            + (cleanup == null ? "" : "    [Cleanup] public void Clean(Ctx ctx) { " + cleanup + " }\n") + "}";

        RunResult Run(IOrganizationService service, string source, LayerAPolicy policy = null) =>
            ScriptHost.Run(new RunRequest(source, _repo) { Alias = "dev", Service = service, Policy = policy ?? ConfirmedDev() });

        static LayerAPolicy ConfirmedDev()
        {
            var policy = LayerAPolicy.Defaults(EnvironmentTag.Dev);
            policy.TagConfirmed = true;
            return policy;
        }

        // Creates an account, reads it back and deletes it, so nothing stays behind.
        const string CreateReadDelete =
            "var id = ctx.Service.Create(new Entity(\"account\") { [\"name\"] = \"Contoso\" }); ctx.Service.Retrieve(\"account\", id, new ColumnSet(\"name\")); ctx.Service.Delete(\"account\", id);";

        // The caller of each request the script itself sent: the requests after XrmRun's own systemuser lookups.
        static Guid[] ScriptCallers(RecordingOrganizationService service) =>
            service.Requests.Select((r, i) => new { r, caller = service.Callers[i] }).Where(x => !IsUserLookup(x.r)).Select(x => x.caller).ToArray();

        static bool IsUserLookup(OrganizationRequest request) =>
            request is RetrieveMultipleRequest many && many.Query is Microsoft.Xrm.Sdk.Query.QueryExpression query
            && (query.EntityName == "systemuser" || query.EntityName == "systemuserroles" || query.EntityName == "role");

        [Fact]
        public void RunAs_sets_CallerId_on_every_request_the_script_sends()
        {
            var service = SampleService();

            var result = Run(service, Script(CreateReadDelete, runAs: "manager.test@contoso.com"));

            Assert.True(result.Status == RunStatus.Success, result.Summary());
            var callers = ScriptCallers(service);
            Assert.Equal(3, callers.Length);
            Assert.All(callers, c => Assert.Equal(new Guid(ManagerId), c));
        }

        [Fact]
        public void RunAs_by_systemuser_id_shows_the_user_in_the_log_and_writes_json()
        {
            var service = SampleService();

            var result = Run(service, Script(CreateReadDelete, runAs: ManagerId));

            Assert.True(result.Status == RunStatus.Success, result.Summary());
            Assert.Contains("RunAs · Test Sales Manager <manager.test@contoso.com>: the run's requests are sent as this user.", result.Log);
            var writes = JArray.Parse(File.ReadAllText(Path.Combine(result.RunFolder, "writes.json")));
            Assert.Equal(new[] { "manager.test@contoso.com", "manager.test@contoso.com" }, writes.Select(w => (string)w["runAs"]));
        }

        [Fact]
        public void A_dry_run_write_logs_the_user_it_would_run_as()
        {
            var result = Run(SampleService(), Script("ctx.Service.Create(new Entity(\"account\") { [\"name\"] = \"Contoso\" });", runAs: "rep.test@contoso.com", dryRun: true));

            Assert.True(result.Status == RunStatus.Success, result.Summary());
            Assert.Contains(result.Log, l => l.StartsWith("[dry-run] Create account ", StringComparison.Ordinal) && l.EndsWith(" (DataWrite) as rep.test@contoso.com", StringComparison.Ordinal));
        }

        [Fact]
        public void Without_RunAs_writes_json_shows_the_connected_user_as_null()
        {
            var result = Run(SampleService(), Script(CreateReadDelete));

            var writes = JArray.Parse(File.ReadAllText(Path.Combine(result.RunFolder, "writes.json")));
            Assert.Equal(2, writes.Count);
            Assert.All(writes, w => Assert.Equal(JTokenType.Null, w["runAs"].Type));
        }

        [Theory]
        [InlineData("nobody.test@contoso.com", "RunAs: no user with the email nobody.test@contoso.com in this environment.")]
        [InlineData("3d9f6c11-8a2b-4c55-b0e1-5f2a7d9c0bff", "RunAs: no user with id 3d9f6c11-8a2b-4c55-b0e1-5f2a7d9c0bff in this environment.")]
        [InlineData("former.employee@contoso.com", "RunAs: Former Employee <former.employee@contoso.com> is disabled, and Dataverse runs no request as a disabled user.")]
        public void An_unknown_or_disabled_RunAs_user_fails_the_run_before_the_script_sends_anything(string runAs, string message)
        {
            var service = SampleService();

            var result = Run(service, Script(CreateReadDelete, runAs: runAs));

            Assert.Equal(RunStatus.Failed, result.Status);
            Assert.Equal(message, result.Message);
            Assert.All(service.Requests, r => Assert.True(IsUserLookup(r), r.RequestName));
        }

        [Fact]
        public void As_sends_the_body_as_the_user_then_the_requests_after_it_as_before()
        {
            var service = SampleService();
            var body = "Guid id = Guid.Empty; ctx.As(\"manager.test@contoso.com\", s => { id = s.Create(new Entity(\"account\") { [\"name\"] = \"Contoso\" }); });"
                + " ctx.Service.Delete(\"account\", id);";

            var result = Run(service, Script(body));

            Assert.True(result.Status == RunStatus.Success, result.Summary());
            Assert.Equal(new[] { new Guid(ManagerId), Guid.Empty }, ScriptCallers(service));
            Assert.Contains("As · Test Sales Manager <manager.test@contoso.com> · start", result.Log);
            Assert.Contains("As · Test Sales Manager <manager.test@contoso.com> · end, back to the connected user", result.Log);
        }

        [Fact]
        public void As_puts_the_previous_user_back_when_its_body_throws()
        {
            var service = SampleService();
            var body = "try { ctx.As(\"rep.test@contoso.com\", s => { s.RetrieveMultiple(new QueryExpression(\"account\")); throw new InvalidOperationException(\"stop\"); }); }"
                + " catch (InvalidOperationException) { } ctx.Service.RetrieveMultiple(new QueryExpression(\"account\"));";

            var result = Run(service, Script(body, runAs: "manager.test@contoso.com"));

            Assert.True(result.Status == RunStatus.Success, result.Summary());
            Assert.Equal(new[] { new Guid(RepId), new Guid(ManagerId) }, ScriptCallers(service));
        }

        [Fact]
        public void Nested_As_calls_each_put_back_the_user_before_them()
        {
            var service = SampleService();
            const string read = "s.RetrieveMultiple(new QueryExpression(\"account\"));";
            var body = "ctx.As(\"manager.test@contoso.com\", s => { " + read + " ctx.As(\"rep.test@contoso.com\", t => { t.RetrieveMultiple(new QueryExpression(\"account\")); }); " + read + " });"
                + " ctx.Service.RetrieveMultiple(new QueryExpression(\"account\"));";

            var result = Run(service, Script(body));

            Assert.True(result.Status == RunStatus.Success, result.Summary());
            Assert.Equal(new[] { new Guid(ManagerId), new Guid(RepId), new Guid(ManagerId), Guid.Empty }, ScriptCallers(service));
        }

        [Fact]
        public void TryAs_returns_Denied_with_the_missing_privilege_and_the_run_goes_on()
        {
            var service = SampleService();
            var body = "var id = ctx.Service.Create(new Entity(\"account\") { [\"name\"] = \"Contoso\" });"
                + " var tried = ctx.TryAs(\"rep.test@contoso.com\", s => s.Delete(\"account\", id));"
                + " ctx.Log(\"denied=\", tried.Denied, \" privilege=\", tried.Privilege);"
                + " ctx.Service.Delete(\"account\", id);";

            var result = Run(service, Script(body));

            Assert.True(result.Status == RunStatus.Success, result.Summary());
            Assert.Contains("denied=True privilege=prvDeleteAccount", result.Log);
            Assert.Contains(result.Log, l => l.StartsWith("TryAs · denied: missing prvDeleteAccount · ", StringComparison.Ordinal));
            Assert.Equal(new[] { Guid.Empty, new Guid(RepId), Guid.Empty }, ScriptCallers(service));
        }

        [Fact]
        public void TryAs_returns_Allowed_when_the_body_runs_to_its_end()
        {
            var body = "var tried = ctx.TryAs(\"rep.test@contoso.com\", s => s.RetrieveMultiple(new QueryExpression(\"account\"))); ctx.Log(\"tried=\", tried);";

            var result = Run(SampleService(), Script(body));

            Assert.True(result.Status == RunStatus.Success, result.Summary());
            Assert.Contains("tried=Allowed", result.Log);
        }

        [Fact]
        public void TryAs_still_fails_the_step_on_an_error_that_is_not_access_denied()
        {
            var body = "ctx.TryAs(\"manager.test@contoso.com\", s => s.Retrieve(\"account\", new Guid(\"3f2a0000-0000-0000-0000-000000000001\"), new ColumnSet(\"name\")));";

            var result = Run(SampleService(), Script(body));

            Assert.Equal(RunStatus.Failed, result.Status);
            Assert.Equal(RunErrorType.Dataverse, Assert.Single(result.Errors).Type);
        }

        [Fact]
        public void RolesOf_lists_the_user_s_role_names_by_email_or_id()
        {
            var body = "ctx.Log(\"by email: \", string.Join(\", \", ctx.RolesOf(\"manager.test@contoso.com\")));"
                + " ctx.Log(\"by id: \", string.Join(\", \", ctx.RolesOf(\"" + RepId + "\")));";

            var result = Run(SampleService(), Script(body));

            Assert.True(result.Status == RunStatus.Success, result.Summary());
            Assert.Contains("by email: Sales Manager, Salesperson", result.Log);
            Assert.Contains("by id: Salesperson", result.Log);
        }

        [Fact]
        public void RolesOf_an_unknown_user_fails_the_step()
        {
            var result = Run(SampleService(), Script("ctx.RolesOf(\"nobody.test@contoso.com\");"));

            Assert.Equal(RunStatus.Failed, result.Status);
            Assert.Equal("RolesOf: no user with the email nobody.test@contoso.com in this environment.", result.Message);
        }

        [Fact]
        public void As_an_unknown_or_disabled_user_fails_the_step_without_sending_the_body()
        {
            var service = SampleService();

            var result = Run(service, Script("ctx.As(\"former.employee@contoso.com\", s => s.RetrieveMultiple(new QueryExpression(\"account\")));"));

            Assert.Equal(RunStatus.Failed, result.Status);
            Assert.Equal("As: Former Employee <former.employee@contoso.com> is disabled, and Dataverse runs no request as a disabled user.", result.Message);
            Assert.Empty(ScriptCallers(service));
        }

        // Layer A (spec 7.1, 7.5): RunAs off, or a user outside the allowed users, blocks before anything is sent. Dual-target.
        static LayerAPolicy DevWithRunAs(bool allowed, params string[] users)
        {
            var policy = ConfirmedDev();
            policy.Manual.RunAsAllowed = allowed;
            policy.Manual.AllowedUsers.AddRange(users);
            return policy;
        }

        [Fact]
        public void A_RunAs_user_outside_the_allowed_users_blocks_the_run_with_zero_requests()
        {
            var service = TestTarget.Service();

            var result = Run(service, Script(CreateReadDelete, runAs: "rep.test@contoso.com"), DevWithRunAs(true, "manager.test@contoso.com"));

            Assert.Equal(RunStatus.Blocked, result.Status);
            Assert.Empty(service.Requests);
            Assert.Contains("Rule: \"rep.test@contoso.com\" is not in the RunAs allowed users for manual runs; script set RunAs=\"rep.test@contoso.com\"", result.Log);
            Assert.Contains("Unblock: Policy › RunAs › Allowed users › Manual, or leave RunAs empty", result.Log);
        }

        [Theory]
        [InlineData("As")]
        [InlineData("TryAs")]
        public void As_or_TryAs_while_RunAs_is_not_allowed_blocks_the_run_with_zero_requests_even_if_the_script_catches_it(string call)
        {
            var service = TestTarget.Service();
            var body = "try { ctx." + call + "(\"rep.test@contoso.com\", s => s.RetrieveMultiple(new QueryExpression(\"account\"))); } catch (Exception) { }";

            var result = Run(service, Script(body), DevWithRunAs(false));

            Assert.Equal(RunStatus.Blocked, result.Status);
            Assert.Empty(service.Requests);
            Assert.Contains("Rule: RunAs is not allowed for manual runs; script called " + call + "(\"rep.test@contoso.com\")", result.Log);
            Assert.Contains("Unblock: Policy › RunAs › Manual, or remove the " + call + " call", result.Log);
        }

        [Fact]
        public void As_a_user_outside_the_allowed_users_blocks_the_run_with_zero_requests()
        {
            var service = TestTarget.Service();

            var result = Run(service, Script("ctx.As(\"REP.test@contoso.com\", s => s.RetrieveMultiple(new QueryExpression(\"account\")));"), DevWithRunAs(true, ManagerId));

            Assert.Equal(RunStatus.Blocked, result.Status);
            Assert.Empty(service.Requests);
            Assert.Equal("BLOCKED", JObject.Parse(File.ReadAllText(Path.Combine(result.RunFolder, "run.json")))["status"].ToString().ToUpperInvariant());
        }

        [Fact]
        public void A_user_in_the_allowed_users_runs_matched_by_email_without_case_or_by_id()
        {
            var service = SampleService();
            var body = "ctx.As(\"" + ManagerId.ToUpperInvariant() + "\", s => s.RetrieveMultiple(new QueryExpression(\"account\")));";

            var result = Run(service, Script(body, runAs: "REP.test@contoso.com"), DevWithRunAs(true, "rep.test@contoso.com", "{" + ManagerId + "}"));

            Assert.True(result.Status == RunStatus.Success, result.Summary());
            Assert.Equal(new[] { new Guid(ManagerId) }, ScriptCallers(service));
        }

        // Spec 6.4: CallerId belongs to one run; the next run on the same service instance, and any other use of it, runs as the
        // connected user.
        [Fact]
        public void CallerId_never_leaks_to_the_next_run_on_the_same_service()
        {
            var service = SampleService();
            Run(service, Script(CreateReadDelete, runAs: "manager.test@contoso.com"));
            Assert.Equal(Guid.Empty, service.CallerId);
            var before = service.Requests.Count;

            var result = Run(service, Script(CreateReadDelete));

            Assert.True(result.Status == RunStatus.Success, result.Summary());
            Assert.All(service.Callers.Skip(before), c => Assert.Equal(Guid.Empty, c));
        }

        [Fact]
        public void CallerId_goes_back_to_the_connected_user_when_the_run_fails_inside_As()
        {
            var service = SampleService();

            var result = Run(service, Script("ctx.As(\"rep.test@contoso.com\", s => { s.RetrieveMultiple(new QueryExpression(\"account\")); ctx.Fail(\"stop\"); });"));

            Assert.Equal(RunStatus.Failed, result.Status);
            Assert.Equal(Guid.Empty, service.CallerId);
        }

        // Rule: the cleanup, ctx.DeleteTracked and ctx.RollbackUpdates run as the RunAs user (else the connected user), even when
        // called inside an As: they undo the run, whoever made each change.
        [Fact]
        public void The_cleanup_and_DeleteTracked_run_as_the_RunAs_user_even_inside_As()
        {
            var service = SampleService();
            var body = "ctx.Service.Create(new Entity(\"account\") { [\"name\"] = \"Contoso\" });"
                + " ctx.As(\"svc.integration@contoso.com\", s => { s.Create(new Entity(\"contact\") { [\"lastname\"] = \"Contoso\" }); ctx.DeleteTracked(); });"
                + " ctx.Service.Create(new Entity(\"account\") { [\"name\"] = \"Contoso 2\" });";

            var result = Run(service, Script(body, runAs: "manager.test@contoso.com", cleanup: "ctx.DeleteTracked();"));

            Assert.True(result.Status == RunStatus.Success, result.Summary());
            var deletes = service.Requests.Select((r, i) => new { r, caller = service.Callers[i] }).Where(x => x.r is DeleteRequest).ToList();
            Assert.Equal(3, deletes.Count);
            Assert.All(deletes, d => Assert.Equal(new Guid(ManagerId), d.caller));
        }

        [Fact]
        public void RunAs_on_a_service_that_cannot_impersonate_fails_the_run()
        {
            var result = Run(new PlainService(new InMemoryOrganizationService().AddSampleUsers()), Script(CreateReadDelete, runAs: "rep.test@contoso.com"));

            Assert.Equal(RunStatus.Failed, result.Status);
            Assert.Equal("RunAs: this connection's service can't send requests as another user.", result.Message);
        }

        // A service that is not ICallerIdService, as XrmToolBox's shared one is to XrmRun.
        sealed class PlainService : IOrganizationService
        {
            readonly IOrganizationService _inner;
            public PlainService(IOrganizationService inner) => _inner = inner;
            public Guid Create(Entity entity) => _inner.Create(entity);
            public Entity Retrieve(string entityName, Guid id, Microsoft.Xrm.Sdk.Query.ColumnSet columnSet) => _inner.Retrieve(entityName, id, columnSet);
            public void Update(Entity entity) => _inner.Update(entity);
            public void Delete(string entityName, Guid id) => _inner.Delete(entityName, id);
            public OrganizationResponse Execute(OrganizationRequest request) => _inner.Execute(request);
            public void Associate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) => _inner.Associate(entityName, entityId, relationship, relatedEntities);
            public void Disassociate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) => _inner.Disassociate(entityName, entityId, relationship, relatedEntities);
            public EntityCollection RetrieveMultiple(Microsoft.Xrm.Sdk.Query.QueryBase query) => _inner.RetrieveMultiple(query);
        }
    }
}
