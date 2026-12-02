using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using System.Windows.Forms.Integration;
using System.Windows.Documents;
using System.Windows.Input;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Highlighting;
using ICSharpCode.AvalonEdit.Search;
using XrmRun.Host;

namespace XrmRun.Plugin
{
    sealed class DelegateCommand : ICommand
    {
        readonly Action _run;
        public DelegateCommand(Action run) { _run = run; }
        public event EventHandler CanExecuteChanged { add { } remove { } }
        public bool CanExecute(object parameter) => true;
        public void Execute(object parameter) => _run();
    }

    // Spec 10.4: AvalonEdit with C# highlighting in an ElementHost (ADR-0002). Ctrl+S saves to the file the buffer was opened from.
    public sealed class EditorPane : ElementHost
    {
        public readonly TextEditor Editor = new TextEditor
        {
            FontFamily = new System.Windows.Media.FontFamily("Consolas"), FontSize = 13.33, ShowLineNumbers = true,
            HorizontalScrollBarVisibility = System.Windows.Controls.ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = System.Windows.Controls.ScrollBarVisibility.Auto
        };
        public readonly ICommand SaveCommand;
        public readonly SearchPanel Search;
        public event Action<string> Saved;
        /// <summary>Ctrl+S: the tab saves by its own rules.</summary>
        public event Action SaveRequested;

        /// <summary>The Settings window's font size (points, which WPF draws at 96 per 72) and tab width.</summary>
        public void ApplySettings(XrmRun.Core.XrmRunSettings settings)
        {
            Editor.FontSize = settings.EditorFontSizeInUse * 96.0 / 72;
            Editor.Options.IndentationSize = settings.TabWidthInUse;
        }

        /// <summary>
        /// Moves the text down under a bar laid over the pane's top edge, inside WPF: the pane's window keeps its size. The height
        /// is in device pixels, as WinForms measures it; WPF lays out in device-independent ones.
        /// </summary>
        public void SetTopInset(int devicePixels)
        {
            var toDips = System.Windows.PresentationSource.FromVisual(Editor)?.CompositionTarget?.TransformFromDevice.M22 ?? 1;
            Editor.Margin = new System.Windows.Thickness(0, devicePixels * toDips, 0, 0);
        }

        /// <summary>The file the buffer was opened from; Ctrl+S writes back to it. Null for a buffer with no file.</summary>
        public string FilePath { get; set; }

        public EditorPane()
        {
            Dock = DockStyle.Fill;
            Child = Editor;
            Editor.SyntaxHighlighting = HighlightingManager.Instance.GetDefinition("C#");
            Search = SearchPanel.Install(Editor); // Ctrl+F
            // Ctrl+S is the tab's Save (its rules: not during a run, Save As for a buffer with no file); a pane on its own saves itself.
            SaveCommand = new DelegateCommand(() => { if (SaveRequested != null) SaveRequested(); else Save(); });
            Editor.InputBindings.Add(new KeyBinding(SaveCommand, Key.S, System.Windows.Input.ModifierKeys.Control));
            Editor.PreviewKeyDown += (s, e) => OnWpfKey(e, true);
            Editor.PreviewKeyUp += (s, e) => OnWpfKey(e, false);
            // handledEventsToo: after the editor has had its turn, mark every owned key handled so it never bubbles to WinForms.
            Editor.AddHandler(System.Windows.UIElement.KeyDownEvent, new System.Windows.Input.KeyEventHandler(OnOwnedKeyAfter), true);
            Editor.AddHandler(System.Windows.UIElement.KeyUpEvent, new System.Windows.Input.KeyEventHandler(OnOwnedKeyAfter), true);
            _diskTimer.Tick += (s, e) => { _diskTimer.Stop(); DiskChanged?.Invoke(); };
        }

        // Key routing (see KeyRouting). KeyLog is read by the self-test.
        public readonly List<string> KeyLog = new List<string>();
        static bool IsModifierKey(Key k) => k == Key.LeftCtrl || k == Key.RightCtrl || k == Key.LeftShift || k == Key.RightShift || k == Key.LeftAlt || k == Key.RightAlt || k == Key.LWin || k == Key.RWin;

