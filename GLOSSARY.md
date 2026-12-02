# XrmRun

An XrmToolBox tool that compiles and runs C# scripts from a repo against a Dataverse environment, by hand or through an agent bridge, within limits only the user sets.

## Scripts

**Script**:
One `.cs` file holding one public class that implements `IScript`.
_Avoid_: macro, snippet, job

**ScriptName**:
The `ScriptName` host const if the script sets one, else the script's file name without `.cs` (`Untitled` for a buffer never saved), with path characters and `..` stripped. Names the script's folder under the run root.

**Repo root**:
The folder of the repo that holds the scripts, an XrmRun setting (shown as "Repo folder" in the Settings window). Run folders and relative paths resolve against it, never against XrmToolBox's working folder.

**Scripts root**:
The folder the Explorer shows, inside the repo root and saved relative to it (shown as "Scripts folder" in the Settings window); the repo root itself by default.

**Explorer**:
The left pane of the tool window, shared by every tab: the tool's connections (a click moves the shown tab to one), the tree of the scripts root with its search by file name (a click opens a script or shows its tab), kept in step with the disk by a file watcher, and the run history of the shown tab's script. It hides the folders `.git`, `.xrmrun`, `bin` and `obj`.
_Avoid_: file tree, sidebar

**Host const**:
A `const` tagged `// @host` that XrmRun itself reads and enforces (DryRun, RunAs, TargetEnv, Cleanup…). It is Layer B.
_Avoid_: setting, option

**Param const**:
A `const` tagged `// @param`, used only by the script's own logic and shown in the side pane.
_Avoid_: argument, variable

**Step**:
A script method marked `[Step(n, "title")]`; steps run in ascending order.

**Cleanup**:
The one script method marked `[Cleanup]`, run after the steps according to the `Cleanup` host const.
_Avoid_: teardown, finally

**State**:
The `ctx.State` dictionary, saved between steps and runs to the state file of the run's alias: `state@<alias>.json`, `state.<scenario>@<alias>.json` for a run of a scenario. A run never reads another alias's state, nor a `state.json` saved before state was kept per alias.

**Template**:
The text the toolbar's New fills a new script with: the standard host consts (ScriptName = the file name, TargetEnv = the Settings window's TargetEnv of a new script, DryRun true), one `[Step]` and an empty `[Cleanup]`, in a class named after the file. Not the **scripts csproj template** of the agent snippet.
_Avoid_: starter script, boilerplate

## Runs

**Run**:
One execution of a script's steps (all, or one) against one connection.

**Manual run**:
A run the user starts in XrmRun.

**Bridge run**:
A run requested through the bridge, normally by the agent.

**Run folder**:
The folder holding everything one run produced (`script.cs`, `included/`, `params.json`, `log.txt`, `writes.json`, `tracked.json`, `run.json`): `<run root>/<ScriptName>/<runId>/`, or `<runId>-<scenario>/` for a run of a scenario, the run root being `<repo root>/.xrmrun/runs` by default.

**Run root**:
The folder that holds every script's run folders: `<repo root>/.xrmrun/runs` by default. A Layer A setting (spec §9): the policy stores it (empty means the default); a relative one stays inside the repo, a full path may be anywhere the user chose. It also holds each script's state files.

**Run id**:
`yyyyMMdd-HHmmss-xxxx`: the run's start time in UTC and four random hex digits. Names the run folder.

**Run history**:
The runs of the shown tab's script, listed in the Explorer under the tree: its run folders under the run root of the tab's connection, newest first, each with its status, run id, alias, mode, DryRun, duration and checks (`2/3`) from its `run.json`, and its scenario once a listed run took one. It lists the runs of the tab's alias (and those whose alias isn't known yet); the **All environments** box, kept per tab, lists the other aliases' runs too, each with its alias and tag. A run folder without `run.json` shows as `Unfinished`, one whose `run.json` can't be read as `Unreadable`. A click shows that **past run**'s log in the tab's log pane, under a grey band that names it (and says when it ran on another environment).
_Avoid_: run list, log history

**Run status**:
The outcome of a run: `Success`, `Failed`, `CompileError`, `Blocked`, `Cancelled`, `TimedOut`. `Valid` is the outcome of a validate.
_Avoid_: result code

**Step status**:
How far one step of a run got: `Pending` (not started), `Running`, `Success`, `Failed`, `Blocked`, `Cancelled` (stopped by Cancel or Force stop while it ran), `Skipped` (not run: an earlier step ended the run, or the run targeted another step). Listed in `run.json` `steps`.

