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
| Run folder | `<runRoot>/<ScriptName>/<runId>/` (`<runId>-<scenario>/` for a run of a scenario): everything one run produced (§9). |
| Check | One `ctx.Expect` result (✓ or ✗) recorded in a step or the cleanup. |
| Included file | A `.cs` file of helper code (static helpers, small data types) that a script pulls in with a `// @include <path>` line at its top (§4.2). Also called a helper file. |
| Scenario | A named set of `@param` values declared on the script class with `[Scenario]`, chosen per run, never written to the file (§4.6). `(file values)` is the file's own. |
| Series | One run per scenario of a script, one after another, ending with one summary result (§4.6). |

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
| `XrmRun.Abstractions` | netstandard2.0 | `IScript`, `Ctx`, `[Step]`, `[Cleanup]`, `[Scenario]`. Referenced by scripts for IntelliSense and `dotnet build`. |
| `xrmrun.ps1` | Windows PowerShell 5.1 and PowerShell 7 | Agent CLI: a named-pipe client. Nothing to compile. |

---

## 4. Script format

### 4.1 File rules
- One `.cs` file contains one `public class` implementing `IScript`. It may pull in included files (§4.2), which hold helpers only.
- UTF-8, with or without BOM. CRLF or LF. XrmRun preserves the existing BOM and line endings when it rewrites a const.
- Any folder under the repo's scripts root. The explorer mirrors the folder structure and shows an included file like any other `.cs`.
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

**`@include` lines (ADR-0007).** A script shares helper code through included files, one `// @include <path>` line per file at the top of the script, before the first `using` or declaration:

```csharp
// @include helpers/OutboxFinders.cs
using XrmRun;
```

- The path is relative to the scripts root (the Settings window's scripts folder, §11; the repo folder by default), with `/` or `\`, optionally in double quotes. It must name a `.cs` file inside the scripts root, as it really lands (junctions followed), outside any `.xrmrun`, `.git`, `bin` or `obj` folder, and not the script itself. Each file is included once.
- An included file holds helper code only (static helper classes, small data types): no class implementing `IScript`, no `[Step]`, `[Cleanup]` or `[Scenario]`, no `@host` or `@param` const, and no `@include` line of its own (one level only).
- Each broken rule is a `CompileError` with code `XR0004` and a plain message, on the `@include` line of the script (`@include helpers/Missing.cs: no such file in the scripts folder.`), or, for a rule the included file's content breaks, on that file's own line, with the file named (`compileErrors[].file`).
- XrmRun reads each included file fresh from disk at every validate and run (no cache across runs) and compiles the script and its included files in one compilation; a compiler error in an included file names the file and its line. The editor shows an `@include` line as a comment.
- An `// @include` comment anywhere else in the script is an error, so a prose comment must not start with `@include`.
- `dotnet build` with the scripts csproj template (§4.1) needs nothing more: it compiles every `.cs` under the scripts folder.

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

### 4.6 Scenarios

A script declares named sets of `@param` values, its **scenarios**, with `[Scenario]` attributes on its class (ADR-0006). A run picks one, or runs them all in turn:

```csharp
[Scenario("Outlook", "Target=Outlook", "TimeoutSec=300")]
[Scenario("Slow flow", "TimeoutSec=600")]
public class OutboxSharePointTest : IScript
```

- The shipped sample [samples/scripts/AccountNumberPluginTest.cs](samples/scripts/AccountNumberPluginTest.cs) declares two scenarios, checks with `ctx.Expect` (§5) and includes a helper file (§4.2).
- The attribute is defined in `XrmRun.Abstractions`, so the file still compiles with `dotnet build` (§4.1). Its arguments are plain strings: the name, then `Name=value` pairs, each value written without quotes (`Target=Outlook`, `TimeoutSec=300`, `Verbose=true`).
- A scenario sets `@param` consts only. Safety is read from the file: Layer A, the TargetEnv check, the Prod confirmation and the agent's report look at the `@host` consts as written, whatever the scenario.
- The file's own values are the implicit scenario `(file values)`; a run without a scenario takes them.
- XrmRun writes the chosen values into the copy it compiles and into the run folder's `script.cs` and `params.json`: the side pane's literal rewrite (§10.5), never on disk. The code guard (§7.6) needs no change: the values are literals of the const grammar.
- Validate (§6.1) checks every scenario with the consts. A broken rule is a `CompileError` on the attribute's line: `XR0003` for a scenario rule (a `@host` const such as `DryRun` or `TargetEnv`: `Scenario "Prod check" sets DryRun: a scenario sets @param consts only.`; a name the script has no `@param` const for; the same const twice; a pair without `=`; an empty name, `(file values)`, or two names that differ only by case or by the characters the run folder name drops; arguments that aren't plain strings; `[Scenario]` on another class), `XR0001` for a value the const refuses, as for a value in the file (the wrong type, outside `min`/`max`, not one of the `options`: `Scenario "Slow flow": TimeoutSec=900 is outside min=10 max=600.`). Any of these ends every run of the script `CompileError`, whatever its scenario.
- A run of a scenario names it in its first line (`Run <runId> · scenario Outlook → <run folder>`, §9) and logs `Scenario: Outlook · Target=Outlook, TimeoutSec=300` after it. A name the script doesn't declare (case counts) ends the run `Failed` before compiling, naming the scenarios it has (`The script has no scenario "Teams". Its scenarios: Outlook, Slow flow.`).
- Each scenario has its own run folders (`<runId>-<scenario>`, §9) and its own state file on each alias (`state.<scenario>@<alias>.json`, §6.3), the name with path characters, `..` and spaces stripped (`Slow flow` gives `Slowflow`).

