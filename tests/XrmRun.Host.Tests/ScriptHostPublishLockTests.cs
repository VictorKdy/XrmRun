using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using XrmRun.Core;
using XrmRun.Host.Fake;
using Xunit;

namespace XrmRun.Host.Tests
{
    // Spec 6.4: the real Solution requests of every run on one environment (keyed by the environment, never the alias) go out one at
    // a time, in the order they asked; a request that waits logs it and a bridge client hears it. Cancel ends a wait at once and
    // gives back nothing the run did not hold; a holder whose script survives Force stop gives the lock back. A Solution write DryRun
    // simulates takes no lock. Through ScriptHost.Run, with a fake whose PublishAllXml waits until the test lets it through.
    public class ScriptHostPublishLockTests : IDisposable
    {
        readonly string _repo = Path.Combine(Path.GetTempPath(), "XrmRunTests", Guid.NewGuid().ToString("N"));
        // An environment of this test only: tests run side by side, and the lock is shared by every run of the process.
        readonly string _environment = "https://contoso-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".crm.example/";
        readonly List<SlowPublish> _services = new List<SlowPublish>();

        public ScriptHostPublishLockTests() => Directory.CreateDirectory(_repo);

        public void Dispose()
        {
            // Nothing stays stuck in the fake once the test ended, passed or not.
            foreach (var service in _services) service.LetAllThrough();
            try { Directory.Delete(_repo, true); }
            catch (IOException) { } // a script still ending may hold a file of its run folder for a moment
        }

        // How long a test waits for what must happen: only stops a hung test (a run compiles its script first, slow on a loaded PC).
        static readonly TimeSpan Soon = TestTiming.Hung;
        // How long a request that must not go out is watched.
        static readonly TimeSpan Briefly = TimeSpan.FromMilliseconds(300);

        static string Script(string alias, string body = "ctx.Service.Execute(new OrganizationRequest(\"PublishAllXml\"));", bool dryRun = false) =>
            "using Microsoft.Xrm.Sdk;\nusing Microsoft.Xrm.Sdk.Messages;\nusing XrmRun;\n"
            + "public class Publish : IScript\n{\n    const string TargetEnv = \"" + alias + "\"; // @host\n"
            + "    const bool DryRun = " + (dryRun ? "true" : "false") + "; // @host\n"
            + "    public void Run(Ctx ctx) { " + body + " ctx.Log(\"published\"); }\n}";

        // A confirmed Dev connection whose bridge runs may send Solution requests.
        static LayerAPolicy Dev()
        {
            var policy = LayerAPolicy.Defaults(EnvironmentTag.Dev).ConfirmedAs(EnvironmentTag.Dev);
            policy.Set(Category.Solution, RunMode.Bridge, GridValue.Allow);
            return policy;
        }

        SlowPublish Service()
        {
            var service = new SlowPublish();
            lock (_services) _services.Add(service);
            return service;
        }

        // A run going on its own thread, its log and waiting lines as they come.
        sealed class Started
        {
            public Task<RunResult> Run;
            public RunCancel Cancel;
            public readonly ConcurrentQueue<string> Log = new ConcurrentQueue<string>();
            public readonly ConcurrentQueue<BridgeWait> Waits = new ConcurrentQueue<BridgeWait>();

            public bool Logged(string start) => Log.Any(l => l.StartsWith(start, StringComparison.Ordinal));

            public void WaitUntilLogged(string start)
            {
                var waited = System.Diagnostics.Stopwatch.StartNew();
                while (!Logged(start))
                {
                    Assert.True(waited.Elapsed < Soon, "The run never logged \"" + start + "\". Its log: " + string.Join(" | ", Log));
                    Thread.Sleep(10);
                }
            }

            public RunResult Ended()
            {
                Assert.True(Run.Wait(Soon), "The run did not end within " + Soon.TotalSeconds + " s. Its log: " + string.Join(" | ", Log));
                return Run.Result;
            }
        }

        Started Start(string script, IOrganizationService service, string alias = "dev", string environment = null, RunMode mode = RunMode.Manual, bool dryRun = false,
            string body = null, RunCancel cancel = null)
        {
            var started = new Started { Cancel = cancel ?? new RunCancel() };
            var request = new RunRequest(body == null ? Script(alias, dryRun: dryRun) : Script(alias, body, dryRun), _repo)
            {
                Alias = alias, Service = service, ConnectionName = "Contoso Dev", Policy = Dev(), Mode = mode, ScriptPath = Path.Combine(_repo, script + ".cs"),
                EnvironmentKey = environment ?? _environment, Cancel = started.Cancel, OnLog = started.Log.Enqueue, OnWaiting = started.Waits.Enqueue
            };
            started.Run = Task.Run(() => ScriptHost.Run(request));
            return started;
        }

