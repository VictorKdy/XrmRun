# Dataverse tests with XrmRun

A test worth keeping checks behaviour a user cares about, goes _red_ on the bug, and cleans up after itself. It runs through the loop of [SKILL.md](../SKILL.md); this file adds what a test needs on top. The contract (`Ctx`, `[Step]`, `[Scenario]`, `// @include`, the result fields) is in the installed `cli\AGENT.md`.

## Before writing: agree the journey

State in one short list, and confirm it with the user:

- the behaviour under test, in one sentence;
- the users involved (each one an `@param type=user` const) and the role each has;
- the records it needs, and which ones it creates;
- what it waits for (a synchronous plugin is done once the request returns; an async plugin, a system job or a flow is not);
- what "pass" looks like, as a fact you can read through Dataverse;
- each system outside Dataverse it touches, and the choice for it ([boundaries.md](boundaries.md)).

Done when the user agreed the list.

## The shape of a test

- One step per stage of the journey: `Arrange` (create what the test needs), one step per action, one step per group of checks, and a `[Cleanup]` that calls `ctx.DeleteTracked()` and undoes what the test did outside Dataverse. Steps are the resume points (below).
- Named after the behaviour: the class `SubmittedOpportunityCreatesApprovalTask`, step titles that read as a specification.
- Every check is `ctx.Expect(condition, message)`, the message written as what should hold (`the approval task is owned by the manager`): one run reports every check. `ctx.Fail("<what was expected>, got <what was found>")` only when the next lines can't run, such as when the record to check never appeared.
- Every wait is `ctx.PollUntil(probe, timeoutSec, intervalSec)`, with its timeout from an `@param` const, never `Thread.Sleep`. A null result is a `ctx.Fail` that says what never happened, and after how long.
- `ctx.Checkpoint("<label>")` once per batch in long loops, so Cancel works and `lastCheckpoint` says how far it got.
- The test creates its own records, with names that say where they came from (`"[xrmrun] SubmittedOpportunity " + ctx.Run.RunId`), so leftovers can be found and deleted.
- When a journey has several actors or stages, prefix the `ctx.State` keys by them (`"rep.opportunityId"`, `"manager.approvalId"`).
- Helpers that several tests use (an access dump, a finder) go in an included file, `// @include helpers/<File>.cs` at the top of each script. Name them after what they find.
- Variants of one test (another region, another user who never meets the first, a longer timeout) are scenarios on the class, `[Scenario("US", "Region=US")]`, run together with `xrmrun.ps1 run <path> -AllScenarios -Quiet`. Each scenario keeps its own `ctx.State`. Scenario values sit in the file like any const: a user scenario names a made-up account (`rep@contoso.example`) unless the user said the repo may hold the real Dev test accounts.
- A test that needs real writes (a plugin must fire, an access denial must happen) still starts on `DryRun = true`; its `desc` says why the test proper needs `false` on Dev, and the switch follows the loop's real run step.

## Watch it go red once

A test that never failed proves nothing. Once it passes, break its precondition (the wrong user, a missing column value), or run it against the code before the fix, and see the expected check fail with the expected message (`checks` entry with `ok` false). Then put the precondition back. Done when you saw it red for the right reason, and green again.

## Good tests

They act the way a user or an integration would (create, update, call the Custom API, as the right user) and check what that user would see.

```csharp
// GOOD: checks the outcome a sales manager sees
[Step(2, "Rep submits the opportunity")]
public void Submit(Ctx ctx)
{
    var id = (Guid)ctx.State["rep.opportunityId"];
    ctx.As(Rep, svc => svc.Update(new Entity("opportunity", id) { ["contoso_stage"] = new OptionSetValue(StageSubmitted) }));
}

[Step(3, "Approval task is assigned to the manager")]
public void ApprovalTaskAssigned(Ctx ctx)
{
    var id = (Guid)ctx.State["rep.opportunityId"];
    var task = ctx.PollUntil(() => FindApprovalTask(ctx, id), TimeoutSec, 5);
    if (task == null) ctx.Fail("No approval task after " + TimeoutSec + " s");
    var owner = task.GetAttributeValue<EntityReference>("ownerid");
    ctx.Expect(owner.Id == ManagerId(ctx), "the approval task is owned by the manager (owner: " + owner.Name + ")");
    ctx.Expect(task.GetAttributeValue<string>("subject")?.Contains("Approve") == true, "the task subject asks for an approval");
    ctx.Log("Approval task: ", task.ToEntityReference());
}
```

- It acts as the real actor (`ctx.As`, `ctx.TryAs`), not as the admin who happens to be connected.
- It survives a refactor: moving the logic from a plugin to a flow keeps it green.
- One group of checks per step, so the failing step names what broke.

## Bad tests

**Coupled to the implementation**: they check how the platform got there, not what happened.

