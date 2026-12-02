# XrmRun — Specification v1

> C# scripts for Dataverse, runnable by your coding agent.
> An XrmToolBox tool that compiles and runs C# scripts stored in a repo against the connected Dataverse environment. You run them manually, or a coding agent (VS Code) runs them through a local bridge, inside limits that only you can set.

Status: design agreed, 2026-11-30. Implementation starts with the spike (§14).
Licence: MIT, personal open-source project. Private repo until v1 works, then the XrmToolBox Tool Library via nuget.org.

---

## Contents

1. Goals and non-goals
2. Glossary
3. Architecture
4. Script format
5. Script API (`Ctx`)
6. Execution model
7. Safety model: Layer A and Layer B
8. Agent bridge and CLI
9. Run outputs
10. User interface
11. Settings and storage
12. Known limits (honest list)
13. Stack, project layout, build, debug, packaging
14. Spike (phase 0)
15. Delivery phases
16. Risks
17. Agent guide (ships in the repo)
18. Decision log

---

## 1. Goals and non-goals

### Goals (v1)
- Run C# scripts against Dataverse from XrmToolBox, using its connection. No app registration, and no credentials outside XrmToolBox.
- Scripts are plain `.cs` files in a git repo, which is the single source of truth for you and the agent.
- Side pane: every script const is shown as a control (toggle, dropdown, number, user picker, environment picker). Editing a control rewrites the const in the file.
- Multi-step scripts, with state shared between steps, async polling and guaranteed cleanup.
- The agent runs scripts itself through a local named-pipe bridge, reads results from stdout and from files in the repo, fixes the script and runs again.
- Hard limits per connection (Layer A) that only the user can set in the UI, and that scripts cannot override.
- Clear, machine-readable results: `CompileError`, `Blocked`, `Failed`, `Cancelled`, `TimedOut`, `Success`.

### Non-goals (v1)
- No exe build or plugin-DLL build (CodeNow features dropped).
- No NuGet restore and no `@ref` for external DLLs inside scripts.
- No cross-environment script (one run = one environment). Multi-connection scripts may come later.
- No standalone CLI with its own Dataverse authentication. The bridge always goes through a running XrmToolBox.
- No Power Platform admin API calls (the environment type is tagged by the user).

---

## 2. Glossary

| Term | Meaning |
|---|---|
| Script | One `.cs` file containing one class that implements `IScript`. |
| `@host` const | A const that XrmRun itself reads and enforces (DryRun, RunAs, TargetEnv…). Editable by the user or the agent (Layer B). |
| `@param` const | A const used only by the script's own logic. Shown in the side pane. |
| Layer A | Per-connection policy set only in the XrmRun UI. It caps what any run can do. |
| Layer B | `@host` consts in the script. They choose the run's options within Layer A. |
| Bridge | Named-pipe server inside XrmRun, one per connection, that accepts run requests from `xrmrun.ps1`. |
| Manual run | A run started by the user in XrmRun. |
| Bridge run | A run requested through the bridge (normally by the agent). |
| Alias | A short name per connection (`dev`, `stage`, `prod`), used by `TargetEnv` and the bridge. |
| Run folder | `<runRoot>/<ScriptName>/runs/<runId>/`: everything one run produced. |

---

## 3. Architecture

```
 VS Code + agent                          XrmToolBox (one process)
 ───────────────                          ─────────────────────────────────────────
 repo/scripts/**/*.cs  ◄── file watcher ──  XrmRun plugin
 repo/out/**                              ├─ Explorer (connections, repo tree, history)
 repo/.xrmrun/runs/**                     ├─ Editor tabs (AvalonEdit)
                                          ├─ Side pane (Params · Steps · Policy · APIs)
 xrmrun.ps1 ── named pipe ───────────────►├─ Bridge server (1 pipe per connection alias)
   validate / run / status                ├─ Script host
   ◄── streamed log + final JSON ─────────│   ├─ Const parser (Roslyn syntax tree)
                                          │   ├─ Compiler (Roslyn in-process, §14)
                                          │   ├─ Code guard (bridge runs)
                                          │   └─ Runner (steps, state, cancel, cleanup)
                                          └─ Service wrapper (per run)
                                              ├─ classify request → Layer A check
                                              ├─ DryRun / bypass headers / CallerId
                                              ├─ track creates, snapshot updates
                                              └─ cloned IOrganizationService → Dataverse
```

Components:

| Component | Target | Role |
|---|---|---|
| `XrmRun.Plugin` | .NET Framework (the version XrmToolBoxPackage requires; see §14) | XrmToolBox tool: UI, host, and the bridge of each tab's connection (when it starts and stops, the toolbar state, what a request gets). net48, confirmed by the spike (§14). |
| `XrmRun.Core` | netstandard2.0 | Message classifier, policy evaluation, run model, JSON contracts (the bridge protocol, §8.2, and its discovery file). Unit-tested and UI-free; no Roslyn, no Dataverse SDK. |
| `XrmRun.Host` | net48 | Script host: const parser, compiler, runner, service wrapper, run-folder writer, behind one entry point (script source + alias + `IOrganizationService` → run result). Also the bridge server (`BridgeServer`: pipe, ACL, alias lock, discovery file, its own threads), tested with real pipes. Tested with an in-memory fake service; no UI, no XrmToolBox. |
| `XrmRun.Abstractions` | netstandard2.0 | `IScript`, `Ctx`, `[Step]`, `[Cleanup]`. Referenced by scripts for IntelliSense and `dotnet build`. |
| `xrmrun.ps1` | Windows PowerShell 5.1 and PowerShell 7 | Agent CLI: a named-pipe client. Nothing to compile. |

---

## 4. Script format

### 4.1 File rules
- One `.cs` file contains one `public class` implementing `IScript`.
- UTF-8, with or without BOM. CRLF or LF. XrmRun preserves the existing BOM and line endings when it rewrites a const.
- Any folder under the repo's scripts root. The explorer mirrors the folder structure.
- The file must also compile with `dotnet build` against `XrmRun.Abstractions` + the Dataverse SDK, so the agent can check it locally.

### 4.2 Const grammar
A const is picked up by the side pane when it matches, on a single line:

```
const <type> <Name> = <literal>; // @host|@param [key=value ...]
```

- `<type>`: `bool`, `int`, `string`.
- `<literal>`: `true` / `false`, an integer, or a `"string"` with no escape sequences.
- Keys (all optional):

| Key | Applies to | Effect |
|---|---|---|
| `desc="..."` | all | Help text under the control. |
| `options=A\|B\|C` | string | Dropdown. |
| `min=` / `max=` | int | Number box with clamping. A value in the file outside min/max (or outside `options`) is refused at run time as `CompileError` `XR0001`, never silently clamped. |
| `type=user` | string | systemuser picker (§10.6). Stores the email (domainname); a GUID is accepted. |
| `type=env` | string | Dropdown of connection aliases (single value). |

Parsing uses the Roslyn syntax tree: field declarations with `const` and a trailing single-line comment. Any line that doesn't match is ignored by the side pane, but compiled normally.

### 4.3 Reserved `@host` consts

| Const | Type | Default if absent | Enforced by |
|---|---|---|---|
| `ScriptName` | string | file name without `.cs` | Run folder name (path characters and `..` are stripped). |
| `TargetEnv` | string, `type=env` | **none: the run is refused** | Must equal the alias of the connection the run targets. Exactly one value. |
| `DryRun` | bool | `true` | Wrapper: write requests are simulated (§6.5). |
| `BypassPlugins` | bool | `false` | Adds `BypassBusinessLogicExecution = CustomSync,CustomAsync` to every write (needs `prvBypassCustomBusinessLogic`). Fallback `BypassCustomPluginExecution` skips **synchronous custom logic only** and needs `prvBypassCustomPlugins`; when used, the log warns that async plugins still run. Microsoft-published logic is never bypassed. Verified in the spike. |
| `BypassFlows` | bool | `false` | Adds `SuppressCallbackRegistrationExpanderJob = true` to every write. Dataverse requires **no privilege** for it, so Layer A is the only gate. |
| `RunAs` | string, `type=user` | `""` (the connected user) | Sets CallerId for the whole run, if Layer A allows it (RunAs allowed, and the user in its allowed users when it lists any). The user, an email (domainname) or a systemuser id, is looked up once the run passed its checks and the Prod confirmation, before step 1; an unknown or disabled user fails the run before the script's first request. The cleanup, `ctx.DeleteTracked` and `ctx.RollbackUpdates` run as this user too, even inside an `As`. |
| `Cleanup` | `Always\|OnSuccess\|Never` | `Always`; **`Never` on Prod-tagged connections** | Whether `[Cleanup]` runs. |
| `TrackChanges` | bool | `true`; **`false` on Prod-tagged connections** | Snapshot of the old column values before each Update (§6.6). |

Dataverse still checks the bypass and impersonation privileges on the server. If they are missing, the run fails with Dataverse's own error.

Optional parameters can't be set through the `IOrganizationService` shortcut methods (`Create`, `Update`, `Delete`…), so the wrapper turns each shortcut call into its named request (`CreateRequest`, `UpdateRequest`…) before adding them.

### 4.4 Steps and cleanup

```csharp
[Step(1, "Arrange")]  public void Arrange(Ctx ctx) { ... }
[Step(2, "Act")]      public void Act(Ctx ctx)     { ... }
[Step(3, "Assert")]   public void Assert(Ctx ctx)  { ... }
[Cleanup]             public void Clean(Ctx ctx)   { ... }
```

- Step numbers are unique. Steps run in ascending order.
- A script without `[Step]` but with a `public void Run(Ctx ctx)` method is treated as one step.
- At most one `[Cleanup]` method.

### 4.5 Example

The shipped sample [samples/scripts/OutboxSharePointTest.cs](samples/scripts/OutboxSharePointTest.cs), which Host.Tests compiles and runs on the fake service:

```csharp
using System;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using XrmRun;

// End-to-end test: writing a new_outbox record fires a flow that creates the SharePoint folder, then a child outbox record
// (new_parentoutboxid) holding the flow's response. The test writes the outbox, waits for the child, saves its response, and
// cleans up after itself. With DryRun = true nothing is created, so no flow runs and step 2 has nothing to wait for: set DryRun
// to false to run the test for real, on Dev.
public class OutboxSharePointTest : IScript
{
    const string ScriptName = "OutboxSharePointTest"; // @host
    const string TargetEnv = "dev";       // @host type=env
    const bool DryRun = true;             // @host desc="Set to false to run the test: the flow fires on real writes only"
    const bool BypassPlugins = false;     // @host desc="Plugins create the child outbox"
    const string RunAs = "";              // @host type=user
    const string Cleanup = "Always";      // @host options=Always|OnSuccess|Never
    const int TimeoutSec = 120;           // @param min=10 max=600 desc="How long to wait for the child outbox"
    const string Target = "SharePoint";   // @param options=SharePoint|Outlook

    [Step(1, "Write outbox record")]
    public void Act(Ctx ctx)
    {
        // State outlives the run: drop what an earlier run found, so this run's cleanup only touches what this run made.
        ctx.State.Remove("childId");
        ctx.State.Remove("folderId");
        var outbox = new Entity("new_outbox");
        outbox["new_name"] = "XrmRun test " + DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss");
        outbox["new_target"] = Target;
        // XrmRun tracks every record this run creates, so the cleanup can delete it with ctx.DeleteTracked().
        outbox.Id = ctx.Service.Create(outbox);
        ctx.State["outboxId"] = outbox.Id;
        ctx.Log("Outbox created: ", outbox.ToEntityReference());
    }

    [Step(2, "Wait for child response")]
    public void Assert(Ctx ctx)
    {
        if (ctx.Run.DryRun)
        {
            ctx.Log("DryRun: the outbox was not created, so no flow runs and there is no child to wait for.");
            return;
        }
        var outboxId = (Guid)ctx.State["outboxId"];
        var child = ctx.PollUntil(() => FindChild(ctx, outboxId), TimeoutSec, 5);
        if (child == null) ctx.Fail("No child outbox after " + TimeoutSec + " s");
        ctx.State["childId"] = child.Id;
        ctx.State["folderId"] = child.GetAttributeValue<string>("new_folderid");
        ctx.Log("Child outbox: ", child.ToEntityReference(), ", SharePoint folder ", child.GetAttributeValue<string>("new_folderid"));
        ctx.Json("out/outbox-response.json", child);
    }

    [Cleanup]
    public void Clean(Ctx ctx)
    {
        // The flow created the child, not this run, so XrmRun did not track it: delete it here, before its parent.
        if (ctx.State.ContainsKey("childId")) ctx.Service.Delete("new_outbox", (Guid)ctx.State["childId"]);
        ctx.DeleteTracked();
        // XrmRun can't undo what happened outside Dataverse.
        if (ctx.State.ContainsKey("folderId")) ctx.Log("Delete the SharePoint folder ", ctx.State["folderId"], " by hand: XrmRun can't undo it.");
        // The child is gone: a later cleanup must not try to delete it again.
        ctx.State.Remove("childId");
        ctx.State.Remove("folderId");
    }

    static Entity FindChild(Ctx ctx, Guid outboxId)
    {
        var query = new QueryExpression("new_outbox") { ColumnSet = new ColumnSet("new_folderid", "new_response"), TopCount = 1 };
        query.Criteria.AddCondition("new_parentoutboxid", ConditionOperator.Equal, outboxId);
        var found = ctx.Service.RetrieveMultiple(query).Entities;
        return found.Count == 0 ? null : found[0];
    }
}
```