**Series (all scenarios).** One run per scenario, in file order, one after another (`(file values)` is not one of them; a script without scenarios is refused: `This script has no scenarios.`, `Failed`, nothing runs). Every scenario, the `@include` lines and the compile are checked first: an error there runs nothing (`CompileError`, no run folder). Each run is a full run: its run folder, its cleanup, its state. A `Failed` run lets the series go on; a `Blocked`, `Cancelled` or `CompileError` one stops it, and the scenarios after it don't run. A manual series asks the Prod confirmation once, at the first run that needs it; its answer stands for the others (a refusal ends that run `Cancelled`, which stops the series). Bridge approvals (§7.3) are asked per run as usual; a refused one is `Blocked` and stops the series. The series' status is the status that stopped it (`Blocked`, `Cancelled`, `CompileError`), else `Failed` if any run failed, else `Success`; the CLI's exit code follows it (§6.8). Its log ends with `All scenarios: Failed · Outlook Failed, Slow flow Success`.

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
| `void Expect(bool condition, string message)` | Records a check and goes on: the log shows `✓ message` (success colour) or `✗ message` (error colour). When the step ends, if any of its checks failed, the step ends `Failed` with the reason `<n> of <m> checks failed: <first failed message>`, the later steps don't run, and the cleanup runs as usual. `Fail` still stops at once; an exception or `Fail` after a failed check gives the reason, and the checks stay listed. In `[Cleanup]`, a failed check makes the cleanup `Failed` (§6.8). Checks read what the script computed, so DryRun and the fake service change nothing. Listed in the Steps tab (§10.5) and run.json `checks` (§8.4). |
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
`validate` parses the script's consts and steps, checks the const grammar, every scenario (§4.6) and the `@include` lines (§4.2), compiles it with its included files, checks that `TargetEnv` names the alias, runs the code guard (§7.6) when the request comes from the bridge, then checks the `@host` consts against the connection's Layer A switches for that mode (§7.5), in the order a run checks them. The toolbar's Validate checks the editor buffer (even unsaved) against the tab's alias and the Manual switches, never guarded; a bridge validate reads the file from disk and checks it against the bridge's alias and the Bridge switches. The script is compiled but never loaded, so none of its code runs; nothing is sent to Dataverse and no run folder is made. The result is:
- `Valid`, with the const and step counts (`constCount`, `stepCount`), the steps a run would take, all `Pending`, the included files (`includes`, each with its path and sha256) and the scenarios' names (`scenarios`, in file order; also given with `Blocked` and `Failed`);
- `CompileError`, with code, line, column and message for each error (`XR0001` for a const line or a scenario's value, `XR0002` for a step rule, `XR0003` for a scenario rule, `XR0004` for an `@include` rule, the compiler's own codes otherwise), and `file` for an error in an included file;
- `Blocked`, by the TargetEnv check, the code guard or a Layer A switch (`blocked.layer` `TargetEnv`, `Guard` or `A`), with the message the run would give: `BypassPlugins` or `BypassFlows` while bypass isn't allowed, `RunAs` while RunAs isn't allowed or naming a user outside the allowed users;
- `Failed`, when the source has no script class, no step and no `Run` method, or the bridge can't read the file.

The bridge streams the outcome's log lines (each compile error, the block message, then the one-line summary such as `Valid: 3 consts, 2 steps`, or `Valid: 3 consts, 2 steps, 1 included file, 2 scenarios`) before the result. The grid (which requests a run may send) stays a run-time check: a Valid result's log says `The category grid is checked when the script runs: a request in a Deny category still blocks it then.` before its summary. `ctx.As` and `ctx.TryAs` calls are checked when they run, too.

### 6.2 Run
1. Resolve the source: a manual run uses the editor buffer, even if unsaved; a bridge run reads the file from disk. A run of a scenario (§4.6) writes the scenario's values into that source; the file and the buffer keep theirs.
2. Create the run folder and lock the tab (§10.9). Every run, including a `CompileError` or `Blocked` one, gets its folder and `run.json`.
3. Read the included files from disk (§4.2), copy them to the run folder (§9), and compile the script with them (cached by content hash).
4. Check `TargetEnv` against the connection's alias (exact match, ignoring case and surrounding spaces). A missing or different value ends the run as `Blocked` before any call is made.
5. Check approvals: real writes in a manual run on a Prod-tagged connection need the typed confirmation (§10.7) before any step. A refused confirmation ends the run `Cancelled` before any step, with the reason "Prod confirmation refused" in the log and the status line. A bridge run is asked nothing before it starts (XrmRun can't know what a script will send): it pauses just before its first real request in an `Approval` category and waits for the user's answer in XrmRun (§7.3).
6. Run the steps in order (all of them, or one with `-Step N` / the step's Run button). Stop at the first failure, block or cancel. Remaining steps are `Skipped`.
7. Run `[Cleanup]` according to `Cleanup`, whatever the status.
8. Write `run.json` and `latest.json`, and unlock.

A series of scenarios (§4.6) runs these steps once per scenario, in the same tab, which stays locked until the series ends.

### 6.3 State
`ctx.State` is loaded from `<runRoot>/<ScriptName>/state@<alias>.json` before the first step and saved after each step. This lets you run step 3 alone tomorrow with the IDs from step 2. The Steps tab has a "Reset state" button.
- State is kept per alias: a run reads and writes only the state file of its own alias, the connection's (the bridge's for a bridge run, so `-Step 2` reads what step 1 saved on the same alias). Step 1 on `dev`, then step 2 alone on `prod`, starts step 2 with an empty state: ids saved on one environment never reach another. Two agents running the same script on two aliases keep separate files. The alias goes into the name sanitised like ScriptName and lowercased: alias case doesn't split state, as it doesn't split the bridge lock (§8.1).
- Each scenario (§4.6) has its own state file per alias, `state.<scenario>@<alias>.json` (`state.Slowflow@dev.json` for `Slow flow`); `state@<alias>.json` is the file's own values'. So `-Step 2 -Scenario Outlook` reads what Outlook's step 1 saved on that alias, and runs of two scenarios never read each other's ids. The `@` appears once, so no alias with a dot and no scenario share a file. Reset state deletes the state file of the tab's alias and one scenario (the file values' by default).
- A state file written before state was kept per alias (`state.json`, `state.<scenario>.json`) is never read, since it may hold another environment's ids. A run that finds the one of its scenario says once in its log where it is and that Reset state or deleting it removes it; Reset state deletes it with the alias's file. Nothing is moved or renamed.
- After each step, `ctx.State` holds the values as read back from the JSON, so a step behaves the same alone or after the others. Types kept: string, bool, null, int, long, double, decimal, DateTime, Guid, EntityReference, lists and dictionaries of these; any other object comes back as a dictionary.
- The save is all-or-nothing per step: a value that can't be saved fails the step, names the key, and keeps the previous state file.
- An unreadable state file fails the run before step 1, names the file and points to Reset state.

