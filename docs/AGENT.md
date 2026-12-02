# XrmRun agent guide

For a coding agent that writes and runs C# scripts against Dataverse through XrmRun. XrmRun is an XrmToolBox tool: it compiles a script from the repo and runs it on the connection the script's `TargetEnv` names. You reach it through a local named pipe with the agent CLI, `xrmrun.ps1`. The user sets the limits of every run in XrmRun (Layer A); you choose options inside them with the script's `@host` consts (Layer B). A script value outside Layer A ends the run `Blocked`; XrmRun never lowers it for you.

## Setup in a scripts repo

The user copies the agent snippet from XrmRun (Settings › General › Copy agent snippet) into the repo's `CLAUDE.md` or `AGENTS.md`. It holds the installed path of the CLI, of this guide and of the `xrmrun` agent skill, which XrmRun installs beside the CLI (`cli\AGENT.md`, `cli\skills\xrmrun\SKILL.md`), so the copies there match the installed version. Here it is with `<XrmRun folder>` standing for that path (the tool's `Plugins\XrmRun` folder, shown in full in the Settings window):

```text
## XrmRun scripts

The C# scripts in this repo run in XrmToolBox through XrmRun, on the connection their TargetEnv const names. Run them only with the XrmRun CLI. The user turns the bridge on in XrmRun and decides there what runs may do.

- Before writing a script, read the agent guide (script contract, reading the result, what to do when Blocked): "<XrmRun folder>\cli\AGENT.md"
- The agent skill (the loop, its safety rules, and how to write Dataverse tests and bug repros), same version as the CLI: "<XrmRun folder>\cli\skills\xrmrun\SKILL.md". For Claude Code, copy its folder (SKILL.md and references\) into this repo as .claude\skills\xrmrun\.
- Check a script (compiles it, runs nothing): powershell -NoProfile -ExecutionPolicy RemoteSigned -File "<XrmRun folder>\cli\xrmrun.ps1" validate <path> [-Quiet]
- Run a script: powershell -NoProfile -ExecutionPolicy RemoteSigned -File "<XrmRun folder>\cli\xrmrun.ps1" run <path> [-All | -Step N] [-Scenario <name> | -AllScenarios] [-TimeoutSec 1800] [-Quiet]
- List the bridges XrmRun serves: powershell -NoProfile -ExecutionPolicy RemoteSigned -File "<XrmRun folder>\cli\xrmrun.ps1" status
- -Quiet prints only the waiting lines and the result; the whole log stays in the run folder's log.txt.
- The last line printed is the result: XRMRUN-RESULT {...} (the run.json). Exit codes: 0 Success or Valid, 1 Failed, 2 CompileError, 3 Blocked, 4 Cancelled, 5 TimedOut, 10 no result (no bridge for the TargetEnv, the bridge gone before its result, no TargetEnv, the script unreadable, bad arguments).
- Compile the scripts locally: copy "<XrmRun folder>\cli\XrmRun.Scripts.csproj.template" once into the scripts folder as XrmRun.Scripts.csproj, then run there: dotnet build XrmRun.Scripts.csproj -p:XrmRunFolder="<XrmRun folder>"
```

The commands below write `xrmrun.ps1` for that whole `powershell -NoProfile -ExecutionPolicy RemoteSigned -File "<XrmRun folder>\cli\xrmrun.ps1"` prefix. `pwsh -File` works the same. A relative `<path>` is relative to the current folder.

`-ExecutionPolicy RemoteSigned` applies to that one PowerShell process: nothing changes on the machine. It is needed because Windows PowerShell defaults to Restricted on Windows 10 and 11, which runs no script at all. RemoteSigned still refuses an unsigned script that carries a download mark, so XrmRun removes the mark from its own cli folder when it loads. If PowerShell still refuses the script, a company policy set by Group Policy is in force: it wins over the command line. "Running scripts is disabled on this system" or "is not digitally signed" then means the user asks IT to allow the XrmRun cli folder (or to sign its scripts). If only the download mark is left, `Unblock-File "<XrmRun folder>\cli\xrmrun.ps1"` removes it. Keep the command as the snippet gives it, with no other policy: tell the user what PowerShell said.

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

