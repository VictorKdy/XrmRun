using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Windows.Input;

namespace XrmRun.Plugin
{
    // Self-test of the key routing without global input: WM_KEYDOWN/WM_KEYUP are POSTED to the editor's own window handle
    // (the HwndSource inside the ElementHost), so they travel through XrmToolBox's real message loop (WinForms
    // PreProcessMessage, then WPF). The modifier state is set on this thread with SetKeyboardState, because posted messages
    // carry none. Nothing goes through SendInput, the mouse or another process.
    public static class KeyTest
    {
        [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, uint m, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] static extern bool GetKeyboardState(byte[] s);
        [DllImport("user32.dll")] static extern bool SetKeyboardState(byte[] s);
        [DllImport("user32.dll")] static extern uint MapVirtualKey(uint code, uint type);
        [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);
        [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc p, IntPtr l);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll", CharSet = CharSet.Auto)] static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
        [DllImport("user32.dll", CharSet = CharSet.Auto)] static extern int GetClassName(IntPtr h, StringBuilder s, int n);
        delegate bool EnumProc(IntPtr h, IntPtr l);

        static Dictionary<IntPtr, string> TopWindows()
        {
            var d = new Dictionary<IntPtr, string>();
            var pid = (uint)System.Diagnostics.Process.GetCurrentProcess().Id;
            EnumWindows((h, l) =>
            {
                uint p; GetWindowThreadProcessId(h, out p);
                if (p == pid && IsWindowVisible(h))
                {
                    var t = new StringBuilder(256); GetWindowText(h, t, 256);
                    var c = new StringBuilder(64); GetClassName(h, c, 64);
                    d[h] = "[" + t + "] class " + (c.ToString().StartsWith("WindowsForms10") ? "WindowsForms10…" : c.ToString());
                }
                return true;
            }, IntPtr.Zero);
            return d;
        }

        static void SetMods(bool ctrl, bool shift, bool alt)
        {
            var s = new byte[256];
            GetKeyboardState(s);
            Action<int, bool> set = (vk, on) => s[vk] = (byte)(on ? (s[vk] | 0x80) : (s[vk] & ~0x80));
            set(0x11, ctrl); set(0xA2, ctrl); set(0x10, shift); set(0xA0, shift); set(0x12, alt); set(0xA4, alt);
            SetKeyboardState(s);
        }

        static async Task Press(IntPtr hwnd, Keys vk, bool ctrl, bool shift, bool alt)
        {
            SetMods(ctrl, shift, alt);
            var sc = MapVirtualKey((uint)vk, 0);
            var down = (IntPtr)(1 | (sc << 16) | (alt ? 1 << 29 : 0));
            var up = (IntPtr)(1 | (sc << 16) | (alt ? 1 << 29 : 0) | (1 << 30) | unchecked((int)0x80000000));
            PostMessage(hwnd, alt ? 0x104u : 0x100u, (IntPtr)(int)vk, down);
            await Task.Delay(300);
            PostMessage(hwnd, alt ? 0x105u : 0x101u, (IntPtr)(int)vk, up);
            await Task.Delay(300);
            SetMods(false, false, false);
        }

