using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using McTools.Xrm.Connection;
using XrmRun.Core;
using XrmRun.Host;
using XrmRun.Host.Fake;
using XrmToolBox.Extensibility;
using XrmToolBox.Extensibility.Interfaces;

namespace XrmRun.Plugin
{
    // Spec 10.1: the toolbar on top, then the script tabs, each with its connection bar, editor, side pane, log and status line
    // (ScriptTab). The toolbar acts on the tab shown. A connection (its Layer A, caches and bridge) is shared by the tabs on it.
    // Spec 10.2: XrmToolBox's main connection plus the tool's additional connections (MultipleConnectionsPluginControlBase).
    public class XrmRunControl : MultipleConnectionsPluginControlBase, IMessageBusHost, IShortcutReceiver
    {
        public event EventHandler<MessageBusEventArgs> OnOutgoingMessage;
        public void OnIncomingMessage(MessageBusEventArgs message) { }
        // Asks XrmToolBox to open another tool (self-test only).
        public void Send(string tool) => OnOutgoingMessage?.Invoke(this, new MessageBusEventArgs(tool, true));

        // XrmToolBox forwards keys it did not reserve to the active tool through these. They only count what arrives
        // so the self-test can tell whether keys reach the tool when AvalonEdit has focus.
        int _shortcutCalls; string _lastShortcut = "none yet";
        public int ShortcutCalls => _shortcutCalls;
        public string LastShortcut => _lastShortcut;
        void Note(string kind, string key) { _shortcutCalls++; _lastShortcut = kind + " " + key; }
        public void ReceiveKeyDownShortcut(KeyEventArgs e) => Note("KeyDown", e.KeyData.ToString());
        public void ReceiveKeyPressShortcut(KeyPressEventArgs e) => Note("KeyPress", e.KeyChar.ToString());
        public void ReceiveKeyUpShortcut(KeyEventArgs e) => Note("KeyUp", e.KeyData.ToString());
        public void ReceivePreviewKeyDownShortcut(PreviewKeyDownEventArgs e) => Note("PreviewKeyDown", e.KeyData.ToString());
        public void ReceiveShortcut(KeyEventArgs e) => Note("Shortcut", e.KeyData.ToString());

        // Self-test fake service (CODING_STANDARDS): only with XRMRUN_FAKE_SERVICE=1, alias "dev"; Add a connection then offers the
        // made-up Contoso UAT (alias uat). Without it there is no service to run against yet (a real connection comes in a later version).
        static readonly bool UseFakeService = Environment.GetEnvironmentVariable("XRMRUN_FAKE_SERVICE") == "1";
        // The main connection: XrmToolBox's, or the fake. New tabs and the last session's files open on it.
        readonly TabConnection _connection = UseFakeService ? TabConnection.Fake() : TabConnection.Main();
        // Every connection a tab may run on: the main one first, then the additional ones in the order they were added.
        readonly List<TabConnection> _connections = new List<TabConnection>();
        // The tab that asked XrmToolBox for a connection: it moves to that connection once XrmToolBox hands it over.
        ScriptTab _addingFor;
        public RecordingOrganizationService FakeService => _connection.FakeService;

        /// <summary>The connections the dropdowns offer: the main one, then the additional ones.</summary>
        internal IReadOnlyList<TabConnection> Connections => _connections;

        const string StarterScript =
@"using XrmRun;

public class Hello : IScript
{
    const string TargetEnv = ""dev""; // @host
    public void Run(Ctx ctx)
    {
        ctx.Log(""Hello from XrmRun"");
    }
}";

        readonly ToolStrip _toolbar = new ToolStrip { Dock = DockStyle.Top, GripStyle = ToolStripGripStyle.Hidden };
        // Spec 10.1, 10.4: New writes a script from the template into the repo folder and opens it; Save and Save As write the tab's buffer.
        readonly ToolStripButton _new = new ToolStripButton("New") { ToolTipText = "Creates a script from a template in the repo folder and opens it." };
        readonly ToolStripButton _open = new ToolStripButton("Open") { ToolTipText = "Opens a script in a tab, or shows its tab if it is open." };
        readonly ToolStripButton _save = new ToolStripButton("Save") { ToolTipText = "Saves the script (Ctrl+S)." };
        readonly ToolStripButton _saveAs = new ToolStripButton("Save As") { ToolTipText = "Saves the script as another file in the repo folder, and keeps working on that file." };
        // Spec 6.1, 10.1: checks the tab's script without running it; a manual validate, so the code guard stays out of it.
        readonly ToolStripButton _validate = new ToolStripButton("Validate") { ToolTipText = "Checks the script without running it: consts, compile, steps and TargetEnv. Sends nothing." };
        // Spec 10.1: Run runs every step with the scenario picked in the Params tab; its menu adds Run all scenarios, one run each.
        readonly ToolStripSplitButton _run = new ToolStripSplitButton("Run") { ToolTipText = "Runs every step, with the scenario picked in the Params tab." };
        readonly ToolStripMenuItem _runAllSteps = new ToolStripMenuItem("Run all steps");
        readonly ToolStripMenuItem _runAllScenarios = new ToolStripMenuItem("Run all scenarios") { ToolTipText = "Runs every scenario of the script, one after another." };
        // Spec 6.7, 10.1: Cancel while the tab's run is in progress; it turns into Force stop when the run hasn't stopped after the delay.
        readonly ToolStripButton _cancel = new ToolStripButton("Cancel") { Enabled = false };
        /// <summary>How long after Cancel Force stop is offered. The self-test shortens the 10 s with XRMRUN_FORCE_STOP_DELAY_MS; never read outside a self-test.</summary>
        internal static readonly TimeSpan ForceStopDelay = SelfTest.Active && int.TryParse(Environment.GetEnvironmentVariable("XRMRUN_FORCE_STOP_DELAY_MS"), out var ms)
            ? TimeSpan.FromMilliseconds(ms) : RunCancel.DefaultForceStopDelay;
        /// <summary>How long a bridge run waits for an approval. The bridge check shortens the 10 minutes with XRMRUN_APPROVAL_TIMEOUT_MS; never read outside a self-test.</summary>
        internal static readonly TimeSpan ApprovalTimeout = SelfTest.Active && int.TryParse(Environment.GetEnvironmentVariable("XRMRUN_APPROVAL_TIMEOUT_MS"), out var timeoutMs)
            ? TimeSpan.FromMilliseconds(timeoutMs) : ApprovalRequest.DefaultTimeout;
        // The Settings window: repo folder, CSV separator, editor, TargetEnv of a new script, message overrides.
        readonly ToolStripButton _settingsButton = new ToolStripButton(SettingsLabels.Window) { ToolTipText = "Repo and scripts folders, CSV separator, editor, SDK message classification." };
        // Spec 10.1, 10.3: the Explorer on the left, beside the script tabs: the connections and the scripts root's tree.
        readonly ExplorerPane _explorer = new ExplorerPane { Dock = DockStyle.Left, Width = PaneLayout.DefaultOf(ResizablePane.Explorer) };
        // Spec 10.1: the Explorer's splitter, and the size and fold state of the Explorer, the side pane and the log, the same in every
        // tab, kept with the settings. The panes' splitters share one tooltip.
        readonly ToolTip _paneTips = new ToolTip();
        readonly PaneSplitter _explorerSplitter;
        PaneLayout _panes = new PaneLayout();
        int _explorerShown = -1;
        // Spec 8.1, 10.1: the agent bridge of the tab's connection, and its state on the toolbar: a dot (a cached image, BridgeDots)
        // and the pipe name, or the bridge run in progress on the connection as a link to its tab (a menu of them for several), or
        // the warning of an agent run that stopped midway. Its switch is in the Policy tab, which a click shows otherwise. Updated
        // only when what it shows changes.
        readonly ToolStripButton _bridgeState = new ToolStripButton(BridgeStatus.ToolbarText(null, null))
        {
            Alignment = ToolStripItemAlignment.Right, ToolTipText = BridgeStatus.Tip, ImageScaling = ToolStripItemImageScaling.None, DisplayStyle = ToolStripItemDisplayStyle.ImageAndText
        };
        // The bridge runs in progress on the shown tab's connection, when there are several: a click on the state lists them here.
        readonly ContextMenuStrip _bridgeRunsMenu = new ContextMenuStrip();
        // What the state shows now; none of the values until the first ShowBridgeState, so that one always draws.
        BridgeIndicator _shownIndicator = (BridgeIndicator)(-1);
        System.Drawing.Color _shownDotColor;
        System.Drawing.Font _linkFont;
        // The alias is saved as it is typed; the bridge follows once typing stops.
        readonly Timer _aliasTimer = new Timer { Interval = 600 };
        // Spec 10.1: the script tabs. Each page holds one ScriptTab; its header shows the file name, the dirty marker and a close box.
        readonly TabControl _tabs = new TabControl { Dock = DockStyle.Fill, DrawMode = TabDrawMode.OwnerDrawFixed, Padding = new System.Drawing.Point(18, 4) };
        const int CloseBoxWidth = 16;
        // The user's settings (spec 11), saved by the Settings window; the repo folder is this tool instance's.
        XrmRunSettings _settings;
        bool _settingsOpen;
        // Set when a tab may have become free for a bridge run waiting for one (a run ended, Reset state ended, the Settings window
        // closed, a tab closed); a request that finds its tab busy resets it before it waits. Not disposed with the tool: a run that
        // ends after the tool closed still sets it.
        readonly System.Threading.ManualResetEventSlim _tabFreed = new System.Threading.ManualResetEventSlim(true);

        /// <summary>The repo root (spec 11). Setting it here does not save it; picking it in the dialog does.</summary>
        public string RepoRoot
        {
            get => _settings.RepoRoot;
            set
            {
                _settings.RepoRoot = value;
                ShowScriptsFolder();
            }
        }

