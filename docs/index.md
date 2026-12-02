# Documents

## Spec and design
- [XrmRun-spec.md](../XrmRun-spec.md): the v1 specification (goals, script format, safety model, bridge, UI, spike, phases).
- [XrmRun-prototype.html](../XrmRun-prototype.html): clickable UI prototype of the side pane, steps and agent bridge.
- [README.md](../README.md): the public repo's front page: what XrmRun is, pictures, install, quick start, the two layers, limits, building from source.
- [docs/AGENT.md](AGENT.md): the agent guide: setup and snippet, the validate/dry-run/real-run loop, script contract, reading results and exit codes, what to do on Blocked.
- [docs/images/](images/): README screenshots, taken by the self-test's `screenshots` scenario (fake service, made-up data).

## Vocabulary
- [GLOSSARY.md](../GLOSSARY.md): domain terms and the words to avoid.

## Packaging and CI
- [XrmRun.nuspec](../XrmRun.nuspec): the XrmToolBox package; its file list matches `XtbPrivateDlls` and `XtbPrivateFiles`, and the version equals `AssemblyVersion`.
- [.github/workflows/ci.yml](../.github/workflows/ci.yml): CI on windows-latest (restore, build, test, pack, upload); the nuget.org publish job is off (`if: false`) until the user turns it on.
- [scripts/pack.ps1](../scripts/pack.ps1): Release build and local package into `artifacts\`; checks the versions match and the exact file list.
- [scripts/dev/check-package.ps1](../scripts/dev/check-package.ps1): installs the local package into the test copy the Tool Library way, runs the self-tests against it, and plays the uninstall.
- [scripts/dev/check-ci-workflow.ps1](../scripts/dev/check-ci-workflow.ps1): parses ci.yml, checks the publish job can't run, and runs the build steps locally.

## Agent skill and install
- [skills/xrmrun/SKILL.md](../skills/xrmrun/SKILL.md): the `xrmrun` agent skill a user copies into a scripts repo: the loop with a script (find the CLI, bridge, compile, validate, dry run, report, real run on request) and its safety rules; points to the installed AGENT.md.
- [scripts/install-local.ps1](../scripts/install-local.ps1): installs the locally packed XrmRun into an XrmToolBox Plugins folder (default %APPDATA%\MscrmTools\XrmToolBox, -Root for another), refusing while that XrmToolBox runs.

## Rules
- [CODING_STANDARDS.md](../CODING_STANDARDS.md): layers, dependency rules, threading, build/debug, verification, Core tests.

## Decisions
- [ADR-0001](adr/0001-roslyn-in-process-private-subfolder.md): compile with Roslyn in process, its DLLs in the private `Plugins\XrmRun\` folder.
- [ADR-0002](adr/0002-avalonedit-in-elementhost-key-routing.md): AvalonEdit in an ElementHost, and which keys the editor owns or forwards to XrmToolBox.
- [ADR-0003](adr/0003-named-pipe-bridge-user-only.md): named-pipe bridge limited to the current Windows user, `xrmrun.ps1` as client.
- [ADR-0004](adr/0004-debug-against-a-test-copy.md): test copy of XrmToolBox, `/overridepath` and VS Code `clr` debugging.
- [ADR-0005](adr/0005-self-test-loop-inside-xrmtoolbox.md): automated self-test loop inside XrmToolBox as the verification method.
- [ADR-0006](adr/0006-scenarios-override-params-in-the-compiled-copy.md): scenarios are `[Scenario]` attributes that override `@param` consts only, in the compiled copy, never in the file; safety is read from the file.
- [ADR-0007](adr/0007-include-lines-for-shared-helpers.md): shared helpers come in through `// @include` lines, one level, guarded, copied and hashed in each run folder.

## Research
- [docs/research/tool-library-non-assembly-files.md](research/tool-library-non-assembly-files.md): the Tool Library installs non-DLL files (a .ps1, a .template) under `Plugins`, sub-folders kept; publishing rules and installer source cited (2026-12-02).
- [docs/research/xrmtoolbox-plugin-development.md](research/xrmtoolbox-plugin-development.md): XrmToolBox plugin development facts from primary sources (2026-11-30): net48 target, Plugins subfolders, Roslyn version fit, Clone() limits, bypass parameters, packaging, and where the spec disagrees.