**Cancel**:
The user's request to stop a run in progress. The run stops at its next safe point and ends `Cancelled`.
_Avoid_: abort, kill

**Safe point**:
A place where a cancelled run stops: before each Dataverse request, between steps, at `ctx.Checkpoint` and `ctx.CheckCancel`, and inside a `ctx.PollUntil` wait. A Cancel that comes after the last safe point of the last step is too late: the run ends as it would have, and the log says so.

**Poll**:
A wait for something Dataverse does on its own (a flow, a plugin): `ctx.PollUntil(probe, timeoutSec, intervalSec)` calls the probe until it returns something, the timeout expires (it returns null) or Cancel is asked. Each attempt is logged.
_Avoid_: retry, spin

**Checkpoint**:
A label the script logs with `ctx.Checkpoint(label)` to say how far it got; the last one is `ctx.Run.LastCheckpoint` and `run.json` `lastCheckpoint`.

**Check**:
One `ctx.Expect(condition, message)` in a step or the cleanup, recorded as `✓ message` (the condition held) or `✗ message`. The step goes on; when it ends, a failed check fails it. Listed in the Steps tab (`2/3 checks`) and in `run.json` `checks`.
_Avoid_: assertion

**Included file** (or **helper file**):
A `.cs` file of helper code (static helpers, small data types) that a script pulls in with a `// @include <path>` line at its top, the path relative to the scripts root. It has no `IScript` class, steps, cleanup, scenarios, `@host`/`@param` consts or `@include` lines of its own. Compiled with the script, checked by the code guard, copied to `included/<path>` in the run folder and listed in `run.json` `includes` with its sha256.
_Avoid_: shared file, library, import

**Scenario**:
A named set of `@param` values declared on the script class with `[Scenario("Outlook", "Target=Outlook", "TimeoutSec=300")]` and chosen per run (`-Scenario Outlook`, or `-AllScenarios` for a series). Its values go into the copy that runs, never into the file; it never sets a `@host` const. Each scenario has its own state file and run folder name. `(file values)` is the file's own values.
_Avoid_: profile, variant, preset, test case

**Series** (of scenarios):
One run per scenario of a script, one after another (`-AllScenarios`). `Failed` goes on; `Blocked`, `Cancelled` or `CompileError` stops it. It ends with one summary result whose status is the one that stopped it, else `Failed` if any run failed, else `Success`.

**Force stop**:
The last resort, offered 10 s after Cancel if the run hasn't stopped: XrmRun aborts the script's thread, warns that the script may have stopped in the middle of a write, and the run ends `Cancelled`.

**Surviving script**:
A script thread a Force stop could not end (it was in a finally block or outside .NET). Every request it tries from then on is refused, and the run's cleanup still runs beside it on a service wrapper of its own. The tab unlocks anyway; the **surviving-script bar** says a stopped script is still running in the background until the thread ends.

**Script tab**:
One script open in XrmRun, with its own editor buffer, dirty marker (`● ` before its name; `▶ ` while it runs), connection, side pane, lock, log and run. A file is open in one tab per connection: opening it again shows that tab. Several tabs may run at once, one run each. A bridge run goes to the tab showing its file on the bridge's connection, else to a new tab. The **starter tab** is the unsaved `Untitled` script XrmRun shows when no file is open; untouched, it gives its place to the next file opened.
_Avoid_: document, editor tab

**Save all**:
The first button of the **unsaved-tabs question**, asked once, listing them, when the XrmRun tool closes while script tabs hold unsaved edits: Save all saves each of them (an `Untitled` one asks where, as Save As does), Discard drops the edits. Cancel, which keeps the tool open, is offered only when XrmToolBox lets the tool cancel its close: XrmRun's own XrmToolBox tab closed, not XrmToolBox closing or closing all its tools.
_Avoid_: save everything, save changes

**Run lock**:
While a run is in progress its tab is locked: read-only editor, Params and Policy tabs disabled; Cancel stays available. The **lock bar** above the editor says why.

**Publish lock**:
The queue inside XrmRun that sends the real Solution requests (import, export, publish) of every run on one environment one at a time, in the order they asked, across tabs and across manual and bridge runs (spec 6.4). Keyed by the environment (organization unique name, else web address), never by the alias. A request that waits logs `Waiting for publish lock: ...`.

**Run error**:
What ended a `Failed` run, listed in `run.json` `errors`: a message, the step (if any) and a type: `Fail` (ended with a reason, by `ctx.Fail` or by XrmRun), `Exception` (an exception ended it) or `Dataverse` (Dataverse refused a request).
_Avoid_: failure reason

