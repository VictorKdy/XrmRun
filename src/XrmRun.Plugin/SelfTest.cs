using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using XrmRun.Core;
using XrmRun.Host;
using XrmRun.Host.Fake;
using XrmToolBox.Extensibility.Interfaces;

namespace XrmRun.Plugin
{
    // Automated feedback loop (scripts/dev/run-xtb-selftest.ps1, ADR-0005). Active only when XRMRUN_SELFTEST is set.
    public static partial class SelfTest
    {
        public static readonly string Scenario = Environment.GetEnvironmentVariable("XRMRUN_SELFTEST");
        public static bool Active => !string.IsNullOrEmpty(Scenario);

        const string Sample =
@"using System;
using XrmRun;

public class Hello : IScript
{
    const string TargetEnv = ""dev""; // @host
    public void Run(Ctx ctx)
    {
        ctx.Log(""Hello from a compiled script"");
        int sum = 0;
        for (int i = 1; i <= 10; i++) sum += i;
        ctx.Log(""Sum 1..10 = "" + sum);
    }
}";

        static readonly object Gate = new object();
        static readonly List<object> Loads = new List<object>();
        static readonly List<object> Errors = new List<object>();
        static readonly List<object> Compiles = new List<object>();
        static readonly List<object> Tools = new List<object>();
        static readonly List<string> Notes = new List<string>();
        [ThreadStatic] static bool _inHandler;
        static bool _started, _ran;

        // Called from the plugin's static constructor.
        public static void Start()
        {
            if (!Active || _started) return;
            _started = true;
            AppDomain.CurrentDomain.AssemblyLoad += (s, e) =>
            {
                var n = e.LoadedAssembly.GetName();
                string loc; try { loc = e.LoadedAssembly.IsDynamic ? "(dynamic)" : e.LoadedAssembly.Location; } catch { loc = "?"; }
                lock (Gate) Loads.Add(new Dictionary<string, object> { { "name", n.Name }, { "version", n.Version.ToString() }, { "location", loc } });
            };
            AppDomain.CurrentDomain.FirstChanceException += OnFirstChance;
        }

        static void OnFirstChance(object sender, FirstChanceExceptionEventArgs e)
        {
            if (_inHandler) return;
            var ex = e.Exception;
            if (!(ex is FileLoadException || ex is FileNotFoundException || ex is BadImageFormatException || ex is TypeLoadException || ex is MissingMethodException)) return;
            _inHandler = true;
            try
            {
                string fusion = null;
                try { fusion = (ex as FileLoadException)?.FusionLog ?? (ex as FileNotFoundException)?.FusionLog ?? (ex as BadImageFormatException)?.FusionLog; } catch { }
                lock (Gate) Errors.Add(new Dictionary<string, object> { { "type", ex.GetType().Name }, { "message", ex.Message }, { "fusionLog", fusion } });
            }
            finally { _inHandler = false; }
        }

        public static async void Run(XrmRunControl control)
        {
            if (!Active || _ran) return;
            _ran = true;
            try
            {
                StartDialogKiller();
                await Task.Delay(1500);
                if (Scenario == "editor")
                {
                    var saveFile = Path.Combine(AppRoot(), "selftest", "editor-save.cs");
                    var checks = control.Pane.SelfCheck(saveFile);
                    checks.AddRange(await KeyTest.Run(control, saveFile));
                    Extra["editor"] = checks;
                }
                else if (Scenario == "run") Extra["run"] = await RunScenario(control);
                else if (Scenario == "alias-save" || Scenario == "alias-check")
                {
                    var checks = AliasScenario(control);
                    checks.AddRange(await SettingsScenario(control));
                    Extra["alias"] = checks;
                }
                else if (Scenario == "bridge") Extra["bridge"] = await BridgeScenario(control);
                else if (Scenario == "bridge-second") Extra["bridge"] = await SecondBridgeScenario(control);
                else if (Scenario == "screenshots") Extra["screenshots"] = await ScreenshotScenario(control);
                else if (Scenario == "uiclicks") Extra["uiclicks"] = await UiClicksScenario(control);
                else if (Scenario == "round2") { await OpenOthers(control); CompileBoth(); }
                else { CompileBoth(); await OpenOthers(control); }
            }
            catch (Exception ex) { lock (Gate) Notes.Add("SCENARIO EXCEPTION: " + ex); }
            // Finish ends the process at once: the bridge goes first, so its discovery file does not stay behind.
            try { await control.StopBridge(); } catch (Exception ex) { lock (Gate) Notes.Add("BRIDGE STOP EXCEPTION: " + ex); }
            Finish();
        }

        public static readonly Dictionary<string, object> Extra = new Dictionary<string, object>();

        static void CompileBoth()
        {
            Compile("good-cold", Sample);
            Compile("good-warm", Sample);
            Compile("broken", Sample.Replace("sum += i;", "sum += i").Replace("Run(Ctx ctx)", "Run(Ctx ctx, int x)").Replace("ctx.Log(\"Sum", "logg(\"Sum"));
        }

        static void Compile(string label, string source)
        {
            var sw = Stopwatch.StartNew();
            var rec = new Dictionary<string, object> { { "label", label } };
            try
            {
                var result = ScriptHost.Run(new RunRequest(source, SelfTestRepo()) { Alias = "dev", Service = new RecordingOrganizationService(new InMemoryOrganizationService()) });
                var lines = result.Log.ToList();
                lines.AddRange(result.CompileErrors.Select(e => "ERROR " + e));
                rec["ok"] = result.Status == RunStatus.Success;
                rec["status"] = result.Status.ToString();
                rec["lines"] = lines;
            }
            catch (Exception ex)
            {
                rec["ok"] = false; rec["exception"] = ex.ToString();
            }
            rec["elapsedMs"] = sw.ElapsedMilliseconds;
            lock (Gate) Compiles.Add(rec);
        }

        // Scenario "alias" (spec 11), two XrmToolBox starts: alias-save types an alias in the Policy tab for a made-up connection id
        // the way XrmToolBox hands one over, confirms a tag, applies a preset and changes a cell, a switch and the run root there;
        // alias-check (after the restart) shows the same id and expects the alias and the policy back, in the tab too. It also loads
        // a file in the format saved before policies existed (alias only), for a second made-up id: the alias must come back, with
        // the guessed policy. No real connection is used.
        static readonly Guid SelfTestConnectionId = new Guid("5a1e0000-0000-0000-0000-0000000a11a5");
        static readonly Guid OldFormatConnectionId = new Guid("5a1e0000-0000-0000-0000-0000000a11a6");
        const string SelfTestAlias = "contoso-dev";
        // UAT confirmed, Metadata preset, then Data write › Bridge = DryRun only, bypass allowed for bridge runs, run root out/runs.
        const string ExpectedPolicyText = "UAT confirmed True, manual AAAAAD, bridge ARAADD, bridge bypass True, run root out/runs";

        // A policy in one line: the grid columns one letter per category (Read, Data write, Metadata write, Solution, Custom API,
        // Unknown): A Allow, D Deny, R DryRun only, P Approval.
        static string PolicyText(LayerAPolicy policy)
        {
            string Column(RunMode mode) => new string(((Category[])Enum.GetValues(typeof(Category)))
                .Select(c => Letter(policy.Get(c, mode))).ToArray());
            char Letter(GridValue value) => value == GridValue.Allow ? 'A' : value == GridValue.DryRunOnly ? 'R' : value == GridValue.Approval ? 'P' : 'D';
            return policy.Tag + " confirmed " + policy.TagConfirmed + ", manual " + Column(RunMode.Manual) + ", bridge " + Column(RunMode.Bridge)
                + ", bridge bypass " + policy.Bridge.BypassAllowed + ", run root " + policy.RunRoot;
        }

        const string AllowedUser = "alex.test@contoso.com";
        const string OverriddenApi = "contoso_RecalculateScore";
        const string ExpectedExtras = "bridge allowed users [" + AllowedUser + "], " + OverriddenApi + " manual Deny";

        // The RunAs allowed users and the Custom API override the alias scenario saves.
        static string Extras(LayerAPolicy policy) =>
            "bridge allowed users [" + string.Join(", ", policy.Bridge?.AllowedUsers ?? new List<string>()) + "], " + OverriddenApi + " manual " + policy.GetOverride(OverriddenApi, RunMode.Manual);

        static List<Dictionary<string, object>> AliasScenario(XrmRunControl control)
        {
            var checks = new List<Dictionary<string, object>>();
            void Check(string name, bool ok, object detail) => checks.Add(new Dictionary<string, object> { { "check", name }, { "ok", ok }, { "detail", detail } });
            string[] FilesOf(Guid id) => Directory.Exists(XrmToolBox.Extensibility.Paths.SettingsPath)
                ? Directory.GetFiles(XrmToolBox.Extensibility.Paths.SettingsPath, "*" + id + "*")
                : new string[0];
            var files = FilesOf(SelfTestConnectionId);
            // Its buttons only click while it is the tab shown.
            control.SelectSideTab("Policy");
            var tab = control.PolicyTab;
            if (Scenario == "alias-save")
            {
                foreach (var stale in files) File.Delete(stale); // so only this start's save can pass the check
                Check("box disabled before a connection", !control.AliasBox.Enabled, "enabled " + control.AliasBox.Enabled);
                control.ShowLayerAFor(SelfTestConnectionId);
                Check("box empty for a new connection", control.AliasBox.Enabled && control.AliasBox.Text == "", "[" + control.AliasBox.Text + "]");
                var guessed = control.CurrentPolicy();
                Check("new connection gets the guessed Other policy", guessed.Tag == EnvironmentTag.Other && !guessed.TagConfirmed, guessed.Tag + ", confirmed " + guessed.TagConfirmed);
                // Policy tab (spec 7.4, 10.5): the guess is a suggestion, the grid can't change until the user confirms a tag.
                Check("grid locked until the tag is confirmed", !tab.GridEditable && tab.TagButton.Text == "Confirm tag" && tab.TagNote.StartsWith("Guessed from the connection: Other."),
                    "editable " + tab.GridEditable + ", button [" + tab.TagButton.Text + "], note [" + tab.TagNote + "]");
                control.AliasBox.Text = " " + SelfTestAlias + " "; // as typed, with stray spaces
                var saved = FilesOf(SelfTestConnectionId);
                Check("saved under the connection id", saved.Length == 1, string.Join(", ", saved.Select(Path.GetFileName)));
                // The user picks UAT, confirms it, applies the Metadata preset, then changes a cell, a switch and the run root.
                tab.TagBox.SelectedItem = EnvironmentTag.UAT;
                tab.TagButton.PerformClick();
                tab.PresetButton(BridgePreset.Metadata).PerformClick();
                tab.Choose(Category.DataWrite, RunMode.Bridge, GridValue.DryRunOnly);
                tab.BridgeBypassBox.Checked = true;
                tab.EnterRunRoot("out/runs");
                // A RunAs allowed user (Policy tab) and a Custom API override (APIs tab, its list given: there is no service here).
                tab.AllowedUsers(RunMode.Bridge).TypeAndAdd(AllowedUser);
                control.SelectSideTab(PolicyLabels.ApisTab);
                control.ApisTab.ShowList(new CustomApiList(new[] { new CustomApi(OverriddenApi, "Recalculate score", false, "account", false) }));
                control.ApisTab.Choose(OverriddenApi, RunMode.Manual, ApiOverride.Deny);
                control.SelectSideTab("Policy");
                var extras = Extras(control.CurrentPolicy());
                Check("allowed user and override saved", extras == ExpectedExtras, extras);
                var edited = control.CurrentPolicy();
                Check("Policy tab edits in force", edited.Tag == EnvironmentTag.UAT && edited.TagConfirmed && tab.GridEditable && PolicyText(edited) == ExpectedPolicyText,
                    PolicyText(edited) + ", editable " + tab.GridEditable);
                // policy: drops the saved policy, so the policy check after the restart fails.
                if (BreakMode == "policy")
                {
                    var settings = LayerAStore.Load(SelfTestConnectionId);
                    settings.Policy = null;
                    LayerAStore.Save(SelfTestConnectionId, settings);
                }
                // alias: deletes the saved file, so the check after the restart fails.
                if (BreakMode == "alias") foreach (var file in saved) File.Delete(file);
            }
            else
            {
                Check("settings file present", files.Length == 1, string.Join(", ", files.Select(Path.GetFileName)));
                control.ShowLayerAFor(SelfTestConnectionId);
                Check("alias back after the restart", control.AliasBox.Text == SelfTestAlias, "[" + control.AliasBox.Text + "]");
                var policy = control.CurrentPolicy();
                Check("policy back after the restart", PolicyText(policy) == ExpectedPolicyText && policy.Grid.Count == 6, PolicyText(policy) + ", rows " + policy.Grid.Count);
                var shown = "tag " + tab.TagBox.SelectedItem + " [" + tab.TagButton.Text + "], Data write bridge " + tab.CellText(Category.DataWrite, RunMode.Bridge)
                    + ", Solution bridge " + tab.CellText(Category.Solution, RunMode.Bridge) + ", bypass bridge " + tab.BridgeBypassBox.Checked + ", run root " + tab.RunRootBox.Text;
                Check("Policy tab shows it after the restart", shown == "tag UAT [Change tag], Data write bridge DryRun only, Solution bridge Allow, bypass bridge True, run root out/runs", shown);
                var extras = Extras(policy) + ", tab lists [" + string.Join(", ", tab.AllowedUsers(RunMode.Bridge).Entries) + "]";
                Check("allowed user and override back after the restart", extras == ExpectedExtras + ", tab lists [" + AllowedUser + "]", extras);
                foreach (var file in files) File.Delete(file);

                // A file as XrmRun saved it before policies existed (SettingsManager's name: <assembly>_<connection id>.xml).
                var oldFile = Path.Combine(XrmToolBox.Extensibility.Paths.SettingsPath, "XrmRun_" + OldFormatConnectionId + ".xml");
                File.WriteAllText(oldFile, "<?xml version=\"1.0\"?>\r\n<LayerASettings xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" xmlns:xsd=\"http://www.w3.org/2001/XMLSchema\">\r\n"
                    + "  <Alias>contoso-old</Alias>\r\n</LayerASettings>");
                try
                {
                    control.ShowLayerAFor(OldFormatConnectionId);
                    var old = control.CurrentPolicy();
                    Check("old settings file still loads", control.AliasBox.Text == "contoso-old" && old.Tag == EnvironmentTag.Other && !old.TagConfirmed,
                        "[" + control.AliasBox.Text + "], " + old.Tag + ", confirmed " + old.TagConfirmed);
                }
                finally
                {
                    foreach (var file in FilesOf(OldFormatConnectionId)) File.Delete(file);
                }
            }
            return checks;
        }

        // Scenario "alias", the Settings window (spec 11): alias-save changes the CSV separator, the editor font size and tab width, the
        // TargetEnv of a new script, reclassifies Create as Unknown (a tightening: nothing asked), adds contoso_NewMessage as Read and
        // tries SendFax as Read (both loosen, so both ask: Yes, then No). alias-check (after the restart) expects them back in the window,
        // the editor and the starter script, then puts the defaults back.
        // settings: saves the defaults over the changes before the restart, so alias-check FAILS.
        // loosen: adds contoso_NewMessage through the settings, not the window, so no question is asked and alias-save FAILS.
        const string NewScriptTarget = "contoso-dev";

        static async Task<List<Dictionary<string, object>>> SettingsScenario(XrmRunControl control)
        {
            var checks = new List<Dictionary<string, object>>();
            void Check(string name, bool ok, object detail) => checks.Add(new Dictionary<string, object> { { "check", name }, { "ok", ok }, { "detail", detail } });
            string Rows(SettingsDialog dialog) => string.Join(" / ", new[] { "Create", "contoso_NewMessage", "SendFax" }.Select(m => m + ": " + dialog.RowText(m)));
            string Editor() => "font " + control.Pane.Editor.FontSize.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) + ", tab " + control.Pane.Editor.Options.IndentationSize;
            const string expectedRows = "Create: Data write | Unknown message | Reset / contoso_NewMessage: Unknown (not in the tool's list) | Read | Reset / SendFax: Data write | Data write | ";
            var questions = new List<string>();
            // Spec 10.3: the scripts folder, picked inside the throwaway repo folder; one outside it is refused.
            var repo = SelfTestRepo();
            var scripts = Path.Combine(repo, "scripts");
            if (Scenario == "alias-save")
            {
                Directory.CreateDirectory(scripts);
                control.RepoRoot = repo;
                // A start from the defaults, so only this start's changes can pass the checks after the restart.
                XrmToolBox.Extensibility.SettingsManager.Instance.Save(typeof(XrmRunPlugin), new XrmRunSettings { RepoRoot = control.Settings.RepoRoot });
                string rows = null, general = null, addError = null, outside = null, inside = null, shown = null;
                await WithSettings(control, dialog =>
                {
                    outside = dialog.ChooseScriptsRoot(Path.GetTempPath());
                    inside = dialog.ChooseScriptsRoot(scripts + "\\");
                    shown = dialog.ScriptsRootShown;
                    dialog.ConfirmLoosen = question => { questions.Add(question); return questions.Count == 1; };
                    dialog.ChooseSeparator(CsvSeparatorChoice.Tab);
                    dialog.FontSizeBox.Value = 12;
                    dialog.TabWidthBox.Value = 2;
                    dialog.TargetEnvBox.Text = NewScriptTarget;
                    dialog.Choose("Create", Category.Unknown);
                    if (BreakMode == "loosen")
                    {
                        control.Settings.SetOverride("contoso_NewMessage", Category.Read);
                        control.SaveSettings();
                        questions.Add("(none: set outside the window)");
                    }
                    else addError = dialog.AddMessage("contoso_NewMessage", Category.Read);
                    dialog.SearchBox.Text = "";
                    dialog.Choose("SendFax", Category.Read);
                    rows = Rows(dialog);
                    general = dialog.SeparatorText + ", " + dialog.FontSizeBox.Value + ", " + dialog.TabWidthBox.Value + ", " + dialog.TargetEnvBox.Text;
                    // Spec 10.10: Debug traces ticked: they start now, and come back after the restart.
                    dialog.TracesBox.Checked = true;
                });
                Check("Debug traces ticked: saved, a trace started", control.Settings.DebugTraces && DebugTraces.On && File.Exists(DebugTraces.FilePath ?? ""),
                    "saved " + control.Settings.DebugTraces + ", on " + DebugTraces.On + ", file [" + DebugTraces.FilePath + "]");
                Check("Settings window edits in force", rows == expectedRows && general == "Tab, 12, 2, " + NewScriptTarget && addError == null, general + " / " + rows + (addError == null ? "" : " / Add: " + addError));
                Check("loosening asked, No keeps the message", string.Join(" | ", questions) ==
                    "contoso_NewMessage goes from Unknown message to Read. Runs then send it wherever Read is allowed, in DryRun too. Go on? | "
                    + "SendFax goes from Data write to Read. Runs then send it wherever Read is allowed, in DryRun too. Go on?", string.Join(" | ", questions));
                Check("editor follows the settings", Editor() == "font 16, tab 2", Editor());
                Check("scripts folder: outside the repo refused, inside saved relative, the Explorer shows it",
                    outside == "Pick a folder inside the repo folder (" + repo + ")." && inside == null && shown == "scripts" && control.Settings.ScriptsRoot == "scripts" && control.Explorer.Folder == scripts,
                    "outside [" + outside + "], inside [" + inside + "], shown [" + shown + "], saved [" + control.Settings.ScriptsRoot + "], Explorer [" + control.Explorer.Folder + "]");
                // Spec 10.1: the panes' layout, kept for the next start: the Explorer wider than any window (saved on a larger screen),
                // the side pane folded, the log 200 px.
                control.Panes.ExplorerWidth = 9000;
                control.OnSplitter(ResizablePane.SidePane, SplitterAction.Toggle, 0);
                control.Panes.LogHeight = 200;
                control.SavePanes();
                if (BreakMode == "settings") XrmToolBox.Extensibility.SettingsManager.Instance.Save(typeof(XrmRunPlugin), new XrmRunSettings { RepoRoot = control.Settings.RepoRoot });
            }
            else
            {
                // The panes' layout back after the restart, the window restored (without focus) so it has its real size: the Explorer
                // shown as wide as the window lets it, the editor keeping its minimum; then the defaults again.
                ShowForPictures(control);
                await Settle(control);
                var panes = control.Panes;
                var scale = control.DeviceDpi / 96.0;
                var tab = control.Active;
                var layoutBack = "Explorer " + panes.ExplorerWidth + " " + panes.ExplorerFolded + ", side " + panes.SidePaneFolded + ", log " + panes.LogHeight + " " + panes.LogFolded
                    + "; shown side " + tab.PanesShown.Side + " " + tab.SideSplitter.Chevron + ", log " + tab.PanesShown.Log;
                var explorerFitted = control.ExplorerShown > 0 && control.ExplorerShown < control.ClientSize.Width && Math.Abs(tab.Pane.Width - PaneLayout.EditorMinWidth * scale) <= 2;
                Check("panes back after the restart, a width larger than the window shown smaller",
                    layoutBack == "Explorer 9000 False, side True, log 200 False; shown side 0 ◀, log " + (int)Math.Round(200 * scale) && explorerFitted,
                    layoutBack + "; Explorer shown " + control.ExplorerShown + " in " + control.ClientSize.Width + ", editor " + tab.Pane.Width);
                foreach (var pane in AllPanes) control.OnSplitter(pane, SplitterAction.Reset, 0);

                Check("editor font and tab width back after the restart", Editor() == "font 16, tab 2", Editor());
                var starter = control.Pane.Editor.Text;
                Check("new script aimed at the TargetEnv of the settings", starter.Contains("const string TargetEnv = \"" + NewScriptTarget + "\";"), starter.Split('\n').FirstOrDefault(l => l.Contains("TargetEnv")));
                var explorerAfterRestart = control.Explorer.Folder;
                string rows = null, general = null, shownAfterRestart = null, reset = null;
                // Spec 10.10: the setting started the traces with this start: a file with its header.
                var traceFile = DebugTraces.FilePath;
                string traceHead = null;
                try { using (var reader = new StreamReader(new FileStream(traceFile ?? "", FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))) traceHead = reader.ReadLine(); }
                catch (Exception failed) when (failed is IOException || failed is ArgumentException || failed is UnauthorizedAccessException) { }
                var tracesTicked = false;
                await WithSettings(control, dialog =>
                {
                    tracesTicked = dialog.TracesBox.Checked;
                    shownAfterRestart = dialog.ScriptsRootShown;
                    reset = dialog.ChooseScriptsRoot(repo);
                    rows = Rows(dialog);
                    general = dialog.SeparatorText + ", " + dialog.FontSizeBox.Value + ", " + dialog.TabWidthBox.Value + ", " + dialog.TargetEnvBox.Text;
                    // The defaults back for the next runs of the self-test (the reset of Create loosens it: answered Yes).
                    dialog.ConfirmLoosen = question => true;
                    dialog.ChooseSeparator(CsvSeparatorChoice.WindowsListSeparator);
                    dialog.FontSizeBox.Value = XrmRunSettings.DefaultFontSize;
                    dialog.TabWidthBox.Value = XrmRunSettings.DefaultTabWidth;
                    dialog.TargetEnvBox.Text = "dev";
                    dialog.ClickReset("Create");
                    dialog.ClickReset("contoso_NewMessage");
                    dialog.TracesBox.Checked = false;
                });
                Check("Debug traces back after the restart, a trace with its header; unticked, they stop",
                    tracesTicked && traceHead != null && traceHead.StartsWith("XrmRun debug traces · started ", StringComparison.Ordinal) && !DebugTraces.On && !control.Settings.DebugTraces,
                    "ticked " + tracesTicked + ", first line [" + traceHead + "], on after untick " + DebugTraces.On);
                Check("settings back after the restart", rows == expectedRows && general == "Tab, 12, 2, " + NewScriptTarget, general + " / " + rows);
                Check("scripts folder back after the restart, then the repo folder again", explorerAfterRestart == scripts && shownAfterRestart == "scripts" && reset == null
                    && control.Settings.ScriptsRoot == "" && control.Explorer.Folder == repo,
                    "Explorer [" + explorerAfterRestart + "] then [" + control.Explorer.Folder + "], shown [" + shownAfterRestart + "], reset [" + reset + "], saved [" + control.Settings.ScriptsRoot + "]");
                var defaults = control.Settings;
                Check("defaults put back", defaults.SdkMessageOverrides.Count == 0 && defaults.CsvSeparator == CsvSeparatorChoice.WindowsListSeparator && Editor() == "font 13.33, tab 4",
                    defaults.SdkMessageOverrides.Count + " overrides, " + defaults.CsvSeparator + ", " + Editor());
            }
            return checks;
        }

        // Scenario "run": the UI path (editor buffer, Run, log pane, status line) against the fake service.
        static async Task<List<Dictionary<string, object>>> RunScenario(XrmRunControl control)
        {
            var cases = new List<Dictionary<string, object>>();
            var dir = Path.Combine(AppRoot(), "selftest");
            Directory.CreateDirectory(dir);
            // Runs write their run folder under the repo root (spec 11), here a throwaway one.
            var repo = SelfTestRepo();
            control.RepoRoot = null; // the Explorer lets go of the folder it watches, which may be this one
            if (Directory.Exists(repo)) Directory.Delete(repo, true);
            Directory.CreateDirectory(repo);
            control.Settings.ScriptsRoot = string.Empty; // the default: the Explorer shows the repo folder
            control.RepoRoot = repo;
            Extra["runIdle"] = await WaitForQuietUi();

            var successSource = Sample;
            var exceptionSource = "using System;\nusing XrmRun;\npublic class Boom : IScript\n{\n" + TargetDev + "    public void Run(Ctx ctx)\n    {\n        ctx.Log(\"before\");\n        throw new InvalidOperationException(\"Contoso account not found\");\n    }\n}";
            var failSource = "using XrmRun;\npublic class Stop : IScript\n{\n" + TargetDev + "    public void Run(Ctx ctx)\n    {\n        ctx.Log(\"checking\");\n        ctx.Fail(\"No child outbox after 120s\");\n    }\n}";
            var compileSource = "using XrmRun;\npublic class Broken : IScript\n{\n    public void Run(Ctx ctx)\n    {\n        int sum = 0\n        logg(\"x\");\n    }\n" + TargetDev + "}";
            var serviceSource = "using Microsoft.Xrm.Sdk;\nusing XrmRun;\npublic class CreateAccount : IScript\n{\n" + TargetDev + "    const bool DryRun = false; // @host\n    public void Run(Ctx ctx)\n    {\n        var a = new Entity(\"account\");\n        a[\"name\"] = \"Contoso\";\n        var id = ctx.Service.Create(a);\n        ctx.Log(\"created \", id != System.Guid.Empty);\n        ctx.Service.Delete(\"account\", id);\n    }\n}";

            // With the fake service the alias box shows dev and can't be edited (ticket: the fake service's alias is dev).
            cases.Add(new Dictionary<string, object>
            {
                { "label", "fake alias" }, { "ok", control.AliasBox.Text == "dev" && control.AliasBox.ReadOnly }, { "status", "alias box [" + control.AliasBox.Text + "], read-only " + control.AliasBox.ReadOnly },
                { "runFolder", new Dictionary<string, object> { { "ok", true } } }
            });

            // The first case is the cold compile: the UI thread must keep answering while it runs.
            await RunCase(control, cases, ColdCompileLabel, successSource, RunStatus.Success, "Success", new[] { "Hello from a compiled script", "Sum 1..10 = 55" });
            await RunCase(control, cases, "failed by exception", exceptionSource, RunStatus.Failed, "Failed: InvalidOperationException: Contoso account not found", new[] { "before" }, "Exception");
            await RunCase(control, cases, "failed by ctx.Fail", failSource, RunStatus.Failed, "Failed: No child outbox after 120s", new[] { "checking" }, "Fail");
            await RunCase(control, cases, "compile error", compileSource, RunStatus.CompileError, "CompileError: 2 errors", new[] { "ERROR CS1002 (6,20)", "ERROR CS0103 (7,9)" });
            var before = control.FakeService?.Requests.Count ?? -1;
            await RunCase(control, cases, "ctx.Service request", serviceSource, RunStatus.Success, "Success (writes: 2 real, 0 simulated)", new[] { "created True" });
            var recorded = (control.FakeService?.Requests.Count ?? -1) - before;
            cases.Last()["fakeRequestsRecorded"] = recorded;
            if (recorded != 2) cases.Last()["ok"] = false; // Create, then Delete

            // DryRun (spec 6.5), on by default: the read is sent, the writes are logged [dry-run] and counted, not sent.
            var dryRunSource = BreakDryRunConst("using Microsoft.Xrm.Sdk;\nusing Microsoft.Xrm.Sdk.Query;\nusing XrmRun;\npublic class DryRunAccounts : IScript\n{\n" + TargetDev + "    public void Run(Ctx ctx)\n    {\n        ctx.Service.RetrieveMultiple(new QueryExpression(\"account\") { ColumnSet = new ColumnSet(\"name\") });\n        var id = ctx.Service.Create(new Entity(\"account\") { [\"name\"] = \"Contoso\" });\n        ctx.Service.Update(new Entity(\"account\", id) { [\"name\"] = \"Contoso Ltd\" });\n        ctx.Service.Delete(\"account\", id);\n    }\n}");
            before = control.FakeService?.Requests.Count ?? -1;
            await RunCase(control, cases, "DryRun", dryRunSource, RunStatus.Success, "Success (writes: 0 real, 3 simulated)", new[] { "[dry-run] Create account", "[dry-run] Update account", "[dry-run] Delete account" });
            recorded = (control.FakeService?.Requests.Count ?? -1) - before;
            var dryRun = CheckDryRunFolder(control.LastResult);
            dryRun["fakeRequestsRecorded"] = recorded;
            cases.Last()["dryRun"] = dryRun;
            if (recorded != 1 || !(bool)dryRun["ok"]) cases.Last()["ok"] = false; // only the RetrieveMultiple

            // Bypass (spec 4.3) in DryRun: the simulated write records the parameters it would have carried.
            var bypassSource = BreakBypassConsts("using Microsoft.Xrm.Sdk;\nusing XrmRun;\npublic class BypassAccounts : IScript\n{\n" + TargetDev + "    const bool BypassPlugins = true; // @host\n    const bool BypassFlows = true; // @host\n    public void Run(Ctx ctx) { ctx.Service.Create(new Entity(\"account\") { [\"name\"] = \"Contoso\" }); }\n}");
            await RunCase(control, cases, "bypass in DryRun", bypassSource, RunStatus.Success, "Success (writes: 0 real, 1 simulated)", new[] { "[dry-run] Create account" });
            var bypass = CheckBypassFolder(control.LastResult);
            cases.Last()["bypass"] = bypass;
            if (!(bool)bypass["ok"]) cases.Last()["ok"] = false;

            await ExternalSendCases(control, cases);

            // Host consts (spec 4.2, 4.3): ScriptName names the run folder of this unsaved buffer, params.json holds the values,
            // and an invalid const ends the run as CompileError before compiling.
            var namedSource = BreakConsts("using XrmRun;\npublic class Named : IScript\n{\n    const string ScriptName = \"ConstNamed\"; // @host\n    const int TimeoutSec = 120; // @param min=10\n" + TargetDev + "    public void Run(Ctx ctx) { ctx.Log(\"timeout \", TimeoutSec); }\n}");
            await RunCase(control, cases, "ScriptName const", namedSource, RunStatus.Success, "Success", new[] { "timeout 120" });
            var consts = CheckConstFolder(control.LastResult);
            cases.Last()["consts"] = consts;
            if (!(bool)consts["ok"]) cases.Last()["ok"] = false;
            var invalidSource = BreakConsts("using XrmRun;\npublic class Invalid : IScript\n{\n    const bool DryRun = \"yes\"; // @host\n    public void Run(Ctx ctx) { }\n}");
            await RunCase(control, cases, "invalid const", invalidSource, RunStatus.CompileError, "CompileError: 1 error", new[] { "ERROR XR0001 (4,25): DryRun: the value must be true or false." });

            // TargetEnv (spec 4.3, 7.7): a script aimed at another alias is Blocked before any request; the log says why.
            var mismatchSource = BreakTargetEnvConst("using Microsoft.Xrm.Sdk.Query;\nusing XrmRun;\npublic class WrongTarget : IScript\n{\n    const string TargetEnv = \"prod\"; // @host type=env\n    public void Run(Ctx ctx)\n    {\n        ctx.Log(\"started\");\n        ctx.Service.RetrieveMultiple(new QueryExpression(\"account\"));\n    }\n}");
            const string mismatch = "TargetEnv is \"prod\" but this connection's alias is \"dev\".";
            before = control.FakeService?.Requests.Count ?? -1;
            await RunCase(control, cases, "TargetEnv mismatch", mismatchSource, RunStatus.Blocked, "Blocked: " + mismatch, new[] { "Blocked: " + mismatch });
            recorded = (control.FakeService?.Requests.Count ?? -1) - before;
            var blocked = CheckBlockedFolder(control.LastResult, "TargetEnv", mismatch);
            blocked["fakeRequestsRecorded"] = recorded;
            blocked["scriptLogged"] = control.LogText.Contains("started");
            cases.Last()["blocked"] = blocked;
            if (recorded != 0 || (bool)blocked["scriptLogged"] || !(bool)blocked["ok"]) cases.Last()["ok"] = false;

            // Layer A (spec 7.3): with Data write denied for manual runs, a Create is Blocked before it is sent; the log shows the
            // spec 7.3 message and run.json blocked the same rule.
            ToolLogoCase(control, cases);
            await LayerACase(control, cases);
            await MessageOverrideCase(control, cases);
            await PolicyCase(control, cases);
            await ProdConfirmCase(control, cases);
            await ApisCase(control, cases);
            await RunAsCases(control, cases);
            await BridgeCase(control, cases);
            await BridgeValidateCase(control, cases);
            await BridgeRunCase(control, cases);
            await BridgeStateCase(control, cases);
            await AgentRunEndCase(control, cases);
            await ManualValidateCase(control, cases);
            await AgentCliCase(control, cases);

            // The Steps tab's buttons only click while it is the tab shown.
            control.SelectSideTab("Steps");
            await StepCases(control, cases);
            await StateCase(control, cases);
            await PollCase(control, cases);
            await TrackingCase(control, cases);
            await OutputsCase(control, cases, repo);
            await CancelCases(control, cases);
            await CleanupCase(control, cases);
            await ChecksCase(control, cases);
            await IncludeCases(control, cases, repo);
            await LogOrderCase(control, cases);
            await ScenariosCase(control, cases, repo);
            await FirstShowCase(control, cases, repo);

            // Open path (the Open dialog itself is the user's check): file -> editor -> run.
            var file = Path.Combine(repo, "scripts", "RunOpen.cs");
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            File.WriteAllText(file, successSource);
            control.OpenFile(file);
            var opened = control.Pane.Editor.Text == successSource && control.Pane.FilePath == file;
            await RunCase(control, cases, "opened file", control.Pane.Editor.Text, RunStatus.Success, "Success", new[] { "Hello from a compiled script" });
            cases.Last()["editorMatchesFile"] = opened;
            if (!opened) cases.Last()["ok"] = false;
            // The ScriptName of a saved script is its file name.
            var namedAfterFile = Path.GetFileName(Path.GetDirectoryName(control.LastResult?.RunFolder ?? "")) == "RunOpen";
            cases.Last()["runFolderNamedAfterFile"] = namedAfterFile;
            if (!namedAfterFile) cases.Last()["ok"] = false;
            await ParamsCase(control, cases, repo);
            await ScriptTabsCase(control, cases, repo);
            await ScriptFilesCase(control, cases, repo);
            await MultiConnectionCase(control, cases, repo);
            await ExplorerCase(control, cases, repo);
            await HistoryCase(control, cases, repo);
            await PerAliasCase(control, cases, repo);
            await LateStepsCase(control, cases);
            await PanesCase(control, cases, repo);
            DebugTracesOffCase(cases);
            return cases;
        }