### 6.4 Concurrency
- One run per tab at a time. Several tabs may run in parallel (§10.1).
- Each run uses its own service instance, never the `Service` XrmToolBox hands over (other tools share it, so XrmRun never sets CallerId or anything else on it). The Host sets CallerId only on a service that declares it can take one (`ICallerIdService`, which the run's own instance implements), sets it before each request once the run chose a user, and puts it back to the connected user when the run ends, so the next run on that instance never inherits it. A run that needs to impersonate on a service without it fails ("this connection's service can't send requests as another user"). XrmRun tries `CrmServiceClient.Clone()` first (Microsoft documents it for OAuth connections only; it may return null), then `ConnectionDetail.GetCrmServiceClient(forceNewService: true)`; the run logs the way that worked and how long it took to open, such as `Own service: Clone of the connection, opened in 2.1 s`. If both fail, the run ends as `Failed` with "This connection type can't give XrmRun its own service; reconnect with OAuth." The spike checks which XrmToolBox connection types support each.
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
| `Failed` | Exception, `ctx.Fail`, a failed `ctx.Expect` check, or a Dataverse error. | 1 |
| `CompileError` | Compilation failed. | 2 |
| `Blocked` | A Layer A rule, the TargetEnv check, the code guard or a refused approval stopped the run. | 3 |
| `Cancelled` | Stopped by the user, a refused Prod confirmation (§10.7), or the approval timed out. | 4 |
| `TimedOut` | The CLI's `-TimeoutSec` expired. Only the CLI gives it: it closed the connection, and the run itself ends `Cancelled` in XrmRun (§8.3). | 5 |
| (none) | The bridge was unreachable or went away before its result, no live bridge exists for the alias, the script file can't be read or has no `TargetEnv`, or the CLI was called without what it needs (no path, an unknown command, `-TimeoutSec` below 1; arguments the bridge refuses, such as `-All` with `-Step`, give a `Failed` result instead). (An invalid `@host`/`@param` const is a `CompileError`, code `XR0001`, nothing compiled.) | 10 |

`Valid` (the result of `validate`) exits with 0.

A series of scenarios (§4.6) exits with the series' status: the status that stopped it (`Blocked` 3, `Cancelled` 4, `CompileError` 2: nothing ran, or a run did not compile), else `Failed` (1) if any run failed, else `Success` (0). The CLI's `TimedOut` (5) closes the whole series: the run in progress ends `Cancelled` and no later scenario runs. A script without scenarios gives `Failed` (1); `-Scenario` with `-AllScenarios` exits 10 with the usage.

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
Unless "Unrestricted code via bridge" is on, a bridge run is refused (`Blocked`, with the rule and the source line) if the semantic model of the script or of one of its included files (§4.2) references any of:
- reflection: `System.Reflection` members other than `typeof` / `nameof`; `Activator`; `Assembly.Load*`
- `System.Net` (HTTP, sockets)
- `System.ServiceModel` (WCF channels, clients, bindings, hosts), but for its exceptions (`FaultException<OrganizationServiceFault>`, `CommunicationException`), `FaultCode`, `FaultReason`, `FaultReasonText` and `ExceptionDetail`
- `System.Diagnostics.Process`
- P/Invoke (`DllImport`), `AppDomain`, `System.Runtime.InteropServices.Marshal`
- direct Dataverse clients: `ServiceClient`, `CrmServiceClient`, `OrganizationServiceProxy`, `OrganizationWebProxyClient` constructors
- XML read from a string that may be a URL: the `string` overloads of `XDocument.Load`, `XElement.Load`, `XmlDocument.Load`, `XmlReader.Create`, the `XmlTextReader` and `XPathDocument` constructors, `XslCompiledTransform.Load` and `Transform`, `XslTransform.Load` and `Transform`, `XmlSchemaSet.Add(namespace, schemaUri)`, `DataSet.ReadXml`, `ReadXmlSchema` and `InferXmlSchema`, `DataTable.ReadXml` and `ReadXmlSchema` (scripts don't reference `System.Data` today), and any use of `XmlUrlResolver`. `XmlSchema.Read` takes no string: given an `XmlReader` built from a string, that `XmlReader.Create` is what is refused. Their `Stream`, `TextReader` and `XmlReader` overloads, `XDocument.Parse` and `XmlDocument.LoadXml` stay allowed.
- XSLT with scripts enabled: `XsltSettings.TrustedXslt`, the `XsltSettings` constructor's `enableScript` or an `EnableScript` assignment (plain, in parentheses, or through a tuple: `(s.EnableScript, n) = (value, 1)`) unless it is the constant `false`; a tuple deconstructed from anything but a tuple literal counts as enabling.

- A reference is what Roslyn resolves a name to, so a type alias (`using P = System.Diagnostics.Process;`), `using static`, a namespace alias and `global::` lead to the same refusal. A `using` directive alone is no reference. Reflection also covers what reaches members or creates objects by name or by `Type` outside `System.Reflection`: `Type.InvokeMember`, `Type.GetType(name)`, `Type.GetTypeFrom*`, `Delegate.CreateDelegate` and `DynamicInvoke`, `TypeDescriptor`, `PropertyDescriptor`, `EventDescriptor`, `FormatterServices`; any reference to `System.Linq.Expressions` (an expression tree built by member name and compiled) is refused too. Reading a member's `Name` (`ex.GetType().Name`) is allowed. A class that derives from one of the Dataverse clients, or from their bases (`ServiceProxy`, `WebProxyClient`) and discovery siblings, counts as building one.
- It applies to bridge validates and bridge runs, never to manual runs (Run or Validate in XrmRun). The switch is read from the policy runs follow: while the tag is only a guess, it is off.
- The first refused reference in source order blocks, with the §7.3 message shape: `blocked.rule` is `<what> is not allowed in bridge runs`, `blocked.request` the source line (`line 12, Process.Start("notepad.exe")`, trimmed, without its final `;`, cut at 100 characters; in an included file the file comes first: `helpers/Web.cs line 5, new WebClient().DownloadString(url)`). The script is checked first, then each included file in the order of its `@include` line:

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
- A `run` may add `"scenario":"<name>"` (one scenario, §4.6) or `"allScenarios":true` (a series), never both; the two fields are left out otherwise, so an older client's request is unchanged. An empty `scenario`, or both fields, is refused like any request XrmRun doesn't take. A `validate` ignores them: it checks every scenario. These optional fields don't change the protocol version: an XrmRun that predates them ignores them and runs the file's own values, which the CLI detects (§8.3).
- Responses, streamed:
  - `{"type":"log","line":"..."}`
  - `{"type":"waiting","reason":"approval"|"publishLock"}`
  - `{"type":"result","result":{...run.json...}}`, always last
- A request XrmRun doesn't take gets one `result` line and nothing else, never a crash: status `Failed`, the reason as the only `errors` entry (type `Fail`), `runFolder` null (no run happened, so no run folder), `mode` `Bridge`, `env` the bridge's alias, `file` the path or null. The reasons: an empty line or one that isn't one whole JSON object, `v` missing or not 1, `cmd` missing or unknown (case counts: `run`, not `Run`), no path, a path that isn't full or isn't valid, a path outside the repo folder or no repo folder set, a step below 1 or a step with `all`, an empty `scenario` or a `scenario` with `allScenarios`, a bridge that stopped meanwhile (switch off, alias or connection changed), an unexpected error in XrmRun. The CLI then exits 1.
- `validate` is answered as §6.1 says, and XrmRun's log gets one line for it: `[bridge] Validate · <path> · <outcome>`, in the log of the tab showing that file on the bridge's connection, else of the tab shown. A validate opens no tab.
- `run` reads the file from disk and runs it as mode `Bridge` (§6.2) in the script tab showing that file on the bridge's connection, else in the untouched starter tab of that connection, else in a new tab opened on the file (§10.1). That tab is brought to the front unless the tab shown is another one with a run of its own in progress; a tab not shown runs and logs the same. The Bridge column, the Bridge Custom API overrides and the Bridge switches apply, the code guard (§7.6) runs after `TargetEnv` and before the script's code loads, and the Prod confirmation is never asked. Each log line goes to the client as it is written (without the `[bridge]` prefix XrmRun's log gives it, §10.8), then the `result` line carries the run's whole run.json (§8.4). A file that can't be read gets a `Failed` result as above. A series (`allScenarios`) streams each run's lines in turn, then the series' summary line, and its `result` line carries the series' summary (§8.4), not a run.json; the client leaving cancels the run in progress, which stops the series.
- That file's tab busy with another run (manual or bridge) or with Reset state, or the Settings window open, makes the request wait (runs of other files go to their own tabs and don't wait): the client gets the log line `Waiting for the current run in XrmRun to end.` once, then the run starts when the tab is free. There is no queue order between several waiting requests. A bridge that stops while a request waits (switch off, alias or connection changed) refuses it.
- A Solution request that waits for the publish lock (§6.4) sends `{"type":"waiting","reason":"publishLock"}` once per request that waits, after its `Waiting for publish lock: ...` log line.
- A run that pauses for an approval (§7.3) sends `{"type":"waiting","reason":"approval"}` once per question, after the log line `Waiting for approval in XrmRun: <request> (category <Category>).`; the log then says the answer (`Approved in XrmRun: every <category> request of this run goes out.`, `Approval refused in XrmRun.`, `Approval timed out: no answer in XrmRun within 10 minutes.`) and the run goes on, ends `Blocked` or ends `Cancelled`.
- The client closing the pipe (it gave up, timed out or was killed) cancels its run at the next safe point (§6.7), as Cancel does: the run ends `Cancelled` with the reason `The agent's client closed the connection.`, XrmRun's log says so, and the pipe instance closes at once. A client that leaves while its request waits for the tab leaves nothing to cancel; one that leaves while the steps wait for an approval cancels the run at once and the dialog goes away. A client that leaves during `[Cleanup]` lets the cleanup run to its end (the user's own Cancel and Force stop still stop it; an approval the cleanup waits for stays asked, since the user answers it); XrmRun's log says `The agent's client closed the connection. The cleanup goes on to its end.`, and a run whose steps and cleanup passed then ends `Cancelled` with the client's reason.

### 8.3 CLI: `xrmrun.ps1`
```
xrmrun.ps1 validate <path> [-Quiet]
xrmrun.ps1 run <path> [-All | -Step N] [-Scenario <name> | -AllScenarios] [-TimeoutSec 1800] [-Quiet]
xrmrun.ps1 status                       # lists the bridges of the discovery folder, live or stale
```
- `-Scenario <name>` runs one scenario (§4.6), `-AllScenarios` a series; both go with `-All`, `-Step N`, `-Quiet` and `-TimeoutSec` as usual. Together, with `validate`, or `-Scenario` without a name, they exit 10 with the usage. An unknown name is the bridge's `Failed` result, which names the scenarios the script has. A series streams each run's lines (none with `-Quiet`), then prints the series' summary as its `XRMRUN-RESULT` line. When an XrmRun older than scenarios answers with a run of the file's own values (its result has a run folder but no `scenario`, or no `scenarios` for a series), the CLI prints the result, says so, and exits 10.
- Ships with the tool in `Plugins\XrmRun\cli\xrmrun.ps1`; the Settings window shows its full path and the agent snippet with it (§11).
- Runs in Windows PowerShell 5.1 and PowerShell 7 (`powershell -NoProfile -ExecutionPolicy RemoteSigned -File cli\xrmrun.ps1 ...`, or `pwsh -File`). The command sets RemoteSigned for its own process only, since Windows PowerShell defaults to Restricted; agents in auto mode accept that policy where they refused a looser one, so no file quotes another (`AgentSetupTests`). A policy set by Group Policy still wins. The Plugin removes the download mark (the `Zone.Identifier` stream) from the files under `Plugins\XrmRun\cli\` once per XrmToolBox session, off the UI thread, touching no other file; a failure goes to the debug traces only. `docs/AGENT.md` says what the user does under a stricter policy. A relative `<path>` is relative to the current folder; the CLI sends the full path.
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
  "scenario": null,
  "status": "Success",
  "reason": null,
  "startedUtc": "2026-11-30T10:52:10Z", "durationMs": 8312,
  "dryRun": true,
  "steps": [{"n":1,"title":"Load legacy accounts","status":"Success"}],
  "lastCheckpoint": "Batch 6/6",
  "cleanup": null,
  "checks": [{"step":1,"message":"every legacy account has an owner","ok":true}],
  "writes": {"real": 0, "simulated": 1240},
  "externalSends": {"count": 1, "list": [{"message":"SendEmail","kind":"email","target":{"logicalName":"email","id":"..."},"simulated":true}]},
  "blocked": null,
  "errors": [],          // [{"message":"...","step":2|null,"type":"Fail"|"Exception"|"Dataverse","exception":"System.InvalidOperationException"|null}]
  "compileErrors": [],   // [{"code":"CS0103","line":3,"column":9,"message":"...","file":"helpers/Finders.cs"}], "file" only in an included file
  "includes": [{"path":"helpers/AccountFinders.cs","sha256":"3f9a..."}],
  "files": [{"path":"out/accounts.csv","separator":";"}],
  "runFolder": ".xrmrun/runs/MigrateAccounts/20261130-115210-a3f9"
}
```
`scenario` is the name of the scenario the run took (§4.6), as declared (`"Slow flow"`), or the unknown name it was asked for; null for the file's own values.

`env` is the connection's alias, `connection` its name (null when there is none), and `tag` the tag the run enforced: `Dev`, `UAT`, `Sandbox`, `Prod` or `Other`, an unconfirmed guess counting as `Other`, or as `Prod` when Prod is the guess (§7.4, §10.7).

`cleanup` is null when the script has no `[Cleanup]` method, else `{"mode":"Always"|"OnSuccess"|"Never","status":"Success"|"Failed"|"Blocked"|"Cancelled"|"Skipped"}`, plus `"besideSurvivingScript": true` when it ran while the steps' script survived a Force stop (§6.7). An error raised in the cleanup has `"step": null` and an extra `"cleanup": true`; it never changes a run that was already Failed, Blocked or Cancelled, and makes a run whose steps all passed take the cleanup's status (§6.8).

`checks` lists every `ctx.Expect` of the run in the order made (§5): `{"step":2,"message":"...","ok":false}`. A check made in `[Cleanup]` has `"step": null` and an extra `"cleanup": true`, as its errors do. The list is empty for a run without checks. A step that failed for its checks has one error of type `Fail` whose message is the reason (`1 of 3 checks failed: the child targets Outlook`). The bridge result carries it.

`reason` says why a `Cancelled` or `Blocked` run ended, as the status line does: the Blocked rule and request (`DataWrite = Deny for manual runs: Create account.`), `Prod confirmation refused`, `Cancelled by the user`, `The agent's client closed the connection.` (§8.2), `Approval timed out` (§7.3), or a Force stop's warning. A refused approval is a Blocked rule like any other (`CustomAPI = Approval for bridge runs, not approved in XrmRun: contoso_RecalculateScore.`). It is null for every other status.

`externalSends` lists every write that acts outside Dataverse (§7.2), real or simulated, in order: its message (`ExecuteAsync` for one sent that way), its kind (`email`, `fax`, `AI call`), the record it targets (a SendEmail's email) or null, and whether DryRun kept it from being sent. `count` is the length of `list`; both are there, empty, for a run without any. The bridge result carries them (phase 4).

`includes` lists the script's included files (§4.2) in the order of their `@include` lines: each `path` relative to the scripts root with `/`, as the file lands on disk (so `helpers\x\..\Finders.cs` is listed `helpers/Finders.cs`), and the `sha256` (lowercase hex) of the bytes read and compiled, the same bytes the run folder keeps under `included/<path>` (§9). It is empty for a script without `@include` lines, and when any `@include` rule is broken (`XR0004`); a compiler error in an included file still lists it. A compile error in an included file has an extra `file` with that path.

`files` lists each output file once, in the order first written: its repo-relative `path` and, for a CSV written by `ctx.Csv`, the `separator` it uses (`","`, `";"`, `"\t"`, `"|"`), null for any other file. A reader splits a CSV on that separator, never on a guess.

`blocked`, when set, holds `{"layer":"A"|"TargetEnv"|"Guard"|"Approval","rule":"...","category":"DataWrite","request":"Update account <id>"}`. For the code guard, `category` is null and `request` is the source line (§7.6).

A validate's result (§6.1) has the fields of run.json that apply to it: `v`, `script`, `file`, `env`, `connection`, `mode`, `status` (`Valid`, `CompileError`, `Blocked`, `Failed`), `reason`, `blocked`, `errors`, `compileErrors`, `includes`, plus `constCount`, `stepCount` and `steps` (each `Pending`), `scenarios` (the scenarios' names, empty for a `CompileError`), and `runFolder` null (no run happened).

```json
{"v":1,"script":"MigrateAccounts","file":"scripts/migrations/MigrateAccounts.cs","env":"dev","connection":"Contoso Dev","mode":"Bridge",
 "status":"Valid","reason":null,"constCount":4,"stepCount":2,"steps":[{"n":1,"title":"Load legacy accounts","status":"Pending"},{"n":2,"title":"Write","status":"Pending"}],
 "blocked":null,"errors":[],"compileErrors":[],"includes":[],"scenarios":["Outlook","Slow flow"],"runFolder":null}
```

A series' result (§4.6) sums up its runs; each run still writes its own run.json. `scenarios` lists the runs in order (the scenarios after the one that stopped the series are left out), each with its `status`, `runId`, `runFolder` and `reason`: run.json's `reason` for a `Blocked` or `Cancelled` run, the failure for a `Failed` one (`1 of 3 checks failed: the child targets Outlook`), else null. `status` is the series' status. A series that ran nothing has `scenarios` empty, with `compileErrors` (every scenario was checked first) or `reason` and one `errors` entry (`This script has no scenarios.`).

```json
{"v":1,"script":"OutboxSharePointTest","file":"scripts/OutboxSharePointTest.cs","env":"dev","connection":"Contoso Dev","mode":"Bridge","status":"Failed","reason":null,
 "scenarios":[{"name":"Outlook","status":"Failed","runId":"20261203-101512-0b3e","runFolder":".xrmrun/runs/OutboxSharePointTest/20261203-101512-0b3e-Outlook","reason":"1 of 3 checks failed: the child targets Outlook"},
              {"name":"Slow flow","status":"Success","runId":"20261203-101513-77c1","runFolder":".xrmrun/runs/OutboxSharePointTest/20261203-101513-77c1-Slowflow","reason":null}],
 "errors":[],"compileErrors":[]}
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
      state@<alias>.json              # ctx.State of the file's own values on one alias (§6.3), shared across its runs
      state.<scenario>@<alias>.json   # ctx.State of one scenario (§4.6) on one alias
      latest.json                     # copy of the last run.json
      <runId>/                        # runId = yyyyMMdd-HHmmss-xxxx (UTC); <runId>-<scenario>/ for a run of a scenario
        script.cs                     # exact source that ran (the buffer for unsaved manual runs; a scenario's values written in)
        included/<path>               # each included file (§4.2), its bytes as compiled; run.json includes lists them
        params.json                   # resolved @host and @param values
        log.txt                       # written live
        writes.json                   # every write: real or simulated, category, target, runAs (the user's email, null for the connected user)
        tracked.json                  # creates + update snapshots
        run.json                      # final result (§8.4)
```

- The run root is a Layer A setting (default `<repo>/.xrmrun/runs`), so a script can't redirect or hide it. `ScriptName` is sanitised. A relative run root stays inside the repo (junctions followed); a full path may point anywhere the user chose; neither may be the repo root itself or inside `.git`. A run root that can't be used ends the run `Blocked` (layer A) before compiling, its run folder then going to the default run root. The state files live under the run root too.
- The first log line is `Run <runId> → <run folder>`, clickable; a run of a scenario names it there, `Run <runId> · scenario Outlook → <run folder>`, then logs `Scenario: Outlook · Target=Outlook, TimeoutSec=300`; a script with included files logs `Included: helpers/OutboxFinders.cs, helpers/LogAccess.cs`.
- A scenario's name goes into its run folder and state file names with path characters, `..` and spaces stripped (`Slow flow` gives `<runId>-Slowflow` and `state.Slowflow@dev.json`). The run history lists those folders with the others.
- The run folders of every alias sit side by side under `<ScriptName>/`; run.json's `env` and `tag` say where each run went, and the run history (§10.3) lists the tab's alias's runs by default.
- Manual runs are logged the same way.

---

## 10. User interface

### 10.1 Layout
One XrmToolBox tool window:
- **Toolbar:** New, Open, Save, Save As, Validate, Run, Cancel / Force stop, Settings (opens the Settings window, §11), and, on the right, the state of the tab's agent bridge with the pipe name: `Bridge on · \\.\pipe\xrmrun-dev`, `Bridge off`, or `Bridge off · <why>` when the switch is on but the bridge can't serve (tag not confirmed, no alias or one that can't name a pipe, another bridge on the alias). A dot comes before that text: solid grey while the bridge is off, a hollow light-grey circle while it listens with no bridge run in progress on the tab's connection, and the connection's tag colour (red on Prod) while one is, in any tab, shown or not. Then the text names the run as a link to its tab, `Agent running · SyncSharePoint.cs`, or counts several, `2 agent runs`, whose click lists their files, each showing its tab. A validate doesn't count, being no run. A bridge turned off (or stopped by an alias or connection change) during a bridge run it took keeps showing that run while it lasts, since turning it off cancels nothing (§8.1): `Agent running · SyncSharePoint.cs · bridge off`, tooltip "Bridge turned off. This run goes on to its end; no new agent request is accepted.", then `Bridge off` once it ends. An agent run that stopped midway (Cancelled, Force stop, the agent's client gone, an approval timed out; not Success, Failed or Blocked, which ran to their end) leaves an amber ⚠ and `Agent run stopped · SyncSharePoint.cs`, a link to its tab, until the user clicks it or another agent run on that connection starts; a run in progress shows first. With several, it names the newest and its click lists them, newest first. The dot doesn't blink and changes only when the state does. The switch itself is in the Policy tab, the only place Layer A changes; a click on the state shows that tab, unless it names agent runs. An agent run of a scenario is named with it, `Agent running · SyncSharePoint.cs · Outlook` (in a series, the scenario at work).
- **Run** runs every step of the tab's script with the scenario picked in its Params tab (§10.5). It is a split button; its menu: **Run all steps** (the same), and **Run all scenarios (3)**, off for a script without scenarios, which runs the series of §4.6 in the tab: the log keeps each run under the last one, each starting with its header; the status line says `Scenario 2/3 · Outlook · Running...` while it goes and sums it up at the end, `Failed · 3 scenarios: 2 passed, 1 failed` (a stop counts the rest as `not run`); the Steps tab follows the run at work. The scenario picked in the Params tab stays as it was. A bridge series (§8.3) shows the same in its tab.
- **Left: Explorer** (§10.3). Connections (alias, tag colour), the scripts root's tree with search, run history of the current script.
- **Centre:** script tabs, the connection bar (connection dropdown, tag, URL, Prod banner), the lock bar and under it the TargetEnv mismatch bar (§7.7), both laid over the editor's top edge, and the editor.
- **Bottom:** the log under the editor, with clickable record links and file paths, and the tab's status line across the tab.
- **Right: side pane** with the tabs Params · Steps · Policy · APIs, from the tab's top to the status line.
- **Resize and fold:** the Explorer, the log and the side pane each have a splitter on their editor side. Dragging it resizes the pane; while it moves only a line shows where it lands, and the panes and the editor resize once, at the drop. Dragging it past half the pane's minimum **folds** the pane (only its splitter strip stays), and dragging a folded splitter back out unfolds it. A chevron on the splitter (◀/▶ for the Explorer and the side pane, ▼/▲ for the log) folds or unfolds it, and unfolding brings back the size it had. With focus on a splitter (Tab), Enter or Space folds or unfolds it and the arrow keys move it 20 px (Shift: 80 px; shrinking a pane at its minimum folds it, growing a folded one opens it at its minimum); a double-click resets the default size, unfolding the pane if needed. Tooltip: "Drag to resize the log. Enter folds it. Double-click resets." (the same for the Explorer and the side pane). Defaults: Explorer 230 px, side pane 290 px, log 150 px; minimums: Explorer 160 px, side pane 240 px, log 80 px; the editor always keeps at least 300 × 120 px (all at 100 % scaling, scaled with the screen's DPI). A smaller window shows a pane smaller than its size, never under its minimum, and the size comes back when the window grows; the status line always shows. The size and fold state of each pane are one for every tab (a tab shown takes the sizes another tab gave them) and are kept with the user's settings (§11). Folding the side pane hides no safety signal: the connection bar, the Prod banner, the lock bar and the status line stay where they are. A click that asks to see a side pane tab (the toolbar's bridge state showing the Policy tab) unfolds it; a bridge run showing the Steps tab doesn't.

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
The left pane, shared by every tab, resized and folded by its splitter (§10.1), from top to bottom:
- **Connections:** the tool's connections (the main one, then the additional ones), each named with its alias (`Contoso UAT (uat)`), a dot and a label in the colour of the tag runs follow (§10.7; an unconfirmed tag shows with a `?`). The shown tab's connection is selected. A click moves the shown tab to that connection, as picking it in the tab's connection dropdown does (§10.2: refused, with that tab shown, where the file is already open); the list can't be clicked while the shown tab runs (§8.5).
- **Scripts:** the tree of the scripts root (Settings window, §11; the repo folder by default), mirroring its subfolders, folders first, then files, each sorted by name. It lists the `.cs` files; a folder shows only when it holds one. Folders named `.git`, `.xrmrun`, `bin` or `obj` are hidden with all they hold, and junctions and links are not followed. Folders show open until the user collapses one. With no repo folder yet, or a scripts root that doesn't exist, the pane says so.
- **Search** by file name: the scripts whose file name contains the text, ignoring case, with the folders that hold them (folder names are not searched); the pane says when none matches.
- A FileSystemWatcher on the scripts root adds, removes and renames entries as files and folders are created, deleted or renamed on disk. The tree is read again, off the UI thread, once changes stop for 300 ms, so a burst of changes (a checkout) reads it once; changes inside a hidden folder (runs writing under `.xrmrun`) are ignored. A file's edits don't touch the tree (the tab reloads them, §10.4).
- A click (or Enter) on a script opens it in a tab, or shows its tab if it's already open (§10.4's rules); the tree selects the shown tab's script.
- **Run history** of the shown tab's script, under the tree (a splitter gives it more room), titled with its ScriptName: the run folders under `<run root>/<ScriptName>/` (the run root of the tab's connection, §9) named after a run id, newest first by the time their run id names (runs started in the same second by their folder's creation time). Each shows its status, run id, alias, Manual or Bridge, DryRun or DryRun off, and duration, and its checks on the right (`2/3`, in the error colour when one failed), read from its `run.json`. Once a run listed took a scenario (§4.6), a Scenario column shows each run's (`(file values)` for the others) beside its status, the run id moving to the line under it, and a filter above the list keeps one scenario: All scenarios, then each one seen in the runs listed; a folder without `run.json` shows `Unfinished` (still running, or stopped before the end), one whose `run.json` can't be read (not JSON, no status) shows `Unreadable` with why. It lists the newest 50, then **Show more** adds 50 at a time. It is read off the UI thread when the shown tab's script changes (another tab, Open, Save As, its ScriptName const, its connection or run root) and when any run ends in the tool, manual or bridge. With no run yet, no repo folder or a run root that can't be used, it says so.
  - **Per connection by default.** The history lists the runs whose `run.json` names the shown tab's connection alias (`env`, ignoring case), and the runs whose alias isn't known yet (a run still going, an `Unreadable` one). Run folders of every alias sit side by side (§9), so without this a run on Prod would show in a Dev tab's history. An **All environments** box in the history bar, beside the scenario filter, lists the other aliases' runs too; it shows whenever the script has runs of another alias (or while ticked). Ticked, each run's second line starts with its alias and tag (`prod · Prod · Manual · ...`, run.json `tag`, §8.4), and a run of another tag than the tab's ends with that tag in its colour (§10.7: Prod in red). The box is the tab's own, kept for the session: another tab starts unticked. The scenario filter works on the runs listed either way; Show more counts only them. With runs of other aliases only, the history says `No runs on this connection yet. Tick All environments to see the others.` Every `run.json` is read once and kept while it doesn't change, so the filter costs one read per new run.
  - A click (or Enter) shows that run's log in the tab's log pane, in place of the tab's own: a grey band first says `Past run <runId> · <status> · ...`, then, for a run of another alias than the tab's, `Another environment: this run was on prod (Prod), not on this tab's dev.`, and links the run folder, then its `log.txt` with the log's links (the run header, URLs, repo paths), at most its last 5000 lines (the band then says so). The status line says it is a past run; the next run or Validate starts the log afresh (§10.8). While the tab runs, its log keeps showing that run and the status line says so.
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
- Resized and folded by its splitter (§10.1); folded, its tabs keep their state and a run still updates them.
- **Params:** the `@host` section, then the `@param` section, one control per const (§4.2). An invalid literal shows an inline error and doesn't rewrite the file.
  - A script with scenarios (§4.6) gets a **Scenario** dropdown at the top: `(file values)` first, then each scenario in file order. Under it one line says what the pick does: "The values written in the file. Changing a control rewrites its const.", or for a scenario "Sets for this run: Target=Outlook, TimeoutSec=300. The file keeps its values." The consts the scenario sets show its values, can't be changed and are marked `◆ scenario` (violet); the others stay editable and still rewrite the file. `@host` consts never change with the scenario. Run, the step buttons and Reset state take the pick. It is kept per tab (not in the file, not across sessions); a pick the buffer no longer declares (renamed, removed) goes back to `(file values)`.
- **Steps:** each step with its status and a Run button, Cleanup status, Reset state. For a script with scenarios, a line above the steps names the scenario they show (`Scenario: Outlook`): the last run's (an agent's run may take another one than the pick), else the pick; during a series the run at work (`Scenario 2/3 · Outlook`). Picking another scenario puts the steps back to Pending. Reset state deletes the state of that scenario only (`state.Outlook.json`, §6.3); its button, its question and the status line name it (`Reset state · Outlook`). A step or cleanup that made checks (§5) shows `2/3 checks` beside its status, in the error colour when one failed; a click shows or hides the list (`✓`/`✗` and the message), and a failed check opens it. When a run ends, the tab shows that run's final statuses and checks, whatever status change was still on its way to the UI; they stay while the buffer keeps that step, and a new run of the step clears them.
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
- Under the editor, resized and folded by its splitter (§10.1); folded, it still records each line and shows them when unfolded.
- Live, monospace. `EntityReference` values and URLs become links to record forms; repo paths open in Explorer.
- Bridge lines are prefixed `[bridge]`: every line of a bridge run, and what the bridge says about a request (a bridge validate's one line, a request waiting for the tab, a client that left). The run's `log.txt` and the lines the client gets carry no prefix.
- A run (manual or bridge) and the toolbar's Validate each start with an empty log, so it shows the last one alone; a bridge validate only adds its line. A series of scenarios starts with an empty log and keeps each run under the last one.
- A run's lines show in the order it wrote them, its header first; what its end adds (its compile errors) comes under them, whatever order the UI thread gets them in.
- Lines starting with `⚠ ` (external sends, §7.2) are bold on a yellow background.

### 10.9 Lock
See §8.5.

### 10.10 Debug traces
Off by default. **Settings › General › Debug traces** turns them on (kept with the settings, §11); `XRMRUN_UI_TIMING=1` turns them on for one session (the self-test, agents). While on, XrmRun writes one line per slow event, `14:03:21.507 · handler · toolbar Run · 42 ms`:
- `handler`: an XrmRun UI handler that took 30 ms or more (toolbar buttons, the Run menu, script tab and side pane tab switches, Explorer and run history clicks, the Settings window from the click to its first paint, the side pane shown after typing). Time spent in a dialog it opened (a message box, a file picker) is left out and the line says so. Every handler is timed by one wrapper at its event wiring.
- `stall`: the UI thread didn't answer a watchdog thread's ping for 100 ms or more. The line names the XrmRun handler that ran during it, else says `outside XrmRun`: XrmToolBox's own work, a WPF or WinForms redraw, or XrmRun work that no click started (a log line shown, a read coming back).
- `first use`: the load time of a heavy part, once per session: the first script tab (AvalonEdit, WPF), Roslyn's first read of a script, the first compile. The last two run off the UI thread.

A header comes first: XrmRun's version, Debug or Release build, XrmToolBox's version, Windows' version, the screen scaling, the process's DPI awareness, and the script tabs open. Lines name XrmRun's own actions and numbers only: never script text, const values, Dataverse data, connection names or URLs, user names; a path would be written with `%USERPROFILE%`. One file per session in `%LOCALAPPDATA%\XrmRun\traces`, the last 10 kept. **Copy traces** puts this session's trace on the clipboard, ending with the script tabs open now, ready to paste into a bug report; **Open folder** shows the files. Off, a wrapped handler costs one boolean read; on, nothing is allocated for an event under the threshold.

What the traces led to: the Settings window is built at its first opening and shown again after that, starting over from the saved settings each time. A new tab builds its Policy and APIs panes the first time their tab is shown. While a tab is shown and idle, with no run, its Policy pane is built and its windows made a few at a time, so the first show only lays it out. A side pane tab or window shown again is not laid out again unless its size or text changed. The Params tab keeps the rows of consts that didn't change. A dropdown's slide is Windows' own animation (Windows "Animate controls and elements inside windows"), not XrmRun's.

---

## 11. Settings and storage

| Setting | Where | Scope |
|---|---|---|
| Repo root, scripts root | XrmToolBox SettingsManager (user profile; stored as XML through `XmlSerializer`, so settings classes are XML-serialisable, with no dictionaries) | Per XrmRun instance (the last one picked is saved) |
| CSV separator, editor font size and tab width, `TargetEnv` of a new script, message overrides (§7.2), Debug traces on or off (§10.10) | XrmToolBox SettingsManager, with the repo root | Per user, every connection |
| Debug trace files (§10.10) | `%LOCALAPPDATA%\XrmRun\traces`, one per session, the last 10 kept | Per user |
| Files open in script tabs, and the one shown (§10.1) | XrmToolBox SettingsManager, with the repo root | Per user (the XrmRun instance that saved last) |
| Size and fold state of the Explorer, the side pane and the log (§10.1) | XrmToolBox SettingsManager, with the repo root | Per user (the XrmRun instance that saved last) |
| Layer A: alias, tag, grid, overrides, switches, run root | XrmToolBox SettingsManager, keyed by XrmToolBox connection id | Per connection |
| Custom API cache, systemuser cache | Memory; refreshable | Per connection, per session |
| Script consts | The `.cs` file | Per script |
| State | `<run root>/<ScriptName>/state@<alias>.json`, `state.<scenario>@<alias>.json` (default run root `.xrmrun/runs`) | Per script, alias and scenario |
| Run history's All environments box | Memory | Per tab, per session |

Layer A is deliberately outside the repo, so editing repo files never changes it.

The **Settings window** (toolbar Settings button; locked during a run) is the only place the per-user settings change, each change saved at once; scripts and agents can't change them. It opens on the settings saved last (another XrmRun tab may have changed them), with this tab's repo folder.
- **General:** repo folder (Browse; the first run still asks when none is set), scripts folder (the folder the Explorer shows, §10.3: Browse picks a folder inside the repo folder, saved relative to it, so it follows the repo folder; the repo folder itself by default; a folder outside it, or inside `.git`, `.xrmrun`, `bin` or `obj`, is refused with a line saying why), CSV separator (Windows list separator, the default, shown with the character it stands for, or Comma, Semicolon, Tab, Pipe; a list separator a CSV can't split on, such as a letter or a space, falls back to a comma), editor font size (6 to 36 points, default 10) and tab width (1 to 16, default 4), applied to the editor at once, and the `TargetEnv` a new script starts with (default `dev`; today the starter buffer, later New). A run uses the separator saved when it starts, and `run.json` `files` records it per CSV (§8.4). **Debug traces** (off by default, §10.10), with **Copy traces** and **Open folder** beside it.
- **General, agent rows** (install-wide, nothing saved): the full paths of the installed agent CLI (`Plugins\XrmRun\cli\xrmrun.ps1`) and of `XrmRun.Abstractions.dll`, found from the folder `XrmRun.Abstractions.dll` was loaded from (never a fixed path), each with a Copy button, and a line `Not found. Reinstall XrmRun from the Tool Library.` beside a file that isn't there. **Copy agent snippet** copies the lines a user pastes into their repo's `CLAUDE.md` or `AGENTS.md`: the installed path of the agent guide (`Plugins\XrmRun\cli\AGENT.md`, §17), to read before writing a script, the installed path of the `xrmrun` agent skill (`Plugins\XrmRun\cli\skills\xrmrun\SKILL.md`, the repo's `skills/xrmrun/SKILL.md`) and where to copy its whole folder, `references\` included, for Claude Code (`.claude\skills\xrmrun\` in the scripts repo), the `validate`, `run` and `status` commands with that path (`powershell -NoProfile -ExecutionPolicy RemoteSigned -File "<path>" ...`, `validate` and `run` with `[-Quiet]`) and what `-Quiet` leaves out (§8.3), the result line and exit codes (§8.3, §6.8), and how to compile the scripts locally (§4.1): copy `cli\XrmRun.Scripts.csproj.template` once into the scripts folder as `XrmRun.Scripts.csproj`, then `dotnet build XrmRun.Scripts.csproj -p:XrmRunFolder="<the folder>"`. The template targets net48, references `$(XrmRunFolder)\XrmRun.Abstractions.dll` and Microsoft.CrmSdk.CoreAssemblies, compiles every `.cs` under its folder except `.xrmrun` (run folders keep a copy of each script) and `.git`, and fails with a line naming `-p:XrmRunFolder` when the DLL isn't there (it has no default folder). A run root set elsewhere inside the scripts folder (Policy tab) is not excluded.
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
- nuspec (`XrmRun.nuspec`): `lib\net48\Plugins\XrmRun.dll` (no PDB), its dependencies under `lib\net48\Plugins\XrmRun\` (exactly the Plugin project's `XtbPrivateDlls`), the agent CLI, the scripts csproj template, the agent guide and the agent skill under `lib\net48\Plugins\XrmRun\cli\` (`xrmrun.ps1`, `XrmRun.Scripts.csproj.template`, `AGENT.md`, `skills\xrmrun\SKILL.md` and each file of `skills\xrmrun\references\`, the `XtbPrivateFiles`: the Tool Library installs every file under `Plugins`, whatever its type, [docs/research/tool-library-non-assembly-files.md](docs/research/tool-library-non-assembly-files.md)), a flat `<dependency id="XrmToolBox" version="1.2026.9.78"/>` (the XrmToolBox the tool is built against), the icon (`docs/images/icon.png`, embedded and as `iconUrl`) and `projectUrl` (both say `OWNER` until the GitHub repo is public). MIT, tags `XrmToolBox Dataverse Scripting CSharp Agent`.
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
1. The script contract (§4, §5), with the samples.
2. Always `validate` before `run`. Fix compile errors from the JSON, never by guessing. Valid doesn't promise the run passes the category grid.
3. Read the exit code (§6.8): 10 means no result at all (no bridge for `TargetEnv`, see `xrmrun.ps1 status`), 5 means the CLI gave up and the run was cancelled in XrmRun; its run folder is in the `TimedOut` result.
4. Start with `DryRun = true`. Switch to `false` only after a dry run gave the expected counts, and say so.
5. Set `TargetEnv` to one alias. Never set it to a Prod alias unless the user asks.
6. Run `validate` and `run` with `-Quiet` (§8.3). Read results from the final `XRMRUN-RESULT` line, then from `runFolder` and the files listed in `files`; open `runFolder\log.txt` only when the status isn't `Success` or `Valid`, or when the counts need checking against the log. Split a CSV on the `separator` its `files` entry gives (the user's setting, often `;`), never on a comma by habit.
7. On `Blocked`, report the rule to the user. Don't try to work around it (no reflection, no other client, no XML by URL, no settings edits).
8. Use `ctx.Checkpoint` in long loops, `PollUntil` for async waits, `[Cleanup]` + `DeleteTracked` for tests.
9. Prefer emails over GUIDs for users.
10. Testing a flow or plugin: assert with `ctx.Expect` so one run reports every check, and `ctx.Fail` only to stop at once; declare the test's variants as scenarios (§4.6) rather than copies of the script; run them with `-AllScenarios -Quiet`, then open the `log.txt` of each run the summary lists as failed. Code shared by several scripts goes in an included file (§4.2).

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
| Run folder | `<runRoot>/<ScriptName>/<yyyyMMdd-HHmmss-xxxx>/`, `latest.json`; `.xrmrun/` git-ignored. |
| Steps and waits | `[Step]` methods, `ctx.State` saved as JSON, `PollUntil` with timeout and cancel. |
| Cancel | Cooperative at safe points and `Checkpoint`; Force stop after 10 s; Cleanup always attempted, reading `ctx.Run`. |
| Tracking | Creates recorded as they return; update snapshots if TrackChanges; `DeleteTracked`, `RollbackUpdates`. |
| Impersonation | Script chooses (RunAs, `As`, `TryAs`); Layer A allows it. Users stored by email; GUIDs shown with a warning, never auto-rewritten. |
| Libraries | No `@ref` and no NuGet in scripts for v1. |
| Shared helpers | `// @include <path>` lines at the top of a script, one level only; each included file copied to the run folder and hashed in run.json (ADR-0007). |
| Test variants | `[Scenario]` attributes override `@param` consts only, in the compiled copy, never in the file; a series runs them all (ADR-0006). |
| Checks | `ctx.Expect` records a check and goes on; a failed check fails its step when the step ends. |
| UI | One window, multi-connection, a connection per tab, repo tree with search, editable editor (New/Save/Save As), unsaved manual runs, side pane Params/Steps/Policy/APIs, lock during runs, clickable log. |
| Code guard | Bridge runs can't use reflection, networking, processes, P/Invoke or their own Dataverse client unless explicitly allowed. |
| Concurrency | Parallel tabs with cloned services; Solution messages serialised per environment. |
| Dropped | Exe build, plugin-DLL build, multi-environment TargetEnv, `--env`, admin-only rule, standalone CLI authentication. |
| Tooling | VS Code only, SDK-style projects by hand, VS Community as a backup; spike first. |
