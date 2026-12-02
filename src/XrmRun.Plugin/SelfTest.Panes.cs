using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;
using XrmRun.Core;

namespace XrmRun.Plugin
{
    public static partial class SelfTest
    {
        // Spec 10.1, case "panes" of the run scenario, the window restored without focus (no input sent: mouse and key messages are
        // sent to the splitters' own windows): each pane dragged to a new size, the panes keeping their size until the drop (a line
        // shows where it lands); each folded by its chevron and unfolded by Enter, its size back; the log dragged past half its
        // minimum folds and dragged back out unfolds; an arrow key moves the side pane; a double-click resets the log; another tab
        // shows the same sizes; the layout saved with the settings; a saved size larger than the window shown smaller; with the side
        // pane folded, a run shows its lock bar and status line. The defaults are put back at the end. The alias scenario checks
        // the layout after a restart. panes: a tab shown keeps the sizes it had (the case FAILS).
        static async Task PanesCase(XrmRunControl control, List<Dictionary<string, object>> cases, string repo)
        {
            var check = new Dictionary<string, object> { { "label", "panes" }, { "ok", false }, { "runFolder", new Dictionary<string, object> { { "ok", true } } } };
            cases.Add(check);
            var notes = new List<string>();
            var ok = true;
            void Note(string name, bool passed, string detail)
            {
                notes.Add((passed ? "ok " : "FAIL ") + name + ": " + detail);
                ok &= passed;
            }
            try
            {
                ShowForPictures(control);
                var folder = Path.Combine(repo, "scripts");
                Directory.CreateDirectory(folder);
                string Write(string name)
                {
                    var path = Path.Combine(folder, name + ".cs");
                    File.WriteAllText(path, "using XrmRun;\npublic class " + name + " : IScript\n{\n" + TargetDev
                        + "    [Step(1, \"Wait\")] public void Wait(Ctx ctx) { ctx.Log(\"panes waiting\"); for (var i = 0; i < 20; i++) { ctx.CheckCancel(); System.Threading.Thread.Sleep(50); } }\n}");
                    return path;
                }
                control.OpenFile(Write("PanesAlpha"));
                var alpha = control.Active;
                control.OpenFile(Write("PanesBeta"));
                var beta = control.Active;
                control.ShowTab(alpha);
                foreach (var pane in AllPanes) control.OnSplitter(pane, SplitterAction.Reset, 0);
                await Settle(control);
                var scale = alpha.DeviceDpi / 96.0;
                int Px(int size) => (int)Math.Round(size * scale);
                bool Near(int shown, int size) => Math.Abs(shown - Px(size)) <= 1;
                string Sizes() => "Explorer " + control.ExplorerShown + ", side " + control.Active.PanesShown.Side + ", log " + control.Active.PanesShown.Log;

                // Drags: the Explorer 60 wider, the side pane 60 wider, the log 40 taller. Nothing resizes before the drop.
                var dragged = new List<string>();
                var heldUntilDrop = true;
                foreach (var (splitter, by, expected) in new[] { (control.ExplorerSplitter, 60, 290), (alpha.SideSplitter, 60, 350), (alpha.LogSplitter, 40, 190) })
                {
                    var before = Sizes();
                    var previewed = DragSplitter(splitter, Px(by), drop: false);
                    heldUntilDrop &= before == Sizes() && previewed;
                    ReleaseSplitter(splitter);
                    DragSplitter(splitter, Px(by), drop: true);
                    await Settle(control);
                    dragged.Add(splitter.Pane + " " + control.Panes.OpenSize(splitter.Pane) + (control.Panes.OpenSize(splitter.Pane) == expected ? "" : " (expected " + expected + ")"));
                }
                Note("drag", dragged.All(d => !d.Contains("expected")) && Near(control.ExplorerShown, 290) && Near(alpha.PanesShown.Side, 350) && Near(alpha.PanesShown.Log, 190),
                    string.Join(", ", dragged) + "; shown " + Sizes());
                Note("panes held until the drop, a line shows", heldUntilDrop, "held " + heldUntilDrop);

                // The chevron folds, Enter unfolds: the size comes back.
                var folds = new List<string>();
                foreach (var splitter in new[] { control.ExplorerSplitter, alpha.SideSplitter, alpha.LogSplitter })
                {
                    var open = splitter.Chevron;
                    ClickChevron(splitter);
                    await Settle(control);
                    var foldedShown = Shown(control, splitter.Pane);
                    var folded = splitter.Chevron;
                    PressKey(splitter, Keys.Enter);
                    await Settle(control);
                    folds.Add(splitter.Pane + " " + open + " -> " + foldedShown + " " + folded + " -> " + Shown(control, splitter.Pane) + " " + splitter.Chevron);
                }
                Note("chevron folds, Enter unfolds", string.Join(" | ", folds) == "Explorer ◀ -> 0 ▶ -> " + Px(290) + " ◀ | SidePane ▶ -> 0 ◀ -> " + Px(350) + " ▶ | Log ▼ -> 0 ▲ -> " + Px(190) + " ▼",
                    string.Join(" | ", folds));

                // The log dragged down past half its minimum folds; dragged back up 100 it opens at 100.
                DragSplitter(alpha.LogSplitter, -Px(190 - 30), drop: true);
                await Settle(control);
                var pastMin = control.Panes.IsFolded(ResizablePane.Log) && alpha.PanesShown.Log == 0 && control.Panes.OpenSize(ResizablePane.Log) == 190;
                DragSplitter(alpha.LogSplitter, Px(100), drop: true);
                await Settle(control);
                Note("drag past the minimum folds, back out unfolds", pastMin && !control.Panes.IsFolded(ResizablePane.Log) && Near(alpha.PanesShown.Log, 100), "folded " + pastMin + ", then " + Sizes());

                // An arrow key moves the side pane 20; a double-click resets the log.
                PressKey(alpha.SideSplitter, Keys.Left);
                await Settle(control);
                var arrowed = control.Panes.OpenSize(ResizablePane.SidePane);
                DoubleClickSplitter(alpha.LogSplitter);
                await Settle(control);
                Note("arrow key and double-click", arrowed == 370 && Near(alpha.PanesShown.Log, 150) && control.Panes.OpenSize(ResizablePane.Log) == 150, "side " + arrowed + ", log " + alpha.PanesShown.Log);

                // Another tab shows the same sizes once shown: beta shown once first, so its page has its size already and only the
                // switch itself can bring it the log folded in alpha.
                control.ShowTab(beta);
                await Settle(control);
                control.ShowTab(alpha);
                await Settle(control);
                ClickChevron(alpha.LogSplitter);
                await Settle(control);
                control.ShowTab(beta);
                await Settle(control);
                var inBeta = "side " + beta.PanesShown.Side + ", log " + beta.PanesShown.Log + ", log chevron " + beta.LogSplitter.Chevron;
                Note("another tab shows the same sizes", inBeta == "side " + Px(370) + ", log 0, log chevron ▲", inBeta);
                PressKey(beta.LogSplitter, Keys.Enter);
                await Settle(control);

                // Saved with the settings.
                var saved = control.ReloadSettings().Panes;
                var savedText = saved == null ? "none" : saved.ExplorerWidth + " " + saved.ExplorerFolded + ", " + saved.SidePaneWidth + " " + saved.SidePaneFolded + ", " + saved.LogHeight + " " + saved.LogFolded;
                Note("saved with the settings", savedText == "290 False, 370 False, 150 False", savedText);

                // A saved size larger than the window: shown smaller, the editor keeping its minimum; kept for a larger window.
                control.Panes.SidePaneWidth = 5000;
                control.ShowPanes();
                await Settle(control);
                var clampedTo = beta.PanesShown.Side;
                var editorWidth = beta.Pane.Width;
                Note("a size larger than the window is shown smaller", clampedTo > Px(240) && clampedTo < beta.Width && Math.Abs(editorWidth - Px(PaneLayout.EditorMinWidth)) <= 2 && control.Panes.SidePaneWidth == 5000,
                    "side " + clampedTo + " in a tab of " + beta.Width + ", editor " + editorWidth);
                control.OnSplitter(ResizablePane.SidePane, SplitterAction.Reset, 0);

                // The side pane folded during a run: the lock bar and the status line show where they are.
                ClickChevron(beta.SideSplitter);
                await Settle(control);
                var run = beta.RunAsync();
                var running = await WaitFor(() => beta.LogText.Contains("panes waiting"), LogWaitMs);
                var signals = beta.SignalsShown;
                var sideDuring = beta.PanesShown.Side;
                await run;
                Note("side pane folded, a run shows its lock bar and status line", running && sideDuring == 0 && signals == "connection bar True, lock bar True, status line True"
                    && beta.LastResult?.Status == RunStatus.Success, "side " + sideDuring + ", " + signals + ", " + beta.LastResult?.Status);
            }
            catch (Exception failed)
            {
                Note("exception", false, failed.ToString());
            }
            finally
            {
                foreach (var pane in AllPanes) control.OnSplitter(pane, SplitterAction.Reset, 0);
            }
            check["notes"] = notes;
            check["status"] = string.Join(" | ", notes.Where(n => n.StartsWith("FAIL", StringComparison.Ordinal)));
            check["ok"] = ok;
        }

