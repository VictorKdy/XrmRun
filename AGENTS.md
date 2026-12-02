# Agents

XrmRun: an XrmToolBox tool (C#, .NET Framework, WinForms) that compiles and runs C# scripts stored in a repo against the connected Dataverse environment, run by hand or by a coding agent through a local named-pipe bridge, inside per-connection limits only the user can set. Personal open-source project, MIT.

- What to build: [XrmRun-spec.md](XrmRun-spec.md) (the spec) and [XrmRun-prototype.html](XrmRun-prototype.html) (the UI prototype, open it in a browser). The spec wins where they differ.
- Domain words: [GLOSSARY.md](GLOSSARY.md). Name code, tickets and UI after it; add a new term there before using it.
- Settled decisions: [docs/adr/](docs/adr/). Respect them; reopen one only with the user. An ADR stands alone: it names no ticket, phase, question number or `.scratch` path, since those are deleted at the end. An ADR that a later one overtakes stays, headed « Superseded on YYYY-MM-DD by ADR-00NN ».
- Every durable document in one place: [docs/index.md](docs/index.md), one line per document (link and summary), by kind. Read it to find where a rule or a decision lives; only the chief of staff (a main session) edits it.

## Layout

- Target layout: spec §13.3 (`src/`, `cli/`, `tests/`, `samples/scripts/`, `docs/`).
- [example/](example/): a third-party XrmToolBox tool (TreeCat CodeNow), kept as reference only. Read it, never edit or build it; it is git-ignored.
- [docs/research/](docs/research/): cited research notes from primary sources.
- XrmToolBox is installed at `%USERPROFILE%\Downloads\XrmToolbox` (the default of [scripts/setup-xtb.ps1](scripts/setup-xtb.ps1)). Never modify that folder: deploy and debug with `/overridepath:<folder>` pointing to a git-ignored folder inside the repo.
- On a new machine or a new copy of the repo (clone, worktree), copy `Directory.Build.targets.example` to the git-ignored `Directory.Build.targets` before building, and again when the example changes: without it nothing deploys to the test copy, and an old copy leaves out `Plugins\XrmRun\cli\` (see [CODING_STANDARDS.md](CODING_STANDARDS.md)).

## Secrets and real data

- XrmToolBox connection files (under `%APPDATA%\MscrmTools\XrmToolBox\`) hold credentials and tokens: never read, search, copy or log them.
- No real Dataverse data (record values, user emails, org URLs) in the repo, tests, fixtures or logs. Tests use made-up names such as `Contoso Dev` and `dev.crm4.dynamics.com.example`.
- A script or test that writes to Dataverse targets only a Dev environment the user named, and never runs without the user asking for it.

## Working

- Before writing code, read [CODING_STANDARDS.md](CODING_STANDARDS.md) once it exists (it is written after the spike); until then follow spec §13. The reviewer checks every diff against it.
- Build with the .NET SDK (`dotnet build`, `dotnet test`), not Visual Studio. .NET Framework reference assemblies come from `Microsoft.NETFramework.ReferenceAssemblies`.
- The main conversation keeps the questions and the decisions; delegate building and verifying (spike, code, tests, screenshots) to subagents with a fresh context, briefed with pointers to the files. Use the `implementer` agent (Opus, user 2026-11-30) for this work.
- Skills are user-invoked only: an agent loads a skill by reading the SKILL.md that its ticket or brief links to. Exceptions, loaded with the Skill tool: `dataviz` and `anthropic-skills:pdf`.
- Write a script to the folder that fits, and run it from there, never inline in a shell command: a tool for agents to [scripts/dev/](scripts/dev/), one the user runs to [scripts/](scripts/), a one-off one to [.scratch/scripts/](.scratch/scripts/). The agent CLI `xrmrun.ps1` lives in `cli/` (spec §8.3).
- A script the user runs to test the tool themselves starts with a first line giving the exact terminal command that runs it (a comment, such as `# pwsh -File scripts\deploy-debug.ps1`), so they can copy it as is.
- Keep the user informed while background work runs (user, 2026-11-30): when an agent starts, say what it will do and what the user may see on screen (windows opening, prompts, builds); when the user asks for progress, check the real state (processes, output files, commits) and report it; when something appears on their screen (an XrmToolBox window, a dialog), say what it is and what to click, before they have to ask.
- Steps only the user can take (launching XrmToolBox, connecting to an environment, clicking in the tool, checking privileges) go to the user as a numbered checklist, with what to look at and what to report back.

## Writing paths

Every repo path written for a person (reports, messages, tickets, docs, briefs, screenshot lists) is a clickable markdown link relative to the repo root, such as [XrmRun-spec.md](XrmRun-spec.md), never a path in backticks. A path outside the repo (the XrmToolBox install, a worktree, the scratchpad) is written whole and absolute in messages; in any tracked file (docs, tickets, scripts, `.scratch/`) the user folder is written `%USERPROFILE%`, never `C:\Users\<name>`, since the repo is meant to be public.

## Language

Everything in English: code, identifiers, tests, docs, tickets, the tool's UI, errors and log lines. The conversation with the user is in French (user, 2026-12-01). UI text and error messages are plain and short, written per the `humanizer` skill.

## Asking the user

Each question carries its own context, so it can be answered without asking back: what the tool or the spec does today, a concrete example (a script, a connection alias, a request), what each option changes for the user, the agent or the safety model, then the recommendation.

Open questions live in [.scratch/questions.md](.scratch/questions.md), numbered on from the last one, each with that context; the user answers in the chat. The chat message only says which numbers are new, and always gives the clickable link to [.scratch/questions.md](.scratch/questions.md). Once a question is answered, its answer goes to the ticket (or the spec, or an ADR) and the question is deleted from the file, so the file holds only what is still open. Only the chief of staff (a main session) reads and writes that file; a subagent never does: it puts its open questions in its report, and the chief of staff files them.

The chief of staff keeps [.scratch/index.md](.scratch/index.md) current: the sessions to launch, each with its ready-to-paste prompt, the steps before the next phase and who acts on each, and the folders to look at, so the user only has to open it to pick the work back up. Each handoff written adds its section there, with a ready-to-paste prompt whose first instruction is to delete that section from `.scratch/index.md`, so the file always shows what is left to launch.