        public XrmRunControl()
        {
            PluginIcon = ToolIcon.Tab(); // XrmToolBox puts it on the tool's tab (PluginForm.Icon)
            _connections.Add(_connection);
            Controls.Add(_tabs);
            _explorerSplitter = new PaneSplitter(ResizablePane.Explorer, DockStyle.Left, "Explorer", _paneTips)
            {
                ShownSize = () => Math.Max(0, _explorerShown), DropSize = size => PaneDropSize(ResizablePane.Explorer, size)
            };
            _explorerSplitter.Acted += DebugTraces.Wrap<SplitterAction, int>("Explorer splitter", (action, size) => OnSplitter(ResizablePane.Explorer, action, size));
            Controls.Add(_explorerSplitter);
            Controls.Add(_explorer);
            // Spec 10.10: each handler is timed by the debug traces when they are on (DebugTraces.Wrap: one boolean read when off).
            _explorer.ConnectionClicked += DebugTraces.Wrap<TabConnection>("Explorer connection click", connection => Retarget(Active, connection));
            _explorer.ScriptClicked += DebugTraces.Wrap<string>("Explorer script click", OpenFromExplorer);
            // Spec 10.3: the history's All environments box belongs to the tab shown.
            _explorer.AllEnvironmentsChanged += all =>
            {
                if (_tabs.TabCount == 0) return;
                Active.HistoryAllEnvironments = all;
                ShowExplorer();
            };
            _explorer.PastRunClicked += DebugTraces.Wrap<RunHistoryEntry>("run history click", async entry => await Active.ShowPastRunAsync(entry));
            _toolbar.Items.AddRange(new ToolStripItem[] { _new, _open, _save, _saveAs, new ToolStripSeparator(), _validate, _run, _cancel, new ToolStripSeparator(), _settingsButton, _bridgeState });
            Controls.Add(_toolbar);
            _tabs.DrawItem += DrawTabHeader;
            _tabs.MouseUp += DebugTraces.WrapMouse("tab header click", OnTabHeaderClick);
            _tabs.SelectedIndexChanged += DebugTraces.Wrap("script tab switch", (s, e) => RefreshToolbar());
            _bridgeState.Click += DebugTraces.Wrap("toolbar bridge state", (s, e) => OnBridgeStateClick());
            _aliasTimer.Tick += DebugTraces.Wrap("alias typed, lists refreshed", (s, e) => { _aliasTimer.Stop(); ShowConnections(); SyncBridges(); });
            _settings = LoadSettings();
            _panes = (_settings.Panes ?? new PaneLayout()).Copy();
            // Spec 10.1: a tab shown takes the panes' sizes another tab gave them, before it shows (one layout).
            _tabs.Selecting += (s, e) =>
            {
                if (!SelfTest.BreakPanes && e.TabPage?.Controls.Count > 0) ((ScriptTab)e.TabPage.Controls[0]).ShowPanes();
            };
            // Spec 10.4: the files of the last session come back, clean, on the main connection; else the starter tab. The self-test
            // starts from the starter tab and checks the restore itself (RestoreSession).
            if (!SelfTest.Active) RestoreSession();
            if (_tabs.TabCount == 0) AddTab(StarterText());
            _new.Click += DebugTraces.Wrap("toolbar New", (s, e) => NewScript());
            _open.Click += DebugTraces.Wrap("toolbar Open", (s, e) => OpenWithDialog());
            _save.Click += DebugTraces.Wrap("toolbar Save", (s, e) => Save(Active));
            _saveAs.Click += DebugTraces.Wrap("toolbar Save As", (s, e) => SaveAs(Active));
            _validate.Click += DebugTraces.Wrap("toolbar Validate", async (s, e) => await Active.ValidateAsync());
            _run.ButtonClick += DebugTraces.Wrap("toolbar Run", async (s, e) => await Active.RunAsync());
            _run.DropDownItems.AddRange(new ToolStripItem[] { _runAllSteps, _runAllScenarios });
            _runAllSteps.Click += DebugTraces.Wrap("Run menu Run all steps", async (s, e) => await Active.RunAsync());
            _runAllScenarios.Click += DebugTraces.Wrap("Run menu Run all scenarios", async (s, e) => await Active.RunAllScenariosAsync());
            // The count is the shown tab's, as its side pane last read the buffer; read when the menu opens, not at each edit.
            _run.DropDownOpening += DebugTraces.Wrap("Run menu opening", (s, e) => ShowRunMenu());
            _cancel.Click += DebugTraces.Wrap("toolbar Cancel", (s, e) => Active.CancelRun());
            _settingsButton.Click += DebugTraces.Wrap("toolbar Settings", async (s, e) => await OpenSettingsAsync());
            SyncBridge(_connection);
            ShowScriptsFolder();
            RefreshToolbar();
            DebugTraces.Apply(_settings.DebugTraces, _tabs.TabCount);
            RemoveDownloadMarksOnce();
            Load += (s, e) => ShowExplorerPane(layoutNow: true);
            Load += (s, e) => SelfTest.Run(this);
        }

        /// <summary>The Run split button (self-test: its menu opens by code).</summary>
        internal ToolStripSplitButton RunButton => _run;

        /// <summary>The Explorer (self-test).</summary>
        internal ExplorerPane Explorer => _explorer;

        /// <summary>The size and fold state of the Explorer, the side pane and the log, the same in every tab (spec 10.1).</summary>
        internal PaneLayout Panes => _panes;

        /// <summary>The tooltip the panes' splitters share.</summary>
        internal ToolTip PaneTips => _paneTips;

        /// <summary>The Explorer's splitter (self-test).</summary>
        internal PaneSplitter ExplorerSplitter => _explorerSplitter;

        /// <summary>The Explorer's width as shown now, in pixels (0 folded; self-test).</summary>
        internal int ExplorerShown => _explorerShown;

        int Scaled(int pixels) => (int)Math.Round(pixels * DeviceDpi / 96.0);
        int Unscaled(int pixels) => (int)Math.Round(pixels * 96.0 / DeviceDpi);

        // The room a pane may take at 100 % scaling, the editor keeping its minimum: for the Explorer, the tool's width beside its
        // splitter, the script tabs' frame and the shown tab's side pane; the tab tells for its own panes.
        int RoomFor(ResizablePane pane)
        {
            if (pane != ResizablePane.Explorer) return Active.RoomFor(pane);
            var tab = Active;
            var frame = tab.Width > 0 ? _tabs.Width - tab.Width : _tabs.Width - _tabs.DisplayRectangle.Width;
            return Unscaled(ClientSize.Width - _explorerSplitter.Width - frame - tab.SidePaneTakes) - PaneLayout.EditorMinWidth;
        }

        /// <summary>The size a pane would show if its splitter were dropped at <paramref name="size"/> pixels (0: it folds).</summary>
        internal int PaneDropSize(ResizablePane pane, int size) => Scaled(PaneLayout.DragResult(pane, Unscaled(size), RoomFor(pane)));

        /// <summary>
        /// Spec 10.1: a splitter dragged, its chevron clicked, Enter, an arrow key or a double-click: the layout changes, the Explorer and
        /// the tab shown follow (the other tabs when they are shown), and the layout is saved with the settings.
        /// </summary>
        internal void OnSplitter(ResizablePane pane, SplitterAction action, int size)
        {
            var room = RoomFor(pane);
            switch (action)
            {
                case SplitterAction.Drag: _panes.Drag(pane, Unscaled(size), room); break;
                case SplitterAction.Toggle: _panes.Toggle(pane); break;
                case SplitterAction.Reset: _panes.Reset(pane); break;
                default: _panes.Move(pane, action == SplitterAction.Grow || action == SplitterAction.GrowBig, action == SplitterAction.GrowBig || action == SplitterAction.ShrinkBig, room); break;
            }
            ShowPanes();
            SavePanes();
        }

        /// <summary>Unfolds the side pane, for a click that asks to see one of its tabs (spec 10.1).</summary>
        void UnfoldSidePane()
        {
            if (!_panes.IsFolded(ResizablePane.SidePane)) return;
            _panes.Unfold(ResizablePane.SidePane);
            ShowPanes();
            SavePanes();
        }

        /// <summary>The Explorer, then the tab shown, take the layout's sizes.</summary>
        internal void ShowPanes()
        {
            ShowExplorerPane(layoutNow: true);
            if (_tabs.TabCount > 0) Active.ShowPanes();
        }

        void ShowExplorerPane(bool layoutNow)
        {
            if (_tabs.TabCount == 0) return;
            var width = Scaled(_panes.Shown(ResizablePane.Explorer, RoomFor(ResizablePane.Explorer)));
            if (width == _explorerShown) return;
            SuspendLayout();
            if (width > 0) _explorer.Width = width;
            _explorer.Visible = width > 0;
            _explorerSplitter.Folded = width == 0;
            _explorerShown = width;
            ResumeLayout(layoutNow);
        }

        // Spec 10.1: a smaller window shows the Explorer smaller (its saved width comes back when it grows).
        protected override void OnResize(EventArgs e)
        {
            ShowExplorerPane(layoutNow: false); // the resize lays the tool out next, once
            base.OnResize(e);
        }

        /// <summary>Spec 11: the layout saved on top of what another XrmRun tab may have saved since.</summary>
        internal void SavePanes()
        {
            ReloadSettings();
            _settings.Panes = _panes.Copy();
            SaveSettings();
        }

        // Spec 10.3: the Explorer shows the scripts root of the settings, under this tool's repo folder.
        void ShowScriptsFolder() => _explorer.ShowFolder(_settings.ScriptsFolder);

        // Spec 10.3: a click on a script opens it in a tab, or shows its tab (OpenFile's rules).
        void OpenFromExplorer(string path)
        {
            try { OpenFile(path); }
            catch (Exception failed) when (failed is IOException || failed is UnauthorizedAccessException)
            {
                Active.SetStatus("Could not open " + path + ": " + failed.Message);
            }
        }

        /// <summary>The tab shown.</summary>
        internal ScriptTab Active => (ScriptTab)_tabs.SelectedTab?.Controls[0] ?? Tabs.First();

        /// <summary>The script tabs, in their order.</summary>
        internal IReadOnlyList<ScriptTab> Tabs => _tabs.TabPages.Cast<TabPage>().Select(p => (ScriptTab)p.Controls[0]).ToList();

