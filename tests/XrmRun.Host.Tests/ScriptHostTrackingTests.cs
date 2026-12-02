using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Newtonsoft.Json.Linq;
using XrmRun.Core;
using XrmRun.Host.Fake;
using Xunit;

namespace XrmRun.Host.Tests
{
    // Spec 6.6 (tracking and rollback), 4.3 (TrackChanges), 5 (DeleteTracked, RollbackUpdates), 9 (tracked.json) through
    // ScriptHost.Run. Every script deletes what it really creates, so the same tests can run against a real environment.
    public class ScriptHostTrackingTests : IDisposable
    {
        readonly string _repo = Path.Combine(Path.GetTempPath(), "XrmRunTests", Guid.NewGuid().ToString("N"));

        public ScriptHostTrackingTests() => Directory.CreateDirectory(_repo);

        public void Dispose() => Directory.Delete(_repo, true);

        /// <param name="cancelWhen">Clicks Cancel once a log line starts with this, from the log callback on the run's thread.</param>
        RunResult RunScript(string body, RecordingOrganizationService service, bool dryRun = false, bool? trackChanges = null, RunStatus expected = RunStatus.Success, string cancelWhen = null, string moreConsts = "", Action<string> onLog = null)
        {
            var consts = "    const bool DryRun = " + (dryRun ? "true" : "false") + "; // @host\n" + moreConsts
                + (trackChanges == null ? "" : "    const bool TrackChanges = " + (trackChanges.Value ? "true" : "false") + "; // @host\n");
            var source = "using System;\nusing System.IO;\nusing System.Linq;\nusing Microsoft.Xrm.Sdk;\nusing Microsoft.Xrm.Sdk.Messages;\nusing Microsoft.Xrm.Sdk.Query;\nusing XrmRun;\n"
                + "public class S : IScript\n{\n    " + TestScripts.TargetDev + "\n" + consts
                // The run keeps tracked.json open: a reader shares it for writing, as Get-Content does.
                + "    static string Tracked()\n    {\n"
                + "        var path = Directory.GetFiles(@\"" + _repo + "\", \"tracked.json\", SearchOption.AllDirectories).Single();\n"
                + "        using (var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))) return reader.ReadToEnd();\n    }\n"
                + "    public void Run(Ctx ctx)\n    {\n" + body + "\n    }\n}";
            var cancel = new RunCancel();
            var request = new RunRequest(source, _repo)
            {
                Alias = "dev",
                Service = service,
                Cancel = cancel,
                OnLog = line =>
                {
                    if (cancelWhen != null && line.StartsWith(cancelWhen)) cancel.Cancel();
                    onLog?.Invoke(line);
                }
            };
            var run = Task.Run(() => ScriptHost.Run(request));
            Assert.True(run.Wait(TestTiming.Hung), "The run did not end.");
            var result = run.Result;
            Assert.True(result.Status == expected, result.Summary() + string.Join(" | ", result.CompileErrors));
            return result;
        }

        static JArray TrackedJson(RunResult result) => JArray.Parse(File.ReadAllText(Path.Combine(result.RunFolder, "tracked.json")));

        static string[] ScriptLines(RunResult result) => result.Log.Skip(1).ToArray();