        // Spec 10.5, 10.10: a new tab builds its Policy and APIs panes the first time their tab is shown. Before that, a policy change
        // (UAT confirmed, Unknown allowed for manual runs) and a run's lock reach no pane. The Policy tab shown first while the tab runs
        // shows that policy, locked; once the run ends it can be changed; the APIs tab shown first lists the connection's APIs, which
        // can be overridden. The fake's Dev policy is put back after and the tab closed.
        // firstshow: the panes are built showing no connection (the case FAILS).
        static async Task FirstShowCase(XrmRunControl control, List<Dictionary<string, object>> cases, string repo)
        {
            var check = new Dictionary<string, object> { { "label", "Policy and APIs first show" }, { "ok", false }, { "runFolder", new Dictionary<string, object> { { "ok", true } } } };
            cases.Add(check);
            var path = Path.Combine(repo, "scripts", "FirstShow.cs");
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, "using XrmRun;\npublic class FirstShow : IScript\n{\n" + TargetDev + "    [Step(1, \"Wait\")] public void One(Ctx ctx)\n    {\n"
                + "        ctx.Log(\"first show waits\");\n        for (var i = 0; i < 30; i++) { ctx.CheckCancel(); System.Threading.Thread.Sleep(50); }\n    }\n}");
            control.OpenFile(path);
            var tab = control.Active;
            try
            {
                var builtAtOpen = tab.LayerAPanesBuilt;
                var policy = LayerAPolicy.Defaults(EnvironmentTag.UAT).ConfirmedAs(EnvironmentTag.UAT);
                policy.Set(Category.Unknown, RunMode.Manual, GridValue.Allow);
                control.FakePolicy = policy;
                var run = tab.RunAsync();
                var running = await WaitFor(() => tab.LogText.Contains("first show waits"), LogWaitMs) && tab.Running;
                var builtBeforeShow = tab.LayerAPanesBuilt;
                control.SelectSideTab("Policy");
                var builtByShow = tab.LayerAPanesBuilt; // read before PolicyTab, which would build it
                var pane = tab.PolicyTab;
                var during = "tag " + pane.TagBox.SelectedItem + ", Unknown manual " + pane.CellText(Category.Unknown, RunMode.Manual) + ", editable " + pane.GridEditable
                    + ", alias [" + pane.AliasBox.Text + "]";
                await run;
                var after = pane.GridEditable;
                control.SelectSideTab(PolicyLabels.ApisTab);
                var apis = tab.ApisTab;
                var loaded = await WaitFor(() => apis.RowNames.Length > 0, 5000);
                var rows = string.Join(", ", apis.RowNames);
                check["status"] = "built at open " + builtAtOpen + ", before the show " + builtBeforeShow + ", by the show " + builtByShow + ", running " + running
                    + ", during the run [" + during + "], editable after " + after + ", APIs [" + rows + "] editable " + apis.OverridesEditable;
                check["ok"] = !builtAtOpen && !builtBeforeShow && builtByShow && running && during == "tag UAT, Unknown manual Allow, editable False, alias [dev]" && after
                    && loaded && rows == "contoso_ArchiveOldCases, contoso_GetScoreHistory, contoso_RecalculateScore" && apis.OverridesEditable
                    && tab.LastResult?.Status == RunStatus.Success;
            }
            finally
            {
                control.FakePolicy = null;
                control.SelectSideTab("Params");
                control.CloseTab(tab);
            }
            check["statusText"] = control.StatusText;
        }

        // Spec 10.10: with the setting off and no XRMRUN_UI_TIMING, nothing is recorded and no trace file is made for this session.
        static void DebugTracesOffCase(List<Dictionary<string, object>> cases)
        {
            var pid = "-" + Process.GetCurrentProcess().Id + ".txt";
            var files = Directory.Exists(DebugTraces.Folder) ? Directory.GetFiles(DebugTraces.Folder).Where(f => f.EndsWith(pid, StringComparison.Ordinal)).ToList() : new List<string>();
            cases.Add(new Dictionary<string, object>
            {
                { "label", "debug traces off" }, { "ok", !DebugTraces.On && DebugTraces.FilePath == null && files.Count == 0 && DebugTraces.SessionText(1) == null },
                { "status", "on " + DebugTraces.On + ", file [" + DebugTraces.FilePath + "], files of this process " + files.Count }, { "runFolder", new Dictionary<string, object> { { "ok", true } } }
            });
        }

        // The UI thread gap with nothing of ours running. Stack samples (2026-11-30) showed XrmToolBox's own start-up work on the UI
        // thread here, 0.5-0.8 s: ToolLibrary.LoadTools, NewForm.PrepareCategories, PluginsForm2.DisplayPlugins. That work can start
        // after a quiet second, so a one-second quiet window was not enough (2 of 4 runs flaky). Waits until the UI thread has been
        // quiet for 1.5 s after the start-up gap was seen, or for 6 s in a row if it never shows, at most 20 s.
        static async Task<Dictionary<string, object>> WaitForQuietUi()
        {
            var watched = Stopwatch.StartNew();
            long worstIdleGap = 0, lastBusyAtMs = 0;
            var sawStartupGap = false;
            var idleStalls = new List<Dictionary<string, object>>();
            while (watched.ElapsedMilliseconds < IdleWaitLimitMs)
            {
                var idle = new UiGap();
                await idle.Watch(Task.Delay(250));
                idleStalls.AddRange(idle.Stalls.Where(s => (long)s["gapMs"] >= StartupGapMs));
                worstIdleGap = Math.Max(worstIdleGap, idle.MaxGapMs);
                if (idle.MaxGapMs >= IdleBusyGapMs) lastBusyAtMs = watched.ElapsedMilliseconds;
                if (idle.MaxGapMs >= StartupGapMs) sawStartupGap = true;
                if (watched.ElapsedMilliseconds - lastBusyAtMs >= (sawStartupGap ? QuietAfterStartupMs : QuietWithoutStartupMs)) break;
            }
            return new Dictionary<string, object>
            {
                { "watchedMs", watched.ElapsedMilliseconds }, { "uiMaxGapMs", worstIdleGap }, { "sawStartupGap", sawStartupGap }, { "lastBusyAtMs", lastBusyAtMs },
                { "stalls", idleStalls } // XrmToolBox's start-up work: its samples should show no XrmRun frame
            };
        }

        // Spec 10.5: the Steps tab ends on the run's final statuses even when its status changes land after the run's end. Before
        // it, how many changes came late in the cases above, as they ran (none held back), and the UI thread's SynchronizationContext.
        // Then each change is held back 400 ms, as an out-of-order post makes it: at the end the tab shows the run's result at once,
        // and the late changes that land after it change nothing. latesteps: the end leaves the steps as the last change showed
        // them and late changes still show, so the case FAILS.
        static async Task LateStepsCase(XrmRunControl control, List<Dictionary<string, object>> cases)
        {
            var check = new Dictionary<string, object> { { "label", "late step update" }, { "ok", false }, { "runFolder", new Dictionary<string, object> { { "ok", true } } } };
            cases.Add(check);
            check["naturalLateUpdates"] = ScriptTab.LateRunUpdates;
            check["syncContext"] = SynchronizationContext.Current?.GetType().FullName ?? "none";
            var tab = control.Active;
            string Steps() => string.Join(", ", tab.StepsTab.Steps.Select(s => s.Title + " " + s.Status)) + (tab.StepsTab.CleanupRowText == null ? "" : ", " + tab.StepsTab.CleanupRowText);
            const string final = "First Success, Second Success, Cleanup Success";
            try
            {
                control.SelectSideTab("Steps");
                control.Pane.Editor.Text = "using XrmRun;\npublic class LateSteps : IScript\n{\n" + TargetDev
                    + "    [Step(1, \"First\")] public void One(Ctx ctx) { ctx.Log(\"late one\"); System.Threading.Thread.Sleep(100); }\n"
                    + "    [Step(2, \"Second\")] public void Two(Ctx ctx) { ctx.Log(\"late two\"); System.Threading.Thread.Sleep(100); }\n"
                    + "    [Cleanup] public void Clean(Ctx ctx) { ctx.Log(\"late cleanup\"); }\n}";
                var listed = await WaitFor(() => Steps() == "First Pending, Second Pending, Cleanup Pending", 5000);
                var lateBefore = ScriptTab.LateRunUpdates;
                ScriptTab.StepUpdateDelayMs = 400;
                await control.RunAsync();
                var atEnd = Steps();
                await Task.Delay(1000);
                var later = Steps();
                var dropped = ScriptTab.LateRunUpdates - lateBefore;
                check["status"] = "listed " + listed + ", result " + control.LastResult?.Status + ", at the end [" + atEnd + "], 1 s later [" + later + "], late changes dropped " + dropped;
                check["ok"] = listed && control.LastResult?.Status == RunStatus.Success && atEnd == final && later == final && dropped > 0;
            }
            catch (Exception failed) { check["exception"] = failed.ToString(); }
            finally { ScriptTab.StepUpdateDelayMs = 0; }
            check["statusText"] = control.StatusText;
        }

        // Run history (spec 10.3): a script with a run folder whose run.json is broken lists it as Unreadable; two runs then show
        // newest first above it (each run's end reads the history again); a click on the older run shows its log in the tab's log
        // pane, marked as a past run, its run header linked; "Open the run folder" opens that folder; the next run clears the mark.
        // A script with 55 run folders lists 50 and "Show more", which lists them all.
        // history: a run's end doesn't read the history again, so the runs never show and the case FAILS.
        static async Task HistoryCase(XrmRunControl control, List<Dictionary<string, object>> cases, string repo)
        {
            var check = new Dictionary<string, object> { { "label", "run history" }, { "ok", false }, { "runFolder", new Dictionary<string, object> { { "ok", true } } } };
            cases.Add(check);
            var explorer = control.Explorer;
            string Listed() => string.Join(" / ", explorer.HistoryLines);
            var runs = Path.Combine(repo, ".xrmrun", "runs");
            var opened = new List<string>();
            var openFolder = explorer.OpenFolder;
            explorer.OpenFolder = opened.Add;
            try
            {
                var file = Path.Combine(repo, "scripts", "HistoryOne.cs");
                Directory.CreateDirectory(Path.GetDirectoryName(file));
                File.WriteAllText(file, "using XrmRun;\npublic class HistoryOne : IScript\n{\n" + TargetDev + "    public void Run(Ctx ctx) { ctx.Log(\"history says hi\"); }\n}");
                var broken = Path.Combine(runs, "HistoryOne", "20000101-000000-0bad");
                Directory.CreateDirectory(broken);
                File.WriteAllText(Path.Combine(broken, "run.json"), "{ not json");
                control.OpenFile(file);
                var tab = control.Active;
                var unreadable = await WaitFor(() => explorer.HistoryEntries.Count == 1 && explorer.HistoryEntries[0].Status == RunHistoryEntry.UnreadableStatus, 5000);
                check["before"] = "unreadable listed " + unreadable + ": [" + explorer.HistoryText + "] " + Listed();

                await tab.RunAsync();
                var first = tab.LastResult?.RunId;
                await tab.RunAsync();
                var second = tab.LastResult?.RunId;
                var listed = await WaitFor(() => explorer.HistoryEntries.Select(e => e.RunId).SequenceEqual(new[] { second, first, "20000101-000000-0bad" }), 5000)
                    && explorer.HistoryEntries[0].Status == "Success" && explorer.HistoryEntries[0].Details.StartsWith("dev · Manual · DryRun · ", StringComparison.Ordinal);
                check["twoRuns"] = "newest first " + listed + " (" + second + ", " + first + "): [" + explorer.HistoryText + "] " + Listed();

                // The older run's log: the past-run band, its run header linked to its folder, the script's line.
                explorer.ClickHistory(1);
                var shown = await WaitFor(() => tab.LogPane.PastRunId == first, 5000);
                var log = tab.LogText;
                var firstFolder = explorer.HistoryEntries[1].Folder;
                var headerLine = Enumerable.Range(0, tab.LogPane.Lines.Length).FirstOrDefault(i => tab.LogPane.Lines[i].StartsWith("Run " + first, StringComparison.Ordinal));
                var pastLog = shown && log.StartsWith("Past run " + first + " · Success", StringComparison.Ordinal) && log.Contains("history says hi")
                    && tab.LogPane.LinkOnLine(headerLine) == firstFolder && tab.LogPane.LinkOnLine(1) == firstFolder;
                check["pastLog"] = "shown " + pastLog + ", header link [" + tab.LogPane.LinkOnLine(headerLine) + "], status [" + tab.StatusText + "]: " + log.Replace("\n", " | ");

                explorer.OpenRunFolderAt(1);
                var folderOpened = opened.Count == 1 && opened[0] == firstFolder;
                check["openFolder"] = folderOpened + " [" + string.Join(", ", opened) + "]";

                await tab.RunAsync();
                var cleared = tab.LogPane.PastRunId == null && !tab.LogText.Contains("Past run")
                    && await WaitFor(() => explorer.HistoryEntries.Count == 4, 5000);
                check["nextRun"] = "mark cleared and listed " + cleared + ": " + Listed();

                // 55 run folders: 50 listed, then "Show more".
                var many = Path.Combine(repo, "scripts", "HistoryMany.cs");
                File.WriteAllText(many, "using XrmRun;\npublic class HistoryMany : IScript\n{\n" + TargetDev + "    public void Run(Ctx ctx) { }\n}");
                for (var i = 0; i < 55; i++)
                {
                    var folder = Path.Combine(runs, "HistoryMany", "20260101-00" + (i / 60).ToString("00") + (i % 60).ToString("00") + "-" + i.ToString("x4"));
                    Directory.CreateDirectory(folder);
                    File.WriteAllText(Path.Combine(folder, "run.json"), "{\"v\":1,\"status\":\"Success\",\"env\":\"dev\",\"mode\":\"Bridge\",\"dryRun\":true,\"durationMs\":1200}");
                }
                control.OpenFile(many);
                var paged = await WaitFor(() => explorer.HistoryLines.Count == 51, 5000) && explorer.HistoryLines.Last() == "Show more (5 older)"
                    && explorer.HistoryEntries[0].RunId == "20260101-000054-0036";
                explorer.ClickHistory(50);
                var all = await WaitFor(() => explorer.HistoryLines.Count == 55, 5000) && explorer.HistoryEntries.Last().RunId == "20260101-000000-0000";
                check["showMore"] = "50 and Show more " + paged + ", all " + all + ": " + explorer.HistoryLines.Count + " items, last [" + explorer.HistoryLines.LastOrDefault() + "]";

                check["ok"] = unreadable && listed && pastLog && folderOpened && cleared && paged && all;
            }
            catch (Exception failed) { check["exception"] = failed.ToString(); }
            finally { explorer.OpenFolder = openFolder; }
        }

        // State and run history per environment (spec 6.3, 10.3): step 1 runs on Contoso Dev (alias dev) and saves an id; the tab
        // moves to Contoso UAT (alias uat), the TargetEnv fix writes uat, and step 2 run alone there sees no id (state@uat.json is not
        // state@dev.json). The history on uat lists only the uat run, with the All environments box shown unticked; ticked, it lists
        // the dev run too, with its alias and tag, marked as another tag; its log's band says it was on another environment. Reset
        // state on uat deletes only uat's file. The box belongs to the tab: another tab shows it unticked, the first one ticked again.
        // historyalias: the history lists every alias's runs unticked too, so the case FAILS.
        static async Task PerAliasCase(XrmRunControl control, List<Dictionary<string, object>> cases, string repo)
        {
            var check = new Dictionary<string, object> { { "label", "state and history per alias" }, { "ok", false }, { "runFolder", new Dictionary<string, object> { { "ok", true } } } };
            cases.Add(check);
            var explorer = control.Explorer;
            string Listed() => string.Join(" / ", explorer.HistoryLines);
            var runs = Path.Combine(repo, ".xrmrun", "runs", "PerAlias");
            string devState = Path.Combine(runs, "state@dev.json"), uatState = Path.Combine(runs, "state@uat.json");
            var file = Path.Combine(repo, "scripts", "PerAlias.cs");
            // The cases after this one use the tab shown before it.
            var shownBefore = control.Active;
            var tabsBefore = control.Tabs.ToList();
            try
            {
                File.WriteAllText(file, "using XrmRun;\npublic class PerAlias : IScript\n{\n" + TargetDev
                    + "    [Step(1, \"Store\")] public void Store(Ctx ctx) { ctx.State[\"accountId\"] = new System.Guid(\"3f2504e0-4f89-11d3-9a0c-0305e82c3301\"); }\n"
                    + "    [Step(2, \"Read\")] public void Read(Ctx ctx) { ctx.Log(\"accountId \", ctx.State.ContainsKey(\"accountId\") ? ctx.State[\"accountId\"] : \"none\"); }\n}");
                control.OpenFile(file);
                var tab = control.Active;
                await control.RunAsync(1);
                var devRun = tab.LastResult?.RunId;
                var savedOnDev = tab.LastResult?.Status == RunStatus.Success && File.Exists(devState);

                // To Contoso UAT, TargetEnv fixed to uat, then step 2 alone.
                tab.PickConnection(control.Connections.First(c => c.Alias == "uat"));
                var bar = await WaitFor(() => tab.MismatchBarShown, 5000);
                tab.MismatchFixButton.PerformClick();
                var onUat = tab.Connection.Alias == "uat" && await WaitFor(() => !tab.MismatchBarShown, 5000);
                await control.RunAsync(2);
                var uatRun = tab.LastResult?.RunId;
                var step2 = tab.LastResult?.Status == RunStatus.Success && control.LogText.Contains("accountId none") && !control.LogText.Contains("accountId 3f2504e0");
                check["state"] = "saved on dev " + savedOnDev + ", bar " + bar + ", on uat " + onUat + ", step 2 on uat sees none " + step2 + ", uat file " + File.Exists(uatState);

                // The history on uat: only the uat run, the box shown unticked.
                var own = await WaitFor(() => explorer.HistoryEntries.Select(e => e.RunId).SequenceEqual(new[] { uatRun }) && explorer.HistoryAllEnvironmentsShown == false, 5000)
                    && explorer.HistoryLines[0].Contains("| uat · Manual");
                check["ownHistory"] = own + ", box " + explorer.HistoryAllEnvironmentsShown + ": " + Listed();

                // All environments: both runs, alias and tag, the dev run marked as another tag; its log says another environment.
                explorer.TickAllEnvironments(true);
                var all = await WaitFor(() => explorer.HistoryEntries.Select(e => e.RunId).SequenceEqual(new[] { uatRun, devRun }), 5000)
                    && tab.HistoryAllEnvironments && explorer.HistoryLines[0].Contains("| uat · UAT · Manual") && !explorer.HistoryLines[0].Contains("other tag")
                    && explorer.HistoryLines[1].Contains("| dev · Dev · Manual") && explorer.HistoryLines[1].EndsWith(" | other tag Dev", StringComparison.Ordinal);
                check["allHistory"] = all + ": " + Listed();
                explorer.ClickHistory(1);
                var band = await WaitFor(() => tab.LogPane.PastRunId == devRun, 5000)
                    && tab.LogText.Contains("Another environment: this run was on dev (Dev), not on this tab's uat.");
                check["band"] = band + ": " + tab.LogText.Split('\n').Take(3).Aggregate((a, b) => a + " | " + b);

                // Reset state on uat: only uat's file goes.
                await control.RunAsync(1);
                var uatSaved = File.Exists(uatState);
                control.SelectSideTab("Steps");
                control.ConfirmReset = () => true;
                var before = control.StatusText;
                control.StepsTab.ResetButton.PerformClick();
                await WaitFor(() => control.StatusText != before, 5000);
                control.ConfirmReset = null;
                var reset = uatSaved && !File.Exists(uatState) && File.Exists(devState) && string.Equals(control.StatusText, "State reset: deleted " + uatState, StringComparison.OrdinalIgnoreCase);
                check["reset"] = reset + ", status [" + control.StatusText + "]";

                // The box belongs to the tab.
                control.OpenFile(Path.Combine(repo, "scripts", "RunOpen.cs"));
                var other = control.Active;
                var otherUnticked = other != tab && !other.HistoryAllEnvironments && await WaitFor(() => explorer.HistoryAllEnvironmentsShown != true, 5000);
                control.ShowTab(tab);
                var tickedAgain = await WaitFor(() => explorer.HistoryAllEnvironmentsShown == true && explorer.HistoryEntries.Count == 3, 5000);
                check["perTab"] = "other tab unticked " + otherUnticked + ", first tab ticked again " + tickedAgain;

                check["ok"] = savedOnDev && bar && onUat && step2 && own && all && band && reset && otherUnticked && tickedAgain;
                explorer.TickAllEnvironments(false);
            }
            catch (Exception failed) { check["exception"] = failed.ToString(); }
            finally
            {
                control.ConfirmReset = null;
                foreach (var opened in control.Tabs.Except(tabsBefore).ToList()) if (!opened.Running) control.CloseTab(opened);
                if (control.Tabs.Contains(shownBefore)) control.ShowTab(shownBefore);
            }
        }

        // Explorer (spec 10.1, 10.3): the scripts root is the repo folder by default, so the scripts the cases before wrote show and
        // .xrmrun (their run folders) doesn't. Files created on disk show (a burst of them read at most three times, never per file), one in
        // a bin folder never; a file renamed moves, a folder renamed too; search keeps the matching names and says when none does; a
        // click opens a tab and a second one shows that tab again; the connections list both fake connections with their tags, a
        // click moves the shown tab, and the list is locked while that tab runs; a file deleted on disk goes.
        // explorer: nothing is watched, so the tree never follows the disk and the case FAILS.
        static async Task ExplorerCase(XrmRunControl control, List<Dictionary<string, object>> cases, string repo)
        {
            var check = new Dictionary<string, object> { { "label", "explorer" }, { "ok", false }, { "runFolder", new Dictionary<string, object> { { "ok", true } } } };
            cases.Add(check);
            var explorer = control.Explorer;
            string Tree() => string.Join(" / ", explorer.TreeLines);
            bool Shows(string line) => explorer.TreeLines.Any(l => l.Trim() == line);
            var folder = Path.Combine(repo, "explorer");
            var one = Path.Combine(folder, "ExplorerOne.cs");
            try
            {
                var start = await WaitFor(() => Shows("RunOpen.cs"), 5000) && explorer.Folder == repo && Shows("scripts\\") && !explorer.TreeLines.Any(l => l.Contains(".xrmrun"));
                check["start"] = "folder [" + explorer.Folder + "], " + start + ": " + Tree();

                // Created on disk: they show once the changes stop for a moment; the bin folder's script never does.
                var reads = explorer.Reads;
                Directory.CreateDirectory(folder);
                for (var i = 1; i <= 5; i++) File.WriteAllText(Path.Combine(folder, "Burst" + i + ".cs"), "// burst");
                File.WriteAllText(one, "using XrmRun;\npublic class ExplorerOne : IScript\n{\n" + TargetDev
                    + "    public void Run(Ctx ctx)\n    {\n        ctx.Log(\"explorer says hi\");\n        for (var i = 0; i < 30; i++) { ctx.CheckCancel(); System.Threading.Thread.Sleep(50); }\n    }\n}");
                Directory.CreateDirectory(Path.Combine(repo, "tools", "bin"));
                File.WriteAllText(Path.Combine(repo, "tools", "bin", "Hidden.cs"), "// hidden");
                var created = await WaitFor(() => Shows("ExplorerOne.cs") && Shows("Burst5.cs"), 5000);
                await Task.Delay(1000); // any read still due comes now
                var burstReads = explorer.Reads - reads;
                var hidden = !Shows("Hidden.cs") && !Shows("tools\\");
                check["created"] = "shown " + created + ", reads " + burstReads + ", bin hidden " + hidden + ": " + Tree();

                // Renamed on disk: the file moves, then its folder.
                var two = Path.Combine(folder, "ExplorerTwo.cs");
                File.Move(one, two);
                var renamed = await WaitFor(() => Shows("ExplorerTwo.cs") && !Shows("ExplorerOne.cs"), 5000);
                var movedFolder = Path.Combine(repo, "explorer2");
                Directory.Move(folder, movedFolder);
                folder = movedFolder;
                two = Path.Combine(folder, "ExplorerTwo.cs");
                var folderRenamed = await WaitFor(() => Shows("explorer2\\") && !Shows("explorer\\"), 5000);
                check["renamed"] = "file " + renamed + ", folder " + folderRenamed + ": " + Tree();

                // Search by file name, ignoring case.
                explorer.SearchBox.Text = "explorertwo";
                var found = Tree();
                explorer.SearchBox.Text = "zzz";
                var none = explorer.NoteText;
                explorer.SearchBox.Text = "";
                var searched = found == "explorer2\\ /   ExplorerTwo.cs" && none == "No script matches \"zzz\"." && Shows("Burst1.cs") && explorer.NoteText == "";
                check["search"] = "[" + found + "], none [" + none + "], " + searched;

                // A click opens the script in a tab (selected in the tree); from another tab, a second click shows that tab again.
                var clicked = explorer.ClickScript(@"explorer2\ExplorerTwo.cs");
                var tab = control.Active;
                var opened = clicked && ScriptTabs.SamePath(tab.Pane.FilePath, two) && explorer.SelectedScript == @"explorer2\ExplorerTwo.cs";
                control.OpenFile(Path.Combine(repo, "scripts", "RunOpen.cs"));
                var count = control.Tabs.Count;
                var otherShown = control.Active != tab;
                explorer.ClickScript(@"explorer2\ExplorerTwo.cs");
                var again = otherShown && control.Active == tab && control.Tabs.Count == count;
                check["click"] = "opened " + opened + " [" + tab.Pane.FilePath + "], shown again " + again + ", tabs " + count + " -> " + control.Tabs.Count;

                // The connections, the shown tab's marked; a click moves the shown tab there and back; locked while the tab runs.
                var listed = explorer.ConnectionsText;
                explorer.ClickConnection(1);
                var moved = tab.Connection.Alias == "uat" && explorer.ConnectionsText.StartsWith("Contoso Dev (dev) Dev | > Contoso UAT (uat) UAT", StringComparison.Ordinal);
                explorer.ClickConnection(0);
                var back = tab.Connection.Alias == "dev";
                var run = tab.RunAsync();
                await WaitFor(() => tab.Running, LogWaitMs);
                var locked = explorer.ConnectionsText;
                explorer.ClickConnection(1);
                var stayed = tab.Connection.Alias == "dev";
                await run;
                var unlocked = !explorer.ConnectionsText.EndsWith("(locked)", StringComparison.Ordinal);
                var connections = listed == "> Contoso Dev (dev) Dev | Contoso UAT (uat) UAT" && moved && back && locked.EndsWith("(locked)", StringComparison.Ordinal) && stayed && unlocked
                    && tab.LastResult?.Status == RunStatus.Success;
                check["connections"] = "[" + listed + "], moved " + moved + ", back " + back + ", running [" + locked + "], stayed " + stayed + ", unlocked " + unlocked + ", run " + tab.LastResult?.Status;

                // Deleted on disk: the file goes; the folder with it.
                control.CloseTab(tab);
                File.Delete(two);
                var deleted = await WaitFor(() => !Shows("ExplorerTwo.cs") && Shows("Burst1.cs"), 5000);
                Directory.Delete(folder, true);
                var folderGone = await WaitFor(() => !Shows("explorer2\\"), 5000);
                check["deleted"] = "file " + deleted + ", folder " + folderGone + ": " + Tree();

                check["ok"] = start && created && burstReads >= 1 && burstReads <= 3 && hidden && renamed && folderRenamed && searched && opened && again && connections && deleted && folderGone;
            }
            catch (Exception failed) { check["exception"] = failed.ToString(); }
        }

        // Multi-connection (spec 7.7, 8.1, 10.2): a file aimed at uat, open on the main connection (Contoso Dev), shows the TargetEnv
        // bar laid over the editor (the editor keeps its size); Add a connection adds the made-up Contoso UAT and moves the tab there
        // (bar, Policy tab and alias follow, the bar goes); a tab on each connection runs at once, each run.json naming its connection;
        // UAT's bridge switch on gives a second pipe beside dev's, which runs the uat file in its tab; moving the tab back to Contoso
        // Dev brings the bar back and stops the uat pipe; the bar's fix writes "dev" into the file's TargetEnv literal alone.
        // retarget: a pick in the dropdown leaves the tab on its connection, so the case FAILS.
        static async Task MultiConnectionCase(XrmRunControl control, List<Dictionary<string, object>> cases, string repo)
        {
            var check = new Dictionary<string, object> { { "label", "multi-connection" }, { "ok", false }, { "runFolder", new Dictionary<string, object> { { "ok", true } } } };
            cases.Add(check);
            var folder = Path.Combine(repo, "scripts");
            Directory.CreateDirectory(folder);
            string Write(string name, string alias, string marker)
            {
                var path = Path.Combine(folder, name + ".cs");
                File.WriteAllText(path, "using XrmRun;\npublic class " + name + " : IScript\n{\n    const string TargetEnv = \"" + alias + "\"; // @host type=env\n"
                    + "    public void Run(Ctx ctx)\n    {\n        ctx.Log(\"" + marker + "\");\n        for (var i = 0; i < 30; i++) { ctx.CheckCancel(); System.Threading.Thread.Sleep(50); }\n    }\n}");
                return path;
            }
            string devPath = Write("MultiDev", "dev", "dev says hi"), uatPath = Write("MultiUat", "uat", "uat says hi");
            var uatSource = File.ReadAllText(uatPath);
            var uatColor = TagColors.Of(EnvironmentTag.UAT);
            string Env(RunResult result) => result == null ? null : ReadJson(Path.Combine(result.RunFolder, "run.json"))?["env"] + " " + ReadJson(Path.Combine(result.RunFolder, "run.json"))?["connection"];
            try
            {
                control.OpenFile(devPath);
                var devTab = control.Active;
                control.OpenFile(uatPath);
                var uatTab = control.Active;
                var before = uatTab.EditorLayout;
                var barOnDev = await WaitFor(() => uatTab.MismatchBarShown, 5000);
                var barLayout = uatTab.EditorLayout;
                var barText = uatTab.MismatchBarText;
                var overlaid = barOnDev && barLayout.Size == before.Size && before.TopMargin == 0 && barLayout.TopMargin > 0;
                var devTabNoBar = !devTab.MismatchBarShown;
                check["bar"] = "shown " + barOnDev + " [" + barText + "], fix [" + uatTab.MismatchFixButton.Text + "], editor " + before + " -> " + barLayout + ", dev tab bar " + devTab.MismatchBarShown;

                // Add a connection: the made-up Contoso UAT, and the tab moves to it.
                var offered = string.Join(" | ", uatTab.ConnectionBox.Items.Cast<object>());
                uatTab.PickConnection(ScriptTab.AddConnectionItem);
                var moved = uatTab.Connection.Alias == "uat" && uatTab.ConnectionBarText.StartsWith("Contoso UAT · UAT · https://contoso-uat.crm.example/", StringComparison.Ordinal)
                    && uatTab.ConnectionBarColor == uatColor && uatTab.PolicyTab.AliasBox.Text == "uat" && devTab.Connection.Alias == "dev" && control.Connections.Count == 2
                    && uatTab.ConnectionBox.SelectedItem == uatTab.Connection;
                var barGone = await WaitFor(() => !uatTab.MismatchBarShown, 5000) && uatTab.EditorLayout == before;
                check["retarget"] = "offered [" + offered + "], now [" + string.Join(" | ", uatTab.ConnectionBox.Items.Cast<object>()) + "], bar [" + uatTab.ConnectionBarText + "], alias box ["
                    + uatTab.PolicyTab.AliasBox.Text + "], moved " + moved + ", bar gone " + barGone;

                // A tab on each connection runs at once.
                var devRun = devTab.RunAsync();
                await WaitFor(() => devTab.LogText.Contains("dev says hi"), LogWaitMs);
                var uatRun = uatTab.RunAsync();
                var together = await WaitFor(() => devTab.Running && uatTab.Running && uatTab.LogText.Contains("uat says hi"), LogWaitMs) && devTab.Running;
                await Task.WhenAll(devRun, uatRun);
                var bothRan = devTab.LastResult?.Status == RunStatus.Success && uatTab.LastResult?.Status == RunStatus.Success
                    && Env(devTab.LastResult) == "dev Contoso Dev" && Env(uatTab.LastResult) == "uat Contoso UAT";
                check["parallel"] = "together " + together + ", " + devTab.LastResult?.Status + " [" + Env(devTab.LastResult) + "], " + uatTab.LastResult?.Status + " [" + Env(uatTab.LastResult) + "]";

                // UAT's bridge switch on: a second pipe beside dev's; a bridge run of the uat file lands in its tab.
                control.ShowTab(uatTab);
                uatTab.PolicyTab.BridgeOnBox.Checked = true;
                var twoPipes = await WaitFor(() => PipeUp("uat") && PipeUp("dev"), 5000) && control.BridgeStateText == "Bridge on · " + @"\\.\pipe\xrmrun-uat";
                var uatLog = uatTab.LogText;
                var lines = await Task.Run(() => AskBridgeForLines(new BridgeRequest(BridgeCommand.Run, uatPath, null, true).ToLine(), 30000, "uat"));
                await WaitFor(() => !uatTab.Running, 10000);
                var bridged = (string)ResultOf(lines?.LastOrDefault())?["status"] == "Success" && (string)ResultOf(lines?.LastOrDefault())?["env"] == "uat"
                    && uatTab.LogText != uatLog && uatTab.LogText.Contains(BridgeResponse.LogPrefix + "uat says hi") && control.Tabs.Count(t => ScriptTabs.SamePath(t.Pane.FilePath, uatPath)) == 1;
                check["pipes"] = "both up " + twoPipes + " [" + control.BridgeStateText + "], uat bridge run " + ResultOf(lines?.LastOrDefault())?["status"] + " in its tab " + bridged;

                // Back to Contoso Dev: the bar comes back, the uat pipe goes (no tab shows UAT), the fix writes dev into the file.
                uatTab.PickConnection(control.Connections[0]);
                var back = uatTab.Connection.Alias == "dev" && await WaitFor(() => uatTab.MismatchBarShown && !PipeUp("uat") && PipeUp("dev"), 5000);
                uatTab.MismatchFixButton.PerformClick();
                var fixedFile = File.ReadAllText(uatPath) == uatSource.Replace("TargetEnv = \"uat\";", "TargetEnv = \"dev\";") && !uatTab.Pane.IsDirty
                    && await WaitFor(() => !uatTab.MismatchBarShown, 5000) && uatTab.EditorLayout == before;
                check["fix"] = "back " + back + ", file [" + File.ReadAllText(uatPath).Split('\n').FirstOrDefault(l => l.Contains("TargetEnv")) + "], fixed " + fixedFile + ", status [" + uatTab.StatusText + "]";

                check["ok"] = barOnDev && barText == "TargetEnv is \"uat\" but this tab runs on Contoso Dev (alias \"dev\"). XrmRun blocks runs here until they match." && overlaid && devTabNoBar
                    && offered == "Contoso Dev (dev) | " + ScriptTab.AddConnectionItem && moved && barGone && together && bothRan && twoPipes && bridged && back && fixedFile;
                control.CloseTab(uatTab);
                control.CloseTab(devTab);
            }
            catch (Exception failed) { check["exception"] = failed.ToString(); }
        }

        // True while a pipe of that alias exists.
        static bool PipeUp(string alias) => Directory.GetFiles(@"\\.\pipe\").Any(p => p.EndsWith(@"\" + BridgeAlias.PipeName(alias), StringComparison.OrdinalIgnoreCase));

        // Script tabs (spec 6.4, 8.5, 10.1, 10.4): opening an open file shows its tab; two tabs run at once, each locked alone, each with
        // its own log and Steps; a running tab can't be closed; a bridge run lands in the tab of its file (shown, as the tab shown is
        // idle), or in a new tab left behind the tab shown while that one runs; a dirty tab asks before it closes; the files of the last
        // session come back clean. tabroute: every bridge run runs in the tab shown, so the routing checks FAIL.
        static async Task ScriptTabsCase(XrmRunControl control, List<Dictionary<string, object>> cases, string repo)
        {
            var check = new Dictionary<string, object> { { "label", "script tabs" }, { "ok", false }, { "runFolder", new Dictionary<string, object> { { "ok", true } } } };
            cases.Add(check);
            var folder = Path.Combine(repo, "scripts");
            Directory.CreateDirectory(folder);
            string Write(string name, string step, string marker)
            {
                var path = Path.Combine(folder, name + ".cs");
                File.WriteAllText(path, "using XrmRun;\npublic class " + name + " : IScript\n{\n" + TargetDev + "    [Step(1, \"" + step + "\")] public void One(Ctx ctx)\n    {\n"
                    + "        ctx.Log(\"" + marker + "\");\n        for (var i = 0; i < 30; i++) { ctx.CheckCancel(); System.Threading.Thread.Sleep(50); }\n    }\n}");
                return path;
            }
            string alphaPath = Write("TabAlpha", "Alpha step", "alpha says hi"), betaPath = Write("TabBeta", "Beta step", "beta says hi"),
                gammaPath = Write("TabGamma", "Gamma step", "gamma says hi");
            var betaSource = File.ReadAllText(betaPath);
            ScriptTab TabOf(string path) => control.Tabs.FirstOrDefault(t => ScriptTabs.SamePath(t.Pane.FilePath, path));
            string Steps(ScriptTab tab) => string.Join(", ", tab.StepsTab.Steps.Select(s => s.Title + " " + s.Status));

            // Open twice: the second shows the first tab again.
            var before = control.Tabs.Count;
            control.OpenFile(alphaPath);
            var alpha = control.Active;
            control.OpenFile(betaPath);
            var beta = control.Active;
            control.OpenFile(alphaPath);
            var refocused = control.Active == alpha && control.Tabs.Count == before + 2;
            var saved = control.ReloadSettings().OpenScripts;
            var sessionSaved = saved.Any(p => ScriptTabs.SamePath(p, alphaPath)) && saved.Any(p => ScriptTabs.SamePath(p, betaPath));
            check["open"] = "tabs " + before + " -> " + control.Tabs.Count + ", shown " + control.Active.Title + ", session [" + string.Join(", ", saved.Select(Path.GetFileName)) + "]";

            // Two runs at once: the first locks its tab alone; then both are locked, each logs and shows its own steps.
            var alphaRun = alpha.RunAsync();
            await WaitFor(() => alpha.LogText.Contains("alpha says hi"), LogWaitMs);
            var lockedAlone = alpha.LockBarShown && alpha.Pane.Editor.IsReadOnly && alpha.Title.StartsWith("▶ ", StringComparison.Ordinal) && !beta.LockBarShown && !beta.Pane.Editor.IsReadOnly && !beta.Running;
            var betaRun = beta.RunAsync();
            var together = await WaitFor(() => alpha.Running && beta.Running && beta.LogText.Contains("beta says hi"), LogWaitMs) && alpha.Running;
            var bothLocked = alpha.LockBarShown && beta.LockBarShown && beta.Pane.Editor.IsReadOnly;
            var closeRefused = !control.CloseTab(beta) && control.Tabs.Contains(beta) && control.Active == beta && beta.StatusText.StartsWith("This tab has a run in progress.", StringComparison.Ordinal);
            await Task.WhenAll(alphaRun, betaRun);
            var ownLogs = !alpha.LogText.Contains("beta says hi") && !beta.LogText.Contains("alpha says hi");
            var ownSteps = Steps(alpha) == "Alpha step Success" && Steps(beta) == "Beta step Success";
            var bothPassed = alpha.LastResult?.Status == RunStatus.Success && beta.LastResult?.Status == RunStatus.Success && alpha.LastResult.RunFolder != beta.LastResult.RunFolder
                && !alpha.Running && !beta.Running && !alpha.LockBarShown && !beta.LockBarShown;
            check["parallel"] = "alone " + lockedAlone + ", together " + together + ", both locked " + bothLocked + ", close refused " + closeRefused + ", own logs " + ownLogs
                + ", steps [" + Steps(alpha) + "] [" + Steps(beta) + "], results " + alpha.LastResult?.Status + "/" + beta.LastResult?.Status;

            // A bridge run of beta while alpha is shown and idle: beta's tab runs it, and is shown.
            control.ShowTab(alpha);
            var alphaLog = alpha.LogText;
            var betaLines = await Task.Run(() => AskBridgeForLines(new BridgeRequest(BridgeCommand.Run, betaPath, null, true).ToLine(), 30000));
            await WaitFor(() => !beta.Running, 10000);
            var routed = (string)ResultOf(betaLines?.LastOrDefault())?["status"] == "Success" && beta.LogText.Contains(BridgeResponse.LogPrefix + "beta says hi")
                && alpha.LogText == alphaLog && control.Active == beta;
            // A bridge run of a file not open while alpha has a run of its own: a new tab runs it, behind alpha.
            control.ShowTab(alpha);
            var alphaAgain = alpha.RunAsync();
            await WaitFor(() => alpha.LogText.Contains("alpha says hi"), LogWaitMs);
            var gammaLines = await Task.Run(() => AskBridgeForLines(new BridgeRequest(BridgeCommand.Run, gammaPath, null, true).ToLine(), 30000));
            var gamma = TabOf(gammaPath);
            await WaitFor(() => gamma != null && !gamma.Running, 10000);
            var behind = (string)ResultOf(gammaLines?.LastOrDefault())?["status"] == "Success" && gamma != null && gamma.LogText.Contains(BridgeResponse.LogPrefix + "gamma says hi")
                && !alpha.LogText.Contains("gamma says hi") && control.Active == alpha;
            await alphaAgain;
            check["bridge"] = "beta: tab " + control.Tabs.Contains(beta) + ", routed " + routed + "; gamma: tab " + (gamma?.Title ?? "none") + ", shown " + control.Active.Title + ", ok " + behind;

            // A dirty tab asks before it closes: Cancel keeps it, No closes it without saving.
            beta.Pane.Editor.Document.Insert(0, "// an edit\n");
            var dirtyTitle = beta.Title;
            var asked = 0;
            control.ConfirmClose = tab => { asked++; return DialogResult.Cancel; };
            var keptOnCancel = !control.CloseTab(beta) && control.Tabs.Contains(beta);
            control.ConfirmClose = tab => { asked++; return DialogResult.No; };
            var closedOnNo = control.CloseTab(beta) && !control.Tabs.Contains(beta) && File.ReadAllText(betaPath) == betaSource;
            control.ConfirmClose = null;
            var cleanClosed = control.CloseTab(alpha) && (gamma == null || control.CloseTab(gamma));
            var sessionAfter = control.ReloadSettings().OpenScripts;
            var dropped = !sessionAfter.Any(p => ScriptTabs.SamePath(p, betaPath) || ScriptTabs.SamePath(p, alphaPath));
            check["close"] = "dirty title [" + dirtyTitle + "], asked " + asked + ", kept on Cancel " + keptOnCancel + ", closed on No " + closedOnNo + ", clean closed " + cleanClosed
                + ", session dropped them " + dropped;

            // The last session's files come back clean (a missing one is left out), with the tab that was shown.
            control.Settings.OpenScripts = new List<string> { betaPath, Path.Combine(folder, "Gone.cs"), alphaPath };
            control.Settings.ShownScript = betaPath;
            control.RestoreSession();
            ScriptTab betaBack = TabOf(betaPath), alphaBack = TabOf(alphaPath);
            var restored = betaBack != null && alphaBack != null && !betaBack.Pane.IsDirty && betaBack.Pane.Editor.Text == betaSource && control.Active == betaBack
                && !betaBack.Title.StartsWith("●", StringComparison.Ordinal) && TabOf(Path.Combine(folder, "Gone.cs")) == null;
            check["restore"] = "beta " + (betaBack?.Title ?? "none") + ", alpha " + (alphaBack?.Title ?? "none") + ", shown " + control.Active.Title;

            // Yes saves the edit to the file, then closes the tab.
            var savedOnYes = false;
            if (alphaBack != null)
            {
                alphaBack.Pane.Editor.Document.Insert(0, "// kept\n");
                control.ConfirmClose = tab => DialogResult.Yes;
                savedOnYes = control.CloseTab(alphaBack) && File.ReadAllText(alphaPath).StartsWith("// kept\n", StringComparison.Ordinal) && TabOf(alphaPath) == null;
                control.ConfirmClose = null;
            }
            check["savedOnYes"] = savedOnYes;

            check["ok"] = refocused && sessionSaved && lockedAlone && together && bothLocked && closeRefused && ownLogs && ownSteps && bothPassed && routed && behind
                && dirtyTitle == "● TabBeta.cs" && asked == 2 && keptOnCancel && closedOnNo && cleanClosed && dropped && restored && savedOnYes;
            check["statusText"] = control.StatusText;
        }

        // Script files (spec 10.4): New refuses a file outside the repo folder, then writes the template (valid, ScriptName = file name)
        // and opens it clean; a Params edit on the clean buffer is saved at once; Save As writes the buffer to another folder, the tab
        // follows the new file (header, session, outside edits) with its ScriptName, the old file stays; an outside edit asks only in
        // the dirty tab, which is shown first, and reloads the clean one without asking; a file deleted on disk leaves its tab dirty with
        // its text, and Save writes it back; closing the tool with dirty tabs asks once, listing them: Cancel keeps it open when the tab
        // alone closes, isn't offered when XrmToolBox closes all, and Save all saves them.
        // saveas: the tab stays on its old file after Save As; deleted: a deleted file leaves its tab clean and silent (each FAILS).
        static async Task ScriptFilesCase(XrmRunControl control, List<Dictionary<string, object>> cases, string repo)
        {
            var check = new Dictionary<string, object> { { "label", "script files" }, { "ok", false }, { "runFolder", new Dictionary<string, object> { { "ok", true } } } };
            cases.Add(check);
            var folder = Path.Combine(repo, "files");
            Directory.CreateDirectory(folder);
            string created = Path.Combine(folder, "FromTemplate.cs"), moved = Path.Combine(folder, "moved", "Moved.cs"), other = Path.Combine(folder, "Other.cs");
            var outside = Path.Combine(Path.GetTempPath(), "XrmRunSelfTestOutside.cs");
            var suggested = new List<string>();
            ScriptTab tab = null, otherTab = null;
            var leftDirty = new List<ScriptTab>();
            try
            {
                // New: outside the repo folder refused; inside, the template, opened clean in a tab, valid.
                control.Settings.NewScriptTargetEnv = "dev";
                control.PickScriptPath = (title, path) => { suggested.Add(title + " " + path); return outside; };
                control.ToolbarButton("New").PerformClick();
                var outsideRefused = control.StatusText.StartsWith("No script created. ", StringComparison.Ordinal) && control.StatusText.Contains("outside the repo folder") && !File.Exists(outside);
                check["outside"] = outsideRefused + " [" + control.StatusText + "]";
                control.PickScriptPath = (title, path) => { suggested.Add(title + " " + path); return created; };
                control.ToolbarButton("New").PerformClick();
                tab = control.Active;
                var template = ScriptHost.NewScript(created, "dev");
                var newOk = File.Exists(created) && File.ReadAllText(created) == template && ScriptTabs.SamePath(tab.Pane.FilePath, created) && tab.Pane.Editor.Text == template
                    && !tab.Pane.IsDirty && tab.Title == "FromTemplate.cs";
                await tab.ValidateAsync();
                var valid = tab.LastValidate?.Status == ValidateStatus.Valid && tab.LastValidate.ScriptName == "FromTemplate";
                check["new"] = "file " + newOk + ", tab [" + tab.Title + "], validate [" + tab.StatusText + "] " + valid;

                // A Params edit on the clean buffer is saved at once (the agent sees it).
                control.SelectSideTab("Params");
                var pane = control.ParamsTab;
                await WaitFor(() => pane.InputOf("DryRun") is CheckBox, 8000);
                if (pane.InputOf("DryRun") is CheckBox dryRun) dryRun.Checked = false;
                var afterParam = template.Replace("DryRun = true;", "DryRun = false;");
                var paramSaved = File.ReadAllText(created) == afterParam && !tab.Pane.IsDirty;
                check["params"] = paramSaved;

                // Save As: the edited buffer goes to another folder with its ScriptName; the tab follows it; the old file stays.
                tab.Pane.Editor.Document.Insert(0, "// moved\r\n");
                var expectedMoved = tab.Pane.Editor.Text.Replace("ScriptName = \"FromTemplate\";", "ScriptName = \"Moved\";");
                control.PickScriptPath = (title, path) => { suggested.Add(title + " " + path); return moved; };
                control.ToolbarButton("Save As").PerformClick();
                var session = control.ReloadSettings().OpenScripts;
                var movedOk = File.Exists(moved) && File.ReadAllText(moved) == expectedMoved && ScriptTabs.SamePath(tab.Pane.FilePath, moved) && tab.Title == "Moved.cs"
                    && !tab.Pane.IsDirty && File.ReadAllText(created) == afterParam && session.Any(p => ScriptTabs.SamePath(p, moved)) && !session.Any(p => ScriptTabs.SamePath(p, created));
                File.WriteAllText(moved, expectedMoved + "// outside\r\n");
                var follows = await WaitFor(() => tab.Pane.Editor.Text.EndsWith("// outside\r\n", StringComparison.Ordinal) && !tab.Pane.IsDirty, 5000);
                check["saveAs"] = "moved " + movedOk + ", tab [" + tab.Title + "] on [" + tab.Pane.FilePath + "], watches it " + follows + ", status [" + tab.StatusText + "]";

                // Outside edits, per tab: the dirty tab asks (shown first), the clean one not shown reloads without asking.
                File.WriteAllText(other, "using XrmRun;\npublic class Other : IScript\n{\n" + TargetDev + "    public void Run(Ctx ctx) { ctx.Log(\"other\"); }\n}");
                control.OpenFile(other);
                otherTab = control.Active;
                otherTab.Pane.Editor.Document.Insert(0, "// mine\n");
                control.ShowTab(tab);
                var asked = 0;
                var shownWhenAsked = false;
                control.ConfirmReload = () => { asked++; shownWhenAsked = control.Active == otherTab; return false; };
                File.WriteAllText(other, File.ReadAllText(other).Replace("\"other\"", "\"theirs\""));
                await WaitFor(() => asked > 0, 5000);
                var kept = asked == 1 && shownWhenAsked && otherTab.Pane.IsDirty && otherTab.Pane.Editor.Text.StartsWith("// mine\n", StringComparison.Ordinal) && !otherTab.Pane.Editor.Text.Contains("theirs");
                File.WriteAllText(moved, expectedMoved + "// again\r\n");
                var reloaded = await WaitFor(() => tab.Pane.Editor.Text.EndsWith("// again\r\n", StringComparison.Ordinal), 5000) && !tab.Pane.IsDirty && asked == 1 && control.Active == otherTab;
                check["outsideEdits"] = "asked " + asked + ", shown when asked " + shownWhenAsked + ", dirty kept " + kept + ", clean reloaded " + reloaded;

                // Deleted on disk: the tab keeps its text as unsaved and says so; Save writes it back.
                var text = tab.Pane.Editor.Text;
                File.Delete(moved);
                var noticed = await WaitFor(() => tab.Pane.IsDirty && tab.StatusText.Contains("was deleted on disk"), 5000) && tab.Pane.Editor.Text == text && tab.Title == "● Moved.cs";
                check["deletedStatus"] = tab.StatusText;
                control.ShowTab(tab);
                control.ToolbarButton("Save").PerformClick();
                var savedBack = File.Exists(moved) && File.ReadAllText(moved) == text && !tab.Pane.IsDirty;
                check["deleted"] = "noticed " + noticed + ", title [" + tab.Title + "], saved back " + savedBack;

                // Closing with dirty tabs asks once, listing them; Cancel only when the tool's tab alone closes; Save all saves them.
                tab.Pane.Editor.Document.Insert(0, "// close\r\n");
                // Tabs the cases before left with edits (the starter tab's runs) stay out of the question; they get their edits back after.
                leftDirty.AddRange(control.Tabs.Where(t => t != tab && t != otherTab && t.Pane.IsDirty));
                foreach (var left in leftDirty) left.Pane.Editor.IsModified = false;
                var questions = new List<string>();
                var answer = DialogResult.Cancel;
                control.AnswerUnsavedTabs = (files, canCancel) => { questions.Add(string.Join(", ", files.Select(Path.GetFileName)) + " cancel " + canCancel); return answer; };
                var keptOpen = !control.AskBeforeClose(new XrmToolBox.Extensibility.PluginCloseInfo(XrmToolBox.Extensibility.ToolBoxCloseReason.CloseCurrent)) && tab.Pane.IsDirty && otherTab.Pane.IsDirty;
                var closesAnyway = control.AskBeforeClose(new XrmToolBox.Extensibility.PluginCloseInfo(XrmToolBox.Extensibility.ToolBoxCloseReason.CloseAll)) && File.ReadAllText(moved) == text;
                answer = DialogResult.Yes;
                var savedAll = control.AskBeforeClose(new XrmToolBox.Extensibility.PluginCloseInfo(XrmToolBox.Extensibility.ToolBoxCloseReason.CloseMiddleClick)) && !tab.Pane.IsDirty && !otherTab.Pane.IsDirty
                    && File.ReadAllText(moved).StartsWith("// close\r\n", StringComparison.Ordinal) && File.ReadAllText(other).StartsWith("// mine\n", StringComparison.Ordinal);
                var asks = string.Join(" | ", questions);
                check["close"] = "[" + asks + "], kept open " + keptOpen + ", closes anyway " + closesAnyway + ", saved all " + savedAll;
                check["suggested"] = string.Join(" | ", suggested);

                check["ok"] = outsideRefused && newOk && valid && paramSaved && movedOk && follows && kept && reloaded && noticed && savedBack
                    && asks == "Moved.cs, Other.cs cancel True | Moved.cs, Other.cs cancel False | Moved.cs, Other.cs cancel True" && keptOpen && closesAnyway && savedAll;
            }
            catch (Exception failed) { check["exception"] = failed.ToString(); }
            finally
            {
                control.PickScriptPath = null;
                control.ConfirmReload = null;
                control.AnswerUnsavedTabs = null;
                foreach (var left in leftDirty) left.Pane.Editor.IsModified = true;
                foreach (var open in new[] { otherTab, tab }.Where(t => t != null && control.Tabs.Contains(t)))
                {
                    open.Pane.Editor.IsModified = false; // a failed check may leave edits: closing doesn't ask
                    control.CloseTab(open);
                }
            }
        }

        // layera: leaves Data write allowed, so the Create goes out and the case fails.
        static async Task LayerACase(XrmRunControl control, List<Dictionary<string, object>> cases)
        {
            var policy = LayerAPolicy.Defaults(EnvironmentTag.Dev);
            policy.TagConfirmed = true;
            if (BreakMode != "layera") policy.Set(Category.DataWrite, RunMode.Manual, GridValue.Deny);
            control.FakePolicy = policy;
            try
            {
                var source = "using Microsoft.Xrm.Sdk;\nusing XrmRun;\npublic class DeniedCreate : IScript\n{\n" + TargetDev + "    const bool DryRun = false; // @host\n"
                    + "    public void Run(Ctx ctx)\n    {\n        var id = ctx.Service.Create(new Entity(\"account\") { [\"name\"] = \"Contoso\" });\n        ctx.Service.Delete(\"account\", id);\n    }\n}";
                const string rule = "DataWrite = Deny for manual runs";
                var before = control.FakeService?.Requests.Count ?? -1;
                await RunCase(control, cases, "Layer A Deny", source, RunStatus.Blocked, "Blocked: " + rule + ": Create account.", new[]
                {
                    "BLOCKED by Layer A — connection \"Contoso Dev\" (dev)", "Request: Create account  (category DataWrite)", "Rule: " + rule, "Unblock: Policy › Data write › Manual"
                });
                var recorded = (control.FakeService?.Requests.Count ?? -1) - before;
                var blocked = CheckBlockedFolder(control.LastResult, "A", rule);
                blocked["fakeRequestsRecorded"] = recorded;
                cases.Last()["blocked"] = blocked;
                if (recorded != 0 || !(bool)blocked["ok"]) cases.Last()["ok"] = false;
            }
            finally
            {
                control.FakePolicy = null;
            }
        }

        // Opens the Settings window through the toolbar button's path and lets act change it, as the user would, without showing it.
        static async Task WithSettings(XrmRunControl control, Func<SettingsDialog, Task> act)
        {
            control.AnswerSettingsDialog = act;
            try { await control.OpenSettingsAsync(); }
            finally { control.AnswerSettingsDialog = null; }
        }

        static Task WithSettings(XrmRunControl control, Action<SettingsDialog> act) => WithSettings(control, d => { act(d); return Task.CompletedTask; });

        // Settings window, SDK messages (spec 7.2): with Unknown denied for manual runs, the user reclassifies Create as Unknown in the
        // list (a tightening: nothing asked), so a script's Create is Blocked before it is sent and the log names the setting; Reset
        // puts Data write back and the same script runs. Find in this environment reads the fake's sdkmessage rows and shows the two
        // names the tool does not list (not the Custom API); classifying one as Read loosens it, which asks first (answered by the
        // test). The settings are put back after.
        // override: leaves Create as Data write, so the Create is sent and the case FAILS.
        static async Task MessageOverrideCase(XrmRunControl control, List<Dictionary<string, object>> cases)
        {
            var policy = LayerAPolicy.Defaults(EnvironmentTag.Dev);
            policy.TagConfirmed = true;
            policy.Set(Category.Unknown, RunMode.Manual, GridValue.Deny);
            control.FakePolicy = policy;
            var questions = new List<string>();
            string createRow = null, found = null, foundRow = null, status = null, resetRow = null;
            try
            {
                await WithSettings(control, async dialog =>
                {
                    dialog.ConfirmLoosen = question => { questions.Add(question); return true; };
                    dialog.SearchBox.Text = "Create";
                    if (BreakMode != "override") dialog.Choose("Create", Category.Unknown);
                    createRow = dialog.RowText("Create");
                    await dialog.FindInEnvironmentAsync();
                    dialog.SearchBox.Text = "Contoso";
                    found = string.Join(", ", dialog.RowNames);
                    dialog.Choose("SyncContosoFeatures", Category.Read);
                    foundRow = dialog.RowText("SyncContosoFeatures");
                    status = dialog.StatusText;
                });
                var source = "using Microsoft.Xrm.Sdk;\nusing XrmRun;\npublic class ReclassifiedCreate : IScript\n{\n" + TargetDev + "    const bool DryRun = false; // @host\n"
                    + "    public void Run(Ctx ctx)\n    {\n        var id = ctx.Service.Create(new Entity(\"account\") { [\"name\"] = \"Contoso\" });\n        ctx.Service.Delete(\"account\", id);\n    }\n}";
                const string rule = "Unknown = Deny for manual runs";
                var before = control.FakeService?.Requests.Count ?? -1;
                await RunCase(control, cases, "SDK message override", source, RunStatus.Blocked, "Blocked: " + rule + ": Create account.", new[]
                {
                    "Request: Create account  (category Unknown, from Settings › SDK messages)", "Rule: " + rule, "Unblock: Policy › Unknown message › Manual, or Settings › SDK messages › Create"
                });
                var check = cases.Last();
                check["fakeRequestsRecorded"] = (control.FakeService?.Requests.Count ?? -1) - before;
                check["createRow"] = createRow;
                check["found"] = found;
                check["foundRow"] = foundRow;
                check["listStatus"] = status;
                check["questions"] = string.Join(" | ", questions);
                await WithSettings(control, dialog =>
                {
                    dialog.ConfirmLoosen = question => { questions.Add(question); return true; };
                    dialog.SearchBox.Text = "Create";
                    dialog.ClickReset("Create"); // loosens back to Data write: asks too
                    resetRow = dialog.RowText("Create");
                });
                check["resetRow"] = resetRow;
                check["questionsAfterReset"] = questions.Count;
                check["ok"] = (bool)check["ok"] && (int)check["fakeRequestsRecorded"] == 0
                    && createRow == "Data write | Unknown message | Reset"
                    && found == "RetrieveContosoInsights, SyncContosoFeatures"
                    && foundRow == "Unknown (found in this environment) | Read | Reset"
                    && status != null && status.EndsWith(", 2 changed, 2 found in this environment.")
                    && (string)check["questions"] == "SyncContosoFeatures goes from Unknown message to Read. Runs then send it wherever Read is allowed, in DryRun too. Go on?"
                    && resetRow == "Data write | Data write | " && questions.Count == 2;
                await RunCase(control, cases, "SDK message reset", source, RunStatus.Success, "Success (writes: 2 real, 0 simulated)", new string[0]);
            }
            finally
            {
                control.FakePolicy = null;
                await WithSettings(control, dialog =>
                {
                    dialog.ConfirmLoosen = question => true;
                    dialog.ClickReset("Create");
                    dialog.ClickReset("SyncContosoFeatures");
                });
            }
        }

        // Policy tab (spec 7.4, 10.5, 10.7) with the fake service, through the tab's own controls: the confirmed Dev connection has a
        // blue bar and no banner; the Prod tag picked in the tab turns the bar red and shows the banner; raising a Prod Bridge cell
        // asks first (No keeps Deny, Yes applies), so does a preset that raises one; a Manual cell asks nothing. The fake's Dev policy
        // is put back after. The tab locked during a run is checked by the cancel cases (LockState).
        // Turning on a Bridge switch on Prod asks too (No leaves it off, Yes turns it on), turning it off asks nothing. A tag picked in
        // the dropdown but not applied goes back to the applied tag once focus leaves the dropdown.
        // prodwarn: sets the raised cell through the policy, not the tab, so no question is asked and the case FAILS.
        // prodswitch: turns the bypass switch on through the policy, not the tab, so no question is asked and the case FAILS.
        // tagrevert: leaves focus in the dropdown, so the unapplied pick stays and the case FAILS.
        static async Task PolicyCase(XrmRunControl control, List<Dictionary<string, object>> cases)
        {
            control.SelectSideTab("Policy");
            var tab = control.PolicyTab;
            var asked = new List<string>();
            var answer = true;
            tab.ConfirmProdRaise = warning => { asked.Add(warning); return answer; };
            tab.ConfirmTagChange = question => true;
            string Bar() => (control.ConnectionBarColor == TagColors.Of(EnvironmentTag.Prod) ? "red" : control.ConnectionBarColor == TagColors.Of(EnvironmentTag.Dev) ? "blue" : "other")
                + ", banner " + control.ProdBannerShown + ", [" + control.ConnectionBarText + "]";
            GridValue Cell(Category category, RunMode mode) => control.CurrentPolicy().Get(category, mode);
            var check = new Dictionary<string, object> { { "label", "Policy tab" }, { "runFolder", new Dictionary<string, object> { { "ok", true } } } };
            try
            {
                var devBar = Bar();
                tab.TagBox.SelectedItem = EnvironmentTag.Prod;
                tab.TagButton.PerformClick();
                var prodBar = Bar();
                var prodGrid = control.CurrentPolicy().Tag == EnvironmentTag.Prod && Cell(Category.DataWrite, RunMode.Bridge) == GridValue.Deny;
                answer = false;
                tab.Choose(Category.DataWrite, RunMode.Bridge, GridValue.Allow);
                var refused = Cell(Category.DataWrite, RunMode.Bridge) == GridValue.Deny && tab.CellText(Category.DataWrite, RunMode.Bridge) == "Deny";
                answer = true;
                if (BreakMode == "prodwarn") control.CurrentPolicy().Set(Category.DataWrite, RunMode.Bridge, GridValue.Allow);
                else tab.Choose(Category.DataWrite, RunMode.Bridge, GridValue.Allow);
                var raised = Cell(Category.DataWrite, RunMode.Bridge) == GridValue.Allow;
                tab.PresetButton(BridgePreset.Metadata).PerformClick();
                var preset = Cell(Category.MetadataWrite, RunMode.Bridge) == GridValue.Allow && Cell(Category.DataWrite, RunMode.Bridge) == GridValue.Deny;
                tab.Choose(Category.Unknown, RunMode.Manual, GridValue.Allow);
                var manual = Cell(Category.Unknown, RunMode.Manual) == GridValue.Allow;
                // A Bridge switch on Prod: No leaves it off (box and policy), Yes turns it on, off again asks nothing.
                answer = false;
                tab.BridgeBypassBox.Checked = true;
                var switchRefused = !control.CurrentPolicy().Bridge.BypassAllowed && !tab.BridgeBypassBox.Checked;
                answer = true;
                if (BreakMode == "prodswitch") control.CurrentPolicy().Set(BridgeSwitch.Bypass, true);
                else tab.BridgeBypassBox.Checked = true;
                var switchOn = control.CurrentPolicy().Bridge.BypassAllowed;
                tab.BridgeBypassBox.Checked = false;
                var switchOff = !control.CurrentPolicy().Bridge.BypassAllowed;
                // An unapplied tag pick goes back once focus leaves the dropdown (and its button).
                tab.TagBox.Focus();
                tab.TagBox.SelectedItem = EnvironmentTag.UAT;
                var focused = tab.TagBox.Focused;
                if (BreakMode != "tagrevert") tab.AliasBox.Focus();
                await Task.Delay(200);
                var tagBack = Equals(tab.TagBox.SelectedItem, EnvironmentTag.Prod) && control.CurrentPolicy().Tag == EnvironmentTag.Prod;
                check["status"] = "Dev bar [" + devBar + "], Prod bar [" + prodBar + "], Prod grid " + prodGrid + ", No kept Deny " + refused + ", Yes raised " + raised
                    + ", preset " + preset + ", manual cell " + manual + ", switch No kept off " + switchRefused + ", Yes on " + switchOn + ", off " + switchOff
                    + ", questions " + asked.Count + " (expected 5), tag dropdown focused " + focused + ", back to Prod " + tagBack + " [" + tab.TagBox.SelectedItem + "]";
                check["questions"] = asked;
                check["ok"] = devBar.StartsWith("blue, banner False, [Contoso Dev · Dev · ") && prodBar.StartsWith("red, banner True, [Contoso Dev · Prod · ")
                    && prodGrid && refused && raised && preset && manual && switchRefused && switchOn && switchOff && tagBack
                    && asked.Count == 5 && asked.All(w => w.Contains("at your own risk"));
            }
            finally
            {
                tab.ConfirmProdRaise = null;
                tab.ConfirmTagChange = null;
                control.FakePolicy = null;
            }
            check["statusText"] = control.StatusText;
            cases.Add(check);
        }

        // Prod confirmation (spec 6.2 step 5, 10.7) with the fake service tagged Prod, through the real dialog (not shown): DryRun off and
        // a wrong name keeps Run off, so the run ends Cancelled with nothing sent; the right name (contoso-dev, from the fake URL) runs
        // it; DryRun on asks nothing. The fake's Dev policy is put back after.
        // prodconfirm: types the right name in the "wrong name" run, so it runs and the case FAILS.
        static async Task ProdConfirmCase(XrmRunControl control, List<Dictionary<string, object>> cases)
        {
            var prod = LayerAPolicy.Defaults(EnvironmentTag.Prod).ConfirmedAs(EnvironmentTag.Prod);
            control.FakePolicy = prod;
            var dialogs = new List<string>();
            string typed = null;
            control.AnswerProdDialog = dialog =>
            {
                dialog.TypedText = typed;
                dialogs.Add("typed [" + typed + "], Run enabled " + dialog.CanRun + ", shown [" + dialog.ShownText.Replace("\n", " | ") + "]");
                dialog.Confirm();
            };
            string Source(bool dryRun) => "using Microsoft.Xrm.Sdk;\nusing XrmRun;\npublic class ProdWrite : IScript\n{\n" + TargetDev + "    const string ScriptName = \"ProdWrite\"; // @host\n    const bool DryRun = " + (dryRun ? "true" : "false") + "; // @host\n"
                + "    public void Run(Ctx ctx)\n    {\n        ctx.Log(\"writing\");\n        var id = ctx.Service.Create(new Entity(\"account\") { [\"name\"] = \"Contoso\" });\n        ctx.Service.Delete(\"account\", id);\n    }\n}";
            try
            {
                typed = BreakMode == "prodconfirm" ? "contoso-dev" : "contoso";
                var before = control.FakeService?.Requests.Count ?? -1;
                await RunCase(control, cases, "Prod confirmation, wrong name", Source(false), RunStatus.Cancelled, "Cancelled: Prod confirmation refused",
                    new[] { "Prod confirmation refused: cancelled." });
                var wrong = cases.Last();
                wrong["fakeRequestsRecorded"] = (control.FakeService?.Requests.Count ?? -1) - before;
                wrong["dialogs"] = dialogs.ToList();
                // Spec 8.4: run.json says why the run was cancelled.
                wrong["runJsonReason"] = control.LastResult == null ? null : ReadJson(Path.Combine(control.LastResult.RunFolder, "run.json"))?["reason"];
                if (!Equals(wrong["fakeRequestsRecorded"], 0) || dialogs.Count != 1 || control.LogText.Contains("writing") || !Equals(wrong["runJsonReason"], ProdConfirmation.RefusedReason))
                    wrong["ok"] = false;

                typed = "contoso-dev";
                before = control.FakeService?.Requests.Count ?? -1;
                await RunCase(control, cases, "Prod confirmation, right name", Source(false), RunStatus.Success, "Success (writes: 2 real, 0 simulated)",
                    new[] { "Prod confirmation given: real writes on contoso-dev.", "writing" });
                var right = cases.Last();
                right["fakeRequestsRecorded"] = (control.FakeService?.Requests.Count ?? -1) - before;
                right["dialogs"] = dialogs.ToList();
                var shown = dialogs.Count == 2 ? dialogs[1] : "";
                if (!Equals(right["fakeRequestsRecorded"], 2) || !shown.Contains("Run enabled True") || !shown.Contains("Connection: Contoso Dev")
                    || !shown.Contains("Script: ProdWrite") || !shown.Contains("Layer A lets this run really write: Data write")) right["ok"] = false;

                await RunCase(control, cases, "Prod confirmation, DryRun asks nothing", Source(true), RunStatus.Success, "Success (writes: 0 real, 2 simulated)", new[] { "writing" });
                cases.Last()["dialogs"] = dialogs.ToList();
                if (dialogs.Count != 2) cases.Last()["ok"] = false;
            }
            finally
            {
                control.AnswerProdDialog = null;
                control.FakePolicy = null;
            }
        }

        // APIs tab (spec 7.2, 7.5, 10.5) with the fake's customapi rows, through the tab's own controls: shown for the first time it
        // reads the list (the three Contoso APIs, the two Microsoft ones hidden), the toggle shows them, the search filters; a Deny
        // override picked in the tab blocks a script calling the API before it is sent, with the override in the message and run.json;
        // back to Inherit, the same script sends it (the grid allows Custom APIs on Dev). On Prod, an Allow override for bridge runs
        // asks first. The fake's Dev policy is put back after.
        // apioverride: sets the override in a copy of the policy the tab never sees, so the script is sent and the case FAILS.
        static async Task ApisCase(XrmRunControl control, List<Dictionary<string, object>> cases)
        {
            const string api = "contoso_RecalculateScore";
            var tab = control.ApisTab;
            var check = new Dictionary<string, object> { { "label", "APIs tab" }, { "ok", false }, { "runFolder", new Dictionary<string, object> { { "ok", true } } } };
            cases.Add(check);
            var asked = new List<string>();
            tab.ConfirmProdRaise = warning => { asked.Add(warning); return true; };
            string Rows() => string.Join(", ", tab.RowNames);
            try
            {
                control.SelectSideTab(PolicyLabels.ApisTab);
                var loaded = await WaitFor(() => tab.RowNames.Length > 0, 5000);
                var shown = Rows();
                var status = tab.StatusText;
                tab.ShowMicrosoftBox.Checked = true;
                var withMicrosoft = Rows();
                tab.SearchBox.Text = "score";
                var searched = Rows();
                tab.SearchBox.Text = "";
                tab.ShowMicrosoftBox.Checked = false;

                if (BreakMode == "apioverride") LayerAPolicy.Defaults(EnvironmentTag.Dev).SetOverride(api, RunMode.Manual, ApiOverride.Deny);
                else tab.Choose(api, RunMode.Manual, ApiOverride.Deny);
                var stored = control.CurrentPolicy().GetOverride(api, RunMode.Manual);
                var source = "using Microsoft.Xrm.Sdk;\nusing XrmRun;\npublic class Score : IScript\n{\n" + TargetDev + "    const bool DryRun = false; // @host\n"
                    + "    public void Run(Ctx ctx) { ctx.Service.Execute(new OrganizationRequest(\"" + api + "\")); ctx.Log(\"score sent\"); }\n}";
                const string rule = "Custom API " + api + " = Deny for manual runs (override)";
                var before = control.FakeService?.Requests.Count ?? -1;
                await RunCase(control, cases, "Custom API Deny override", source, RunStatus.Blocked, "Blocked: " + rule + ": " + api + ".", new[]
                {
                    "Request: " + api + "  (category CustomAPI)", "Rule: " + rule, "Unblock: APIs › " + api + " › Manual"
                });
                var deny = cases.Last();
                deny["fakeRequestsRecorded"] = (control.FakeService?.Requests.Count ?? -1) - before;
                var blocked = CheckBlockedFolder(control.LastResult, "A", rule);
                deny["blocked"] = blocked;
                if (!Equals(deny["fakeRequestsRecorded"], 0) || !(bool)blocked["ok"]) deny["ok"] = false;

                tab.Choose(api, RunMode.Manual, ApiOverride.Inherit);
                before = control.FakeService?.Requests.Count ?? -1;
                await RunCase(control, cases, "Custom API inherits the grid", source, RunStatus.Success, "Success (writes: 1 real, 0 simulated)", new[] { "score sent" });
                cases.Last()["fakeRequestsRecorded"] = (control.FakeService?.Requests.Count ?? -1) - before;
                if (!Equals(cases.Last()["fakeRequestsRecorded"], 1)) cases.Last()["ok"] = false;

                // On Prod an Allow override for bridge runs asks first; one for manual runs asks nothing.
                control.FakePolicy = LayerAPolicy.Defaults(EnvironmentTag.Prod).ConfirmedAs(EnvironmentTag.Prod);
                tab.Choose(api, RunMode.Manual, ApiOverride.Allow);
                tab.Choose(api, RunMode.Bridge, ApiOverride.Allow);
                var prodRaised = control.CurrentPolicy().GetOverride(api, RunMode.Bridge) == ApiOverride.Allow;

                check["status"] = "loaded " + loaded + " [" + shown + "] (" + status + "), with Microsoft [" + withMicrosoft + "], search score [" + searched
                    + "], override stored " + stored + ", Prod bridge Allow " + prodRaised + ", questions " + asked.Count + " (expected 1)";
                check["questions"] = asked;
                check["ok"] = loaded && shown == "contoso_ArchiveOldCases, contoso_GetScoreHistory, contoso_RecalculateScore"
                    && status == "5 Custom APIs, 2 from Microsoft hidden."
                    && withMicrosoft == "contoso_ArchiveOldCases, contoso_GetScoreHistory, contoso_RecalculateScore, msdyn_ProcessQueue, msdyn_RetrieveTemplate"
                    && searched == "contoso_GetScoreHistory, contoso_RecalculateScore" && stored == ApiOverride.Deny
                    && prodRaised && asked.Count == 1 && asked[0].Contains("at your own risk");
            }
            finally
            {
                tab.ConfirmProdRaise = null;
                control.FakePolicy = null;
            }
        }

        // RunAs (spec 4.3, 7.5) with the fake's made-up users: a script with RunAs runs as that user (the log names it, the fake
        // gets its CallerId, writes.json says runAs); with RunAs off for manual runs it is Blocked before any request; a user added
        // to the allowed users in the Policy tab leaves the script's user out, so it is Blocked too, until removed again.
        // runas: leaves RunAs empty in the first script (the log names no user and the case FAILS).
        // runasblock: leaves RunAs allowed in the second case (the script runs and the case FAILS).
        // allowedusers: adds the user to the policy without the tab (no list in force, the script runs and the case FAILS).
        static async Task RunAsCases(XrmRunControl control, List<Dictionary<string, object>> cases)
        {
            const string manager = "manager.test@contoso.com";
            var managerId = new Guid("7c1e9a40-2b5d-4f0e-9d33-0a8b6e21f4c7");
            var source = "using Microsoft.Xrm.Sdk;\nusing XrmRun;\npublic class AsManager : IScript\n{\n" + TargetDev + "    const bool DryRun = false; // @host\n"
                + "    const string RunAs = \"" + (BreakMode == "runas" ? "" : manager) + "\"; // @host type=user\n"
                + "    public void Run(Ctx ctx)\n    {\n        var id = ctx.Service.Create(new Entity(\"account\") { [\"name\"] = \"Contoso\" });\n        ctx.Service.Delete(\"account\", id);\n    }\n}";
            const string runAsLine = "RunAs · Test Sales Manager <" + manager + ">: the run's requests are sent as this user.";
            var before = control.FakeService?.Requests.Count ?? -1;
            await RunCase(control, cases, "RunAs", source, RunStatus.Success, "Success (writes: 2 real, 0 simulated)", new[] { runAsLine });
            var callers = control.FakeService?.Callers.Skip(before).ToList() ?? new List<Guid>();
            var writes = ReadJsonArray(Path.Combine(control.LastResult?.RunFolder ?? "", "writes.json"));
            var runAs = cases.Last();
            runAs["callers"] = string.Join(", ", callers);
            runAs["writesRunAs"] = string.Join(", ", writes.Select(w => w.TryGetValue("runAs", out var v) ? v : null));
            // The lookup as the connected user, then the Create and the Delete as the manager.
            if (!(callers.Count == 3 && callers[0] == Guid.Empty && callers[1] == managerId && callers[2] == managerId)
                || (string)runAs["writesRunAs"] != manager + ", " + manager || control.FakeService.CallerId != Guid.Empty) runAs["ok"] = false;

            var policy = LayerAPolicy.Defaults(EnvironmentTag.Dev);
            policy.TagConfirmed = true;
            if (BreakMode != "runasblock") policy.Manual.RunAsAllowed = false;
            control.FakePolicy = policy;
            try
            {
                const string rule = "RunAs is not allowed for manual runs; script set RunAs=\"" + manager + "\"";
                before = control.FakeService?.Requests.Count ?? -1;
                await RunCase(control, cases, "RunAs not allowed", source, RunStatus.Blocked, "Blocked: " + rule, new[]
                {
                    "BLOCKED by Layer A — connection \"Contoso Dev\" (dev)", "Rule: " + rule, "Unblock: Policy › RunAs › Manual, or leave RunAs empty"
                });
                var blocked = CheckBlockedFolder(control.LastResult, "A", rule);
                blocked["fakeRequestsRecorded"] = (control.FakeService?.Requests.Count ?? -1) - before;
                cases.Last()["blocked"] = blocked;
                if (!Equals(blocked["fakeRequestsRecorded"], 0) || !(bool)blocked["ok"]) cases.Last()["ok"] = false;
            }
            finally
            {
                control.FakePolicy = null;
            }

            // The allowed users, through the Policy tab's own controls (its buttons only click while it is the tab shown).
            control.SelectSideTab("Policy");
            var users = control.PolicyTab.AllowedUsers(RunMode.Manual);
            try
            {
                if (BreakMode == "allowedusers") LayerAPolicy.Defaults(EnvironmentTag.Dev).AddAllowedUser(RunMode.Manual, "rep.test@contoso.com");
                else users.TypeAndAdd("rep.test@contoso.com");
                users.TypeAndAdd("not a user");
                var refused = users.ErrorText;
                var listed = string.Join(", ", users.Entries);
                const string notListed = "\"" + manager + "\" is not in the RunAs allowed users for manual runs; script set RunAs=\"" + manager + "\"";
                before = control.FakeService?.Requests.Count ?? -1;
                await RunCase(control, cases, "RunAs user not in the allowed users", source, RunStatus.Blocked, "Blocked: " + notListed, new[]
                {
                    "Rule: " + notListed, "Unblock: Policy › RunAs › Allowed users › Manual, or leave RunAs empty"
                });
                var notAllowed = cases.Last();
                notAllowed["listed"] = listed;
                notAllowed["refused"] = refused;
                notAllowed["fakeRequestsRecorded"] = (control.FakeService?.Requests.Count ?? -1) - before;
                if (listed != "rep.test@contoso.com" || refused != "Name a user by email or by systemuser id." || !Equals(notAllowed["fakeRequestsRecorded"], 0)) notAllowed["ok"] = false;
                control.SelectSideTab("Policy");
                users.SelectAndRemove("rep.test@contoso.com");
                notAllowed["afterRemove"] = string.Join(", ", control.CurrentPolicy().Manual.AllowedUsers);
                if ((string)notAllowed["afterRemove"] != "") notAllowed["ok"] = false;
            }
            finally
            {
                control.FakePolicy = null; // the tab's edits went to the fake's policy: put back the confirmed Dev one
            }
        }

        static List<Dictionary<string, object>> ReadJsonArray(string path)
        {
            try { return new JavaScriptSerializer().Deserialize<List<Dictionary<string, object>>>(File.ReadAllText(path)) ?? new List<Dictionary<string, object>>(); }
            catch { return new List<Dictionary<string, object>>(); }
        }

        // Params tab (spec 4.2, 10.4, 10.5, 10.6) on a saved script with a BOM and CRLF: a toggle and a number rewrite only their
        // literal in the buffer and, the buffer being clean, in the file at once; a quote is refused inline; the user picker
        // stores the email; a GUID shows the warning and stays; a dirty buffer is not saved; an outside change asks (dirty) or
        // reloads (clean); the tab is locked during a run.
        static async Task ParamsCase(XrmRunControl control, List<Dictionary<string, object>> cases, string repo)
        {
            const string guid = "7c1e9a40-2b5d-4f0e-9d33-0a8b6e21f4c7";
            var original = string.Join("\r\n",
                "using XrmRun;", "public class ParamsDemo : IScript", "{",
                "    const string TargetEnv = \"dev\";   // @host type=env",
                "    const bool DryRun = true;         // @host desc=\"Real writes\"",
                "    const string RunAs = \"\";          // @host type=user",
                "    const int TimeoutSec = 120;       // @param min=10 max=600 desc=\"PollUntil timeout\"",
                "    const string UserB = \"" + guid + "\"; // @param type=user desc=\"Second user to probe\"",
                "    const string Folder = \"Contoso\";  // @param",
                "    public void Run(Ctx ctx) { ctx.Log(\"timeout \", TimeoutSec, \" dry \", DryRun); }", "}", "");
            var check = new Dictionary<string, object> { { "label", "Params tab rewrites consts" }, { "ok", false } };
            cases.Add(check);
            var file = Path.Combine(repo, "scripts", "ParamsDemo.cs");
            var utf8Bom = new System.Text.UTF8Encoding(true);
            File.WriteAllText(file, original, utf8Bom);
            string Disk() => File.ReadAllText(file); // strips the BOM
            bool DiskHasBom() { var b = File.ReadAllBytes(file); return b.Length > 2 && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF; }
            // The file opens in a tab of its own, which is shown.
            control.OpenFile(file);
            var pane = control.ParamsTab;
            control.SelectSideTab("Params");
            check["listed"] = await WaitFor(() => pane.RowTexts.Count == 6 && pane.InputOf("UserB")?.Text.StartsWith("Test Sales Manager") == true, 8000);
            check["rows"] = string.Join(", ", pane.RowTexts);
            check["guidWarning"] = pane.WarningOf("UserB");
            check["userBDesc"] = pane.DescOf("UserB");

            // params: the toggle is never clicked, so the file keeps DryRun = true and the case FAILS.
            if (BreakMode != "params") ((CheckBox)pane.InputOf("DryRun")).Checked = false;
            var afterToggle = original.Replace("DryRun = true;", "DryRun = false;");
            check["toggleSaved"] = Disk() == afterToggle && control.Pane.Editor.Text == afterToggle && DiskHasBom() && !control.Pane.IsDirty;
            ((NumericUpDown)pane.InputOf("TimeoutSec")).Value = 300;
            var afterNumber = afterToggle.Replace("TimeoutSec = 120;", "TimeoutSec = 300;");
            check["numberSaved"] = Disk() == afterNumber && control.Pane.Editor.Text == afterNumber;

            pane.InputOf("Folder").Text = "Say \"hi\"";
            pane.CommitTyped("Folder");
            check["quoteError"] = pane.ErrorOf("Folder");
            var quoteRefused = Disk() == afterNumber && control.Pane.Editor.Text == afterNumber && pane.ErrorOf("Folder").Contains("can't hold a quote");

            // The user picker against the fake's users: search "manager", pick the first row.
            List<string> pickerRows = null;
            control.PickUser = users =>
            {
                using (var dialog = new UserPickerDialog(users))
                {
                    dialog.SearchText = "manager";
                    pickerRows = dialog.RowTexts.ToList();
                    dialog.Pick(0);
                    return dialog.PickedValue;
                }
            };
            ((Button)pane.InputOf("RunAs")).PerformClick();
            var afterPick = afterNumber.Replace("RunAs = \"\";", "RunAs = \"manager.test@contoso.com\";");
            await WaitFor(() => Disk() == afterPick && pane.InputOf("RunAs").Text.StartsWith("Test Sales Manager"), 3000);
            check["pickerRows"] = pickerRows == null ? null : string.Join(" | ", pickerRows);
            check["runAsButton"] = pane.InputOf("RunAs").Text;
            var picked = Disk() == afterPick && pickerRows?.SequenceEqual(new[] { "Test Sales Manager · manager.test@contoso.com · Sales FR" }) == true && Disk().Contains(guid);

            // Locked during a run.
            var run = control.RunAsync();
            check["paneEnabledDuringRun"] = pane.Enabled;
            await run;
            check["paneEnabledAfterRun"] = pane.Enabled;
            check["runLog"] = control.LogText.Contains("timeout 300 dry False");

            // A dirty buffer: the edit stays in the editor, the file is not saved.
            control.Pane.Editor.Document.Insert(control.Pane.Editor.Document.TextLength, "// note\r\n");
            await WaitFor(() => pane.RowTexts.Contains("TimeoutSec=300"), 2000);
            ((NumericUpDown)pane.InputOf("TimeoutSec")).Value = 450;
            check["dirtyKeptInBuffer"] = Disk() == afterPick && control.Pane.Editor.Text == afterPick.Replace("TimeoutSec = 300;", "TimeoutSec = 450;") + "// note\r\n" && control.Pane.IsDirty;

            // An outside change while dirty asks; answered No, the edits stay.
            var asked = 0;
            control.ConfirmReload = () => { asked++; return false; };
            File.WriteAllText(file, afterPick.Replace("\"Contoso\"", "\"Fabrikam\""), utf8Bom);
            await WaitFor(() => asked > 0, 5000);
            check["askedWhenDirty"] = asked;
            var keptEdits = asked == 1 && control.Pane.Editor.Text.Contains("// note") && control.Pane.Editor.Text.Contains("\"Contoso\"");

            // An outside change while clean reloads the editor and refreshes the tab, without asking.
            control.Pane.Editor.Text = Disk();
            control.Pane.Save();
            asked = 0;
            File.WriteAllText(file, afterPick.Replace("\"Contoso\"", "\"Northwind\""), utf8Bom);
            var reloaded = await WaitFor(() => control.Pane.Editor.Text.Contains("\"Northwind\"") && pane.RowTexts.Contains("Folder=Northwind"), 5000);
            check["reloadedWhenClean"] = reloaded;
            check["statusText"] = control.StatusText;
            control.ConfirmReload = null;
            control.PickUser = null;

            check["ok"] = (bool)check["listed"] && ((string)check["guidWarning"]).StartsWith("GUID: only valid in this environment")
                && (bool)check["toggleSaved"] && (bool)check["numberSaved"] && quoteRefused && picked
                && (string)check["runAsButton"] == "Test Sales Manager ▾"
                && !(bool)check["paneEnabledDuringRun"] && (bool)check["paneEnabledAfterRun"] && (bool)check["runLog"]
                && (bool)check["dirtyKeptInBuffer"] && keptEdits && reloaded && asked == 0 && !control.Pane.IsDirty;
        }

        // Steps (spec 4.4, 6.2 step 6, 10.5): a 3-step script whose step 2 fails shows each status live in the Steps tab, and the
        // Run button of one step runs only that step.
        static async Task StepCases(XrmRunControl control, List<Dictionary<string, object>> cases)
        {
            const string threeSteps = "using XrmRun;\npublic class Outbox : IScript\n{\n" + TargetDev
                + "    [Step(1, \"Arrange\")] public void Arrange(Ctx ctx) { ctx.Log(\"arrange\"); System.Threading.Thread.Sleep(200); }\n"
                + "    [Step(2, \"Act\")] public void Act(Ctx ctx) { System.Threading.Thread.Sleep(200); ctx.Fail(\"No child outbox\"); }\n"
                + "    [Step(3, \"Assert\")] public void Check(Ctx ctx) { ctx.Log(\"assert\"); }\n}";
            var shown = new List<string>();
            void Record(IReadOnlyList<string> rows) => shown.Add((control.Running ? "live " : "idle ") + string.Join(", ", rows));
            control.StepsTab.RowsChanged += Record;
            try { await RunCase(control, cases, "3 steps, step 2 fails", threeSteps, RunStatus.Failed, "Failed: No child outbox", new[] { "Step 1 · Arrange", "arrange", "Step 2 · Act" }, "Fail", 2); }
            finally { control.StepsTab.RowsChanged -= Record; }
            var expectedLive = new[]
            {
                "live 1 Running, 2 Pending, 3 Pending", "live 1 Success, 2 Running, 3 Pending", "live 1 Success, 2 Failed, 3 Pending", "live 1 Success, 2 Failed, 3 Skipped"
            };
            var live = new Dictionary<string, object>
            {
                { "shown", shown }, { "paneRows", string.Join(", ", control.StepsTab.RowTexts) },
                { "runJsonSteps", StepsOfRunJson(control.LastResult) }, { "step3Logged", control.LogText.Contains("assert") }
            };
            live["ok"] = IsSubsequence(expectedLive, shown) && (string)live["paneRows"] == "1 Success, 2 Failed, 3 Skipped"
                && (string)live["runJsonSteps"] == "1 Arrange Success, 2 Act Failed, 3 Assert Skipped" && !(bool)live["step3Logged"];
            cases.Last()["steps"] = live;
            if (!(bool)live["ok"]) cases.Last()["ok"] = false;

            // Per-step Run: the buffer's steps are listed before any run (read a moment after the edit), then step 3's button.
            const string passing = "using XrmRun;\npublic class Outbox : IScript\n{\n" + TargetDev
                + "    [Step(1, \"Load\")] public void Load(Ctx ctx) { ctx.Log(\"load\"); }\n"
                + "    [Step(2, \"Write\")] public void Write(Ctx ctx) { ctx.Log(\"write\"); }\n"
                + "    [Step(3, \"Verify\")] public void Verify(Ctx ctx) { ctx.Log(\"verify\"); }\n}";
            control.Pane.Editor.Text = passing;
            var single = new Dictionary<string, object> { { "label", "Run button of step 3" }, { "ok", false } };
            cases.Add(single);
            var listed = Stopwatch.StartNew();
            while (listed.ElapsedMilliseconds < 5000 && !string.Join(", ", control.StepsTab.RowTexts).StartsWith("1 Pending, 2 Pending, 3 Pending")) await Task.Delay(50);
            single["listedBeforeRun"] = string.Join(", ", control.StepsTab.RowTexts);
            single["listedMs"] = listed.ElapsedMilliseconds;
            var before = control.LastResult;
            // steps: runs every step instead of clicking step 3's button.
            if (BreakMode == "steps") await control.RunAsync();
            else
            {
                var button = control.StepsTab.RunButtonOf(3);
                single["buttonFound"] = button != null;
                button?.PerformClick();
                var waited = Stopwatch.StartNew();
                while (waited.ElapsedMilliseconds < 20000 && (control.LastResult == before || control.Running)) await Task.Delay(50);
            }
            var result = control.LastResult;
            var log = control.LogText;
            single["status"] = result == before ? "no run" : result?.Status.ToString();
            single["statusText"] = control.StatusText;
            single["logText"] = log;
            single["paneRows"] = string.Join(", ", control.StepsTab.RowTexts);
            single["runJsonSteps"] = StepsOfRunJson(result);
            single["ok"] = result != before && result.Status == RunStatus.Success && control.StatusText == "Success"
                && (string)single["listedBeforeRun"] == "1 Pending, 2 Pending, 3 Pending"
                && log.Contains("Step 3 · Verify") && log.Contains("verify") && !log.Contains("Step 1 ·") && !log.Contains("Step 2 ·")
                // The Steps tab changes only step 3 (spec 6.3: the others keep what the last run gave them); run.json skips them.
                && (string)single["paneRows"] == "1 Pending, 2 Pending, 3 Success"
                && (string)single["runJsonSteps"] == "1 Load Skipped, 2 Write Skipped, 3 Verify Success";
        }

        // State (spec 6.3, 10.5): step 1 stores an id, a run of step 2 alone reads it back; Reset state answered No keeps state.json,
        // answered Yes deletes it, and the next run of step 2 finds the state empty.
        static async Task StateCase(XrmRunControl control, List<Dictionary<string, object>> cases)
        {
            const string stateSteps = "using XrmRun;\npublic class Remember : IScript\n{\n" + TargetDev
                + "    const string ScriptName = \"StateCase\"; // @host\n"
                + "    [Step(1, \"Store\")] public void Store(Ctx ctx) { ctx.State[\"accountId\"] = new System.Guid(\"3f2504e0-4f89-11d3-9a0c-0305e82c3301\"); }\n"
                + "    [Step(2, \"Read\")] public void Read(Ctx ctx) { ctx.Log(\"accountId \", ctx.State.ContainsKey(\"accountId\") ? ctx.State[\"accountId\"] : \"none\"); }\n}";
            var check = new Dictionary<string, object> { { "label", "Reset state" }, { "ok", false } };
            cases.Add(check);
            var statePath = Path.Combine(SelfTestRepo(), ".xrmrun", "runs", "StateCase", "state@dev.json");
            control.Pane.Editor.Text = stateSteps;
            await control.RunAsync(1);
            check["savedAfterStep1"] = File.Exists(statePath);
            await control.RunAsync(2);
            check["step2Alone"] = control.LogText.Contains("accountId 3f2504e0-4f89-11d3-9a0c-0305e82c3301");

            async Task<string> ClickReset(bool answer)
            {
                control.ConfirmReset = () => answer;
                var before = control.StatusText;
                control.StepsTab.ResetButton.PerformClick();
                var waited = Stopwatch.StartNew();
                while (waited.ElapsedMilliseconds < 5000 && control.StatusText == before) await Task.Delay(50);
                return control.StatusText;
            }
            check["statusAfterNo"] = await ClickReset(false);
            check["keptAfterNo"] = File.Exists(statePath);
            // resetstate: answers No again, so the state is never deleted.
            check["statusAfterYes"] = await ClickReset(BreakMode != "resetstate");
            check["goneAfterYes"] = !File.Exists(statePath);
            control.ConfirmReset = null;
            await control.RunAsync(2);
            check["step2AfterReset"] = control.LogText.Contains("accountId none");
            check["ok"] = (bool)check["savedAfterStep1"] && (bool)check["step2Alone"] && (bool)check["keptAfterNo"] && (bool)check["goneAfterYes"] && (bool)check["step2AfterReset"]
                && (string)check["statusAfterNo"] == "State kept." && (string)check["statusAfterYes"] == "State reset: deleted " + statePath;
        }

        // Cancel and Force stop (spec 6.7) and the run lock (spec 8.5). A long script is cancelled at a checkpoint; a script stuck in a
        // tight loop is offered Force stop after the delay (XRMRUN_FORCE_STOP_DELAY_MS, 10 s outside the self-test), which ends it;
        // the tab is locked during each run and unlocked after, and the next run works.
        static async Task CancelCases(XrmRunControl control, List<Dictionary<string, object>> cases)
        {
            // Open stays on during a run: it opens or shows another tab.
            const string locked = "lock bar True, editor read-only True, policy enabled False, APIs enabled False, Open True, Run False, Settings False, Cancel [Cancel] True";
            const string unlocked = "lock bar False, editor read-only False, policy enabled True, APIs enabled True, Open True, Run True, Settings True, Cancel [Cancel] False";
            const string longScript = "using XrmRun;\npublic class LongBatches : IScript\n{\n" + TargetDev
                + "    [Step(1, \"Batches\")] public void Batches(Ctx ctx) { for (var b = 1; b <= 100; b++) { ctx.Checkpoint(\"Batch \" + b + \"/100\"); System.Threading.Thread.Sleep(50); } }\n"
                + "    [Step(2, \"Report\")] public void Report(Ctx ctx) { ctx.Log(\"report\"); }\n}";
            var cancelled = new Dictionary<string, object> { { "label", "Cancel during a long script" }, { "ok", false } };
            cases.Add(cancelled);
            control.Pane.Editor.Text = longScript;
            // lock: takes the lock snapshot before the run starts, so the locked check FAILS.
            var idle = LockState(control);
            var idleEditor = control.EditorLayout;
            var task = control.RunAsync();
            await WaitForLog(control, "Batch 3/100");
            cancelled["duringRun"] = BreakMode == "lock" ? idle : LockState(control);
            // The lock resizes no window (see XrmRunControl.LockBarDocked): the editor keeps its size and its text moves down under
            // the bar. lockdock docks the bar as before, so this FAILS.
            var duringEditor = control.EditorLayout;
            // The lock turns the connection dropdown off (spec 8.5); Windows draws it, so that repaint is cheap. readback FAILS.
            var dropdown = control.Active.ConnectionBox;
            var dropdownDuring = dropdown.Enabled;
            // cancel: never clicks Cancel, so the run ends Success after 5 s and the case FAILS.
            if (BreakMode != "cancel") control.CancelButton.PerformClick();
            cancelled["buttonAfterClick"] = control.CancelButton.Text + " " + control.CancelButton.Enabled;
            await task;
            var result = control.LastResult;
            cancelled["status"] = result?.Status.ToString();
            cancelled["statusText"] = control.StatusText;
            cancelled["logText"] = control.LogText;
            cancelled["paneRows"] = string.Join(", ", control.StepsTab.RowTexts);
            cancelled["runJsonSteps"] = StepsOfRunJson(result);
            cancelled["runJsonLastCheckpoint"] = result == null ? null : ReadJson(Path.Combine(result.RunFolder, "run.json"))?["lastCheckpoint"];
            cancelled["runJsonReason"] = result == null ? null : ReadJson(Path.Combine(result.RunFolder, "run.json"))?["reason"];
            cancelled["afterRun"] = LockState(control);
            var afterEditor = control.EditorLayout;
            cancelled["editor"] = "idle " + idleEditor + ", during the run " + duringEditor + ", after " + afterEditor;
            cancelled["lockKeptEditorSize"] = idleEditor.TopMargin == 0 && duringEditor.Size == idleEditor.Size && duringEditor.TopMargin > 0 && afterEditor == idleEditor;
            cancelled["dropdown"] = "enabled during the run " + dropdownDuring + ", after " + dropdown.Enabled + ", style " + dropdown.FlatStyle;
            cancelled["lockDropdownDrawnByWindows"] = !dropdownDuring && dropdown.Enabled && dropdown.FlatStyle == FlatStyle.Standard;
            cancelled["ok"] = (bool)cancelled["lockKeptEditorSize"] && (bool)cancelled["lockDropdownDrawnByWindows"] && result?.Status == RunStatus.Cancelled && control.StatusText == "Cancelled" && (string)cancelled["duringRun"] == locked
                && (string)cancelled["buttonAfterClick"] == "Stopping... False" && control.LogText.Contains("Cancel requested · stopping at the next safe point")
                && !control.LogText.Contains("report") && (string)cancelled["paneRows"] == "1 Cancelled, 2 Skipped"
                && (string)cancelled["runJsonSteps"] == "1 Batches Cancelled, 2 Report Skipped"
                && ((cancelled["runJsonLastCheckpoint"] as string)?.StartsWith("Batch ") ?? false) && (string)cancelled["afterRun"] == unlocked
                && Equals(cancelled["runJsonReason"], RunResult.CancelledByUser);

            const string stuck = "using XrmRun;\npublic class Stuck : IScript\n{\n" + TargetDev
                + "    public void Run(Ctx ctx) { ctx.Log(\"spinning\"); long n = 0; while (true) n++; }\n}";
            var force = new Dictionary<string, object> { { "label", "Force stop on a stuck script" }, { "ok", false } };
            cases.Add(force);
            control.Pane.Editor.Text = stuck;
            task = control.RunAsync();
            await WaitForLog(control, "spinning");
            force["duringRun"] = LockState(control);
            control.CancelButton.PerformClick();
            var clicked = Stopwatch.StartNew();
            force["buttonAfterCancel"] = control.CancelButton.Text + " " + control.CancelButton.Enabled;
            var delayMs = (int)XrmRunControl.ForceStopDelay.TotalMilliseconds;
            var offered = await WaitFor(() => control.CancelButton.Text == "Force stop" && control.CancelButton.Enabled, delayMs + 10000);
            force["delayMs"] = delayMs;
            force["offeredAfterMs"] = clicked.ElapsedMilliseconds;
            force["offered"] = offered;
            // forcestop: never clicks Force stop, so the stuck run does not end and the case FAILS; it is clicked afterwards to clean up.
            if (BreakMode != "forcestop") control.CancelButton.PerformClick();
            var ended = await Task.WhenAny(task, Task.Delay(BreakMode == "forcestop" ? 3000 : 10000)) == task;
            if (!ended) { control.CancelButton.PerformClick(); await Task.WhenAny(task, Task.Delay(10000)); }
            result = control.LastResult;
            force["ended"] = ended;
            force["status"] = result?.Status.ToString();
            force["statusText"] = control.StatusText;
            force["logText"] = control.LogText;
            force["runJsonStatus"] = result == null ? null : ReadJson(Path.Combine(result.RunFolder, "run.json"))?["status"];
            force["afterRun"] = LockState(control);
            force["ok"] = offered && ended && clicked.ElapsedMilliseconds >= delayMs - 100 && (long)force["offeredAfterMs"] >= delayMs - 100
                && (string)force["duringRun"] == locked && (string)force["buttonAfterCancel"] == "Stopping... False"
                && result?.Status == RunStatus.Cancelled && control.StatusText.StartsWith("Cancelled: Force stopped.")
                && control.LogText.Contains("may have stopped in the middle of a write") && (string)force["runJsonStatus"] == "Cancelled" && (string)force["afterRun"] == unlocked;

            // The host stays usable after the abort: the next run works.
            await RunCase(control, cases, "run after Force stop", Sample, RunStatus.Success, "Success", new[] { "Hello from a compiled script" });

            await SurvivingScriptCase(control, cases, unlocked);
        }

        // A script whose finally block holds its thread longer than XrmRun waits after the abort survives the Force stop: the tab
        // unlocks, the surviving-script bar shows until the thread ends, then hides. Spec 6.7: its cleanup still runs beside it and
        // deletes the record step 1 created (the bar and the log say so); the Create the finally block tries once the run ended is
        // refused, so the fake gets the step's Create and the cleanup's Delete only.
        static async Task SurvivingScriptCase(XrmRunControl control, List<Dictionary<string, object>> cases, string unlocked)
        {
            // survivingcleanup: leaves out the [Cleanup] attribute, so no cleanup runs beside the script and the case FAILS.
            var holding = "using System.Threading;\nusing Microsoft.Xrm.Sdk;\nusing XrmRun;\npublic class Holding : IScript\n{\n" + TargetDev
                + "    const bool DryRun = false; // @host\n"
                + "    readonly ManualResetEventSlim _cleanupStarted = new ManualResetEventSlim();\n"
                + "    [Step(1, \"Hold\")] public void Hold(Ctx ctx)\n    {\n"
                + "        ctx.Service.Create(new Entity(\"account\") { [\"name\"] = \"Contoso hold\" });\n"
                + "        long n = 0;\n        try { ctx.Log(\"spinning\"); while (true) n++; }\n"
                + "        finally\n        {\n            _cleanupStarted.Wait(10000);\n"
                + "            var held = System.Diagnostics.Stopwatch.StartNew(); while (held.ElapsedMilliseconds < 3000) n++;\n"
                + "            try { ctx.Service.Create(new Entity(\"account\") { [\"name\"] = \"Contoso late\" }); } catch (System.Exception) { }\n"
                + "        }\n    }\n"
                + "    " + (BreakMode == "survivingcleanup" ? "" : "[Cleanup] ") + "public void Clean(Ctx ctx) { _cleanupStarted.Set(); ctx.DeleteTracked(); }\n}";
            var surviving = new Dictionary<string, object> { { "label", "surviving script after Force stop" }, { "ok", false } };
            cases.Add(surviving);
            control.Pane.Editor.Text = holding;
            var requestsBefore = control.FakeService?.Requests.Count ?? -1;
            var task = control.RunAsync();
            await WaitForLog(control, "spinning");
            // surviving: takes the bar snapshot before Force stop, so the "bar shown after the run" check FAILS.
            var before = control.SurvivingScriptBarShown;
            control.CancelButton.PerformClick();
            var offered = await WaitFor(() => control.CancelButton.Text == "Force stop" && control.CancelButton.Enabled, (int)XrmRunControl.ForceStopDelay.TotalMilliseconds + 10000);
            control.CancelButton.PerformClick();
            var ended = await Task.WhenAny(task, Task.Delay(10000)) == task;
            surviving["barBeforeForceStop"] = before;
            surviving["offered"] = offered;
            surviving["ended"] = ended;
            surviving["status"] = control.LastResult?.Status.ToString();
            surviving["logText"] = control.LogText;
            surviving["afterRun"] = LockState(control);
            surviving["barAfterRun"] = BreakMode == "surviving" ? before : control.SurvivingScriptBarShown;
            surviving["barText"] = control.SurvivingScriptBarText;
            var runJsonCleanup = control.LastResult == null ? null : ReadJson(Path.Combine(control.LastResult.RunFolder, "run.json"))?["cleanup"] as Dictionary<string, object>;
            surviving["runJsonCleanup"] = runJsonCleanup == null ? null : string.Join(", ", runJsonCleanup.Select(p => p.Key + "=" + p.Value));
            var hidden = await WaitFor(() => !control.SurvivingScriptBarShown, 20000);
            surviving["barHiddenWhenThreadEnded"] = hidden;
            var sent = control.FakeService?.Requests.Skip(requestsBefore).Select(r => r.RequestName).ToList() ?? new List<string>();
            surviving["fakeRequestsAfterThreadEnded"] = string.Join(", ", sent);
            var cleanedBeside = control.LogText.Contains("Cleanup runs while the stopped script is still running") && control.LogText.Contains("DeleteTracked · 1 deleted")
                && control.LastResult?.Cleanup?.Status == StepStatus.Success && ((string)surviving["barText"]).Contains("its cleanup has run beside it")
                && runJsonCleanup != null && runJsonCleanup.TryGetValue("besideSurvivingScript", out var beside) && Equals(beside, true);
            surviving["cleanedBeside"] = cleanedBeside;
            surviving["ok"] = !before && offered && ended && control.LastResult?.Status == RunStatus.Cancelled && control.LogText.Contains("did not stop")
                && (string)surviving["afterRun"] == unlocked && (bool)surviving["barAfterRun"] && hidden && cleanedBeside
                && (string)surviving["fakeRequestsAfterThreadEnded"] == "Create, Delete";
        }

        // PollUntil (spec 4.5, 5): step 1 creates an outbox record; step 2 polls it until a "flow" fills its folder. Here the flow is
        // the self-test, which writes the folder into the fake service after the second attempt; the third attempt finds it.
        static async Task PollCase(XrmRunControl control, List<Dictionary<string, object>> cases)
        {
            const string outboxId = "6b2f4a10-0c1d-4e5f-9a8b-7c6d5e4f3a21";
            const string polling = "using Microsoft.Xrm.Sdk;\nusing Microsoft.Xrm.Sdk.Query;\nusing XrmRun;\npublic class OutboxPoll : IScript\n{\n" + TargetDev
                + "    const bool DryRun = false; // @host\n"
                + "    static readonly System.Guid OutboxId = new System.Guid(\"" + outboxId + "\");\n"
                + "    [Step(1, \"Write outbox\")] public void Act(Ctx ctx) { ctx.Service.Create(new Entity(\"account\", OutboxId) { [\"name\"] = \"Contoso outbox\" }); }\n"
                + "    [Step(2, \"Wait for folder\")] public void Wait(Ctx ctx)\n    {\n"
                + "        var folder = ctx.PollUntil(() => ctx.Service.Retrieve(\"account\", OutboxId, new ColumnSet(\"description\")).GetAttributeValue<string>(\"description\"), 8, 1);\n"
                + "        ctx.Service.Delete(\"account\", OutboxId);\n"
                + "        if (folder == null) ctx.Fail(\"No folder after 8 s\");\n"
                + "        ctx.Log(\"folder \", folder);\n    }\n}";
            // poll: the flow never writes the folder, so the poll times out and the case FAILS.
            async Task Flow()
            {
                // On the UI thread, like the rest of the self-test: it reads the log pane while the run goes on.
                if (await WaitForLog(control, "PollUntil · attempt 2"))
                    control.FakeService.Update(new Microsoft.Xrm.Sdk.Entity("account", new Guid(outboxId)) { ["description"] = "Contoso-Outbox-Folder" });
            }
            var flow = BreakMode == "poll" ? Task.CompletedTask : Flow();
            // The flow's update goes straight to the fake service: only the script's Create and Delete count as its writes.
            await RunCase(control, cases, "PollUntil finds the record on the third attempt", polling, RunStatus.Success, "Success (writes: 2 real, 0 simulated)",
                new[] { "PollUntil · attempt 1 · 0.0 s · nothing yet", "PollUntil · attempt 2 · ", "PollUntil · attempt 3 · ", " · found", "folder Contoso-Outbox-Folder" });
            await flow;
        }

        // Spec 6.6: three real creates are listed in tracked.json, then DeleteTracked leaves none of them in the fake service.
        static async Task TrackingCase(XrmRunControl control, List<Dictionary<string, object>> cases)
        {
            // deletetracked: the script never calls DeleteTracked, so the three records stay and the case FAILS.
            var deleteTracked = BreakMode == "deletetracked" ? "" : "        ctx.DeleteTracked();\n";
            var source = "using Microsoft.Xrm.Sdk;\nusing XrmRun;\npublic class CleanAccounts : IScript\n{\n" + TargetDev
                + "    const bool DryRun = false; // @host\n"
                + "    public void Run(Ctx ctx)\n    {\n"
                + "        foreach (var name in new[] { \"Contoso\", \"Fabrikam\", \"Northwind\" }) ctx.Log(\"created \", ctx.Service.Create(new Entity(\"account\") { [\"name\"] = name }));\n"
                + deleteTracked + "    }\n}";
            await RunCase(control, cases, "3 creates then DeleteTracked", source, RunStatus.Success, "Success (writes: 6 real, 0 simulated)", new[] { "DeleteTracked · 3 deleted, 0 failed" });
            var ids = System.Text.RegularExpressions.Regex.Matches(control.LogText, "created ([0-9a-f-]{36})").Cast<System.Text.RegularExpressions.Match>()
                .Select(m => Guid.Parse(m.Groups[1].Value)).ToList();
            var left = ids.Count(id => InFakeService(control, id));
            List<object> tracked = null;
            try { tracked = new JavaScriptSerializer().Deserialize<List<object>>(File.ReadAllText(Path.Combine(control.LastResult.RunFolder, "tracked.json"))); } catch { }
            cases.Last()["created"] = ids.Count;
            cases.Last()["leftInFakeService"] = left;
            cases.Last()["trackedJsonEntries"] = tracked?.Count ?? -1;
            if (ids.Count != 3 || left != 0 || tracked?.Count != 3) cases.Last()["ok"] = false;
        }

        // Spec 5, 8.4, 10.8: a script writes a CSV under the repo root and logs a record. The CSV is listed in run.json files, the
        // log line naming it links to the file, and the record's line links to its form; a click on that link (a mouse message
        // posted to the log pane itself) reaches the link's opener, swapped here so no browser opens.
        // External sends (spec 7.2): in DryRun a SendEmail and a Predict are not sent, and the log ends with one highlighted line per
        // kind; a real SendEmail (IssueSend false: marked sent, nothing delivered) is sent and the status line warns about it.
        // externalsend: the DryRun script sends nothing outside Dataverse, so the highlighted lines are missing and the case FAILS.
        static async Task ExternalSendCases(XrmRunControl control, List<Dictionary<string, object>> cases)
        {
            var sends = BreakMode == "externalsend" ? ""
                : "        ctx.Service.Execute(new SendEmailRequest { EmailId = email, IssueSend = true, TrackingToken = \"\" });\n"
                + "        ctx.Service.Execute(new OrganizationRequest(\"Predict\") { [\"Target\"] = new EntityReference(\"msdyn_aimodel\", Guid.NewGuid()) });\n";
            var dryRunSource = "using System;\nusing Microsoft.Xrm.Sdk;\nusing Microsoft.Crm.Sdk.Messages;\nusing XrmRun;\npublic class WelcomeEmails : IScript\n{\n" + TargetDev
                + "    public void Run(Ctx ctx)\n    {\n"
                + "        var email = ctx.Service.Create(new Entity(\"email\") { [\"subject\"] = \"Contoso welcome\" });\n" + sends
                + "    }\n}";
            var before = control.FakeService?.Requests.Count ?? -1;
            await RunCase(control, cases, "external sends in DryRun", dryRunSource, RunStatus.Success, "Success (writes: 0 real, 3 simulated)",
                new[] { "[dry-run] SendEmail email", "[dry-run] Predict msdyn_aimodel", "⚠ would send 1 email", "⚠ would make 1 AI call" });
            var check = cases.Last();
            check["fakeRequestsRecorded"] = (control.FakeService?.Requests.Count ?? -1) - before;
            var lines = control.LogText.Split('\n');
            var marked = Enumerable.Range(0, lines.Length).Where(i => lines[i].StartsWith(ExternalSendKind.Marker, StringComparison.Ordinal)).ToList();
            check["highlightedLines"] = string.Join(" | ", marked.Where(control.LogPane.IsHighlighted).Select(i => lines[i]));
            check["runJsonExternalSends"] = ExternalSendCount(control.LastResult);
            if ((int)check["fakeRequestsRecorded"] != 0 || marked.Count != 2 || !marked.All(control.LogPane.IsHighlighted) || (int)check["runJsonExternalSends"] != 2) check["ok"] = false;

            var realSource = "using System;\nusing Microsoft.Xrm.Sdk;\nusing Microsoft.Crm.Sdk.Messages;\nusing XrmRun;\npublic class WelcomeEmailSent : IScript\n{\n" + TargetDev
                + "    const bool DryRun = false; // @host\n"
                + "    public void Run(Ctx ctx)\n    {\n"
                + "        var email = ctx.Service.Create(new Entity(\"email\") { [\"subject\"] = \"Contoso welcome\" });\n"
                + "        ctx.Service.Execute(new SendEmailRequest { EmailId = email, IssueSend = false, TrackingToken = \"\" });\n"
                + "        ctx.Service.Delete(\"email\", email);\n    }\n}";
            await RunCase(control, cases, "real external send", realSource, RunStatus.Success, "Success (writes: 3 real, 0 simulated) ⚠ sent 1 email", new[] { "⚠ sent 1 email" });
            cases.Last()["runJsonExternalSends"] = ExternalSendCount(control.LastResult);
            if ((int)cases.Last()["runJsonExternalSends"] != 1) cases.Last()["ok"] = false;
        }

        // run.json externalSends.count; -1 when it can't be read.
        static int ExternalSendCount(RunResult result)
        {
            var sends = result == null ? null : ReadJson(Path.Combine(result.RunFolder, "run.json"))?["externalSends"] as Dictionary<string, object>;
            return sends != null && sends.TryGetValue("count", out var count) ? Convert.ToInt32(count) : -1;
        }

        static async Task OutputsCase(XrmRunControl control, List<Dictionary<string, object>> cases, string repo)
        {
            // outputs: the script logs the record's id instead of the record, so its line has no record link and the case FAILS.
            var logged = BreakMode == "outputs" ? "id" : "new EntityReference(\"account\", id)";
            var source = "using System.Collections.Generic;\nusing Microsoft.Xrm.Sdk;\nusing Microsoft.Xrm.Sdk.Query;\nusing XrmRun;\npublic class ExportAccounts : IScript\n{\n" + TargetDev
                + "    const bool DryRun = false; // @host\n"
                + "    public void Run(Ctx ctx)\n    {\n"
                + "        var id = ctx.Service.Create(new Entity(\"account\") { [\"name\"] = \"Contoso, Ltd\" });\n"
                + "        ctx.Csv(\"out/accounts.csv\", new List<Entity> { ctx.Service.Retrieve(\"account\", id, new ColumnSet(\"name\")) });\n"
                + "        ctx.Log(\"record \", " + logged + ");\n"
                + "        ctx.DeleteTracked();\n    }\n}";
            // The Settings window's CSV separator (a pipe: no PC's list separator) is what ctx.Csv writes and run.json records.
            // csvseparator: leaves the separator as it was, so the CSV and run.json checks FAIL.
            string separatorShown = null;
            if (BreakMode != "csvseparator") await WithSettings(control, dialog => { dialog.ChooseSeparator(CsvSeparatorChoice.Pipe); separatorShown = dialog.SeparatorText; });
            try
            {
                await RunCase(control, cases, "Csv and a record link", source, RunStatus.Success, "Success (writes: 2 real, 0 simulated)", new[] { "Csv · out/accounts.csv (1 row)" });
            }
            finally
            {
                await WithSettings(control, dialog => dialog.ChooseSeparator(CsvSeparatorChoice.WindowsListSeparator));
            }
            var check = cases.Last();
            check["separatorShown"] = separatorShown;
            var csvPath = Path.Combine(repo, "out", "accounts.csv");
            var csv = File.Exists(csvPath) ? File.ReadAllBytes(csvPath) : new byte[0];
            check["csvBom"] = csv.Length >= 3 && csv[0] == 0xEF && csv[1] == 0xBB && csv[2] == 0xBF;
            check["csvText"] = csv.Length >= 3 ? Encoding.UTF8.GetString(csv, 3, csv.Length - 3) : null;
            var files = (ReadJson(Path.Combine(control.LastResult?.RunFolder ?? "", "run.json"))?["files"] as System.Collections.IEnumerable)?.Cast<Dictionary<string, object>>()
                .Select(f => f["path"] + " (" + f["separator"] + ")").ToList();
            check["runJsonFiles"] = files == null ? null : string.Join(", ", files);

            var lines = control.LogText.Split('\n');
            var csvLine = Array.FindIndex(lines, l => l.StartsWith("Csv · "));
            var recordLine = Array.FindIndex(lines, l => l.StartsWith("record "));
            var csvLinks = csvLine < 0 ? new List<LogPane.Link>() : control.LogPane.LinksOnLine(csvLine).ToList();
            var recordLinks = recordLine < 0 ? new List<LogPane.Link>() : control.LogPane.LinksOnLine(recordLine).ToList();
            check["csvLineLinks"] = string.Join(" | ", csvLinks.Select(l => l.Kind + " " + l.Target));
            check["recordLine"] = recordLine < 0 ? null : lines[recordLine];
            check["recordLineLinks"] = string.Join(" | ", recordLinks.Select(l => l.Kind + " " + l.Target));
            var id = recordLine < 0 ? null : System.Text.RegularExpressions.Regex.Match(lines[recordLine], "[0-9a-f-]{36}").Value;
            var form = "https://contoso-dev.crm.example/main.aspx?etn=account&id=" + id + "&pagetype=entityrecord";

            // The click: button down then up on the link's second character, sent to the log pane's own window.
            LogPane.Link clicked = null;
            var record = recordLinks.FirstOrDefault(l => l.Kind == LinkOpens.Url);
            if (record != null)
            {
                var pane = control.LogPane;
                var open = pane.OpenLink;
                pane.OpenLink = link => clicked = link;
                try
                {
                    var at = pane.GetPositionFromCharIndex(record.Start + 1);
                    var point = (IntPtr)(((at.Y + pane.Font.Height / 2) << 16) | ((at.X + 2) & 0xFFFF));
                    SendMessage(pane.Handle, 0x0201, (IntPtr)1, point); // WM_LBUTTONDOWN, MK_LBUTTON
                    SendMessage(pane.Handle, 0x0202, IntPtr.Zero, point); // WM_LBUTTONUP
                    await Task.Delay(50);
                }
                finally { pane.OpenLink = open; }
            }
            check["clickOpened"] = clicked == null ? null : clicked.Kind + " " + clicked.Target;

            check["ok"] = (bool)check["ok"] && (bool)check["csvBom"] && (string)check["csvText"] == "name|accountid\r\nContoso, Ltd|" + id + "\r\n"
                && separatorShown == "Pipe (|)" && (string)check["runJsonFiles"] == "out/accounts.csv (|)"
                && (string)check["csvLineLinks"] == "File " + csvPath
                && (string)check["recordLineLinks"] == "Url " + form
                && (string)check["clickOpened"] == "Url " + form;
        }

        [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h, int m, IntPtr w, IntPtr l);

        // Spec 4.4, 6.2 step 7, 6.7, 10.5: step 1 creates three accounts then works through batches; Cancel stops it, and the cleanup
        // still runs (it has its own Cancel, so the button is Cancel again), reads ctx.Run.Status, and DeleteTracked removes the
        // three accounts from the fake service. The Steps tab shows the cleanup row, Pending before the run and Success after.
        static async Task CleanupCase(XrmRunControl control, List<Dictionary<string, object>> cases)
        {
            // cleanup: the method is not marked [Cleanup], so it never runs, the accounts stay and the case FAILS.
            var marker = BreakMode == "cleanup" ? "" : "[Cleanup] ";
            var source = "using Microsoft.Xrm.Sdk;\nusing XrmRun;\npublic class CleanedBatches : IScript\n{\n" + TargetDev
                + "    const bool DryRun = false; // @host\n"
                + "    const string Cleanup = \"Always\"; // @host options=Always|OnSuccess|Never\n"
                + "    [Step(1, \"Create and batch\")] public void Act(Ctx ctx)\n    {\n"
                + "        foreach (var name in new[] { \"Contoso\", \"Fabrikam\", \"Northwind\" }) ctx.Log(\"created \", ctx.Service.Create(new Entity(\"account\") { [\"name\"] = name }));\n"
                + "        for (var b = 1; b <= 100; b++) { ctx.Checkpoint(\"Batch \" + b + \"/100\"); System.Threading.Thread.Sleep(50); }\n    }\n"
                + "    [Step(2, \"Report\")] public void Report(Ctx ctx) { ctx.Log(\"report\"); }\n"
                + "    " + marker + "public void Clean(Ctx ctx)\n    {\n"
                + "        ctx.Log(\"cleanup sees \", ctx.Run.Status, \" after \", ctx.Run.LastCheckpoint);\n"
                + "        System.Threading.Thread.Sleep(1500);\n"
                + "        ctx.DeleteTracked();\n    }\n}";
            var check = new Dictionary<string, object> { { "label", "Cancel during a step, then the cleanup" }, { "ok", false } };
            cases.Add(check);
            // The Steps tab keeps the cleanup status shown while the buffer changes (spec 10.5), and the case before this one ran a
            // cleanup: a buffer without one clears the row first.
            control.Pane.Editor.Text = "using XrmRun;\npublic class Empty : IScript\n{\n    public void Run(Ctx ctx) { }\n}";
            await WaitFor(() => control.StepsTab.CleanupRowText == null, 5000);
            control.Pane.Editor.Text = source;
            await WaitFor(() => control.StepsTab.CleanupRowText != null, 5000);
            check["cleanupRowBefore"] = control.StepsTab.CleanupRowText;
            var task = control.RunAsync();
            await WaitForLog(control, "Batch 3/100");
            control.CancelButton.PerformClick();
            var cleanupRan = await WaitForLog(control, "cleanup sees ");
            // The cleanup sleeps 1.5 s: meanwhile the Cancel button is offered again, for the cleanup's own Cancel.
            await WaitFor(() => control.CancelButton.Text == "Cancel" && control.CancelButton.Enabled, 1000);
            check["buttonDuringCleanup"] = control.CancelButton.Text + " " + control.CancelButton.Enabled;
            check["cleanupRowDuring"] = control.StepsTab.CleanupRowText;
            await Task.WhenAny(task, Task.Delay(15000));
            var result = control.LastResult;
            var ids = System.Text.RegularExpressions.Regex.Matches(control.LogText, "created ([0-9a-f-]{36})").Cast<System.Text.RegularExpressions.Match>()
                .Select(m => Guid.Parse(m.Groups[1].Value)).ToList();
            var left = ids.Count(id => InFakeService(control, id));
            var runJson = result == null ? null : ReadJson(Path.Combine(result.RunFolder, "run.json"));
            var cleanupJson = runJson?["cleanup"] as Dictionary<string, object>;
            check["cleanupRan"] = cleanupRan;
            check["status"] = result?.Status.ToString();
            check["statusText"] = control.StatusText;
            check["logText"] = control.LogText;
            check["paneRows"] = string.Join(", ", control.StepsTab.RowTexts);
            check["cleanupRowAfter"] = control.StepsTab.CleanupRowText;
            check["runJsonCleanup"] = cleanupJson == null ? null : cleanupJson["mode"] + " " + cleanupJson["status"];
            check["created"] = ids.Count;
            check["leftInFakeService"] = left;
            check["ok"] = (string)check["cleanupRowBefore"] == "Cleanup Pending" && cleanupRan && (string)check["buttonDuringCleanup"] == "Cancel True"
                && (string)check["cleanupRowDuring"] == "Cleanup Running"
                && result?.Status == RunStatus.Cancelled && control.StatusText == "Cancelled (writes: 6 real, 0 simulated)"
                && control.LogText.Contains("cleanup sees Cancelled after Batch ") && control.LogText.Contains("DeleteTracked · 3 deleted, 0 failed") && !control.LogText.Contains("report")
                && (string)check["paneRows"] == "1 Cancelled, 2 Skipped" && (string)check["cleanupRowAfter"] == "Cleanup Success"
                && (string)check["runJsonCleanup"] == "Always Success" && ids.Count == 3 && left == 0;
        }

        // Spec 5, 10.5: ctx.Expect. Step 2 makes three checks, one fails: the log shows ✓ and ✗ lines in the success and error
        // colours, step 2 ends Failed with "1 of 3 checks failed: ...", step 3 is Skipped, the cleanup still runs and its own check
        // holds. The Steps tab shows "2/3 checks" in the error colour beside step 2, with the list open (a failed check opens it; a
        // click closes and opens it), and "1/1 check" beside the cleanup, whose list opens on a click. run.json lists the four
        // checks, the cleanup's with step null and cleanup true.
        // checks: the Steps tab shows no checks, so the case FAILS.
        static async Task ChecksCase(XrmRunControl control, List<Dictionary<string, object>> cases)
        {
            const string source = "using XrmRun;\npublic class OutboxChecks : IScript\n{\n" + TargetDev
                + "    const string Cleanup = \"Always\"; // @host options=Always|OnSuccess|Never\n"
                + "    [Step(1, \"Arrange\")] public void Arrange(Ctx ctx) { ctx.Log(\"arrange\"); }\n"
                + "    [Step(2, \"Assert\")] public void Assert(Ctx ctx)\n    {\n"
                + "        ctx.Expect(true, \"a child outbox appears\");\n"
                + "        ctx.Expect(false, \"the child targets Outlook\");\n"
                + "        ctx.Expect(true, \"the child has a folder id\");\n    }\n"
                + "    [Step(3, \"Report\")] public void Report(Ctx ctx) { ctx.Log(\"report\"); }\n"
                + "    [Cleanup] public void Clean(Ctx ctx) { ctx.Expect(true, \"nothing left behind\"); }\n}";
            const string passed = CheckResult.PassedMark, failed = CheckResult.FailedMark;
            await RunCase(control, cases, "ctx.Expect checks", source, RunStatus.Failed, "Failed: 1 of 3 checks failed: the child targets Outlook",
                new[] { passed + "a child outbox appears", failed + "the child targets Outlook", passed + "the child has a folder id", passed + "nothing left behind" }, "Fail", 2);
            var check = new Dictionary<string, object>();
            var steps = control.StepsTab;
            try
            {
                var lines = control.LogText.Split('\n');
                int LineOf(string text) => Array.FindIndex(lines, l => l == text);
                var failedLine = LineOf(failed + "the child targets Outlook");
                var passedLine = LineOf(passed + "a child outbox appears");
                string ColourName(int line) => control.LogPane.ColorOfLine(line).ToArgb() == StepsPane.PassedColor.ToArgb() ? "success"
                    : control.LogPane.ColorOfLine(line).ToArgb() == StepsPane.FailedColor.ToArgb() ? "error" : control.LogPane.ColorOfLine(line).Name;
                check["logColours"] = failedLine < 0 || passedLine < 0 ? "lines not found" : "passed " + ColourName(passedLine) + ", failed " + ColourName(failedLine);
                check["paneRows"] = string.Join(", ", steps.RowTexts) + ", " + steps.CleanupRowText;
                check["step1Checks"] = steps.ChecksTextOf(1);
                check["step2Checks"] = steps.ChecksTextOf(2) + (steps.ChecksShowFailed(2) ? " (error colour)" : "");
                check["step2ListOpen"] = string.Join(" | ", steps.CheckLinesOf(2));
                steps.ToggleChecks(2);
                check["step2ListClosed"] = string.Join(" | ", steps.CheckLinesOf(2));
                steps.ToggleChecks(2);
                check["step2ListReopened"] = string.Join(" | ", steps.CheckLinesOf(2));
                check["cleanupChecks"] = steps.ChecksTextOf(null) + (steps.ChecksShowFailed(null) ? " (error colour)" : "");
                check["cleanupListBefore"] = string.Join(" | ", steps.CheckLinesOf(null));
                steps.ToggleChecks(null);
                check["cleanupListAfterClick"] = string.Join(" | ", steps.CheckLinesOf(null));
                var runJson = control.LastResult == null ? null : ReadJson(Path.Combine(control.LastResult.RunFolder, "run.json"));
                var listed = (runJson?["checks"] as System.Collections.IEnumerable)?.Cast<Dictionary<string, object>>()
                    .Select(c => (c["step"] ?? "null") + (c.ContainsKey("cleanup") ? " cleanup" : "") + " " + c["message"] + " " + c["ok"]);
                check["runJsonChecks"] = listed == null ? null : string.Join(", ", listed);
                const string list = "✓ a child outbox appears | ✗ the child targets Outlook | ✓ the child has a folder id";
                check["ok"] = (string)check["logColours"] == "passed success, failed error"
                    && (string)check["paneRows"] == "1 Success, 2 Failed, 3 Skipped, Cleanup Success" && check["step1Checks"] == null
                    && (string)check["step2Checks"] == "2/3 checks (error colour)" && (string)check["step2ListOpen"] == list
                    && (string)check["step2ListClosed"] == "" && (string)check["step2ListReopened"] == list
                    && (string)check["cleanupChecks"] == "1/1 check" && (string)check["cleanupListBefore"] == "" && (string)check["cleanupListAfterClick"] == "✓ nothing left behind"
                    && (string)check["runJsonChecks"] == "2 a child outbox appears True, 2 the child targets Outlook False, 2 the child has a folder id True, null cleanup nothing left behind True"
                    && !control.LogText.Contains("report");
            }
            catch (Exception thrown) { check["exception"] = thrown.ToString(); check["ok"] = false; }
            cases.Last()["checks"] = check;
            if (!(bool)check["ok"]) cases.Last()["ok"] = false;
        }

        // Spec 4.2, 8.4, 9: // @include. The script pulls in helpers/IncludeFinders.cs from the scripts folder (here the repo folder):
        // the run succeeds with the helper's log line, the log names the included file, run.json lists it with the sha256 of its bytes
        // and the run folder keeps a copy under included/. A second script includes a file that isn't there: CompileError, the error
        // on its @include line (1,1) in the log, nothing run.
        // include: the script's @include line is left out, so the helper's class is unknown and the first case FAILS.
        static async Task IncludeCases(XrmRunControl control, List<Dictionary<string, object>> cases, string repo)
        {
            var helper = Path.Combine(repo, "helpers", "IncludeFinders.cs");
            Directory.CreateDirectory(Path.GetDirectoryName(helper));
            File.WriteAllText(helper, "public static class IncludeFinders\n{\n    public static string Outbox() => \"found by the included helper\";\n}\n");
            var source = (BreakMode == "include" ? "" : "// @include helpers/IncludeFinders.cs\n")
                + "using XrmRun;\npublic class WithHelper : IScript\n{\n" + TargetDev + "    public void Run(Ctx ctx) { ctx.Log(IncludeFinders.Outbox()); }\n}";
            await RunCase(control, cases, "@include helper", source, RunStatus.Success, "Success", new[] { "Included: helpers/IncludeFinders.cs", "found by the included helper" });
            var check = new Dictionary<string, object>();
            try
            {
                var result = control.LastResult;
                var runJson = result == null ? null : ReadJson(Path.Combine(result.RunFolder, "run.json"));
                var listed = (runJson?["includes"] as System.Collections.IEnumerable)?.Cast<Dictionary<string, object>>().ToList();
                string sha;
                using (var sha256 = System.Security.Cryptography.SHA256.Create()) sha = string.Concat(sha256.ComputeHash(File.ReadAllBytes(helper)).Select(b => b.ToString("x2")));
                check["runJsonIncludes"] = listed == null ? null : string.Join(", ", listed.Select(i => i["path"] + " " + i["sha256"]));
                var copy = result == null ? null : Path.Combine(result.RunFolder, "included", "helpers", "IncludeFinders.cs");
                check["copied"] = copy != null && File.Exists(copy) && File.ReadAllBytes(copy).SequenceEqual(File.ReadAllBytes(helper));
                check["ok"] = (string)check["runJsonIncludes"] == "helpers/IncludeFinders.cs " + sha && (bool)check["copied"];
            }
            catch (Exception thrown) { check["exception"] = thrown.ToString(); check["ok"] = false; }
            cases.Last()["includes"] = check;
            if (!(bool)check["ok"]) cases.Last()["ok"] = false;

            var missing = "// @include helpers/Missing.cs\nusing XrmRun;\npublic class MissingHelper : IScript\n{\n" + TargetDev + "    public void Run(Ctx ctx) { ctx.Log(\"missing-helper script ran\"); }\n}";
            await RunCase(control, cases, "@include missing", missing, RunStatus.CompileError, "CompileError: 1 error",
                new[] { "ERROR XR0004 (1,1): @include helpers/Missing.cs: no such file in the scripts folder." });
            if (control.LogText.Contains("missing-helper script ran")) cases.Last()["ok"] = false;
        }

        // Spec 10.8: a run's log starts with its header, whatever the order the run's line posts and its end reach the UI thread in.
        // The post that shows the run's lines is held back 300 ms (as a busy UI thread makes it); a run that ends CompileError (its
        // errors are added by the run's end) still shows the header first, then the error.
        // logorder: the run's end adds its errors without first showing the lines still on their way, so the case FAILS.
        static async Task LogOrderCase(XrmRunControl control, List<Dictionary<string, object>> cases)
        {
            var check = new Dictionary<string, object> { { "label", "log order" }, { "ok", false }, { "runFolder", new Dictionary<string, object> { { "ok", true } } } };
            cases.Add(check);
            const string error = "ERROR XR0004 (1,1): @include helpers/Missing.cs: no such file in the scripts folder.";
            try
            {
                control.Pane.Editor.Text = "// @include helpers/Missing.cs\nusing XrmRun;\npublic class LogOrder : IScript\n{\n" + TargetDev + "    public void Run(Ctx ctx) { }\n}";
                ScriptTab.LogPostDelayMs = 300;
                await control.RunAsync();
                var atEnd = control.LogText.Split('\n').Where(l => l.Length > 0).ToList();
                await WaitFor(() => control.LogText.Contains("Run " + control.LastResult?.RunId), 3000);
                await Task.Delay(400); // a post still held back lands now
                var lines = control.LogText.Split('\n').Where(l => l.Length > 0).ToList();
                var header = lines.FindIndex(l => l.StartsWith("Run " + control.LastResult?.RunId + " → ", StringComparison.Ordinal));
                var errorAt = lines.IndexOf(error);
                check["atEnd"] = string.Join(" | ", atEnd);
                check["lines"] = string.Join(" | ", lines);
                check["status"] = "result " + control.LastResult?.Status + ", header at " + header + ", error at " + errorAt + ", link [" + control.LogLinkOnLine(0) + "]";
                check["ok"] = control.LastResult?.Status == RunStatus.CompileError && header == 0 && errorAt > 0 && atEnd.FirstOrDefault()?.StartsWith("Run ", StringComparison.Ordinal) == true
                    && control.LogLinkOnLine(0) == control.LastResult?.RunFolder && lines.Count(l => l == error) == 1;
            }
            catch (Exception thrown) { check["exception"] = thrown.ToString(); }
            finally { ScriptTab.LogPostDelayMs = 0; }
            check["statusText"] = control.StatusText;
        }

        // Spec 4.6, 10.1, 10.3, 10.5: scenarios in the UI. A script with three scenarios opens: the Params tab's dropdown lists
        // (file values) then them, the Run menu offers Run all scenarios (3). Picking Outlook marks and disables the consts it sets and
        // shows its values; the file's bytes and the buffer stay as they were. Run takes it: the log header and the next line name it,
        // the run folder ends with it, the history row shows it. Run all scenarios runs the three in turn (the status line counts them
        // and sums them up, the Steps tab follows, a history row each, Teams failing a check), the pick stays Outlook; the history
        // filter keeps one scenario. Reset state on Outlook deletes its state alone. A bridge series of the same file shows its
        // progress in the status line and the scenario on the toolbar. A scenario renamed in the buffer gives way to (file values).
        // scenarios: the pick is dropped, so nothing is marked and Run runs the file's values: the case FAILS.
        static async Task ScenariosCase(XrmRunControl control, List<Dictionary<string, object>> cases, string repo)
        {
            var check = new Dictionary<string, object> { { "label", "scenarios" }, { "ok", false }, { "runFolder", new Dictionary<string, object> { { "ok", true } } } };
            cases.Add(check);
            var file = Path.Combine(repo, "scripts", "ScenarioDemo.cs");
            var source = "using XrmRun;\n"
                + "[Scenario(\"Outlook\", \"Target=Outlook\", \"TimeoutSec=300\")]\n[Scenario(\"Slow flow\", \"TimeoutSec=600\")]\n[Scenario(\"Teams\", \"Target=Teams\")]\n"
                + "public class ScenarioDemo : IScript\n{\n" + TargetDev
                + "    const string Target = \"SharePoint\"; // @param options=SharePoint|Outlook|Teams\n"
                + "    const int TimeoutSec = 120; // @param min=10 max=600\n"
                + "    [Step(1, \"Store\")] public void Store(Ctx ctx) { ctx.State[\"target\"] = Target; ctx.Log(\"target \", Target, \" timeout \", TimeoutSec); System.Threading.Thread.Sleep(300); }\n"
                + "    [Step(2, \"Check\")] public void Check(Ctx ctx) { ctx.Expect(Target != \"Teams\", \"the target isn't Teams\"); ctx.Expect(true, \"always\"); }\n}\n";
            var explorer = control.Explorer;
            var ok = new List<bool>();
            void Note(string key, bool passed, string seen)
            {
                ok.Add(passed);
                check[key] = (passed ? "" : "FAILED ") + seen;
            }
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file));
                File.WriteAllText(file, source);
                var bytes = File.ReadAllBytes(file);
                control.OpenFile(file);
                var tab = control.Active;
                var pane = control.ParamsTab;
                control.SelectSideTab("Params");
                var listed = await WaitFor(() => pane.ScenarioItems.Count == 4, 8000);
                Note("listed", listed && string.Join(", ", pane.ScenarioItems) == "(file values), Outlook, Slow flow, Teams"
                    && pane.ScenarioDescription == "The values written in the file. Changing a control rewrites its const." && pane.MarkedRows.Count == 0
                    && string.Join(", ", control.RunMenuItems) == "Run all steps, Run all scenarios (3)",
                    string.Join(", ", pane.ScenarioItems) + " [" + pane.ScenarioDescription + "] menu " + string.Join(", ", control.RunMenuItems));

                // Pick Outlook: its consts marked, disabled, with its values; the file and the buffer as they were.
                pane.ChooseScenario("Outlook");
                Note("picked", string.Join(", ", pane.MarkedRows) == "Target, TimeoutSec" && pane.DisabledRows.SequenceEqual(new[] { "Target", "TimeoutSec" })
                    && pane.RowTexts.Contains("Target=Outlook") && pane.RowTexts.Contains("TimeoutSec=300") && pane.RowTexts.Contains("TargetEnv=dev")
                    && pane.ScenarioDescription == "Sets for this run: Target=Outlook, TimeoutSec=300. The file keeps its values."
                    && File.ReadAllBytes(file).SequenceEqual(bytes) && control.Pane.Editor.Text == source && !control.Pane.IsDirty
                    && tab.Scenario == "Outlook" && control.StepsTab.HeadText == "Scenario: Outlook",
                    "marked " + string.Join(", ", pane.MarkedRows) + ", disabled " + string.Join(", ", pane.DisabledRows) + ", rows " + string.Join(", ", pane.RowTexts)
                    + " [" + pane.ScenarioDescription + "], head [" + control.StepsTab.HeadText + "], dirty " + control.Pane.IsDirty);

                // Run takes Outlook.
                control.SelectSideTab("Steps");
                await control.RunAsync();
                var run = control.LastResult;
                var lines = control.LogText.Split('\n').ToList();
                await WaitFor(() => explorer.HistoryLines.Any(l => l.StartsWith("Success " + run?.RunId + "-Outlook ", StringComparison.Ordinal)), 5000);
                Note("run", run?.Status == RunStatus.Success && run.Scenario == "Outlook" && run.RunFolder.EndsWith("-Outlook", StringComparison.Ordinal)
                    && lines[0] == RunHeader.Format(run.RunId, run.RunFolder, "Outlook") && lines[1] == "Scenario: Outlook · Target=Outlook, TimeoutSec=300"
                    && control.LogText.Contains("target Outlook timeout 300") && File.ReadAllBytes(file).SequenceEqual(bytes)
                    && explorer.HistoryLines.Any(l => l.StartsWith("Success " + run.RunId + "-Outlook ", StringComparison.Ordinal) && l.EndsWith(" | scenario Outlook | checks 2/2", StringComparison.Ordinal))
                    && explorer.HistoryFilterItems.SequenceEqual(new[] { "> All scenarios", "Outlook" }),
                    "result " + run?.Status + " " + run?.Scenario + ", log " + string.Join(" | ", lines.Take(3)) + ", history " + string.Join(" / ", explorer.HistoryLines.Take(2))
                    + ", filter " + string.Join(", ", explorer.HistoryFilterItems));

                // Run all scenarios: the status line and the Steps tab follow the series.
                var seen = new List<string>();
                var series = control.RunAllScenariosAsync();
                while (!series.IsCompleted)
                {
                    var now = control.StatusText + " / " + control.StepsTab.HeadText;
                    if (seen.LastOrDefault() != now) seen.Add(now);
                    await Task.Delay(15);
                }
                await series;
                var expectedSeen = new[]
                {
                    "Scenario 1/3 · Outlook · Running... / Scenario 1/3 · Outlook", "Scenario 2/3 · Slow flow · Running... / Scenario 2/3 · Slow flow",
                    "Scenario 3/3 · Teams · Running... / Scenario 3/3 · Teams"
                };
                var log = control.LogText;
                string ScenarioOfHeader(string header)
                {
                    var at = header.IndexOf(" · scenario ", StringComparison.Ordinal);
                    var arrow = header.IndexOf(" → ", StringComparison.Ordinal);
                    return at < 0 || arrow < at ? "(none)" : header.Substring(at + 12, arrow - at - 12);
                }
                var headers = log.Split('\n').Where(l => RunHeader.FolderOf(l) != null).Select(ScenarioOfHeader).ToList();
                var historied = await WaitFor(() => explorer.HistoryEntries.Count(e => e.Scenario != null) == 4, 5000);
                var teams = explorer.HistoryLines.FirstOrDefault(l => l.Contains(" | scenario Teams"));
                Note("series", IsSubsequence(expectedSeen, seen) && control.StatusText == "Failed · 3 scenarios: 2 passed, 1 failed" && control.LastResult?.Scenario == "Teams"
                    && string.Join(", ", headers) == "Outlook, Slow flow, Teams" && log.Contains("target Teams timeout 120") && log.Contains("target SharePoint timeout 600")
                    && log.Contains("All scenarios: Failed · Outlook Success, Slow flow Success, Teams Failed")
                    && historied && teams?.EndsWith(" | checks 1/2 failed", StringComparison.Ordinal) == true && tab.Scenario == "Outlook"
                    && control.StepsTab.HeadText == "Scenario: Teams" && File.ReadAllBytes(file).SequenceEqual(bytes),
                    "seen " + string.Join(" > ", seen) + ", status [" + control.StatusText + "], headers " + string.Join(", ", headers) + ", Teams row [" + teams + "], pick " + tab.Scenario
                    + ", head [" + control.StepsTab.HeadText + "]");

                // The history filter keeps one scenario.
                explorer.FilterHistory("Teams");
                var filtered = explorer.HistoryEntries.Select(e => e.Scenario).ToList();
                explorer.FilterHistory("All scenarios");
                Note("filter", filtered.Count == 1 && filtered[0] == "Teams" && explorer.HistoryEntries.Count == 4,
                    "Teams only: " + string.Join(", ", filtered) + "; all: " + explorer.HistoryEntries.Count);

                // Reset state on Outlook leaves the others.
                var runs = Path.GetDirectoryName(run.RunFolder);
                string State(string name) => Path.Combine(runs, name == null ? "state@dev.json" : "state." + name + "@dev.json");
                pane.ChooseScenario("Outlook");
                var before = string.Join(", ", new[] { "Outlook", "Slowflow", "Teams" }.Where(n => File.Exists(State(n))));
                control.ConfirmReset = () => true;
                var statusBefore = control.StatusText;
                control.StepsTab.ResetButton.PerformClick();
                await WaitFor(() => control.StatusText != statusBefore, 5000);
                control.ConfirmReset = null;
                var after = string.Join(", ", new[] { "Outlook", "Slowflow", "Teams" }.Where(n => File.Exists(State(n))));
                Note("reset", before == "Outlook, Slowflow, Teams" && after == "Slowflow, Teams"
                    && string.Equals(control.StatusText, "State of scenario Outlook reset: deleted " + State("Outlook"), StringComparison.OrdinalIgnoreCase)
                    && control.StepsTab.ResetButton.Text == "Reset state · Outlook",
                    "before " + before + ", after " + after + ", status [" + control.StatusText + "], button [" + control.StepsTab.ResetButton.Text + "]");

                // A bridge series of the file: the same progress, and the toolbar names the scenario at work.
                control.BridgeStatesShown.Clear();
                var bridgeSeen = new List<string>();
                var bridge = Task.Run(() => AskBridgeForLines(new BridgeRequest(BridgeCommand.Run, file, null, true, null, true).ToLine(), 30000));
                while (!bridge.IsCompleted)
                {
                    var now = control.StatusText + " / " + control.StepsTab.HeadText;
                    if (bridgeSeen.LastOrDefault() != now) bridgeSeen.Add(now);
                    await Task.Delay(15);
                }
                var bridgeResult = ResultOf((await bridge)?.LastOrDefault());
                await WaitFor(() => !control.Running, 10000);
                var names = (bridgeResult?["scenarios"] as System.Collections.IEnumerable)?.Cast<Dictionary<string, object>>().Select(s => s["name"] + " " + s["status"]).ToList();
                Note("bridgeSeries", IsSubsequence(new[] { "Scenario 2/3 · Slow flow · Bridge run... / Scenario 2/3 · Slow flow" }, bridgeSeen)
                    && control.BridgeStatesShown.Contains("Agent running · ScenarioDemo.cs · Slow flow") && (string)bridgeResult?["status"] == "Failed"
                    && names != null && string.Join(", ", names) == "Outlook Success, Slow flow Success, Teams Failed" && control.StatusText == "Failed · 3 scenarios: 2 passed, 1 failed"
                    && control.Active == tab,
                    "seen " + string.Join(" > ", bridgeSeen) + ", toolbar " + string.Join(" > ", control.BridgeStatesShown) + ", result " + (names == null ? "none" : string.Join(", ", names))
                    + ", status [" + control.StatusText + "]");

                // A scenario renamed in the buffer: the pick gives way to (file values). The buffer goes back as it was.
                pane.ChooseScenario("Outlook");
                control.SelectSideTab("Params");
                control.Pane.Editor.Text = source.Replace("[Scenario(\"Outlook\"", "[Scenario(\"Mail\"");
                var renamed = await WaitFor(() => pane.ScenarioItems.Contains("Mail"), 5000);
                Note("renamed", renamed && tab.Scenario == null && pane.MarkedRows.Count == 0 && pane.ScenarioDescription.StartsWith("The values written", StringComparison.Ordinal)
                    && control.StepsTab.HeadText == "Scenario: (file values)",
                    "items " + string.Join(", ", pane.ScenarioItems) + ", pick [" + tab.Scenario + "], marked " + string.Join(", ", pane.MarkedRows) + ", head [" + control.StepsTab.HeadText + "]");
                control.Pane.Editor.Text = source;
                control.Pane.Save();
                check["ok"] = ok.Count == 8 && ok.All(o => o);
            }
            catch (Exception thrown) { check["exception"] = thrown.ToString(); }
            check["statusText"] = control.StatusText;
        }

        static bool InFakeService(XrmRunControl control, Guid accountId)
        {
            try
            {
                control.FakeService.Retrieve("account", accountId, new Microsoft.Xrm.Sdk.Query.ColumnSet(false));
                return true;
            }
            // The fake refuses a missing record with a FaultException (the Plugin does not reference System.ServiceModel).
            catch (Exception) { return false; }
        }

        // Spec 8.1, 8.2, 10.1, in the run scenario: the fake connection (a confirmed Dev, bridge switch on) serves \\.\pipe\xrmrun-dev
        // with its discovery file; a run of a file that isn't there gets a Failed result saying so, a path outside the repo folder a
        // refusal; the Policy tab's switch off closes the pipe and deletes the file, on again brings both back.
        // bridgeswitch: turns the switch off outside the Policy tab (the pipe stays up, the case FAILS).
        static async Task BridgeCase(XrmRunControl control, List<Dictionary<string, object>> cases)
        {
            control.SelectSideTab("Policy");
            var check = new Dictionary<string, object> { { "label", "bridge" }, { "runFolder", new Dictionary<string, object> { { "ok", true } } } };
            var script = Path.Combine(control.RepoRoot, "scripts", "NotThere.cs");
            var outside = Path.Combine(Path.GetDirectoryName(control.RepoRoot), "elsewhere", "Hello.cs");
            try
            {
                var onText = control.BridgeStateText;
                var discovery = ReadDiscovery();
                var discoveryOk = discovery != null && discovery.Alias == "dev" && discovery.Pipe == FakePipe && discovery.Pid == Process.GetCurrentProcess().Id
                    && discovery.ConnectionName == "Contoso Dev" && discovery.Tag == "Dev" && discovery.Url == "https://contoso-dev.crm.example/";
                var run = await Task.Run(() => AskBridge(new BridgeRequest(BridgeCommand.Run, script, 2, false).ToLine()));
                var refused = await Task.Run(() => AskBridge(new BridgeRequest(BridgeCommand.Run, outside, null, true).ToLine()));
                await TurnBridgeOff(control);
                var offText = control.BridgeStateText;
                var fileAfterOff = ReadDiscovery() != null;
                var pipeAfterOff = await Task.Run(() => BridgeAnswers());
                await TurnBridgeOn(control);
                var backText = control.BridgeStateText;
                var back = ReadDiscovery() != null && await Task.Run(() => BridgeAnswers());
                var answersOk = run?.Status == "Failed" && run.Error != null && run.Error.StartsWith("XrmRun can't read the script " + script + ": ", StringComparison.Ordinal)
                    && refused?.Status == "Failed" && refused.Error.StartsWith("The path " + outside + " is outside the repo folder", StringComparison.Ordinal);
                check["status"] = "on [" + onText + "], discovery ok " + discoveryOk + ", run [" + run?.Status + ": " + run?.Error
                    + "], outside [" + refused?.Error + "], off [" + offText + "] file " + fileAfterOff + " pipe " + pipeAfterOff + ", on again [" + backText + "] up " + back;
                check["ok"] = onText == "Bridge on · " + FakePipe && discoveryOk && answersOk && offText == "Bridge off" && !fileAfterOff && !pipeAfterOff
                    && backText == onText && back;
            }
            finally { control.FakePolicy = null; }
            check["statusText"] = control.StatusText;
            cases.Add(check);
        }

        // Spec 6.1, 7.6, in the run scenario: a bridge validate reads the file from disk and answers Valid, CompileError, or Blocked
        // by the code guard (layer Guard, the rule and the source line); with the Policy tab's Unrestricted code on, the guarded file is
        // Valid. Nothing reaches the fake service. guard: turns Unrestricted code on before the first guarded validate, so the case FAILS.
        static async Task BridgeValidateCase(XrmRunControl control, List<Dictionary<string, object>> cases)
        {
            var check = new Dictionary<string, object> { { "label", "bridge validate" }, { "runFolder", new Dictionary<string, object> { { "ok", true } } } };
            var folder = Path.Combine(control.RepoRoot, "scripts");
            Directory.CreateDirectory(folder);
            string Write(string name, string body)
            {
                var path = Path.Combine(folder, name + ".cs");
                File.WriteAllText(path, "using XrmRun;\npublic class " + name + " : IScript\n{\n" + TargetDev + "    public void Run(Ctx ctx)\n    {\n        " + body + "\n    }\n}");
                return path;
            }
            var valid = Write("Valid", "ctx.Log(\"hello\");");
            var broken = Write("Broken", "int x = ;");
            var guarded = Write("Guarded", "System.Diagnostics.Process.Start(\"notepad.exe\");");
            string Ask(string path) => AskBridgeForLastLine(new BridgeRequest(BridgeCommand.Validate, path, null, false).ToLine());
            try
            {
                // The Params tab reads the users for a type=user const of the buffer (a UI read, which the side pane may do at any time
                // after the last run): done now, so only what the validates send is counted.
                await control.LoadUsersAsync(control.Active.Connection, control.Active);
                var before = control.FakeService.Requests.Count;
                if (BreakMode == "guard") SetUnrestrictedCode(control, true);
                var validResult = await Task.Run(() => Ask(valid));
                var brokenResult = await Task.Run(() => Ask(broken));
                var guardedResult = await Task.Run(() => Ask(guarded));
                SetUnrestrictedCode(control, true);
                var unrestrictedResult = await Task.Run(() => Ask(guarded));
                var sent = control.FakeService.Requests.Count - before;
                // Each bridge validate leaves one [bridge] line in XrmRun's log, with its file and outcome.
                var logged = "[bridge] Validate · " + valid + " · Valid: 1 const, 1 step";
                check["logLine"] = await WaitForLog(control, logged, 5000) ? logged : "missing: " + logged;
                string Status(string line) => ResultOf(line)?["status"] as string;
                var compileErrors = ResultOf(brokenResult)?["compileErrors"] as System.Collections.IList;
                var firstError = compileErrors?.Count > 0 ? (Dictionary<string, object>)compileErrors[0] : null;
                var blocked = ResultOf(guardedResult)?["blocked"] as Dictionary<string, object>;
                check["status"] = "valid [" + Status(validResult) + "], broken [" + Status(brokenResult) + " " + firstError?["code"] + " (" + firstError?["line"] + "," + firstError?["column"] + ")], guarded ["
                    + Status(guardedResult) + " " + blocked?["layer"] + ": " + blocked?["rule"] + " / " + blocked?["request"] + "], unrestricted [" + Status(unrestrictedResult) + "], requests sent " + sent;
                check["ok"] = Status(validResult) == "Valid" && Status(brokenResult) == "CompileError" && (string)firstError?["code"] == "CS1525" && (int?)firstError?["line"] == 7
                    && Status(guardedResult) == "Blocked" && (string)blocked?["layer"] == "Guard" && (string)blocked?["rule"] == "System.Diagnostics.Process is not allowed in bridge runs"
                    && (string)blocked?["request"] == "line 7, System.Diagnostics.Process.Start(\"notepad.exe\")"
                    && Status(unrestrictedResult) == "Valid" && sent == 0 && (string)check["logLine"] == logged;
            }
            finally { control.FakePolicy = null; }
            check["statusText"] = control.StatusText;
            cases.Add(check);
        }

        // The Policy tab's Unrestricted code box, as the user ticks it (the fake connection is Dev, so no Prod question).
        static void SetUnrestrictedCode(XrmRunControl control, bool on)
        {
            control.SelectSideTab("Policy");
            control.PolicyTab.UnrestrictedCodeBox.Checked = on;
        }

        // Spec 6.1, 10.1, in the run scenario: the Validate button checks the editor buffer as a manual validate, so a script the
        // code guard would refuse over the bridge is Valid, and nothing is run or sent.
        static async Task ManualValidateCase(XrmRunControl control, List<Dictionary<string, object>> cases)
        {
            control.Pane.Editor.Text = "using XrmRun;\npublic class Starter : IScript\n{\n" + TargetDev + "    public void Run(Ctx ctx) { System.Diagnostics.Process.GetCurrentProcess(); ctx.Log(\"" + ManualValidateMarker + "\"); }\n}";
            var before = control.FakeService.Requests.Count;
            control.ToolbarButton("Validate").PerformClick();
            await WaitFor(() => control.LastValidate != null && control.StatusText.StartsWith("Valid", StringComparison.Ordinal), 10000);
            var sent = control.FakeService.Requests.Count - before;
            cases.Add(new Dictionary<string, object>
            {
                { "label", "validate (manual)" }, { "statusText", control.StatusText }, { "requestsSent", sent }, { "runFolder", new Dictionary<string, object> { { "ok", true } } },
                { "ok", control.StatusText == "Valid: 1 const, 1 step" && control.LogText.Contains("Validate · ") && !control.LogText.Contains(ManualValidateMarker) && sent == 0 }
            });
        }

        const string ManualValidateMarker = "the manual validate ran the script";

        // Spec 8.3, 11, 13.5, 17, in the run scenario: the dev deploy (or the installed package) puts the agent CLI, the scripts
        // csproj template, the agent guide and the agent skill (cli\skills\xrmrun\SKILL.md) in the private folder's cli\, and the snippet names the guide and the skill; the Settings window's General tab shows the CLI and XrmRun.Abstractions.dll there (nothing "not found"), each
        // Copy button copies its path (the test's clipboard, never the user's), and Copy agent snippet copies lines holding the CLI
        // commands, the template's path and the dotnet build line. The snippet's status command, run as written from the temp folder
        // (outside the repo), exits 0 and lists the discovery folder.
        // agentpaths: the window looks in XrmRun.dll's folder (Plugins\), so the paths are wrong and "not found" (the case FAILS).
        // The tool's logo (XrmToolBox docs: SmallImageBase64 32 x 32, BigImageBase64 80 x 80): the export metadata holds both as PNGs
        // of those sizes, XrmToolBox's manifest (Plugins\manifest.json, what its tool list draws from) holds the same, the
        // BackgroundColor parses, and the tab icon is set at the small icon size. logo: reads SmallImageBase64 as null (the case FAILS).
        static void ToolLogoCase(XrmRunControl control, List<Dictionary<string, object>> cases)
        {
            var metadata = typeof(XrmRunPlugin).GetCustomAttributes(typeof(System.ComponentModel.Composition.ExportMetadataAttribute), false)
                .Cast<System.ComponentModel.Composition.ExportMetadataAttribute>().ToDictionary(a => a.Name, a => a.Value as string);
            if (BreakMode == "logo") metadata["SmallImageBase64"] = null;
            string Png(string base64, int size)
            {
                if (string.IsNullOrEmpty(base64)) return "missing";
                try
                {
                    var bytes = Convert.FromBase64String(base64);
                    if (bytes.Length < 8 || bytes[0] != 0x89 || bytes[1] != (byte)'P' || bytes[2] != (byte)'N' || bytes[3] != (byte)'G') return "not a PNG";
                    using (var stream = new MemoryStream(bytes))
                    using (var image = System.Drawing.Image.FromStream(stream))
                        return image.Width == size && image.Height == size ? "ok" : image.Width + " x " + image.Height;
                }
                catch (Exception ex) { return ex.GetType().Name + ": " + ex.Message; }
            }
            var small = Png(metadata["SmallImageBase64"], 32);
            var big = Png(metadata["BigImageBase64"], 80);
            string color;
            try { color = System.Drawing.ColorTranslator.FromHtml(metadata["BackgroundColor"]).ToArgb().ToString("X8"); }
            catch (Exception ex) { color = ex.Message; }
            string manifest;
            try
            {
                var entry = XrmToolBox.Extensibility.Manifest.ManifestLoader.ReadManifest().PluginMetadata.FirstOrDefault(p => p.Name == "XrmRun");
                manifest = entry == null ? "no XrmRun entry"
                    : entry.SmallImageBase64 == metadata["SmallImageBase64"] && entry.BigImageBase64 == metadata["BigImageBase64"] && entry.BackgroundColor == metadata["BackgroundColor"] ? "same"
                    : "differs (version " + entry.Version + ")";
            }
            catch (Exception ex) { manifest = ex.GetType().Name + ": " + ex.Message; }
            var tab = control.PluginIcon;
            var tabSize = tab == null ? "missing" : tab.Width + " x " + tab.Height;
            var expectedTab = SystemInformation.SmallIconSize.Width + " x " + SystemInformation.SmallIconSize.Height;
            cases.Add(new Dictionary<string, object>
            {
                { "label", "tool logo" }, { "runFolder", new Dictionary<string, object> { { "ok", true } } },
                { "logText", "SmallImageBase64 (32 px): " + small + "\nBigImageBase64 (80 px): " + big + "\nBackgroundColor " + metadata["BackgroundColor"] + ": " + color
                    + "\nmanifest.json: " + manifest + "\ntab icon: " + tabSize + " (small icon size " + expectedTab + ")" },
                { "ok", small == "ok" && big == "ok" && color == "FF1F4FD1" && manifest == "same" && tabSize == expectedTab }
            });
        }

        static async Task AgentCliCase(XrmRunControl control, List<Dictionary<string, object>> cases)
        {
            var folder = Path.Combine(XrmToolBox.Extensibility.Paths.PluginsPath, "XrmRun");
            var copied = new List<string>();
            string cli = null, abstractions = null, missing = null, copiedLine = null;
            await WithSettings(control, dialog =>
            {
                dialog.CopyToClipboard = copied.Add;
                cli = dialog.CliPathShown;
                abstractions = dialog.AbstractionsPathShown;
                missing = dialog.MissingShown;
                dialog.CopyCli();
                dialog.CopyAbstractions();
                dialog.CopySnippet();
                copiedLine = dialog.CopiedShown;
            });
            var setup = XrmRunControl.InstalledAgentSetup();
            // run-xtb-selftest.ps1 put the download mark on every cli file and set no policy: the marks are gone and the snippet's
            // status command, which sets RemoteSigned for its own process and no other policy, runs on this machine's policy.
            await XrmRunControl.RemoveDownloadMarksOnce();
            var cliFiles = Directory.GetFiles(Path.Combine(folder, AgentSetup.CliFolder), "*", SearchOption.AllDirectories);
            var marked = cliFiles.Where(ScriptHost.HasDownloadMark).Select(f => f.Substring(folder.Length + 1)).ToList();
            var snippet = copied.Count == 3 ? copied[2] : string.Empty;
            var template = Path.Combine(folder, AgentSetup.CliFolder, AgentSetup.CsprojTemplateFile);
            var guide = Path.Combine(folder, AgentSetup.CliFolder, AgentSetup.AgentGuideFile);
            var skill = Path.Combine(folder, AgentSetup.CliFolder, AgentSetup.SkillFile);
            var status = setup.SnippetCommand("status") ?? string.Empty;
            const string shell = "powershell ";
            var (exit, output) = status.StartsWith(shell, StringComparison.Ordinal)
                ? await Task.Run(() => RunOutside("powershell.exe", status.Substring(shell.Length), Path.GetTempPath()))
                : (-1, "the snippet has no status command");
            var pathsOk = string.Equals(cli, Path.Combine(folder, AgentSetup.CliFolder, AgentSetup.CliFile), StringComparison.OrdinalIgnoreCase)
                && string.Equals(abstractions, Path.Combine(folder, AgentSetup.AbstractionsFile), StringComparison.OrdinalIgnoreCase)
                && File.Exists(cli) && File.Exists(abstractions) && File.Exists(template) && File.Exists(guide) && File.Exists(skill) && missing == string.Empty;
            var copiesOk = copied.Count == 3 && copied[0] == cli && copied[1] == abstractions && copiedLine == "Agent snippet copied."
                && snippet.Contains("-File \"" + cli + "\" validate <path>") && snippet.Contains("-File \"" + cli + "\" run <path>")
                && snippet.Contains("\"" + template + "\"") && snippet.Contains("\"" + guide + "\"") && snippet.Contains("\"" + skill + "\"") && snippet.Contains("dotnet build " + AgentSetup.CsprojFile + " -p:XrmRunFolder=\"" + folder + "\"");
            // The bridge cases before this one left the fake connection's bridge on: status lists it live.
            var statusOk = exit == 0 && output.Contains(@"XrmRun\bridges") && System.Text.RegularExpressions.Regex.IsMatch(output, @"dev\s+\\\\\.\\pipe\\xrmrun-dev .* live");
            cases.Add(new Dictionary<string, object>
            {
                { "label", "agent CLI in Settings" }, { "runFolder", new Dictionary<string, object> { { "ok", true } } },
                { "logText", "CLI shown: " + cli + "\nAbstractions shown: " + abstractions + "\nnot found line: [" + missing + "]\ncopied: " + copied.Count + " texts, then [" + copiedLine + "]"
                    + "\ncli files " + cliFiles.Length + ", download mark left on " + marked.Count + (marked.Count > 0 ? ": " + string.Join(", ", marked) : "")
                    + "\nstatus from " + Path.GetTempPath() + ": " + status + "\nexit " + exit + ": " + output.Replace("\r", "").Replace("\n", " | ") },
                { "ok", pathsOk && copiesOk && statusOk && marked.Count == 0
                    && System.Text.RegularExpressions.Regex.Matches(status, @"-ExecutionPolicy\s+(\w+)").Cast<System.Text.RegularExpressions.Match>().Select(m => m.Groups[1].Value).SequenceEqual(new[] { AgentSetup.ExecutionPolicy }) }
            });
        }

        // Runs a program with its output read, in the folder given; the exit code and the output (-1 when it ran past 60 s).
        static (int Exit, string Output) RunOutside(string program, string arguments, string folder)
        {
            var start = new ProcessStartInfo(program, arguments) { WorkingDirectory = folder, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            start.EnvironmentVariables.Remove("PSExecutionPolicyPreference"); // the command's own policy only
            using (var process = Process.Start(start))
            {
                var output = process.StandardOutput.ReadToEndAsync();
                var errors = process.StandardError.ReadToEndAsync();
                if (!process.WaitForExit(60000))
                {
                    try { process.Kill(); } catch (InvalidOperationException) { } // it ended meanwhile
                    return (-1, "still running after 60 s");
                }
                return (process.ExitCode, output.Result + errors.Result);
            }
        }

        // Spec 6.2, 8.2, 8.5, 10.8, in the run scenario: a bridge run reads its file from disk and runs in the tab as mode Bridge:
        // while it runs the tab is locked, the lock bar names the file and the side pane shows Steps; XrmRun's log lines carry the
        // [bridge] prefix, the client gets them without it as they come, then the run.json (mode Bridge) last. The editor's buffer
        // is left as it was, and the tab unlocks at the end.
        // bridgerun: the bridge run neither prefixes its lines nor shows the Steps tab, so the case FAILS.
        static async Task BridgeRunCase(XrmRunControl control, List<Dictionary<string, object>> cases)
        {
            var check = new Dictionary<string, object> { { "label", "bridge run" }, { "runFolder", new Dictionary<string, object> { { "ok", true } } } };
            var path = Path.Combine(control.RepoRoot, "scripts", "BridgeRun.cs");
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, "using XrmRun;\npublic class BridgeRun : IScript\n{\n" + TargetDev
                + "    [Step(1, \"Wait a moment\")] public void Wait(Ctx ctx) { ctx.Log(\"bridge step one\"); for (var i = 0; i < 30; i++) { ctx.CheckCancel(); System.Threading.Thread.Sleep(50); } }\n"
                + "    [Step(2, \"Say bye\")] public void Bye(Ctx ctx) { ctx.Log(\"bridge step two\"); }\n}");
            control.SelectSideTab("Params");
            // The file isn't open: the run opens a tab on it and shows it (the tab shown has no run); the tab shown before keeps its buffer.
            var before = control.Active;
            var buffer = control.Pane.Editor.Text;
            var lines = Task.Run(() => AskBridgeForLines(new BridgeRequest(BridgeCommand.Run, path, null, true).ToLine(), 30000));
            var running = await WaitFor(() => control.Running && control.LogText.Contains("bridge step one"), 20000);
            var during = "running " + running + ", " + LockState(control) + ", side tab " + control.SideTabShown + ", lock bar [" + control.LockBarText + "]";
            var lockedOk = running && control.LockBarShown && control.Pane.Editor.IsReadOnly && control.SideTabShown == "Steps" && control.LockBarText.StartsWith("Bridge run of BridgeRun.cs in progress.", StringComparison.Ordinal);
            var received = await lines;
            var unlocked = await WaitFor(() => !control.Running, 10000);
            await WaitForLog(control, "bridge step two", 5000);
            var paneLines = control.LogText.Split('\n').Where(l => l.Length > 0).ToList();
            var result = ResultOf(received?.LastOrDefault());
            var logs = received?.Select(l => BridgeResponse.Parse(l)).Where(r => r?.Type == "log").Select(r => r.Line).ToList() ?? new List<string>();
            var steps = (result?["steps"] as System.Collections.IList)?.Cast<Dictionary<string, object>>().Select(s => s["n"] + " " + s["status"]).ToList();
            check["during"] = during;
            check["clientLogs"] = string.Join(" | ", logs);
            check["paneLog"] = string.Join(" | ", paneLines);
            check["status"] = "result [" + result?["status"] + ", mode " + result?["mode"] + ", steps " + (steps == null ? "none" : string.Join(", ", steps)) + "], unlocked " + unlocked;
            check["ok"] = lockedOk && unlocked && (string)result?["status"] == "Success" && (string)result?["mode"] == "Bridge" && steps != null && string.Join(", ", steps) == "1 Success, 2 Success"
                && logs.Contains("bridge step one") && logs.Contains("bridge step two") && logs.All(l => !l.StartsWith(BridgeResponse.LogPrefix, StringComparison.Ordinal))
                && paneLines.Count > 0 && paneLines.All(l => l.StartsWith(BridgeResponse.LogPrefix, StringComparison.Ordinal)) && paneLines.Contains(BridgeResponse.LogPrefix + "bridge step one")
                && control.Active != before && ScriptTabs.SamePath(control.Pane.FilePath, path) && before.Pane.Editor.Text == buffer && !before.LogText.Contains("bridge step one");
            check["tab"] = control.Active.Title + " (shown before: " + before.Title + ")";
            check["statusText"] = control.StatusText;
            cases.Add(check);
            // The cases after this one work in the tab shown before.
            control.ShowTab(before);
        }

        // Spec 10.1, in the run scenario: the toolbar's bridge state. Listening (hollow dot, "Bridge on · <pipe>") while no bridge run
        // is in progress, a manual run included; a bridge run in a tab not shown (the tab shown has a manual run of its own) lights the
        // dot in the tag colour and names the file as a link, whose click shows that tab; two give "2 agent runs" and a menu listing
        // both, whose item shows that tab; once they end it is Listening again with the same cached dot, and a bridge validate leaves
        // it as it is. The state takes a new text only when what it shows changes.
        // bridgedot: only a bridge run in the tab shown counts, so the runs behind stay unseen and the case FAILS.
        static async Task BridgeStateCase(XrmRunControl control, List<Dictionary<string, object>> cases)
        {
            var check = new Dictionary<string, object> { { "label", "bridge state" }, { "ok", false }, { "runFolder", new Dictionary<string, object> { { "ok", true } } } };
            cases.Add(check);
            var folder = Path.Combine(control.RepoRoot, "scripts");
            Directory.CreateDirectory(folder);
            string Write(string name, int ticks)
            {
                var path = Path.Combine(folder, name + ".cs");
                File.WriteAllText(path, "using XrmRun;\npublic class " + name + " : IScript\n{\n" + TargetDev + "    public void Run(Ctx ctx)\n    {\n        ctx.Log(\"" + name + " started\");\n"
                    + "        for (var i = 0; i < " + ticks + "; i++) { ctx.CheckCancel(); System.Threading.Thread.Sleep(50); }\n    }\n}");
                return path;
            }
            // DotOne ends well before DotTwo, so the states come in one order.
            string holdPath = Write("DotHold", 400), onePath = Write("DotOne", 60), twoPath = Write("DotTwo", 120);
            ScriptTab TabOf(string path) => control.Tabs.FirstOrDefault(t => ScriptTabs.SamePath(t.Pane.FilePath, path));
            string State() => control.BridgeIndicatorShown + " [" + control.BridgeStateText + "]";
            var before = control.Active;
            var listeningText = "Bridge on · " + FakePipe;
            Task<List<string>> oneLines = null, twoLines = null;
            Task holdRun = null;
            try
            {
                var listening = await WaitFor(() => control.BridgeIndicatorShown == BridgeIndicator.Listening && control.BridgeStateText == listeningText, 5000);
                var listeningImage = control.BridgeStateButton.Image;
                control.OpenFile(holdPath);
                var hold = control.Active;
                holdRun = hold.RunAsync();
                await WaitFor(() => hold.LogText.Contains("DotHold started"), LogWaitMs);
                var manualListening = control.BridgeIndicatorShown == BridgeIndicator.Listening && control.BridgeStateText == listeningText;
                check["listening"] = State() + ", during a manual run " + manualListening;
                var statesFrom = control.BridgeStatesShown.Count;

                // One bridge run, in a tab behind the tab shown.
                oneLines = Task.Run(() => AskBridgeForLines(new BridgeRequest(BridgeCommand.Run, onePath, null, true).ToLine(), 30000));
                var oneRunning = await WaitFor(() => TabOf(onePath)?.Running == true, 20000);
                var one = TabOf(onePath);
                await WaitFor(() => control.BridgeIndicatorShown == BridgeIndicator.AgentRunning, 2000);
                var oneOk = oneRunning && control.Active == hold && control.BridgeIndicatorShown == BridgeIndicator.AgentRunning && control.BridgeStateText == "Agent running · DotOne.cs"
                    && control.BridgeDotColor == TagColors.Of(EnvironmentTag.Dev) && control.BridgeStateButton.Font.Underline;
                var oneState = State();
                control.BridgeStateButton.PerformClick();
                var linkShows = one != null && control.Active == one;
                check["one"] = oneState + ", shown before the click " + hold.Title + ", ok " + oneOk + ", the click shows " + control.Active.Title;

                // A second one, while the tab shown still has its manual run.
                control.ShowTab(hold);
                twoLines = Task.Run(() => AskBridgeForLines(new BridgeRequest(BridgeCommand.Run, twoPath, null, true).ToLine(), 30000));
                var twoRunning = await WaitFor(() => TabOf(twoPath)?.Running == true, 20000);
                var two = TabOf(twoPath);
                var counted = await WaitFor(() => control.BridgeStateText == "2 agent runs", 2000) && one?.Running == true && control.Active == hold;
                var twoState = State();
                control.BridgeStateButton.PerformClick();
                var items = control.BridgeRunsMenu.Items.Cast<ToolStripItem>().ToList();
                var listed = string.Join(", ", items.Select(i => i.Text));
                items.LastOrDefault()?.PerformClick();
                control.BridgeRunsMenu.Close();
                var menuShows = two != null && control.Active == two;
                check["two"] = twoState + ", running " + twoRunning + ", counted " + counted + ", menu [" + listed + "], the item shows " + control.Active.Title;
                hold.CancelRun();

                // All ended: Listening again, the same dot image; a bridge validate changes nothing.
                await Task.WhenAll(oneLines, twoLines, holdRun);
                var back = await WaitFor(() => control.BridgeIndicatorShown == BridgeIndicator.Listening && control.BridgeStateText == listeningText, 5000)
                    && ReferenceEquals(control.BridgeStateButton.Image, listeningImage) && !control.BridgeStateButton.Font.Underline;
                var states = control.BridgeStatesShown.Skip(statesFrom).ToList();
                var expected = new[] { "Agent running · DotOne.cs", "2 agent runs", "Agent running · DotTwo.cs", listeningText };
                var beforeValidate = control.BridgeStatesShown.Count;
                var validate = await Task.Run(() => AskBridgeForLastLine(new BridgeRequest(BridgeCommand.Validate, onePath, null, false).ToLine()));
                var validated = (string)ResultOf(validate)?["status"] == "Valid" && one != null && await WaitFor(() => one.LogText.Contains(BridgeResponse.LogPrefix + "Validate · " + onePath), 5000);
                var validateLeaves = validated && control.BridgeStatesShown.Count == beforeValidate && control.BridgeIndicatorShown == BridgeIndicator.Listening;
                check["after"] = State() + ", back " + back + ", states [" + string.Join(" | ", states) + "], validate " + ResultOf(validate)?["status"] + " left it " + validateLeaves;
                check["ok"] = listening && manualListening && oneOk && linkShows && twoRunning && counted && listed == "DotOne.cs, DotTwo.cs" && menuShows && back
                    && states.SequenceEqual(expected) && validateLeaves;
                foreach (var tab in new[] { one, two, hold }) if (tab != null) control.CloseTab(tab);
            }
            catch (Exception failed) { check["exception"] = failed.ToString(); }
            finally
            {
                // A failed case leaves no run behind for the next ones.
                foreach (var tab in control.Tabs.Where(t => t.Running)) tab.CancelRun();
                await Task.WhenAny(Task.WhenAll(new Task[] { oneLines, twoLines, holdRun }.Where(t => t != null)), Task.Delay(15000));
                if (!before.IsDisposed) control.ShowTab(before);
            }
            check["statusText"] = control.StatusText;
        }

        // Spec 8.1, 10.1, in the run scenario: an agent run outlives its bridge's switch, and one stopped midway stays on the toolbar.
        // Switched off during a bridge run in a tab not shown: the tag-colour dot, "Agent running · OffRun.cs · bridge off" and its
        // tooltip, the run going on to Success; then "Bridge off" once it ends. A bridge run cancelled in a tab not shown: the amber
        // warning "Agent run stopped · StopOne.cs", whose click shows that tab and clears it (Listening again). Two cancelled: the
        // newer named, the click lists both, newest first. A warning left goes as soon as the next agent run starts.
        // agentend: the state says Bridge off at once and never warns of a stopped run, so the case FAILS.
        static async Task AgentRunEndCase(XrmRunControl control, List<Dictionary<string, object>> cases)
        {
            var check = new Dictionary<string, object> { { "label", "agent run end" }, { "ok", false }, { "runFolder", new Dictionary<string, object> { { "ok", true } } } };
            cases.Add(check);
            var folder = Path.Combine(control.RepoRoot, "scripts");
            Directory.CreateDirectory(folder);
            string Write(string name, int ticks)
            {
                var path = Path.Combine(folder, name + ".cs");
                File.WriteAllText(path, "using XrmRun;\npublic class " + name + " : IScript\n{\n" + TargetDev + "    public void Run(Ctx ctx)\n    {\n        ctx.Log(\"" + name + " started\");\n"
                    + "        for (var i = 0; i < " + ticks + "; i++) { ctx.CheckCancel(); System.Threading.Thread.Sleep(50); }\n    }\n}");
                return path;
            }
            string offPath = Write("OffRun", 60), onePath = Write("StopOne", 400), twoPath = Write("StopTwo", 400), nextPath = Write("NextRun", 10);
            ScriptTab TabOf(string path) => control.Tabs.FirstOrDefault(t => ScriptTabs.SamePath(t.Pane.FilePath, path));
            string State() => control.BridgeIndicatorShown + " [" + control.BridgeStateText + "]";
            var before = control.Active;
            var listeningText = "Bridge on · " + FakePipe;
            var pending = new List<Task<List<string>>>();
            // A bridge run of the file, once its tab runs it, left behind the tab shown before.
            async Task<ScriptTab> StartBehind(string path)
            {
                pending.Add(Task.Run(() => AskBridgeForLines(new BridgeRequest(BridgeCommand.Run, path, null, true).ToLine(), 60000)));
                await WaitFor(() => TabOf(path)?.Running == true, 20000);
                control.ShowTab(before);
                return TabOf(path);
            }
            async Task<bool> Stop(ScriptTab tab)
            {
                if (tab == null) return false;
                tab.CancelRun();
                return await WaitFor(() => !tab.Running, 10000) && tab.LastResult?.Status == RunStatus.Cancelled;
            }
            try
            {
                // Switched off during a bridge run in a tab not shown.
                var offTab = await StartBehind(offPath);
                var offRunning = await WaitFor(() => control.BridgeStateText == "Agent running · OffRun.cs", 5000);
                await TurnBridgeOff(control);
                var offText = control.BridgeStateText;
                var offOk = offRunning && offTab?.Running == true && control.BridgeIndicatorShown == BridgeIndicator.AgentRunning && offText == "Agent running · OffRun.cs · bridge off"
                    && control.BridgeDotColor == TagColors.Of(EnvironmentTag.Dev) && control.BridgeStateButton.Font.Underline
                    && control.BridgeStateTip == "Bridge turned off. This run goes on to its end; no new agent request is accepted.";
                var offState = State();
                var offLines = await pending[0];
                var offEnded = (string)ResultOf(offLines?.LastOrDefault())?["status"] == "Success"
                    && await WaitFor(() => control.BridgeIndicatorShown == BridgeIndicator.Off && control.BridgeStateText == "Bridge off", 5000);
                check["off"] = offState + ", ok " + offOk + ", then " + State() + ", run ended Success and Bridge off " + offEnded;
                await TurnBridgeOn(control);
                var onAgain = control.BridgeStateText == listeningText;

                // One cancelled in a tab not shown: the warning, cleared by its click.
                var one = await StartBehind(onePath);
                var oneStopped = await Stop(one) && await WaitFor(() => control.BridgeIndicatorShown == BridgeIndicator.AgentRunStopped, 5000);
                var warnText = control.BridgeStateText;
                var warnImage = control.BridgeStateButton.Image;
                var warnOk = oneStopped && warnText == "Agent run stopped · StopOne.cs" && control.Active == before && control.BridgeStateButton.Font.Underline
                    && control.BridgeStateTip.StartsWith("This agent run stopped before its end.", StringComparison.Ordinal);
                var warnState = State();
                control.BridgeStateButton.PerformClick();
                var clickClears = control.Active == one && control.BridgeIndicatorShown == BridgeIndicator.Listening && control.BridgeStateText == listeningText;
                check["stopped"] = warnState + ", ok " + warnOk + ", the click shows " + control.Active.Title + " and leaves " + State();
                control.ShowTab(before);

                // Two cancelled: the newer named; the click lists both, newest first, and clears the warning.
                one = await StartBehind(onePath);
                var two = await StartBehind(twoPath);
                var bothStopped = await Stop(one) && await Stop(two) && await WaitFor(() => control.BridgeStateText == "Agent run stopped · StopTwo.cs", 5000);
                var sameImage = ReferenceEquals(control.BridgeStateButton.Image, warnImage);
                var severalTip = control.BridgeStateTip;
                control.BridgeStateButton.PerformClick();
                var listed = string.Join(", ", control.BridgeRunsMenu.Items.Cast<ToolStripItem>().Select(i => i.Text));
                control.BridgeRunsMenu.Close();
                var severalOk = bothStopped && sameImage && severalTip.StartsWith("2 agent runs stopped before their end.", StringComparison.Ordinal) && listed == "StopTwo.cs, StopOne.cs"
                    && control.BridgeStateText == listeningText;
                check["several"] = "both stopped " + bothStopped + ", same image " + sameImage + ", tip [" + severalTip + "], menu [" + listed + "], then " + State();

                // A warning left goes once the next agent run starts.
                one = await StartBehind(onePath);
                var leftWarning = await Stop(one) && await WaitFor(() => control.BridgeIndicatorShown == BridgeIndicator.AgentRunStopped, 5000);
                var next = await StartBehind(nextPath);
                var nextClears = await WaitFor(() => control.BridgeStateText == "Agent running · NextRun.cs", 5000) || control.BridgeStatesShown.Contains("Agent running · NextRun.cs");
                await Task.WhenAll(pending);
                var nextEnds = await WaitFor(() => control.BridgeStateText == listeningText, 5000);
                check["next"] = "warning left " + leftWarning + ", next run clears it " + nextClears + ", then " + State();
                check["ok"] = offOk && offEnded && onAgain && warnOk && clickClears && severalOk && leftWarning && nextClears && nextEnds;
                foreach (var tab in new[] { offTab, one, two, next }.Distinct()) if (tab != null && !tab.IsDisposed) control.CloseTab(tab);
            }
            catch (Exception failed) { check["exception"] = failed.ToString(); }
            finally
            {
                // A failed case leaves no run behind, the bridge on and no warning for the next ones.
                foreach (var tab in control.Tabs.Where(t => t.Running)) tab.CancelRun();
                await Task.WhenAny(Task.WhenAll(pending), Task.Delay(15000));
                if (!before.IsDisposed) control.ShowTab(before);
                if (!control.BridgeStateText.StartsWith("Bridge on", StringComparison.Ordinal))
                {
                    if (control.BridgeIndicatorShown == BridgeIndicator.AgentRunStopped) { control.BridgeStateButton.PerformClick(); control.BridgeRunsMenu.Close(); control.ShowTab(before); }
                    if (!control.BridgeStateText.StartsWith("Bridge on", StringComparison.Ordinal)) await TurnBridgeOn(control);
                }
            }
            check["statusText"] = control.StatusText;
        }

        // Every line a fake connection's bridge (dev unless named) sends for one request, off the UI thread; null when it could not be
        // reached or did not close the connection in time.
        static List<string> AskBridgeForLines(string line, int timeoutMs, string alias = "dev")
        {
            try
            {
                using (var pipe = new System.IO.Pipes.NamedPipeClientStream(".", BridgeAlias.PipeName(alias), System.IO.Pipes.PipeDirection.InOut))
                {
                    pipe.Connect(2000);
                    var writer = new StreamWriter(pipe, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
                    writer.WriteLine(line);
                    var reader = new StreamReader(pipe, new UTF8Encoding(false));
                    var lines = new List<string>();
                    var all = Task.Run(() => { string read; while ((read = reader.ReadLine()) != null) lines.Add(read); });
                    return all.Wait(timeoutMs) ? lines : null;
                }
            }
            catch (Exception failed) when (failed is TimeoutException || failed is IOException) { return null; }
        }

        // The result object of a bridge result line; null when the line is none.
        static Dictionary<string, object> ResultOf(string line)
        {
            if (line == null) return null;
            try { return (new JavaScriptSerializer().DeserializeObject(line) as Dictionary<string, object>)?["result"] as Dictionary<string, object>; }
            catch (ArgumentException) { return null; }
        }

        // The Policy tab's bridge switch off, as the user turns it, then the wait for the pipe and the discovery file to go (the stop
        // runs off the UI thread). bridgeswitch: turns it off in the policy behind the tab's back, so nothing stops.
        static async Task TurnBridgeOff(XrmRunControl control)
        {
            if (BreakMode == "bridgeswitch") control.CurrentPolicy().BridgeOn = false;
            else control.PolicyTab.BridgeOnBox.Checked = false;
            await WaitFor(() => ReadDiscovery() == null, 5000);
        }

        static async Task TurnBridgeOn(XrmRunControl control)
        {
            control.PolicyTab.BridgeOnBox.Checked = true;
            await WaitFor(() => control.BridgeStateText.StartsWith("Bridge on", StringComparison.Ordinal), 5000);
        }

        const string FakePipe = @"\\.\pipe\xrmrun-dev";
        static string DiscoveryFile => Path.Combine(BridgeServer.DefaultDiscoveryFolder, BridgeDiscovery.FileName("dev"));

        static BridgeDiscovery ReadDiscovery()
        {
            try { return File.Exists(DiscoveryFile) ? BridgeDiscovery.Parse(File.ReadAllText(DiscoveryFile)) : null; }
            catch (IOException) { return null; }
        }

        // One request to the fake connection's bridge, off the UI thread: the last line it sent, null when it could not be reached.
        static BridgeResponse AskBridge(string line) => BridgeResponse.Parse(AskBridgeForLastLine(line));

        static string AskBridgeForLastLine(string line)
        {
            try
            {
                using (var pipe = new System.IO.Pipes.NamedPipeClientStream(".", BridgeAlias.PipeName("dev"), System.IO.Pipes.PipeDirection.InOut))
                {
                    pipe.Connect(2000);
                    var writer = new StreamWriter(pipe, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
                    writer.WriteLine(line);
                    var reader = new StreamReader(pipe, new UTF8Encoding(false));
                    string last = null, read;
                    var all = Task.Run(() => { while ((read = reader.ReadLine()) != null) last = read; });
                    return all.Wait(5000) ? last : null;
                }
            }
            catch (Exception failed) when (failed is TimeoutException || failed is IOException) { return null; }
        }

        // True when a client can open the fake connection's pipe (it sends nothing, so the bridge only drops it).
        static bool BridgeAnswers()
        {
            try
            {
                using (var pipe = new System.IO.Pipes.NamedPipeClientStream(".", BridgeAlias.PipeName("dev"), System.IO.Pipes.PipeDirection.InOut)) pipe.Connect(300);
                return true;
            }
            catch (Exception failed) when (failed is TimeoutException || failed is IOException) { return false; }
        }

        // Scenario "bridge" (scripts/dev/run-bridge-check.ps1, spec 8.1 to 8.3): the fake connection's bridge serves while the check
        // drives xrmrun.ps1 and raw clients against it. They talk through files in .xtb\selftest: the tool writes bridge.ready.json,
        // answers bridge.off and bridge.on (the Policy tab's switch) with bridge.off.json and bridge.on.json, bridge.cancel (a click
        // on Cancel once a run is in progress) with bridge.cancel.json, bridge.state (the tab once idle) with bridge.state.json,
        // bridge.holdpublish (another run takes the environment's publish lock, HoldPublishLock) with bridge.holdpublish.json and
        // bridge.publishdone (those runs ended) with bridge.publishdone.json, and on bridge.done asks an approval question and closes
        // itself as the user would (CloseTool) before it shows, then checks the question was refused at once and the discovery file
        // went with the tool. The repo folder is
        // .xtb\bridge-check, its scripts folder samples (where the check copies the shipped samples, whose @include paths are
        // relative to it; the check's other scripts sit outside it and include nothing). A script named *-slow* streams 6 log lines over 3 s and ends Success, *-long* 12 over 6 s, *-endless* 240
        // over 2 minutes, all without running; any other request gets the tool's own answer (a real validate or run on the fake).
        // bridgeswitch: turns the switch off outside the Policy tab (the pipe stays up, the check FAILS).
        static async Task<Dictionary<string, object>> BridgeScenario(XrmRunControl control)
        {
            var dir = Path.Combine(AppRoot(), "selftest");
            Directory.CreateDirectory(dir);
            control.Settings.ScriptsRoot = "samples";
            control.RepoRoot = Path.Combine(AppRoot(), "bridge-check");
            Directory.CreateDirectory(control.RepoRoot);
            // Spec 7.3: Custom API = Approval for bridge runs, so the check's approve-*.cs scripts ask, answered by their file name.
            // approval: leaves Custom API allowed, so nothing is asked and the approval checks FAIL.
            if (BreakMode != "approval")
            {
                var policy = control.CurrentPolicy();
                policy.Set(Category.CustomAPI, RunMode.Bridge, GridValue.Approval);
                control.FakePolicy = policy;
            }
            control.AnswerApprovalDialog = dialog => AnswerApproval(dialog, dir);
            control.SelectSideTab("Policy");
            // guard: Unrestricted code on, so the check's guarded validate is Valid and FAILS.
            if (BreakMode == "guard") SetUnrestrictedCode(control, true);
            var info = new Dictionary<string, object> { { "cameUp", await WaitFor(() => control.BridgeStateText.StartsWith("Bridge on", StringComparison.Ordinal), 10000) } };
            WriteJson(Path.Combine(dir, "bridge.ready.json"), BridgeState(control));
            var limit = Stopwatch.StartNew();
            while (limit.Elapsed < TimeSpan.FromMinutes(10))
            {
                await Task.Delay(100);
                if (Take(dir, "bridge.off"))
                {
                    await TurnBridgeOff(control);
                    // The state as the switch goes off: a bridge run still in progress shows "· bridge off", an agent run stopped
                    // earlier (the check cancels and kills some) its warning. Then, once no run is in progress and the user clicked
                    // that warning away, what it settles on.
                    var off = BridgeState(control);
                    await WaitFor(() => !control.Tabs.Any(t => t.Running), 15000);
                    if (control.BridgeIndicatorShown == BridgeIndicator.AgentRunStopped)
                    {
                        control.BridgeStateButton.PerformClick();
                        control.BridgeRunsMenu.Close();
                    }
                    off["settled"] = control.BridgeStateText;
                    WriteJson(Path.Combine(dir, "bridge.off.json"), off);
                }
                else if (Take(dir, "bridge.on"))
                {
                    await TurnBridgeOn(control);
                    WriteJson(Path.Combine(dir, "bridge.on.json"), BridgeState(control));
                }
                else if (Take(dir, "bridge.cancel"))
                {
                    // The user's Cancel click on the bridge run in progress.
                    var running = await WaitFor(() => control.Running && control.CancelButton.Enabled, 10000);
                    if (running) control.CancelButton.PerformClick();
                    WriteJson(Path.Combine(dir, "bridge.cancel.json"), new Dictionary<string, object> { { "clicked", running }, { "cancel", control.CancelButton.Text } });
                }
                else if (Take(dir, "bridge.state"))
                {
                    // Once no run is in progress any more (bounded), the tab as the user sees it.
                    var idle = await WaitFor(() => !control.Running, 10000);
                    var tab = BridgeState(control);
                    tab["idle"] = idle;
                    tab["running"] = control.Running;
                    tab["lockBar"] = control.LockBarShown;
                    tab["editorReadOnly"] = control.Pane.Editor.IsReadOnly;
                    tab["sideTab"] = control.SideTabShown;
                    tab["statusText"] = control.StatusText;
                    tab["log"] = control.LogText;
                    WriteJson(Path.Combine(dir, "bridge.state.json"), tab);
                }
                else if (Take(dir, "bridge.holdpublish"))
                {
                    var held = await HoldPublishLock(control);
                    WriteJson(Path.Combine(dir, "bridge.holdpublish.json"), new Dictionary<string, object> { { "held", held } });
                }
                else if (Take(dir, "bridge.publishdone"))
                {
                    var done = await WaitFor(() => _publishHolders == 0, 20000);
                    WriteJson(Path.Combine(dir, "bridge.publishdone.json"), new Dictionary<string, object> { { "done", done }, { "solutionBridge", control.CurrentPolicy().Get(Category.Solution, RunMode.Bridge).ToString() } });
                }
                else if (Take(dir, "bridge.uat"))
                {
                    // Spec 8.1, 10.2: uat-hello.cs opens in a tab, which moves to the added Contoso UAT; its bridge switch on gives a
                    // second pipe beside dev's.
                    control.OpenFile(Path.Combine(control.RepoRoot, "uat-hello.cs"));
                    var tab = control.Active;
                    tab.PickConnection(ScriptTab.AddConnectionItem);
                    tab.PolicyTab.BridgeOnBox.Checked = true;
                    var up = await WaitFor(() => PipeUp("uat") && PipeUp("dev"), 5000);
                    WriteJson(Path.Combine(dir, "bridge.uat.json"), new Dictionary<string, object>
                    {
                        { "up", up }, { "connection", tab.ConnectionBarText }, { "state", control.BridgeStateText }, { "pid", Process.GetCurrentProcess().Id }
                    });
                }
                else if (Take(dir, "bridge.uatclose"))
                {
                    // The last tab on Contoso UAT closes: its pipe goes, dev's stays.
                    var tab = control.Tabs.FirstOrDefault(t => t.Connection.Alias == "uat");
                    var closed = tab != null && control.CloseTab(tab);
                    var gone = await WaitFor(() => !PipeUp("uat"), 5000);
                    WriteJson(Path.Combine(dir, "bridge.uatclose.json"), new Dictionary<string, object> { { "closed", closed }, { "uatGone", gone }, { "devUp", PipeUp("dev") } });
                }
                else if (Take(dir, "bridge.done")) break;
            }
            // Spec 7.3: a question queued for the UI thread (not shown yet) when the tool closes is refused at once. This code runs on
            // the UI thread, so the question can't show before CloseTool.
            var queued = control.AskApproval(new ApprovalRequest("Contoso Dev", "dev", "closing-wait", Path.Combine(control.RepoRoot, "closing-wait.cs"),
                "contoso_RecalculateScore", Category.CustomAPI, false, TimeSpan.FromMinutes(10)), CancellationToken.None);
            var closing = Stopwatch.StartNew();
            control.CloseTool();
            info["discoveryGoneAfterClose"] = await WaitFor(() => !File.Exists(DiscoveryFile), 10000);
            info["toolDisposed"] = control.IsDisposed;
            var refused = await WaitFor(() => queued.IsCompleted, 3000);
            info["queuedApprovalRefused"] = refused && !queued.Result;
            info["queuedApprovalAnsweredMs"] = refused ? closing.ElapsedMilliseconds : -1;
            return info;
        }

        // The bridge check's publish lock (spec 6.4): another run on the fake connection's environment, as another tab's would be,
        // holds the lock with a PublishAllXml that takes 6 s, so the check's publish-*.cs bridge runs come to wait behind it. Bridge
        // runs may send Solution requests while a holder runs (the Dev Bridge column denies them otherwise); the cell goes back once
        // the last one ended (bridge.publishdone waits for that). True once the holder's PublishAllXml is on its way.
        static async Task<bool> HoldPublishLock(XrmRunControl control)
        {
            if (_publishHolders++ == 0)
            {
                var policy = control.CurrentPolicy();
                _solutionCellBefore = policy.Get(Category.Solution, RunMode.Bridge);
                policy.Set(Category.Solution, RunMode.Bridge, GridValue.Allow);
                control.FakePolicy = policy;
            }
            var slow = new SlowPublishService(new InMemoryOrganizationService(), TimeSpan.FromSeconds(6));
            var request = new RunRequest(HolderScript, control.RepoRoot)
            {
                Alias = "dev", ConnectionName = "Contoso Dev", Service = slow, ScriptPath = Path.Combine(control.RepoRoot, "other-tab-deploy.cs"),
                Policy = LayerAPolicy.Defaults(EnvironmentTag.Dev).ConfirmedAs(EnvironmentTag.Dev), EnvironmentKey = control.PublishEnvironment
            };
            var holder = Task.Run(() => ScriptHost.Run(request));
            var held = await WaitFor(() => slow.Arrived || holder.IsCompleted, 10000) && slow.Arrived;
            _ = holder.ContinueWith(_ =>
            {
                try
                {
                    control.BeginInvoke((Action)(() =>
                    {
                        if (--_publishHolders > 0) return;
                        var after = control.CurrentPolicy();
                        after.Set(Category.Solution, RunMode.Bridge, _solutionCellBefore);
                        control.FakePolicy = after;
                    }));
                }
                catch (InvalidOperationException) { } // the tool closed meanwhile
            }, TaskScheduler.Default);
            return held;
        }

        // The bridge check's publish lock holders still running, and the Solution cell they found (UI thread only).
        static int _publishHolders;
        static GridValue _solutionCellBefore;

        const string HolderScript = "using Microsoft.Xrm.Sdk;\nusing XrmRun;\npublic class Deploy : IScript\n{\n    const string TargetEnv = \"dev\"; // @host\n"
            + "    const bool DryRun = false; // @host\n    public void Run(Ctx ctx) { ctx.Service.Execute(new OrganizationRequest(\"PublishAllXml\")); }\n}";

        // The fake, whose PublishAllXml takes the time given.
        sealed class SlowPublishService : Microsoft.Xrm.Sdk.IOrganizationService
        {
            readonly Microsoft.Xrm.Sdk.IOrganizationService _inner;
            readonly TimeSpan _publishTime;
            volatile bool _arrived;

            public SlowPublishService(Microsoft.Xrm.Sdk.IOrganizationService inner, TimeSpan publishTime)
            {
                _inner = inner;
                _publishTime = publishTime;
            }

            /// <summary>True once a PublishAllXml reached it.</summary>
            public bool Arrived => _arrived;

            public Microsoft.Xrm.Sdk.OrganizationResponse Execute(Microsoft.Xrm.Sdk.OrganizationRequest request)
            {
                if (request.RequestName == "PublishAllXml")
                {
                    _arrived = true;
                    Thread.Sleep(_publishTime);
                }
                return _inner.Execute(request);
            }

            public Guid Create(Microsoft.Xrm.Sdk.Entity entity) => _inner.Create(entity);
            public Microsoft.Xrm.Sdk.Entity Retrieve(string entityName, Guid id, Microsoft.Xrm.Sdk.Query.ColumnSet columnSet) => _inner.Retrieve(entityName, id, columnSet);
            public void Update(Microsoft.Xrm.Sdk.Entity entity) => _inner.Update(entity);
            public void Delete(string entityName, Guid id) => _inner.Delete(entityName, id);
            public void Associate(string entityName, Guid entityId, Microsoft.Xrm.Sdk.Relationship relationship, Microsoft.Xrm.Sdk.EntityReferenceCollection relatedEntities) =>
                _inner.Associate(entityName, entityId, relationship, relatedEntities);
            public void Disassociate(string entityName, Guid entityId, Microsoft.Xrm.Sdk.Relationship relationship, Microsoft.Xrm.Sdk.EntityReferenceCollection relatedEntities) =>
                _inner.Disassociate(entityName, entityId, relationship, relatedEntities);
            public Microsoft.Xrm.Sdk.EntityCollection RetrieveMultiple(Microsoft.Xrm.Sdk.Query.QueryBase query) => _inner.RetrieveMultiple(query);
        }

        // Scenario "bridge-second": a second XrmToolBox started while the first serves dev; its own bridge must report the conflict.
        static async Task<Dictionary<string, object>> SecondBridgeScenario(XrmRunControl control)
        {
            await Task.Delay(500);
            return BridgeState(control);
        }

        static Dictionary<string, object> BridgeState(XrmRunControl control) => new Dictionary<string, object>
        {
            { "on", control.BridgeStateText.StartsWith("Bridge on", StringComparison.Ordinal) }, { "state", control.BridgeStateText }, { "pid", Process.GetCurrentProcess().Id },
            { "pipe", FakePipe }, { "discoveryExists", File.Exists(DiscoveryFile) }, { "discoveryPid", ReadDiscovery()?.Pid }
        };

        // The bridge check's approval dialog, as the user would answer it: a script named *refuse* is refused, *wait* left unanswered
        // until the run withdraws it (its timeout), any other approved. What it showed goes to bridge.approval.json.
        static async Task AnswerApproval(ApprovalDialog dialog, string dir)
        {
            var shown = new Dictionary<string, object> { { "title", dialog.Text }, { "text", dialog.ShownText }, { "script", dialog.Question.ScriptFile } };
            var name = dialog.Question.ScriptFile.ToLowerInvariant();
            if (name.Contains("wait")) await dialog.Done;
            else if (name.Contains("refuse")) dialog.Refuse();
            else dialog.Approve();
            shown["approved"] = dialog.Approved;
            shown["withdrawn"] = dialog.Withdrawn;
            WriteJson(Path.Combine(dir, "bridge.approval.json"), shown);
        }

        // True once, for a command file the check wrote: it is deleted.
        static bool Take(string dir, string name)
        {
            var file = Path.Combine(dir, name);
            if (!File.Exists(file)) return false;
            File.Delete(file);
            return true;
        }

        static void WriteJson(string path, object value)
        {
            var temporary = path + ".tmp";
            File.WriteAllText(temporary, new JavaScriptSerializer().Serialize(value));
            if (File.Exists(path)) File.Delete(path);
            File.Move(temporary, path);
        }

        static string LockState(XrmRunControl control) =>
            "lock bar " + control.LockBarShown + ", editor read-only " + control.Pane.Editor.IsReadOnly + ", policy enabled " + control.PolicyTab.Enabled + ", APIs enabled " + control.ApisTab.Enabled
            + ", Open " + control.ToolbarButton("Open").Enabled + ", Run " + control.ToolbarButton("Run").Enabled + ", Settings " + control.ToolbarButton(SettingsLabels.Window).Enabled
            + ", Cancel [" + control.CancelButton.Text + "] " + control.CancelButton.Enabled;

        // How long a case waits for a log line before it fails. The wait ends as soon as the line shows, so a long bound costs nothing
        // when all is well and keeps a UI stall outside XrmRun (XrmToolBox's own work) from failing the case.
        const int LogWaitMs = 30000;

        static Task<bool> WaitForLog(XrmRunControl control, string line, int timeoutMs = LogWaitMs) => WaitFor(() => control.LogText.Contains(line), timeoutMs);

        static async Task<bool> WaitFor(Func<bool> condition, int timeoutMs)
        {
            var waited = Stopwatch.StartNew();
            while (!condition())
            {
                if (waited.ElapsedMilliseconds > timeoutMs) return false;
                await Task.Delay(25);
            }
            return true;
        }

        static bool IsSubsequence(IList<string> wanted, IList<string> seen)
        {
            var next = 0;
            foreach (var item in seen) if (next < wanted.Count && item == wanted[next]) next++;
            return next == wanted.Count;
        }

        // run.json steps as "n title status, ...".
        static string StepsOfRunJson(RunResult result)
        {
            if (result == null) return null;
            var steps = (ReadJson(Path.Combine(result.RunFolder, "run.json"))?["steps"] as System.Collections.IEnumerable)?.Cast<Dictionary<string, object>>();
            return steps == null ? null : string.Join(", ", steps.Select(s => s["n"] + " " + s["title"] + " " + s["status"]));
        }

        static async Task RunCase(XrmRunControl control, List<Dictionary<string, object>> cases, string label, string source, RunStatus expected, string expectedStatusText, string[] expectedLogParts, string expectedErrorType = null, int expectedErrorStep = 1)
        {
            control.Pane.Editor.Text = source;
            var gap = new UiGap();
            var started = Stopwatch.StartNew();
            var task = control.RunAsync();
            var syncMs = started.ElapsedMilliseconds; // the part of Run that happens on the UI thread before the first await
            // uistall: holds the UI thread for 400 ms in XrmRun code during the cold compile, so the UI gap check FAILS.
            if (BreakMode == "uistall" && label == ColdCompileLabel) control.BeginInvoke((Action)(() => Thread.Sleep(400)));
            await gap.Watch(task);
            var result = control.LastResult;
            if (BreakRunFolder && result != null) Directory.Delete(result.RunFolder, true);
            // The log lines are posted to the UI thread before the run's end is: wait for them, bounded, rather than read at once.
            await WaitFor(() => expectedLogParts.All(p => control.LogText.Contains(p)), 10000);
            var logText = control.LogText;
            var runFolder = CheckRunFolder(control, result, expected, expectedErrorType, expectedErrorStep);
            var ok = result != null && result.Status == expected && control.StatusText == expectedStatusText && expectedLogParts.All(p => logText.Contains(p)) && (bool)runFolder["ok"];
            cases.Add(new Dictionary<string, object>
            {
                { "label", label }, { "ok", ok }, { "expected", expected.ToString() }, { "status", result?.Status.ToString() },
                { "statusText", control.StatusText }, { "expectedStatusText", expectedStatusText }, { "logText", logText }, { "runFolder", runFolder },
                { "elapsedMs", result?.ElapsedMs ?? -1 }, { "uiMaxGapMs", gap.MaxGapMs }, { "uiMaxGapStartedAtMs", gap.MaxGapAtMs }, { "uiSyncStartMs", syncMs }, { "otherThreadMaxGapMs", gap.PoolMaxGapMs }, { "gcs", gap.Gcs },
                { "uiOursMaxGapMs", gap.OursMaxGapMs }, { "uiOthersMaxGapMs", gap.OthersMaxGapMs }, { "uiStalls", gap.Stalls }, { "slowAppends", TakeSlowAppends() }
            });
        }

        static List<Dictionary<string, object>> TakeSlowAppends()
        {
            lock (LogPane.SlowAppends)
            {
                var taken = LogPane.SlowAppends.ToList();
                LogPane.SlowAppends.Clear();
                return taken;
            }
        }

        const string ColdCompileLabel = "success (cold compile)";
        const int IdleWaitLimitMs = 20000;
        // A UI gap this long counts as XrmToolBox being busy; this long, as its start-up work (0.5-0.8 s measured).
        const int IdleBusyGapMs = 100, StartupGapMs = 300;
        const int QuietAfterStartupMs = 1500, QuietWithoutStartupMs = 6000;
        // XRMRUN_SELFTEST_BREAK picks a mode that breaks one check on purpose, to show that check fails without the behaviour.
        static readonly string BreakMode = Environment.GetEnvironmentVariable("XRMRUN_SELFTEST_BREAK");
        // lockdock: docks the lock bar above the editor, so each lock resizes the editor (the Cancel case's editor size check FAILS).
        internal static bool BreakLockDock => Active && BreakMode == "lockdock";
        // readback: the tab's connection dropdown is flat, so WinForms paints it through GDI+ when the lock turns it off and on (the
        // Cancel case's dropdown check FAILS).
        internal static bool BreakReadback => Active && BreakMode == "readback";
        // agentpaths: the Settings window looks for the agent CLI in XrmRun.dll's folder (Plugins\), not the private folder (the agent
        // CLI case FAILS).
        internal static bool BreakAgentPaths => Active && BreakMode == "agentpaths";
        // downloadmark: the download mark the self-test script put on the cli folder's files stays (the agent CLI case FAILS).
        internal static bool BreakDownloadMark => Active && BreakMode == "downloadmark";
        // bridgerun: a bridge run neither prefixes its log lines with [bridge] nor shows the Steps tab (the bridge run case FAILS).
        internal static bool BreakBridgeRun => Active && BreakMode == "bridgerun";
        // publishlock: each run gets an environment of its own for the publish lock, so nothing waits (the publish lock checks FAIL).
        internal static bool BreakPublishLock => Active && BreakMode == "publishlock";
        // closingapproval: closing the tool leaves an approval question waiting (the "question queued at close" check FAILS).
        internal static bool BreakClosingApproval => Active && BreakMode == "closingapproval";
        // tabroute: every bridge run runs in the tab shown, whatever its file (the script tabs case's routing checks FAIL).
        internal static bool BreakTabRoute => Active && BreakMode == "tabroute";
        // retarget: a pick in a tab's connection dropdown leaves the tab on its connection (the multi-connection case FAILS).
        internal static bool BreakRetarget => Active && BreakMode == "retarget";
        // explorer: the Explorer watches nothing, so files created, renamed or deleted on disk never show (the explorer case FAILS).
        internal static bool BreakExplorer => Active && BreakMode == "explorer";
        // saveas: Save As writes the new file but the tab stays on its old one (the script files case FAILS).
        internal static bool BreakSaveAs => Active && BreakMode == "saveas";
        // deleted: a tab whose file is deleted on disk says nothing and stays clean, as before (the script files case FAILS).
        internal static bool BreakDeleted => Active && BreakMode == "deleted";
        // history: a run's end leaves the run history as it was, so a second run never shows (the run history case FAILS).
        internal static bool BreakHistory => Active && BreakMode == "history";
        // historyalias: the run history lists every alias's runs, the All environments box unticked too (the per-alias case FAILS).
        internal static bool BreakHistoryAlias => Active && BreakMode == "historyalias";
        // bridgedot: the toolbar's bridge state counts only a bridge run in the tab shown (the bridge state case FAILS).
        internal static bool BreakBridgeDot => Active && BreakMode == "bridgedot";
        // latesteps: a run's status change that comes after the run's end still shows, and the end leaves the Steps tab as the last
        // change showed it (the late step update case FAILS).
        internal static bool BreakLateSteps => Active && BreakMode == "latesteps";
        // agentend: the toolbar says Bridge off as soon as the switch goes off, even while a bridge run goes on, and never warns of a
        // stopped agent run (the agent run end case FAILS).
        internal static bool BreakAgentEnd => Active && BreakMode == "agentend";
        // checks: the Steps tab shows no ctx.Expect checks, neither the count nor the list (the ctx.Expect checks case FAILS).
        internal static bool BreakChecks => Active && BreakMode == "checks";
        // scenarios: a scenario picked in the Params tab is dropped, so the tab stays on the file's own values (the scenarios case FAILS).
        internal static bool BreakScenarios => Active && BreakMode == "scenarios";
        // logorder: a run's end adds its lines without first showing the run's lines still on their way, so with the post held back
        // the compile errors come above the run header (the log order case FAILS).
        internal static bool BreakLogOrder => Active && BreakMode == "logorder";
        // slowclick: the side pane's tab switch handler sleeps 200 ms, so its warm time is over 100 ms (the uiclicks scenario FAILS).
        internal static bool BreakSlowClick => Active && BreakMode == "slowclick";
        // sidelayout: a side pane tab shown again lays out its panels again, as before (the uiclicks scenario's Policy tab FAILS).
        internal static bool BreakSideLayout => Active && BreakMode == "sidelayout";
        // settingslayout: the Settings window shown again lays out its panels again, as before.
        internal static bool BreakSettingsLayout => Active && BreakMode == "settingslayout";
        // firstshow: the Policy and APIs panes built at their tab's first show show no connection, not the tab's (the "Policy and APIs
        // first show" case FAILS).
        internal static bool BreakFirstShow => Active && BreakMode == "firstshow";
        // noprewarm: the Policy pane isn't made ahead; its first show builds it and makes its windows.
        internal static bool BreakNoPrewarm => Active && BreakMode == "noprewarm";
        // panes: a script tab shown keeps the side pane and log sizes it had, not those another tab gave them (the panes case FAILS).
        internal static bool BreakPanes => Active && BreakMode == "panes";
        // runfolder: deletes each run folder before the check.
        static readonly bool BreakRunFolder = BreakMode == "runfolder";
        // consts: strips the // @host and // @param tags from the const cases.
        static readonly bool BreakConstTags = BreakMode == "consts";

        static string BreakConsts(string source) => BreakConstTags ? source.Replace("// @host", "//").Replace("// @param", "//") : source;

        // dryrun: sets DryRun = false in the DryRun case, so its writes are sent.
        static readonly bool BreakDryRun = BreakMode == "dryrun";

        static string BreakDryRunConst(string source) => BreakDryRun ? source.Replace("public void Run(Ctx ctx)", "const bool DryRun = false; // @host\n    public void Run(Ctx ctx)") : source;

        // targetenv: aims the TargetEnv mismatch case at the connection's own alias, so it runs.
        static readonly bool BreakTargetEnv = BreakMode == "targetenv";

        static string BreakTargetEnvConst(string source) => BreakTargetEnv ? source.Replace("\"prod\"", "\"dev\"") : source;

        // bypass: drops the bypass consts from the "bypass in DryRun" case.
        static readonly bool BreakBypass = BreakMode == "bypass";

        static string BreakBypassConsts(string source) => BreakBypass ? source.Replace("const bool BypassPlugins = true;", "const bool BypassPlugins = false;").Replace("const bool BypassFlows = true;", "const bool BypassFlows = false;") : source;

        // The "bypass in DryRun" case: writes.json lists the bypass parameters the simulated Create would have carried.
        static Dictionary<string, object> CheckBypassFolder(RunResult result)
        {
            var check = new Dictionary<string, object> { { "ok", false } };
            if (result == null) return check;
            List<object> writes = null;
            try { writes = new JavaScriptSerializer().Deserialize<List<object>>(File.ReadAllText(Path.Combine(result.RunFolder, "writes.json"))); } catch { }
            var parameters = (writes?.FirstOrDefault() as Dictionary<string, object>)?["parameters"] as Dictionary<string, object>;
            check["writesJsonParameters"] = parameters == null ? null : string.Join(", ", parameters.Select(p => p.Key + "=" + p.Value));
            check["ok"] = writes?.Count == 1 && parameters != null && parameters.Count == 2
                && Equals(parameters.TryGetValue("BypassBusinessLogicExecution", out var logic) ? logic : null, "CustomSync,CustomAsync")
                && Equals(parameters.TryGetValue("SuppressCallbackRegistrationExpanderJob", out var flows) ? flows : null, true);
            return check;
        }

        // Every self-test script runs against the fake service, whose alias is dev.
        const string TargetDev = "    const string TargetEnv = \"dev\"; // @host\n";

        // A Blocked case: run.json blocked names the layer and the rule (spec 8.4).
        static Dictionary<string, object> CheckBlockedFolder(RunResult result, string layer, string rule)
        {
            var check = new Dictionary<string, object> { { "ok", false } };
            if (result == null) return check;
            var run = ReadJson(Path.Combine(result.RunFolder, "run.json"));
            var blocked = run?["blocked"] as Dictionary<string, object>;
            check["runJsonBlockedLayer"] = blocked?["layer"];
            check["runJsonBlockedRule"] = blocked?["rule"];
            // Spec 8.4: reason, the rule and the request the status line shows.
            check["runJsonReason"] = run?["reason"];
            check["ok"] = Equals(blocked?["layer"], layer) && Equals(blocked?["rule"], rule) && (run?["reason"] as string ?? "").StartsWith(rule, StringComparison.Ordinal);
            return check;
        }

        // The DryRun case: run.json says dryRun with 3 simulated writes, writes.json lists them.
        static Dictionary<string, object> CheckDryRunFolder(RunResult result)
        {
            var check = new Dictionary<string, object> { { "ok", false } };
            if (result == null) return check;
            var run = ReadJson(Path.Combine(result.RunFolder, "run.json"));
            var counts = run?["writes"] as Dictionary<string, object>;
            List<object> writes = null;
            try { writes = new JavaScriptSerializer().Deserialize<List<object>>(File.ReadAllText(Path.Combine(result.RunFolder, "writes.json"))); } catch { }
            check["runJsonDryRun"] = run?["dryRun"];
            check["runJsonWrites"] = counts == null ? null : "real " + counts["real"] + ", simulated " + counts["simulated"];
            check["writesJsonCount"] = writes?.Count ?? -1;
            check["ok"] = Equals(run?["dryRun"], true) && counts != null && Equals(counts["real"], 0) && Equals(counts["simulated"], 3) && writes?.Count == 3;
            return check;
        }

        static Dictionary<string, object> ReadJson(string path)
        {
            try { return new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(File.ReadAllText(path)); }
            catch { return null; }
        }

        // The "ScriptName const" case: the run folder is named after the const, params.json holds the host and param values.
        static Dictionary<string, object> CheckConstFolder(RunResult result)
        {
            var check = new Dictionary<string, object> { { "ok", false } };
            if (result == null) return check;
            var folderName = Path.GetFileName(Path.GetDirectoryName(result.RunFolder));
            var parameters = ReadJson(Path.Combine(result.RunFolder, "params.json"));
            var host = parameters?["host"] as Dictionary<string, object>;
            var values = parameters?["params"] as Dictionary<string, object>;
            check["scriptFolder"] = folderName;
            check["paramsHostScriptName"] = host?["ScriptName"];
            check["paramsHostDryRun"] = host?["DryRun"];
            check["paramsTimeoutSec"] = values != null && values.ContainsKey("TimeoutSec") ? values["TimeoutSec"] : null;
            check["ok"] = folderName == "ConstNamed" && Equals(host?["ScriptName"], "ConstNamed") && Equals(host?["DryRun"], true) && Equals(check["paramsTimeoutSec"], 120);
            return check;
        }

        // After a UI run, its run folder exists under <repo>\.xrmrun\runs with its files, run.json holds the
        // status and the errors as objects (spec 8.4), and the log pane's first line names the folder and links to it.
        static Dictionary<string, object> CheckRunFolder(XrmRunControl control, RunResult result, RunStatus expected, string expectedErrorType, int expectedErrorStep)
        {
            var check = new Dictionary<string, object> { { "ok", false } };
            if (result == null) return check;
            var folder = result.RunFolder;
            var runRoot = Path.Combine(SelfTestRepo(), ".xrmrun", "runs") + Path.DirectorySeparatorChar;
            var files = new[] { "script.cs", "params.json", "log.txt", "writes.json", "run.json" };
            var firstLine = control.LogText.Split('\n')[0];
            var runJson = ReadJson(Path.Combine(folder, "run.json"));
            var runJsonStatus = runJson == null ? null : Convert.ToString(runJson["status"]);
            var errors = (runJson?["errors"] as System.Collections.IEnumerable)?.Cast<object>().ToList() ?? new List<object>();
            var error = errors.FirstOrDefault() as Dictionary<string, object>;
            check["runJsonErrorType"] = error?["type"];
            check["runJsonErrorStep"] = error?["step"];
            // Spec 8.4: the fake service's alias, its made-up connection name, and the mode of a run started in the tool.
            check["runJsonConnection"] = runJson == null ? null : runJson["env"] + " / " + runJson["connection"] + " / " + runJson["mode"];
            check["errorsOk"] = expectedErrorType == null
                ? errors.Count == 0
                : errors.Count == 1 && error != null && string.Join(",", error.Keys) == "message,step,type,exception" && Equals(error["step"], expectedErrorStep) && Equals(error["type"], expectedErrorType);
            check["folder"] = folder;
            check["underRunRoot"] = folder.StartsWith(runRoot, StringComparison.OrdinalIgnoreCase);
            check["filesPresent"] = files.All(f => File.Exists(Path.Combine(folder, f)));
            check["latestPresent"] = File.Exists(Path.Combine(Path.GetDirectoryName(folder), "latest.json"));
            check["runJsonStatus"] = runJsonStatus;
            check["firstLine"] = firstLine;
            check["firstLineNamesFolder"] = firstLine == RunHeader.Format(result.RunId, folder);
            var link = control.LogLinkOnLine(0);
            check["firstLineLink"] = link;
            check["ok"] = (bool)check["underRunRoot"] && (bool)check["filesPresent"] && (bool)check["latestPresent"] && runJsonStatus == expected.ToString()
                && (bool)check["firstLineNamesFolder"] && link == folder && (bool)check["errorsOk"] && (string)check["runJsonConnection"] == "dev / Contoso Dev / Manual";
            return check;
        }

        // A throwaway repo root for the self-test runs: <repo>\.xtb\selftest\repo.
        static string SelfTestRepo() => Path.Combine(AppRoot(), "selftest", "repo");

        // Measures how long the UI thread went without answering while a task ran: a 50 ms timer on the UI thread. During a gap a
        // sampler thread takes the UI thread's stack every 100 ms, so each long gap says whose code held the UI thread: XrmRun's
        // (an XrmRun or script frame on the stack) or someone else's (XrmToolBox, WinForms, WPF). Watch must start on the UI thread.
        sealed class UiGap
        {
            public long MaxGapMs, MaxGapAtMs;
            public long PoolMaxGapMs;
            public string Gcs;
            /// <summary>The longest gap whose samples show XrmRun code, or that has no sample (unknown counts as ours).</summary>
            public long OursMaxGapMs;
            /// <summary>The longest gap whose samples show only code that is not XrmRun's.</summary>
            public long OthersMaxGapMs;
            /// <summary>Each gap of at least <see cref="SampleAfterMs"/>: when, how long, whose, and the first sample's top frames.</summary>
            public readonly List<Dictionary<string, object>> Stalls = new List<Dictionary<string, object>>();

            const int SampleAfterMs = 100, SampleEveryMs = 100;
            long _tickAtMs;
            readonly Dictionary<long, List<string[]>> _samples = new Dictionary<long, List<string[]>>();
            // Samples of a gap taken after the work ended (evidence only, see the sampler).
            readonly Dictionary<long, List<string[]>> _lateSamples = new Dictionary<long, List<string[]>>();
            volatile bool _watching = true;
            readonly List<long[]> _gaps = new List<long[]>();
            // The control thread's own gaps of 100 ms or more (start, length): one overlapping a UI gap means the whole process paused.
            readonly List<long[]> _tickerGaps = new List<long[]>();

            public async Task Watch(Task work)
            {
                var sw = Stopwatch.StartNew();
                int g0 = GC.CollectionCount(0), g1 = GC.CollectionCount(1), g2 = GC.CollectionCount(2);
                var ui = Thread.CurrentThread;
                var sampler = new Thread(() =>
                {
                    long lastSampleMs = -SampleEveryMs;
                    while (_watching)
                    {
                        Thread.Sleep(25);
                        var tickAt = Interlocked.Read(ref _tickAtMs);
                        var now = sw.ElapsedMilliseconds;
                        if (now - tickAt - 50 < SampleAfterMs || now - lastSampleMs < SampleEveryMs) continue;
                        // A gap that goes on after the work ended (the window's paint and layout once the run's end is shown) is
                        // sampled too, apart: those samples are evidence only and never make a gap someone else's.
                        var late = work.IsCompleted;
                        var frames = SampleStack(ui);
                        // A failed sample is left out: a gap without samples counts as ours. The UI thread may have answered meanwhile.
                        if (frames == null || Interlocked.Read(ref _tickAtMs) != tickAt) continue;
                        lastSampleMs = now;
                        var samples = late ? _lateSamples : _samples;
                        lock (_samples)
                        {
                            if (!samples.TryGetValue(tickAt, out var list)) samples[tickAt] = list = new List<string[]>();
                            list.Add(frames);
                        }
                    }
                }) { IsBackground = true };
                sampler.Start();
                // Control: a second ticker on its own thread. If it stalls at the same moment, the whole process paused (GC, loader).
                var ticker = new Thread(() =>
                {
                    var last = sw.ElapsedMilliseconds;
                    while (!work.IsCompleted)
                    {
                        Thread.Sleep(50);
                        var now = sw.ElapsedMilliseconds;
                        PoolMaxGapMs = Math.Max(PoolMaxGapMs, now - last - 50);
                        if (now - last - 50 >= SampleAfterMs) lock (_tickerGaps) _tickerGaps.Add(new[] { last, now - last - 50 });
                        last = now;
                    }
                }) { IsBackground = true };
                ticker.Start();
                while (!work.IsCompleted)
                {
                    var t0 = sw.ElapsedMilliseconds;
                    int c0 = GC.CollectionCount(0), c2 = GC.CollectionCount(2);
                    Interlocked.Exchange(ref _tickAtMs, t0);
                    await Task.Delay(50);
                    var gap = sw.ElapsedMilliseconds - t0 - 50;
                    if (gap > MaxGapMs) { MaxGapMs = gap; MaxGapAtMs = t0; }
                    if (gap >= SampleAfterMs) _gaps.Add(new[] { t0, gap, GC.CollectionCount(0) - c0, GC.CollectionCount(2) - c2 });
                }
                Gcs = "gen0 +" + (GC.CollectionCount(0) - g0) + ", gen1 +" + (GC.CollectionCount(1) - g1) + ", gen2 +" + (GC.CollectionCount(2) - g2);
                _watching = false;
                sampler.Join(1000);
                lock (_samples) Classify();
                await work;
            }

            void Classify()
            {
                foreach (var gap in _gaps)
                {
                    _samples.TryGetValue(gap[0], out var samples);
                    bool? ours = samples == null ? (bool?)null : samples.Any(s => s.Any(IsXrmRunFrame));
                    if (ours == false) OthersMaxGapMs = Math.Max(OthersMaxGapMs, gap[1]);
                    else OursMaxGapMs = Math.Max(OursMaxGapMs, gap[1]);
                    Stalls.Add(new Dictionary<string, object>
                    {
                        { "atMs", gap[0] }, { "gapMs", gap[1] }, { "inXrmRun", ours }, { "samples", samples?.Count ?? 0 },
                        // Evidence of a process-wide pause (GC, loader): collections during the gap, and the control thread's overlapping gap.
                        { "gcGen0", gap[2] }, { "gcGen2", gap[3] }, { "otherThreadGapMs", OverlappingTickerGapMs(gap[0], gap[0] + 50 + gap[1]) },
                        { "frames", samples?.First().Take(40).ToList() },
                        // The top frames can be all WPF or WinForms; the XrmRun call under them says what started the work.
                        { "xrmRunFrame", samples?.SelectMany(s => s).FirstOrDefault(IsXrmRunFrame) },
                        { "lateFrames", _lateSamples.TryGetValue(gap[0], out var late) ? late.First().Take(40).ToList() : null }
                    });
                }
            }

            long OverlappingTickerGapMs(long from, long to)
            {
                lock (_tickerGaps) return _tickerGaps.Where(g => g[0] < to && g[0] + 50 + g[1] > from).Select(g => g[1]).DefaultIfEmpty(0).Max();
            }

            // "Assembly!Type.Method", from the top of the stack.
            static bool IsXrmRunFrame(string frame) => frame.StartsWith("XrmRun", StringComparison.Ordinal);

            // The UI thread's stack, taken while it is suspended, or null if that failed. Thread.Suspend is obsolete for good reasons
            // (it can stop a thread holding a lock), so it is used only here, in the self-test, with a timer that resumes the thread
            // if the sample hangs. Any failure is caught: an exception on this thread would end XrmToolBox.
            static string[] SampleStack(Thread thread)
            {
#pragma warning disable 618
                try
                {
                    thread.Suspend();
                    using (new System.Threading.Timer(_ => { try { thread.Resume(); } catch (ThreadStateException) { } }, null, 2000, Timeout.Infinite))
                    {
                        try
                        {
                            return new StackTrace(thread, false).GetFrames()?.Select(f => f.GetMethod()).Select(m => m == null ? "?" : (m.DeclaringType?.Assembly.GetName().Name ?? "?") + "!" + m.DeclaringType?.FullName + "." + m.Name).ToArray()
                                ?? new string[0];
                        }
                        finally { try { thread.Resume(); } catch (ThreadStateException) { } }
                    }
                }
                catch (Exception) { return null; }
#pragma warning restore 618
            }
        }

        static IEnumerable<Control> Descend(Control c)
        {
            yield return c;
            foreach (Control ch in c.Controls) foreach (var d in Descend(ch)) yield return d;
        }

        static int CountToolControls()
        {
            var n = 0;
            foreach (Form f in Application.OpenForms.Cast<Form>().ToList())
                n += Descend(f).Count(c => c is IXrmToolBoxPluginControl);
            return n;
        }

        static List<Dictionary<string, object>> ReadManifest()
        {
            var dir = Path.GetDirectoryName(typeof(SelfTest).Assembly.Location);
            var file = Path.Combine(dir, "manifest.json");
            for (var i = 0; i < 20; i++)
            {
                try
                {
                    var json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Deserialize<Dictionary<string, object>>(File.ReadAllText(file));
                    var list = ((System.Collections.IEnumerable)json["PluginMetadata"]).Cast<Dictionary<string, object>>().ToList();
                    if (list.Count > 0) return list;
                }
                catch { }
                Thread.Sleep(500);
            }
            return new List<Dictionary<string, object>>();
        }

        static async Task OpenOthers(XrmRunControl control)
        {
            var wanted = new[] { "Greg.Xrm.RoleEditor", "MsCrmTools.MetadataBrowser", "MarkMpn.Sql4Cds", "DLaB.EarlyBoundGenerator", "DLaB.EarlyBoundGeneratorV2", "Rappen.XTB.FXB" };
            var manifest = ReadManifest();
            foreach (var key in wanted)
            {
                var rec = new Dictionary<string, object> { { "assembly", key } };
                try
                {
                    // Exact file name first (V1 "DLaB.EarlyBoundGenerator" is a prefix of V2's), then a substring match.
                    var withFile = manifest.Where(m => m.ContainsKey("AssemblyFilename")).ToList();
                    var meta = withFile.FirstOrDefault(m => string.Equals(Path.GetFileNameWithoutExtension(Convert.ToString(m["AssemblyFilename"])), key, StringComparison.OrdinalIgnoreCase))
                        ?? withFile.Where(m => Convert.ToString(m["AssemblyFilename"]).IndexOf(key, StringComparison.OrdinalIgnoreCase) >= 0)
                            .OrderBy(m => Convert.ToString(m["Name"]).Length).FirstOrDefault();
                    if (meta == null) { rec["status"] = "not in manifest"; lock (Gate) Tools.Add(rec); continue; }
                    var name = Convert.ToString(meta["Name"]);
                    rec["name"] = name;
                    var before = CountToolControls();
                    try { control.Send(name); }
                    catch (Exception ex) { rec["sendException"] = ex.ToString(); } // the tool's own OnIncomingMessage may throw
                    var ok = false;
                    for (var i = 0; i < 60 && !ok; i++) { await Task.Delay(500); ok = CountToolControls() > before; }
                    await Task.Delay(2000);
                    rec["status"] = ok ? "opened" : "no new tool control after 30 s";
                }
                catch (Exception ex) { rec["status"] = "exception"; rec["exception"] = ex.ToString(); }
                lock (Gate) Tools.Add(rec);
            }
        }

        static void Finish()
        {
            string sciLoc = "?", sciVer = "?";
            try { var a = typeof(System.Collections.Immutable.ImmutableArray<>).Assembly; sciVer = a.GetName().Version.ToString(); sciLoc = a.Location; } catch { }
            Dictionary<string, object> result;
            lock (Gate)
                result = new Dictionary<string, object>
                {
                    { "scenario", Scenario }, { "resolverOn", XrmRunPlugin.OwnResolverOn }, { "notes", Notes },
                    { "sci", new Dictionary<string, object> { { "version", sciVer }, { "location", sciLoc } } },
                    { "compiles", Compiles }, { "tools", Tools }, { "loadErrors", Errors }, { "assemblyLoads", Loads }, { "extra", Extra }
                };
            var dir = Path.Combine(AppRoot(), "selftest");
            Directory.CreateDirectory(dir);
            var tmp = Path.Combine(dir, Scenario + ".json.tmp");
            File.WriteAllText(tmp, new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Serialize(result));
            File.Move(tmp, Path.Combine(dir, Scenario + ".json"));
            // Unattended exit: the JSON is flushed, so skip XrmToolBox's "close N tabs?" confirmation.
            Process.GetCurrentProcess().Kill();
        }

        // Auto-dismisses message boxes ("Do you want to connect to an organization first?") from inside the process:
        // posts WM_COMMAND IDNO, then IDCANCEL, then IDOK to the dialog. No mouse or keyboard input is simulated.
        delegate bool EnumProc(IntPtr h, IntPtr l);
        [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc p, IntPtr l);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll", CharSet = CharSet.Auto)] static extern int GetClassName(IntPtr h, StringBuilder s, int n);
        [DllImport("user32.dll", CharSet = CharSet.Auto)] static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
        [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr h, EnumProc p, IntPtr l);
        [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, uint m, IntPtr w, IntPtr l);

        static void StartDialogKiller()
        {
            var attempts = new Dictionary<IntPtr, int>();
            new Thread(() =>
            {
                var pid = (uint)Process.GetCurrentProcess().Id;
                while (true)
                {
                    Thread.Sleep(300);
                    EnumWindows((h, l) =>
                    {
                        uint p; GetWindowThreadProcessId(h, out p);
                        if (p != pid || !IsWindowVisible(h)) return true;
                        var cls = new StringBuilder(64); GetClassName(h, cls, 64);
                        if (cls.ToString() != "#32770")
                        {
                            // Tool-owned modal forms such as FetchXML Builder's first-run "Release Notes": WM_CLOSE.
                            var wt = new StringBuilder(256); GetWindowText(h, wt, 256);
                            if (wt.ToString().EndsWith("Release Notes")) { lock (Gate) Notes.Add("window closed: [" + wt + "]"); PostMessage(h, 0x10, IntPtr.Zero, IntPtr.Zero); }
                            return true;
                        }
                        int n; attempts.TryGetValue(h, out n);
                        if (n == 0)
                        {
                            var title = new StringBuilder(256); GetWindowText(h, title, 256);
                            var texts = new List<string>();
                            EnumChildWindows(h, (c, l2) => { var t = new StringBuilder(512); GetWindowText(c, t, 512); if (t.Length > 0) texts.Add(t.ToString()); return true; }, IntPtr.Zero);
                            lock (Gate) Notes.Add("dialog auto-dismissed: [" + title + "] " + string.Join(" | ", texts));
                        }
                        attempts[h] = n + 1;
                        PostMessage(h, 0x111, (IntPtr)(new[] { 7, 2, 1 }[n % 3]), IntPtr.Zero);
                        return true;
                    }, IntPtr.Zero);
                }
            }) { IsBackground = true }.Start();
        }

        // <repo>\.xtb\root\Plugins -> <repo>\.xtb
        public static string AppRoot() => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(typeof(SelfTest).Assembly.Location), "..", ".."));
    }
}