        const string FirstTabPart = "first script tab (AvalonEdit, WPF)";

        // A new tab on the connection (the main one when none is given), shown last; a starter tab with its text, else one that opens
        // a file next.
        ScriptTab AddTab(string starterText, TabConnection connection = null)
        {
            // Spec 10.10: the first tab loads AvalonEdit and WPF (the editor's ElementHost).
            var first = !DebugTraces.Used(FirstTabPart);
            var made = Stopwatch.StartNew();
            var tab = new ScriptTab(this, connection ?? _connection, starterText);
            if (first) DebugTraces.FirstUse(FirstTabPart, made.ElapsedMilliseconds);
            var page = new TabPage();
            page.Controls.Add(tab);
            _tabs.TabPages.Add(page);
            if (IsHandleCreated) tab.CreateLogWindow();
            TabChanged(tab);
            SyncBridge(tab.Connection); // spec 8.1: a connection open in a tab again serves again
            return tab;
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            foreach (var tab in Tabs) tab.CreateLogWindow();
        }

        /// <summary>Shows a tab, as a click on its header does.</summary>
        internal void ShowTab(ScriptTab tab) => _tabs.SelectedTab = (TabPage)tab.Parent;

        /// <summary>A tab's state changed (its run, its buffer, its Cancel button): its header and, for the tab shown, the toolbar follow.</summary>
        internal void TabChanged(ScriptTab tab)
        {
            if (tab.Parent is TabPage page && page.Text != tab.Title) page.Text = tab.Title;
            if (_tabs.SelectedTab == tab.Parent) RefreshToolbar();
            // Spec 10.1: a bridge run in a tab not shown, on the shown tab's connection, shows on the toolbar too.
            else if (_tabs.TabCount > 0) ShowBridgeState(tab.Connection);
        }

        // Spec 8.5: the toolbar follows the tab shown; Open always works (it opens or shows another tab).
        void RefreshToolbar()
        {
            if (_tabs.TabCount == 0) return;
            var tab = Active;
            _run.Enabled = !tab.Running && !_settingsOpen;
            _validate.Enabled = !tab.Running && !tab.ValidateInProgress;
            // Spec 8.5: the tab's file stays as it is while it runs; New and Open always work.
            _save.Enabled = _saveAs.Enabled = !tab.Running;
            _settingsButton.Enabled = !tab.Running && !_settingsOpen;
            _cancel.Text = tab.CancelLabel;
            _cancel.Enabled = tab.CancelEnabled;
            _cancel.ToolTipText = tab.CancelTip;
            ShowBridgeState(tab.Connection);
            ShowExplorer();
        }

        // Spec 10.1: Run all scenarios (N), off for a script without scenarios.
        void ShowRunMenu()
        {
            var count = Active.ScenarioNames.Count;
            _runAllScenarios.Text = "Run all scenarios (" + count + ")";
            _runAllScenarios.Enabled = count > 0;
        }

        /// <summary>The Run menu's items as the user sees them once it opens: <c>Run all scenarios (3)</c>, and whether each is on (self-test).</summary>
        internal IReadOnlyList<string> RunMenuItems
        {
            get
            {
                ShowRunMenu();
                return _run.DropDownItems.Cast<ToolStripItem>().Select(i => i.Text + (i.Enabled ? "" : " (off)")).ToList();
            }
        }

        /// <summary>The Run menu's Run all scenarios, as the user's click does (self-test).</summary>
        internal Task RunAllScenariosAsync()
        {
            ShowRunMenu();
            return _runAllScenarios.Enabled && _run.Enabled ? Active.RunAllScenariosAsync() : Task.CompletedTask;
        }

        // Spec 10.1, 10.3: the Explorer marks the shown tab's connection (locked while that tab runs) and its script.
        void ShowExplorer()
        {
            if (_tabs.TabCount == 0) return;
            var tab = Active;
            _explorer.ShowConnections(_connections, tab.Connection, tab.Running);
            _explorer.ShowFile(tab.Pane.FilePath);
            _explorer.ShowHistory(RepoRoot, tab.ScriptName, tab.Connection.Policy(), _runsEnded, tab.Connection.Alias, tab.HistoryAllEnvironments);
        }

        // How many runs ended in this tool, in any tab: the run history reads its folders again when it grows.
        int _runsEnded;

        /// <summary>A run ended in a tab (manual or bridge): the run history shows it (spec 10.3).</summary>
        internal void RunEnded()
        {
            // The self-test's history break mode leaves the history as it was.
            if (!SelfTest.BreakHistory) _runsEnded++;
            ShowExplorer();
        }