---

## 5. Script API (`Ctx`)

| Member | Description |
|---|---|
| `IOrganizationService Service` | Wrapped, cloned service for this run. Every call goes through Layer A checks, DryRun, bypass headers, CallerId and tracking. |
| `void Log(params object[] parts)` | Writes a log line. An `EntityReference` part is rendered as `account "Name" <id> <record link>` (the link only when the connection's web address is known); in the log pane, a URL or an existing repo path (such as `out/accounts.csv`) is clickable. |
| `string Link(EntityReference r)` | Record form URL for the current connection (`<web address>/main.aspx?etn=…&id=…&pagetype=entityrecord`). Fails the step when the web address is unknown. |
| `IDictionary<string, object> State` | Saved to JSON between steps and runs (§6.3). Values must serialize with Newtonsoft. |
| `void Csv(string path, IEnumerable<Entity> rows)` / `Csv(path, IEnumerable<object>)` | Writes CSV relative to the repo root and lists it in the run's files with its separator: UTF-8 with BOM (Excel), the separator of the Settings window (by default the PC's list separator, `;` on a French Windows), CRLF, RFC 4180 quoting (a field holding the separator is quoted); header = every column in first-seen order; raw values (lookup id, choice number, money amount, ISO dates, `.` decimals), never formatted labels. |
| `void Json(string path, object value)` | Same, as indented JSON (UTF-8, no BOM); Entity, EntityReference, choices and money as plain objects. |
| `void SaveFile(string path, byte[] bytes)` | Same, raw bytes (e.g. base64 from a Custom API response). |
| `void DownloadFileColumn(EntityReference r, string column, string path)` | Block download of a file or image column (`InitializeFileBlocksDownload`, then 4 MB `DownloadBlock`s, both Read, so allowed in DryRun). |
| `T PollUntil<T>(Func<T> probe, int timeoutSec, int intervalSec)` | Calls `probe` until it returns non-null, the timeout expires (returns null, logged) or Cancel is requested. Each attempt is logged. |
| `void Checkpoint(string label)` | Logs progress; stops here if Cancel was requested. |
| `void CheckCancel()` | Same without the log line. |
| `void Fail(string reason)` | Ends the run with `Failed` and the reason. |
| `void As(string user, Action<IOrganizationService> body)` | Runs `body` with CallerId = user (email or GUID) for every request of the run (`body` gets `ctx.Service`). Needs Layer A permission (RunAs allowed, the user in its allowed users when it lists any), else the run ends `Blocked` before the body runs. An unknown or disabled user fails the step. When `body` ends, even by an exception, the requests run as before; `As` calls nest. The log shows `As · <name> <email> · start` and `· end`. |
| `TryResult TryAs(string user, Action<IOrganizationService> body)` | As `As`, but when Dataverse refuses a request for want of access (PrivilegeDenied, unManagedIdsAccessDenied, PrincipalPrivilegeDenied, AccessDenied) the body stops there and the result is `Denied`, with `Privilege` (the `prv…` name Dataverse's message gives; null for a record the user may not touch) and `Message`. Any other error fails the step, including CannotActOnBehalfOfAnotherUser (the connected user lacks `prvActOnBehalfOfAnotherUser`). |
| `IReadOnlyList<string> RolesOf(string user)` | Names of the security roles given to the user directly (not through teams), sorted. Read as the connected user; an unknown user fails the step. |
| `void DeleteTracked()` | Deletes every record created in this run, in reverse order. |
| `void RollbackUpdates()` | Restores the old values saved by `TrackChanges`, in reverse order. |
| `RunInfo Run` | `RunId`, `Env`, `Mode` (Manual/Bridge), `Status` (inside Cleanup: the run's status so far), `CompletedSteps`, `LastCheckpoint`, `DryRun`. |

Every output path resolves against the repo root. A path outside it (`..`, a full path elsewhere, a junction or link that leads out), inside its `.xrmrun` or `.git` folder, or naming a Windows device (`NUL`, `COM1.txt`) fails the step. A file is written to a temporary file beside it first, so a write that fails part-way leaves the previous file.

The repo root is resolved by XrmRun (§11). XrmToolBox's own working folder is never used for relative paths.

---

## 6. Execution model

### 6.1 Validate
`validate` parses the script's consts and steps, checks the const grammar, compiles it, checks that `TargetEnv` names the alias, runs the code guard (§7.6) when the request comes from the bridge, then checks the `@host` consts against the connection's Layer A switches for that mode (§7.5), in the order a run checks them. The toolbar's Validate checks the editor buffer (even unsaved) against the tab's alias and the Manual switches, never guarded; a bridge validate reads the file from disk and checks it against the bridge's alias and the Bridge switches. The script is compiled but never loaded, so none of its code runs; nothing is sent to Dataverse and no run folder is made. The result is:
- `Valid`, with the const and step counts (`constCount`, `stepCount`) and the steps a run would take, all `Pending`;
- `CompileError`, with code, line, column and message for each error (`XR0001` for a const line, `XR0002` for a step rule, the compiler's own codes otherwise);
- `Blocked`, by the TargetEnv check, the code guard or a Layer A switch (`blocked.layer` `TargetEnv`, `Guard` or `A`), with the message the run would give: `BypassPlugins` or `BypassFlows` while bypass isn't allowed, `RunAs` while RunAs isn't allowed or naming a user outside the allowed users;
- `Failed`, when the source has no script class, no step and no `Run` method, or the bridge can't read the file.

The bridge streams the outcome's log lines (each compile error, the block message, then the one-line summary such as `Valid: 3 consts, 2 steps`) before the result. The grid (which requests a run may send) stays a run-time check: a Valid result's log says `The category grid is checked when the script runs: a request in a Deny category still blocks it then.` before its summary. `ctx.As` and `ctx.TryAs` calls are checked when they run, too.

### 6.2 Run
1. Resolve the source: a manual run uses the editor buffer, even if unsaved; a bridge run reads the file from disk.
2. Create the run folder and lock the tab (§10.9). Every run, including a `CompileError` or `Blocked` one, gets its folder and `run.json`.
3. Compile (cached by content hash).
4. Check `TargetEnv` against the connection's alias (exact match, ignoring case and surrounding spaces). A missing or different value ends the run as `Blocked` before any call is made.
5. Check approvals: real writes in a manual run on a Prod-tagged connection need the typed confirmation (§10.7) before any step. A refused confirmation ends the run `Cancelled` before any step, with the reason "Prod confirmation refused" in the log and the status line. A bridge run is asked nothing before it starts (XrmRun can't know what a script will send): it pauses just before its first real request in an `Approval` category and waits for the user's answer in XrmRun (§7.3).
6. Run the steps in order (all of them, or one with `--step N` / the step's Run button). Stop at the first failure, block or cancel. Remaining steps are `Skipped`.
7. Run `[Cleanup]` according to `Cleanup`, whatever the status.
8. Write `run.json` and `latest.json`, and unlock.

### 6.3 State
`ctx.State` is loaded from `<runRoot>/<ScriptName>/state.json` before the first step and saved after each step. This lets you run step 3 alone tomorrow with the IDs from step 2. The Steps tab has a "Reset state" button.
- After each step, `ctx.State` holds the values as read back from the JSON, so a step behaves the same alone or after the others. Types kept: string, bool, null, int, long, double, decimal, DateTime, Guid, EntityReference, lists and dictionaries of these; any other object comes back as a dictionary.
- The save is all-or-nothing per step: a value that can't be saved fails the step, names the key, and keeps the previous state.json.
- An unreadable state.json fails the run before step 1 and points to Reset state.

### 6.4 Concurrency
- One run per tab at a time. Several tabs may run in parallel (§10.1).
- Each run uses its own service instance, never the `Service` XrmToolBox hands over (other tools share it, so XrmRun never sets CallerId or anything else on it). The Host sets CallerId only on a service that declares it can take one (`ICallerIdService`, which the run's own instance implements), sets it before each request once the run chose a user, and puts it back to the connected user when the run ends, so the next run on that instance never inherits it. A run that needs to impersonate on a service without it fails ("this connection's service can't send requests as another user"). XrmRun tries `CrmServiceClient.Clone()` first (Microsoft documents it for OAuth connections only; it may return null), then `ConnectionDetail.GetCrmServiceClient(forceNewService: true)`. If both fail, the run ends as `Failed` with "This connection type can't give XrmRun its own service; reconnect with OAuth." The spike checks which XrmToolBox connection types support each.
- Layer A settings are keyed by the id of the `ConnectionDetail` XrmToolBox hands over, never by a clone's id (`ConnectionDetail.Clone()` creates a new id).
- Messages in the Solution category (import, export, publish) are serialised per environment through a queue inside XrmRun, the **publish lock**, because Dataverse rejects concurrent publishes. The environment is the connection's organization unique name, else its web address (case and a trailing slash don't count), never the alias: two aliases or two tabs on the same environment share one queue, across manual and bridge runs. Each real Solution request (or a batch or `ExecuteAsync` holding one) waits its turn, in the order they asked, and gives the lock to the next one as soon as it came back or failed. A queued request logs `Waiting for publish lock: <request> goes out once <request> of <ScriptName> ends (one Solution request at a time on this environment).`, then `Publish lock free: <request> goes out.`; a bridge client also gets `{"type":"waiting","reason":"publishLock"}` (§8.2). Cancel while it waits ends the run at once (nothing sent, nothing given back that the run did not hold). A Force stop waits for a request already sent (§6.7), so the lock goes on once that request came back; a surviving script never holds it, since every request it tries is refused first. A Solution write DryRun simulates takes no lock. The lock covers the request only: an `...Async` message (`ImportSolutionAsync`) answers once its job is queued, and the job runs on the server after the lock moved on.

### 6.5 DryRun
- Reads are real.
- Create: not sent; returns a new GUID and logs `[dry-run]`.
- Update, Delete, Associate, Disassociate, SetState, Assign, Merge: not sent; logged.
- `ExecuteMultiple` / `ExecuteTransaction`: each inner request is handled as above.
- `ExecuteAsync` of a write: not sent; logged with its background request (`[dry-run] SendEmail email <id> inside ExecuteAsync`); the response carries a new `AsyncJobId`.
- External sends (§7.2) are not sent: no email leaves, no AI credits are used (`Predict` gets an empty response); the log ends with a highlighted `⚠ would send N emails` line per kind.
- Custom APIs and unknown messages: not sent; an empty response is returned.
- Limit: later reads don't see simulated writes. Logic that reads back what it just created behaves differently in DryRun.

### 6.6 Tracking and rollback
- Every successful Create (direct or inside `ExecuteMultiple`), and every Upsert whose response says it created its record, is appended to `tracked.json` as soon as its response arrives. A cancel or crash leaves an accurate list.
- With `TrackChanges = true`, before each Update (and each Upsert that names its record by id) the wrapper retrieves the current values of the columns being updated and appends them to `tracked.json` once the write succeeded. This costs one extra Retrieve per Update, which is why it is off by default on Prod. An Upsert that creates its record is tracked as a create instead.
- `DeleteTracked()` and `RollbackUpdates()` replay these lists in reverse order. They don't undo side effects outside Dataverse (flows that ran, SharePoint or Outlook folders, emails, audit history); the script's own cleanup code handles those.
- A Create, an Upsert, or with `TrackChanges` an Update sent inside `ExecuteAsync` runs later as a system job: nothing is tracked for it, and the log warns `<request> inside ExecuteAsync runs in the background, so XrmRun can't undo it.`

### 6.7 Cancel
- **Cooperative.** Cancel sets a token. The run stops at the next safe point: before each Dataverse request, inside `PollUntil`, while it waits for an approval (§7.3) or for the publish lock (§6.4), between steps, or at `ctx.Checkpoint` / `ctx.CheckCancel`. A bridge client that closes the pipe cancels its run the same way (§8.2), except during `[Cleanup]`, which then goes on to its end; Cancel in XrmRun works on a bridge run too.
- **A request already sent finishes on the server.** For example, a 200-record `ExecuteMultiple` may be half applied. Tracked IDs reflect what came back.
- **Force stop can't interrupt a request being sent.** The abort waits until the request returns or the service gives up on it (its own timeout), so a hung request holds its run until then; a Solution request also holds the publish lock until then (§6.4), while the runs waiting behind it can still be cancelled. XrmRun doesn't abort from another thread instead: a late response could then still be written after the run ended.
- **Force stop.** It appears 10 s after Cancel if the run hasn't stopped. It aborts the run's thread (.NET Framework only), warns that the script may have stopped mid-write, and still attempts `[Cleanup]`, even when the aborted thread survives (stuck in a `finally` block or native code). The surviving script's service wrapper is then closed for good: every request it tries later is refused and logged (while the run's log is open) and never reaches Dataverse, and it can't set CallerId again. Cleanup runs on a service wrapper of its own, as the RunAs user, with its own Cancel and Force stop; the log says it runs while the stopped script is still running, run.json `cleanup` has `"besideSurvivingScript": true`, and the surviving-script bar says the cleanup ran beside it. The risk that remains: both still share the script object's fields and `ctx.State` in memory, so the cleanup may see values the stopped script is still changing; for that reason state.json is not saved after such a cleanup, and the log line says so.
- Inside `[Cleanup]`, `ctx.Run.Status` is `Cancelled` and `ctx.Run.LastCheckpoint` / `CompletedSteps` tell the script how far it got.

### 6.8 Statuses and exit codes

| Status | Meaning | CLI exit code |
|---|---|---|
| `Success` | All steps (and cleanup) passed. | 0 |
| `Failed` | Exception, `ctx.Fail`, or a Dataverse error. | 1 |
| `CompileError` | Compilation failed. | 2 |
| `Blocked` | A Layer A rule, the TargetEnv check, the code guard or a refused approval stopped the run. | 3 |
| `Cancelled` | Stopped by the user, a refused Prod confirmation (§10.7), or the approval timed out. | 4 |
| `TimedOut` | The CLI's `-TimeoutSec` expired. Only the CLI gives it: it closed the connection, and the run itself ends `Cancelled` in XrmRun (§8.3). | 5 |
| (none) | The bridge was unreachable or went away before its result, no live bridge exists for the alias, the script file can't be read or has no `TargetEnv`, or the CLI was called without what it needs (no path, an unknown command, `-TimeoutSec` below 1; arguments the bridge refuses, such as `-All` with `-Step`, give a `Failed` result instead). (An invalid `@host`/`@param` const is a `CompileError`, code `XR0001`, nothing compiled.) | 10 |

`Valid` (the result of `validate`) exits with 0.

---

## 7. Safety model

### 7.1 Two layers

| | Layer A: connection policy | Layer B: script `@host` consts |
|---|---|---|
| Set by | The user, in the XrmRun UI only | The user (side pane or editor) or the agent (file) |
| Stored | XrmToolBox settings, per connection (§11) | In the `.cs` file |
| Contains | Alias, environment tag, category grid, Custom API overrides, RunAs permission, bypass permission, run log root, bridge on/off | DryRun, bypass flags, RunAs, TargetEnv, Cleanup, TrackChanges |
| Rule | **Always wins.** A script value outside Layer A ends the run as `Blocked`; it is never silently downgraded. | Chooses the options within Layer A. |

### 7.2 Message classification
Every request leaving the wrapper is classified by message name:

| Category | Messages (non-exhaustive) |
|---|---|
| Read | Retrieve, RetrieveMultiple, WhoAmI, RetrieveEntity, RetrieveAllEntities, RetrieveAttribute, RetrieveMetadataChanges, RetrievePrincipalAccess, RetrieveUserPrivileges, RetrieveVersion, `Retrieve*` messages from the SDK |
| DataWrite | Create, Update, Delete, Upsert, Associate, Disassociate, Assign, SetState, Merge, CreateMultiple, UpdateMultiple, UpsertMultiple, GrantAccess, ModifyAccess, RevokeAccess; the email and fax senders (SendEmail, SendEmailFromTemplate, SendTemplate, SendBulkMail, SendFax, BackgroundSendEmail, DistributeCampaignActivity, PropagateByExpression); CalculateRollupField, CalculateActualValueOpportunity, GetNextAutoNumberValue, GetTrackingTokenEmail, Book, ImmediateBook, Reschedule; Predict |
| MetadataWrite | Create/Update/Delete Entity, Attribute, Relationship, OptionSet; InsertOptionValue, UpdateOptionValue, DeleteOptionValue, OrderOption; AddPrivilegesRole, RemovePrivilegeRole, ReplacePrivilegesRole, AddChannelAccessProfilePrivileges; ProvisionLanguage, ProvisionLanguageAsync, DeprovisionLanguage, ImportCardTypeSchema |
| Solution | ImportSolution, ImportSolutionAsync, ExportSolution, PublishXml, PublishAllXml, AddSolutionComponent, RemoveSolutionComponent, CloneAsPatch, CloneAsSolution, DeleteAndPromote |
| CustomAPI | Any message found in the environment's `customapi` table (cached per connection, refreshable) |
| Unknown | Everything else, including on purpose ExecuteWorkflow, SetFeatureStatus, UpdateFeatureConfig, SetDataEncryptionKey, TriggerServiceEndpointCheck |

- Read also holds CalculateTotalTimeIncident, InstantiateTemplate and Rollup: they return a value and store nothing.
- `ExecuteMultiple` and `ExecuteTransaction` are classified by their inner requests. `ExecuteAsync` is classified the same way by the one request it runs in the background, and checked against Layer A by it; a batch or an `ExecuteAsync` inside a batch or an `ExecuteAsync` is Unknown.
- Every message of the SDK XrmToolBox ships has an explicit entry. `Predict` (runs an AI Builder or Copilot Studio prompt, bound to `msdyn_aimodel`) has no request type in those DLLs and is listed on purpose.
- **External-send marker.** Messages that act outside Dataverse carry a kind next to their category: `email` (the email senders above), `fax` (SendFax), `AI call` (Predict). An `ExecuteAsync` carries the kind of its background request. Each such write, real or simulated, is an external send: after the steps and the cleanup the log gets one highlighted line per kind (`⚠ would send 3 emails`, `⚠ would make 1 AI call` in DryRun; `⚠ sent 3 emails` for real), the status line of a run that really sent adds the same warning (`Success (writes: 4 real, 0 simulated) ⚠ sent 3 emails`), and `run.json` lists them in `externalSends` (§8.4). The category alone decides what Layer A allows.
- The SDK table is checked first: a Custom API named like an SDK message keeps the SDK message's category, so a Custom API can never loosen a reviewed message. Only a name the SDK table doesn't list is looked up in the Custom API cache (matched on `uniquename`, case ignored).
- The Custom API cache is read from the connection the first time the APIs tab is shown or a run sends a message the SDK table doesn't list, and kept for the session; Refresh in the APIs tab reads it again. If Dataverse refuses the read (no privilege on `customapi`), the run logs a warning once and such messages stay Unknown.
- The table lives in `XrmRun.Core` and is unit-tested.
- **Message overrides.** The Settings window's **SDK messages** tab lists the default classification (message, default category, external-send kind, the category runs use) with a search. The user can give any message another category, or classify a name the tool doesn't list: typed in (letters, digits and underscores), or found with **Find in this environment**, which reads the tab connection's `sdkmessage` table (a UI read, not gated by Layer A, like the Custom API list) and adds the names the tool doesn't list and that aren't the connection's Custom APIs, shown as Unknown (until the Dataverse checks, only against the self-test's fake service; on a real connection the button is off). When the Custom APIs can't be read, the window says they may show as found. The categories offered are Read, Data write, Metadata write, Solution and Unknown; `ExecuteMultiple`, `ExecuteTransaction` and `ExecuteAsync` keep going by their inner requests and take no override. An override replaces the default of its message on every connection (global to the user, saved outside the repo; Custom API overrides stay per connection), so a new SDK message needs no tool update: it stays Unknown, denied by default, until the user classifies it. A Custom API of the connection keeps CustomAPI whatever the overrides say, and the external-send kind stays with the message. A change that loosens a message (its new category comes earlier in Read, Data write, Custom API, Metadata write, Solution, Unknown) asks first, naming both categories and, for Read, that the message then runs in DryRun too; tightening asks nothing. Reset gives a message its default back (and asks when that loosens it). An override equal to the default is not kept. A run uses the overrides saved when it starts; a request blocked in a category an override gave says so: `Request: Create account  (category Unknown, from Settings › SDK messages)` and `Unblock: Policy › Unknown message › Manual, or Settings › SDK messages › Create`.

### 7.3 Category grid
For each connection, each category has a **Manual** value and a **Bridge** value:

| Value | Manual | Bridge |
|---|---|---|
| `Deny` | ✓ | ✓ |
| `DryRun only` | ✓ (write categories) | ✓ (write categories) |
| `Approval` | — | ✓ (the user's answer in XrmRun before the category's first real request) |
| `Allow` | ✓ | ✓ |

A request in a `Deny` category, or a real write in a `DryRun only` category, ends the run with:

```
BLOCKED by Layer A — connection "Contoso Stage" (stage)
Request: Update account 3f2a…  (category DataWrite)
Rule: DataWrite = DryRun only for bridge runs; script set DryRun=false
Unblock: Policy › Data write › Bridge, or run it manually
```

The same information goes into `run.json.blocked`.

- The check runs on every request before it leaves, in DryRun too: a `Deny` category blocks even a write DryRun would only simulate. `DryRun only` lets simulated writes through and blocks real ones. `Allow` sends (a write still simulated under DryRun). Unknown follows its cell like any category (Deny by default on every tag but Dev, Manual column, §7.4).
- A batch (`ExecuteMultiple`, `ExecuteTransaction`) is checked whole before any of its requests leaves, its reads included: its first inner request outside Layer A blocks it, named `Create account inside ExecuteMultiple`. A malformed batch (no Settings, empty, nested) is refused first, as Dataverse refuses it.
- The cleanup's requests, `ctx.DeleteTracked` and `ctx.RollbackUpdates` included, are checked the same way.
- `Approval` (Bridge column only): the run pauses just before its first request in that category that really leaves, and XrmRun asks the user in a dialog: the connection and its alias, the script (with a link that opens the file), the request and its category, the script's DryRun. The log gets `Waiting for approval in XrmRun: <request> (category <Category>).` and the client a `waiting` line (§8.2). A write DryRun only simulates goes without asking; a read under DryRun is sent, so it asks. One answer covers the category for the rest of the run, cleanup included: **Approve** lets its requests go; **Refuse** (or closing the dialog, or no one to ask, or the tool closing while the question is open or still about to show) ends the run `Blocked` (`blocked.layer` `Approval`) and later real requests of that category are blocked without asking again; no answer within 10 minutes (§8.3) ends the run `Cancelled` with the reason `Approval timed out`, the category counting as refused. The dialog is not modal, so the tab's Cancel button stays usable: a Cancel while it waits (the user's, or the client leaving) stops the run at once and the dialog goes away. Two requests of one category sent at once get one question. A batch asks for its requests in an `Approval` category once nothing else in it is refused, before any of them leaves. The rule lives in one Core function (`LayerACheck.NeedsApproval`). A refusal shows:
  ```
  BLOCKED by approval — connection "Contoso Stage" (stage)
  Request: contoso_RecalculateScore  (category CustomAPI)
  Rule: CustomAPI = Approval for bridge runs, not approved in XrmRun
  Unblock: approve it when XrmRun asks, Policy › Custom API › Bridge, or run it manually
  ```
- In strictness, `Approval` sits between `DryRun only` and `Allow`: it can send a real write once approved, `DryRun only` never does.
- While the tag is only a guess, runs follow the defaults of Other (of Prod when Prod is the guess). A stored cell that can't hold its value (Approval in the Manual column, DryRun only on Read, a value XrmRun doesn't know) counts as Deny, and each run logs a line naming it. A category listed twice takes its stricter value; a missing one is Deny.
- A Custom API override (§7.5) wins over the Custom API cell for that API, an `Approval` cell included (Allow sends without asking): Allow sends it (simulated under DryRun), Deny blocks it, in DryRun too, with `Rule: Custom API contoso_RecalculateScore = Deny for manual runs (override)` and `Unblock: APIs › contoso_RecalculateScore › Manual`. Inherit follows the cell. Overrides are checked like cells: one that can't hold its value counts as Deny, an API listed twice takes its stricter value, and while the tag is a guess no override applies.
- A Layer B value outside the switches of §7.5 (BypassPlugins or BypassFlows while bypass isn't allowed, RunAs while RunAs isn't allowed or naming a user outside its allowed users) blocks the run before any request, with the same message minus the Request line. A `ctx.As` or `ctx.TryAs` outside them blocks the same way before any of its requests (`Rule: RunAs is not allowed for manual runs; script called As("…")`), even if the script catches it.
- The allowed users are matched on their text, with no request sent: an email matches the same email (case ignored), a GUID the same GUID however it is written. A list holding an email doesn't let a script name that user by its GUID.
- XrmRun's own user lookups for RunAs, As, TryAs and RolesOf are reads checked like the script's, sent as the connected user.
- **UI reads are not script requests and are not gated by Layer A:** the user picker's systemuser list (§10.6) and the Custom API list (§10.5) are read by XrmRun itself, straight from the connection, never through a run's `ctx.Service`.

Presets fill the Bridge column: `ReadOnly`, `Data` (Read, DataWrite, CustomAPI), `Metadata` (Read, MetadataWrite, Solution), `Full`.

### 7.4 Defaults per environment tag

| Tag | Manual | Bridge | Bridge on by default | Other |
|---|---|---|---|---|
| Dev | All Allow | Data preset | Yes | — |
| UAT / Sandbox / Other | All Allow, Unknown Deny | Read Allow, DataWrite DryRun only, CustomAPI Approval, rest Deny | No | — |
| Prod | All Allow, Unknown Deny | Read Allow, rest Deny | No | Red banner; DryRun default true; real writes in manual runs need the env name typed; Cleanup default Never; TrackChanges default off |

The user may raise any value, including on Prod. Raising a Prod Bridge value above Read, or turning on a Bridge switch on Prod (RunAs allowed, bypass flags allowed, unrestricted code, the bridge itself), shows a warning that this is at your own risk. The tag is guessed from the URL and XrmToolBox environment highlighting, then confirmed by the user.

### 7.5 Other Layer A switches (per connection, Manual and Bridge separately)
- **Custom API overrides:** Inherit / Allow / Deny per API, in the APIs tab, for Manual and Bridge separately (§7.3 for how they apply). An Allow override for bridge runs on Prod warns that it is at your own risk, as a raised cell does. Changing a confirmed tag drops them with the rest of the grid. The Prod confirmation counts the Manual ones.
- **RunAs allowed:** off by default for Bridge; optional list of allowed users (emails or systemuser ids) for RunAs, As and TryAs, edited under the switches in the Policy tab. An empty list lets them name any user, so on Prod removing the last Bridge user warns that it is at your own risk.
- **Bypass flags allowed:** Bridge default on for Dev, off for the other tags.
- **Unrestricted code via bridge:** default off; see §7.6.

### 7.6 Code guard (bridge runs)
Unless "Unrestricted code via bridge" is on, a bridge run is refused (`Blocked`, with the rule and the source line) if the script's semantic model references any of:
- reflection: `System.Reflection` members other than `typeof` / `nameof`; `Activator`; `Assembly.Load*`
- `System.Net` (HTTP, sockets)
- `System.Diagnostics.Process`
- P/Invoke (`DllImport`), `AppDomain`, `System.Runtime.InteropServices.Marshal`
- direct Dataverse clients: `ServiceClient`, `CrmServiceClient`, `OrganizationServiceProxy`, `OrganizationWebProxyClient` constructors
- XML read from a string that may be a URL: the `string` overloads of `XDocument.Load`, `XElement.Load`, `XmlDocument.Load`, `XmlReader.Create`, the `XmlTextReader` and `XPathDocument` constructors, `XslCompiledTransform.Load` and `Transform`, `XslTransform.Load` and `Transform`, `XmlSchemaSet.Add(namespace, schemaUri)`, `DataSet.ReadXml`, `ReadXmlSchema` and `InferXmlSchema`, `DataTable.ReadXml` and `ReadXmlSchema` (scripts don't reference `System.Data` today), and any use of `XmlUrlResolver`. `XmlSchema.Read` takes no string: given an `XmlReader` built from a string, that `XmlReader.Create` is what is refused. Their `Stream`, `TextReader` and `XmlReader` overloads, `XDocument.Parse` and `XmlDocument.LoadXml` stay allowed.
- XSLT with scripts enabled: `XsltSettings.TrustedXslt`, the `XsltSettings` constructor's `enableScript` or an `EnableScript` assignment (plain, in parentheses, or through a tuple: `(s.EnableScript, n) = (value, 1)`) unless it is the constant `false`; a tuple deconstructed from anything but a tuple literal counts as enabling.

- A reference is what Roslyn resolves a name to, so a type alias (`using P = System.Diagnostics.Process;`), `using static`, a namespace alias and `global::` lead to the same refusal. A `using` directive alone is no reference. Reflection also covers what reaches members or creates objects by name or by `Type` outside `System.Reflection`: `Type.InvokeMember`, `Type.GetType(name)`, `Type.GetTypeFrom*`, `Delegate.CreateDelegate` and `DynamicInvoke`, `TypeDescriptor`, `PropertyDescriptor`, `EventDescriptor`, `FormatterServices`; any reference to `System.Linq.Expressions` (an expression tree built by member name and compiled) is refused too. Reading a member's `Name` (`ex.GetType().Name`) is allowed. A class that derives from one of the Dataverse clients, or from their bases (`ServiceProxy`, `WebProxyClient`) and discovery siblings, counts as building one.
- It applies to bridge validates and bridge runs, never to manual runs (Run or Validate in XrmRun). The switch is read from the policy runs follow: while the tag is only a guess, it is off.
- The first refused reference in source order blocks, with the §7.3 message shape: `blocked.rule` is `<what> is not allowed in bridge runs`, `blocked.request` the source line (`line 12, Process.Start("notepad.exe")`, trimmed, without its final `;`, cut at 100 characters):

```
BLOCKED by the code guard — connection "Contoso Dev" (dev)
Code: line 12, Process.Start("notepad.exe")
Rule: System.Diagnostics.Process is not allowed in bridge runs
Unblock: Policy › Unrestricted code, or run it manually. The code guard is not a sandbox: it only catches shortcuts.
```

The guard stops scripts that would bypass the wrapper by mistake or by shortcut. It is not a sandbox (§12): it looks at the names Roslyn resolves, so code that reaches a member through a string some other way gets past it, and XML read from a stream can still fetch a URL its DTD or an `xsl:import` names. File access (`File.*`, `Directory.*`) and the registry are not guarded: a bridge script may read and write files and registry keys with your Windows rights.

### 7.7 TargetEnv
- Exactly one alias. A mismatch with the target connection ends the run as `Blocked`.
- While the script's `TargetEnv` names another alias than its tab's connection (case and surrounding spaces don't count), the tab shows the **TargetEnv mismatch bar** under the lock bar: `TargetEnv is "dev" but this tab runs on Contoso UAT (alias "uat"). XrmRun blocks runs here until they match.` Its button (`Set TargetEnv to "uat"`) writes the connection's alias into the const by the Params tab's rules (§10.5): only that literal changes, in the buffer, and in the file at once when the buffer has no unsaved edits. The bar follows the buffer, the tab's connection and its alias as they change; it is locked with the tab during a run. No bar shows when the script has no `TargetEnv` (or its line breaks the const grammar), since there is no literal to rewrite (Validate and Run say which line to add), nor when the connection has no alias yet. Like the lock bar, it lies over the editor's top edge and the text moves down under it, so it resizes no window.
- It also routes bridge runs (§8.3).

### 7.8 Recommendation for production
For a guarantee enforced by Dataverse rather than by XrmRun, connect XrmToolBox to Prod with a Dataverse user that has read-only roles.

---

## 8. Agent bridge and CLI

### 8.1 Bridge server
- One named pipe per connection whose bridge is on: `\\.\pipe\xrmrun-<alias>`. It serves while that connection is open in an XrmRun tab, its bridge switch (Policy tab) is on, its tag is confirmed (a guessed tag runs as Other, which has no bridge) and its alias can name a pipe: letters, digits, `-`, `_` and `.`, starting with a letter or a digit, at most 64 characters, not a Windows device name (`con`, `nul`, `com1`...). Several open connections with their switch on give several pipes.
- The ACL allows only the current Windows user, plus an explicit Deny for network logons (ADR-0003). There is no network port.
- Off by default except on Dev; the switch is per connection. The pipe and the discovery file go away when the switch goes off, the alias or the connection changes, or the tool closes. Turning it off cancels nothing that is running, but refuses new requests: the pipe takes no new connection, and a request that arrives after on a connection opened before gets a refusal (§8.2).
- Two XrmToolBox instances can't serve the same alias, nor two XrmRun tabs in one (aliases that differ only by case are the same alias). A per-session lock named after the alias decides; the second one doesn't start its pipe, and the toolbar says who holds the alias (`Bridge off · XrmToolBox (process 4242) already serves the alias "dev". ...`, from the discovery file). It tries again at the next change of its connection, alias or Policy tab.
- Discovery: when a pipe starts, XrmRun writes `%LOCALAPPDATA%\XrmRun\bridges\<alias>.json` (`alias`, `pipe`, `connectionName`, `url`, `tag`, `pid`, `startedUtc`; `tag` is the tag runs follow), written whole under a temporary name first, and deletes it when the pipe stops. There are no secrets in it. An XrmToolBox that was killed leaves its file behind; the CLI flags it as stale (pid or pipe gone) and the next bridge on that alias replaces it.
- The bridge runs on its own threads, never `WorkAsync`: one accepts connections, one per client reads its request, calls XrmRun and writes the lines back.

### 8.2 Protocol
Newline-delimited JSON over the pipe, UTF-8 without BOM. One request per connection: the client sends one line, the bridge streams its lines back and closes the connection after the result.
- Request: `{"v":1,"cmd":"validate"|"run","path":"<absolute path>","step":2|null,"all":true|false}`. `path` is the script's full path inside the repo folder (case and `..` don't matter; the repo folder itself is not a script). A run with neither `step` nor `all` runs every step; `step` starts at 1 and can't come with `"all":true`. Fields XrmRun doesn't know are ignored. A client that sends nothing within 30 s is dropped.
- Responses, streamed:
  - `{"type":"log","line":"..."}`
  - `{"type":"waiting","reason":"approval"|"publishLock"}`
  - `{"type":"result","result":{...run.json...}}`, always last
- A request XrmRun doesn't take gets one `result` line and nothing else, never a crash: status `Failed`, the reason as the only `errors` entry (type `Fail`), `runFolder` null (no run happened, so no run folder), `mode` `Bridge`, `env` the bridge's alias, `file` the path or null. The reasons: an empty line or one that isn't one whole JSON object, `v` missing or not 1, `cmd` missing or unknown (case counts: `run`, not `Run`), no path, a path that isn't full or isn't valid, a path outside the repo folder or no repo folder set, a step below 1 or a step with `all`, a bridge that stopped meanwhile (switch off, alias or connection changed), an unexpected error in XrmRun. The CLI then exits 1.
- `validate` is answered as §6.1 says, and XrmRun's log gets one line for it: `[bridge] Validate · <path> · <outcome>`, in the log of the tab showing that file on the bridge's connection, else of the tab shown. A validate opens no tab.
- `run` reads the file from disk and runs it as mode `Bridge` (§6.2) in the script tab showing that file on the bridge's connection, else in the untouched starter tab of that connection, else in a new tab opened on the file (§10.1). That tab is brought to the front unless the tab shown is another one with a run of its own in progress; a tab not shown runs and logs the same. The Bridge column, the Bridge Custom API overrides and the Bridge switches apply, the code guard (§7.6) runs after `TargetEnv` and before the script's code loads, and the Prod confirmation is never asked. Each log line goes to the client as it is written (without the `[bridge]` prefix XrmRun's log gives it, §10.8), then the `result` line carries the run's whole run.json (§8.4). A file that can't be read gets a `Failed` result as above.
- That file's tab busy with another run (manual or bridge) or with Reset state, or the Settings window open, makes the request wait (runs of other files go to their own tabs and don't wait): the client gets the log line `Waiting for the current run in XrmRun to end.` once, then the run starts when the tab is free. There is no queue order between several waiting requests. A bridge that stops while a request waits (switch off, alias or connection changed) refuses it.
- A Solution request that waits for the publish lock (§6.4) sends `{"type":"waiting","reason":"publishLock"}` once per request that waits, after its `Waiting for publish lock: ...` log line.
- A run that pauses for an approval (§7.3) sends `{"type":"waiting","reason":"approval"}` once per question, after the log line `Waiting for approval in XrmRun: <request> (category <Category>).`; the log then says the answer (`Approved in XrmRun: every <category> request of this run goes out.`, `Approval refused in XrmRun.`, `Approval timed out: no answer in XrmRun within 10 minutes.`) and the run goes on, ends `Blocked` or ends `Cancelled`.
- The client closing the pipe (it gave up, timed out or was killed) cancels its run at the next safe point (§6.7), as Cancel does: the run ends `Cancelled` with the reason `The agent's client closed the connection.`, XrmRun's log says so, and the pipe instance closes at once. A client that leaves while its request waits for the tab leaves nothing to cancel; one that leaves while the steps wait for an approval cancels the run at once and the dialog goes away. A client that leaves during `[Cleanup]` lets the cleanup run to its end (the user's own Cancel and Force stop still stop it; an approval the cleanup waits for stays asked, since the user answers it); XrmRun's log says `The agent's client closed the connection. The cleanup goes on to its end.`, and a run whose steps and cleanup passed then ends `Cancelled` with the client's reason.

### 8.3 CLI: `xrmrun.ps1`
```
xrmrun.ps1 validate <path> [-Quiet]
xrmrun.ps1 run <path> [-All | -Step N] [-TimeoutSec 1800] [-Quiet]
xrmrun.ps1 status                       # lists the bridges of the discovery folder, live or stale
```
- Ships with the tool in `Plugins\XrmRun\cli\xrmrun.ps1`; the Settings window shows its full path and the agent snippet with it (§11).
- Runs in Windows PowerShell 5.1 and PowerShell 7 (`powershell -NoProfile -ExecutionPolicy Bypass -File cli\xrmrun.ps1 ...`, or `pwsh -File`). A relative `<path>` is relative to the current folder; the CLI sends the full path.
- Reads `TargetEnv` from the file (simple const regex: the first `const string TargetEnv = "..."` line not commented out) and connects to that alias's pipe. If the file has no `TargetEnv`, or there is no live bridge for the alias, it exits with code 10, says why, and lists the bridges it found.
- `status` lists each discovery file (§8.1) with its alias, pipe, connection, tag, URL and process id, as `live` or `stale` (its XrmToolBox process or its pipe is gone, or the file can't be read). It exits 0.
- Prints the log lines as they stream, then the result JSON on its own final line, prefixed `XRMRUN-RESULT `, as the bridge sent it. Redirected output is UTF-8.
- `-Quiet` (validate and run) leaves out the log lines and prints the rest as without it: the `(waiting: ...)` lines, the CLI's own `xrmrun:` messages (usage, exit 10, `-TimeoutSec` expired) and the `XRMRUN-RESULT` line. The run's whole log stays in its run folder's `log.txt` (§9); a validate has none. Exit codes are the same. An agent uses it by default, so it pays only for the lines it reads (§17).
- Exit codes are listed in §6.8. Missing or bad arguments (no path, `-TimeoutSec` below 1, an unknown command) exit 10 with the usage. `-All` with `-Step` reaches the bridge, which refuses it (exit 1).
- Closing the connection (`-TimeoutSec` expired, Ctrl+C, the process killed) cancels the run in XrmRun at its next safe point (§8.2). When `-TimeoutSec` expires the CLI prints `XRMRUN-RESULT {"v":1,"status":"TimedOut","reason":...,"env":...,"mode":"Bridge","runId":...,"runFolder":...}` (`runId` and `runFolder` from the run's first log line, null if none came yet) and exits 5; that run's own run.json then says `Cancelled` with the reason `The agent's client closed the connection.`
- Prints a `waiting` line as `(waiting: approval)` while the run waits for the user's approval in XrmRun (§7.3), `(waiting: publishLock)` while a Solution request waits for the publish lock (§6.4; no timeout of its own: `-TimeoutSec` counts it). Approval timeout: 10 minutes, then the run ends `Cancelled` with the reason `Approval timed out` (exit 4); a refusal ends it `Blocked` (exit 3). The bridge check shortens the timeout with a test-only setting of the self-test (`XRMRUN_APPROVAL_TIMEOUT_MS`, read only when `XRMRUN_SELFTEST` is set). `-TimeoutSec` counts the wait too.

### 8.4 Result JSON (`run.json`)
```json
{
  "v": 1,
  "runId": "20261130-115210-a3f9",
  "script": "MigrateAccounts",
  "file": "scripts/migrations/MigrateAccounts.cs",
  "env": "dev", "connection": "Contoso Dev", "tag": "Dev",
  "mode": "Bridge",
  "status": "Success",
  "reason": null,
  "startedUtc": "2026-11-30T10:52:10Z", "durationMs": 8312,
  "dryRun": true,
  "steps": [{"n":1,"title":"Load legacy accounts","status":"Success"}],
  "lastCheckpoint": "Batch 6/6",
  "cleanup": null,
  "writes": {"real": 0, "simulated": 1240},
  "externalSends": {"count": 1, "list": [{"message":"SendEmail","kind":"email","target":{"logicalName":"email","id":"..."},"simulated":true}]},
  "blocked": null,
  "errors": [],          // [{"message":"...","step":2|null,"type":"Fail"|"Exception"|"Dataverse","exception":"System.InvalidOperationException"|null}]
  "compileErrors": [],
  "files": [{"path":"out/accounts.csv","separator":";"}],
  "runFolder": ".xrmrun/runs/MigrateAccounts/20261130-115210-a3f9"
}
```
`env` is the connection's alias, `connection` its name (null when there is none), and `tag` the tag the run enforced: `Dev`, `UAT`, `Sandbox`, `Prod` or `Other`, an unconfirmed guess counting as `Other`, or as `Prod` when Prod is the guess (§7.4, §10.7).

`cleanup` is null when the script has no `[Cleanup]` method, else `{"mode":"Always"|"OnSuccess"|"Never","status":"Success"|"Failed"|"Blocked"|"Cancelled"|"Skipped"}`, plus `"besideSurvivingScript": true` when it ran while the steps' script survived a Force stop (§6.7). An error raised in the cleanup has `"step": null` and an extra `"cleanup": true`; it never changes a run that was already Failed, Blocked or Cancelled, and makes a run whose steps all passed take the cleanup's status (§6.8).

`reason` says why a `Cancelled` or `Blocked` run ended, as the status line does: the Blocked rule and request (`DataWrite = Deny for manual runs: Create account.`), `Prod confirmation refused`, `Cancelled by the user`, `The agent's client closed the connection.` (§8.2), `Approval timed out` (§7.3), or a Force stop's warning. A refused approval is a Blocked rule like any other (`CustomAPI = Approval for bridge runs, not approved in XrmRun: contoso_RecalculateScore.`). It is null for every other status.

`externalSends` lists every write that acts outside Dataverse (§7.2), real or simulated, in order: its message (`ExecuteAsync` for one sent that way), its kind (`email`, `fax`, `AI call`), the record it targets (a SendEmail's email) or null, and whether DryRun kept it from being sent. `count` is the length of `list`; both are there, empty, for a run without any. The bridge result carries them (phase 4).

`files` lists each output file once, in the order first written: its repo-relative `path` and, for a CSV written by `ctx.Csv`, the `separator` it uses (`","`, `";"`, `"\t"`, `"|"`), null for any other file. A reader splits a CSV on that separator, never on a guess.

`blocked`, when set, holds `{"layer":"A"|"TargetEnv"|"Guard"|"Approval","rule":"...","category":"DataWrite","request":"Update account <id>"}`. For the code guard, `category` is null and `request` is the source line (§7.6).

A validate's result (§6.1) has the fields of run.json that apply to it: `v`, `script`, `file`, `env`, `connection`, `mode`, `status` (`Valid`, `CompileError`, `Blocked`, `Failed`), `reason`, `blocked`, `errors`, `compileErrors`, plus `constCount`, `stepCount` and `steps` (each `Pending`), and `runFolder` null (no run happened).

```json
{"v":1,"script":"MigrateAccounts","file":"scripts/migrations/MigrateAccounts.cs","env":"dev","connection":"Contoso Dev","mode":"Bridge",
 "status":"Valid","reason":null,"constCount":4,"stepCount":2,"steps":[{"n":1,"title":"Load legacy accounts","status":"Pending"},{"n":2,"title":"Write","status":"Pending"}],
 "blocked":null,"errors":[],"compileErrors":[],"runFolder":null}
```

### 8.5 Locking
While any run is in progress in a tab, its editor, parameters, connection selector, policy, Settings button and bridge toggle are locked. The lock is the tab's own: another tab, even on the same connection, stays usable, and a Layer A change made there applies from the next run, since a run takes its policy when it starts (§10.1). Cancel stays available, and the Steps tab shows progress live. For bridge runs, the side pane switches to Steps automatically and the lock bar names the file (`Bridge run of MigrateAccounts.cs in progress. ...`). A bridge run leaves the editor's buffer as it is: the Steps tab shows the steps of the file it runs, and after a run of another file than the editor's (or of its file while the buffer has unsaved edits), the editor's steps again. An agent's request doesn't apply a run root the user is still typing in the Policy tab.

---

## 9. Run outputs

```
<repo>/
  scripts/...                         # scripts (any structure)
  out/...                             # files the scripts write (script's choice)
  .xrmrun/                            # git-ignored by default
    runs/<ScriptName>/
      state.json                      # ctx.State, shared across runs
      latest.json                     # copy of the last run.json
      <runId>/                        # runId = yyyyMMdd-HHmmss-xxxx (UTC)
        script.cs                     # exact source that ran (the buffer for unsaved manual runs)
        params.json                   # resolved @host and @param values
        log.txt                       # written live
        writes.json                   # every write: real or simulated, category, target, runAs (the user's email, null for the connected user)
        tracked.json                  # creates + update snapshots
        run.json                      # final result (§8.4)
```

- The run root is a Layer A setting (default `<repo>/.xrmrun/runs`), so a script can't redirect or hide it. `ScriptName` is sanitised. A relative run root stays inside the repo (junctions followed); a full path may point anywhere the user chose; neither may be the repo root itself or inside `.git`. A run root that can't be used ends the run `Blocked` (layer A) before compiling, its run folder then going to the default run root. `state.json` lives under the run root too.
- The first log line is `Run <runId> → <run folder>`, clickable.
- Manual runs are logged the same way.

---

## 10. User interface

### 10.1 Layout
One XrmToolBox tool window:
- **Toolbar:** New, Open, Save, Save As, Validate, Run all, Cancel / Force stop, Settings (opens the Settings window, §11), and, on the right, the state of the tab's agent bridge with the pipe name: `Bridge on · \\.\pipe\xrmrun-dev`, `Bridge off`, or `Bridge off · <why>` when the switch is on but the bridge can't serve (tag not confirmed, no alias or one that can't name a pipe, another bridge on the alias). A dot comes before that text: solid grey while the bridge is off, a hollow light-grey circle while it listens with no bridge run in progress on the tab's connection, and the connection's tag colour (red on Prod) while one is, in any tab, shown or not. Then the text names the run as a link to its tab, `Agent running · SyncSharePoint.cs`, or counts several, `2 agent runs`, whose click lists their files, each showing its tab. A validate doesn't count, being no run. A bridge turned off (or stopped by an alias or connection change) during a bridge run it took keeps showing that run while it lasts, since turning it off cancels nothing (§8.1): `Agent running · SyncSharePoint.cs · bridge off`, tooltip "Bridge turned off. This run goes on to its end; no new agent request is accepted.", then `Bridge off` once it ends. An agent run that stopped midway (Cancelled, Force stop, the agent's client gone, an approval timed out; not Success, Failed or Blocked, which ran to their end) leaves an amber ⚠ and `Agent run stopped · SyncSharePoint.cs`, a link to its tab, until the user clicks it or another agent run on that connection starts; a run in progress shows first. With several, it names the newest and its click lists them, newest first. The dot doesn't blink and changes only when the state does. The switch itself is in the Policy tab, the only place Layer A changes; a click on the state shows that tab, unless it names agent runs.
- **Left: Explorer** (§10.3). Connections (alias, tag colour), the scripts root's tree with search, run history of the current script.
- **Centre:** script tabs, the connection bar (connection dropdown, tag, URL, Prod banner), the lock bar and under it the TargetEnv mismatch bar (§7.7), both laid over the editor's top edge, and the editor.
- **Bottom:** log, with clickable record links and file paths, and the tab's status line.
- **Right: side pane** with the tabs Params · Steps · Policy · APIs.

Each **script tab** holds one script and everything about it: its editor buffer, its connection bar, its lock bar, its side pane (Params and Steps of its script; Policy and APIs of its connection), its log and its status line. The toolbar acts on the tab shown; Run, Validate, Cancel / Force stop and Settings follow that tab's state, and Open always works (it opens or shows another tab). A tab's header shows the file name (`Untitled` for a buffer never saved), `● ` before it while the buffer has unsaved edits, `▶ ` while the tab runs, and a close box (a middle click closes too).
- One run per tab; several tabs may run at once, each locked alone (§6.4, §8.5). A tab not shown keeps running and logging.
- Closing a tab whose run is in progress is refused: the tab is shown and its status line says to cancel the run first. Closing a tab with unsaved edits asks first: save then close, close without saving, or keep it (`Untitled` asks only whether to lose the edits). Closing the last tab leaves a starter tab.
- The **starter tab** is the unsaved `Untitled` script XrmRun shows when no file is open, aimed at the Settings window's `TargetEnv` of a new script. Untouched (not edited, never run), it gives its place to the next file opened, by Open or by a bridge run.
- Tabs on one connection share its Layer A, Custom API list and users: a change in one tab's Policy or APIs tab shows in the others at once. A run takes its policy when it starts, so a change made meanwhile in another tab applies from the next run.
- On start, XrmRun reopens the files that were open in tabs when it last saved them (on each open or close of a tab, and when the tool closes), clean, from disk, on the main connection, and shows the tab that was shown; a file gone since is left out. With none, it shows the starter tab. The list is saved with the user's settings (§11); unsaved edits are not kept.

### 10.2 Connections
- Uses XrmToolBox's main connection plus additional connections (multi-connection plugin support: the tool derives from `MultipleConnectionsPluginControlBase`). Additional connections belong to this XrmRun tool and last while it is open: XrmRun doesn't save them, so after a restart they are added again. Layer A stays saved under each connection's id (§11), so it is back when the connection is.
- Each tab has its own target connection, picked in the dropdown of its connection bar: the main connection first, then the additional ones in the order they were added, each named with its alias (`Contoso UAT (uat)`), then **Add a connection...**, which opens XrmToolBox's Connect dialog and moves the tab to the connection picked (picking the main connection there just moves the tab to it).
- Switching retargets the tab; there is no copying. The tab's Policy and APIs tabs, connection bar (name, tag colour, URL, Prod banner), users, `TargetEnv` bar and bridge state follow the new connection; the buffer, its file, its log and its Steps stay. Layer A, Custom API list and users stay each connection's own. The dropdown is locked during the tab's run (§8.5).
- A file is open in one tab per connection: moving a tab to a connection where its file is already open in another tab is refused, and that tab is shown with a status line saying so.
- Each connection open in a tab has its own bridge (§8.1): a connection no tab shows any more stops its pipe. New tabs and the last session's files open on the main connection.

### 10.3 Explorer
The left pane, shared by every tab, from top to bottom:
- **Connections:** the tool's connections (the main one, then the additional ones), each named with its alias (`Contoso UAT (uat)`), a dot and a label in the colour of the tag runs follow (§10.7; an unconfirmed tag shows with a `?`). The shown tab's connection is selected. A click moves the shown tab to that connection, as picking it in the tab's connection dropdown does (§10.2: refused, with that tab shown, where the file is already open); the list can't be clicked while the shown tab runs (§8.5).
- **Scripts:** the tree of the scripts root (Settings window, §11; the repo folder by default), mirroring its subfolders, folders first, then files, each sorted by name. It lists the `.cs` files; a folder shows only when it holds one. Folders named `.git`, `.xrmrun`, `bin` or `obj` are hidden with all they hold, and junctions and links are not followed. Folders show open until the user collapses one. With no repo folder yet, or a scripts root that doesn't exist, the pane says so.
- **Search** by file name: the scripts whose file name contains the text, ignoring case, with the folders that hold them (folder names are not searched); the pane says when none matches.
- A FileSystemWatcher on the scripts root adds, removes and renames entries as files and folders are created, deleted or renamed on disk. The tree is read again, off the UI thread, once changes stop for 300 ms, so a burst of changes (a checkout) reads it once; changes inside a hidden folder (runs writing under `.xrmrun`) are ignored. A file's edits don't touch the tree (the tab reloads them, §10.4).
- A click (or Enter) on a script opens it in a tab, or shows its tab if it's already open (§10.4's rules); the tree selects the shown tab's script.
- **Run history** of the shown tab's script, under the tree (a splitter gives it more room), titled with its ScriptName: the run folders under `<run root>/<ScriptName>/` (the run root of the tab's connection, §9) named after a run id, newest first by the time their run id names (runs started in the same second by their folder's creation time). Each shows its status, run id, alias, Manual or Bridge, DryRun or DryRun off, and duration, read from its `run.json`; a folder without `run.json` shows `Unfinished` (still running, or stopped before the end), one whose `run.json` can't be read (not JSON, no status) shows `Unreadable` with why. It lists the newest 50, then **Show more** adds 50 at a time. It is read off the UI thread when the shown tab's script changes (another tab, Open, Save As, its ScriptName const, its connection or run root) and when any run ends in the tool, manual or bridge. With no run yet, no repo folder or a run root that can't be used, it says so.
  - A click (or Enter) shows that run's log in the tab's log pane, in place of the tab's own: a grey band first says `Past run <runId> · <status> · ...` and links the run folder, then its `log.txt` with the log's links (the run header, URLs, repo paths), at most its last 5000 lines (the band then says so). The status line says it is a past run; the next run or Validate starts the log afresh (§10.8). While the tab runs, its log keeps showing that run and the status line says so.
  - The right-click menu: Show its log, Open the run folder (in Windows Explorer). Hovering a run shows its details in full and its folder.

### 10.4 Editor
- AvalonEdit (C# highlighting) hosted in ElementHost. Keys the editor owns (typing, Ctrl+S/F/Z/Y/C/V/X/A, AltGr) never reach XrmToolBox; every other Ctrl/Alt combination, such as Ctrl+Shift+C, is forwarded to XrmToolBox's main form (§14, ADR-0002). FastColoredTextBox was the fallback and was not needed.
- New (from a template: standard `@host` block, one `[Step]`, an empty `[Cleanup]`; ScriptName = file name), Open, Save, Save As into any repo folder. Dirty marker on the tab.
  - **New** asks the file name and folder (starting in the shown tab's folder, else the scripts root), writes the template there and opens it like Open does. The template's `@host` block holds ScriptName (the file name), TargetEnv (the Settings window's TargetEnv of a new script), DryRun = true, BypassPlugins and BypassFlows = false, RunAs = "" and Cleanup = Always; its class is named after the file. It never writes over an existing file.
  - New and Save As accept only a `.cs` file inside the repo folder, outside `.xrmrun` and `.git` (as it really lands, junctions followed); with no repo folder yet they ask for it first.
  - **Save** (and Ctrl+S) on a buffer never saved is Save As. **Save As** writes the buffer to the file picked and the tab follows it: header, Ctrl+S, outside changes, the session and the Explorer. The old file stays as it was. A ScriptName const that held the old file name takes the new one, so the copy gets its own run folders and state. Save and Save As are off while the tab runs, and Save As refuses a file open in another tab on the same connection.
  - Closing the tool (its tab, or XrmToolBox) with tabs holding unsaved edits asks once, listing them: Save all (an `Untitled` tab asks for a file), Discard, or Cancel. XrmToolBox honours a cancel when the tool's own tab closes. When XrmToolBox itself closes it goes on whatever the tool answers, and it tells the tool the same reason as its "close all tabs", so Cancel isn't offered for either (nor for "close all but this one"). The question is asked even when XrmToolBox asks tools to close silently, since edits would be lost. With no unsaved edits, XrmToolBox's own question about closing the tab stays as it is.
- A file is open in one tab per connection. Open on a file already open shows its tab (the shown tab's connection first, else the tab on another connection); otherwise the file opens in the untouched starter tab, else in a new tab, which is shown.
- Unsaved buffers can be run manually. Bridge runs always use the file on disk.
- External change on disk, per tab: reloads automatically if the buffer is clean; asks the user if it is dirty, showing that tab first. A file deleted (or moved away) on disk leaves its tab with its text as unsaved edits and a status line saying so; Save writes it back.
- Side pane edits: applied to the buffer; if the buffer was clean, saved to disk immediately so the agent sees them.

### 10.5 Side pane
- **Params:** the `@host` section, then the `@param` section, one control per const (§4.2). An invalid literal shows an inline error and doesn't rewrite the file.
- **Steps:** each step with its status and a Run button, Cleanup status, Reset state. When a run ends, the tab shows that run's final statuses, whatever status change was still on its way to the UI.
- **Policy:** the category grid for the tab's connection (Manual / Bridge), presets, the other Layer A switches with the RunAs allowed users of each kind of run (type an email or a systemuser id, Add; select one, Remove), run root, bridge switch, alias and tag. With the APIs tab (Custom API overrides), it is the only place Layer A changes, and each change is saved at once. While the tag is a guess, the tab shows it as a suggestion and the grid, presets and switches can't be changed; confirming a tag (the guess or another one) starts from that tag's defaults. Changing a confirmed tag asks first, then resets the grid and switches to the new tag's defaults and drops the Custom API overrides (the run root stays). A tag picked in the dropdown but not applied goes back to the applied tag once focus leaves the dropdown and its button. Once a repo folder is set, a run root is checked with the §9 rules before it is saved; before that, the run checks it when it starts.
- **APIs:** Custom APIs of the connection, loaded on demand (the first time the tab is shown; Refresh reads them again), with search on the unique and display names. Each row shows the unique name, Function or Action, and the bound table (or unbound). Microsoft APIs are hidden behind a toggle: a managed API whose name has no customization prefix, or a prefix starting with `ms` (`msdyn_`, `mspp_`...) or `adx` (the customapi table has no publisher column, so this is a display rule only). Per-API overrides, Manual and Bridge, can be changed only once the tag is confirmed; an API named like an SDK message shows its SDK category and takes no override (§7.2). The tab is locked during a run.

### 10.6 User picker
- A search over `systemuser` on the tab's connection (full name, email, business unit), excluding disabled users.
- Picking writes the email (domainname) into the const.
- A GUID already in the file is shown as the user's name with a warning ("only valid in this environment; pick again to store the email"). XrmRun never rewrites it on its own.

### 10.7 Environment safety
- The colour of the connection bar follows the tag runs follow (Dev blue, UAT violet, Sandbox teal, Prod red, Other grey; an unconfirmed guess counts as Other, or Prod when Prod is the guess). A Prod connection also shows a red banner under the bar.
- Prod: real writes in a manual run require typing the environment name (the **Prod confirmation**). It is asked when the enforced tag is Prod (an unconfirmed Prod guess too) and the script's `DryRun` is false, once the script compiled and passed the `TargetEnv` check, before the first step; a DryRun run, a run on another tag and a bridge run are never asked. The dialog shows the connection name, its URL, the script name and the write categories Layer A lets the run really write (Allow in the Manual column) and those it blocks, then the count of Manual Custom API overrides by value ("Custom API overrides: 1 Allow, 2 Deny."; an API named like an SDK message isn't counted, its override does nothing, nor is an API no longer in the connection's Custom API list, read then if it never was; when the list can't be read, every override is counted). With every write category blocked, the dialog says "Layer A blocks every write in this run.", or "Layer A blocks every write category in this run." when an Allow override still lets a Custom API through. The name to type is the first part of the URL's host (`contoso` for `contoso.crm4.dynamics.com`), else the connection's name, else its alias; it must match exactly, case included, spaces around it ignored, and Run stays off until it does. Cancel or closing refuses the run (§6.2 step 5).

### 10.8 Log
- Live, monospace. `EntityReference` values and URLs become links to record forms; repo paths open in Explorer.
- Bridge lines are prefixed `[bridge]`: every line of a bridge run, and what the bridge says about a request (a bridge validate's one line, a request waiting for the tab, a client that left). The run's `log.txt` and the lines the client gets carry no prefix.
- A run (manual or bridge) and the toolbar's Validate each start with an empty log, so it shows the last one alone; a bridge validate only adds its line.
- Lines starting with `⚠ ` (external sends, §7.2) are bold on a yellow background.

### 10.9 Lock
See §8.5.

---

## 11. Settings and storage

| Setting | Where | Scope |
|---|---|---|
| Repo root, scripts root | XrmToolBox SettingsManager (user profile; stored as XML through `XmlSerializer`, so settings classes are XML-serialisable, with no dictionaries) | Per XrmRun instance (the last one picked is saved) |
| CSV separator, editor font size and tab width, `TargetEnv` of a new script, message overrides (§7.2) | XrmToolBox SettingsManager, with the repo root | Per user, every connection |
| Files open in script tabs, and the one shown (§10.1) | XrmToolBox SettingsManager, with the repo root | Per user (the XrmRun instance that saved last) |
| Layer A: alias, tag, grid, overrides, switches, run root | XrmToolBox SettingsManager, keyed by XrmToolBox connection id | Per connection |
| Custom API cache, systemuser cache | Memory; refreshable | Per connection, per session |
| Script consts | The `.cs` file | Per script |
| State | `<run root>/<ScriptName>/state.json` (default run root `.xrmrun/runs`) | Per script |

Layer A is deliberately outside the repo, so editing repo files never changes it.

The **Settings window** (toolbar Settings button; locked during a run) is the only place the per-user settings change, each change saved at once; scripts and agents can't change them. It opens on the settings saved last (another XrmRun tab may have changed them), with this tab's repo folder.
- **General:** repo folder (Browse; the first run still asks when none is set), scripts folder (the folder the Explorer shows, §10.3: Browse picks a folder inside the repo folder, saved relative to it, so it follows the repo folder; the repo folder itself by default; a folder outside it, or inside `.git`, `.xrmrun`, `bin` or `obj`, is refused with a line saying why), CSV separator (Windows list separator, the default, shown with the character it stands for, or Comma, Semicolon, Tab, Pipe; a list separator a CSV can't split on, such as a letter or a space, falls back to a comma), editor font size (6 to 36 points, default 10) and tab width (1 to 16, default 4), applied to the editor at once, and the `TargetEnv` a new script starts with (default `dev`; today the starter buffer, later New). A run uses the separator saved when it starts, and `run.json` `files` records it per CSV (§8.4).
- **General, agent rows** (install-wide, nothing saved): the full paths of the installed agent CLI (`Plugins\XrmRun\cli\xrmrun.ps1`) and of `XrmRun.Abstractions.dll`, found from the folder `XrmRun.Abstractions.dll` was loaded from (never a fixed path), each with a Copy button, and a line `Not found. Reinstall XrmRun from the Tool Library.` beside a file that isn't there. **Copy agent snippet** copies the lines a user pastes into their repo's `CLAUDE.md` or `AGENTS.md`: the installed path of the agent guide (`Plugins\XrmRun\cli\AGENT.md`, §17), to read before writing a script, the installed path of the `xrmrun` agent skill (`Plugins\XrmRun\cli\skills\xrmrun\SKILL.md`, the repo's `skills/xrmrun/SKILL.md`) and where to copy it for Claude Code (`.claude\skills\xrmrun\SKILL.md` in the scripts repo), the `validate`, `run` and `status` commands with that path (`powershell -NoProfile -ExecutionPolicy Bypass -File "<path>" ...`, `validate` and `run` with `[-Quiet]`) and what `-Quiet` leaves out (§8.3), the result line and exit codes (§8.3, §6.8), and how to compile the scripts locally (§4.1): copy `cli\XrmRun.Scripts.csproj.template` once into the scripts folder as `XrmRun.Scripts.csproj`, then `dotnet build XrmRun.Scripts.csproj -p:XrmRunFolder="<the folder>"`. The template targets net48, references `$(XrmRunFolder)\XrmRun.Abstractions.dll` and Microsoft.CrmSdk.CoreAssemblies, compiles every `.cs` under its folder except `.xrmrun` (run folders keep a copy of each script) and `.git`, and fails with a line naming `-p:XrmRunFolder` when the DLL isn't there (it has no default folder). A run root set elsewhere inside the scripts folder (Policy tab) is not excluded.
- **SDK messages:** the message overrides (§7.2).

---

## 12. Known limits (honest list)

1. **Scripts are full-trust code.** They run in the XrmToolBox process with your Windows rights. Layer A and the code guard prevent mistakes and shortcuts, not a hostile script or agent. The code guard doesn't cover files or the registry (§7.6). An agent with file-system access could, in principle, edit XrmToolBox settings files. The only hard boundaries are your Dataverse roles and the user XrmToolBox connects with (§7.8).
2. **DryRun can diverge.** Later reads don't see simulated writes (§6.5).
3. **Rollback is not transactional.** Outside side effects need explicit cleanup code (§6.6).
4. **Cancel can't recall a request already sent.** Force stop can leave work half done, and it waits for a request being sent to return or time out (§6.7).
5. **Impersonation limits.** It needs `prvActOnBehalfOfAnotherUser`. Disabled or unlicensed users can't be impersonated. Plugins still see the real initiating user. The privileges used are the intersection of the connected user's and the impersonated user's. CallerId is per service instance, so `As` applies to every request of the run while its body runs, from any thread of the script.
6. **Publish serialisation is local.** It covers the XrmRun tabs of one XrmToolBox. Another tool, another XrmToolBox, or the job of an `...Async` Solution message publishing at the same time can still collide.
7. **Prod confirmation is a human step.** It's only as good as your reading of the script before confirming.

---

## 13. Stack, project layout, build, debug, packaging

### 13.1 Tooling
- VS Code with the C# extension. No dependency on C# Dev Kit.
- .NET 8 SDK (or later) for `dotnet build` / `dotnet test`. .NET Framework reference assemblies come from the `Microsoft.NETFramework.ReferenceAssemblies` package (no developer pack needed).
- Visual Studio Community installed as a backup only, for designer, profiling or difficult debugging. Allowed for a personal open-source project.
- Hand-written SDK-style projects. No VSIX template.

### 13.2 Dependencies

| Package | Use | Shipped? |
|---|---|---|
| XrmToolBoxPackage (net48), MscrmTools.Xrm.Connection (pinned, compile only, to the version XrmToolBox ships: 1.2025.9.64 for XrmToolBox 1.2026.9.78) | Plugin contracts, connection, SDK | No (provided by XrmToolBox) |
| Newtonsoft.Json | run.json, state (Host) | No (provided by XrmToolBox) |
| `DataContractJsonSerializer` (part of netstandard2.0, not a package) | Reading the bridge protocol lines and discovery files in Core (§8.1, §8.2); Core writes them by hand | No (part of .NET) |
| Microsoft.CodeAnalysis.CSharp 4.14.x | Compile, const parsing, code guard | **Yes**, in the private `Plugins\XrmRun\` subfolder with only Microsoft.CodeAnalysis, Microsoft.CodeAnalysis.CSharp, System.Collections.Immutable, System.Reflection.Metadata and System.Text.Encoding.CodePages (verified by the spike, §14). System.Memory, System.Buffers, System.Runtime.CompilerServices.Unsafe, System.Threading.Tasks.Extensions and System.Numerics.Vectors are **not** shipped: XrmToolBox provides them with binding redirects. Roslyn 5.x is out until its System.Collections.Immutable reference can be resolved. |
| AvalonEdit | Editor | Yes (one managed DLL) |
| PolySharp | Modern C# features in our own net4x code | No (source-only) |
| StyleCop.Analyzers, Microsoft.SourceLink.GitHub | Build-time only | No |
| xUnit (tests only) | Unit tests of Core | No |

### 13.3 Repo layout
```
XrmRun/
  src/
    XrmRun.Plugin/          # XrmToolBox tool (WinForms, layout in code)
    XrmRun.Core/            # classifier, policy, contracts (netstandard2.0)
    XrmRun.Host/            # const parser, compiler, runner, service wrapper, run folder (net48)
    XrmRun.Abstractions/    # IScript, Ctx, attributes (netstandard2.0)
  cli/xrmrun.ps1            # shipped in Plugins\XrmRun\cli\ (§13.5)
  cli/XrmRun.Scripts.csproj.template   # a scripts repo's csproj for dotnet build (§4.1, §11)
  tests/XrmRun.Core.Tests/
  tests/XrmRun.Host.Tests/  # Host through its entry point, fake IOrganizationService
  samples/scripts/          # MigrateAccounts, OutboxSharePointTest, CheckSalesRoles
  docs/AGENT.md             # §17, also shipped in Plugins\XrmRun\cli\
  docs/images/              # README screenshots, taken by the self-test's screenshots scenario (fake service, made-up data), and the package icon
  scripts/pack.ps1          # Release build and local package into artifacts\ (§13.5)
  .github/workflows/ci.yml  # §13.5
  Directory.Build.targets.example   # copies Debug DLL+PDB to a local XrmToolBox Plugins folder
  XrmRun.sln
  XrmRun.nuspec
```

### 13.4 Debug
- Debug against a **separate copy** of the XrmToolBox binaries and a **dedicated dev root** (both in the git-ignored `.xtb\`: `.xtb\app`, `.xtb\root`), never the user's own XrmToolBox: at start-up XrmToolBox unpacks `Plugins.zip` and moves then deletes any `Plugins` folder next to its exe. `scripts\setup-xtb.ps1` creates and refreshes them.
- Copy `Directory.Build.targets.example` to the git-ignored `Directory.Build.targets`. After a Debug build it copies the plugin DLL and its portable PDB into `<dev root>\Plugins` (dependencies into `<dev root>\Plugins\XrmRun\`, the CLI, the csproj template and the agent guide into `<dev root>\Plugins\XrmRun\cli\`, the package's layout).
- VS Code `launch.json` (`"type": "clr"`, proven by the spike): launch `XrmToolBox.exe /overridepath:<dev root>` after a build task (add `/connection:"Contoso Dev"` once a Dev connection exists), or attach to the process (the attach configuration asks which XrmToolBox process). Bump `AssemblyVersion` (or delete `Plugins\manifest.json`) when the plugin's export metadata changes.
- Anything that runs inside XrmToolBox is verified with the self-test loop (`scripts\dev\run-xtb-selftest.ps1`, ADR-0005).

### 13.5 Packaging and CI (when public)
- nuspec (`XrmRun.nuspec`): `lib\net48\Plugins\XrmRun.dll` (no PDB), its dependencies under `lib\net48\Plugins\XrmRun\` (exactly the Plugin project's `XtbPrivateDlls`), the agent CLI, the scripts csproj template, the agent guide and the agent skill under `lib\net48\Plugins\XrmRun\cli\` (`xrmrun.ps1`, `XrmRun.Scripts.csproj.template`, `AGENT.md`, `skills\xrmrun\SKILL.md`, the `XtbPrivateFiles`: the Tool Library installs every file under `Plugins`, whatever its type, [docs/research/tool-library-non-assembly-files.md](docs/research/tool-library-non-assembly-files.md)), a flat `<dependency id="XrmToolBox" version="1.2026.9.78"/>` (the XrmToolBox the tool is built against), the icon (`docs/images/icon.png`, embedded and as `iconUrl`) and `projectUrl` (both say `OWNER` until the GitHub repo is public). MIT, tags `XrmToolBox Dataverse Scripting CSharp Agent`.
- Version `1.YYYY.M.N`, set by hand; the nuspec version, the Plugin project's `Version` and `AssemblyVersion` are always set together and equal.
- `scripts\pack.ps1` builds Release and packs into `artifacts\` (git-ignored) with `dotnet pack` and the nuspec. It refuses unequal versions and checks the package holds exactly the files above: no SDK, Newtonsoft.Json, System.Memory and the rest XrmToolBox provides. `scripts\dev\check-package.ps1` installs that package into the test copy the way the Tool Library does, runs the self-test scenarios against it (`run-xtb-selftest.ps1 -NoBuild`) and plays the Tool Library's uninstall.
- Uninstall (XrmToolBox 1.2026.9.78 source, checked in the test copy): the Tool Library keeps only each file's name (`PrepareUninstallPlugins`), and at the next start `Program.RemovePlugins` deletes `<root>\<name>`, or else `<root>\Plugins\<name>` (the root is `%APPDATA%\MscrmTools\XrmToolBox`, or the `/overridepath` folder). So it removes `Plugins\XrmRun.dll` and leaves `Plugins\XrmRun\` (DLLs and `cli\`) on disk. Those files are inert without `XrmRun.dll`; a reinstall overwrites them. A same-named file of another tool at the top level of `Plugins` (such as a `System.Collections.Immutable.dll`) would be deleted instead.
- GitHub Actions (`.github/workflows/ci.yml`) on `windows-latest`, on every push and pull request: restore, build, test, pack (`scripts\pack.ps1 -NoBuild`), and upload the package as an artifact. Its publish job (nuget.org with trusted publishing, OIDC, no stored secret, `--skip-duplicate`) is written but off (`if: ${{ false }}`); the user turns it on for `main` after the Dataverse checks, as its comment says. `scripts\dev\check-ci-workflow.ps1` parses the file and runs its steps locally.

---

## 14. Spike (phase 0)

A throwaway plugin that proves the risky points before any real work. Each item has a pass criterion.

| # | Question | Pass when | If it fails |
|---|---|---|---|
| 1 | Does Roslyn load and compile inside XrmToolBox? | Roslyn and its dependencies sit in the private `Plugins\XrmRun\` subfolder. A script compiles and runs from the plugin with XrmToolBox + the user's tools + SQL 4 CDS, Early Bound Generator and FetchXML Builder installed, opening XrmRun first and then last, with no binding error or assembly conflict for any tool. | First, an own `AssemblyResolve` handler for the subfolder. Then option B (an out-of-process `XrmRun.Compiler.exe`; not needed, see results). |
| 2 | Does AvalonEdit work in ElementHost inside XrmToolBox? | It edits, highlights and scrolls, with no focus or keyboard issues (Ctrl+S, Tab). | FastColoredTextBox. |
| 3 | Does debugging from VS Code work? | Breakpoint hit in the plugin code launched via `/overridepath`. | Use VS Community for debugging sessions. |
| 4 | Does the pipe round trip work? | `xrmrun.ps1` sends a request, receives streamed lines and the final JSON in PS 5.1 and PS 7; the ACL blocks another user. | Fall back to loopback HTTP with a per-session token file. |
| 5 | Which target framework, bypass headers and per-run service? | net48 is confirmed (XrmToolBoxPackage is net48-only since 1.2025.7.71). On a Dev environment, `BypassBusinessLogicExecution` / `SuppressCallbackRegistrationExpanderJob` work, also inside `ExecuteMultiple` and with CallerId set; `Clone()` or `GetCrmServiceClient(true)` gives a separate service on the connection types in use. | Adjust §4.3 and §6.4. |

### 14.1 Results (2026-11-30)

| # | Result | Evidence |
|---|---|---|
| 1 | **Pass**, in-process, no fallback. | Roslyn 4.14.0 in `Plugins\XrmRun\`; opening XrmRun first and last next to Role Editor, Metadata Browser, SQL 4 CDS 10.6.0, Early Bound Generator V1 1.2023.12.6 and V2 2.2026.9.20, FetchXML Builder 1.2026.9.2: no binding error. SCI/SRM 9.0.0.0 always from `Plugins\XrmRun\`. Compile cold 4–9 s, warm 17–66 ms. The own `AssemblyResolve` stays as a safety net; a script that references the plugin assembly needs a resolver returning the loaded one. ADR-0001. |
| 2 | **Pass**, after a fix. | AvalonEdit 6.3.1.120 works (typing, highlighting, Tab, undo, clipboard, Ctrl+F, scrolling, focus). Keys needed routing: ElementHost keys never reach XrmToolBox's `KeyPreview` handler (Ctrl+Shift+C dead, `IShortcutReceiver` never called). Fixed with the routing rule of §10.4; verified by the self-test (posted key messages); a real-keyboard recheck by the user is pending. ADR-0002. |
| 3 | **Pass** for launch. | F5 with `"type": "clr"`: breakpoint in the tool's `OnLoad` hit, variables readable; 64-bit process, CLR 4.0.30319.42000. The attach configuration exists; the user's attach check is still open. ADR-0004. |
| 4 | **Pass** (ACL by read-back). | `xrmrun.ps1` in PS 5.1 and PS 7: 42/42 checks; lines stream (first line ~5 s before the end); exit codes match; bridge off → 10 with the bridges listed; XrmToolBox killed mid-stream → 10 in 0.2 s. DACL: current user only plus a Deny for network logons; a second Windows user was not tried. ADR-0003. |
| 5 | **Partly**: net48 confirmed, the Dataverse checks pending. | XrmToolBox and XrmToolBoxPackage 1.2026.9.78, net48. Bypass headers, `ExecuteMultiple`, CallerId and `Clone()` need a Dev environment; §4.3 and §6.4 stay as written until then. |

---

## 15. Delivery phases

| Phase | Content | Done when |
|---|---|---|
| 0 | Spike (§14) | All 5 items pass or have a chosen fallback. |
| 1 | Core run | Open a file, compile, run with the wrapper (DryRun, bypass, TargetEnv), log, run folder, statuses. One tab, one connection. |
| 2 | Side pane and steps | Params with all control types and const rewriting; steps, state, PollUntil, Checkpoint, cancel and Force stop; tracking, cleanup, rollback. |
| 3 | Layer A | Classification, category grid, presets, tag defaults, Prod confirmation, Custom API tab, RunAs/As/TryAs with the user picker. |
| 4 | Bridge | Pipe server, discovery, `xrmrun.ps1`, validate, approvals, locking, code guard, streamed output. |
| 5 | Workspace | Repo tree and search, tabs, multi-connection, editor New/Save/Save As, file watcher, history. |
| 6 | Ship | Samples, `docs/AGENT.md`, README, nuspec, CI, Tool Library listing. |

---

## 16. Risks

| Risk | Impact | Mitigation |
|---|---|---|
| Roslyn dependency conflicts in the shared Plugins folder | Tool or other tools fail to load | Spike item 1 passed (ADR-0001); XrmRun's own resolver; the self-test loop (ADR-0005) reruns the coexistence check. |
| Thread abort (Force stop) corrupts state | Rare inconsistent state | Warning, last resort only, cleanup attempted. |
| Classification gaps (new SDK messages) | A write treated as Unknown (denied by default on non-Dev) | Unknown = Deny by default; table updated with releases. |
| Agent edits settings outside the repo | Layer A weakened | Documented limit (§12); Dataverse roles as the hard boundary. |
| Compiled script assemblies never unload (.NET Framework) | Memory growth over many runs | Small (KB each); compile cache by hash; restart XrmToolBox occasionally. |

---

## 17. Agent guide (`docs/AGENT.md`)

Shipped in the repo, and with the tool as `Plugins\XrmRun\cli\AGENT.md` (so it works offline and matches the installed CLI); the agent snippet (§11) gives that installed path. It quotes the agent snippet (§11) with `<XrmRun folder>` for the installed path; Core.Tests checks the two stay the same. Contents:
1. The script contract (§4, §5), with the three samples.
2. Always `validate` before `run`. Fix compile errors from the JSON, never by guessing. Valid doesn't promise the run passes the category grid.
3. Read the exit code (§6.8): 10 means no result at all (no bridge for `TargetEnv`, see `xrmrun.ps1 status`), 5 means the CLI gave up and the run was cancelled in XrmRun; its run folder is in the `TimedOut` result.
4. Start with `DryRun = true`. Switch to `false` only after a dry run gave the expected counts, and say so.
5. Set `TargetEnv` to one alias. Never set it to a Prod alias unless the user asks.
6. Run `validate` and `run` with `-Quiet` (§8.3). Read results from the final `XRMRUN-RESULT` line, then from `runFolder` and the files listed in `files`; open `runFolder\log.txt` only when the status isn't `Success` or `Valid`, or when the counts need checking against the log. Split a CSV on the `separator` its `files` entry gives (the user's setting, often `;`), never on a comma by habit.
7. On `Blocked`, report the rule to the user. Don't try to work around it (no reflection, no other client, no XML by URL, no settings edits).
8. Use `ctx.Checkpoint` in long loops, `PollUntil` for async waits, `[Cleanup]` + `DeleteTracked` for tests.
9. Prefer emails over GUIDs for users.

---

## 18. Decision log

| Topic | Decision |
|---|---|
| Base | New XrmToolBox tool written from scratch, named **XrmRun**; personal open source, MIT. |
| Compiler | Roslyn 4.14.x in-process, DLLs in the private `Plugins\XrmRun\` subfolder (spike passed; the out-of-process option B was the fallback and was not needed). |
| Script contract | One class per `.cs` file, `IScript`, `Ctx` injected, `[Step]`, `[Cleanup]`. CodeNow compatibility dropped. |
| Parameters | `const` + trailing `// @host` / `// @param` comment; the side pane rewrites the literal in the file. |
| Host settings | DryRun, bypass flags, RunAs, TargetEnv, Cleanup, TrackChanges are `@host` consts, enforced by the wrapper. |
| Two layers | Layer A (UI-only, per connection) caps Layer B (script). Never a silent downgrade; `Blocked` with a clear message. |
| Categories | Read / DataWrite / MetadataWrite / Solution / CustomAPI / Unknown × Manual / Bridge; Deny / DryRun only / Approval / Allow. |
| Prod | Bridge Read-only by default (raisable at the user's risk); typed confirmation for real manual writes; read-only Dataverse user recommended. |
| TargetEnv | Exactly one alias; mismatch = `Blocked`; it also routes bridge runs. |
| Agent access | Named pipe per connection, user-only ACL, off by default, discovery file, `xrmrun.ps1` (no exe). |
| Agent output | Streamed log + final JSON line + exit code; run folder in the repo. |
| Run folder | `<runRoot>/<ScriptName>/runs/<yyyyMMdd-HHmmss-xxxx>/`, `latest.json`; `.xrmrun/` git-ignored. |
| Steps and waits | `[Step]` methods, `ctx.State` saved as JSON, `PollUntil` with timeout and cancel. |
| Cancel | Cooperative at safe points and `Checkpoint`; Force stop after 10 s; Cleanup always attempted, reading `ctx.Run`. |
| Tracking | Creates recorded as they return; update snapshots if TrackChanges; `DeleteTracked`, `RollbackUpdates`. |
| Impersonation | Script chooses (RunAs, `As`, `TryAs`); Layer A allows it. Users stored by email; GUIDs shown with a warning, never auto-rewritten. |
| Libraries | No `@ref` and no NuGet in scripts for v1. |
| UI | One window, multi-connection, a connection per tab, repo tree with search, editable editor (New/Save/Save As), unsaved manual runs, side pane Params/Steps/Policy/APIs, lock during runs, clickable log. |
| Code guard | Bridge runs can't use reflection, networking, processes, P/Invoke or their own Dataverse client unless explicitly allowed. |
| Concurrency | Parallel tabs with cloned services; Solution messages serialised per environment. |
| Dropped | Exe build, plugin-DLL build, multi-environment TargetEnv, `--env`, admin-only rule, standalone CLI authentication. |
| Tooling | VS Code only, SDK-style projects by hand, VS Community as a backup; spike first. |
