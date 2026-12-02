using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Xrm.Sdk;
using XrmRun.Core;

namespace XrmRun.Plugin
{
    public static partial class SelfTest
    {
        // Scenario "screenshots" (scripts/dev/run-xtb-selftest.ps1 -Scenario screenshots): the README's pictures, taken from the test
        // copy with the fake service and made-up data. The script copies the samples into a repo folder whose path names no user
        // (XRMRUN_SCREENSHOT_REPO), since the log's first line shows the run folder in full. Each picture is the XrmToolBox window,
        // restored without taking focus (no input sent) and printed by Windows (PrintWindow, the WPF editor included), saved to
        // selftest\screenshots\<name>.png only when the state is the one wanted and no text shown names the user or their folder.
        // xrmrun-main: MigrateAccounts after its dry run, Params tab, bridge listening. xrmrun-agent-run: a bridge run of the Outbox
        // sample with DryRun off, polling for the flow's child that never comes on the fake (lock bar, Steps, tag-colour dot and link).
        // xrmrun-policy: the Policy tab of the fake Dev connection.
        static async Task<List<Dictionary<string, object>>> ScreenshotScenario(XrmRunControl control)
        {
            var checks = new List<Dictionary<string, object>>();
            void Check(string name, bool ok, object detail) => checks.Add(new Dictionary<string, object> { { "check", name }, { "ok", ok }, { "detail", detail } });
            var repo = Environment.GetEnvironmentVariable("XRMRUN_SCREENSHOT_REPO");
            var scripts = string.IsNullOrEmpty(repo) ? null : Path.Combine(repo, "scripts");
            if (scripts == null || !File.Exists(Path.Combine(scripts, "MigrateAccounts.cs")))
            {
                Check("the samples in the screenshot repo folder", false, repo);
                return checks;
            }
            var dir = Path.Combine(AppRoot(), "selftest", "screenshots");
            Directory.CreateDirectory(dir);
            foreach (var old in Directory.GetFiles(dir, "*.png")) File.Delete(old);
            // The agent turned DryRun off after a dry run (the Outbox sample's own advice): its run creates the outbox, then polls.
            var outbox = Path.Combine(scripts, "OutboxSharePointTest.cs");
            File.WriteAllText(outbox, File.ReadAllText(outbox).Replace("const bool DryRun = true; ", "const bool DryRun = false;"));
            control.RepoRoot = null; // the Explorer lets go of the folder it watched
            control.Settings.ScriptsRoot = "scripts"; // the Outbox sample's @include path is relative to it
            control.RepoRoot = repo;
            AddSampleAccounts(control.FakeService);
            var window = ShowForPictures(control);
            Check("bridge listening", await WaitFor(() => control.BridgeIndicatorShown == BridgeIndicator.Listening, 10000), control.BridgeStateText);

            // MigrateAccounts after its dry run, beside CheckSalesRoles.
            control.OpenFile(Path.Combine(scripts, "CheckSalesRoles.cs"));
            control.OpenFile(Path.Combine(scripts, "MigrateAccounts.cs"));
            var main = control.Active;
            control.SelectSideTab("Steps");
            await main.RunAsync();
            control.SelectSideTab("Params");
            await Picture(control, window, dir, "xrmrun-main", main.LastResult?.Status == RunStatus.Success && main.StatusText.StartsWith("Success", StringComparison.Ordinal), checks);

            // The agent's run of the Outbox test, in progress.
            var lines = Task.Run(() => AskBridgeForLines(new BridgeRequest(BridgeCommand.Run, outbox, null, true).ToLine(), 60000));
            var polling = await WaitFor(() => control.Active != main && control.Running && control.LogText.Contains("PollUntil · attempt 2"), 30000);
            var agent = control.Active;
            await Picture(control, window, dir, "xrmrun-agent-run", polling && control.BridgeIndicatorShown == BridgeIndicator.AgentRunning && control.LockBarShown, checks);
            agent.CancelRun();
            await Task.WhenAny(lines, Task.Delay(20000));
            // The stopped run's warning goes with its click.
            if (await WaitFor(() => control.BridgeIndicatorShown == BridgeIndicator.AgentRunStopped, 5000))
            {
                control.BridgeStateButton.PerformClick();
                control.BridgeRunsMenu.Close();
            }

            // The Policy tab of the connection.
            control.ShowTab(main);
            control.SelectSideTab("Policy");
            await Picture(control, window, dir, "xrmrun-policy", control.BridgeIndicatorShown == BridgeIndicator.Listening && !control.Running, checks);
            return checks;
        }