```csharp
// BAD: breaks when the logic moves to a flow, though nothing changed for the user
var trace = FindPluginTrace(ctx, "Contoso.Plugins.OpportunitySubmit");
ctx.Expect(trace != null, "the plugin ran");
```

Plugin trace logs are a diagnosis tool ([diagnose.md](diagnose.md)), not a check. Other red flags:

- checking that a given plugin, step or flow ran, or how many times, or the order of internal operations;
- reading a technical column the user never sees when a business column carries the same fact;
- running everything as the connected admin in a test about a role;
- a test that passes only on the second run (it depends on what the first one left).

**Tautological**: the expected value is computed the way the code computes it, or the test only checks the platform.

```csharp
// BAD: recomputes the plugin's formula, so it agrees with the plugin by construction
var expected = lines.Sum(l => l.GetAttributeValue<Money>("extendedamount").Value) * (1 - discount);
ctx.Expect(total == expected, "...");

// BAD: checks that Dataverse stores what you wrote: that tests the platform, not your logic
svc.Update(new Entity("account", id) { ["name"] = "Contoso" });

// GOOD: a worked example with a known literal from the spec: 2 lines at 100.00, 10% discount -> 180.00
ctx.Expect(total == 180.00m, "the total is 180.00 (got " + total + ")");
```

## Tests written before the code

A script names tables, columns and Custom APIs by their logical names (late-bound), so `xrmrun.ps1 validate <path> -Quiet` compiles it before they exist on Dev. A test written before the code checks the observable outcome of the user story, a few cases per journey; the edge cases belong in the plugin project's unit tests once the code shows what they are ([boundaries.md](boundaries.md), last section). It stays red until its feature lands.

## Waiting for asynchronous work

Poll for the **business outcome** first (the child record, the status column, the response column). Fall back to the system job only when there is no business outcome to see.

```csharp
const int TimeoutSec = 180; // @param min=10 max=900 desc="How long to wait for the async work"

var job = ctx.PollUntil(() =>
{
    var q = new QueryExpression("asyncoperation") { ColumnSet = new ColumnSet("statuscode", "message", "friendlymessage") };
    q.Criteria.AddCondition("regardingobjectid", ConditionOperator.Equal, id);
    q.Criteria.AddCondition("statecode", ConditionOperator.Equal, 3); // Completed
    return ctx.Service.RetrieveMultiple(q).Entities.FirstOrDefault();
}, TimeoutSec, 5);
if (job == null) ctx.Fail("The async job for " + id + " did not complete in " + TimeoutSec + " s");
var status = job.GetAttributeValue<OptionSetValue>("statuscode").Value; // 30 Succeeded, 31 Failed, 32 Cancelled
ctx.Expect(status == 30, "the async job succeeded (status " + status + ": " + job.GetAttributeValue<string>("message") + ")");
```

A probe returns null while the outcome is not there yet. It never throws for "not yet": an exception from the probe fails the step.

## Resuming a long journey

Each step saves what the next ones need in `ctx.State`, so any step can run alone later: `xrmrun.ps1 run <path> -Step N -Quiet` with N = 3 checks again without creating anything again.

- A step reads every id it needs from `ctx.State`, never from a field an earlier step set in memory.
- `ctx.Run.CompletedSteps` covers this run only: in `[Cleanup]`, use it to decide what to undo; across runs, rely on `ctx.State`.
- The state is shared by every run of the same script on the same alias (`state@<alias>.json`; each scenario has its own). Another alias starts empty, so run step 1 there before `-Step 2`. Reset it in XrmRun (Steps › Reset state, on the tab's connection) before a fresh journey, or start step 1 by overwriting every key the journey uses.

## Readable test ids

On Dev, give the records a test creates fixed, readable ids instead of `Guid.NewGuid()`, so they stand out in views, logs, flow runs and trace logs:

```csharp
// 7e57 = "test", 0012 = this script's number in the test id registry, last part = record number
static readonly Guid AccountId = new Guid("7e570000-0012-0000-0000-000000000001");
static readonly Guid ContactId = new Guid("7e570000-0012-0000-0000-000000000002");
```

- Each script takes a number from a registry file in the scripts folder (such as `test-ids.md`, one line per script), so two scripts never share ids.
- `Arrange` deletes any leftover record with these ids first (or uses `Upsert`): a cleanup that failed last time must not fail the next run on a duplicate key.
- Records a plugin, a flow or a Custom API creates get ids from the server: find them through their lookup to the record with the fixed id.
- Two runs of the same script at once collide (XrmRun makes the second wait for the first; [concurrency.md](concurrency.md)).
- Use the same id in the names of what the test owns outside Dataverse (the SharePoint folder `/xrmrun-tests/7e570000-0012`), so it can be found and cleaned up too.
