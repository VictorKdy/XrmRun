using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using XrmRun.Core;
using XrmRun.Host.Fake;
using Xunit;

namespace XrmRun.Host.Tests
{
    // Spec 6.7: when the steps' thread survives a Force stop (here: a finally block that waits), the cleanup still runs, on a service
    // wrapper of its own, and the surviving script's wrapper refuses every later request. The script's finally block and its cleanup
    // share the script object, so they hand over through its fields (events) rather than through timing.
    public class ScriptHostSurvivingScriptTests : IDisposable
    {
        const string RepId = "3d9f6c11-8a2b-4c55-b0e1-5f2a7d9c0b01";
        const string ManagerId = "7c1e9a40-2b5d-4f0e-9d33-0a8b6e21f4c7";

        readonly string _repo = Path.Combine(Path.GetTempPath(), "XrmRunTests", Guid.NewGuid().ToString("N"));

        public ScriptHostSurvivingScriptTests() => Directory.CreateDirectory(_repo);

        public void Dispose()
        {
            // The surviving script may still hold a file of the run folder for a moment.
            try { Directory.Delete(_repo, true); }
            catch (IOException) { }
        }

        // Force stop is offered after this delay (10 s in XrmRun) and clicked at once; "cancel now" in the log is the user's Cancel.
        // With <paramref name="cleanupToo"/> false, only the steps' Force stop is clicked: a Cancel of the cleanup then ends it at its
        // next safe point, whatever the machine's speed.
        static RunCancel ForceStopWhenOffered(bool cleanupToo = true)
        {
            var cancel = new RunCancel(TimeSpan.FromMilliseconds(100));
            var offers = 0;
            cancel.ForceStopAvailable += () => { if (Interlocked.Increment(ref offers) == 1 || cleanupToo) cancel.ForceStop(); };
            return cancel;
        }

        RunResult Run(string source, RecordingOrganizationService service, RunCancel cancel, RunMode mode = RunMode.Manual)
        {
            var policy = LayerAPolicy.Defaults(EnvironmentTag.Dev);
            policy.TagConfirmed = true;
            var request = new RunRequest(TestScripts.TargetingDev(source), _repo)
            {
                Alias = "dev", Service = service, Cancel = cancel, Policy = policy, Mode = mode,
                OnLog = line => { if (line == "cancel now") cancel.Cancel(); }
            };
            var run = Task.Run(() => ScriptHost.Run(request));
            Assert.True(run.Wait(TestTiming.Hung), "The run did not end.");
            return run.Result;
        }

        static void WaitUntilTheScriptEnds(RunCancel cancel, ManualResetEventSlim ended)
        {
            if (cancel.IsScriptSurviving) Assert.True(ended.Wait(TestTiming.Hung), "The surviving script did not end.");
        }

        // The cleanup waits for the late request of the step's finally block, then deletes what the run tracked.
        static readonly string LateDoneThenDelete = "_lateDone.Wait(" + TestTiming.Deadline + "); ctx.DeleteTracked();";

        const string CreateTwo =@"ctx.Service.Create(new Entity(""account"") { [""name""] = ""Contoso"" }); ctx.Service.Create(new Entity(""account"") { [""name""] = ""Fabrikam"" });";

        // Step 1 creates two accounts and spins until Force stop; its finally block waits for the cleanup (so it outlasts the abort),
        // then runs <paramref name="late"/>. The cleanup tells the finally block it started, then runs <paramref name="cleanup"/>. What the late request threw is also set on the AppDomain under <paramref name="lateKey"/>, for a test that looks
        // after the run's log closed.
        static string Script(string late, string cleanup, string runAs = "", string lateKey = "xrmrun-test-late") => @"
using System;
using System.Threading;
using Microsoft.Xrm.Sdk;
using XrmRun;

public class Outbox : IScript
{
    const bool DryRun = false; // @host
    const string RunAs = """ + runAs + @"""; // @host type=user
    readonly ManualResetEventSlim _cleanupStarted = new ManualResetEventSlim();
    readonly ManualResetEventSlim _lateDone = new ManualResetEventSlim();

    [Step(1, ""Load"")] public void Load(Ctx ctx)
    {
        " + CreateTwo + @"
        long n = 0;
        try { ctx.Log(""cancel now""); while (true) n++; }
        finally
        {
            _cleanupStarted.Wait(" + TestTiming.Deadline + @");
            try { " + late + @" }
            catch (Exception e) { AppDomain.CurrentDomain.SetData(""" + lateKey + @""", e.GetType().Name); ctx.Log(""late request: "" + e.GetType().Name); }
            _lateDone.Set();
        }
    }