**DryRun**:
A run mode where reads are real and writes are simulated, not sent.
_Avoid_: simulation, test mode

**Write**:
Any request a run makes that is not in the Read category. A **real write** is sent to Dataverse; a **simulated write** is one DryRun kept from being sent. Both are listed in `writes.json` and counted in `run.json` `writes`.
_Avoid_: change, mutation

**Batch**:
An `ExecuteMultiple` or `ExecuteTransaction` request. It is classified, simulated and counted by its inner requests.
_Avoid_: bulk request

**Tracked change**:
A create or an update snapshot recorded in `tracked.json`, so it can be deleted or rolled back.

**Output file**:
A file a script writes with `ctx.Csv`, `ctx.Json`, `ctx.SaveFile` or `ctx.DownloadFileColumn`, at a path under the repo root (never inside `.xrmrun` or `.git`). Listed in `run.json` `files`, a CSV with its separator.
_Avoid_: export, artifact

**Record link**:
The URL of a record's form in the connection's environment (`ctx.Link`); `ctx.Log` writes one after each EntityReference, and the log pane makes it clickable.

## Safety

**Layer A**:
The per-connection policy, set only in the XrmRun UI, that caps what any run can do.
_Avoid_: connection settings, permissions

**Layer B**:
The host consts of a script, which choose the run's options within Layer A.

**Category**:
The class a Dataverse request falls in: Read, DataWrite, MetadataWrite, Solution, CustomAPI, Unknown.

**External send**:
A write whose message acts outside Dataverse: an email or a fax sent (SendEmail, SendBulkMail…), an AI call made (Predict). Its kind sits next to the message's category in the classification. The run log ends with one highlighted line per kind ("⚠ would send 3 emails" in DryRun, "⚠ sent 3 emails" for real), a real one is also flagged in the status line, and `run.json` lists them in `externalSends`.

