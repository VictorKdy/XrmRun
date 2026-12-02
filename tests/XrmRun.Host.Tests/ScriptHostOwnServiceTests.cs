using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using XrmRun.Core;
using XrmRun.Host.Fake;
using Xunit;

namespace XrmRun.Host.Tests
{
    // Spec 6.4: with no service handed over, a run opens its own instance (the first way that gives one), sets CallerId on it only,
    // and disposes it once nothing of the run can use it; when no way gives one, the run fails with the request's reason.
    public class ScriptHostOwnServiceTests : IDisposable
    {
        const string ManagerId = "7c1e9a40-2b5d-4f0e-9d33-0a8b6e21f4c7";
        const string NoOwnService = "This connection type can't give XrmRun its own service; reconnect with OAuth.";

        readonly string _repo = Path.Combine(Path.GetTempPath(), "XrmRunTests", Guid.NewGuid().ToString("N"));

        public ScriptHostOwnServiceTests() => Directory.CreateDirectory(_repo);

        public void Dispose()
        {
            // A surviving script may still hold a file of the run folder for a moment.
            try { Directory.Delete(_repo, true); }
            catch (IOException) { }
        }

        const string Usings = "using System;\nusing Microsoft.Xrm.Sdk;\nusing Microsoft.Xrm.Sdk.Query;\nusing XrmRun;\n";

        static string Script(string body, string runAs = "", string targetEnv = "dev") =>
            Usings + "public class S : IScript\n{\n"
            + "    const string TargetEnv = \"" + targetEnv + "\"; // @host\n"
            + "    const bool DryRun = false; // @host\n"
            + "    const string RunAs = \"" + runAs + "\"; // @host type=user\n"
            + "    [Step(1, \"Act\")] public void Act(Ctx ctx) { " + body + " }\n}";

        const string CreateReadDelete =
            "var id = ctx.Service.Create(new Entity(\"account\") { [\"name\"] = \"Contoso\" }); ctx.Service.Retrieve(\"account\", id, new ColumnSet(\"name\")); ctx.Service.Delete(\"account\", id);";

        // Each way is labelled after its place: "way 1", "way 2"...
        RunRequest Request(string source, params Func<IOrganizationService>[] ways) =>
            Request(source, ways.Select((open, i) => new OwnServiceWay("way " + (i + 1), open)).ToArray());

        RunRequest Request(string source, params OwnServiceWay[] ways)
        {
            var policy = LayerAPolicy.Defaults(EnvironmentTag.Dev);
            policy.TagConfirmed = true;
            return new RunRequest(source, _repo) { Alias = "dev", Policy = policy, OwnService = ways, NoServiceReason = NoOwnService };
        }

        [Fact]
        public void Runs_on_the_first_way_that_gives_a_service_and_disposes_it_when_the_run_ends()
        {
            var own = new DisposableService(TestTarget.Service());
            var unused = new DisposableService(TestTarget.Service());

            var result = ScriptHost.Run(Request(Script(CreateReadDelete),
                () => throw new InvalidOperationException("Clone is for OAuth connections only."), () => null, () => own, () => unused));

            Assert.Equal(RunStatus.Success, result.Status);
            Assert.Equal(3, own.Recording.Requests.Count);
            Assert.Empty(unused.Recording.Requests);
            Assert.True(own.Disposed);
            Assert.False(unused.Disposed);
            Assert.Contains("XrmRun could not open a service of its own this way: InvalidOperationException: Clone is for OAuth connections only.", result.Log);
        }

        [Fact]
        public void Logs_the_way_that_opened_the_own_service_and_how_long_it_took()
        {
            var own = new DisposableService(TestTarget.Service());

            var result = ScriptHost.Run(Request(Script(CreateReadDelete),
                new OwnServiceWay("Clone of the connection", () => null),
                new OwnServiceWay("new client from a copy of the connection", () => own)));

            Assert.Equal(RunStatus.Success, result.Status);
            var opened = Assert.Single(result.Log, line => line.StartsWith("Own service: ", StringComparison.Ordinal));
            Assert.Matches(@"^Own service: new client from a copy of the connection, opened in \d+\.\d s$", opened);
        }

        [Fact]
        public void Fails_with_the_request_s_reason_when_no_way_gives_a_service()
        {
            var result = ScriptHost.Run(Request(Script(CreateReadDelete), () => null, () => throw new InvalidOperationException("SDK login control.")));

            Assert.Equal(RunStatus.Failed, result.Status);
            Assert.Equal(NoOwnService, result.Message);
            Assert.Empty(result.Writes);
            Assert.DoesNotContain(result.Log, line => line.StartsWith("Own service: ", StringComparison.Ordinal));
        }

        [Fact]
        public void A_run_blocked_by_its_TargetEnv_opens_no_service()
        {
            var opened = 0;

            var result = ScriptHost.Run(Request(Script(CreateReadDelete, targetEnv: "prod"), () => { opened++; return new DisposableService(TestTarget.Service()); }));

            Assert.Equal(RunStatus.Blocked, result.Status);
            Assert.Equal(0, opened);
        }