        // The header: the tab's title, and a close box on its right.
        void DrawTabHeader(object sender, DrawItemEventArgs e)
        {
            var bounds = _tabs.GetTabRect(e.Index);
            var selected = e.Index == _tabs.SelectedIndex;
            using (var back = new System.Drawing.SolidBrush(selected ? System.Drawing.SystemColors.Window : System.Drawing.SystemColors.Control)) e.Graphics.FillRectangle(back, bounds);
            var text = new System.Drawing.Rectangle(bounds.X + 4, bounds.Y, bounds.Width - CloseBoxWidth - 4, bounds.Height);
            TextRenderer.DrawText(e.Graphics, _tabs.TabPages[e.Index].Text, Font, text, System.Drawing.SystemColors.ControlText,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
            TextRenderer.DrawText(e.Graphics, "×", Font, CloseBox(bounds), System.Drawing.SystemColors.GrayText, TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter);
        }

        static System.Drawing.Rectangle CloseBox(System.Drawing.Rectangle header) => new System.Drawing.Rectangle(header.Right - CloseBoxWidth - 2, header.Y, CloseBoxWidth, header.Height);

        // A click on a header's close box, or a middle click on a header, closes that tab.
        void OnTabHeaderClick(object sender, MouseEventArgs e)
        {
            for (var i = 0; i < _tabs.TabCount; i++)
            {
                var header = _tabs.GetTabRect(i);
                if (!header.Contains(e.Location)) continue;
                if (e.Button == MouseButtons.Middle || (e.Button == MouseButtons.Left && CloseBox(header).Contains(e.Location))) CloseTab((ScriptTab)_tabs.TabPages[i].Controls[0]);
                return;
            }
        }

        /// <summary>
        /// Answers the close question of a tab with unsaved edits in place of the user (self-test); null shows it. Yes saves the file
        /// then closes, No closes without saving, Cancel keeps the tab.
        /// </summary>
        internal Func<ScriptTab, DialogResult> ConfirmClose { get; set; }

        /// <summary>
        /// Closes a tab (spec 10.4): a tab with a run in progress stays (it is shown, its status line says why); unsaved edits ask
        /// first. Closing the last tab leaves a starter tab. True when the tab closed.
        /// </summary>
        internal bool CloseTab(ScriptTab tab)
        {
            if (tab.Running)
            {
                ShowTab(tab);
                tab.SetStatus("This tab has a run in progress. Cancel it, then close the tab.");
                return false;
            }
            if (tab.Pane.IsDirty)
            {
                var answer = (ConfirmClose ?? AskClose)(tab);
                if (answer == DialogResult.Cancel) return false;
                if (answer == DialogResult.Yes && tab.Pane.FilePath == null)
                {
                    tab.SetStatus("Not closed: Untitled has no file to save to yet.");
                    return false;
                }
                if (answer == DialogResult.Yes)
                {
                    try { tab.Pane.Save(); }
                    catch (Exception failed) when (failed is IOException || failed is UnauthorizedAccessException)
                    {
                        tab.SetStatus("Not closed: the file could not be saved. " + failed.Message);
                        return false;
                    }
                }
            }
            var page = (TabPage)tab.Parent;
            var index = _tabs.TabPages.IndexOf(page);
            _tabs.TabPages.Remove(page);
            page.Dispose();
            if (_tabs.TabCount == 0) AddTab(StarterText());
            else _tabs.SelectedIndex = Math.Min(index, _tabs.TabCount - 1);
            SaveSession();
            SyncBridges(); // a connection no tab shows any more stops its bridge
            TabFreed(); // a bridge run waiting for that tab opens a new one
            RefreshToolbar();
            return true;
        }

        DialogResult AskClose(ScriptTab tab)
        {
            if (tab.Pane.FilePath == null)
            {
                return MessageBox.Show(this, "Untitled has unsaved edits. Close it and lose them?", "Close tab", MessageBoxButtons.YesNo, MessageBoxIcon.Question,
                    MessageBoxDefaultButton.Button2) == DialogResult.Yes ? DialogResult.No : DialogResult.Cancel;
            }
            return MessageBox.Show(this, "Save your edits to " + Path.GetFileName(tab.Pane.FilePath) + " before closing its tab?", "Close tab", MessageBoxButtons.YesNoCancel,
                MessageBoxIcon.Question, MessageBoxDefaultButton.Button3);
        }

        /// <summary>A tab may be free now: a bridge run waiting for one tries again.</summary>
        internal void TabFreed() => _tabFreed.Set();

        /// <summary>The Policy tab's alias box of the tab shown, as the user sees and types in it.</summary>
        public TextBox AliasBox => Active.PolicyTab.AliasBox;

        public override void UpdateConnection(Microsoft.Xrm.Sdk.IOrganizationService newService, ConnectionDetail detail, string actionName, object parameter)
        {
            // An additional connection's service, which the base class doesn't keep: ConnectionDetailsUpdated, which it raises, takes it.
            if (actionName == AdditionalOrganization) _additionalService = newService;
            try { base.UpdateConnection(newService, detail, actionName, parameter); }
            finally { _additionalService = null; }
            // The main connection's id as XrmToolBox handed it over (spec 6.4, 11). An additional connection goes to
            // AdditionalConnectionDetails instead (ConnectionDetailsUpdated) and leaves it as it was.
            if (actionName == AdditionalOrganization || _connection.IsFake) return;
            _connection.Retarget(Service, ConnectionDetail);
            ShowLayerA(_connection);
        }

        // The action name XrmToolBox gives a connection asked for by AddAdditionalOrganization.
        const string AdditionalOrganization = "AdditionalOrganization";

        Microsoft.Xrm.Sdk.IOrganizationService _additionalService;

        // Spec 10.2: XrmToolBox added a connection to the tool. It gets its Layer A by the id of the ConnectionDetail handed over; the
        // tab that asked for it moves to it. XrmRun never removes one (it lasts while the tool is open), so no removal comes here.
        // XrmToolBox raises this on the UI thread, inside UpdateConnection.
        protected override void ConnectionDetailsUpdated(System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
        {
            foreach (var detail in e.NewItems?.OfType<ConnectionDetail>() ?? Enumerable.Empty<ConnectionDetail>())
            {
                // The main connection picked again in the Connect dialog: the tab goes to it, with no second entry.
                var connection = _connections.FirstOrDefault(c => !c.IsFake && c.Id == detail.ConnectionId);
                if (connection == null)
                {
                    connection = TabConnection.Additional(detail, _additionalService);
                    _connections.Add(connection);
                }
                ShowConnections();
                var asking = _addingFor;
                _addingFor = null;
                if (asking != null && !asking.IsDisposed) Retarget(asking, connection);
            }
        }

        /// <summary>
        /// The connection dropdown's Add a connection (spec 10.2): XrmToolBox's Connect dialog adds one to the tool, and the tab moves to
        /// it. With the self-test's fake service, the made-up Contoso UAT (alias uat) is added instead.
        /// </summary>
        internal void AddConnection(ScriptTab asking)
        {
            if (!UseFakeService)
            {
                _addingFor = asking;
                AddAdditionalOrganization();
                return;
            }
            var uat = _connections.FirstOrDefault(c => c.IsFake && c.Alias == TabConnection.FakeUatAlias);
            if (uat == null)
            {
                uat = TabConnection.FakeUat();
                _connections.Add(uat);
                ShowConnections();
            }
            Retarget(asking, uat);
        }

        /// <summary>
        /// Moves a tab to another connection (spec 10.2): never while it runs, and not where its file is already open in another tab
        /// (that tab is shown instead). The bridges follow: one per connection open in a tab with its switch on.
        /// </summary>
        internal void Retarget(ScriptTab tab, TabConnection to)
        {
            if (tab.Running || tab.Connection == to) return;
            var tabs = Tabs.ToList();
            var other = ScriptTabs.OpenElsewhere(tabs.Select(t => t.Entry).ToList(), tabs.IndexOf(tab), to.Key);
            if (other >= 0)
            {
                ShowTab(tabs[other]);
                tabs[other].SetStatus(Path.GetFileName(tab.Pane.FilePath) + " is already open on " + to + " in this tab.");
                return;
            }
            tab.MoveTo(to);
            SyncBridges();
            RefreshToolbar();
            TabFreed(); // a bridge run waiting for this tab looks for its tab again
        }

        // Every tab's dropdown lists the connections as they are now (an added one, an alias typed).
        void ShowConnections()
        {
            foreach (var tab in Tabs) tab.ShowConnections(_connections);
            ShowExplorer();
        }

        void SyncBridges()
        {
            foreach (var connection in _connections) SyncBridge(connection);
        }

        /// <summary>
        /// Shows the Layer A saved for this connection id (alias empty and the tag guessed if none yet) in the Policy tabs and the
        /// connection bars. The fake service keeps its own.
        /// </summary>
        public void ShowLayerAFor(Guid connectionId)
        {
            if (_connection.IsFake) return;
            _connection.LoadLayerA(connectionId);
            ShowLayerA(_connection);
        }

        // Every tab on the connection shows its Layer A as it is now; the dropdowns name it by its alias; its bridge follows.
        void ShowLayerA(TabConnection connection)
        {
            foreach (var tab in Tabs.Where(t => t.Connection == connection)) tab.ShowLayerA();
            ShowConnections();
            SyncBridge(connection);
        }

        // Saved as the user types, so a run started right after uses it and a restart keeps it. The TargetEnv bars of the tabs on the
        // connection follow at once; the dropdowns and the bridge once typing stops.
        internal void SaveAlias(TabConnection connection, string alias)
        {
            if (!connection.SaveAlias(alias)) return;
            foreach (var tab in Tabs.Where(t => t.Connection == connection)) tab.ShowMismatchBar();
            _aliasTimer.Stop();
            _aliasTimer.Start();
        }

        // Spec 11: each Policy or APIs tab edit is saved at once. The other tabs on the connection show it; the bridge follows.
        internal void SavePolicy(TabConnection connection, LayerAPolicy policy, ScriptTab from)
        {
            connection.SavePolicy(policy);
            foreach (var tab in Tabs.Where(t => t.Connection == connection))
            {
                if (tab == from) tab.ShowPolicyElsewhere(policy);
                else tab.ShowLayerA();
            }
            ShowExplorer(); // the tag's colour
            SyncBridge(connection);
        }

        // Spec 10.5: the connection's Custom APIs, read by one tab, show in every tab on it.
        internal void ShowCustomApis(TabConnection connection, CustomApiList list)
        {
            foreach (var tab in Tabs.Where(t => t.Connection == connection)) tab.ShowCustomApis(list);
        }

        /// <summary>The Layer A policy of the shown tab's connection (<see cref="TabConnection.Policy"/>).</summary>
        public LayerAPolicy CurrentPolicy() => Active.Connection.Policy();

        /// <summary>Sets the policy of the shown tab's fake connection (self-test); null puts back its confirmed default one.</summary>
        internal LayerAPolicy FakePolicy
        {
            set
            {
                var connection = Active.Connection;
                connection.SetFakePolicy(value);
                ShowLayerA(connection);
            }
        }

        // Spec 10.6: one read of the connection's users, off the UI thread; then the Params tabs name the type=user consts.
        internal Task LoadUsersAsync(TabConnection connection, ScriptTab asking)
        {
            var service = connection.UserSource;
            if (service == null) return Task.CompletedTask;
            return connection.UsersLoading ?? (connection.UsersLoading = Load());
            async Task Load()
            {
                try
                {
                    var users = await Task.Run(() => ScriptHost.LoadUsers(service));
                    // The connection changed meanwhile: these users belong to the previous one.
                    if (service != connection.UserSource) return;
                    connection.Users = users;
                    foreach (var tab in Tabs.Where(t => t.Connection == connection)) tab.UsersLoaded();
                }
                catch (Exception ex)
                {
                    if (service != connection.UserSource) return;
                    connection.UsersLoading = null; // the next pick tries again
                    if (!asking.IsDisposed) asking.SetStatus("Could not load the users: " + ex.Message);
                }
            }
        }

        // Spec 8.1: the bridge follows the connection, its alias and its Policy tab switch. It starts when they allow it and stops
        // when they no longer do (switch off, alias or connection changed); a request already being served goes on.
        // The old bridge stops off the UI thread; a new one starts once the alias is free, unless a later change came meanwhile.
        async void SyncBridge(TabConnection connection)
        {
            var sync = ++connection.BridgeSync;
            var policy = connection.Policy();
            var alias = connection.Alias.Trim();
            string problem = null, serves = null;
            // Spec 8.1: only a connection open in a tab serves.
            var open = Tabs.Any(t => t.Connection == connection);
            if (open && BridgeStatus.SwitchedOn(connection.IsFake || connection.Id != null, policy))
            {
                problem = BridgeStatus.Problem(alias, policy);
                serves = string.Join("|", alias, connection.Name, connection.Url, policy.Enforced(out _).Tag);
            }
            if (problem == null && serves != null && serves == connection.BridgeServes) return; // already serving that
            var stopping = StopBridge(connection);
            connection.BridgeProblem = problem;
            ShowBridgeState(connection);
            if (problem != null || serves == null) return;
            await stopping;
            if (sync != connection.BridgeSync || IsDisposed) return;
            BridgeServer bridge = null;
            bridge = new BridgeServer(alias, connection.Name, connection.Url, policy.Enforced(out _).Tag, BridgeServer.DefaultDiscoveryFolder, () => _settings?.RepoRoot,
                (request, channel) => AnswerBridge(connection, bridge, alias, request, channel));
            problem = bridge.Start();
            if (problem == null) { connection.Bridge = bridge; connection.BridgeServes = serves; }
            connection.BridgeProblem = problem;
            ShowBridgeState(connection);
        }

        // The toolbar shows the bridge of the shown tab's connection: its dot, and its pipe or the bridge runs in progress on it. Left
        // as it is when nothing it shows changed, so a tab's edits and runs don't repaint it.
        void ShowBridgeState(TabConnection connection)
        {
            if (_tabs.TabCount == 0 || Active.Connection != connection) return;
            var problem = connection.BridgeProblem;
            var pipe = connection.Bridge?.PipePath;
            // Spec 10.1: a bridge run of a scenario is named with it.
            var runs = BridgeRunTabs(connection).Select(t => t.BridgeRunLabel).ToList();
            var stopped = connection.StoppedAgentRuns.Select(s => s.File).ToList();
            // The self-test's agentend break mode shows the state as before: off with the switch, and no stopped run.
            if (SelfTest.BreakAgentEnd)
            {
                if (pipe == null) runs.Clear();
                stopped.Clear();
            }
            var indicator = BridgeStatus.Indicator(pipe, runs.Count, stopped.Count);
            var text = BridgeStatus.ToolbarText(pipe, problem, runs, stopped);
            var color = indicator == BridgeIndicator.AgentRunning ? TagColors.Of(connection.Policy().Enforced(out _).Tag) : System.Drawing.Color.Empty;
            if (indicator == _shownIndicator && color == _shownDotColor && text == _bridgeState.Text) return;
            // A link to the run's tab (or a menu of them) while an agent runs or a stopped one is still to be seen.
            var link = indicator == BridgeIndicator.AgentRunning || indicator == BridgeIndicator.AgentRunStopped;
            if (link && _linkFont == null) _linkFont = new System.Drawing.Font(_toolbar.Font, System.Drawing.FontStyle.Underline);
            _bridgeState.Image = BridgeDots.Of(indicator, color, _toolbar.DeviceDpi);
            _bridgeState.Font = link ? _linkFont : _toolbar.Font;
            _bridgeState.ForeColor = link ? System.Drawing.SystemColors.HotTrack : _toolbar.ForeColor;
            _bridgeState.Text = text;
            _bridgeState.ToolTipText = BridgeStatus.ToolbarTip(pipe, problem, runs, stopped);
            _shownIndicator = indicator;
            _shownDotColor = color;
            if (SelfTest.Active) BridgeStatesShown.Add(text);
        }

        // The tabs with a bridge run in progress on that connection, in tab order. The self-test's bridgedot break mode counts only
        // the tab shown.
        List<ScriptTab> BridgeRunTabs(TabConnection connection) =>
            Tabs.Where(t => t.Connection == connection && t.BridgeRunFile != null && (!SelfTest.BreakBridgeDot || t == Active)).ToList();

        // Spec 10.1: a click on the state shows the bridge run's tab, or lists the bridge runs to pick one; on a stopped agent run, it
        // clears the warning and shows that run's tab, or lists them; otherwise the Policy tab, where the switch is.
        void OnBridgeStateClick()
        {
            var connection = Active.Connection;
            var runs = BridgeRunTabs(connection).Select(t => (t.BridgeRunFile, t)).ToList();
            var stopped = connection.StoppedAgentRuns.ToList();
            var indicator = BridgeStatus.Indicator(connection.Bridge?.PipePath, runs.Count, stopped.Count);
            if (indicator == BridgeIndicator.AgentRunStopped)
            {
                connection.StoppedAgentRuns.Clear();
                ShowBridgeState(connection);
                // Newest first, as the toolbar named the newest.
                stopped.Reverse();
                ShowRunTabs(stopped, connection);
            }
            else if (indicator == BridgeIndicator.AgentRunning) ShowRunTabs(runs, connection);
            else
            {
                UnfoldSidePane();
                Active.SelectSideTab("Policy");
            }
        }

        // Shows the one run's tab, or a menu of the runs' files, each showing its tab (the file's tab on the connection when the run's
        // tab was closed since).
        void ShowRunTabs(List<(string File, ScriptTab Tab)> runs, TabConnection connection)
        {
            void Show((string File, ScriptTab Tab) run)
            {
                var tab = !run.Tab.IsDisposed ? run.Tab : TabOf(run.File, connection);
                if (tab != null) ShowTab(tab);
            }
            if (runs.Count == 1)
            {
                Show(runs[0]);
                return;
            }
            _bridgeRunsMenu.Items.Clear();
            foreach (var run in runs)
            {
                var item = new ToolStripMenuItem(Path.GetFileName(run.File)) { ToolTipText = run.File };
                item.Click += (s, e) => Show(run);
                _bridgeRunsMenu.Items.Add(item);
            }
            var bounds = _bridgeState.Bounds;
            _bridgeRunsMenu.Show(_toolbar, new System.Drawing.Point(bounds.Left, bounds.Bottom));
        }

        /// <summary>Each text the toolbar's bridge state took, in order (self-test only; empty otherwise).</summary>
        internal readonly List<string> BridgeStatesShown = new List<string>();

        /// <summary>The toolbar's bridge state button (self-test).</summary>
        internal ToolStripButton BridgeStateButton => _bridgeState;

        /// <summary>The menu a click on the state opens with several bridge runs (self-test).</summary>
        internal ContextMenuStrip BridgeRunsMenu => _bridgeRunsMenu;

        /// <summary>The bridge state's tooltip, as shown (self-test).</summary>
        internal string BridgeStateTip => _bridgeState.ToolTipText;

        /// <summary>The toolbar's bridge dot, as shown (self-test).</summary>
        internal BridgeIndicator BridgeIndicatorShown => _shownIndicator;

        /// <summary>The colour of the toolbar's bridge dot while an agent runs; empty otherwise (self-test).</summary>
        internal System.Drawing.Color BridgeDotColor => _shownDotColor;

        /// <summary>
        /// Closes the bridges: each refuses new requests at once; the pipes close, the discovery files go and the aliases are free once
        /// the task is done.
        /// </summary>
        internal Task StopBridge() => Task.WhenAll(_connections.ToList().Select(StopBridge));

        static Task StopBridge(TabConnection connection)
        {
            var bridge = connection.Bridge;
            connection.Bridge = null;
            connection.BridgeServes = null;
            if (bridge != null) connection.BridgeStopping = bridge.StopAsync();
            return connection.BridgeStopping;
        }

        // Closing XrmToolBox with the tool open, or the tool's tab: tabs with unsaved edits ask first (else XrmToolBox's own question
        // about closing the tab, when it asks one); then the open files are saved for the next session, and the bridge goes first
        // (Dispose does it again, at no cost).
        public override void ClosingPlugin(PluginCloseInfo info)
        {
            if (Tabs.Any(t => t.Pane.IsDirty)) info.Cancel = !AskBeforeClose(info);
            else base.ClosingPlugin(info);
            if (info.Cancel) return;
            SaveSession();
            StopBridge();
        }

        /// <summary>
        /// Answers the unsaved tabs question in place of the user (self-test); null shows it. Gets the tabs' files (null for Untitled)
        /// and whether Cancel is offered; returns Yes (Save all), No (Discard) or Cancel.
        /// </summary>
        internal Func<IReadOnlyList<string>, bool, DialogResult> AnswerUnsavedTabs { get; set; }

        /// <summary>
        /// Spec 10.4: the tool closes with tabs holding unsaved edits; asks once, listing them. Save all saves each (Untitled asks for a
        /// file), Discard drops the edits, Cancel keeps the tool open. XrmToolBox honours a cancel only when the tool's own tab closes
        /// (its close box, a middle click, Ctrl+W, the tool itself); when XrmToolBox closes, or closes all its tabs, it goes on whatever
        /// the tool says, so Cancel isn't offered then. True when the tool may close.
        /// </summary>
        internal bool AskBeforeClose(PluginCloseInfo info)
        {
            var dirty = Tabs.Where(t => t.Pane.IsDirty).ToList();
            if (dirty.Count == 0) return true;
            var canCancel = info.FormReason == CloseReason.None && info.ToolBoxReason != ToolBoxCloseReason.CloseAll && info.ToolBoxReason != ToolBoxCloseReason.CloseAllExceptActive;
            var files = dirty.Select(t => t.Pane.FilePath).ToList();
            var answer = AnswerUnsavedTabs != null ? AnswerUnsavedTabs(files, canCancel) : AskUnsavedTabs(files, canCancel);
            if (answer == DialogResult.Cancel && canCancel) return false;
            if (answer != DialogResult.Yes) return true;
            foreach (var tab in dirty)
            {
                if (!Save(tab) && canCancel)
                {
                    ShowTab(tab);
                    return false; // its status line says why
                }
            }
            return true;
        }

        DialogResult AskUnsavedTabs(IReadOnlyList<string> files, bool canCancel)
        {
            using (var dialog = new UnsavedTabsDialog(files, canCancel)) return dialog.ShowDialog(this);
        }

        /// <summary>The toolbar's bridge state, as shown.</summary>
        internal string BridgeStateText => _bridgeState.Text;

        // Called on the bridge's client thread, never the UI thread. Spec 6.1: a validate reads the file from disk and runs the code
        // guard unless the Policy tab's Unrestricted code is on, then checks the host consts against the Bridge switches; the log of
        // the tab showing the file (else the tab shown) gets one [bridge] line for it. A run is BridgeRun's.
        string AnswerBridge(TabConnection connection, BridgeServer bridge, string alias, BridgeRequest request, BridgeChannel channel)
        {
            if (request.Command == BridgeCommand.Run) return BridgeRun(connection, bridge, alias, request, channel);
            // The policy, repo and scripts folders as they are now, read on the UI thread: a switch changed since the bridge started counts.
            var now = FromUiThread(() => Tuple.Create(connection.Name, connection.Policy().Enforced(out _), RepoRoot, _settings.ScriptsFolder));
            if (now == null) return BridgeResponse.RefusedResult(alias, request.Path, UiBusy);
            var result = ScriptHost.ValidateFile(request.Path, alias, now.Item1, now.Item2, now.Item3, now.Item4, channel.Log, out var summary);
            AppendBridgeLine(() => TabShowing(request.Path, connection), "Validate · " + request.Path + " · " + summary);
            return result;
        }

        const string UiBusy = "XrmRun didn't answer within 10 s: its window is closed or busy. Retry.";
        // Spec 8.2: the client closed the pipe in the middle of its run.
        const string ClientLeft = "The agent's client closed the connection.";

        // Spec 6.2, 8.2, 8.5: a bridge run reads the file from disk and runs it in the tab showing that file on the bridge's connection,
        // else in the untouched starter tab, else in a new tab opened on it, as mode Bridge. A busy tab makes the request wait (one line says so) until its run ends or the
        // client gives up. The client leaving mid-run cancels the run at its next safe point. Returns the run.json the result carries.
        string BridgeRun(TabConnection connection, BridgeServer bridge, string alias, BridgeRequest request, BridgeChannel channel)
        {
            var source = ScriptHost.ReadBridgeFile(request.Path, alias, out var refusal, out var problem);
            if (source == null)
            {
                AppendBridgeLine(() => TabShowing(request.Path, connection), problem);
                return refusal;
            }
            var file = Path.GetFileName(request.Path);
            // The tab the request went to last; set on the UI thread, read here once FromUiThread returned.
            ScriptTab target = null;
            // No answer from the UI thread (closed, or busy past its wait) is a refusal too, so the wait ends; a busy tab answers null.
            BridgeStart TryStart()
            {
                var answer = FromUiThread(() => Tuple.Create(StartBridgeRun(connection, bridge, alias, request, source, channel, out target)));
                return answer == null ? BridgeStart.Refused(UiBusy) : answer.Item1;
            }
            var start = TabWait.Until(TryStart, _tabFreed.WaitHandle, channel.ClientGone, () =>
            {
                channel.Log(WaitingForTab);
                AppendBridgeLine(() => target, WaitingForTab + " Then " + file + " runs.");
            });
            if (start == null)
            {
                AppendBridgeLine(() => target, "The agent gave up waiting to run " + file + ".");
                return BridgeResponse.RefusedResult(alias, request.Path, ClientLeft);
            }
            if (start.Refusal != null) return BridgeResponse.RefusedResult(alias, request.Path, start.Refusal);
            var run = start.Request;
            if (request.AllScenarios) return BridgeSeries(start.Tab, run, request, source, channel);
            RunResult result = null;
            try
            {
                // Registered once the run holds the tab: a client that already left cancels it at once.
                using (channel.ClientGone.Register(() => start.Tab.OnBridgeClientGone(run.Cancel, ClientLeft)))
                    result = ScriptHost.Run(run);
                return result.RunJson;
            }
            finally { OnUiThread(() => start.Tab.EndRun(result, run.Cancel, run.ScriptPath)); }
        }

        // Spec 4.6: every scenario in turn, in the tab that took the first run, which stays locked until the series ends. Each run has
        // its own Cancel; the client leaving cancels the run in progress, which stops the series. Returns the series' summary.
        string BridgeSeries(ScriptTab tab, RunRequest first, BridgeRequest request, string source, BridgeChannel channel)
        {
            var current = first;
            SeriesResult series = null;
            RunRequest Next()
            {
                var next = FromUiThread(() => tab.NextBridgeRun(request.Path, request.Step, source, channel));
                if (next == null) return null;
                System.Threading.Volatile.Write(ref current, next);
                // A client that left between two runs: the next one stops at its first safe point.
                if (channel.ClientGone.IsCancellationRequested) tab.OnBridgeClientGone(next.Cancel, ClientLeft);
                return next;
            }
            try
            {
                using (channel.ClientGone.Register(() => tab.OnBridgeClientGone(System.Threading.Volatile.Read(ref current).Cancel, ClientLeft)))
                    series = ScriptHost.RunSeries(first, Next);
                return series.ToJson();
            }
            finally { OnUiThread(() => tab.EndBridgeSeries(series, current.Cancel, first.ScriptPath)); }
        }

        const string WaitingForTab = "Waiting for the current run in XrmRun to end.";

        // The tab's answer to a bridge run: the run it took, or why it refuses it.
        sealed class BridgeStart
        {
            public RunRequest Request { get; private set; }
            public ScriptTab Tab { get; private set; }
            public string Refusal { get; private set; }
            public static BridgeStart Taken(RunRequest request, ScriptTab tab) => new BridgeStart { Request = request, Tab = tab };
            public static BridgeStart Refused(string why) => new BridgeStart { Refusal = why };
        }

        // On the UI thread: the tab of the file on the bridge's connection (opened now if none) takes the bridge run, or null while it
        // is busy (a run, Reset state) or the Settings window is open. A bridge that stopped since it took the request (its switch,
        // alias or connection changed) refuses it.
        BridgeStart StartBridgeRun(TabConnection connection, BridgeServer bridge, string alias, BridgeRequest request, string source, BridgeChannel channel, out ScriptTab target)
        {
            target = null;
            if (connection.Bridge != bridge) return BridgeStart.Refused(BridgeServer.Stopped(alias));
            if (_settingsOpen)
            {
                _tabFreed.Reset();
                return null;
            }
            var tabs = Tabs;
            var choice = ScriptTabs.ForBridgeRun(tabs.Select(t => t.Entry).ToList(), _tabs.SelectedIndex, request.Path, connection.Key);
            // The self-test's tabroute break mode runs every bridge run in the tab shown.
            if (SelfTest.BreakTabRoute) target = Active;
            else if (choice.Kind == TabChoiceKind.Existing) target = tabs[choice.Index];
            else
            {
                target = choice.Kind == TabChoiceKind.Starter ? tabs[choice.Index] : AddTab(null, connection);
                try { target.Open(request.Path); }
                catch (Exception failed) when (failed is IOException || failed is UnauthorizedAccessException)
                {
                    if (choice.Kind == TabChoiceKind.New) CloseTab(target);
                    target = null;
                    return BridgeStart.Refused("XrmRun can't open " + request.Path + " in a tab: " + failed.Message);
                }
                SaveSession();
            }
            // A request waiting for a busy tab brings nothing to the front at each retry; the tab comes forward once the run starts.
            if (target.Running)
            {
                _tabFreed.Reset();
                return null;
            }
            if (choice.BringToFront) ShowTab(target);
            return BridgeStart.Taken(target.StartBridgeRun(request.Path, request.Step, request.Scenario, request.AllScenarios, source, channel), target);
        }

        // The tab showing that file on the connection, else the tab shown.
        ScriptTab TabShowing(string path, TabConnection connection) => TabOf(path, connection) ?? Active;

        // The tab showing that file on the connection (any connection when null); null when none.
        ScriptTab TabOf(string path, TabConnection connection)
        {
            var tabs = Tabs;
            var index = ScriptTabs.IndexOf(tabs.Select(t => t.Entry).ToList(), path, connection?.Key);
            return index < 0 ? null : tabs[index];
        }

        // One line about the bridge in a tab's log (the tab shown when that one closed), from any thread.
        void AppendBridgeLine(Func<ScriptTab> tab, string line) => OnUiThread(() =>
        {
            var to = tab();
            if (to == null || to.IsDisposed) to = Active;
            to.AppendLine(BridgeResponse.LogPrefix + line);
        });

        /// <summary>
        /// Answers the approval dialog in place of the user (self-test); null shows it. Called on the UI thread with the dialog not
        /// shown: approve or refuse it, or return its <see cref="ApprovalDialog.Done"/> to leave it unanswered until the run withdraws it.
        /// </summary>
        internal Func<ApprovalDialog, Task> AnswerApprovalDialog { get; set; }

        // Spec 7.3: called on the run's thread, which waits for the answer, a Cancel or the timeout, and cancels withdrawn once it no
        // longer waits. The dialog opens on the UI thread, which the run never blocks. A closed tool answers Refuse, at once even for a
        // question queued for the UI thread but not shown yet when it closed (see OnHandleDestroyed).
        internal Task<bool> AskApproval(ApprovalRequest question, System.Threading.CancellationToken withdrawn)
        {
            var answer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_unanswered)
            {
                if (_closedForQuestions || !IsHandleCreated) answer.TrySetResult(false);
                else _unanswered.Add(answer);
            }
            if (answer.Task.IsCompleted) return answer.Task;
            answer.Task.ContinueWith(_ => { lock (_unanswered) _unanswered.Remove(answer); }, TaskScheduler.Default);
            try { BeginInvoke((Action)(() => ShowApproval(question, withdrawn, answer))); }
            catch (InvalidOperationException) { answer.TrySetResult(false); } // the tool was closed meanwhile
            return answer.Task;
        }

        // The approval questions asked and not answered yet (under their own lock: run threads add them), and the dialogs shown for
        // them (UI thread only); no new question once the tool closed. A handle recreated (not a close) keeps them as they are.
        readonly List<TaskCompletionSource<bool>> _unanswered = new List<TaskCompletionSource<bool>>();
        readonly List<ApprovalDialog> _shownApprovals = new List<ApprovalDialog>();
        bool _closedForQuestions;

        // The tool closed (its tab, or XrmToolBox): every question not answered yet is refused now, shown or still queued for the UI
        // thread (that message never runs once the window is gone), so no run waits for the 10-minute timeout. The self-test's
        // closingapproval break mode leaves them waiting.
        protected override void OnHandleDestroyed(EventArgs e)
        {
            if (!RecreatingHandle && !SelfTest.BreakClosingApproval)
            {
                foreach (var dialog in _shownApprovals.ToList()) dialog.Withdraw();
                List<TaskCompletionSource<bool>> unanswered;
                lock (_unanswered)
                {
                    _closedForQuestions = true;
                    unanswered = _unanswered.ToList();
                }
                foreach (var answer in unanswered) answer.TrySetResult(false);
            }
            base.OnHandleDestroyed(e);
        }

        async void ShowApproval(ApprovalRequest question, System.Threading.CancellationToken withdrawn, TaskCompletionSource<bool> answer)
        {
            try
            {
                if (withdrawn.IsCancellationRequested || answer.Task.IsCompleted) return;
                using (var dialog = new ApprovalDialog(question))
                using (withdrawn.Register(() => OnUiThread(dialog.Withdraw)))
                {
                    _shownApprovals.Add(dialog);
                    try
                    {
                        if (AnswerApprovalDialog != null) await AnswerApprovalDialog(dialog);
                        else
                        {
                            // Not modal: the tab's Cancel button stays usable while the run waits; the dialog stays above XrmToolBox.
                            dialog.Show(FindForm());
                            await dialog.Done;
                        }
                    }
                    finally { _shownApprovals.Remove(dialog); }
                    answer.TrySetResult(dialog.Approved);
                }
            }
            catch (Exception failed) // nothing may escape an async void on the UI thread: the run gets a refusal
            {
                Active.SetStatus("Approval dialog failed: " + failed.GetType().Name + ": " + failed.Message);
            }
            finally { answer.TrySetResult(false); }
        }

        static readonly TimeSpan UiReadWait = TimeSpan.FromSeconds(10);

        // Reads (or changes) the tool's state on the UI thread for a bridge thread, which waits for it (the UI thread never waits on the
        // bridge). Null when the tool is closed, or busy past the wait: then <paramref name="read"/> never runs, so a bridge run the
        // bridge thread gave up on can't lock a tab later; once it has started, its answer is awaited whatever the wait.
        internal T FromUiThread<T>(Func<T> read) where T : class
        {
            if (!IsHandleCreated) return null;
            var done = new TaskCompletionSource<T>();
            var state = 0; // 0 waiting, 1 taken by the UI thread, 2 given up by the bridge thread
            try
            {
                BeginInvoke((Action)(() =>
                {
                    if (System.Threading.Interlocked.CompareExchange(ref state, 1, 0) != 0) return;
                    try { done.SetResult(read()); }
                    catch (Exception failed) { done.SetException(failed); } // handed to the bridge thread, which answers with it
                }));
            }
            catch (InvalidOperationException) { return null; } // the tool was closed meanwhile
            if (!done.Task.Wait(UiReadWait) && System.Threading.Interlocked.CompareExchange(ref state, 2, 0) == 0) return null;
            return done.Task.GetAwaiter().GetResult();
        }

        /// <summary>Posts to the UI thread from another thread; nothing once the tool is closed.</summary>
        internal void OnUiThread(Action action)
        {
            if (!IsHandleCreated) return;
            try { BeginInvoke(action); }
            catch (InvalidOperationException) { } // the tool was closed meanwhile
        }

        // Spec 8.1: closing the tool closes its bridge and deletes the discovery file.
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                StopBridge();
                _aliasTimer.Dispose();
                _bridgeRunsMenu.Dispose();
                _paneTips.Dispose();
                _settingsDialog?.Dispose();
            }
            base.Dispose(disposing);
            if (disposing) _linkFont?.Dispose(); // once the toolbar that used it is gone
        }

