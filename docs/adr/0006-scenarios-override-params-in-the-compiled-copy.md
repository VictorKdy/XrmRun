# Scenarios override `@param` consts only, in the compiled copy, never in the file

A script declares named variants of its parameters with `[Scenario("Outlook", "Target=Outlook", "TimeoutSec=300")]` attributes on its class. A run picks one (or runs them all in turn); XrmRun rewrites the chosen values into the copy it compiles and into the run folder's `script.cs`, the same literal rewrite the Params tab does. The file on disk keeps its own values, which stand as the implicit scenario `(file values)`.

## Why `@param` only

Safety is read from the file. Layer A checks, the TargetEnv check, the Prod confirmation and the agent's report all look at the `@host` consts (`TargetEnv`, `DryRun`, `RunAs`, the bypass flags, `Cleanup`, `TrackChanges`, `ScriptName`) as written. If a scenario could set `DryRun = false` or another `TargetEnv`, a reader or reviewer of the file could no longer tell what a run will do to which environment. A `@host` name in a scenario is a compile error.

## Why attributes on the class

- The variants live next to the code they drive, are reviewed in the same diff, and compile with plain `dotnet build` because the attribute is defined in `XrmRun.Abstractions`.
- A sidecar file (`Script.scenarios.json`) was rejected: it drifts from the consts it names, and an agent would have two files to keep in step.
- Separate copies of the script per variant were rejected: the code would be duplicated and would diverge.

## Why the file is never rewritten

Choosing a scenario is a run option, like `-Step 2`. Writing it to the file would turn every test run into a diff, race with an agent editing the same file, and make the file's values depend on the last run.

## Rules

- Scenario values follow the const grammar and are checked like file values (type, `min`/`max`, `options`); the code guard needs no change.
- Each scenario has its own state file and run folder name, so runs of different scenarios never read each other's ids.
- A series of scenarios runs one after another; `Failed` goes on, `Blocked`, `Cancelled` or `CompileError` stops it; its exit code is the status that stopped it, else `Failed` if any failed, else `Success`.