        static readonly ResizablePane[] AllPanes = { ResizablePane.Explorer, ResizablePane.SidePane, ResizablePane.Log };

        static int Shown(XrmRunControl control, ResizablePane pane) =>
            pane == ResizablePane.Explorer ? control.ExplorerShown : pane == ResizablePane.SidePane ? control.Active.PanesShown.Side : control.Active.PanesShown.Log;

        // A press away from the chevron: near the splitter's start (its top, or its left end).
        static (int X, int Y) GripPoint(PaneSplitter splitter) => splitter.Dock == DockStyle.Bottom ? (6, splitter.Height / 2) : (splitter.Width / 2, 6);

        /// <summary>
        /// Presses the splitter, moves it <paramref name="by"/> pixels the way that grows its pane in 6 moves (each painted), then
        /// drops it, or leaves it pressed. True when the line showed where it lands meanwhile.
        /// </summary>
        static bool DragSplitter(PaneSplitter splitter, int by, bool drop)
        {
            var (x, y) = GripPoint(splitter);
            var sign = splitter.Dock == DockStyle.Left ? 1 : -1;
            Send(splitter, WmLButtonDown, MkLButton, x, y);
            var previewed = true;
            for (var move = 1; move <= 6; move++)
            {
                var d = sign * by * move / 6;
                if (splitter.Dock == DockStyle.Bottom) Send(splitter, WmMouseMove, MkLButton, x, y + d);
                else Send(splitter, WmMouseMove, MkLButton, x + d, y);
                PaintNow();
                previewed &= !splitter.PreviewBounds.IsEmpty;
            }
            if (drop) DropSplitter(splitter, by);
            return previewed;
        }

