# Verify anything that runs inside XrmToolBox with an automated self-test loop

Code that runs inside XrmToolBox (assembly loading, the editor, key handling, the bridge) is verified by a loop that needs no person: a script builds and deploys, starts the test copy of XrmToolBox (ADR-0004) minimized with the environment variable `XRMRUN_SELFTEST=<scenario>`, and the tool runs the scenario by itself, writes a JSON result to `.xtb\selftest\`, and exits. The script prints a summary and fails on any failed check. On timeout it saves window screenshots and kills only processes started from `.xtb\app`.

Why: a unit test cannot show that an assembly binds next to other tools, or that a key reaches the right window. Asking the user to click through a checklist for every change is slow and hides regressions. A scenario that fails loudly is cheap to rerun.

## Rules

- Scenarios cover: coexistence with the other installed tools in two opening orders, an old `System.Collections.Immutable` at the top level, the editor (hosting, highlighting, save, undo, indentation, key routing) and the bridge.
- No global input: no SendInput, no mouse, no keyboard sent to other windows. Dialogs are dismissed by posting messages to the test process's own windows; key tests post `WM_KEYDOWN`/`WM_KEYUP` to the editor's own window handle and set the modifier state on the UI thread.
- Every new scenario also has a baseline mode that turns the fix off, to prove the check can fail.
- What the loop cannot show (real keyboard hardware, a second Windows user, a Dataverse environment) is stated as such and goes to the user as a short checklist.
- Test XrmToolBox processes are told apart from the user's own by their path under `.xtb\app`; nothing else is ever killed.
