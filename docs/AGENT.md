# XrmRun agent guide

For a coding agent that writes and runs C# scripts against Dataverse through XrmRun. XrmRun is an XrmToolBox tool: it compiles a script from the repo and runs it on the connection the script's `TargetEnv` names. You reach it through a local named pipe with the agent CLI, `xrmrun.ps1`. The user sets the limits of every run in XrmRun (Layer A); you choose options inside them with the script's `@host` consts (Layer B). A script value outside Layer A ends the run `Blocked`; XrmRun never lowers it for you.

## Setup in a scripts repo

The user copies the agent snippet from XrmRun (Settings › General › Copy agent snippet) into the repo's `CLAUDE.md` or `AGENTS.md`. It holds the installed path of the CLI, of this guide and of the `xrmrun` agent skill, which XrmRun installs beside the CLI (`cli\AGENT.md`, `cli\skills\xrmrun\SKILL.md`), so the copies there match the installed version. Here it is with `<XrmRun folder>` standing for that path (the tool's `Plugins\XrmRun` folder, shown in full in the Settings window):

```text
## XrmRun scripts

The C# scripts in this repo run in XrmToolBox through XrmRun, on the connection their TargetEnv const names. Run them only with the XrmRun CLI. The user turns the bridge on in XrmRun and decides there what runs may do.

- Before writing a script, read the agent guide (script contract, reading the result, what to do when Blocked): "<XrmRun folder>\cli\AGENT.md"
- The agent skill (the loop and its safety rules), same version as the CLI: "<XrmRun folder>\cli\skills\xrmrun\SKILL.md". For Claude Code, copy it into this repo as .claude\skills\xrmrun\SKILL.md.
- Check a script (compiles it, runs nothing): powershell -NoProfile -ExecutionPolicy Bypass -File "<XrmRun folder>\cli\xrmrun.ps1" validate <path> [-Quiet]
- Run a script: powershell -NoProfile -ExecutionPolicy Bypass -File "<XrmRun folder>\cli\xrmrun.ps1" run <path> [-All | -Step N] [-TimeoutSec 1800] [-Quiet]
- List the bridges XrmRun serves: powershell -NoProfile -ExecutionPolicy Bypass -File "<XrmRun folder>\cli\xrmrun.ps1" status
- -Quiet prints only the waiting lines and the result; the whole log stays in the run folder's log.txt.
- The last line printed is the result: XRMRUN-RESULT {...} (the run.json). Exit codes: 0 Success or Valid, 1 Failed, 2 CompileError, 3 Blocked, 4 Cancelled, 5 TimedOut, 10 no result (no bridge for the TargetEnv, the bridge gone before its result, no TargetEnv, the script unreadable, bad arguments).
- Compile the scripts locally: copy "<XrmRun folder>\cli\XrmRun.Scripts.csproj.template" once into the scripts folder as XrmRun.Scripts.csproj, then run there: dotnet build XrmRun.Scripts.csproj -p:XrmRunFolder="<XrmRun folder>"
```

The commands below write `xrmrun.ps1` for that whole `powershell -NoProfile -ExecutionPolicy Bypass -File "<XrmRun folder>\cli\xrmrun.ps1"` prefix. `pwsh -File` works the same. A relative `<path>` is relative to the current folder.

The bridge serves only while XrmToolBox is open with XrmRun on that connection, the connection's tag is confirmed and its bridge switch is on (Policy tab; on by default for a Dev connection). Those are the user's steps.

## The loop