        [Fact]
        public void RunAs_sets_CallerId_on_the_run_s_own_service_and_puts_it_back_when_the_run_ends()
        {
            var own = new DisposableService(new RecordingOrganizationService(new InMemoryOrganizationService().AddSampleUsers()));
            var result = ScriptHost.Run(Request(Script(CreateReadDelete, runAs: "manager.test@contoso.com"), () => own));

            Assert.Equal(RunStatus.Success, result.Status);
            Assert.Contains(new Guid(ManagerId), own.Recording.Callers);
            Assert.Equal(Guid.Empty, own.Recording.CallerId);
            Assert.True(own.Disposed);
        }

        // Spec 4.6, 6.4: each run of a series is a run of its own, which opens its own service after its checks and disposes it.
        [Fact]
        public void Each_run_of_a_series_opens_its_own_service_and_disposes_it()
        {
            var source = Usings + "[Scenario(\"EU\", \"Region=EU\")]\n[Scenario(\"US\", \"Region=US\")]\npublic class S : IScript\n{\n"
                + "    const string TargetEnv = \"dev\"; // @host\n"
                + "    const bool DryRun = false; // @host\n"
                + "    const string Region = \"AP\"; // @param\n"
                + "    [Step(1, \"Act\")] public void Act(Ctx ctx) { ctx.Log(\"region \", Region); " + CreateReadDelete + " }\n}";
            var opened = new System.Collections.Generic.List<DisposableService>();
            var request = Request(source, () =>
            {
                var own = new DisposableService(TestTarget.Service());
                opened.Add(own);
                return own;
            });

            var series = ScriptHost.RunSeries(request);

            Assert.Equal(new[] { RunStatus.Success, RunStatus.Success }, series.Runs.Select(r => r.Result.Status));
            Assert.Equal(2, opened.Count);
            Assert.All(opened, own => Assert.Equal(3, own.Recording.Requests.Count));
            Assert.All(opened, own => Assert.True(own.Disposed));
            Assert.All(series.Runs, r => Assert.Single(r.Result.Log, line => line.StartsWith("Own service: way 1, opened in ", StringComparison.Ordinal)));
        }

        // Spec 6.7: a script that survives a Force stop keeps its thread; the run's own service is disposed only once it ended.
        [Fact]
        public async Task The_own_service_is_disposed_only_once_a_script_that_survived_Force_stop_ended()
        {
            var own = new DisposableService(TestTarget.Service());
            var gate = new ReleaseGate();
            var cancel = new RunCancel(TimeSpan.FromMilliseconds(100));
            cancel.ForceStopAvailable += () => cancel.ForceStop();
            var ended = new ManualResetEventSlim();
            cancel.SurvivingScriptEnded += ended.Set;
            var request = Request(Script("long n = 0; try { ctx.Log(\"cancel now\"); while (true) n++; } finally { " + gate.Wait + " }"), () => own);
            request.Cancel = cancel;
            request.OnLog = line => { if (line == "cancel now") cancel.Cancel(); };

            var run = Task.Run(() => ScriptHost.Run(request));
            Assert.Same(run, await Task.WhenAny(run, Task.Delay(TestTiming.Hung)));

            Assert.Equal(RunStatus.Cancelled, (await run).Status);
            Assert.True(cancel.IsScriptSurviving);
            Assert.False(own.Disposed);
            gate.Open();
            Assert.True(ended.Wait(TestTiming.Hung), "The surviving script did not end.");
            Assert.True(TestTiming.Eventually(() => own.Disposed), "The own service was not disposed.");
        }

        // A run's own instance as the Plugin gives it: it takes CallerId, and the run disposes it.
        sealed class DisposableService : ICallerIdService, IDisposable
        {
            public DisposableService(RecordingOrganizationService recording) => Recording = recording;

            public RecordingOrganizationService Recording { get; }
            public bool Disposed => Volatile.Read(ref _disposed) == 1;
            int _disposed;

            public void Dispose() => Volatile.Write(ref _disposed, 1);

            public Guid CallerId
            {
                get => Recording.CallerId;
                set => Recording.CallerId = value;
            }

            public OrganizationResponse Execute(OrganizationRequest request) => Recording.Execute(request);
            public Guid Create(Entity entity) => Recording.Create(entity);
            public Entity Retrieve(string entityName, Guid id, ColumnSet columnSet) => Recording.Retrieve(entityName, id, columnSet);
            public void Update(Entity entity) => Recording.Update(entity);
            public void Delete(string entityName, Guid id) => Recording.Delete(entityName, id);
            public void Associate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) =>
                Recording.Associate(entityName, entityId, relationship, relatedEntities);
            public void Disassociate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) =>
                Recording.Disassociate(entityName, entityId, relationship, relatedEntities);
            public EntityCollection RetrieveMultiple(QueryBase query) => Recording.RetrieveMultiple(query);
        }
    }
}