        /// <summary>Drops a splitter pressed and moved <paramref name="by"/> pixels (<see cref="DragSplitter"/>): the panes resize.</summary>
        static void DropSplitter(PaneSplitter splitter, int by)
        {
            var (x, y) = GripPoint(splitter);
            var d = (splitter.Dock == DockStyle.Left ? 1 : -1) * by;
            if (splitter.Dock == DockStyle.Bottom) Send(splitter, WmLButtonUp, 0, x, y + d);
            else Send(splitter, WmLButtonUp, 0, x + d, y);
        }

        // The capture taken away mid-drag (another window took the mouse): the drag is dropped, nothing resized.
        static void ReleaseSplitter(PaneSplitter splitter) => splitter.Capture = false;

        static void ClickChevron(PaneSplitter splitter)
        {
            Send(splitter, WmLButtonDown, MkLButton, splitter.Width / 2, splitter.Height / 2);
            Send(splitter, WmLButtonUp, 0, splitter.Width / 2, splitter.Height / 2);
        }

        static void DoubleClickSplitter(PaneSplitter splitter)
        {
            var (x, y) = GripPoint(splitter);
            Send(splitter, WmLButtonDown, MkLButton, x, y);
            Send(splitter, WmLButtonUp, 0, x, y);
            Send(splitter, WmLButtonDblClk, MkLButton, x, y);
            Send(splitter, WmLButtonUp, 0, x, y);
        }

        static void PressKey(PaneSplitter splitter, Keys key) => SendMessage(splitter.Handle, WmKeyDown, (IntPtr)(int)key, (IntPtr)1);

        static void Send(Control control, uint message, int keys, int x, int y) =>
            SendMessage(control.Handle, message, (IntPtr)keys, (IntPtr)((y << 16) | (x & 0xffff)));

        const uint WmKeyDown = 0x0100, WmMouseMove = 0x0200, WmLButtonDown = 0x0201, WmLButtonUp = 0x0202, WmLButtonDblClk = 0x0203;
        const int MkLButton = 0x0001;
        [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
    }
}
