using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using XrmRun.Core;

namespace XrmRun.Plugin
{
    public static partial class SelfTest
    {
        // Scenario "uiclicks" (scripts/dev/run-xtb-selftest.ps1 -Scenario uiclicks, spec 10.10), with XRMRUN_UI_TIMING=1: XrmToolBox's
        // window restored without taking focus (no input sent), then, with two script tabs open and again with six, four rounds of
        // clicks done by code through the handlers a click reaches: the Run menu, the history's right-click menu, the connection and
        // Scenario dropdowns, each side pane tab, each script tab, an Explorer click on an open script, a run history click, an Explorer
        // connection click, the Settings window (shown, without focus) and each pane's splitter (spec 10.1: a drag of 6 moves, its drop
        // 40 px further timed alone, a fold and an unfold by its chevron, through mouse messages sent to its own window). Each action is timed from the call to its repaint and the
        // UI thread's queue being empty; the first round is the first use, the median of the other three the warm time. A warm time
        // over 100 ms fails; a dropdown's counts from a plain Windows dropdown's, timed beside it (Windows' slide animation, 150-200 ms
        // on the UI thread when it is on, is not XrmRun's); a new tab, built anew each time, fails over 150 ms, and
        // the first Policy tab show over 300 ms. Then: a slow handler and a stall in it, a stall outside XrmRun, the header and first uses in the trace,
        // Copy traces in the Settings window (the clipboard replaced), and no connection name, URL, script text or user in the trace.
        // slowclick: the side pane's tab switch handler sleeps 200 ms (its warm time FAILS).
        const int WarmLimitMs = 100, Rounds = 4;
        const string PlantedScriptText = "PlantedScriptText_UiClicks_7f3a";