        void OpenWithDialog()
        {
            using (var dialog = new OpenFileDialog { Filter = "C# scripts (*.cs)|*.cs|All files (*.*)|*.*", Title = "Open a script" })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                try { OpenFile(dialog.FileName); }
                catch (Exception failed) when (failed is IOException || failed is UnauthorizedAccessException)
                {
                    Active.SetStatus("Could not open " + dialog.FileName + ": " + failed.Message);
                }
            }
        }

        /// <summary>
        /// Opens a script file (spec 10.4): shows its tab if it is open, else loads it into the untouched starter tab or a new tab, and
        /// shows that tab. Ctrl+S then saves back to it.
        /// </summary>
        public void OpenFile(string path)
        {
            var tabs = Tabs;
            var choice = ScriptTabs.ForOpen(tabs.Select(t => t.Entry).ToList(), _tabs.SelectedIndex, path);
            var tab = choice.Kind == TabChoiceKind.New ? AddTab(null) : tabs[choice.Index];
            if (choice.Kind != TabChoiceKind.Existing)
            {
                try { tab.Open(path); }
                catch when (choice.Kind == TabChoiceKind.New)
                {
                    CloseTab(tab);
                    throw;
                }
                SaveSession();
            }
            ShowTab(tab);
        }

        /// <summary>
        /// Picks the file New or Save As writes, in place of the user (self-test); null shows the save dialog. Gets the dialog's title and
        /// the path it suggests; returns the path picked, or null when cancelled.
        /// </summary>
        internal Func<string, string, string> PickScriptPath { get; set; }

        string AskScriptPath(string title, string suggested)
        {
            using (var dialog = new SaveFileDialog
            {
                Title = title, Filter = "C# scripts (*.cs)|*.cs", DefaultExt = "cs", AddExtension = true,
                InitialDirectory = Path.GetDirectoryName(suggested), FileName = Path.GetFileName(suggested)
            })
            {
                return dialog.ShowDialog(this) == DialogResult.OK ? dialog.FileName : null;
            }
        }

        // A repo folder to put scripts in: the one set, else the one picked now. False when none.
        bool HasRepoFolder(ScriptTab asking) => (!string.IsNullOrEmpty(RepoRoot) && Directory.Exists(RepoRoot)) || PickRepoRoot(asking);

        /// <summary>
        /// The toolbar's New (spec 10.4): asks the file name and folder inside the repo folder, writes the template there (the
        /// standard @host block aimed at the Settings window's TargetEnv of a new script, one [Step], an empty [Cleanup]; ScriptName
        /// = file name) and opens it, in the untouched starter tab or a new tab. An existing file is never written over.
        /// </summary>
        internal void NewScript()
        {
            var asking = Active;
            if (!HasRepoFolder(asking))
            {
                asking.SetStatus("No script created: pick the repo folder first.");
                return;
            }
            var path = (PickScriptPath ?? AskScriptPath)("New script", ScriptHost.SuggestNewScriptPath(RepoRoot, _settings.ScriptsFolder, Active.Pane.FilePath));
            if (path == null) return;
            var refused = ScriptHost.CheckScriptPath(RepoRoot, path, mustBeNew: true);
            if (refused != null)
            {
                asking.SetStatus("No script created. " + refused);
                return;
            }
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                ScriptFile.Write(path, ScriptHost.NewScript(path, _settings.NewScriptTargetEnv), false);
                OpenFile(path);
                TabOf(path, null)?.SetStatus("Created " + path);
            }
            catch (Exception failed) when (failed is IOException || failed is UnauthorizedAccessException)
            {
                asking.SetStatus("Could not create " + path + ": " + failed.Message);
            }
        }

        /// <summary>
        /// The toolbar's Save (and Ctrl+S): writes the tab's buffer to its file; a buffer with no file asks for one (Save As). True when
        /// it was saved; else the tab's status line says why.
        /// </summary>
        internal bool Save(ScriptTab tab)
        {
            if (tab.Pane.FilePath == null) return SaveAs(tab);
            if (tab.Running) return NotWhileRunning(tab);
            try
            {
                tab.Pane.Save();
                return true;
            }
            catch (Exception failed) when (failed is IOException || failed is UnauthorizedAccessException)
            {
                tab.SetStatus("Not saved: " + failed.Message);
                return false;
            }
        }

        /// <summary>
        /// The toolbar's Save As (spec 10.4): writes the tab's buffer to another file inside the repo folder, and the tab follows that
        /// file (its header, Ctrl+S, outside changes, the session, the Explorer). A ScriptName that held the old file name takes the new
        /// one. Not while the tab runs, nor onto a file open in another tab on its connection. True when it was saved.
        /// </summary>
        internal bool SaveAs(ScriptTab tab)
        {
            if (tab.Running) return NotWhileRunning(tab);
            if (!HasRepoFolder(tab))
            {
                tab.SetStatus("Not saved: pick the repo folder first.");
                return false;
            }
            var old = tab.Pane.FilePath;
            var path = (PickScriptPath ?? AskScriptPath)("Save As", ScriptHost.SuggestSaveAsPath(RepoRoot, _settings.ScriptsFolder, old, Active.Pane.FilePath));
            if (path == null) return false;
            if (ScriptTabs.SamePath(path, old)) return Save(tab);
            var refused = ScriptHost.CheckScriptPath(RepoRoot, path);
            var tabs = Tabs.ToList();
            if (refused == null) refused = ScriptTabs.RefuseSaveAs(tabs.Select(t => t.Entry).ToList(), tabs.IndexOf(tab), path);
            if (refused != null)
            {
                tab.SetStatus("Not saved. " + refused);
                return false;
            }
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                tab.Pane.SaveAs(path, ScriptHost.FollowScriptName(tab.Pane.Editor.Text, old, path));
            }
            catch (Exception failed) when (failed is IOException || failed is UnauthorizedAccessException)
            {
                tab.SetStatus("Not saved: " + failed.Message);
                return false;
            }
            TabChanged(tab);
            SaveSession();
            ShowExplorer();
            return true;
        }

        // Spec 8.5: the tab's file stays as it is while it runs.
        static bool NotWhileRunning(ScriptTab tab)
        {
            tab.SetStatus("Not saved: this tab has a run in progress.");
            return false;
        }

        /// <summary>
        /// Reopens the files of the last session that still exist (spec 10.4), clean, on the main connection, and shows the tab that
        /// was shown. A file that can't be read is left out.
        /// </summary>
        internal void RestoreSession()
        {
            var shown = _settings.ShownScript;
            _restoring = true;
            try
            {
                foreach (var path in ScriptTabs.SessionToRestore(_settings.OpenScripts, File.Exists))
                {
                    try { OpenFile(path); }
                    catch (Exception failed) when (failed is IOException || failed is UnauthorizedAccessException) { } // gone or locked since: left out
                }
            }
            finally { _restoring = false; }
            var again = TabOf(shown, null);
            if (again != null) ShowTab(again);
        }

        // While the last session's files reopen, the session they come from is not saved over.
        bool _restoring;

        // Spec 10.4, 11: the files of the open tabs, in their order, and the one shown, saved on top of what another XrmRun tab may
        // have saved since, for the next session.
        void SaveSession()
        {
            if (_restoring) return;
            ReloadSettings();
            _settings.OpenScripts = Tabs.Select(t => t.Pane.FilePath).Where(p => p != null).ToList();
            _settings.ShownScript = _tabs.TabCount == 0 ? null : Active.Pane.FilePath;
            SaveSettings();
        }

        // The first run asks for the repo folder when none is set; the Settings window changes it.
        internal bool PickRepoRoot(ScriptTab asking)
        {
            var picked = AskRepoRoot();
            if (picked == null) return false;
            _settings = LoadSettings(); // saves on top of what another XrmRun tab may have saved since
            RepoRoot = picked;
            SaveSettings();
            asking.SetStatus("Repo folder: " + RepoRoot);
            return true;
        }

        string AskRepoRoot()
        {
            var file = Active.Pane.FilePath;
            using (var dialog = new FolderBrowserDialog
            {
                Description = "Pick the repo folder that holds your scripts. Each run is saved in .xrmrun\\runs inside it.",
                SelectedPath = RepoRoot ?? (file != null ? Path.GetDirectoryName(file) : "")
            })
            {
                return dialog.ShowDialog(this) == DialogResult.OK ? dialog.SelectedPath : null;
            }
        }

        // Spec 10.3: the folder the Explorer shows, picked inside the repo folder.
        string AskScriptsRoot(string current)
        {
            using (var dialog = new FolderBrowserDialog { Description = "Pick the folder the Explorer shows. It must be inside the repo folder.", SelectedPath = current ?? RepoRoot ?? "" })
            {
                return dialog.ShowDialog(this) == DialogResult.OK ? dialog.SelectedPath : null;
            }
        }

        static XrmRunSettings LoadSettings() =>
            SettingsManager.Instance.TryLoad(typeof(XrmRunPlugin), out XrmRunSettings settings) && settings != null ? settings : new XrmRunSettings();

        /// <summary>
        /// The settings saved last (another XrmRun tab may have changed them since), with this tool's repo and scripts folders (spec 11).
        /// </summary>
        internal XrmRunSettings ReloadSettings()
        {
            var repoRoot = RepoRoot;
            var scriptsRoot = _settings.ScriptsRoot;
            _settings = LoadSettings();
            if (!string.IsNullOrEmpty(repoRoot))
            {
                _settings.RepoRoot = repoRoot;
                _settings.ScriptsRoot = scriptsRoot;
            }
            return _settings;
        }

        internal void SaveSettings() => SettingsManager.Instance.Save(typeof(XrmRunPlugin), _settings);

        /// <summary>The user's settings as this tool holds them (self-test).</summary>
        internal XrmRunSettings Settings => _settings;

        // The starter buffer: a script aimed at the TargetEnv the Settings window gives new scripts.
        string StarterText()
        {
            var rewrite = ScriptHost.RewriteConst(StarterScript, "TargetEnv", _settings.NewScriptTargetEnv ?? string.Empty);
            return rewrite.Error == null ? rewrite.Source : StarterScript;
        }

        /// <summary>
        /// Answers the Settings window in place of the user (self-test); null shows it. Called on the UI thread with the window built
        /// and not shown: change what the user would, then return.
        /// </summary>
        internal Func<SettingsDialog, Task> AnswerSettingsDialog { get; set; }

        /// <summary>
        /// Spec 8.3, 11: the agent CLI and the files beside it, in the tool's private folder: the folder XrmRun.Abstractions.dll was
        /// loaded from (Plugins\XrmRun\, ADR-0001), never a fixed path. The self-test's agentpaths mode takes XrmRun.dll's folder instead.
        /// </summary>
        internal static AgentSetup InstalledAgentSetup() =>
            new AgentSetup(Path.GetDirectoryName((SelfTest.BreakAgentPaths ? typeof(XrmRunPlugin) : typeof(IScript)).Assembly.Location));

        static Task _downloadMarksRemoved;
        static readonly object DownloadMarksGate = new object();

        /// <summary>
        /// Spec 8.3: the download mark taken off the files of the cli folder, once per XrmToolBox session (the first XrmRun tab opened;
        /// a new version starts a new session), on a thread-pool thread. A file whose mark stays is a debug trace note, never an error
        /// shown. The self-test waits on the task; its downloadmark mode skips the work.
        /// </summary>
        internal static Task RemoveDownloadMarksOnce()
        {
            lock (DownloadMarksGate)
            {
                if (_downloadMarksRemoved != null) return _downloadMarksRemoved;
                var cli = Path.Combine(Path.GetDirectoryName(typeof(IScript).Assembly.Location), AgentSetup.CliFolder);
                return _downloadMarksRemoved = SelfTest.BreakDownloadMark ? Task.CompletedTask : Task.Run(() =>
                {
                    try
                    {
                        foreach (var failed in ScriptHost.RemoveDownloadMarks(cli).Failed) DebugTraces.Note("download mark left: " + failed);
                    }
                    catch (Exception e) { DebugTraces.Note("download marks not checked: " + e.Message); }
                });
            }
        }

        /// <summary>
        /// Opens the Settings window (toolbar Settings button). It starts from the settings saved last, as another XrmRun tab may have
        /// changed them, with this tool's repo folder. Each change is saved at once and applies to every editor now, to runs from the
        /// next one. Locked while the tab shown has a run in progress.
        /// </summary>
        internal async Task OpenSettingsAsync()
        {
            if (Active.Running || _settingsOpen) return;
            // Spec 10.10: from the click to the window shown, its first paint included.
            var opening = Stopwatch.StartNew();
            ReloadSettings();
            _settingsOpen = true; // no second window, and no run from the toolbar, while it is open; a bridge run waits for it to close
            RefreshToolbar();
            try
            {
                var dialog = SettingsWindow();
                dialog.StartOver(_settings);
                _settingsOpening = opening;
                // Only the self-test's fake service for now: reading a real connection's sdkmessage table waits for the Dataverse checks.
                var connection = Active.Connection;
                var fakeStore = connection.FakeStore;
                dialog.ReadEnvironment = fakeStore == null ? null : (Func<Task<(IReadOnlyList<string>, Func<string, bool>)>>)(() => ReadEnvironmentMessagesAsync(connection, fakeStore));
                if (AnswerSettingsDialog != null) await AnswerSettingsDialog(dialog);
                else dialog.ShowDialog(this);
            }
            finally
            {
                _settingsOpen = false;
                RefreshToolbar();
                TabFreed();
            }
        }

        // Spec 10.10: the Settings window, built at the first click and shown again at the next ones; XrmToolBox closing it builds it
        // again. Disposed with the tool.
        SettingsDialog _settingsDialog;
        Stopwatch _settingsOpening;

        SettingsDialog SettingsWindow()
        {
            if (_settingsDialog != null && !_settingsDialog.IsDisposed) return _settingsDialog;
            var dialog = _settingsDialog = new SettingsDialog(_settings, System.Globalization.CultureInfo.CurrentCulture, InstalledAgentSetup());
            dialog.PickRepoRoot = AskRepoRoot;
            dialog.PickScriptsRoot = AskScriptsRoot;
            dialog.TraceText = () => DebugTraces.SessionText(_tabs.TabCount);
            dialog.OpenTraceFolder = () =>
            {
                Directory.CreateDirectory(DebugTraces.Folder);
                Process.Start("explorer.exe", "\"" + DebugTraces.Folder + "\"");
            };
            dialog.Opened += () =>
            {
                dialog.Update();
                if (_settingsOpening != null) DebugTraces.Took("Settings window shown", _settingsOpening.ElapsedMilliseconds);
                _settingsOpening = null;
            };
            dialog.Changed += () =>
            {
                SaveSettings();
                foreach (var tab in Tabs) tab.Pane.ApplySettings(_settings);
                ShowScriptsFolder();
                DebugTraces.Apply(_settings.DebugTraces, _tabs.TabCount);
            };
            return dialog;
        }

        // Spec 7.2: the sdkmessage names of the connection and its Custom APIs (which the APIs tab handles), read off the UI thread as
        // UI reads. When the Custom APIs can't be read, the check is null and the window says they may show as found.
        static async Task<(IReadOnlyList<string>, Func<string, bool>)> ReadEnvironmentMessagesAsync(TabConnection connection, Microsoft.Xrm.Sdk.IOrganizationService source)
        {
            var cache = connection.CustomApis;
            return await Task.Run(() =>
            {
                var messages = ScriptHost.ReadSdkMessages(source);
                CustomApiList apis = null;
                try { apis = cache?.Get(); }
                catch (Exception) { } // no privilege on customapi, or no answer: the window says the list may hold them
                return (messages, apis == null ? (Func<string, bool>)null : apis.Contains);
            });
        }

        /// <summary>
        /// Answers the Prod confirmation dialog in place of the user (self-test); null shows it. Called on the UI thread with the
        /// dialog not shown: type in it, then Confirm or leave it.
        /// </summary>
        internal Action<ProdConfirmDialog> AnswerProdDialog { get; set; }

        // Spec 6.2 step 5, 10.7: called on the run's thread; the dialog opens on the UI thread, which the run never blocks. The text
        // typed goes back to the run, null for Cancel or a closed tool.
        internal string AskProdConfirmation(ProdConfirmation confirmation)
        {
            string Ask()
            {
                using (var dialog = new ProdConfirmDialog(confirmation))
                {
                    if (AnswerProdDialog != null) AnswerProdDialog(dialog);
                    else dialog.ShowDialog(this);
                    return dialog.Answer;
                }
            }
            if (!IsHandleCreated) return null;
            try { return (string)Invoke(new Func<string>(Ask)); }
            catch (InvalidOperationException) { return null; } // the tool was closed meanwhile
        }

        /// <summary>Asks before Reset state deletes the saved state; true to go on. The self-test replaces the dialog.</summary>
        public Func<bool> ConfirmReset { get; set; }

        /// <summary>Asks before an outside change to a file replaces unsaved edits; true to reload. The self-test replaces the dialog.</summary>
        public Func<bool> ConfirmReload { get; set; }

        /// <summary>Picks a user for a type=user const; returns the value to store, or null when cancelled. The self-test replaces the dialog.</summary>
        public Func<UserDirectory, string> PickUser { get; set; }

        /// <summary>The toolbar item with this text.</summary>
        internal ToolStripItem ToolbarButton(string text) => _toolbar.Items.Cast<ToolStripItem>().First(i => i.Text == text);

        /// <summary>The Cancel / Force stop button, as the user sees it for the tab shown.</summary>
        public ToolStripButton CancelButton => _cancel;

        // The tab shown, as the self-test reads and drives it.
        public EditorPane Pane => Active.Pane;
        public Task RunAsync(int? step = null) => Active.RunAsync(step);
        public bool Running => Active.Running;
        public RunResult LastResult => Active.LastResult;
        internal ValidateResult LastValidate => Active.LastValidate;
        public string LogText => Active.LogText;
        public string StatusText => Active.StatusText;
        public string LogLinkOnLine(int line) => Active.LogPane.LinkOnLine(line);
        internal LogPane LogPane => Active.LogPane;
        internal PolicyPane PolicyTab => Active.PolicyTab;
        internal ApisPane ApisTab => Active.ApisTab;
        internal StepsPane StepsTab => Active.StepsTab;
        internal ParamsPane ParamsTab => Active.ParamsTab;
        internal void SelectSideTab(string title) => Active.SelectSideTab(title);
        internal string SideTabShown => Active.SideTabShown;
        public bool LockBarShown => Active.LockBarShown;
        internal string LockBarText => Active.LockBarText;
        public bool SurvivingScriptBarShown => Active.SurvivingScriptBarShown;
        public string SurvivingScriptBarText => Active.SurvivingScriptBarText;
        internal System.Drawing.Color ConnectionBarColor => Active.ConnectionBarColor;
        internal string ConnectionBarText => Active.ConnectionBarText;
        internal bool ProdBannerShown => Active.ProdBannerShown;
        internal (System.Drawing.Size Size, double TopMargin) EditorLayout => Active.EditorLayout;
        internal string PublishEnvironment => Active.Connection.PublishEnvironment;
    }
}