        [Fact]
        public void A_real_create_is_in_tracked_json_as_soon_as_its_response_arrives()
        {
            var service = TestTarget.Service();

            var result = RunScript(@"
        var id = ctx.Service.Create(new Entity(""account"") { [""name""] = ""Contoso"" });
        ctx.Log(""id "", id);
        ctx.Log(""tracked "", Tracked().Replace(""\r"", """").Replace(""\n"", """"));
        ctx.Service.Delete(""account"", id);", service);

            var id = ScriptLines(result).Single(l => l.StartsWith("id ")).Substring(3);
            var midRun = JArray.Parse(ScriptLines(result).Single(l => l.StartsWith("tracked ")).Substring(8));
            var created = (JObject)Assert.Single(midRun);
            Assert.Equal("Create", (string)created["action"]);
            Assert.Equal("account", (string)created["logicalName"]);
            Assert.Equal(id, (string)created["id"]);
            Assert.True(JToken.DeepEquals(midRun, TrackedJson(result)));
        }

        [Fact]
        public void Creates_inside_ExecuteMultiple_are_tracked_from_the_responses_and_a_faulted_one_is_not()
        {
            var service = TestTarget.Service();

            var result = RunScript(@"
        var first = ctx.Service.Create(new Entity(""account"") { [""name""] = ""Contoso"" });
        var batch = new ExecuteMultipleRequest { Settings = new ExecuteMultipleSettings { ContinueOnError = true, ReturnResponses = true }, Requests = new OrganizationRequestCollection() };
        batch.Requests.Add(new CreateRequest { Target = new Entity(""account"") { [""name""] = ""Fabrikam"" } });
        batch.Requests.Add(new CreateRequest { Target = new Entity(""account"", first) { [""name""] = ""Contoso again"" } });
        batch.Requests.Add(new CreateRequest { Target = new Entity(""account"") { [""name""] = ""Northwind"" } });
        var responses = ((ExecuteMultipleResponse)ctx.Service.Execute(batch)).Responses;
        var ids = responses.Where(r => r.Fault == null).Select(r => ((CreateResponse)r.Response).id).ToList();
        ctx.Log(""ids "", first, "","", string.Join("","", ids));
        foreach (var id in ids) ctx.Service.Delete(""account"", id);
        ctx.Service.Delete(""account"", first);", service);

            var ids = ScriptLines(result).Single(l => l.StartsWith("ids ")).Substring(4).Split(',');
            Assert.Equal(3, ids.Length);
            Assert.Equal(ids, TrackedJson(result).Select(e => (string)e["id"]));
            Assert.All(TrackedJson(result), e => Assert.Equal("Create", (string)e["action"]));
        }

        const string CreateContoso = @"
        var id = ctx.Service.Create(new Entity(""account"") { [""name""] = ""Contoso"", [""description""] = ""Key account"" });";

        [Fact]
        public void With_TrackChanges_an_update_first_reads_and_tracks_the_old_values_of_its_columns_only()
        {
            var service = TestTarget.Service();

            var result = RunScript(CreateContoso + @"
        ctx.Service.Update(new Entity(""account"", id) { [""name""] = ""Contoso Ltd"", [""fax""] = ""555-0100"" });
        var read = ctx.Service.Retrieve(""account"", id, new ColumnSet(""name""));
        ctx.Log(""read "", read.GetAttributeValue<string>(""name""), "" description "", read.Contains(""description""));
        ctx.Service.Delete(""account"", id);", service);

            var snapshot = Assert.IsType<RetrieveRequest>(service.Requests[1]);
            Assert.Equal(new[] { "name", "fax" }, snapshot.ColumnSet.Columns);
            Assert.IsType<UpdateRequest>(service.Requests[2]);
            Assert.Contains("read Contoso Ltd description False", ScriptLines(result));
            var update = (JObject)TrackedJson(result)[1];
            Assert.Equal("Update", (string)update["action"]);
            Assert.Equal((string)TrackedJson(result)[0]["id"], (string)update["id"]);
            Assert.True(JToken.DeepEquals(JObject.Parse(@"{ ""name"": ""Contoso"", ""fax"": null }"), update["before"]), update.ToString());
            // The snapshot is a read: writes.json holds the Create, the Update and the Delete only.
            Assert.Equal(new[] { "Create", "Update", "Delete" }, result.Writes.Select(w => w.Message));
        }

        [Fact]
        public void Inside_ExecuteMultiple_only_the_updates_Dataverse_confirmed_keep_their_old_values()
        {
            var service = TestTarget.Service();

            var result = RunScript(CreateContoso + @"
        var batch = new ExecuteMultipleRequest { Settings = new ExecuteMultipleSettings { ContinueOnError = true, ReturnResponses = true }, Requests = new OrganizationRequestCollection() };
        batch.Requests.Add(new UpdateRequest { Target = new Entity(""account"", Guid.NewGuid()) { [""name""] = ""Nobody"" } });
        batch.Requests.Add(new UpdateRequest { Target = new Entity(""account"", id) { [""description""] = ""Lost account"" } });
        var responses = ((ExecuteMultipleResponse)ctx.Service.Execute(batch)).Responses;
        ctx.Log(""faults "", responses.Count(r => r.Fault != null));
        ctx.Service.Delete(""account"", id);", service);

            Assert.Contains("faults 1", ScriptLines(result));
            Assert.DoesNotContain(ScriptLines(result), l => l.StartsWith("Warning"));
            var update = (JObject)TrackedJson(result).Single(e => (string)e["action"] == "Update");
            Assert.Equal((string)TrackedJson(result)[0]["id"], (string)update["id"]);
            Assert.True(JToken.DeepEquals(JObject.Parse(@"{ ""description"": ""Key account"" }"), update["before"]), update.ToString());
        }

        [Fact]
        public void Without_TrackChanges_an_update_is_sent_alone_and_not_tracked()
        {
            var service = TestTarget.Service();

            var result = RunScript(CreateContoso + @"
        ctx.Service.Update(new Entity(""account"", id) { [""name""] = ""Contoso Ltd"" });
        ctx.Service.Delete(""account"", id);", service, trackChanges: false);

            Assert.Equal(new[] { "Create", "Update", "Delete" }, service.Requests.Select(r => r.RequestName));
            Assert.Equal(new[] { "Create" }, TrackedJson(result).Select(e => (string)e["action"]));
        }

        const string CreateThree = @"
        foreach (var name in new[] { ""Contoso"", ""Fabrikam"", ""Northwind"" }) ctx.Log(""id "", ctx.Service.Create(new Entity(""account"") { [""name""] = name }));";

        static string[] LoggedIds(RunResult result) => ScriptLines(result).Where(l => l.StartsWith("id ")).Select(l => l.Substring(3)).ToArray();

        static string[] DeletedIds(RecordingOrganizationService service) =>
            service.Requests.OfType<DeleteRequest>().Select(d => d.Target.Id.ToString()).ToArray();

        [Fact]
        public void DeleteTracked_deletes_every_record_the_run_created_in_reverse_order()
        {
            var service = TestTarget.Service();

            var result = RunScript(CreateThree + @"
        ctx.DeleteTracked();", service);

            var ids = LoggedIds(result);
            Assert.Equal(Enumerable.Reverse(ids), DeletedIds(service));
            Assert.Equal(Enumerable.Reverse(ids).Select(id => "DeleteTracked · deleted account " + id).Concat(new[] { "DeleteTracked · 3 deleted, 0 failed" }),
                ScriptLines(result).Where(l => l.StartsWith("DeleteTracked")));
            Assert.Equal(new[] { "Create", "Create", "Create", "Delete", "Delete", "Delete" }, result.Writes.Select(w => w.Message));
        }

        [Fact]
        public void A_delete_that_fails_does_not_stop_DeleteTracked_and_the_run_fails_naming_the_record()
        {
            var service = TestTarget.Service();
            // Something outside the run (a flow, a colleague) deletes the second record while the script goes on.
            var created = new System.Collections.Generic.List<string>();
            void OutsideDelete(string line)
            {
                if (line.StartsWith("id ")) created.Add(line.Substring(3));
                if (line == "outside delete now") service.Delete("account", Guid.Parse(created[1]));
            }

            var result = RunScript(CreateThree + @"
        ctx.Log(""outside delete now"");
        ctx.DeleteTracked();", service, expected: RunStatus.Failed, onLog: OutsideDelete);

            var ids = LoggedIds(result);
            // The outside delete of the second record, then DeleteTracked's three, the last record first.
            Assert.Equal(new[] { ids[1], ids[2], ids[1], ids[0] }, DeletedIds(service));
            var lines = ScriptLines(result).Where(l => l.StartsWith("DeleteTracked")).ToArray();
            Assert.Equal(4, lines.Length);
            Assert.Equal("DeleteTracked · deleted account " + ids[2], lines[0]);
            Assert.StartsWith("DeleteTracked · account " + ids[1] + " not deleted: ", lines[1]);
            Assert.Equal("DeleteTracked · deleted account " + ids[0], lines[2]);
            Assert.Equal("DeleteTracked · 2 deleted, 1 failed", lines[3]);
            Assert.StartsWith("DeleteTracked: 1 of 3 records not deleted: account " + ids[1] + " (", result.Message);
            Assert.Equal(RunErrorType.Fail, Assert.Single(result.Errors).Type);
        }

        [Fact]
        public void A_record_the_script_deleted_itself_is_left_out_of_DeleteTracked_and_RollbackUpdates()
        {
            var service = TestTarget.Service();

            var result = RunScript(CreateContoso + @"
        ctx.Service.Update(new Entity(""account"", id) { [""name""] = ""Contoso Ltd"" });
        ctx.Service.Delete(""account"", id);
        ctx.RollbackUpdates();
        ctx.DeleteTracked();", service);

            Assert.Single(DeletedIds(service));
            Assert.Equal(new[]
            {
                "RollbackUpdates · nothing to do: this run kept no old values",
                "DeleteTracked · nothing to do: this run created no record"
            }, ScriptLines(result));
        }

        [Fact]
        public void RollbackUpdates_restores_the_old_values_the_last_update_first_without_tracking_its_own_updates()
        {
            var service = TestTarget.Service();

            var result = RunScript(CreateContoso + @"
        ctx.Service.Update(new Entity(""account"", id) { [""name""] = ""Contoso Ltd"" });
        ctx.Service.Update(new Entity(""account"", id) { [""name""] = ""Contoso Group"", [""fax""] = ""555-0100"" });
        ctx.Log(""before rollback "", ctx.Service.Retrieve(""account"", id, new ColumnSet(""name"")).GetAttributeValue<string>(""name""));
        ctx.RollbackUpdates();
        var read = ctx.Service.Retrieve(""account"", id, new ColumnSet(""name"", ""fax"", ""description""));
        ctx.Log(""after rollback "", read.GetAttributeValue<string>(""name""), "" fax "", read.Contains(""fax""), "" "", read.GetAttributeValue<string>(""description""));
        ctx.DeleteTracked();", service);

            var id = (string)TrackedJson(result)[0]["id"];
            Assert.Contains("before rollback Contoso Group", ScriptLines(result));
            Assert.Contains("after rollback Contoso fax False Key account", ScriptLines(result));
            Assert.Equal(new[]
            {
                "RollbackUpdates · restored account " + id + " (name, fax)",
                "RollbackUpdates · restored account " + id + " (name)",
                "RollbackUpdates · 2 restored, 0 failed"
            }, ScriptLines(result).Where(l => l.StartsWith("RollbackUpdates")));
            // The rollback's two updates are sent without reading their old values first, and tracked.json keeps only the run's own.
            var afterSecondRead = service.Requests.Skip(6).Select(r => r.RequestName).ToArray();
            Assert.Equal(new[] { "Update", "Update", "Retrieve", "Delete" }, afterSecondRead);
            Assert.Equal(new[] { "Create", "Update", "Update" }, TrackedJson(result).Select(e => (string)e["action"]));
        }

        [Fact]
        public void DeleteTracked_and_RollbackUpdates_writes_carry_the_bypass_parameters_like_any_write()
        {
            var service = TestTarget.Service();

            RunScript(CreateContoso + @"
        ctx.Service.Update(new Entity(""account"", id) { [""name""] = ""Contoso Ltd"" });
        ctx.RollbackUpdates();
        ctx.DeleteTracked();", service, moreConsts: "    const bool BypassFlows = true; // @host\n");

            var replayed = service.Requests.Skip(3).ToArray();
            Assert.Equal(new[] { "Update", "Delete" }, replayed.Select(r => r.RequestName));
            Assert.All(replayed, r => Assert.Equal(true, r.Parameters["SuppressCallbackRegistrationExpanderJob"]));
        }

        [Fact]
        public void Cancel_stops_DeleteTracked_before_its_next_delete()
        {
            var service = TestTarget.Service();

            var result = RunScript(CreateThree + @"
        ctx.DeleteTracked();", service, expected: RunStatus.Cancelled, cancelWhen: "DeleteTracked · deleted");

            var ids = LoggedIds(result);
            var deleted = DeletedIds(service);
            // The two records Cancel kept go first, so a failed assert leaves nothing behind.
            foreach (var id in ids.Take(2)) service.Delete("account", Guid.Parse(id));
            Assert.Equal(new[] { ids[2] }, deleted);
            Assert.Equal(3, TrackedJson(result).Count);
        }

        [Fact]
        public void Creates_inside_ExecuteTransaction_are_tracked_and_a_transaction_that_faults_tracks_nothing()
        {
            var service = TestTarget.Service();

            var result = RunScript(@"
        var ok = new ExecuteTransactionRequest { ReturnResponses = true, Requests = new OrganizationRequestCollection() };
        ok.Requests.Add(new CreateRequest { Target = new Entity(""account"") { [""name""] = ""Contoso"" } });
        ok.Requests.Add(new CreateRequest { Target = new Entity(""account"") { [""name""] = ""Fabrikam"" } });
        foreach (CreateResponse created in ((ExecuteTransactionResponse)ctx.Service.Execute(ok)).Responses) ctx.Log(""id "", created.id);
        var failing = new ExecuteTransactionRequest { ReturnResponses = true, Requests = new OrganizationRequestCollection() };
        failing.Requests.Add(new CreateRequest { Target = new Entity(""account"") { [""name""] = ""Northwind"" } });
        failing.Requests.Add(new DeleteRequest { Target = new EntityReference(""account"", Guid.NewGuid()) });
        try { ctx.Service.Execute(failing); } catch (Exception) { ctx.Log(""transaction refused""); }
        ctx.DeleteTracked();", service);

            Assert.Contains("transaction refused", ScriptLines(result));
            Assert.Equal(LoggedIds(result), TrackedJson(result).Select(e => (string)e["id"]));
            // The refused transaction is one request to the service; its inner Delete is not listed on its own.
            Assert.Equal(Enumerable.Reverse(LoggedIds(result)), DeletedIds(service));
        }

        [Fact]
        public void In_DryRun_nothing_is_tracked_and_DeleteTracked_and_RollbackUpdates_send_nothing()
        {
            var service = TestTarget.Service();

            var result = RunScript(CreateContoso + @"
        ctx.Service.Update(new Entity(""account"", id) { [""name""] = ""Contoso Ltd"" });
        ctx.RollbackUpdates();
        ctx.DeleteTracked();", service, dryRun: true);

            Assert.Empty(service.Requests);
            Assert.Empty(TrackedJson(result));
            Assert.Equal(new[]
            {
                "RollbackUpdates · nothing to do: this run kept no old values (DryRun writes nothing)",
                "DeleteTracked · nothing to do: this run created no record (DryRun writes nothing)"
            }, ScriptLines(result).Where(l => !l.StartsWith("[dry-run]")));
        }

        [Fact]
        public void Creates_inside_ExecuteMultiple_without_responses_are_not_tracked_and_the_log_says_so()
        {
            var service = TestTarget.Service();

            var result = RunScript(@"
        var batch = new ExecuteMultipleRequest { Settings = new ExecuteMultipleSettings { ContinueOnError = false, ReturnResponses = false }, Requests = new OrganizationRequestCollection() };
        var id = Guid.NewGuid();
        batch.Requests.Add(new CreateRequest { Target = new Entity(""account"", id) { [""name""] = ""Fabrikam"" } });
        ctx.Service.Execute(batch);
        ctx.Service.Delete(""account"", id);", service);

            Assert.Empty(TrackedJson(result));
            Assert.Contains("Warning: 1 create inside ExecuteMultiple came back without its id (ReturnResponses is off), so DeleteTracked can't delete it.", ScriptLines(result));
        }

        [Fact]
        public void An_upsert_that_creates_its_record_is_tracked_and_one_that_updates_is_not()
        {
            var service = TestTarget.Service();

            var result = RunScript(@"
        var id = Guid.NewGuid();
        var created = (UpsertResponse)ctx.Service.Execute(new UpsertRequest { Target = new Entity(""account"", id) { [""name""] = ""Contoso"" } });
        var updated = (UpsertResponse)ctx.Service.Execute(new UpsertRequest { Target = new Entity(""account"", id) { [""name""] = ""Contoso Ltd"" } });
        ctx.Log(""created "", created.RecordCreated, "" "", created.Target.Id == id, "" updated "", updated.RecordCreated);
        ctx.Log(""id "", id);
        ctx.DeleteTracked();", service, trackChanges: false);

            Assert.Contains("created True True updated False", ScriptLines(result));
            var id = ScriptLines(result).Single(l => l.StartsWith("id ")).Substring(3);
            var created = (JObject)TrackedJson(result).First;
            Assert.Equal("Create", (string)created["action"]);
            Assert.Equal("account", (string)created["logicalName"]);
            Assert.Equal(id, (string)created["id"]);
            Assert.Single(TrackedJson(result), e => (string)e["action"] == "Create");
            var delete = Assert.IsType<DeleteRequest>(service.Requests.Last());
            Assert.Equal(id, delete.Target.Id.ToString());
        }

        [Fact]
        public void With_TrackChanges_an_upsert_that_updates_keeps_the_old_values_and_RollbackUpdates_restores_them()
        {
            var service = TestTarget.Service();

            var result = RunScript(CreateContoso + @"
        ctx.Service.Execute(new UpsertRequest { Target = new Entity(""account"", id) { [""name""] = ""Contoso Ltd"", [""fax""] = ""555-0100"" } });
        ctx.RollbackUpdates();
        var read = ctx.Service.Retrieve(""account"", id, new ColumnSet(""name"", ""fax""));
        ctx.Log(""after rollback "", read.GetAttributeValue<string>(""name""), "" fax "", read.Contains(""fax""));
        ctx.DeleteTracked();", service);

            var snapshot = Assert.IsType<RetrieveRequest>(service.Requests[1]);
            Assert.Equal(new[] { "name", "fax" }, snapshot.ColumnSet.Columns);
            Assert.IsType<UpsertRequest>(service.Requests[2]);
            var update = (JObject)TrackedJson(result)[1];
            Assert.Equal("Update", (string)update["action"]);
            Assert.True(JToken.DeepEquals(JObject.Parse(@"{ ""name"": ""Contoso"", ""fax"": null }"), update["before"]), update.ToString());
            Assert.Contains("after rollback Contoso fax False", ScriptLines(result));
            Assert.DoesNotContain(ScriptLines(result), l => l.StartsWith("Warning"));
        }

        [Fact]
        public void With_TrackChanges_an_upsert_that_creates_is_tracked_as_a_create_without_a_warning()
        {
            var service = TestTarget.Service();

            var result = RunScript(@"
        ctx.Service.Execute(new UpsertRequest { Target = new Entity(""account"", Guid.NewGuid()) { [""name""] = ""Contoso"" } });
        ctx.DeleteTracked();", service);

            Assert.Equal(new[] { "Create" }, TrackedJson(result).Select(e => (string)e["action"]));
            Assert.DoesNotContain(ScriptLines(result), l => l.StartsWith("Warning"));
            Assert.Single(DeletedIds(service));
        }

        [Fact]
        public void A_retrieve_returns_the_primary_id_column_like_Dataverse()
        {
            var result = RunScript(CreateContoso + @"
        var read = ctx.Service.Retrieve(""account"", id, new ColumnSet(""name""));
        ctx.Log(""accountid "", read.GetAttributeValue<Guid>(""accountid"") == id, "" columns "", read.Attributes.Count);
        ctx.Service.Delete(""account"", id);", TestTarget.Service());

            Assert.Contains("accountid True columns 2", ScriptLines(result));
        }
    }
}
