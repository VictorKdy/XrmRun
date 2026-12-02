# Coding standards

The reviewer checks every diff against this file. Each rule is checkable. Source of the rules: [XrmRun-spec.md](XrmRun-spec.md) §13 and the decisions in [docs/adr/](docs/adr/).

## Layers and folders

| Folder | Target | Holds | May reference |
|---|---|---|---|
| `src/XrmRun.Abstractions/` | netstandard2.0 | `IScript`, `Ctx`, `[Step]`, `[Cleanup]`, `[Scenario]`, and the types `Ctx` hands the script (`RunInfo`, `RunMode`, `RunStatus`) | nothing |
| `src/XrmRun.Core/` | netstandard2.0 | const parser, message classifier, policy, run model, JSON contracts | Abstractions |
| `src/XrmRun.Host/` | net48 | script host: const parser, compiler, runner (steps, state, cancel, cleanup), service wrapper, run-folder writer. One entry point: run a script source against an alias and an `IOrganizationService`, return the run result. Read-only helpers beside it for the UI (`ScriptHost.ReadSteps`: a source's steps, from its syntax, nothing run; `ScriptHost.ReadScriptTree`: the Explorer's tree of a folder; `ScriptHost.ReadRunHistory` and `ReadRunLog`: a script's run folders and a past run's log). The bridge server (`BridgeServer`: pipe, ACL, alias lock, discovery file, its own threads) | Core, Abstractions, Roslyn, Dataverse SDK (`Microsoft.Xrm.Sdk`), Newtonsoft.Json (compile only, provided by XrmToolBox) |
| `src/XrmRun.Plugin/` | net48 | XrmToolBox tool: UI, the bridge of each tab's connection (start, stop, toolbar, request handler), key routing; calls Host | Host, Core, Abstractions, XrmToolBox |
| `tests/XrmRun.Core.Tests/` | net48 | xUnit tests of Core | Core, Abstractions |
| `tests/XrmRun.Host.Tests/` | net48 | xUnit tests of Host through its entry point, with an in-memory fake `IOrganizationService` | Host, Core, Abstractions |
| `cli/xrmrun.ps1` | PS 5.1 and PS 7 | agent CLI, a pipe client | nothing |
| `cli/XrmRun.Scripts.csproj.template` | net48 | a scripts repo's csproj for `dotnet build` (spec 4.1) | the installed `XrmRun.Abstractions.dll`, Microsoft.CrmSdk.CoreAssemblies |
| `samples/scripts/`, `docs/` | | sample scripts, the agent guide | |
| `skills/xrmrun/` | | the agent skill a user copies into a scripts repo (`SKILL.md` and its `references/`, one level deep); `AgentSetupTests` checks the commands every file quotes against the agent snippet, and its links | |
| `scripts/` | | what the user runs (first line = exact command), such as `pack.ps1` | |
| `XrmRun.nuspec`, `.github/workflows/ci.yml` | | the package (spec §13.5) and the CI workflow | |
| `scripts/dev/` | | tools for agents (setup, self-test, checks) | |
| `.scratch/scripts/` | | one-off scripts | |
| `spike/` | net48 | throwaway spike, read-only reference; never extended | |

- Core and Abstractions reference no WinForms, WPF, XrmToolBox, Roslyn or Dataverse SDK type. If Core needs one, the code belongs in Host. One exception: Abstractions references the Dataverse SDK at compile time only (`Ctx.Service` is an `IOrganizationService`, spec §5), never copied to the output.
- Host references no WinForms, WPF or XrmToolBox type.
- Plugin holds no logic that can be tested without XrmToolBox: it goes to Host or Core.
- The Dataverse SDK DLLs come from XrmToolBox at run time: Host references them without copying them (`PrivateAssets="all"`, `ExcludeAssets="runtime"`, or `Private=false`), and they are never shipped.
- Self-test fake service: with the environment variable `XRMRUN_FAKE_SERVICE=1`, the Plugin runs scripts against the in-memory fake service instead of the XrmToolBox connection (alias `dev`). Never active without that variable.
- Use a script file from the folder that fits, never inline in a shell command ([AGENTS.md](AGENTS.md)).

