# Testing flows, scheduled work and Custom APIs

## Keep the flow thin, test the logic directly

A test never waits for a schedule. It works best when a Power Automate flow is a trigger plus a call: a schedule (or an event) that calls a Custom API, whose plugin holds the logic. **The script then calls the Custom API the flow would call**, with the same inputs, and checks the outcome, so you can run the whole loop alone.

```
Production:  Recurrence ──> contoso_SyncFiles (Custom API) ──> plugin logic
Test:        XrmRun script ──> contoso_SyncFiles (same API) ──> same plugin logic
```

- Leave a flow's trigger as it ships: switching it (from scheduled to "when a row is added" and back) to make it testable means the flow tested differs from the one shipped, and the switch back is easy to forget. When a flow holds logic a test needs to reach, say so to the user: moving that logic into a Custom API makes it testable.
- The flow itself (trigger, connection, the one call) is checked once by hand, or after a scheduled run by reading its run history (below).
- A flow fired by a Dataverse event (a row added or changed) is tested by making that change and waiting for its outcome with `ctx.PollUntil`; the sample `OutboxSharePointTest.cs` in the XrmRun repo does this.

## Calling the Custom API from a script

```csharp
const bool DryRun = true;  // @host desc="The test proper needs false on Dev: a dry run does not send Custom APIs"
const string Folder = "/xrmrun-tests/7e570000-0012"; // @param desc="SharePoint folder this test owns"

[Step(3, "Run the sync the schedule would run")]
public void Sync(Ctx ctx)
{
    var request = new OrganizationRequest("contoso_SyncFiles");
    request["Folder"] = Folder;   // scope the run to this test's files
    var response = ctx.Service.Execute(request);
    if (ctx.Run.DryRun) return;   // no outputs in a dry run
    ctx.Expect((int)response.Results["ProcessedCount"] == 1, "the sync processed the test file (" + response.Results["ProcessedCount"] + " processed)");
}
```

- A dry run does not send a Custom API (its response has no outputs), so the test proper needs a real run on Dev; the const's `desc` says so.
- XrmRun classes the call as `CustomAPI`. On a bridge run it may wait for the user's approval (`(waiting: approval)`): tell the user what to approve.
- **Scope input.** A scheduled API usually processes "everything pending". A test needs it to touch only the test's own data, so the Custom API takes an optional scope input (a folder, a batch id, a record id) that the schedule leaves empty. If the API has none, tell the user before running: the test would also process real pending items.
- Records the API's plugin creates are not tracked: `[Cleanup]` finds them by their lookup to the test's records and deletes them.

## A typical sync test

1. **Arrange**: put the test file in the test's own SharePoint folder (through an outbox row, [boundaries.md](boundaries.md)), and wait until it is there.
2. **Act**: call the Custom API with that folder as its scope.
3. **Check**: the Dataverse rows the sync should create or update, found through a lookup or a column that ties them to the test file, each with `ctx.Expect`.
4. **Clean up**: `ctx.DeleteTracked()`, the rows the plugin created, then the test file or folder (through the outbox if it supports deletes; else log the path so the user can delete it).

## Following a flow run

To check after a scheduled run, or to diagnose a flow that called nothing, read the flow's run history from the `flowrun` table (solution-aware flows only). Read the table's columns on the environment first (`RetrieveEntityRequest`, a Read) rather than guessing their names; runs appear with a delay and are kept for a limited time. `flowrun` is an elastic table: `cli\AGENT.md` says which joins it takes.

Use it in a probe as a **fail-fast**, never as the main check: poll for the business outcome, and in the same probe look for a failed run of the flow since the step started; if there is one, `ctx.Fail` with its error at once instead of waiting for the timeout.

## When the Custom API fails

The plugin's trace log holds the exception and the trace lines: read `plugintracelog` for the Custom API's plugin type since the step started, and log the lines that carry the error. [diagnose.md](diagnose.md) has tagged debug traces.