        const string Waiting = "Waiting for publish lock: ";

        [Fact]
        public void Two_runs_on_the_same_environment_publish_one_after_the_other_whatever_their_alias()
        {
            var service = Service();
            var first = Start("DeployA", service);
            Assert.True(service.Arrives(Soon), "The first PublishAllXml never went out.");

            // Another alias on the same environment (another tab, another XrmToolBox connection to the same org).
            var second = Start("DeployB", service, alias: "contoso-dev");
            second.WaitUntilLogged(Waiting);
            Assert.False(service.Arrives(Briefly), "The second PublishAllXml went out while the first was still running.");

            service.LetOneThrough();
            Assert.True(service.Arrives(Soon), "The second PublishAllXml never went out once the first came back.");
            service.LetOneThrough();

            Assert.Equal(RunStatus.Success, first.Ended().Status);
            var result = second.Ended();
            Assert.Equal(RunStatus.Success, result.Status);
            Assert.Equal(1, service.MostAtOnce);
            Assert.Contains("Waiting for publish lock: PublishAllXml goes out once PublishAllXml of DeployA ends (one Solution request at a time on this environment).", result.Log);
            Assert.Contains("Publish lock free: PublishAllXml goes out.", result.Log);
            Assert.False(first.Logged(Waiting));
            Assert.Equal(2, service.Recorded.Requests.Count(r => r.RequestName == "PublishAllXml"));
        }

        [Fact]
        public void The_environment_is_matched_ignoring_case_and_a_trailing_slash()
        {
            var service = Service();
            var first = Start("DeployA", service, environment: _environment.ToUpperInvariant());
            Assert.True(service.Arrives(Soon));

            var second = Start("DeployB", service, environment: " " + _environment.TrimEnd('/') + " ");
            second.WaitUntilLogged(Waiting);

            service.LetAllThrough();
            Assert.Equal(RunStatus.Success, first.Ended().Status);
            Assert.Equal(RunStatus.Success, second.Ended().Status);
        }

        [Fact]
        public void Runs_on_different_environments_publish_side_by_side()
        {
            var service = Service();
            var first = Start("DeployA", service);
            var second = Start("DeployB", service, environment: _environment + "other");

            Assert.True(service.Arrives(Soon) && service.Arrives(Soon), "Both PublishAllXml should be out at once.");
            service.LetAllThrough();

            Assert.Equal(RunStatus.Success, first.Ended().Status);
            Assert.Equal(RunStatus.Success, second.Ended().Status);
            Assert.Equal(2, service.MostAtOnce);
            Assert.False(first.Logged(Waiting) || second.Logged(Waiting));
        }

        [Fact]
        public void Cancel_while_waiting_ends_the_run_at_once_and_the_holder_keeps_the_lock()
        {
            var service = Service();
            var holder = Start("DeployA", service);
            Assert.True(service.Arrives(Soon));
            var cancelled = Start("DeployB", service);
            cancelled.WaitUntilLogged(Waiting);
            var behind = Start("DeployC", service);
            behind.WaitUntilLogged(Waiting);

            cancelled.Cancel.Cancel();
            var result = cancelled.Ended();

            Assert.Equal(RunStatus.Cancelled, result.Status);
            Assert.DoesNotContain("published", result.Log);
            // The holder still holds it: the run behind the cancelled one still waits.
            Assert.False(service.Arrives(Briefly), "A PublishAllXml went out while the first was still running.");
            service.LetOneThrough();
            Assert.True(service.Arrives(Soon), "The run behind the cancelled one never got its turn.");
            service.LetOneThrough();

            Assert.Equal(RunStatus.Success, holder.Ended().Status);
            Assert.Equal(RunStatus.Success, behind.Ended().Status);
            Assert.Equal(2, service.Recorded.Requests.Count(r => r.RequestName == "PublishAllXml"));
            Assert.Equal(1, service.MostAtOnce);
        }

        [Fact]
        public void Waiting_requests_go_out_in_the_order_they_asked()
        {
            var service = Service();
            // Each run names itself in its request, so the fake's record shows the order they went out in.
            string Named(string name) => "ctx.Service.Execute(new OrganizationRequest(\"PublishAllXml\") { [\"Tag\"] = \"" + name + "\" });";
            var holder = Start("DeployA", service, body: Named("DeployA"));
            Assert.True(service.Arrives(Soon));
            var runs = new List<Started>();
            foreach (var name in new[] { "DeployB", "DeployC", "DeployD" })
            {
                var run = Start(name, service, body: Named(name));
                run.WaitUntilLogged(Waiting);
                runs.Add(run);
            }

            service.LetAllThrough();
            Assert.Equal(RunStatus.Success, holder.Ended().Status);
            Assert.All(runs.Select(r => r.Ended()), r => Assert.Equal(RunStatus.Success, r.Status));

            var sent = service.Recorded.Requests.Where(r => r.RequestName == "PublishAllXml").Select(r => (string)r["Tag"]).ToArray();
            Assert.Equal(new[] { "DeployA", "DeployB", "DeployC", "DeployD" }, sent);
            // Each waiting run names the request just ahead of it.
            Assert.True(runs[2].Logged("Waiting for publish lock: PublishAllXml goes out once PublishAllXml of DeployC ends"), string.Join(" | ", runs[2].Log));
            Assert.Equal(1, service.MostAtOnce);
        }