**Message override**:
The category the user gives one message in the Settings window's SDK messages list, in place of its default classification: an SDK message reclassified, or a name the tool doesn't list (typed in, or found in the environment's `sdkmessage` table) classified. Global to the user, for every connection, outside the repo. A Custom API of the connection keeps CustomAPI (its overrides are Custom API overrides). A change that loosens a message (Unknown → Read) asks first.
_Avoid_: custom classification, message mapping

**Category grid**:
Layer A's table giving each category a Manual and a Bridge value: Deny, DryRun only, Approval, Allow. DryRun only is not offered for Read, Approval only in the Bridge column.

**Custom API**:
A message defined in the connection's `customapi` table, sent by its `uniquename`. A name the SDK table doesn't list but the Custom API cache holds is classified CustomAPI. A **Microsoft API** is a managed one named without a customization prefix or with a prefix starting with `ms` or `adx`; the APIs tab hides them until asked.

**Custom API cache**:
The connection's Custom APIs as XrmRun last read them from its `customapi` table, kept in memory for the session: read the first time the APIs tab is shown or a run needs it, read again with Refresh.

**Custom API override**:
A Layer A value for one Custom API and one kind of run (Manual, Bridge): Inherit (the grid's Custom API cell applies), Allow or Deny. Set in the APIs tab.

**Layer A switches**:
The other per-connection permissions of Layer A (spec §7.5), each set for Manual and Bridge runs separately: RunAs allowed (with an optional list of allowed users) and bypass flags allowed. Unrestricted code via bridge is one switch, for bridge runs only. The **Bridge switches** are the ones that let bridge runs do more: RunAs and bypass flags for bridge runs, unrestricted code, and bridge on (the connection's bridge accepts requests); turning one on for a Prod connection warns that it is at your own risk.

**Allowed users**:
The optional list, per kind of run, of the users RunAs, `ctx.As` and `ctx.TryAs` may name (emails or systemuser ids), under the RunAs switch in the Policy tab. Empty means any user. Matched on the text: the same email ignoring case, the same GUID.

**Impersonation**:
Sending a run's requests as another Dataverse user (CallerId): the RunAs host const for the whole run, `ctx.As` and `ctx.TryAs` for a block of code. Set only on the run's own service instance, and put back to the connected user when the run ends.

**Prod confirmation**:
The dialog a manual run with `DryRun` false on a Prod connection opens before its first step: it names the connection, URL and script, says which write categories Layer A lets the run really write (and counts the Manual Custom API overrides), and asks for the environment name (the first part of the URL's host, such as `contoso`) to be typed. Cancel ends the run `Cancelled` ("Prod confirmation refused") with nothing sent.

**Preset**:
A ready-made Bridge column of the category grid: ReadOnly, Data (Read, DataWrite, CustomAPI), Metadata (Read, MetadataWrite, Solution), Full (every category but Unknown).

**Environment tag**:
The kind of environment a connection points to, set by the user: Dev, UAT, Sandbox, Prod, Other. It picks Layer A's defaults (spec §7.4) and, on Prod, the defaults of the Cleanup and TrackChanges host consts.
_Avoid_: environment type

**Tag guess**:
The environment tag XrmRun suggests for a connection until the user confirms one: from a word in its URL's host name or its XrmToolBox highlighting text (`dev`, `uat`, `test`, `staging`, `sandbox`, `prod`, `live`...), the strictest when they disagree, and Other when there is none. The user confirms it (or picks another tag) in the Policy tab.

**Code guard**:
The check that refuses a bridge run whose script uses reflection, networking, processes, P/Invoke or its own Dataverse client.
_Avoid_: sandbox

**Approval**:
The Bridge-column grid value that makes a bridge run pause just before its first real request of the category and ask the user in XrmRun's dialog. Approve lets the category's requests go for the rest of the run; Refuse ends it Blocked (layer `Approval`); no answer within 10 minutes ends it Cancelled ("Approval timed out"). A write DryRun simulates is never asked.
_Avoid_: confirmation (that is the Prod confirmation of manual runs)

**Blocked**:
The run status when Layer A, the TargetEnv check, the code guard or a refused approval stopped the run. `run.json` `blocked` names that layer (`A`, `TargetEnv`, `Guard`, `Approval`) and the rule; `run.json` `reason` gives the rule and request in one line, as it does for a Cancelled run ("Prod confirmation refused", "Cancelled by the user").

## Connections and the bridge

**Alias**:
A short name for a connection (`dev`, `stage`, `prod`), used by `TargetEnv` and the bridge.
_Avoid_: environment name, connection name

**Bridge**:
The named-pipe server inside XrmRun, one per connection alias, that accepts requests from `xrmrun.ps1`. It serves while its connection is open in an XrmRun tab with the bridge switch on and a confirmed tag; one alias has one bridge at most, across XrmToolBox instances. The toolbar shows its state and pipe name.
_Avoid_: server, API

**Bridge state**:
What the toolbar shows of the shown tab's bridge, a dot before a text: **Bridge off** (solid grey dot, `Bridge off` or `Bridge off · <why>`), **Listening** (hollow light-grey circle, `Bridge on · <pipe>`: the pipe is open and no bridge run is in progress on the connection), **Agent running** (a dot in the tag colour, `Agent running · <file>` or `<n> agent runs`, a link to the bridge run's tab, or a menu of them; ` · bridge off` added when the bridge was turned off during the run, which goes on), **Agent run stopped** (an amber ⚠, `Agent run stopped · <file>`: an agent run on the connection stopped midway, Cancelled or TimedOut; shown until the user clicks it or the next agent run on the connection starts). A validate never shows as Agent running.

**Discovery file**:
`%LOCALAPPDATA%\XrmRun\bridges\<alias>.json`, written when a bridge starts and deleted when it stops: its alias, pipe, connection name, URL, tag, XrmToolBox process id and start time, no secrets. `xrmrun.ps1 status` lists them; one whose process or pipe is gone is **stale**.

**Private folder**:
`Plugins\XrmRun\`, where the tool keeps everything but `XrmRun.dll` (ADR-0001): its DLLs, and the agent CLI, the scripts csproj template and the agent guide under `cli\`. Code finds it from the folder `XrmRun.Abstractions.dll` was loaded from.
_Avoid_: install folder, plugin folder

**Agent CLI**:
`xrmrun.ps1`, the pipe client an agent (or a person) runs to validate or run a script through a bridge, or list the bridges. Shipped with the tool in `Plugins\XrmRun\cli\`.
_Avoid_: client script, wrapper

**Download mark**:
The `Zone.Identifier` stream Windows adds to a file that came from the internet. Under the RemoteSigned policy PowerShell refuses a marked script, so XrmRun removes the mark from the files of its `cli\` folder once per XrmToolBox session; the agent snippet's command sets RemoteSigned for its own process only.
_Avoid_: block, MOTW

**Agent guide**:
`docs/AGENT.md`, what a coding agent reads before writing and running scripts (spec §17). Shipped with the tool beside the agent CLI, as `Plugins\XrmRun\cli\AGENT.md`, so the copy an agent reads matches the installed version.

**Agent snippet**:
The lines the Settings window's Copy agent snippet puts on the clipboard, for a repo's `CLAUDE.md` or `AGENTS.md`: the installed path of the **agent guide**, the agent CLI's commands with its installed path, the result line and exit codes, and how to compile the scripts with `dotnet build` through the **scripts csproj template** (`XrmRun.Scripts.csproj.template`, beside the CLI). Not a script.

**Agent skill**:
The `xrmrun` skill of this repo (`skills/xrmrun/SKILL.md`), installed with the tool as `Plugins\XrmRun\cli\skills\xrmrun\SKILL.md`, which a user copies into a scripts repo (`.claude/skills/xrmrun/` for Claude Code): the loop an agent follows with a script (find the CLI, check the bridge, compile, validate, dry run, report, real run on request) and its safety rules, with reference files in `references/` (installed beside it) for writing Dataverse tests and bug repros. It quotes the agent snippet's commands and points to the agent guide for the contract.
_Avoid_: plugin, prompt

**Side pane**:
The right-hand panel of the tool window, with the tabs Params, Steps, Policy and APIs. The **Params tab** shows one control per host const and param const of the editor's script; a change there rewrites only that const's literal in the editor, and in the file at once when the editor has no unsaved edits. The **Policy tab** and the **APIs tab** are the only places Layer A changes. The Policy tab holds the connection's alias, tag, category grid, presets, switches, run root and bridge switch, each saved at once. The APIs tab lists the connection's Custom APIs and holds their overrides.

**Fold**:
To hide the Explorer, the log or the side pane down to its splitter strip, to give the editor room: by the chevron on the splitter, Enter on it, or by dragging the splitter past half the pane's minimum. Unfolding brings back the size the pane had. Sizes and fold states are the same in every tab and kept with the settings.
_Avoid_: collapse (the Explorer's tree folders collapse), minimize, hide

**Settings window**:
The window the toolbar's Settings button opens, holding the user's XrmRun settings, global to the user and saved outside the repo at each change: **General** (repo folder, scripts folder, CSV separator, editor font size and tab width, the `TargetEnv` a new script starts with, debug traces; also, install-wide, the paths of the installed agent CLI and `XrmRun.Abstractions.dll` and the agent snippet) and **SDK messages** (the default classification with the message overrides). Scripts and agents can't change it. Locked during a run.
_Avoid_: options, preferences

**Debug traces**:
An opt-in record of where XrmRun's window spends its time, one file per session: each XrmRun UI handler of 30 ms or more, each stall of the UI thread of 100 ms or more (in which handler, or outside XrmRun), and the first use of the heavy parts, under a header naming the versions, the build, the screen scaling and the tabs open. Times and XrmRun's own action names only. Settings › General turns them on; **Copy traces** copies the session's trace for a bug report.
_Avoid_: logs (the run log is something else), telemetry (nothing is sent anywhere)

**Connection bar**:
The band above the editor naming the tab's connection, its tag and URL, coloured after the tag runs follow (Dev blue, UAT violet, Sandbox teal, Prod red, Other grey; an unconfirmed guess counts as Other, or as Prod when Prod is the guess). Its dropdown moves the tab to another connection, or adds one. A Prod connection also gets the red **Prod banner** under it.

**Additional connection**:
A connection added to the XrmRun tool through the connection bar's Add a connection (XrmToolBox's multi-connection support), beside XrmToolBox's main connection. It lasts while the tool is open; its Layer A is saved under its own connection id like the main one's.
_Avoid_: secondary connection, extra connection

**TargetEnv mismatch bar**:
The bar over the editor's top edge, under the lock bar, shown while the script's `TargetEnv` names another alias than its tab's connection; its button writes the connection's alias into the const.

**User picker**:
The dialog behind a `type=user` const in the Params tab: it searches the connection's enabled systemusers by name, email or business unit, and writes the picked user's email (domainname) into the const. A GUID already in the const is only valid in its environment; XrmRun shows a warning and never rewrites it on its own.

**Own service**:
The service instance a run opens for itself on a real connection (spec §6.4), never the one XrmToolBox shares: a Clone of the connection's service, else a new client from a copy of the connection. Impersonation is set only on it; the run disposes it when it ends. The log names the way that worked and how long it took to open (`Own service: Clone of the connection, opened in 2.1 s`).
_Avoid_: cloned service, private client

**Service wrapper**:
The per-run `IOrganizationService` that applies Layer A checks, DryRun, bypass parameters, CallerId and tracking before calling Dataverse.
_Avoid_: proxy

## Delivery

**Spike**:
The throwaway plugin that proves the five risky points of spec §14 before any real work.