## Dependencies and deployment (ADR-0001, spec §13.2)

- Plugin references XrmToolBoxPackage with `PrivateAssets="all"` and `ExcludeAssets="runtime"`: no XrmToolBox, SDK, Newtonsoft.Json, MEF or MscrmTools DLL is copied to the output or the package.
- `Plugins\` receives only `XrmRun.dll` and its PDB. Everything else goes to `Plugins\XrmRun\`: Microsoft.CodeAnalysis, Microsoft.CodeAnalysis.CSharp, System.Collections.Immutable, System.Reflection.Metadata, System.Text.Encoding.CodePages, ICSharpCode.AvalonEdit (the `XtbPrivateDlls` list of the Plugin project). The agent CLI, the scripts csproj template, the agent guide (`docs/AGENT.md`) and the agent skill (`skills/xrmrun/SKILL.md` and every file of `skills/xrmrun/references/`, as `cli\skills\xrmrun\...`; `pack.ps1` fails on one left out) go to `Plugins\XrmRun\cli\` (the `XtbPrivateFiles` list, sub-folders kept); code finds them from the folder `XrmRun.Abstractions.dll` was loaded from, never a fixed path.
- Never ship System.Memory, System.Buffers, System.Runtime.CompilerServices.Unsafe, System.Threading.Tasks.Extensions, System.Numerics.Vectors.
- Roslyn stays on 4.14.x; AvalonEdit on the net462 build (6.3.x). A package change in the private folder reruns the self-test (below).
- The plugin class registers the `Plugins\XrmRun\` `AssemblyResolve` handler in its static constructor, before any Roslyn or AvalonEdit type is touched.
- No new dependency without a line in spec §13.2.
- `XrmRun.nuspec` lists the same files as `XtbPrivateDlls` and `XtbPrivateFiles`: a change to either list changes the nuspec in the same commit. `pwsh -File scripts\pack.ps1` must pass (versions equal, exact file list), and a package change is checked with `pwsh -File scripts\dev\check-package.ps1` (installed in the test copy, self-tests against it).

## Threading

- The bridge server runs on its own threads, never inside `WorkAsync`. Its handlers talk to the UI only through `Control.BeginInvoke`/`Post`.
- Dataverse calls and script runs happen off the UI thread; nothing blocks the UI thread on a pipe, a compile or a service call.
- Keys: follow ADR-0002. Editor-owned keys are never offered to XrmToolBox; any other Ctrl/Alt combination is forwarded to the main form.

## Naming and language

- Code, identifiers, tests, docs, UI text, errors and log lines in English. UI text and errors are plain and short, written per the `humanizer` skill.
- Names follow [GLOSSARY.md](GLOSSARY.md) (Layer A, Layer B, Run, Bridge run, Run folder, Alias...). A new domain term goes into the glossary first.
- No real Dataverse data, URLs, emails or connection files in code, tests, fixtures or logs. Test data uses made-up names such as `Contoso Dev`.

## Build, deploy, debug

```
dotnet build src\XrmRun.Plugin\XrmRun.Plugin.csproj -c Debug     # also deploys to .xtb\root\Plugins via Directory.Build.targets
dotnet test tests\XrmRun.Core.Tests
dotnet test tests\XrmRun.Host.Tests
pwsh -File scripts\setup-xtb.ps1                                  # creates or refreshes the test copy .xtb\app and .xtb\root
```

- On each machine and each copy of the repo (clone, worktree): copy `Directory.Build.targets.example` to the git-ignored `Directory.Build.targets` before the first Debug build, and copy it again when the example changes. Without it the Debug build deploys nothing to the test copy; with an old copy (before P6-05) `Plugins\XrmRun\cli\` (xrmrun.ps1, csproj template) is missing there.
- The test copy is `.xtb\app` started with `/overridepath:.xtb\root`; never run, edit or deploy to the installed XrmToolBox or `%APPDATA%\MscrmTools` (ADR-0004).
- Debug with VS Code (`"type": "clr"`): the launch configuration builds first; the attach configuration asks for the process.
- Bump `AssemblyVersion` (and keep it equal to `Version` and the nuspec version; `scripts\pack.ps1` refuses otherwise) when export metadata changes.
- `.github/workflows/ci.yml` runs only commands that also run locally; `pwsh -File scripts\dev\check-ci-workflow.ps1` parses it (a dev-only need: Python with PyYAML) and runs them. Its publish job stays `if: ${{ false }}` until the user turns it on.
- Build with the .NET SDK and hand-written SDK-style projects; no Visual Studio solution step is required.
- SDK floor: 8 (`global.json`, `rollForward: latestMajor`: any SDK 8 or later builds). The C# version is set once, in the git-tracked `Directory.Build.props` (`LangVersion` 12, the newest SDK 8 knows); no project sets `LangVersion`, and none uses `latest`, because a new SDK's language version can bind existing code differently (C# 14 bound `string[].Reverse()` to the span overload). Raise it only together with the floor. Scripts are not affected: `ScriptCompiler` parses with `LanguageVersion.Latest` of XrmRun's own Roslyn (4.14.x, C# 13), and `cli/XrmRun.Scripts.csproj.template` keeps `latest`, since it builds in the user's scripts repo with whatever SDK they have.

## Verification inside XrmToolBox (ADR-0005)

- Any change that runs inside XrmToolBox (assembly loading, editor, keys, bridge, UI wiring) is verified before review with `pwsh -File scripts\dev\run-xtb-selftest.ps1 -Scenario <round1|round2|oldlib|editor>` and, for the bridge, `pwsh -File scripts\dev\run-bridge-check.ps1`. The commit body states the scenarios run and their result.
- New behaviour gets a scenario or a check in an existing one, with a mode that shows it failing without the fix.
- The loop sends no global input (no SendInput, mouse, or keyboard to other windows). Key tests post messages to the tool's own window handles.
- Only kill XrmToolBox processes whose path is under `.xtb\app`.
- What the loop cannot prove goes to the user as a short numbered checklist with a "send back" line.

## Tests (Core and Host)

- Service-touching Host tests are dual-target: they get their `IOrganizationService` from one provider (strict fake by default, the real Dev connection inside XrmToolBox for the `dataverse-suite` scenario), assert only what holds on both, and clean up every record they create. The fake refuses what Dataverse would refuse.
- Every SDK request type has an explicit category in the classifier (generated list); a message that changes data is never classified Read.
- Host is tested through its single entry point (script source in, run result and run folder out), with the fake service recording every request. Test what a user or agent would see (status, `run.json`, files, requests sent), not internals. The bridge server is tested through its own: a real pipe client, each test with its own alias and discovery folder.
- xUnit. One test class per Core type, named `<Type>Tests`; test names state the behaviour (`Parses_const_with_host_tag`).
- Pure and fast: no files outside a temp folder the test creates and deletes, no network, no XrmToolBox, no Dataverse.
- Every classification, policy and const-parser rule in the spec has at least one test, including the refusing cases (Unknown = Deny, `Blocked` reasons).
- A bug fix starts with a failing test.
- Timing (Host tests, `TestTiming`): wait on a signal (an event, a task, a log line, a hook the code exposes), never a fixed delay. A wait for what must happen uses `TestTiming.Deadline` / `Hung`, a generous limit that only stops a hung test. A duration the test checks or a product delay it injects (Force stop's offer, an approval timeout, "well under the interval") goes through `TestTiming.Scale(ms)`, which multiplies by `XRMRUN_TEST_TIME_SCALE` (default 1; e.g. 3 on a slow PC); product defaults stay as they are. A wait that checks something does *not* happen (a few hundred ms) stays short and unscaled: a slow machine only makes it pass more easily. `pwsh -File scripts\dev\run-under-cpu-load.ps1 -Suite Host -Cores 2` runs the suite on a loaded PC.