        // Spec 6.7: a Force stop waits for a request already sent, so the holder's run ends, and the lock goes on, once it came back.
        [Fact]
        public void A_holder_Force_stopped_in_the_middle_of_its_request_gives_the_lock_to_the_next_run()
        {
            var service = Service();
            var cancel = new RunCancel(TimeSpan.FromMilliseconds(100));
            var offered = new ManualResetEventSlim();
            cancel.ForceStopAvailable += () => { cancel.ForceStop(); offered.Set(); };
            var holder = Start("DeployA", service, cancel: cancel);
            Assert.True(service.Arrives(Soon));
            var waiting = Start("DeployB", service);
            waiting.WaitUntilLogged(Waiting);

            cancel.Cancel();
            Assert.True(offered.Wait(Soon), "Force stop was never offered.");
            Assert.False(service.Arrives(Briefly), "The waiting run sent its PublishAllXml beside the stopped one's.");
            service.LetOneThrough();
            var stopped = holder.Ended();

            Assert.Equal(RunStatus.Cancelled, stopped.Status);
            Assert.Contains(stopped.Log, l => l.StartsWith("Force stop in step 1."));
            Assert.True(service.Arrives(Soon), "The waiting run never got the lock its stopped holder had.");
            service.LetOneThrough();
            Assert.Equal(RunStatus.Success, waiting.Ended().Status);
            Assert.Equal(1, service.MostAtOnce);
        }

        // Spec 6.7: once the run is cancelled, its script's requests are refused before they ask for a turn, so a script that survives
        // Force stop never holds the lock: a run after it takes the lock at once.
        [Fact]
        public void A_script_surviving_Force_stop_takes_no_turn()
        {
            var service = Service();
            var cancel = new RunCancel(TimeSpan.FromMilliseconds(100));
            cancel.ForceStopAvailable += () => cancel.ForceStop();
            var survived = new ManualResetEventSlim();
            cancel.SurvivingScriptEnded += survived.Set;
            var gate = new ReleaseGate();
            var lateKey = "xrmrun-test-late-" + Guid.NewGuid().ToString("N");
            // The script spins until Force stop, then its finally block outlasts the abort and tries a PublishAllXml once the gate opens.
            var body = "try { ctx.Log(\"cancel now\"); long n = 0; while (true) n++; } finally { " + gate.Wait
                + " try { ctx.Service.Execute(new OrganizationRequest(\"PublishAllXml\")); } catch (System.Exception e) { System.AppDomain.CurrentDomain.SetData(\"" + lateKey + "\", e.GetType().Name); } }";
            var stopped = Start("DeployS", service, body: body, cancel: cancel);
            stopped.WaitUntilLogged("cancel now");
            cancel.Cancel();
            Assert.Equal(RunStatus.Cancelled, stopped.Ended().Status);
            Assert.True(cancel.IsScriptSurviving || survived.IsSet);
            gate.Open();
            Assert.True(survived.Wait(Soon), "The surviving script did not end.");

            Assert.Equal("RunCancelledException", AppDomain.CurrentDomain.GetData(lateKey));
            var next = Start("DeployB", service);
            Assert.True(service.Arrives(Soon));
            service.LetAllThrough();
            Assert.Equal(RunStatus.Success, next.Ended().Status);
            Assert.False(next.Logged(Waiting));
            Assert.Single(service.Recorded.Requests, r => r.RequestName == "PublishAllXml");
        }

        [Fact]
        public void A_Solution_write_DryRun_simulates_does_not_wait_for_the_lock()
        {
            var service = Service();
            var holder = Start("DeployA", service);
            Assert.True(service.Arrives(Soon));

            var result = Start("DeployB", service, dryRun: true).Ended();

            Assert.Equal(RunStatus.Success, result.Status);
            Assert.Contains(result.Log, l => l.StartsWith("[dry-run] PublishAllXml"));
            Assert.DoesNotContain(result.Log, l => l.StartsWith(Waiting));
            service.LetAllThrough();
            Assert.Equal(RunStatus.Success, holder.Ended().Status);
        }