        // Made-up accounts for MigrateAccounts: five to migrate, one already migrated.
        static void AddSampleAccounts(IOrganizationService fake)
        {
            foreach (var (name, legacy) in new[] { ("Contoso Pharma", "L-003"), ("Contoso Bikes", "L-001"), ("Contoso Foods", "L-002"), ("Contoso Travel", "L-006"), ("Contoso Energy", "L-007") })
                fake.Create(new Entity("account") { ["name"] = name, ["contoso_legacynumber"] = legacy, ["statecode"] = new OptionSetValue(0) });
            fake.Create(new Entity("account") { ["name"] = "Contoso Cars", ["contoso_legacynumber"] = "L-004", ["accountnumber"] = "CTS-L-004", ["statecode"] = new OptionSetValue(0) });
        }

        // XrmToolBox's window (started minimized), restored without taking focus at 1440 x 900 (scaled to the screen's DPI).
        static IntPtr ShowForPictures(XrmRunControl control)
        {
            var window = GetAncestor(control.Handle, GaRoot);
            ShowWindow(window, SwShowNoActivate);
            var area = Screen.FromHandle(window).WorkingArea;
            float scale;
            using (var graphics = control.CreateGraphics()) scale = graphics.DpiX / 96f;
            SetWindowPos(window, IntPtr.Zero, area.Left, area.Top, Math.Min(area.Width, (int)(1440 * scale)), Math.Min(area.Height, (int)(900 * scale)), SwpNoZOrder | SwpNoActivate);
            return window;
        }

        // One picture, once the window repainted, when the state is the one wanted and no text shown names the user.
        static async Task Picture(XrmRunControl control, IntPtr window, string dir, string name, bool stateOk, List<Dictionary<string, object>> checks)
        {
            await Task.Delay(1500);
            var shown = new[] { control.LogText, control.StatusText, control.LockBarText, control.BridgeStateText, control.FindForm()?.Text, control.Pane.Editor.Text };
            var user = new[] { Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), Environment.UserName }.Where(u => !string.IsNullOrEmpty(u) && u.Length >= 3);
            var named = shown.Any(text => text != null && user.Any(u => text.IndexOf(u, StringComparison.OrdinalIgnoreCase) >= 0));
            var path = Path.Combine(dir, name + ".png");
            string failure = null;
            if (stateOk && !named)
            {
                try { await Task.Run(() => Capture(window, path)); }
                catch (Exception failed) when (failed is ExternalException || failed is ArgumentException) { failure = failed.Message; }
            }
            var size = File.Exists(path) ? new FileInfo(path).Length : 0;
            checks.Add(new Dictionary<string, object>
            {
                { "check", name }, { "ok", stateOk && !named && size > 20000 },
                { "detail", "state ok " + stateOk + ", a text names the user " + named + ", " + size + " bytes, bridge [" + control.BridgeStateText + "], status [" + control.StatusText + "]" + (failure == null ? "" : ", " + failure) }
            });
        }

        // The window as Windows draws it (PW_RENDERFULLCONTENT), cut to its visible frame (no invisible resize borders).
        static void Capture(IntPtr window, string path)
        {
            if (!GetWindowRect(window, out var outer)) throw new ExternalException("GetWindowRect failed.");
            using (var whole = new Bitmap(outer.Right - outer.Left, outer.Bottom - outer.Top))
            {
                using (var graphics = Graphics.FromImage(whole))
                {
                    var dc = graphics.GetHdc();
                    try { if (!PrintWindow(window, dc, PwRenderFullContent)) throw new ExternalException("PrintWindow failed."); }
                    finally { graphics.ReleaseHdc(dc); }
                }
                var crop = new Rectangle(Point.Empty, whole.Size);
                if (DwmGetWindowAttribute(window, DwmwaExtendedFrameBounds, out var frame, Marshal.SizeOf(typeof(WindowRect))) == 0)
                    crop.Intersect(new Rectangle(frame.Left - outer.Left, frame.Top - outer.Top, frame.Right - frame.Left, frame.Bottom - frame.Top));
                using (var picture = whole.Clone(crop, whole.PixelFormat)) picture.Save(path, ImageFormat.Png);
            }
        }

        const uint GaRoot = 2;
        const int SwShowNoActivate = 4;
        const uint SwpNoZOrder = 0x0004, SwpNoActivate = 0x0010;
        const uint PwRenderFullContent = 2;
        const int DwmwaExtendedFrameBounds = 9;
        [StructLayout(LayoutKind.Sequential)] struct WindowRect { public int Left, Top, Right, Bottom; }
        [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr h, uint flags);
        [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int command);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int width, int height, uint flags);
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out WindowRect rect);
        [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr h, IntPtr dc, uint flags);
        [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int attribute, out WindowRect value, int size);
    }
}
