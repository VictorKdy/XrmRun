# Running scripts in parallel, and solution requests

## Several scripts at once

One connection has one bridge, and the bridge takes several requests at once. Each `xrmrun.ps1 run <path> -Quiet` is its own process, and each script runs in its own XrmRun tab, with its own log, run folder and `run.json`. So you may start several scripts in parallel (in the background), on these rules:

- **Different files only.** A second run of a file that is already running waits for the first (`Waiting for the current run in XrmRun to end.`): starting the same script twice gains nothing. Its scenarios run one after the other with `-AllScenarios`.
- **Disjoint data.** Two scripts in parallel never touch the same records, the same SharePoint folder or the same outbox rows. Each script has its own test id range ([tests.md](tests.md), "Readable test ids"), and a scheduled Custom API is called with a scope input ([flows.md](flows.md)). A Custom API without a scope input is never called by two scripts at once.
- **One policy.** Every script on the connection follows the same limits the user set. A run asks for approval before its first real request of each category set to Approval: tell the user how many dialogs to expect before starting several such runs.
- **`-TimeoutSec`** counts each run alone, its waits included (for the tab, an approval, the publish lock): give each run its own.
- Read each run's own `XRMRUN-RESULT` line, and report the runs as a short table (script, status, failing step or check, run folder).

## Solution requests and the publish lock

Dataverse refuses two imports or publishes at the same time on one environment. XrmRun handles this for its own runs: every real Solution request (`ImportSolution`, `ImportSolutionAsync`, `ExportSolution`, `PublishXml`, `PublishAllXml`, solution component changes) waits its turn per environment, across tabs, connections and runs. A Solution write a dry run simulates takes no lock.

**How you know one is in progress.** While a run waits for the lock, the CLI prints `(waiting: publishLock)`, and the log says which request of which script holds it: `Waiting for publish lock: PublishXml goes out once ImportSolution of DeployTestSolution ends (one Solution request at a time on this environment).`, then `Publish lock free: PublishXml goes out.` Wait it out rather than cancel and restart, and give `-TimeoutSec` room for an import.

**What XrmRun can't see.** An import or publish started outside XrmRun (a maker in the browser, a pipeline, `pac`, another XrmToolBox tool) doesn't take the lock. Dataverse then refuses the request with an error saying another import or publish is running. For that case only, retry:

```csharp
using System.ServiceModel;

// Sends a Solution request, retrying when Dataverse refuses it because an import or publish started outside XrmRun
// is still running. 3 attempts, 60 s apart. Any other error fails at once.
static OrganizationResponse ExecuteSolutionRequest(Ctx ctx, OrganizationRequest request)
{
    var attempt = 0;
    OrganizationResponse response = null;
    var done = ctx.PollUntil(() =>
    {
        attempt++;
        try { response = ctx.Service.Execute(request); return "done"; }
        catch (FaultException<OrganizationServiceFault> ex) when (attempt < 3 && IsAnotherSolutionJobRunning(ex))
        {
            ctx.Log("Attempt ", attempt, "/3: ", request.RequestName, " refused, another import or publish is running. Retrying in 60 s.");
            return null;
        }
    }, 150, 60);
    if (done == null) ctx.Fail(request.RequestName + " not sent: another import or publish was still running after 3 attempts");
    return response;
}

static bool IsAnotherSolutionJobRunning(FaultException<OrganizationServiceFault> ex)
{
    // The first time you see this error on Dev, log ex.Detail.ErrorCode and match on that code instead of the message.
    var m = ex.Detail?.Message ?? ex.Message;
    return m.IndexOf("another", StringComparison.OrdinalIgnoreCase) >= 0
        && (m.IndexOf("publish", StringComparison.OrdinalIgnoreCase) >= 0
            || m.IndexOf("import", StringComparison.OrdinalIgnoreCase) >= 0
            || m.IndexOf("install", StringComparison.OrdinalIgnoreCase) >= 0);
}
```

- Retry **only** that error. A missing dependency, a privilege error or a bad customisation fails the same way three times: retrying only hides it and slows the loop.
- The waits go through `ctx.PollUntil`, so Cancel works and each attempt is logged.
- `ImportSolutionAsync` answers once its job is queued: poll its `asyncoperation` until it completes, then check its status ([tests.md](tests.md), "Waiting for asynchronous work").
- Prefer `PublishXml` naming the components you changed to `PublishAllXml`: it is shorter and holds the environment less.