        void OnWpfKey(System.Windows.Input.KeyEventArgs e, bool down)
        {
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (!KeyRouting.Enabled || IsModifierKey(key) || key == Key.ImeProcessed) return;
            var mods = Keyboard.Modifiers;
            if (KeyRouting.IsEditorOwned(key, mods)) return;
            var forwarded = KeyRouting.Forward(KeyRouting.ToWinForms(key, mods), down);
            KeyLog.Add((down ? "down " : "up ") + mods + "+" + key + " -> forwarded to XrmToolBox: " + forwarded);
            e.Handled = true;
        }

        void OnOwnedKeyAfter(object sender, System.Windows.Input.KeyEventArgs e)
        {
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (!KeyRouting.Enabled || IsModifierKey(key) || key == Key.ImeProcessed) return;
            if (KeyRouting.IsEditorOwned(key, Keyboard.Modifiers)) e.Handled = true;
        }

        // WinForms offers every key to the form's menus and shortcuts before WPF sees it. Editor-owned keys stop here.
        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (KeyRouting.Enabled && Editor.IsKeyboardFocusWithin && KeyRouting.IsEditorOwned(keyData))
            {
                KeyLog.Add("ProcessCmdKey " + keyData + " owned: not offered to XrmToolBox");
                return false;
            }
            var r = base.ProcessCmdKey(ref msg, keyData);
            if ((keyData & Keys.Control) != 0) KeyLog.Add("ProcessCmdKey " + keyData + " offered to XrmToolBox, consumed=" + r);
            return r;
        }

        // Dialog keys (Tab, Shift+Tab, Enter, Esc, arrows) are WinForms focus navigation: without this, Tab leaves the editor.
        static readonly Keys[] DialogKeys = { Keys.Tab, Keys.Return, Keys.Escape, Keys.Up, Keys.Down, Keys.Left, Keys.Right, Keys.PageUp, Keys.PageDown, Keys.Home, Keys.End };
        bool EditorKeepsDialogKey(Keys keyData) =>
            KeyRouting.Enabled && Editor.IsKeyboardFocusWithin && Array.IndexOf(DialogKeys, keyData & Keys.KeyCode) >= 0 && KeyRouting.IsEditorOwned(keyData);

        protected override bool IsInputKey(Keys keyData) => EditorKeepsDialogKey(keyData) || base.IsInputKey(keyData);

        protected override bool ProcessDialogKey(Keys keyData)
        {
            if (EditorKeepsDialogKey(keyData)) { KeyLog.Add("ProcessDialogKey " + keyData + " owned: no focus navigation"); return false; }
            return base.ProcessDialogKey(keyData);
        }

        public bool TestProcessDialogKey(Keys k) => ProcessDialogKey(k);
        public bool TestIsInputKey(Keys k) => IsInputKey(k);

        // Spec 4.1: UTF-8 with or without BOM; a save keeps what the file had.
        bool _bom;
        // The text this pane last wrote or read, so its own save seen by the watcher is not taken for an outside change.
        string _diskText;
        FileSystemWatcher _watcher;
        // Several watcher events come for one write: the check runs once they stop.
        readonly Timer _diskTimer = new Timer { Interval = 250 };

        /// <summary>Raised on the UI thread when the opened file changed on disk and differs from what this pane last wrote or read.</summary>
        public event Action DiskChanged;

        /// <summary>True when the buffer has edits not saved to <see cref="FilePath"/> (spec 10.4).</summary>
        public bool IsDirty => Editor.IsModified;

        /// <summary>Loads a file into the buffer, clean, and watches it for outside changes (spec 10.4).</summary>
        public void Open(string path)
        {
            var text = ScriptFile.Read(path, out _bom);
            Editor.Text = text;
            Editor.IsModified = false;
            _diskText = text;
            _diskBom = _bom;
            FilePath = path;
            Watch(path);
        }