        public static async Task<List<Dictionary<string, object>>> Run(XrmRunControl control, string saveFile)
        {
            var res = new List<Dictionary<string, object>>();
            Action<string, bool, string> add = (n, ok, d) => res.Add(new Dictionary<string, object> { { "check", n }, { "ok", ok }, { "detail", d } });
            try
            {
                var pane = control.Pane;
                var form = KeyRouting.MainForm();
                add("key routing is " + (KeyRouting.Enabled ? "ON" : "OFF (XRMRUN_NO_KEYROUTING=1, baseline run)"), true, "main form: " + form?.GetType().FullName + ", KeyPreview=" + form?.KeyPreview);
                if (form == null) { add("main form found", false, "none"); return res; }
                var src = System.Windows.PresentationSource.FromVisual(pane.Editor) as System.Windows.Interop.HwndSource;
                if (src == null) { add("editor has an HwndSource", false, "null"); return res; }

                ShowWindow(form.Handle, 4); // SW_SHOWNOACTIVATE: the test XrmToolBox starts minimized
                await Task.Delay(800);
                System.Windows.Input.Keyboard.Focus(pane.Editor.TextArea);
                await Task.Delay(300);
                add("editor has WPF keyboard focus", pane.Editor.IsKeyboardFocusWithin, "IsKeyboardFocusWithin=" + pane.Editor.IsKeyboardFocusWithin + ", form.ContainsFocus=" + form.ContainsFocus + ", hwnd=" + src.Handle);

                var formKeys = new List<string>();
                System.Windows.Forms.KeyEventHandler spy = (s, e) => formKeys.Add(e.KeyData.ToString());
                form.KeyDown += spy;
                try
                {
                    // 1. Ctrl+S: editor saves; XrmToolBox gets nothing.
                    pane.FilePath = saveFile;
                    if (File.Exists(saveFile)) File.Delete(saveFile);
                    var calls0 = control.ShortcutCalls; formKeys.Clear(); pane.KeyLog.Clear();
                    var before = TopWindows();
                    await Press(src.Handle, Keys.S, true, false, false);
                    var saved = File.Exists(saveFile);
                    var newWin = TopWindows().Where(kv => !before.ContainsKey(kv.Key)).Select(kv => kv.Value).ToList();
                    add("Ctrl+S: file saved", saved, saveFile);
                    add("Ctrl+S: XrmToolBox main form saw no key, tool got no shortcut call, no new window", formKeys.Count == 0 && control.ShortcutCalls == calls0 && newWin.Count == 0,
                        "form KeyDown: [" + string.Join(", ", formKeys) + "], shortcut calls " + (control.ShortcutCalls - calls0) + ", new windows: [" + string.Join("; ", newWin) + "], log: " + string.Join(" | ", pane.KeyLog));

                    // 2. Ctrl+Shift+Q (unreserved): forwarded to XrmToolBox's KeyDown, which hands it to IShortcutReceiver.
                    calls0 = control.ShortcutCalls; formKeys.Clear(); pane.KeyLog.Clear();
                    await Press(src.Handle, Keys.Q, true, true, false);
                    add("Ctrl+Shift+Q: reaches XrmToolBox (form KeyDown + IShortcutReceiver)", formKeys.Any(k => k.Contains("Q")) && control.ShortcutCalls > calls0,
                        "form KeyDown: [" + string.Join(", ", formKeys) + "], shortcut calls " + (control.ShortcutCalls - calls0) + " (last: " + control.LastShortcut + "), log: " + string.Join(" | ", pane.KeyLog));

                    // 3. Ctrl+Shift+C: Connect opens.
                    calls0 = control.ShortcutCalls; formKeys.Clear(); pane.KeyLog.Clear();
                    before = TopWindows();
                    await Press(src.Handle, Keys.C, true, true, false);
                    Dictionary<IntPtr, string> after = null;
                    for (var i = 0; i < 20; i++)
                    {
                        after = TopWindows();
                        if (after.Keys.Any(h => !before.ContainsKey(h))) break;
                        await Task.Delay(250);
                    }
                    newWin = after.Where(kv => !before.ContainsKey(kv.Key)).Select(kv => kv.Value).ToList();
                    var connectWin = newWin.ToList();
                    foreach (var h in after.Keys.Where(h => !before.ContainsKey(h)).ToList())
                    {
                        PostMessage(h, 0x10, IntPtr.Zero, IntPtr.Zero); // WM_CLOSE
                        PostMessage(h, 0x111, (IntPtr)2, IntPtr.Zero);   // IDCANCEL
                    }
                    await Task.Delay(1500);
                    // XrmToolBox's own KeyDown handler opens Connect modally; the spy (added later) runs when it closes.
                    add("Ctrl+Shift+C: reaches XrmToolBox and Connect opens (a new top-level window)", formKeys.Any(k => k.Contains("C")) && connectWin.Count > 0,
                        "form KeyDown after Connect closed: [" + string.Join(", ", formKeys) + "], new windows: [" + string.Join("; ", connectWin) + "], log: " + string.Join(" | ", pane.KeyLog));
                    add("Connect window dismissed", TopWindows().Keys.All(h => before.ContainsKey(h)), "windows left: " + string.Join("; ", TopWindows().Where(kv => !before.ContainsKey(kv.Key)).Select(kv => kv.Value)));

                    // 4. Plain typing and Ctrl+Z: editor only.
                    calls0 = control.ShortcutCalls; formKeys.Clear(); pane.KeyLog.Clear();
                    pane.Editor.Text = "x"; pane.Editor.CaretOffset = 1;
                    await Press(src.Handle, Keys.A, false, false, false);
                    await Press(src.Handle, Keys.Z, true, false, false);
                    await Press(src.Handle, Keys.Left, false, false, false);
                    add("plain keys and Ctrl+Z stay in the editor", formKeys.Count == 0 && control.ShortcutCalls == calls0,
                        "form KeyDown: [" + string.Join(", ", formKeys) + "], shortcut calls " + (control.ShortcutCalls - calls0) + ", log: " + string.Join(" | ", pane.KeyLog));

                    // 5. Tab / Shift+Tab: stay in the editor (no WinForms focus navigation), insert a tab / unindent.
                    pane.KeyLog.Clear();
                    pane.Editor.Text = "x"; pane.Editor.CaretOffset = 1;
                    System.Windows.Input.Keyboard.Focus(pane.Editor.TextArea);
                    await Task.Delay(200);
                    var activeBefore = form.ActiveControl;
                    await Press(src.Handle, Keys.Tab, false, false, false);
                    add("Tab: inserts a tab and the editor keeps keyboard focus", pane.Editor.Text == "x\t" && pane.Editor.IsKeyboardFocusWithin,
                        "text=" + pane.Editor.Text.Replace("\t", "\\t") + ", IsKeyboardFocusWithin=" + pane.Editor.IsKeyboardFocusWithin + ", form.ActiveControl " + activeBefore?.GetType().Name + " -> " + form.ActiveControl?.GetType().Name + ", log: " + string.Join(" | ", pane.KeyLog));

                    pane.Editor.Text = "\ta\n\tb"; pane.Editor.Select(0, pane.Editor.Text.Length);
                    await Press(src.Handle, Keys.Tab, false, true, false);
                    add("Shift+Tab on a selection: unindents and the editor keeps keyboard focus", pane.Editor.Text == "a\nb" && pane.Editor.IsKeyboardFocusWithin,
                        "text=" + pane.Editor.Text.Replace("\t", "\\t").Replace("\n", "\\n") + ", IsKeyboardFocusWithin=" + pane.Editor.IsKeyboardFocusWithin + ", form.ActiveControl -> " + form.ActiveControl?.GetType().Name);

                    // 6. WinForms preprocessing path called directly (what the message loop runs before dispatch): must NOT consume Tab.
                    foreach (var shift in new[] { false, true })
                    {
                        var keyData = Keys.Tab | (shift ? Keys.Shift : Keys.None);
                        SetMods(false, shift, false);
                        var msg = new Message { HWnd = src.Handle, Msg = 0x100, WParam = (IntPtr)(int)Keys.Tab, LParam = (IntPtr)(1 | (MapVirtualKey((uint)Keys.Tab, 0) << 16)) };
                        var target = Control.FromChildHandle(src.Handle);
                        var consumed = target != null && target.PreProcessMessage(ref msg);
                        var dialogHandled = pane.TestProcessDialogKey(keyData);
                        SetMods(false, false, false);
                        add((shift ? "Shift+Tab" : "Tab") + " WinForms preprocessing (PreProcessMessage + ProcessDialogKey) does not take the key",
                            target != null && !consumed && !dialogHandled && pane.TestIsInputKey(keyData) && pane.Editor.IsKeyboardFocusWithin,
                            "Control.FromChildHandle=" + target?.GetType().Name + ", PreProcessMessage consumed=" + consumed + ", ProcessDialogKey=" + dialogHandled + ", IsInputKey=" + pane.TestIsInputKey(keyData) + ", focus kept=" + pane.Editor.IsKeyboardFocusWithin);
                    }
                }
                finally { form.KeyDown -= spy; }
            }
            catch (Exception ex) { add("key test exception", false, ex.ToString()); }
            return res;
        }
    }
}
