# Share helper code with `// @include` lines, copied and hashed per run

A script pulls in shared helper files with `// @include <path>` lines at its top. The path is relative to the scripts root and must stay inside it (never in `.xrmrun`, `.git`, `bin`, `obj`). An included file holds helper code only (static helpers, small data types), never a script's own parts, and may not include another file. XrmRun compiles the script and its included files together, runs the code guard on every file, copies each one under `included/<path>` in the run folder, and lists its path and sha256 in `run.json`.

## Why explicit lines

- **Traceability.** A run folder must say exactly what code ran. With an explicit list, the copies and hashes in the run folder are the whole program; a reviewer or an agent reading a past run needs nothing else.
- **Guard coverage.** The code guard sees every file that is compiled, by name and line, and nothing else is pulled in silently.

## Alternatives rejected

- **A shared folder compiled into every script** (every `.cs` under `helpers/`): any edit there changes every script at once, and a run could not tell which helpers it used without copying the whole folder.
- **Scaffolding (copying helper code into each script):** the copies drift, and a fix has to be made in every script.
- **A compiled helper library referenced by scripts:** a build step outside XrmRun, and the code it runs would no longer be in the run folder or under the guard.

## Rules

- One level only: an `@include` inside an included file is an error. Lifting this later needs a new decision on cycles and on what the run folder lists.
- An included file has no `IScript`, no steps, no cleanup, no scenarios and no `@host`/`@param` consts: those belong to the script.
- Included files are read fresh at each run; there is no cache across runs.
- Local builds need nothing new: the scripts repo's csproj template already compiles every `.cs` in the folder.