        /// <summary>Writes the buffer to <see cref="FilePath"/> (UTF-8, with a BOM if the file had one). Returns the path, or null when the buffer has no file.</summary>
        public string Save()
        {
            if (string.IsNullOrEmpty(FilePath)) return null;
            var text = Editor.Text;
            ScriptFile.Write(FilePath, text, _bom);
            Written(FilePath, text);
            return FilePath;
        }

        /// <summary>
        /// Save As (spec 10.4): writes <paramref name="text"/> (the buffer, perhaps with its ScriptName changed) to
        /// <paramref name="path"/>, with a BOM if the buffer's file had one; once written, the buffer takes that text and follows the
        /// file: Ctrl+S writes there and outside changes are watched there. The old file stays as it was. A failed write changes nothing.
        /// </summary>
        public void SaveAs(string path, string text)
        {
            ScriptFile.Write(path, text, _bom);
            ReplaceText(text);
            // The self-test's saveas break mode writes the file but leaves the buffer on its old one.
            if (!SelfTest.BreakSaveAs)
            {
                FilePath = path;
                Watch(path);
            }
            Written(path, text);
        }

        // The buffer is now what the file holds.
        void Written(string path, string text)
        {
            _diskText = text;
            _diskBom = _bom;
            _gone = false;
            Editor.IsModified = false;
            Saved?.Invoke(path);
        }

        /// <summary>
        /// Sets the buffer to <paramref name="text"/> with one edit over the part that differs, so the caret, the scroll position
        /// and undo stay as they were around it.
        /// </summary>
        public void ReplaceText(string text)
        {
            var edit = TextEdit.Between(Editor.Text, text);
            if (edit != null) Editor.Document.Replace(edit.Start, edit.Length, edit.Insert);
        }

        /// <summary>
        /// Brings the buffer in line with the file after an outside change (spec 10.4): a clean buffer reloads; a dirty one reloads
        /// only if <paramref name="discardEdits"/> says yes. Returns what happened, for the status line.
        /// </summary>
        public string SyncWithDisk(Func<bool> discardEdits)
        {
            // A change that comes while the question is open is looked at once it is answered.
            if (_asking) { _changedWhileAsking = true; return null; }
            if (string.IsNullOrEmpty(FilePath)) return null;
            if (!File.Exists(FilePath)) return FileGone();
            _gone = false;
            string text;
            bool bom;
            try { text = ScriptFile.Read(FilePath, out bom); }
            catch (IOException) { _diskTimer.Start(); return null; } // still being written: look again shortly
            var change = ScriptFile.Compare(text, bom, _diskText, _diskBom, Editor.Text, IsDirty);
            if (change == DiskChange.None) return null;
            _diskText = text;
            _diskBom = bom;
            if (change == DiskChange.SameAsBuffer) { _bom = bom; Editor.IsModified = false; return null; }
            if (change == DiskChange.Ask)
            {
                bool discard;
                _asking = true;
                try { discard = discardEdits(); }
                finally { _asking = false; }
                if (_changedWhileAsking) { _changedWhileAsking = false; _diskTimer.Start(); }
                // Kept edits keep the buffer's BOM: Ctrl+S writes the buffer as it was opened.
                if (!discard) return "The file changed on disk. Your edits are kept; Ctrl+S overwrites the file.";
            }
            _bom = bom;
            ReplaceText(text);
            Editor.IsModified = false;
            return "Reloaded " + FilePath + " (changed on disk).";
        }

        bool _diskBom, _asking, _changedWhileAsking;
        // The file was deleted (or moved away) on disk since the buffer last read or wrote it.
        bool _gone;

        // Spec 10.4: the file is gone. The buffer keeps its text as unsaved edits, so Save writes it back and closing asks first; a
        // file that comes back is compared with the buffer as any outside change. Said once per deletion. The self-test's deleted break
        // mode ignores it, as before.
        string FileGone()
        {
            if (_gone || SelfTest.BreakDeleted) return null;
            _gone = true;
            _diskText = null;
            Editor.IsModified = true;
            return Path.GetFileName(FilePath) + " was deleted on disk. Its text is still here, unsaved. Save writes the file again.";
        }

