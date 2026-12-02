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

namespace XrmRun.Spike
{
    sealed class DelegateCommand : ICommand
    {
        readonly Action _run;
        public DelegateCommand(Action run) { _run = run; }
        public event EventHandler CanExecuteChanged { add { } remove { } }
        public bool CanExecute(object parameter) => true;
        public void Execute(object parameter) => _run();
    }

    // Spec 10.4: AvalonEdit with C# highlighting in an ElementHost. Save (button and Ctrl+S) writes to a git-ignored folder.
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
        public static string SaveFolder => Path.Combine(SelfTest.AppRoot(), "spike-editor");
        public static string SavePath => Path.Combine(SaveFolder, "script.cs");
        public event Action<string> Saved;

        public EditorPane()
        {
            Dock = DockStyle.Fill;
            Child = Editor;
            Editor.SyntaxHighlighting = HighlightingManager.Instance.GetDefinition("C#");
            Search = SearchPanel.Install(Editor); // Ctrl+F
            SaveCommand = new DelegateCommand(() => Save());
            Editor.InputBindings.Add(new KeyBinding(SaveCommand, Key.S, System.Windows.Input.ModifierKeys.Control));
            Editor.Text = BigScript(500);
            Editor.PreviewKeyDown += (s, e) => OnWpfKey(e, true);
            Editor.PreviewKeyUp += (s, e) => OnWpfKey(e, false);
            // handledEventsToo: after the editor has had its turn, mark every owned key handled so it never bubbles to WinForms.
            Editor.AddHandler(System.Windows.UIElement.KeyDownEvent, new System.Windows.Input.KeyEventHandler(OnOwnedKeyAfter), true);
            Editor.AddHandler(System.Windows.UIElement.KeyUpEvent, new System.Windows.Input.KeyEventHandler(OnOwnedKeyAfter), true);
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

        public string Save()
        {
            Directory.CreateDirectory(SaveFolder);
            File.WriteAllText(SavePath, Editor.Text, new UTF8Encoding(false));
            Saved?.Invoke(SavePath);
            return SavePath;
        }

        // A valid IScript of exactly `lines` lines, so "Compile & run" works on it and there is something to scroll.
        public static string BigScript(int lines)
        {
            var l = new List<string>
            {
                "using System;", "using XrmRun.Spike;", "", "public class Big : IScript", "{",
                "    public void Run(Action<string> log)", "    {", "        log(\"Big script, sum of squares = \" + Squares());", "    }", "",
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
        public List<Dictionary<string, object>> SelfCheck()
        {
            var res = new List<Dictionary<string, object>>();
            Action<string, bool, string> add = (n, ok, d) => res.Add(new Dictionary<string, object> { { "check", n }, { "ok", ok }, { "detail", d } });
            Func<string, Func<string>, bool> safe = (n, f) =>
            {
                try { var d = f(); add(n, d == null || !d.StartsWith("FAIL"), d ?? ""); return true; }
                catch (Exception ex) { add(n, false, "exception: " + ex.GetType().Name + ": " + ex.Message); return false; }
            };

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
            safe("Save command path (the Ctrl+S command) writes the file", () =>
            {
                if (File.Exists(SavePath)) File.Delete(SavePath);
                SaveCommand.Execute(null);
                var onDisk = File.Exists(SavePath) ? File.ReadAllText(SavePath) : null;
                return (onDisk == edited ? "" : "FAIL ") + SavePath + " (" + (onDisk?.Length ?? -1) + " chars)";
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
                return "IShortcutReceiver wired on SpikeControl=" + typeof(XrmToolBox.Extensibility.Interfaces.IShortcutReceiver).IsAssignableFrom(typeof(SpikeControl)) +
                    "; ElementHost.TabStop=" + TabStop + "; Editor.Focusable=" + Editor.Focusable + "; TextArea.Focusable=" + Editor.TextArea.Focusable +
                    "; TextArea.IsTabStop=" + Editor.TextArea.IsTabStop + "; TextArea.AcceptsTab(default)=true; ElementHost handle created=" + IsHandleCreated +
                    "; PresentationSource=" + (src?.GetType().Name ?? "null") +
                    "; ElementHost.Parent=" + Parent?.GetType().Name + "; top-level=" + FindForm()?.GetType().Name;
            });
            return res;
        }
    }
}
