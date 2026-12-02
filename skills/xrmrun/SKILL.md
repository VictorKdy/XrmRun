---
name: xrmrun
description: XrmRun scripts, C# files run against Dataverse in XrmToolBox through the xrmrun.ps1 bridge CLI. Use when writing or changing an XrmRun script, validating or running one, or reading a run's XRMRUN-RESULT, run.json or run folder.
---

# XrmRun scripts

An XrmRun script is one `.cs` file in this repo. XrmRun, a tool inside XrmToolBox, compiles it and runs it on the connection its `TargetEnv` const names. You reach XrmRun through its CLI, `xrmrun.ps1`. The user sets in XrmRun what any run may do; the script's `@host` consts choose inside those limits.

The contract lives in the agent guide XrmRun installs beside the CLI, `cli\AGENT.md`: script shape, consts, `Ctx`, every result field and exit code, what `Blocked` means. It matches the installed version, so it is the one source. This skill gives the loop and the safety rules.

## Safety rules

- `TargetEnv` is one Dev alias the user named. Use another alias only for a run the user asked for, in this conversation.
- A script starts with `const bool DryRun = true;`. A real run happens only when the user asked for real writes, after a dry run showed them.
- On `Blocked`, report the `Rule:` and `Unblock:` lines and wait for the user's decision. The limit stays where the user put it: your levers are `ctx.Service` and the `@host` consts, nothing else.
- Real data stays out of the repo. Record values, user emails and org URLs live in the run folders (`.xrmrun/`, git-ignored) and in your report; scripts and commits carry made-up values such as `rep@contoso.example`.

## The loop

Each step ends on its **done** line. `xrmrun.ps1` below stands for the full command the snippet gives, `powershell -NoProfile -ExecutionPolicy Bypass -File "<XrmRun folder>\cli\xrmrun.ps1"`.

1. **Find the CLI.** The repo's `CLAUDE.md` or `AGENTS.md` holds the XrmRun agent snippet, under the heading `## XrmRun scripts`: the full paths of `xrmrun.ps1` and `AGENT.md` on this PC, and the build line. No snippet: ask the user to paste it (XrmRun › Settings › General › Copy agent snippet), and wait. Done when you have the CLI path and have read `AGENT.md` once in this session.
2. **Check the bridge.** `xrmrun.ps1 status` lists each bridge with its alias, tag and `live` or `stale`. Done when the alias the user named shows `live` with tag `Dev`, or the tag of the environment the user asked for. Otherwise ask the user to open that connection in XrmRun, confirm its tag and turn its bridge on (Policy tab).
3. **Write the script** to the contract in `AGENT.md`, with `DryRun = true` and `TargetEnv` set to that alias, inside the folder XrmRun has as its repo folder. Done when the file is saved.
4. **Compile locally**, when the scripts folder has `XrmRun.Scripts.csproj`: `dotnet build XrmRun.Scripts.csproj -p:XrmRunFolder="<XrmRun folder>"`, the snippet's build line. Done at zero errors.
5. **Validate**: `xrmrun.ps1 validate <path> -Quiet`. `-Quiet` prints only the `(waiting: ...)` lines, the CLI's own `xrmrun:` messages and the result; use it for every validate and run. Done at exit 0 (`Valid`). At exit 2 (`CompileError`), fix each `compileErrors` entry at its `line` and `column` and validate again. At exit 3 (`Blocked`), the result's `blocked.rule` gives the rule; validate again without `-Quiet` for the `Unblock:` line, which only the log has, then follow the safety rule. At exit 10 (no result), the CLI printed why; act on it or ask the user.
6. **Dry run**: `xrmrun.ps1 run <path> -Quiet`. Read the exit code, then the last line, `XRMRUN-RESULT {...}`, which is the run's `run.json`. Done at exit 0 (`Success`) with `writes.simulated` and `files` showing what the task expects. The whole log is in `runFolder\log.txt`: open it when the exit isn't 0, or when the counts need checking against the log. At exit 1 (`Failed`), read `errors` and the log, fix, run again; a `Failed` result with `runFolder` null is a request the bridge refused, and its message says why, such as a script outside XrmRun's repo folder. At exit 3 (`Blocked`), `blocked.rule` and the log's `Unblock:` line go to the user. For a closer look, `runFolder` also holds `writes.json` (every write and its target) and the exact `script.cs` that ran. At exit 4 (`Cancelled`), ask the user before running again. Any other exit: `AGENT.md` › Reading the result.
7. **Report** to the user: the status, `writes.simulated` and `writes.real`, any `externalSends` (a real run sends them), the output `files` and the `runFolder`. Quote only the log lines that carry the point. Done when the user has all of these.
8. **Real run**, only when the user asked for real writes: set `DryRun = false`, say so, run with `xrmrun.ps1 run <path> -Quiet`, report `writes.real`, then set `DryRun = true` again. Done when the user has the real counts and the file is back on `DryRun = true`.

Run one step alone with `xrmrun.ps1 run <path> -Step N -Quiet`: it starts from the `ctx.State` the earlier runs saved. `(waiting: approval)` in the output means XrmRun is asking the user; tell them to answer there.