    [Cleanup] public void Clean(Ctx ctx)
    {
        _cleanupStarted.Set();
        " + cleanup + @"
    }
}";

        const string LateCreate = @"ctx.Service.Create(new Entity(""account"") { [""name""] = ""Northwind"" });";

        static int Created(RecordingOrganizationService service, string name) =>
            service.Requests.OfType<CreateRequest>().Count(c => c.Target.GetAttributeValue<string>("name") == name);

        [Fact]
        public void Cleanup_runs_beside_a_script_that_survived_Force_stop_and_deletes_what_the_steps_created()
        {
            var service = TestTarget.Service();
            var cancel = ForceStopWhenOffered();
            var ended = new ManualResetEventSlim();
            cancel.SurvivingScriptEnded += ended.Set;

            var result = Run(Script(late: "", cleanup: "ctx.DeleteTracked();"), service, cancel);

            Assert.Equal(RunStatus.Cancelled, result.Status);
            Assert.True(cancel.IsScriptSurviving || ended.IsSet);
            Assert.Contains(result.Log, l => l.Contains("did not stop"));
            Assert.Contains(result.Log, l => l.StartsWith("Cleanup runs while the stopped script is still running:") && l.Contains("ctx.State"));
            Assert.Equal(StepStatus.Success, result.Cleanup.Status);
            Assert.True(result.Cleanup.BesideSurvivingScript);
            var cleanup = Newtonsoft.Json.Linq.JObject.Parse(File.ReadAllText(Path.Combine(result.RunFolder, "run.json")))["cleanup"];
            Assert.True((bool)cleanup["besideSurvivingScript"]);
            Assert.Equal(2, service.Requests.OfType<DeleteRequest>().Count());
            Assert.Equal(2, result.Writes.Count(w => w.Message == "Delete" && !w.Simulated));
            WaitUntilTheScriptEnds(cancel, ended);
        }

        [Fact]
        public void A_request_the_surviving_script_sends_during_the_cleanup_is_refused_and_logged()
        {
            var service = TestTarget.Service();
            var cancel = ForceStopWhenOffered();
            var ended = new ManualResetEventSlim();
            cancel.SurvivingScriptEnded += ended.Set;

            var result = Run(Script(late: LateCreate, cleanup: LateDoneThenDelete), service, cancel);

            Assert.Equal(StepStatus.Success, result.Cleanup.Status);
            Assert.Contains(result.Log, l => l.StartsWith("Refused Create account from the stopped script"));
            Assert.Contains("late request: RunCancelledException", result.Log);
            Assert.Equal(0, Created(service, "Northwind"));
            Assert.Equal(2, service.Requests.OfType<DeleteRequest>().Count());
            WaitUntilTheScriptEnds(cancel, ended);
        }

        [Fact]
        public void A_request_the_surviving_script_sends_after_the_cleanup_ended_never_reaches_Dataverse()
        {
            var service = TestTarget.Service();
            var cancel = ForceStopWhenOffered();
            var ended = new ManualResetEventSlim();
            cancel.SurvivingScriptEnded += ended.Set;

            var lateKey = "xrmrun-test-late-" + Guid.NewGuid().ToString("N");
            var gate = new ReleaseGate();

            // The finally block tries its Create once the test saw the run end.
            var result = Run(Script(late: gate.Wait + " " + LateCreate, cleanup: "ctx.DeleteTracked();", lateKey: lateKey), service, cancel);
            gate.Open();
            WaitUntilTheScriptEnds(cancel, ended);

            Assert.Equal("RunCancelledException", AppDomain.CurrentDomain.GetData(lateKey));
            Assert.Equal(StepStatus.Success, result.Cleanup.Status);
            Assert.Equal(2, Created(service, "Contoso") + Created(service, "Fabrikam"));
            Assert.Equal(0, Created(service, "Northwind"));
            Assert.Equal(4, service.Requests.Count);
        }