        static async Task<List<Dictionary<string, object>>> UiClicksScenario(XrmRunControl control)
        {
            var checks = new List<Dictionary<string, object>>();
            void Check(string name, bool ok, object detail) => checks.Add(new Dictionary<string, object> { { "check", name }, { "ok", ok }, { "detail", detail } });
            Check("traces on, file made", DebugTraces.On && DebugTraces.FilePath != null && File.Exists(DebugTraces.FilePath), DebugTraces.FilePath);

            var repo = SelfTestRepo();
            control.RepoRoot = null; // the Explorer lets go of the folder it watches
            if (Directory.Exists(repo)) Directory.Delete(repo, true);
            var scripts = Path.Combine(repo, "scripts");
            Directory.CreateDirectory(scripts);
            control.Settings.ScriptsRoot = string.Empty;
            control.RepoRoot = repo;
            var files = Enumerable.Range(1, 6).Select(i =>
            {
                var path = Path.Combine(scripts, "Click" + i + ".cs");
                File.WriteAllText(path, ClickScriptText(i));
                return path;
            }).ToList();
            Extra["uiclicksIdle"] = await WaitForQuietUi();
            ShowForPictures(control);
            foreach (var pane in AllPanes) control.OnSplitter(pane, SplitterAction.Reset, 0); // the default layout, whatever was saved

            // One run of Click1, so its run history has a row to click and to right-click.
            control.OpenFile(files[0]);
            var first = control.Active;
            await WaitFor(() => control.ParamsTab.ScenarioItems.Count == 3, 10000);
            await first.RunAsync();
            await WaitFor(() => control.Explorer.HistoryEntries.Count >= 1, 10000);
            control.OpenFile(files[1]);
            await WaitFor(() => control.ParamsTab.ScenarioItems.Count == 3, 10000);

            var timings = new List<Dictionary<string, object>>();
            var gap = new UiGap();
            await gap.Watch(ClickRounds(control, files, timings));
            var tooSlow = timings.Where(t => !(bool)t["ok"]).Select(t => t["phase"] + " " + t["action"] + " " + t["warmMs"] + " ms").ToList();
            Check("every warm action within " + WarmLimitMs + " ms (" + BuildLimitMs + " ms for a new tab)", timings.Count > 0 && tooSlow.Count == 0, tooSlow.Count == 0 ? timings.Count + " actions" : string.Join("; ", tooSlow));
            var firstPolicy = timings.FirstOrDefault(t => (string)t["phase"] == "2 tabs" && (string)t["action"] == "side pane Policy");
            Check("first Policy tab show within " + FirstPolicyLimitMs + " ms", firstPolicy != null && (long)firstPolicy["firstMs"] <= FirstPolicyLimitMs, firstPolicy?["firstMs"] + " ms");
            Extra["uiclicksActions"] = timings;
            Extra["uiclicksStalls"] = gap.Stalls.Select(s => new Dictionary<string, object>
            {
                { "atMs", s["atMs"] }, { "gapMs", s["gapMs"] }, { "inXrmRun", s["inXrmRun"] }, { "xrmRunFrame", s["xrmRunFrame"] },
                { "frames", (s["frames"] as List<string>)?.Take(20).ToList() }
            }).ToList();

            // A wrapped handler of 150 ms: its line, and the watchdog's stall in it. Then 150 ms of unwrapped work: a stall outside XrmRun.
            DebugTraces.Wrap("self-test probe", () => Thread.Sleep(150))();
            await Task.Delay(300);
            control.BeginInvoke((Action)(() => Thread.Sleep(150)));
            await Task.Delay(400);
            var lines = (DebugTraces.SessionText(control.Tabs.Count) ?? "").Split(new[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries).ToList();
            Extra["uiclicksTrace"] = lines;
            Check("slow handler and its stall traced", lines.Any(l => l.Contains(" · handler · self-test probe · ")) && lines.Any(l => l.Contains(" · stall · in self-test probe · ")),
                string.Join(" | ", lines.Where(l => l.Contains("self-test probe"))));
            Check("stall outside XrmRun traced", lines.Any(l => l.Contains(" · stall · outside XrmRun · ")), lines.Count(l => l.Contains("outside XrmRun")) + " line(s)");
            var header = lines.TakeWhile(l => !l.StartsWith("Lines: ", StringComparison.Ordinal)).ToList();
            Check("header", header.Count == 7 && header[0].StartsWith("XrmRun debug traces · started ", StringComparison.Ordinal)
                && header.Any(l => l.StartsWith("Windows animations ", StringComparison.Ordinal))
                && header.Any(l => l.StartsWith("XrmRun 1.", StringComparison.Ordinal) && (l.EndsWith(" Debug build", StringComparison.Ordinal) || l.EndsWith(" Release build", StringComparison.Ordinal)))
                && header.Any(l => l.StartsWith("XrmToolBox 1.", StringComparison.Ordinal)) && header.Any(l => l.StartsWith("Windows 10.0.", StringComparison.Ordinal))
                && header.Any(l => l.StartsWith("Screen scaling ", StringComparison.Ordinal) && !l.Contains("unknown")) && header.Any(l => l.StartsWith("Script tabs open ", StringComparison.Ordinal)),
                string.Join(" | ", header));
            Check("first uses traced", new[] { "first script tab (AvalonEdit, WPF)", "Roslyn, first read", "first compile" }.All(part => lines.Any(l => l.Contains(" · first use · " + part))),
                string.Join(" | ", lines.Where(l => l.Contains(" · first use · "))));

            // Copy traces, the clipboard replaced; the file holds the same lines.
            var copied = new List<string>();
            string copiedLine = null;
            await WithSettings(control, dialog =>
            {
                dialog.CopyToClipboard = copied.Add;
                dialog.CopyTraces();
                copiedLine = dialog.TracesCopiedShown;
            });
            string fileText;
            using (var reader = new StreamReader(new FileStream(DebugTraces.FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))) fileText = reader.ReadToEnd();
            var copiedText = copied.FirstOrDefault() ?? "";
            Check("Copy traces", copied.Count == 1 && copiedLine == "Traces copied." && copiedText.StartsWith(header.FirstOrDefault() ?? "?", StringComparison.Ordinal)
                && copiedText.Contains("self-test probe") && fileText.StartsWith(header.FirstOrDefault() ?? "?", StringComparison.Ordinal) && fileText.Contains("self-test probe"),
                "[" + copiedLine + "], " + copiedText.Length + " chars copied, file " + fileText.Length + " chars");

            // Nothing private: the connection's name and URL, the scripts' text and folder, the user.
            var connection = control.Active.Connection;
            var planted = new[] { connection.Name, connection.Url, PlantedScriptText, "Click1.cs", repo, Environment.UserName, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) }
                .Where(p => !string.IsNullOrEmpty(p) && p.Length >= 3).ToList();
            var leaked = planted.Where(p => copiedText.IndexOf(p, StringComparison.OrdinalIgnoreCase) >= 0 || fileText.IndexOf(p, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            Check("nothing private in the trace", leaked.Count == 0 && planted.Count >= 6, leaked.Count == 0 ? planted.Count + " planted texts absent" : "found: " + string.Join(", ", leaked));
            return checks;
        }

        static string ClickScriptText(int number) => "using XrmRun;\n// " + PlantedScriptText + ": never in a trace\n"
            + "[Scenario(\"Outlook\", \"Target=Outlook\")]\n[Scenario(\"Teams\", \"Target=Teams\")]\n"
            + "public class Click" + number + " : IScript\n{\n" + TargetDev
            + "    const string Target = \"SharePoint\"; // @param options=SharePoint|Outlook|Teams\n"
            + "    const int TimeoutSec = 120; // @param min=10 max=600\n"
            + "    [Step(1, \"Find\")] public void Find(Ctx ctx) { ctx.Log(\"target \", Target); }\n"
            + "    [Step(2, \"Check\")] public void Check(Ctx ctx) { ctx.Expect(TimeoutSec > 0, \"a timeout\"); }\n}\n";

        // The rounds, with two tabs open, then six (the four more opened by an Explorer click, timed too).
        static async Task ClickRounds(XrmRunControl control, List<string> files, List<Dictionary<string, object>> timings)
        {
            var times = new Dictionary<(string Phase, string Action), List<long>>();
            async Task Time(string phase, string action, Action act, Action undo = null)
            {
                var took = Stopwatch.StartNew();
                act();
                await Settle(control);
                var ms = took.ElapsedMilliseconds;
                if (undo != null)
                {
                    undo();
                    await Settle(control);
                }
                if (!times.TryGetValue((phase, action), out var list)) times[(phase, action)] = list = new List<long>();
                list.Add(ms);
                await Task.Delay(40);
            }
            var explorer = control.Explorer;
            // A plain Windows dropdown that is no XrmRun control: what opening any dropdown costs on this machine (its slide animation
            // runs on the UI thread). XrmRun's dropdowns are checked against it.
            var reference = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 80, Location = new System.Drawing.Point(300, 0) };
            reference.Items.AddRange(new object[] { "One", "Two", "Three" });
            control.Controls.Add(reference);
            reference.BringToFront();
            foreach (var phase in new[] { "2 tabs", "6 tabs" })
            {
                if (phase == "6 tabs")
                    foreach (var file in files.Skip(2))
                        await Time(phase, NewTabAction, () => explorer.ClickScript("scripts\\" + Path.GetFileName(file)));
                var tabs = control.Tabs;
                for (var round = 0; round < Rounds; round++)
                {
                    control.ShowTab(tabs[0]);
                    await Settle(control);
                    await Time(phase, "Run menu", () => control.RunButton.ShowDropDown(), () => control.RunButton.HideDropDown());
                    await Time(phase, "run history right-click menu", () => explorer.ShowHistoryMenu(0), () => explorer.HistoryMenu.Close());
                    await Time(phase, ReferenceDropdown, () => reference.DroppedDown = true, () => reference.DroppedDown = false);
                    await Time(phase, "connection dropdown", () => control.Active.ConnectionBox.DroppedDown = true, () => control.Active.ConnectionBox.DroppedDown = false);
                    foreach (var side in new[] { "Steps", "Policy", PolicyLabels.ApisTab, "Params" }) await Time(phase, "side pane " + side, () => control.SelectSideTab(side));
                    await Time(phase, "Scenario dropdown", () => control.ParamsTab.ScenarioBox.DroppedDown = true, () => control.ParamsTab.ScenarioBox.DroppedDown = false);
                    await Time(phase, "run history click", () => explorer.ClickHistory(0));
                    await Time(phase, "Explorer connection click", () => explorer.ClickConnection(0));
                    foreach (var tab in tabs.Skip(1).Concat(new[] { tabs[0] })) await Time(phase, "script tab switch", () => control.ShowTab(tab));
                    await Time(phase, "Explorer click on an open script", () => explorer.ClickScript("scripts\\" + Path.GetFileName(files[1])));
                    // Spec 10.1: each pane's splitter dragged (6 moves, each painted: only the line moves), dropped 40 px further (the
                    // panes resize once), folded and unfolded by its chevron.
                    foreach (var splitter in new[] { control.ExplorerSplitter, control.Active.SideSplitter, control.Active.LogSplitter })
                    {
                        var name = splitter.Pane == ResizablePane.Explorer ? "Explorer" : splitter.Pane == ResizablePane.SidePane ? "side pane" : "log";
                        await Time(phase, name + " splitter drag, 6 moves", () => DragSplitter(splitter, 40, drop: false), () => ReleaseSplitter(splitter));
                        // The drop alone (the press and moves before it, untimed): the panes and the editor resize once.
                        DragSplitter(splitter, 40, drop: false);
                        await Time(phase, name + " splitter drop", () => DropSplitter(splitter, 40), () => DragSplitter(splitter, -40, drop: true));
                        await Time(phase, name + " fold", () => ClickChevron(splitter));
                        await Time(phase, name + " unfold", () => ClickChevron(splitter));
                    }
                    await TimeSettings(control, phase, times);
                }
            }
            control.Controls.Remove(reference);
            reference.Dispose();
            long Warm(List<long> all, out long firstMs)
            {
                // The first round's times are the first use; with several per round (script tabs), its slowest.
                var perRound = Math.Max(1, all.Count / Rounds);
                firstMs = all.Take(perRound).Max();
                var warm = all.Skip(perRound).OrderBy(t => t).ToList();
                return warm.Count == 0 ? firstMs : warm[warm.Count / 2];
            }
            foreach (var entry in times)
            {
                var warmMs = Warm(entry.Value, out var firstMs);
                // A dropdown counts from what the plain one takes: the animation is Windows'.
                var dropdown = entry.Key.Action.EndsWith(" dropdown", StringComparison.Ordinal) && entry.Key.Action != ReferenceDropdown;
                var overMs = dropdown ? warmMs - Warm(times[(entry.Key.Phase, ReferenceDropdown)], out _) : warmMs;
                timings.Add(new Dictionary<string, object>
                {
                    { "phase", entry.Key.Phase }, { "action", entry.Key.Action }, { "firstMs", firstMs }, { "warmMs", warmMs }, { "maxMs", entry.Value.Max() },
                    { "times", entry.Value }, { "overReferenceMs", dropdown ? (object)overMs : null },
                    { "ok", entry.Key.Action == ReferenceDropdown || overMs <= (BuildActions.Contains(entry.Key.Action) ? BuildLimitMs : WarmLimitMs) }
                });
            }
        }

        const string ReferenceDropdown = "plain Windows dropdown (reference)";

        // A new script tab is built each time, so no time of it is warm: it fails over 150 ms. Measured 2026-12-02 (Debug and Release,
        // 150 % DPI-unaware): 98-110 ms, about half of it adding its page, which makes the editor's WPF host and the log's windows
        // (ADR-0002), the rest its constructor, first paint and the side pane's first fill. The Settings window, built once and shown
        // again (25-35 ms warm), has the 100 ms limit.
        static readonly HashSet<string> BuildActions = new HashSet<string> { NewTabAction };
        const string SettingsAction = "Settings window", NewTabAction = "Explorer click opening a new tab";
        const int BuildLimitMs = 150;
        // The Policy tab's first show (its pane made ahead while the tab was shown, laid out at the first show) fails over 300 ms.
        const int FirstPolicyLimitMs = 300;

        // The Settings window through the toolbar button's click, shown without focus: from the click to its first paint, then closed.
        static async Task TimeSettings(XrmRunControl control, string phase, Dictionary<(string Phase, string Action), List<long>> times)
        {
            long shownMs = -1;
            var took = Stopwatch.StartNew();
            control.AnswerSettingsDialog = async dialog =>
            {
                var shown = new TaskCompletionSource<bool>();
                Action opened = () => shown.TrySetResult(true);
                dialog.Opened += opened;
                dialog.ShowWithoutFocus = true;
                if (dialog.Owner == null) dialog.Show(control.FindForm());
                else dialog.Show(); // the window kept from the last time keeps its owner
                await shown.Task;
                dialog.Opened -= opened;
                await Settle(control);
                shownMs = took.ElapsedMilliseconds;
                dialog.Close();
            };
            try
            {
                control.ToolbarButton(SettingsLabels.Window).PerformClick();
                await WaitFor(() => shownMs >= 0, 10000);
            }
            finally { control.AnswerSettingsDialog = null; }
            await Settle(control);
            if (!times.TryGetValue((phase, SettingsAction), out var list)) times[(phase, SettingsAction)] = list = new List<long>();
            list.Add(shownMs);
            await Task.Delay(40);
        }

        // What the click changed is painted now (every window of the UI thread: the tool, its menus and dropdown lists), the work it
        // posted to the UI thread has run, and what that changed is painted too.
        static async Task Settle(XrmRunControl control)
        {
            PaintNow();
            var posted = new TaskCompletionSource<bool>();
            control.BeginInvoke((Action)(() => posted.TrySetResult(true)));
            await posted.Task;
            PaintNow();
        }

        static void PaintNow()
        {
            EnumThreadWindows(GetCurrentThreadId(), (window, _) =>
            {
                if (IsWindowVisible(window)) RedrawWindow(window, IntPtr.Zero, IntPtr.Zero, RdwUpdateNow | RdwAllChildren);
                return true;
            }, IntPtr.Zero);
        }

        const uint RdwUpdateNow = 0x0100, RdwAllChildren = 0x0080;
        delegate bool ThreadWindowProc(IntPtr window, IntPtr data);
        [DllImport("user32.dll")] static extern bool EnumThreadWindows(uint threadId, ThreadWindowProc callback, IntPtr data);
        [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
        [DllImport("user32.dll")] static extern bool RedrawWindow(IntPtr window, IntPtr update, IntPtr region, uint flags);
    }
}