        void Watch(string path)
        {
            _watcher?.Dispose();
            _watcher = new FileSystemWatcher(Path.GetDirectoryName(Path.GetFullPath(path)), Path.GetFileName(path))
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size
            };
            // Agents and editors often write a temporary file and rename it over the script.
            FileSystemEventHandler changed = (s, e) => OnDiskEvent();
            _watcher.Changed += changed;
            _watcher.Created += changed;
            _watcher.Deleted += changed;
            _watcher.Renamed += (s, e) => OnDiskEvent();
            // An overflowing event buffer may have dropped the change: look at the file anyway.
            _watcher.Error += (s, e) => OnDiskEvent();
            _watcher.EnableRaisingEvents = true;
        }

        // Watcher thread: restart the quiet-time timer on the UI thread.
        void OnDiskEvent()
        {
            if (!IsHandleCreated) return;
            try { BeginInvoke((Action)(() => { _diskTimer.Stop(); _diskTimer.Start(); })); }
            catch (InvalidOperationException) { } // the tool was closed meanwhile
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { _watcher?.Dispose(); _diskTimer.Dispose(); }
            base.Dispose(disposing);
        }

        // A valid IScript of exactly `lines` lines, so a run works on it and there is something to scroll.
        public static string BigScript(int lines)
        {
            var l = new List<string>
            {
                "using XrmRun;", "", "public class Big : IScript", "{",
                "    public void Run(Ctx ctx)", "    {", "        ctx.Log(\"Big script, sum of squares = \" + Squares());", "    }", "",
                "    int Squares()", "    {", "        int s = 0;", "        for (int i = 1; i <= 100; i++) s += Square(i);", "        return s;", "    }", ""
            };
            var k = 0;
            while (l.Count < lines - 7)
            {
                k++;
                l.Add("    // Helper " + k + ": text to scroll through.");
                l.Add("    int Square" + (k == 1 ? "" : "_" + k) + "(int x)");
                l.Add("    {");
                l.Add("        return x * x; // \"string\" 'c' 42");
                l.Add("    }");
                l.Add("");
            }
            while (l.Count < lines - 1) l.Add("    // padding");
            l.Add("}");
            return string.Join("\n", l);
        }

        // Automated checks, no mouse or keyboard input: everything goes through the editor's API and its commands.
        public List<Dictionary<string, object>> SelfCheck(string saveFile)
        {
            var res = new List<Dictionary<string, object>>();
            Action<string, bool, string> add = (n, ok, d) => res.Add(new Dictionary<string, object> { { "check", n }, { "ok", ok }, { "detail", d } });
            Func<string, Func<string>, bool> safe = (n, f) =>
            {
                try { var d = f(); add(n, d == null || !d.StartsWith("FAIL"), d ?? ""); return true; }
                catch (Exception ex) { add(n, false, "exception: " + ex.GetType().Name + ": " + ex.Message); return false; }
            };

            Editor.Text = BigScript(500);
            safe("hosted: ElementHost.Child is the AvalonEdit TextEditor", () => (Child == Editor ? "" : "FAIL ") + Child?.GetType().FullName + ", AvalonEdit " + typeof(TextEditor).Assembly.GetName().Version + " at " + typeof(TextEditor).Assembly.Location);
            safe("highlighting definition is C#", () => (Editor.SyntaxHighlighting?.Name == "C#" ? "" : "FAIL ") + Editor.SyntaxHighlighting?.Name);
            safe("500-line script loaded", () => (Editor.Document.LineCount == 500 ? "" : "FAIL ") + Editor.Document.LineCount + " lines, " + Editor.Document.TextLength + " chars");
            safe("scroll to line 400 (layout may not run while minimized)", () => { Editor.ScrollToLine(400); return "VerticalOffset=" + Editor.VerticalOffset + ", ExtentHeight=" + Editor.ExtentHeight; });
            string edited = null;
            safe("set text programmatically + read back", () =>
            {
                edited = "// edited by self-test\n" + Editor.Text.Replace("Big", "Edited");
                Editor.Text = edited;
                return (Editor.Text == edited ? "" : "FAIL ") + "len " + Editor.Text.Length;
            });
            safe("Save command path (the Ctrl+S command) writes the opened file", () =>
            {
                Directory.CreateDirectory(Path.GetDirectoryName(saveFile));
                FilePath = saveFile;
                if (File.Exists(saveFile)) File.Delete(saveFile);
                SaveCommand.Execute(null);
                var onDisk = File.Exists(saveFile) ? File.ReadAllText(saveFile) : null;
                return (onDisk == edited ? "" : "FAIL ") + saveFile + " (" + (onDisk?.Length ?? -1) + " chars)";
            });
            safe("Ctrl+S is bound on the editor", () =>
            {
                var kb = Editor.InputBindings.OfType<KeyBinding>().FirstOrDefault(b => b.Key == Key.S && b.Modifiers == System.Windows.Input.ModifierKeys.Control);
                return (kb != null && kb.Command == SaveCommand ? "" : "FAIL ") + "KeyBinding Ctrl+S -> SaveCommand";
            });
            safe("search panel installed (Ctrl+F)", () => (Search != null ? "" : "FAIL ") + "SearchPanel.Install ok; ApplicationCommands.Find handled by the panel");
            safe("undo / redo through the document stack", () =>
            {
                var before = Editor.Text;
                Editor.Document.Insert(0, "// undo me\n");
                var changed = Editor.Text;
                var canUndo = Editor.CanUndo;
                Editor.Undo(); var afterUndo = Editor.Text;
                var canRedo = Editor.CanRedo;
                Editor.Redo(); var afterRedo = Editor.Text;
                var ok = canUndo && afterUndo == before && canRedo && afterRedo == changed;
                Editor.Undo();
                return (ok ? "" : "FAIL ") + "canUndo=" + canUndo + " undoRestores=" + (afterUndo == before) + " canRedo=" + canRedo + " redoRestores=" + (afterRedo == changed);
            });
            safe("Tab / Shift+Tab commands indent and unindent a selection", () =>
            {
                Editor.Text = "a\nb\nc";
                Editor.Select(0, Editor.Text.Length);
                EditingCommands.TabForward.Execute(null, Editor.TextArea);
                var indented = Editor.Text;
                EditingCommands.TabBackward.Execute(null, Editor.TextArea);
                var back = Editor.Text;
                var ok = indented.Split('\n').All(x => x.StartsWith("\t") || x.StartsWith(" ")) && back == "a\nb\nc";
                return (ok ? "" : "FAIL ") + "indented=" + indented.Replace("\n", "\\n").Replace("\t", "\\t") + " back=" + back.Replace("\n", "\\n");
            });
            safe("keyboard routing setup (recorded, not asserted)", () =>
            {
                var src = System.Windows.PresentationSource.FromVisual(Editor);
                return "IShortcutReceiver wired on XrmRunControl=" + typeof(XrmToolBox.Extensibility.Interfaces.IShortcutReceiver).IsAssignableFrom(typeof(XrmRunControl)) +
                    "; ElementHost.TabStop=" + TabStop + "; Editor.Focusable=" + Editor.Focusable + "; TextArea.Focusable=" + Editor.TextArea.Focusable +
                    "; TextArea.IsTabStop=" + Editor.TextArea.IsTabStop + "; TextArea.AcceptsTab(default)=true; ElementHost handle created=" + IsHandleCreated +
                    "; PresentationSource=" + (src?.GetType().Name ?? "null") +
                    "; ElementHost.Parent=" + Parent?.GetType().Name + "; top-level=" + FindForm()?.GetType().Name;
            });
            return res;
        }
    }
}
