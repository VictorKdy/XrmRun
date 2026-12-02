using System;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;
using System.Windows.Input;

namespace XrmRun.Plugin
{
    // Key routing rule for an AvalonEdit editor hosted in an ElementHost inside XrmToolBox (ADR-0002):
    //  - keys the editor owns (typing, navigation, Ctrl+S/F/Z/Y/C/V/X/A, AltGr combinations) never reach XrmToolBox;
    //  - every other Ctrl/Alt combination (Ctrl+Shift+C = Connect, Alt+...) is forwarded to XrmToolBox's main form,
    //    whose KeyPreview handlers (NewForm_KeyDown) never see keys typed into a WPF child.
    public static class KeyRouting
    {
        // XRMRUN_NO_KEYROUTING=1 turns the routing off, to record what XrmToolBox does without it (self-test "before" run).
        public static readonly bool Enabled = Environment.GetEnvironmentVariable("XRMRUN_NO_KEYROUTING") != "1";

        static readonly Key[] CtrlOwned =
        {
            Key.A, Key.C, Key.V, Key.X, Key.Z, Key.Y, Key.F, Key.S, Key.H, Key.D, Key.G, Key.K, Key.L, Key.U,
            Key.Home, Key.End, Key.Left, Key.Right, Key.Up, Key.Down, Key.PageUp, Key.PageDown, Key.Back, Key.Delete,
            Key.Insert, Key.Enter, Key.Tab, Key.Space, Key.Oem2
        };
        // Ctrl+Shift+<these> stays with the editor (selection, redo); Ctrl+Shift+<any other letter> is XrmToolBox's.
        static readonly Key[] CtrlShiftOwned =
        {
            Key.Z, Key.Home, Key.End, Key.Left, Key.Right, Key.Up, Key.Down, Key.PageUp, Key.PageDown, Key.Insert, Key.Delete, Key.Back, Key.Enter, Key.Tab
        };

        public static bool IsEditorOwned(Key key, ModifierKeys mods)
        {
            var ctrl = (mods & ModifierKeys.Control) != 0;
            var alt = (mods & ModifierKeys.Alt) != 0;
            var shift = (mods & ModifierKeys.Shift) != 0;
            if (ctrl && alt) return true;                 // AltGr: typing characters such as @ { [ on a French keyboard
            if (alt) return false;                        // Alt+...: XrmToolBox menus and window commands
            if (!ctrl) return true;                       // plain and Shift keys: typing, navigation, F3, Esc
            return shift ? CtrlShiftOwned.Contains(key) : CtrlOwned.Contains(key);
        }

        public static bool IsEditorOwned(Keys keyData)
        {
            var mods = ModifierKeys.None;
            if ((keyData & Keys.Control) != 0) mods |= ModifierKeys.Control;
            if ((keyData & Keys.Alt) != 0) mods |= ModifierKeys.Alt;
            if ((keyData & Keys.Shift) != 0) mods |= ModifierKeys.Shift;
            return IsEditorOwned(KeyInterop.KeyFromVirtualKey((int)(keyData & Keys.KeyCode)), mods);
        }

        public static Keys ToWinForms(Key key, ModifierKeys mods)
        {
            var k = (Keys)KeyInterop.VirtualKeyFromKey(key);
            if ((mods & ModifierKeys.Control) != 0) k |= Keys.Control;
            if ((mods & ModifierKeys.Alt) != 0) k |= Keys.Alt;
            if ((mods & ModifierKeys.Shift) != 0) k |= Keys.Shift;
            return k;
        }

        // XrmToolBox's main form ("NewForm"); its KeyDown handler opens Connect on Ctrl+Shift+C and feeds IShortcutReceiver.
        public static Form MainForm() =>
            Application.OpenForms.Cast<Form>().FirstOrDefault(f => f.GetType().Name == "NewForm") ?? Application.OpenForms.Cast<Form>().FirstOrDefault(f => f.KeyPreview);

        // Raises the form's KeyDown / KeyUp as if the key had been typed into a WinForms child (KeyPreview path).
        // Posted to the form's message queue so a modal dialog (Connect) does not block the WPF key handler.
        public static bool Forward(Keys keyData, bool down)
        {
            var form = MainForm();
            if (form == null || form.IsDisposed) return false;
            var m = typeof(Control).GetMethod(down ? "OnKeyDown" : "OnKeyUp", BindingFlags.Instance | BindingFlags.NonPublic);
            form.BeginInvoke((Action)(() => m.Invoke(form, new object[] { new System.Windows.Forms.KeyEventArgs(keyData) })));
            return true;
        }
    }
}