Use `-AllScenarios` to run every scenario of a test in one call (with `-Quiet`, you read one line). Every scenario is checked first: a `CompileError` runs nothing. A `Failed` run lets the series go on; a `Blocked` or `Cancelled` one stops it. The exit code is the status that stopped it, else 1 if any run failed, else 0.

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
- Helper code shared by several scripts goes in an included file: a `.cs` file of helper code (static helper classes, small data types), pulled in by one `// @include <path>` line per file at the top of the script, before the first `using`. The path is relative to the scripts folder (XrmRun › Settings › General; the repo folder by default), such as `// @include helpers/OutboxFinders.cs`, and the file must sit inside it, outside `.xrmrun`, `.git`, `bin` and `obj`. An included file has no `IScript` class, no `[Step]` or `[Cleanup]`, no `@host` or `@param` const and no `@include` line of its own. XrmRun reads it fresh at each run, compiles it with the script, runs the code guard on it, and lists it in the result's `includes`. A broken rule is a `CompileError` `XR0004`.
- To run the same script with other `@param` values, declare **scenarios** on the class rather than copying the script: `[Scenario("Outlook", "Target=Outlook", "TimeoutSec=300")]`, a name then `Name=value` pairs, values without quotes. `run <path> -Scenario Outlook` runs one; `run <path> -AllScenarios` runs each in turn. XrmRun writes the values into the copy it runs, never into the file. A scenario sets `@param` consts only: a `@host` const (`DryRun`, `TargetEnv`...) in a scenario is a `CompileError` `XR0003`, as is a name the script has no `@param` const for; a value the const refuses (type, `min`/`max`, `options`) is `XR0001`. Each scenario keeps its own `State` on each alias (`state.<scenario>@<alias>.json`), so `-Step 2 -Scenario Outlook` reads what Outlook's step 1 saved on that alias.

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
| `State` | A dictionary saved to `state@<alias>.json` after each step and kept across runs on the same alias. Values come back as read from JSON: string, bool, null, int, long, double, decimal, DateTime, Guid, EntityReference, and lists (as `List<object>`) and dictionaries of these. |
| `Csv(path, rows)`, `Json(path, value)`, `SaveFile(path, bytes)`, `DownloadFileColumn(record, column, path)` | Write an output file at a path relative to the repo root, outside `.xrmrun` and `.git`. Listed in the result's `files`. |
| `Checkpoint(label)`, `CheckCancel()` | A place where a Cancel stops the run; `Checkpoint` also logs the label (the result's `lastCheckpoint`). |
| `PollUntil(probe, timeoutSec, intervalSec)` | Calls `probe` until it returns non-null; null once the timeout expires. Each attempt is logged. |
| `Expect(condition, message)` | Records a check and goes on: `✓ message` or `✗ message` in the log, and an entry in the result's `checks`. When the step ends, a failed check fails it (`1 of 3 checks failed: <first failed message>`) and the later steps don't run; the cleanup still runs. In `[Cleanup]`, a failed check fails the cleanup. |
| `Fail(reason)` | Ends the run `Failed` with that reason, at once. |
| `As(user, body)`, `TryAs(user, body)` | Run `body` as another user. `TryAs` returns `Denied`, `Privilege` and `Message` when Dataverse refuses for want of access. Both need RunAs allowed for bridge runs. |
| `RolesOf(user)` | The security roles given to the user directly, sorted. |
| `DeleteTracked()`, `RollbackUpdates()` | Delete what this run created, restore what it updated, in reverse order. |
| `Run` | `RunId`, `Env`, `Mode`, `Status` (inside `[Cleanup]`: the status so far), `CompletedSteps`, `LastCheckpoint`, `DryRun`. |

Habits that keep runs predictable:

- Name users by email in `RunAs`, `As`, `TryAs`, `RolesOf` and `type=user` consts. A GUID holds in one environment only.
- Call `ctx.Checkpoint` once per batch in long loops, so the user's Cancel stops the run between batches.
- Wait for flows and plugins with `ctx.PollUntil`.
- In a test, assert with `ctx.Expect`, so one run reports every check. Use `ctx.Fail` to stop when the next lines can't run, such as when the record they read never appeared.
- Give a test a `[Cleanup]` that calls `ctx.DeleteTracked()`. Records the script didn't create (a flow's child record) and side effects outside Dataverse (SharePoint, Outlook, emails) need their own cleanup code.
- Clear `State` keys an earlier run left before a step that sets them again, so a later cleanup touches only what this run made.
- In DryRun, later reads don't see simulated writes: logic that reads back what it just created behaves differently. Skip the read-back with `if (ctx.Run.DryRun) return;`.
- A Custom API is `new OrganizationRequest("<unique name>")`, its bound record in `["Target"]`. In DryRun it isn't sent and its response has no outputs. Records the API's plugin creates (an audit row) aren't tracked: `[Cleanup]` finds them by their lookup and `createdon`, and deletes them.
- `ExecuteMultiple`: each inner request counts as one write and each Create is tracked, so `DeleteTracked` undoes a batch.
- Under `As`/`TryAs`, `WhoAmI` still answers the connected user: prove who acted by an outcome (a denial, a record's `createdby`), not by `WhoAmI`.
- Elastic tables (`flowrun`) take only left outer joins ("Only Left outer join is supported in Link entities"): read the linked record's id first, then filter on it.
- The first run after XrmToolBox starts takes longer (tens of seconds): give it `-TimeoutSec 300` or more.
- Changing a const in the Params pane rewrites the file, `TargetEnv` included: check `TargetEnv` before a run.
- State is kept per alias: `-Step 2` reads what step 1 saved on the alias the bridge serves, never another environment's ids. Step 1 on `dev`, then `-Step 2` on `uat` starts step 2 empty: run step 1 there first. An old `state.json` (saved before this) is never read; the log names it.
- The run history of a tab lists the runs of its connection's alias only (run folders of every alias sit side by side on disk); the user ticks All environments to see the others, with their alias and tag. Read `run.json` `env` and `tag` before concluding where a run went.
- Windows PowerShell reads `log.txt` as ANSI: use `Get-Content -Encoding UTF8`.

Bridge runs pass the **code guard** (the script and each included file), which refuses reflection, `System.Net`, `System.ServiceModel` channels and clients, `System.Diagnostics.Process`, P/Invoke, building a Dataverse client (`ServiceClient`, `CrmServiceClient`...) and XML loaded from a string that may be a URL. Work through `ctx.Service`; file access is allowed.

To read a Dataverse error code, catch `FaultException<OrganizationServiceFault>` (`using System.ServiceModel;`) and read `fault.Detail.ErrorCode`; WCF exceptions, `FaultCode` and `FaultReason` pass the guard.

## Samples

In the XrmRun repo, each runs on the fake service in the tests:

- [MigrateAccounts.cs](../samples/scripts/MigrateAccounts.cs): two steps. Step 1 pages through active accounts, writes the plan to `out/migrate-accounts.csv` and keeps it in `State`; step 2 updates each account with a `Checkpoint` per batch. The DryRun-first pattern.
- [OutboxSharePointTest.cs](../samples/scripts/OutboxSharePointTest.cs): an end-to-end test. Creates a tracked record, waits with `PollUntil` for the record a flow creates, saves its response with `ctx.Json`, and its `[Cleanup]` deletes both (`DeleteTracked`) and logs the SharePoint folder to delete by hand. The query that finds the child is in [helpers/OutboxFinders.cs](../samples/scripts/helpers/OutboxFinders.cs), an included file.
- [CheckSalesRoles.cs](../samples/scripts/CheckSalesRoles.cs): read-only. `RolesOf` per user, then `TryAs` reads of three tables, a CSV matrix, and `Fail` naming users without the expected role. Under the default Bridge policy its step 2 ends `Blocked` (`RunAs is not allowed for bridge runs`): `TryAs` needs the user to allow RunAs for bridge runs in the Policy tab first. Validate passes, since `TryAs` is checked when it runs.
- [AccountNumberPluginTest.cs](../samples/scripts/AccountNumberPluginTest.cs): a plugin test with checks, scenarios and an included file. It creates an account in a region, reads back the number a plugin gave it and checks the number with `ctx.Expect`. Two scenarios run the same test for other regions; the number format is in [helpers/AccountNumbers.cs](../samples/scripts/helpers/AccountNumbers.cs). In DryRun only step 1's check runs, since the plugin fires on real writes only.

## Testing a flow or plugin

A test script writes what fires the flow or plugin, waits for what it does, checks the outcome, and cleans up. Start from [AccountNumberPluginTest.cs](../samples/scripts/AccountNumberPluginTest.cs), or from [OutboxSharePointTest.cs](../samples/scripts/OutboxSharePointTest.cs) for a flow.

- Assert with `ctx.Expect(condition, message)`. A failed check doesn't stop the step, so one run reports every check, each under `checks` with `ok`. Write the message as what should hold: `the number starts with EU-`. Use `ctx.Fail` only when the next lines can't run, such as when the record to check never appeared.
- Wait for a flow with `ctx.PollUntil`. A synchronous plugin has done its work once the request returns.
- Give the test a `[Cleanup]` that calls `ctx.DeleteTracked()`, plus code for the records the flow or plugin made.
- Declare the variants of a test (another region, a longer timeout) as scenarios on the class, not as copies of the script: `[Scenario("US", "Region=US")]`.
- Run them all with `xrmrun.ps1 run <path> -AllScenarios -Quiet` and read the one result line. Exit 0: every scenario passed. Exit 1: for each entry of `scenarios` whose `status` is `Failed`, read its `reason` (`1 of 2 checks failed: the number has 7 digits after AP-`), then open `<runFolder>\log.txt` for the ✓ and ✗ lines and what led to them. Fix, then run that scenario alone with `-Scenario <name> -Quiet`.
- In DryRun the writes are not sent, so the flow or plugin doesn't fire: a dry run shows that the script compiles, passes the limits and writes what it should. The test proper needs `DryRun = false` on Dev, and only once the user asked for real writes (step 6 of the loop).

## Reading the result

The CLI prints the log lines as they stream (none with `-Quiet`), then the result as its last line: `XRMRUN-RESULT ` followed by the run's `run.json` on one line. Read the exit code first.

| Exit | Status | What to do |
|---|---|---|
| 0 | `Success`, or `Valid` for a validate | Read the result. |
| 1 | `Failed` | Read `errors` (`message`, `step`, `type` `Fail`/`Exception`/`Dataverse`, `exception`) and the `checks` with `ok` false, fix, run again. A step that failed for its checks has one `Fail` error, `1 of 3 checks failed: ...`. A request the bridge refused (a bad argument) is `Failed` too, with `runFolder` null. |
| 2 | `CompileError` | Fix each `compileErrors` entry (`code`, `line`, `column`, `message`, and `file` when the error is in an included file). `XR0001` is a const line or a scenario's value, `XR0002` a step rule, `XR0003` a scenario rule, `XR0004` an `@include` rule. |
| 3 | `Blocked` | See [Blocked](#blocked). |
| 4 | `Cancelled` | The user cancelled, or an approval had no answer within 10 minutes. `reason` says which. Ask the user before running again. |
| 5 | `TimedOut` | `-TimeoutSec` expired: the CLI closed the connection, and that cancelled the run in XrmRun. This result is the CLI's own; `runFolder` (a full path here) holds the run's `run.json`, which says `Cancelled`. |
| 10 | none | No result. The CLI printed why: no `TargetEnv`, no live bridge for it, the bridge went away, or bad arguments (such as `-Scenario` with `-AllScenarios`). Run `xrmrun.ps1 status`, which lists each bridge as `live` or `stale`, and ask the user to turn on the bridge of the connection with that alias. |

Fields of the result:

- `status`, `reason` (why a `Blocked` or `Cancelled` run ended), `env` (alias), `connection`, `tag` (`Dev`, `UAT`, `Sandbox`, `Prod`, `Other`), `mode` (`Bridge`), `scenario` (null for the file's own values), `dryRun`, `runId`, `startedUtc`, `durationMs`.
- `steps`: `n`, `title`, `status` (`Success`, `Failed`, `Blocked`, `Cancelled`, `Skipped`...). `lastCheckpoint`. `cleanup`: null without a `[Cleanup]`, else its `mode` and `status`.
- `checks`: each `ctx.Expect` in the order made, `step`, `message`, `ok`. A check made in `[Cleanup]` has `step` null and `cleanup` true. Empty when the run made none.
- `writes`: `real` and `simulated` counts.
- `externalSends`: `count` and `list` of writes that act outside Dataverse (`message`, `kind` `email`/`fax`/`AI call`, `target`, `simulated`). In a dry run, they are what a real run would send.
- `blocked`: `layer`, `rule`, `category`, `request`, when `Blocked`.
- `errors`, `compileErrors`.
- `includes`: each included file, `path` (relative to the scripts folder) and `sha256` of the bytes compiled. The run folder keeps a copy under `included/<path>`.
- `files`: each output file once, `path` (relative to the repo root) and `separator`. Split a CSV on its `separator` (often `;`, the user's setting), never on a comma by habit; `separator` is null for a file that isn't a CSV.
- `runFolder`: relative to the repo root (a full path when the user set the run root outside it). It holds `log.txt` (the whole log), `writes.json` (every write, real or simulated, with its category and target), `tracked.json` (records created and old values saved), `params.json` (the const values used), `script.cs` (the exact source that ran, a scenario's values written in) and `run.json`. `state@<alias>.json` (`state.<scenario>@<alias>.json` for a scenario) sits one level up, in the script's folder, beside the run folders of every alias. A run of a scenario has a folder named `<runId>-<scenario>`, spaces dropped.

A validate's result has `status` (`Valid`, `CompileError`, `Blocked`, `Failed`), `constCount`, `stepCount`, `steps` (all `Pending`), `includes`, `scenarios` (their names), `blocked`, `errors`, `compileErrors`, and `runFolder` null.

An `-AllScenarios` result sums up the series, each run keeping its own run.json: `status` (the series'), and `scenarios`, one entry per run in order, `name`, `status`, `runId`, `runFolder`, `reason` (why it was `Blocked` or `Cancelled`, or what failed it). Open the `runFolder` of a run that isn't `Success` for its details. A series that ran nothing has `scenarios` empty and `compileErrors`, or `errors` (`This script has no scenarios.`).

```text
XRMRUN-RESULT {"v":1,...,"status":"Failed","scenarios":[{"name":"Outlook","status":"Failed","runId":"...","runFolder":".xrmrun/runs/OutboxSharePointTest/20261203-101512-0b3e-Outlook","reason":"1 of 3 checks failed: the child targets Outlook"},{"name":"Slow flow","status":"Success",...,"reason":null}],"errors":[],"compileErrors":[]}
```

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
