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
    // Spec 6.5 (DryRun), 7.2 (classification), 9 (writes.json), 8.4 (run.json dryRun, writes) through ScriptHost.Run.
    // Every script deletes what it really creates, so the same tests can run against a real environment.
    public class ScriptHostDryRunTests : IDisposable
    {
        readonly string _repo = Path.Combine(Path.GetTempPath(), "XrmRunTests", Guid.NewGuid().ToString("N"));

        public ScriptHostDryRunTests() => Directory.CreateDirectory(_repo);

        public void Dispose() => Directory.Delete(_repo, true);

        /// <param name="policy">The connection's policy; null for a run given none (Other's defaults).</param>
        RunResult RunScript(string body, RecordingOrganizationService service, bool? dryRun = null, LayerAPolicy policy = null)
        {
            var dryRunConst = dryRun == null ? "" : "    const bool DryRun = " + (dryRun.Value ? "true" : "false") + "; // @host\n";
            var source = "using System;\nusing System.Linq;\nusing Microsoft.Xrm.Sdk;\nusing Microsoft.Xrm.Sdk.Messages;\nusing Microsoft.Xrm.Sdk.Query;\nusing Microsoft.Crm.Sdk.Messages;\nusing XrmRun;\n"
                + "public class S : IScript\n{\n    " + TestScripts.TargetDev + "\n" + dryRunConst + "    public void Run(Ctx ctx)\n    {\n" + body + "\n    }\n}";
            var request = new RunRequest(source, _repo) { Alias = "dev", Service = service };
            if (policy != null) request.Policy = policy;
            var result = ScriptHost.Run(request);
            Assert.True(result.Status == RunStatus.Success, result.Summary() + string.Join(" | ", result.CompileErrors));
            return result;
        }

        static string[] ScriptLines(RunResult result) => result.Log.Skip(1).ToArray();

        static JObject RunJson(RunResult result) => JObject.Parse(File.ReadAllText(Path.Combine(result.RunFolder, "run.json")));

        static JArray WritesJson(RunResult result) => JArray.Parse(File.ReadAllText(Path.Combine(result.RunFolder, "writes.json")));

        static void AssertCounts(RunResult result, bool dryRun, int real, int simulated)
        {
            var run = RunJson(result);
            Assert.Equal(dryRun, (bool)run["dryRun"]);
            Assert.Equal(real, (int)run["writes"]["real"]);
            Assert.Equal(simulated, (int)run["writes"]["simulated"]);
        }

        const string AccountQuery = "new QueryExpression(\"account\") { ColumnSet = new ColumnSet(\"name\"), TopCount = 1 }";

        [Fact]
        public void DryRun_is_on_by_default_sends_only_reads_and_gives_a_create_a_new_id()
        {
            var service = TestTarget.Service();

            var result = RunScript(@"
        ctx.Service.RetrieveMultiple(" + AccountQuery + @");
        var account = new Entity(""account"");
        account[""name""] = ""Contoso"";
        var id = ctx.Service.Create(account);
        ctx.Log(""id "", id);
        ctx.Service.Update(new Entity(""account"", id) { [""name""] = ""Contoso Ltd"" });
        ctx.Service.Associate(""account"", id, new Relationship(""account_primary_contact""), new EntityReferenceCollection { new EntityReference(""contact"", Guid.NewGuid()) });
        ctx.Service.Delete(""account"", id);", service);

            Assert.IsType<RetrieveMultipleRequest>(Assert.Single(service.Requests));
            var idLine = ScriptLines(result).Single(l => l.StartsWith("id "));
            var id = Guid.Parse(idLine.Substring(3));
            Assert.NotEqual(Guid.Empty, id);
            Assert.Equal(new[]
            {
                "[dry-run] Create account " + id + " (DataWrite)",
                idLine,
                "[dry-run] Update account " + id + " (DataWrite)",
                "[dry-run] Associate account " + id + " (DataWrite)",
                "[dry-run] Delete account " + id + " (DataWrite)"
            }, ScriptLines(result));
            Assert.True(result.DryRun);
            AssertCounts(result, dryRun: true, real: 0, simulated: 4);
        }

        [Fact]
        public void Writes_json_lists_each_simulated_write_with_its_category_and_target()
        {
            var result = RunScript(@"
        var id = ctx.Service.Create(new Entity(""account""));
        ctx.Service.Execute(new SetStateRequest { EntityMoniker = new EntityReference(""account"", id), State = new OptionSetValue(1), Status = new OptionSetValue(2) });
        ctx.Log(""id "", id);", TestTarget.Service());

            var id = ScriptLines(result).Single(l => l.StartsWith("id ")).Substring(3);
            var writes = WritesJson(result);
            Assert.Equal(2, writes.Count);
            Assert.Equal(new[] { "message", "category", "target", "simulated", "runAs", "parameters" }, ((JObject)writes[0]).Properties().Select(p => p.Name));
            Assert.Equal("Create", (string)writes[0]["message"]);
            Assert.Equal("DataWrite", (string)writes[0]["category"]);
            Assert.Equal("account", (string)writes[0]["target"]["logicalName"]);
            Assert.Equal(id, (string)writes[0]["target"]["id"]);
            Assert.True((bool)writes[0]["simulated"]);
            Assert.Equal("SetState", (string)writes[1]["message"]);
            Assert.Equal(JTokenType.Null, writes[1]["target"].Type); // SetState names its record in EntityMoniker, not Target
        }

        [Fact]
        public void A_simulated_create_returns_the_id_the_script_chose()
        {
            var result = RunScript(@"
        var chosen = new Guid(""5a1e0000-0000-0000-0000-00000000c0de"");
        ctx.Log(""same "", ctx.Service.Create(new Entity(""account"", chosen)) == chosen);", TestTarget.Service());

            Assert.Contains("same True", ScriptLines(result));
        }

        [Fact]
        public void A_simulated_request_returns_its_own_response_type()
        {
            var service = TestTarget.Service();

            var result = RunScript(@"
        var assign = (AssignResponse)ctx.Service.Execute(new AssignRequest { Target = new EntityReference(""account"", Guid.NewGuid()), Assignee = new EntityReference(""systemuser"", Guid.NewGuid()) });
        ctx.Log(""assign "", assign.ResponseName);
        var merge = (MergeResponse)ctx.Service.Execute(new MergeRequest { Target = new EntityReference(""account"", Guid.NewGuid()), SubordinateId = Guid.NewGuid() });
        ctx.Log(""merge "", merge.ResponseName);", service);

            Assert.Empty(service.Requests);
            Assert.Contains("assign Assign", ScriptLines(result));
            Assert.Contains("merge Merge", ScriptLines(result));
        }

        [Fact]
        public void An_unknown_message_is_not_sent_in_DryRun_and_gets_an_empty_response()
        {
            var service = TestTarget.Service();
            // A confirmed Dev connection: Unknown = Allow for manual runs (spec 7.4), so DryRun decides.
            var dev = LayerAPolicy.Defaults(EnvironmentTag.Dev);
            dev.TagConfirmed = true;

            var result = RunScript(@"
        var response = ctx.Service.Execute(new OrganizationRequest(""contoso_RecalculateEverything""));
        ctx.Log(""results "", response.Results.Count);", service, policy: dev);

            Assert.Empty(service.Requests);
            Assert.Equal(new[] { "[dry-run] contoso_RecalculateEverything (Unknown)", "results 0" }, ScriptLines(result));
            var write = (JObject)Assert.Single(WritesJson(result));
            Assert.Equal("Unknown", (string)write["category"]);
            AssertCounts(result, dryRun: true, real: 0, simulated: 1);
        }

        // With DryRun off, on a connection whose policy is Other's defaults (a run given no policy): Unknown = Deny for manual
        // runs (spec 7.4), so an Unknown message ends the run Blocked before it leaves.
        RunResult RunReal(string body, RecordingOrganizationService service)
        {
            var source = "using System;\nusing Microsoft.Xrm.Sdk;\nusing Microsoft.Xrm.Sdk.Messages;\nusing Microsoft.Xrm.Sdk.Query;\nusing XrmRun;\n"
                + "public class S : IScript\n{\n    " + TestScripts.TargetDev + "\n    const bool DryRun = false; // @host\n    public void Run(Ctx ctx)\n    {\n" + body + "\n    }\n}";
            return ScriptHost.Run(new RunRequest(source, _repo) { Alias = "dev", Service = service });
        }

        const string UnknownRule = "Unknown = Deny for manual runs";

        [Fact]
        public void An_unknown_message_on_an_Other_connection_is_Blocked_before_it_is_sent()
        {
            var service = TestTarget.Service();

            var result = RunReal(@"
        ctx.Log(""before"");
        ctx.Service.Execute(new OrganizationRequest(""contoso_RecalculateEverything""));
        ctx.Log(""after"");", service);

            Assert.Equal(RunStatus.Blocked, result.Status);
            Assert.Empty(service.Requests);
            Assert.Contains("before", result.Log);
            Assert.DoesNotContain("after", result.Log);
            Assert.Equal(UnknownRule + ": contoso_RecalculateEverything.", result.Message);
            Assert.Contains("Rule: " + UnknownRule, result.Log);
            Assert.Equal(
                JToken.Parse("{ \"layer\": \"A\", \"rule\": \"" + UnknownRule + "\", \"category\": \"Unknown\", \"request\": \"contoso_RecalculateEverything\" }"),
                RunJson(result)["blocked"]);
            Assert.Empty(WritesJson(result));
        }

        [Fact]
        public void A_script_that_catches_the_block_stays_Blocked_and_sends_nothing_more()
        {
            var service = TestTarget.Service();

            var result = RunReal(@"
        try { ctx.Service.Execute(new OrganizationRequest(""contoso_RecalculateEverything"") { [""Target""] = new EntityReference(""account"", new Guid(""5a1e0000-0000-0000-0000-00000000c0de"")) }); }
        catch (Exception) { ctx.Log(""caught""); }
        try { ctx.Service.Create(new Entity(""account"")); } catch (Exception) { }", service);

            Assert.Equal(RunStatus.Blocked, result.Status);
            Assert.Empty(service.Requests);
            Assert.Equal("contoso_RecalculateEverything account 5a1e0000-0000-0000-0000-00000000c0de", (string)RunJson(result)["blocked"]["request"]);
        }

        [Fact]
        public void A_batch_holding_an_unknown_message_with_DryRun_false_is_Blocked_whole()
        {
            var service = TestTarget.Service();

            var result = RunReal(@"
        ctx.Service.Execute(new ExecuteMultipleRequest
        {
            Settings = new ExecuteMultipleSettings { ReturnResponses = true },
            Requests = new OrganizationRequestCollection { new CreateRequest { Target = new Entity(""account"") }, new OrganizationRequest(""contoso_RecalculateEverything"") }
        });", service);

            Assert.Equal(RunStatus.Blocked, result.Status);
            Assert.Empty(service.Requests);
            Assert.Equal("contoso_RecalculateEverything inside ExecuteMultiple", (string)RunJson(result)["blocked"]["request"]);
        }

        [Fact]
        public void Writes_json_lists_each_write_as_soon_as_it_completes()
        {
            JArray seen = null;
            var source = "using Microsoft.Xrm.Sdk;\nusing XrmRun;\npublic class S : IScript\n{\n    " + TestScripts.TargetDev + "\n"
                + "    public void Run(Ctx ctx)\n    {\n        ctx.Service.Create(new Entity(\"account\"));\n        ctx.Log(\"after create\");\n        ctx.Service.Create(new Entity(\"contact\"));\n    }\n}";

            var result = ScriptHost.Run(new RunRequest(source, _repo)
            {
                Alias = "dev",
                Service = TestTarget.Service(),
                OnLog = line =>
                {
                    if (line != "after create") return;
                    var folder = Directory.GetDirectories(Path.Combine(_repo, ".xrmrun", "runs", "Untitled")).Single();
                    Assert.False(File.Exists(Path.Combine(folder, "run.json")), "the run has not ended yet");
                    using (var reader = new StreamReader(new FileStream(Path.Combine(folder, "writes.json"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite)))
                        seen = JArray.Parse(reader.ReadToEnd());
                }
            });

            Assert.Equal(RunStatus.Success, result.Status);
            Assert.Equal("account", (string)Assert.Single(seen)["target"]["logicalName"]);
            Assert.Equal(new[] { "account", "contact" }, WritesJson(result).Select(w => (string)w["target"]["logicalName"]));
        }

        [Fact]
        public void DryRun_false_sends_the_named_write_requests()
        {
            var service = TestTarget.Service();

            var result = RunScript(@"
        var account = new Entity(""account"");
        account[""name""] = ""Contoso"";
        var id = ctx.Service.Create(account);
        ctx.Service.Update(new Entity(""account"", id) { [""name""] = ""Contoso Ltd"" });
        var read = ctx.Service.Retrieve(""account"", id, new ColumnSet(""name""));
        ctx.Log(""name "", read[""name""]);
        ctx.Service.Delete(""account"", id);", service, dryRun: false);

            // TrackChanges is on by default: the Update's old values are read first (spec 6.6).
            Assert.Equal(new[] { typeof(CreateRequest), typeof(RetrieveRequest), typeof(UpdateRequest), typeof(RetrieveRequest), typeof(DeleteRequest) }, service.Requests.Select(r => r.GetType()));
            Assert.Equal(new[] { "name Contoso Ltd" }, ScriptLines(result));
            Assert.False(result.DryRun);
            AssertCounts(result, dryRun: false, real: 3, simulated: 0);
            var create = WritesJson(result)[0];
            Assert.False((bool)create["simulated"]);
            Assert.Equal(((CreateRequest)service.Requests[0]).Target.LogicalName, (string)create["target"]["logicalName"]);
            Assert.NotEqual(Guid.Empty.ToString(), (string)create["target"]["id"]);
        }

        [Fact]
        public void A_write_the_service_refuses_is_not_counted()
        {
            var service = TestTarget.Service();
            var source = "using Microsoft.Xrm.Sdk;\nusing XrmRun;\npublic class S : IScript\n{\n    " + TestScripts.TargetDev + "\n    const bool DryRun = false; // @host\n    public void Run(Ctx ctx) { ctx.Service.Update(new Entity(\"account\")); }\n}";

            var result = ScriptHost.Run(new RunRequest(source, _repo) { Alias = "dev", Service = service });

            Assert.Equal(RunStatus.Failed, result.Status);
            Assert.IsType<UpdateRequest>(Assert.Single(service.Requests));
            Assert.Empty(WritesJson(result));
            AssertCounts(result, dryRun: false, real: 0, simulated: 0);
        }

        [Fact]
        public void A_run_without_writes_still_writes_an_empty_writes_json_and_zero_counts()
        {
            var result = RunScript("        ctx.Log(\"nothing\");", TestTarget.Service());

            Assert.Empty(WritesJson(result));
            AssertCounts(result, dryRun: true, real: 0, simulated: 0);
            Assert.Equal("Success", result.Summary());
        }

        const string MixedBatch = @"
        var batch = new ExecuteMultipleRequest
        {
            Settings = new ExecuteMultipleSettings { ContinueOnError = false, ReturnResponses = true },
            Requests = new OrganizationRequestCollection
            {
                new CreateRequest { Target = new Entity(""account"") { [""name""] = ""Contoso batch"" } },
                new RetrieveMultipleRequest { Query = " + AccountQuery + @" }
            }
        };
        var response = (ExecuteMultipleResponse)ctx.Service.Execute(batch);
        var id = ((CreateResponse)response.Responses.Single(r => r.RequestIndex == 0).Response).id;
        ctx.Log(""responses "", response.Responses.Count, "" faulted "", response.IsFaulted, "" read "", response.Responses.Single(r => r.RequestIndex == 1).Response is RetrieveMultipleResponse);
        ctx.Service.Delete(""account"", id);";

        [Fact]
        public void ExecuteMultiple_in_DryRun_sends_its_reads_and_simulates_its_writes()
        {
            var service = TestTarget.Service();

            var result = RunScript(MixedBatch, service);

            Assert.IsType<RetrieveMultipleRequest>(Assert.Single(service.Requests));
            Assert.Contains("responses 2 faulted False read True", ScriptLines(result));
            Assert.Equal(new[] { "Create", "Delete" }, WritesJson(result).Select(w => (string)w["message"]));
            AssertCounts(result, dryRun: true, real: 0, simulated: 2);
        }

        [Fact]
        public void ExecuteMultiple_with_DryRun_false_is_sent_as_one_request()
        {
            var service = TestTarget.Service();

            var result = RunScript(MixedBatch, service, dryRun: false);

            Assert.Equal(new[] { typeof(ExecuteMultipleRequest), typeof(DeleteRequest) }, service.Requests.Select(r => r.GetType()));
            Assert.Contains("responses 2 faulted False read True", ScriptLines(result));
            Assert.Equal(new[] { "Create", "Delete" }, WritesJson(result).Select(w => (string)w["message"]));
            AssertCounts(result, dryRun: false, real: 2, simulated: 0);
        }

        [Fact]
        public void A_batch_of_reads_in_DryRun_is_sent_as_is()
        {
            var service = TestTarget.Service();

            RunScript(@"
        ctx.Service.Execute(new ExecuteMultipleRequest
        {
            Settings = new ExecuteMultipleSettings { ContinueOnError = false, ReturnResponses = true },
            Requests = new OrganizationRequestCollection { new RetrieveMultipleRequest { Query = " + AccountQuery + @" } }
        });", service);

            Assert.IsType<ExecuteMultipleRequest>(Assert.Single(service.Requests));
        }

        RunResult RunExpectingFailure(string body, RecordingOrganizationService service, bool dryRun)
        {
            var source = "using System;\nusing Microsoft.Xrm.Sdk;\nusing Microsoft.Xrm.Sdk.Messages;\nusing Microsoft.Xrm.Sdk.Query;\nusing XrmRun;\n"
                + "public class S : IScript\n{\n    " + TestScripts.TargetDev + "\n    const bool DryRun = " + (dryRun ? "true" : "false") + "; // @host\n    public void Run(Ctx ctx)\n    {\n" + body + "\n    }\n}";
            var result = ScriptHost.Run(new RunRequest(source, _repo) { Alias = "dev", Service = service });
            Assert.Equal(RunStatus.Failed, result.Status);
            return result;
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void ExecuteMultiple_without_settings_fails_in_both_modes(bool dryRun)
        {
            var service = TestTarget.Service();

            var result = RunExpectingFailure(@"
        ctx.Service.Execute(new ExecuteMultipleRequest { Requests = new OrganizationRequestCollection { new CreateRequest { Target = new Entity(""account"") } } });", service, dryRun);

            Assert.Contains("Settings", result.Message);
            Assert.Empty(WritesJson(result));
        }

        [Fact]
        public void A_batch_inside_a_batch_is_not_sent_in_DryRun_even_if_it_only_reads()
        {
            var service = TestTarget.Service();

            RunExpectingFailure(@"
        var nested = new ExecuteMultipleRequest
        {
            Settings = new ExecuteMultipleSettings { ReturnResponses = true },
            Requests = new OrganizationRequestCollection { new RetrieveMultipleRequest { Query = " + AccountQuery + @" } }
        };
        ctx.Service.Execute(new ExecuteMultipleRequest
        {
            Settings = new ExecuteMultipleSettings { ReturnResponses = true },
            Requests = new OrganizationRequestCollection { new CreateRequest { Target = new Entity(""account"") }, nested }
        });", service, dryRun: true);

            Assert.Empty(service.Requests);
        }

        [Fact]
        public void A_real_create_in_a_batch_without_responses_has_no_id_in_writes_json()
        {
            var service = TestTarget.Service();

            var result = RunScript(@"
        ctx.Service.Execute(new ExecuteMultipleRequest
        {
            Settings = new ExecuteMultipleSettings { ReturnResponses = false },
            Requests = new OrganizationRequestCollection { new CreateRequest { Target = new Entity(""account"") { [""name""] = ""Contoso batch"" } } }
        });
        foreach (var account in ctx.Service.RetrieveMultiple(new QueryExpression(""account"") { Criteria = { Conditions = { new ConditionExpression(""name"", ConditionOperator.Equal, ""Contoso batch"") } } }).Entities)
            ctx.Service.Delete(""account"", account.Id);", service, dryRun: false);

            var create = WritesJson(result)[0];
            Assert.Equal("Create", (string)create["message"]);
            Assert.Equal("account", (string)create["target"]["logicalName"]);
            Assert.Equal(JTokenType.Null, create["target"]["id"].Type);
        }

        const string MixedTransaction = @"
        var response = (ExecuteTransactionResponse)ctx.Service.Execute(new ExecuteTransactionRequest
        {
            ReturnResponses = true,
            Requests = new OrganizationRequestCollection
            {
                new RetrieveMultipleRequest { Query = " + AccountQuery + @" },
                new CreateRequest { Target = new Entity(""account"") { [""name""] = ""Contoso transaction"" } }
            }
        });
        var id = ((CreateResponse)response.Responses[1]).id;
        ctx.Log(""responses "", response.Responses.Count, "" read "", response.Responses[0] is RetrieveMultipleResponse);
        ctx.Service.Delete(""account"", id);";

        [Fact]
        public void ExecuteTransaction_in_DryRun_sends_its_reads_and_simulates_its_writes()
        {
            var service = TestTarget.Service();

            var result = RunScript(MixedTransaction, service);

            Assert.IsType<RetrieveMultipleRequest>(Assert.Single(service.Requests));
            Assert.Contains("responses 2 read True", ScriptLines(result));
            AssertCounts(result, dryRun: true, real: 0, simulated: 2);
        }

        [Fact]
        public void ExecuteTransaction_with_DryRun_false_is_sent_as_one_request()
        {
            var service = TestTarget.Service();

            var result = RunScript(MixedTransaction, service, dryRun: false);

            Assert.Equal(new[] { typeof(ExecuteTransactionRequest), typeof(DeleteRequest) }, service.Requests.Select(r => r.GetType()));
            Assert.Contains("responses 2 read True", ScriptLines(result));
            AssertCounts(result, dryRun: false, real: 2, simulated: 0);
        }
    }
}