        [Fact]
        public void The_cleanup_runs_as_the_RunAs_user_and_the_surviving_script_cannot_set_CallerId_again()
        {
            var service = new RecordingOrganizationService(new InMemoryOrganizationService().AddSampleUsers());
            var cancel = ForceStopWhenOffered();
            var ended = new ManualResetEventSlim();
            cancel.SurvivingScriptEnded += ended.Set;

            var result = Run(Script(late: @"ctx.As(""rep.test@contoso.com"", s => s.Create(new Entity(""account"") { [""name""] = ""Northwind"" }));",
                cleanup: LateDoneThenDelete, runAs: "manager.test@contoso.com"), service, cancel);
            WaitUntilTheScriptEnds(cancel, ended);

            Assert.Equal(StepStatus.Success, result.Cleanup.Status);
            Assert.Contains("late request: RunCancelledException", result.Log);
            var deletes = service.Requests.Select((r, i) => new { r, caller = service.Callers[i] }).Where(x => x.r is DeleteRequest).ToList();
            Assert.Equal(2, deletes.Count);
            Assert.All(deletes, d => Assert.Equal(new Guid(ManagerId), d.caller));
            Assert.DoesNotContain(new Guid(RepId), service.Callers);
            Assert.Equal(0, Created(service, "Northwind"));
            Assert.Equal(Guid.Empty, service.CallerId);
        }

        // Spec 6.7, 8.2: a bridge run's script that survives Force stop is closed off the same way, and its cleanup runs beside it.
        // The code guard refuses AppDomain in a bridge run, so the script keeps what the late request threw to its log only.
        [Fact]
        public void A_bridge_run_s_surviving_script_is_refused_its_requests_and_the_cleanup_runs_beside_it()
        {
            var service = TestTarget.Service();
            var cancel = ForceStopWhenOffered();
            var ended = new ManualResetEventSlim();
            cancel.SurvivingScriptEnded += ended.Set;
            var source = Script(late: LateCreate, cleanup: LateDoneThenDelete).Replace("AppDomain.CurrentDomain.SetData(\"xrmrun-test-late\", e.GetType().Name); ", "");

            var result = Run(source, service, cancel, RunMode.Bridge);
            WaitUntilTheScriptEnds(cancel, ended);

            Assert.Equal("Bridge", (string)Newtonsoft.Json.Linq.JObject.Parse(result.RunJson)["mode"]);
            Assert.Equal(RunStatus.Cancelled, result.Status);
            Assert.Contains(result.Log, l => l.Contains("did not stop"));
            Assert.True(result.Cleanup.BesideSurvivingScript);
            Assert.Equal(StepStatus.Success, result.Cleanup.Status);
            Assert.Contains(result.Log, l => l.StartsWith("Refused Create account from the stopped script"));
            Assert.Contains("late request: RunCancelledException", result.Log);
            Assert.Equal(0, Created(service, "Northwind"));
            Assert.Equal(2, service.Requests.OfType<DeleteRequest>().Count());
        }

        [Fact]
        public void A_cleanup_beside_a_surviving_script_can_still_be_Cancelled()
        {
            var service = TestTarget.Service();
            var cancel = ForceStopWhenOffered(cleanupToo: false);
            var ended = new ManualResetEventSlim();
            cancel.SurvivingScriptEnded += ended.Set;

            var result = Run(Script(late: "", cleanup: @"ctx.Log(""cancel now""); ctx.DeleteTracked();"), service, cancel);
            WaitUntilTheScriptEnds(cancel, ended);

            Assert.Equal(RunStatus.Cancelled, result.Status);
            Assert.Equal(StepStatus.Cancelled, result.Cleanup.Status);
            Assert.Contains("Cleanup cancelled.", result.Log);
            Assert.Empty(service.Requests.OfType<DeleteRequest>());
        }

        [Fact]
        public void A_cleanup_beside_a_surviving_script_can_still_be_Force_stopped()
        {
            var cancel = ForceStopWhenOffered();
            var ended = new ManualResetEventSlim();
            cancel.SurvivingScriptEnded += ended.Set;

            var result = Run(Script(late: "", cleanup: @"ctx.Log(""cancel now""); long m = 0; while (true) m++;"), TestTarget.Service(), cancel);
            WaitUntilTheScriptEnds(cancel, ended);

            Assert.Equal(RunStatus.Cancelled, result.Status);
            Assert.Equal(StepStatus.Cancelled, result.Cleanup.Status);
            Assert.Contains(result.Log, l => l.StartsWith("Force stop in the cleanup."));
        }
    }
}
