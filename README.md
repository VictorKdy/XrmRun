# XrmRun

C# scripts for Dataverse, runnable by your coding agent.

XrmRun is an [XrmToolBox](https://www.xrmtoolbox.com/) tool that compiles and runs C# scripts stored in a repo against the connected Dataverse environment. You run them by hand, or a coding agent (Claude Code, Copilot or another one in VS Code) runs them through a local named-pipe bridge, inside limits that only you can set.

> **Status: work in progress.** Built and tested against an in-memory fake Dataverse service and a test copy of XrmToolBox. It has not run against a real Dataverse environment yet, so keep it away from data you care about for now.

![XrmRun after a dry run of MigrateAccounts.cs: the Explorer, the script, its consts as controls in the Params tab, and the log](docs/images/xrmrun-main.png)

## What it does

- Scripts are plain `.cs` files in your repo: one class implementing `IScript`, `[Step]` methods, an optional `[Cleanup]`, and `const` settings that the side pane shows as controls. Changing a control rewrites the const in the file.
- `DryRun` is on unless the script turns it off. Reads are real; writes are logged and counted, not sent.
- Every run leaves a run folder with the exact source, the log, every write (real or simulated), the records it created and a `run.json` an agent can read.
- State is kept between steps and runs. `PollUntil` waits for flows and plugins, Cancel stops at safe points, `DeleteTracked` and `RollbackUpdates` undo what a run did in Dataverse.
- Your agent validates and runs scripts itself with `xrmrun.ps1`, reads the result and fixes the script.

For tests of flows and plugins, `ctx.Expect` records a check and goes on, so one run reports every check. `[Scenario]` attributes run the same test with other parameter values, one at a time or all in turn, without touching the file. A `// @include helpers/<file>.cs` line shares helper code between scripts. [samples/scripts/AccountNumberPluginTest.cs](samples/scripts/AccountNumberPluginTest.cs) uses all three.

## Pictures

All taken by the self-test from a test copy of XrmToolBox with the fake service, so every name and record is made up.

- [docs/images/xrmrun-main.png](docs/images/xrmrun-main.png) (above): `MigrateAccounts.cs` after its dry run, the Params tab, the bridge listening (hollow dot).
- [docs/images/xrmrun-agent-run.png](docs/images/xrmrun-agent-run.png): an agent's run of `OutboxSharePointTest.cs` in progress. The tab is locked, the Steps tab follows it, and the toolbar's dot takes the Dev colour with a link to the run.
- [docs/images/xrmrun-policy.png](docs/images/xrmrun-policy.png): the Policy tab of a Dev connection, with the category grid for manual and agent runs.

![An agent run in progress: lock bar, Steps tab, PollUntil attempts in the log, and "Agent running" on the toolbar](docs/images/xrmrun-agent-run.png)

## Install

XrmRun isn't in the XrmToolBox Tool Library yet. Once it is: XrmToolBox › Tool Library, search for XrmRun, Install. Until then, build the package from this repo and install it yourself.

You need Windows with [XrmToolBox](https://www.xrmtoolbox.com/) (started once, so it has made its folders), [git](https://git-scm.com/), the [.NET SDK](https://dotnet.microsoft.com/download) 8 or later and PowerShell 7 (`winget install Microsoft.PowerShell`). In a terminal:

```
git clone <this repo's URL> XrmRun
cd XrmRun
pwsh -File scripts\pack.ps1
pwsh -File scripts\install-local.ps1
```

`pack.ps1` builds XrmRun in Release and writes the package to `artifacts\`. Close XrmToolBox before `install-local.ps1`: it stops if XrmToolBox is running. It copies the package's files into `%APPDATA%\MscrmTools\XrmToolBox\Plugins` (`XrmRun.dll`, and the `XrmRun\` folder with the rest), first deleting the files an earlier XrmRun left there and `Plugins\manifest.json` (XrmToolBox rebuilds its tool list at the next start), and prints each file it copied. It touches nothing else: no connection, no setting, no other tool. For a portable XrmToolBox, or one started with `/overridepath:<folder>`, pass that folder: `pwsh -File scripts\install-local.ps1 -Root <folder>`.

Then start XrmToolBox and open XrmRun from the tool list. To update, pull the repo and run both scripts again.

To uninstall: the Tool Library removes only `Plugins\XrmRun.dll`, so delete the `Plugins\XrmRun\` folder by hand afterwards (the files left there do nothing on their own). XrmToolBox removes files by name only, so if another tool put a file with the same name as one of XrmRun's at the top of `Plugins`, the uninstall deletes that file. To remove an install made with `install-local.ps1` by hand, close XrmToolBox and delete `Plugins\XrmRun.dll` and the `Plugins\XrmRun\` folder.

## Quick start

1. Open XrmRun in XrmToolBox and connect to a Dev environment.
2. Settings › General: pick your repo folder.
3. Policy tab: give the connection an alias (`dev`) and confirm its environment tag.
4. Open a script, for example [samples/scripts/MigrateAccounts.cs](samples/scripts/MigrateAccounts.cs) copied into your repo folder. Its `TargetEnv` must be the alias. Run it: with `DryRun = true` nothing is written.
5. Read the log, the Steps tab and the run folder the first log line links to.

## Connect a scripts repo for your agent

Your scripts live in a git repo of your own (here `C:\src\contoso-scripts`), apart from this one. In XrmRun, with that repo's connection open:

1. Settings › General: set Repo folder to the scripts repo. XrmRun runs only scripts inside it, for you and for the agent. Scripts folder is the part of it the Explorer shows (the repo folder by default); pick a sub-folder such as `scripts` if the scripts live there.
2. Policy tab: give the connection an alias, such as `dev`, and click Confirm tag once the tag is right (Dev for a dev environment). Scripts name the alias in their `TargetEnv` const.
3. Policy tab: check that "Agent bridge on for this connection" is ticked (it is by default on a confirmed Dev connection). The toolbar then shows `Bridge on · \\.\pipe\xrmrun-dev`. The bridge serves only while XrmToolBox is open with XrmRun on that connection.
4. Settings › General › Copy agent snippet, and paste it into the scripts repo's `CLAUDE.md` or `AGENTS.md`. It holds the installed paths of the agent CLI (`xrmrun.ps1`), the agent guide (`AGENT.md`) and the agent skill (`SKILL.md`), and the commands your agent runs. Copy it again after you move XrmToolBox.
5. So the agent can compile scripts before it asks XrmRun: copy `XrmRun.Scripts.csproj.template` from the folder the snippet names (`...\Plugins\XrmRun\cli\`) into the scripts folder as `XrmRun.Scripts.csproj`, then run the build line the snippet gives there once, `dotnet build XrmRun.Scripts.csproj -p:XrmRunFolder="<the folder>"`, to see it pass.
6. Give the agent the `xrmrun` skill: the loop it follows and its safety rules (DryRun first, a Dev alias you named, stop and report when a run is `Blocked`), and, in its `references\` folder, how to write Dataverse tests and bug repros (plugins, flows, Custom APIs, security roles, user access). XrmRun installs it beside the CLI, in the same version, and the snippet gives its path (`...\Plugins\XrmRun\cli\skills\xrmrun\SKILL.md`). For Claude Code, copy the whole `xrmrun` folder, `references\` included, into the scripts repo as `.claude\skills\xrmrun\`: `Copy-Item -Recurse "<the folder>\cli\skills\xrmrun" C:\src\contoso-scripts\.claude\skills\`, with the folder the snippet names. Copy it again after you update XrmRun. For an agent without skills, add a line to its `AGENTS.md` telling it to read that `SKILL.md` before working on a script; it links to its reference files.
7. Add these lines to the scripts repo's `.gitignore`:

   ```
   .xrmrun/
   bin/
   obj/
   ```

   XrmRun writes each run to `.xrmrun\runs\<script>\<run id>\` (the source that ran, its log, every write with its target, the records it created, `run.json`), and each script's state files (`state@<alias>.json`, one per connection alias) beside them. Those files hold real record values from your environment. `bin\` and `obj\` are the local build's output. A script's own output files (`ctx.Csv`, `ctx.Json`) go where the script says, so ignore those folders too if they hold real data.

Then ask your agent for a script, for example "count the active accounts in dev". It reads the agent guide, writes the script with `DryRun = true`, validates it, runs it, and reports what the run read and would have written. A real run happens only when you ask for one, inside the limits of the Policy tab.

## Two layers of limits

- **Layer A** belongs to the connection and changes only in XrmRun's UI: an environment tag (Dev, UAT, Sandbox, Prod, Other), a grid that gives each request category (Read, Data write, Metadata write, Solution, Custom API, Unknown) a value for manual runs and one for agent runs (Deny, DryRun only, Approval, Allow), and switches for impersonation, plugin and flow bypass, and the bridge itself. Prod gets a red banner and asks you to type the environment name before a real write.
- **Layer B** is the script's `@host` consts: `DryRun`, `TargetEnv`, `RunAs`, `BypassPlugins`, `BypassFlows`, `Cleanup`, `TrackChanges`. They choose options within Layer A. A value outside it ends the run `Blocked` with the rule and where to change it; XrmRun never lowers it quietly.

Agent runs also pass a code guard that refuses reflection, networking, processes, P/Invoke and other Dataverse clients.

## Known limits

- Scripts are full-trust code. They run inside XrmToolBox with your Windows rights. Layer A and the code guard stop mistakes and shortcuts, not a hostile script or agent; the guard doesn't cover files or the registry. The hard boundary is the Dataverse user XrmToolBox connects with, so connect to Prod with a read-only user.
- DryRun can diverge from a real run: later reads don't see simulated writes.
- Rollback is not transactional. Flows that ran, SharePoint folders and emails sent need the script's own cleanup code.
- Cancel can't recall a request already sent. Force stop can leave work half done.
- Impersonation needs `prvActOnBehalfOfAnotherUser`, can't act as a disabled user, and plugins still see the real user.
- The publish lock covers the XrmRun tabs of one XrmToolBox only.
- The Prod confirmation is only as good as your reading of the script.

The full list is in [XrmRun-spec.md](XrmRun-spec.md) §12.

## Reporting a problem

Open an issue on GitHub with the steps that show it. If XrmRun feels slow, tick **Settings › General › Debug traces**, do what felt slow again, then click **Copy traces** and paste the result into the issue. A trace holds times and XrmRun's own action names only: no script text, data, connection names or user names. Dropdowns that open slowly come from Windows' own slide animation, not from XrmRun: turn off **Animate controls and elements inside windows** in Windows' performance options to stop it.

## The agent bridge

Each connection with its bridge on serves a named pipe, `\\.\pipe\xrmrun-<alias>`, open to your Windows user only, with no network port. The agent CLI ships with the tool (`Plugins\XrmRun\cli\xrmrun.ps1`) and runs in Windows PowerShell 5.1 and PowerShell 7:

```
xrmrun.ps1 validate <path> [-Quiet]
xrmrun.ps1 run <path> [-All | -Step N] [-Scenario <name> | -AllScenarios] [-TimeoutSec 1800] [-Quiet]
xrmrun.ps1 status
```

It picks the bridge from the script's `TargetEnv`, prints the log as it streams, then the result on a last line starting `XRMRUN-RESULT`. With `-Quiet` it prints only the waiting lines and the result, so an agent reads fewer lines; the whole log stays in the run folder's `log.txt`. It exits with a code per status (0 Success, 1 Failed, 2 CompileError, 3 Blocked, 4 Cancelled, 5 TimedOut, 10 no result). Beside it, `XrmRun.Scripts.csproj.template` lets the agent compile the scripts with `dotnet build` before it asks XrmRun, `AGENT.md` is the agent guide for the installed version, and `skills\xrmrun\SKILL.md` the agent skill. A request in a category set to Approval waits for your answer in XrmRun.

The agent snippet runs the CLI with `powershell -NoProfile -ExecutionPolicy RemoteSigned -File`. The policy applies to that one PowerShell process and changes nothing on the machine; it is needed because Windows PowerShell defaults to Restricted on Windows 10 and 11, and agents in auto mode accept it, where they refuse a looser one. RemoteSigned still refuses an unsigned script with a download mark, so XrmRun removes the mark from its own `cli` folder when it loads. If PowerShell still says "running scripts is disabled on this system" or "not digitally signed", a policy set by your company (Group Policy) wins over the command line: ask IT to allow the XrmRun `cli` folder. If only the download mark is left, `Unblock-File` on the file removes it.

## Building from source

Requirements: Windows, the .NET SDK 8 or later (it builds the .NET Framework 4.8 tool), and XrmToolBox. `global.json` writes that floor down and lets any newer SDK build. The C# version is fixed in `Directory.Build.props` (C# 12, the newest SDK 8 knows), so a newer SDK compiles the code the same way.

```
dotnet build XrmRun.sln -c Debug
dotnet test tests\XrmRun.Core.Tests
dotnet test tests\XrmRun.Host.Tests
```

The tests wait on signals, not delays. On a slow or busy PC, set `XRMRUN_TEST_TIME_SCALE` (for example `3`) to stretch the few durations they check.

`pwsh -File scripts\pack.ps1` builds Release and writes the XrmToolBox package to `artifacts\`. The CI workflow (`.github/workflows/ci.yml`) builds, tests and packs on every push.

To debug, use a test copy of XrmToolBox and never your own: `pwsh -File scripts\setup-xtb.ps1` creates it in the git-ignored `.xtb\` folder.

On each machine and in each copy of the repo (a clone, a worktree), copy `Directory.Build.targets.example` to the git-ignored `Directory.Build.targets` before the first Debug build. Without it the Debug build deploys nothing to the test copy. Copy it again whenever the example changes: an older copy, for example one made before the agent CLI shipped with the tool, leaves `Plugins\XrmRun\cli\` (`xrmrun.ps1` and the csproj template) missing from the test copy.

[CODING_STANDARDS.md](CODING_STANDARDS.md) has the build, deploy and debug details and the self-test loop. The design is in [XrmRun-spec.md](XrmRun-spec.md), the decisions in [docs/adr/](docs/adr/).

## Licence

[MIT](LICENSE).