        [Fact]
        public void A_bridge_run_that_waits_tells_its_client_once()
        {
            var service = Service();
            var holder = Start("DeployA", service);
            Assert.True(service.Arrives(Soon));

            var bridge = Start("DeployB", service, mode: RunMode.Bridge);
            bridge.WaitUntilLogged(Waiting);
            service.LetAllThrough();

            Assert.Equal(RunStatus.Success, bridge.Ended().Status);
            Assert.Equal(new[] { BridgeWait.PublishLock }, bridge.Waits.ToArray());
            Assert.Equal(RunStatus.Success, holder.Ended().Status);
            Assert.Empty(holder.Waits);
        }

        [Fact]
        public void A_batch_holding_a_Solution_request_waits_its_turn_as_a_whole()
        {
            var service = Service();
            var holder = Start("DeployA", service);
            Assert.True(service.Arrives(Soon));
            const string batch = "var batch = new ExecuteMultipleRequest { Settings = new ExecuteMultipleSettings { ContinueOnError = false, ReturnResponses = true }, Requests = new OrganizationRequestCollection() };"
                + " batch.Requests.Add(new OrganizationRequest(\"PublishAllXml\")); ctx.Service.Execute(batch);";

            var waiting = Start("DeployB", service, body: batch);
            waiting.WaitUntilLogged("Waiting for publish lock: ExecuteMultiple goes out once PublishAllXml of DeployA ends");
            Assert.False(service.Recorded.Requests.Any(r => r.RequestName == "ExecuteMultiple"), "The batch went out while the lock was held.");
            service.LetAllThrough();

            Assert.Equal(RunStatus.Success, waiting.Ended().Status);
            Assert.Equal(RunStatus.Success, holder.Ended().Status);
            Assert.Single(service.Recorded.Requests, r => r.RequestName == "ExecuteMultiple");
        }

        [Fact]
        public void A_request_Dataverse_refuses_gives_the_lock_to_the_next_one()
        {
            var service = Service();
            // ExportSolution of a solution the fake has not: Dataverse's refusal fails the run, and the next run's turn comes.
            var refused = Start("ExportA", service, body: "ctx.Service.Execute(new OrganizationRequest(\"ExportSolution\") { [\"SolutionName\"] = \"contoso_none\", [\"Managed\"] = false });");
            Assert.Equal(RunStatus.Failed, refused.Ended().Status);

            var next = Start("DeployB", service);
            Assert.True(service.Arrives(Soon));
            service.LetAllThrough();
            Assert.Equal(RunStatus.Success, next.Ended().Status);
            Assert.False(next.Logged(Waiting));
        }

        // The fake, whose PublishAllXml each waits until the test lets it through; it counts how many were out at once.
        sealed class SlowPublish : IOrganizationService
        {
            readonly SemaphoreSlim _arrived = new SemaphoreSlim(0);
            readonly SemaphoreSlim _through = new SemaphoreSlim(0);
            readonly ManualResetEventSlim _allThrough = new ManualResetEventSlim();
            int _inFlight, _most;

            public RecordingOrganizationService Recorded { get; } = TestTarget.Service();
            public int MostAtOnce => Volatile.Read(ref _most);

            /// <summary>True once one more PublishAllXml reached the fake within <paramref name="within"/>.</summary>
            public bool Arrives(TimeSpan within) => _arrived.Wait(within);
            public void LetOneThrough() => _through.Release();
            public void LetAllThrough() => _allThrough.Set();

            public OrganizationResponse Execute(OrganizationRequest request)
            {
                if (request.RequestName != "PublishAllXml") return Recorded.Execute(request);
                var now = Interlocked.Increment(ref _inFlight);
                int most;
                while (now > (most = Volatile.Read(ref _most)) && Interlocked.CompareExchange(ref _most, now, most) != most) { }
                _arrived.Release();
                try
                {
                    // Bounded, so a failed test leaves no thread behind (Dispose lets every request through anyway).
                    WaitHandle.WaitAny(new[] { _through.AvailableWaitHandle, _allThrough.WaitHandle }, TestTiming.Hung);
                    _through.Wait(0);
                    return Recorded.Execute(request);
                }
                finally { Interlocked.Decrement(ref _inFlight); }
            }

            public Guid Create(Entity entity) => Recorded.Create(entity);
            public Entity Retrieve(string entityName, Guid id, ColumnSet columnSet) => Recorded.Retrieve(entityName, id, columnSet);
            public void Update(Entity entity) => Recorded.Update(entity);
            public void Delete(string entityName, Guid id) => Recorded.Delete(entityName, id);
            public void Associate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) => Recorded.Associate(entityName, entityId, relationship, relatedEntities);
            public void Disassociate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) => Recorded.Disassociate(entityName, entityId, relationship, relatedEntities);
            public EntityCollection RetrieveMultiple(QueryBase query) => Recorded.RetrieveMultiple(query);
        }
    }
}
