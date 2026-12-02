# Edit scripts in AvalonEdit hosted in an ElementHost, with an explicit key routing rule

The editor is AvalonEdit 6.3.1.120 (net462 build, one DLL in `Plugins\XrmRun\`) in a WinForms `ElementHost`. FastColoredTextBox was the fallback and was not needed: typing, C# highlighting, Tab and Shift+Tab, undo and redo, clipboard, Ctrl+A, Ctrl+F, mouse-wheel scrolling of a 500-line script, Ctrl+S and focus after switching tabs all work inside XrmToolBox.

## The problem

XrmToolBox handles its shortcuts in the main form (`KeyPreview`, its `KeyDown` handler: Ctrl+Shift+C opens Connect, the other keys go to the tool's `IShortcutReceiver`). A key typed into a WPF child of an ElementHost never reaches that handler, so `IShortcutReceiver` gets nothing and Ctrl+Shift+C does nothing. In the other direction, WinForms offers every key to the parent chain (`ProcessCmdKey`) before WPF sees it.

## Rule

- Keys the editor owns are handled by the editor only and never reach XrmToolBox: every key without Ctrl or Alt, Ctrl+A/C/V/X/Z/Y/F/S/H and the editing and navigation keys with Ctrl, Ctrl+Shift with navigation keys and Z, and Ctrl+Alt (AltGr, needed to type characters such as `@`, `{`, `[` on a French keyboard).
- Every other Ctrl or Alt combination (Ctrl+Shift+C, Alt+...) is forwarded to XrmToolBox's main form, as its `KeyDown` and `KeyUp`.
- Mechanism: the ElementHost subclass overrides `ProcessCmdKey` and returns false for owned keys, without calling the base; a WPF `PreviewKeyDown` on the editor forwards the other keys to the main form's `OnKeyDown`/`OnKeyUp` (posted to its message queue, so the modal Connect dialog does not block the handler) and marks them handled; a `KeyDown` handler registered with `handledEventsToo` marks owned keys handled after the editor has used them.
- The main form is found by type name (`NewForm`), with the first form that has `KeyPreview` as fallback. If XrmToolBox renames it, the self-test (ADR-0005) fails on the Ctrl+Shift+C check.

## Verified

Without the routing (baseline), Ctrl+Shift+C and Ctrl+Shift+Q reach nothing. With it: Ctrl+S saves and the main form sees no key; Ctrl+Shift+Q reaches the form's `KeyDown` and `IShortcutReceiver`; Ctrl+Shift+C opens a new top-level window (Connect); plain keys, Ctrl+Z and arrows stay in the editor. The test posts key messages to the editor's own window handle; it does not use real keyboard input.