1. **Write the script** to the contract below, with `const bool DryRun = true;` and `TargetEnv` set to one alias. Start from the sample closest to the task.
2. **Compile locally** when the repo has `XrmRun.Scripts.csproj`: `dotnet build XrmRun.Scripts.csproj -p:XrmRunFolder="<XrmRun folder>"`. Done when it builds with no error.
3. **Validate**: `xrmrun.ps1 validate <path> -Quiet`. Done at exit 0 (`Valid`). On exit 2, fix each entry of `compileErrors` at its `line` and `column`, using its `code` and `message`, then validate again. On exit 3, see [Blocked](#blocked). `Valid` checks consts, compile, steps, `TargetEnv`, the code guard and the `@host` consts against the Bridge switches; the category grid (which requests a run may send) and `ctx.As`/`ctx.TryAs` are checked only when the script runs.
4. **Dry run**: `xrmrun.ps1 run <path> -Quiet`. Read the result (below). Done when `status` is `Success` and `writes.simulated`, the log and the output files show what you expected.
5. **Report to the user**: the counts, the files written, and any `externalSends` (a real run sends them).
6. **Real run**, only when the task needs real writes: set `DryRun = false`, tell the user you did and why, run again, and report `writes.real`.

Use `-Quiet` by default: the CLI then prints only the `(waiting: ...)` lines, its own `xrmrun:` messages and the result, and the whole log stays in `runFolder\log.txt`. Open that file only when the status isn't `Success` or `Valid`, or when the counts need checking against the log. On `Blocked`, the result gives the rule and the refused request (`blocked.rule`, `blocked.request`), but the `Unblock:` line is only in the log: for a run, in `runFolder\log.txt`; a validate has no run folder (`runFolder` null), so validate again without `-Quiet`.

Use `-Step N` to run one step alone; it starts from the `ctx.State` the earlier runs saved. A run waits while the script's tab in XrmRun is busy and logs `Waiting for the current run in XrmRun to end.` once.

## Script contract

One `.cs` file holds one `public class` implementing `IScript` (`using XrmRun;`). Each script class needs a name of its own: the local build compiles every script into one assembly.

```csharp
using Microsoft.Xrm.Sdk.Query;
using XrmRun;

public class CountAccounts : IScript
{
    const string TargetEnv = "dev"; // @host type=env
    const bool DryRun = true;       // @host
    const int Top = 50;             // @param min=1 max=500 desc="Accounts to read"

    [Step(1, "Count")]
    public void Count(Ctx ctx)
    {
        var query = new QueryExpression("account") { TopCount = Top };
        ctx.Log(ctx.Service.RetrieveMultiple(query).Entities.Count, " accounts");
    }
}
```

- Steps are `public void Name(Ctx ctx)` methods marked `[Step(n, "title")]`, run in ascending order, numbers unique. A script without steps may have one `public void Run(Ctx ctx)` instead. At most one method is marked `[Cleanup]`.
- A const the side pane shows fits on one line: `const <bool|int|string> <Name> = <literal>; // @host|@param [key=value ...]`. A string literal has no escape sequences. Keys: `desc="..."`, `options=A|B|C` (string), `min=` and `max=` (int), `type=user` (string: a user's email), `type=env` (string: an alias). A value outside `min`/`max` or `options` is a `CompileError` `XR0001`, never clamped.

`@host` consts XrmRun reads and enforces:

| Const | Default | What it does |
|---|---|---|
| `TargetEnv` | none: the run is refused | The alias of the connection the run is for. The CLI picks the bridge from it. Exactly one alias. |
| `DryRun` | `true` | Reads are real; writes are logged `[dry-run]` and counted, not sent. |
| `BypassPlugins`, `BypassFlows` | `false` | Skip custom plugins, or flows, on every write. Blocked unless the user allows bypass for bridge runs (allowed by default on Dev only). |
| `RunAs` | `""` (the connected user) | Sends the whole run as another user (email). Blocked unless the user allows RunAs for bridge runs (off by default). |
| `Cleanup` | `Always` (`Never` on Prod) | `Always`, `OnSuccess` or `Never`: when `[Cleanup]` runs. |
| `TrackChanges` | `true` (`false` on Prod) | Saves the old values before each Update, for `ctx.RollbackUpdates()`. |
| `ScriptName` | the file name | Names the script's folder under the run root. |

`Ctx`:

| Member | Use |
|---|---|
| `Service` | The run's `IOrganizationService`. Every request goes through Layer A, DryRun, bypass, RunAs and tracking. |
| `Log(params object[])` | A log line. An `EntityReference` part prints the table, name, id and record link. |
| `Link(EntityReference)` | The record's form URL. Fails the step when the connection's web address is unknown; `Log` of the reference is safer. |
| `State` | A dictionary saved to `state.json` after each step and kept across runs. Values come back as read from JSON: string, bool, null, int, long, double, decimal, DateTime, Guid, EntityReference, and lists (as `List<object>`) and dictionaries of these. |
| `Csv(path, rows)`, `Json(path, value)`, `SaveFile(path, bytes)`, `DownloadFileColumn(record, column, path)` | Write an output file at a path relative to the repo root, outside `.xrmrun` and `.git`. Listed in the result's `files`. |
| `Checkpoint(label)`, `CheckCancel()` | A place where a Cancel stops the run; `Checkpoint` also logs the label (the result's `lastCheckpoint`). |
| `PollUntil(probe, timeoutSec, intervalSec)` | Calls `probe` until it returns non-null; null once the timeout expires. Each attempt is logged. |
| `Fail(reason)` | Ends the run `Failed` with that reason. |
| `As(user, body)`, `TryAs(user, body)` | Run `body` as another user. `TryAs` returns `Denied`, `Privilege` and `Message` when Dataverse refuses for want of access. Both need RunAs allowed for bridge runs. |
| `RolesOf(user)` | The security roles given to the user directly, sorted. |
| `DeleteTracked()`, `RollbackUpdates()` | Delete what this run created, restore what it updated, in reverse order. |
| `Run` | `RunId`, `Env`, `Mode`, `Status` (inside `[Cleanup]`: the status so far), `CompletedSteps`, `LastCheckpoint`, `DryRun`. |

Habits that keep runs predictable:

- Name users by email in `RunAs`, `As`, `TryAs`, `RolesOf` and `type=user` consts. A GUID holds in one environment only.
- Call `ctx.Checkpoint` once per batch in long loops, so the user's Cancel stops the run between batches.
- Wait for flows and plugins with `ctx.PollUntil`.
- Give a test a `[Cleanup]` that calls `ctx.DeleteTracked()`. Records the script didn't create (a flow's child record) and side effects outside Dataverse (SharePoint, Outlook, emails) need their own cleanup code.
- Clear `State` keys an earlier run left before a step that sets them again, so a later cleanup touches only what this run made.
- In DryRun, later reads don't see simulated writes: logic that reads back what it just created behaves differently.

Bridge runs pass the **code guard**, which refuses reflection, `System.Net`, `System.Diagnostics.Process`, P/Invoke, building a Dataverse client (`ServiceClient`, `CrmServiceClient`...) and XML loaded from a string that may be a URL. Work through `ctx.Service`; file access is allowed.

## Samples

In the XrmRun repo, each runs on the fake service in the tests:

- [MigrateAccounts.cs](../samples/scripts/MigrateAccounts.cs): two steps. Step 1 pages through active accounts, writes the plan to `out/migrate-accounts.csv` and keeps it in `State`; step 2 updates each account with a `Checkpoint` per batch. The DryRun-first pattern.
- [OutboxSharePointTest.cs](../samples/scripts/OutboxSharePointTest.cs): an end-to-end test. Creates a tracked record, waits with `PollUntil` for the record a flow creates, saves its response with `ctx.Json`, and its `[Cleanup]` deletes both (`DeleteTracked`) and logs the SharePoint folder to delete by hand.
- [CheckSalesRoles.cs](../samples/scripts/CheckSalesRoles.cs): read-only. `RolesOf` per user, then `TryAs` reads of three tables, a CSV matrix, and `Fail` naming users without the expected role. Under the default Bridge policy its step 2 ends `Blocked` (`RunAs is not allowed for bridge runs`): `TryAs` needs the user to allow RunAs for bridge runs in the Policy tab first. Validate passes, since `TryAs` is checked when it runs.

## Reading the result

The CLI prints the log lines as they stream (none with `-Quiet`), then the result as its last line: `XRMRUN-RESULT ` followed by the run's `run.json` on one line. Read the exit code first.

| Exit | Status | What to do |
|---|---|---|
| 0 | `Success`, or `Valid` for a validate | Read the result. |
| 1 | `Failed` | Read `errors` (`message`, `step`, `type` `Fail`/`Exception`/`Dataverse`, `exception`), fix, run again. A request the bridge refused (a bad argument) is `Failed` too, with `runFolder` null. |
| 2 | `CompileError` | Fix each `compileErrors` entry (`code`, `line`, `column`, `message`). `XR0001` is a const line, `XR0002` a step rule. |
| 3 | `Blocked` | See [Blocked](#blocked). |
| 4 | `Cancelled` | The user cancelled, or an approval had no answer within 10 minutes. `reason` says which. Ask the user before running again. |
| 5 | `TimedOut` | `-TimeoutSec` expired: the CLI closed the connection, and that cancelled the run in XrmRun. This result is the CLI's own; `runFolder` (a full path here) holds the run's `run.json`, which says `Cancelled`. |
| 10 | none | No result. The CLI printed why: no `TargetEnv`, no live bridge for it, the bridge went away, or bad arguments. Run `xrmrun.ps1 status`, which lists each bridge as `live` or `stale`, and ask the user to turn on the bridge of the connection with that alias. |

Fields of the result:

- `status`, `reason` (why a `Blocked` or `Cancelled` run ended), `env` (alias), `connection`, `tag` (`Dev`, `UAT`, `Sandbox`, `Prod`, `Other`), `mode` (`Bridge`), `dryRun`, `runId`, `startedUtc`, `durationMs`.
- `steps`: `n`, `title`, `status` (`Success`, `Failed`, `Blocked`, `Cancelled`, `Skipped`...). `lastCheckpoint`. `cleanup`: null without a `[Cleanup]`, else its `mode` and `status`.
- `writes`: `real` and `simulated` counts.
- `externalSends`: `count` and `list` of writes that act outside Dataverse (`message`, `kind` `email`/`fax`/`AI call`, `target`, `simulated`). In a dry run, they are what a real run would send.
- `blocked`: `layer`, `rule`, `category`, `request`, when `Blocked`.
- `errors`, `compileErrors`.
- `files`: each output file once, `path` (relative to the repo root) and `separator`. Split a CSV on its `separator` (often `;`, the user's setting), never on a comma by habit; `separator` is null for a file that isn't a CSV.
- `runFolder`: relative to the repo root (a full path when the user set the run root outside it). It holds `log.txt` (the whole log), `writes.json` (every write, real or simulated, with its category and target), `tracked.json` (records created and old values saved), `params.json` (the const values used), `script.cs` (the exact source that ran) and `run.json`. `state.json` sits one level up, in the script's folder.

A validate's result has `status` (`Valid`, `CompileError`, `Blocked`, `Failed`), `constCount`, `stepCount`, `steps` (all `Pending`), `blocked`, `errors`, `compileErrors`, and `runFolder` null.

While a run waits for the user, the CLI prints `(waiting: approval)`: XrmRun asks the user before the first real request of a category set to Approval. Tell the user to answer in XrmRun. Refused, the run ends `Blocked` (layer `Approval`); unanswered for 10 minutes, `Cancelled`. `(waiting: publishLock)` means a Solution request waits for another one on the same environment to end. `-TimeoutSec` (default 1800) counts both waits.

## Blocked

`Blocked` means a limit the user set stopped the run: Layer A (`blocked.layer` `A`), the `TargetEnv` check, the code guard (`Guard`) or a refused approval (`Approval`). The result's `blocked.rule` gives the rule. The `Unblock:` line naming the user's setting is in the log only (with `-Quiet`, in `runFolder\log.txt`; for a validate, validate again without `-Quiet`), such as:

```
BLOCKED by Layer A — connection "Contoso Stage" (stage)
Request: Update account 3f2a…  (category DataWrite)
Rule: DataWrite = DryRun only for bridge runs; script set DryRun=false
Unblock: Policy › Data write › Bridge, or run it manually
```

Report the rule and the `Unblock` line to the user and wait for their decision. The limit stays where the user put it: work inside it through `ctx.Service` and the `@host` consts, and leave XrmToolBox's settings files, other Dataverse clients, reflection and XML loaded by URL alone. A `DryRun = true` version of the run often still answers the question.

## Environments

- Set `TargetEnv` to one alias. Use a Prod alias only when the user asks for it.
- The result's `tag` is the environment tag the run followed. On Prod the defaults are `Cleanup = Never` and `TrackChanges = false`, and the default Bridge policy allows reads only.
