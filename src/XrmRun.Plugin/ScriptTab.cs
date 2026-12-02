using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using ICSharpCode.AvalonEdit;
using XrmRun.Core;
using XrmRun.Host;
using XrmRun.Host.Consts;

namespace XrmRun.Plugin
{
    /// <summary>
    /// One script tab (spec 10.1, 10.4): its editor buffer and dirty marker, its connection bar, its side pane (Params, Steps, Policy
    /// and APIs of its connection), its lock (spec 8.5), its log, its status line, and its one run at a time. Several tabs may run at
    /// once, each run with its own service instance (spec 6.4). The toolbar above the tabs acts on the tab shown.
    /// Everything here runs on the UI thread; run and bridge threads reach it through <see cref="XrmRunControl.OnUiThread"/>.
    /// </summary>
    sealed class ScriptTab : UserControl
    {
        readonly XrmRunControl _owner;

        // Spec 8.5, 10.9: shown over the editor's top edge while a run is in progress (the prototype's violet lock bar).
        readonly Label _lockBar = Bar(System.Drawing.Color.FromArgb(0x7a, 0x3f, 0xd1), "Run in progress. " + LockRule);
        const string LockRule = "Editing is locked until it ends; Cancel stays available.";
        // The lock bar lies over the editor's top edge and the editor's text moves down under it, inside WPF, so locking and unlocking
        // resize no window. Docked, the bar resized the editor's ElementHost at each run's start and end, and WPF waited on its
        // composition for that resize (MilComposition_SyncFlush), at times 300-550 ms on the UI thread. The self-test's lockdock
        // break mode docks it as before.
        static readonly bool LockBarDocked = SelfTest.BreakLockDock;
        // Shown while a script a Force stop could not end still runs (a surviving script); the tab stays usable.
        readonly Label _survivingScriptBar = Bar(System.Drawing.Color.FromArgb(0xb4, 0x53, 0x09), SurvivingScriptText);
        const string SurvivingScriptText = "A stopped script is still running in the background. Restart XrmToolBox if this bar stays.";
        // Spec 6.7: the cleanup of such a run still ran, beside the script.
        const string SurvivingScriptCleanedText = "A stopped script is still running in the background, and its cleanup has run beside it. Restart XrmToolBox if this bar stays.";
        // The runs whose script survives, each with whether its cleanup ran beside it.
        readonly Dictionary<RunCancel, bool> _survivingScripts = new Dictionary<RunCancel, bool>();
        // Spec 10.1, 10.2, 10.7: the connection bar above the editor, coloured after the tag: the dropdown of the tool's connections
        // (the last item adds one), then the tag and URL. A Prod connection gets the red banner under it.
        readonly Panel _connectionBar = new Panel { Dock = DockStyle.Top, Height = 28, BackColor = TagColors.Of(EnvironmentTag.Other) };
        // Drawn by Windows. Flat, WinForms paints over it through GDI+: each repaint took 4-6 ms on the UI thread against 0.3 ms
        // (self-test, 20 paints each), and stalls of 170-470 ms were once sampled in it when the lock turns it off and on at a run's
        // start and end. The self-test's readback break mode makes it flat again.
        readonly ComboBox _connectionPick = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Left, Width = 230, FlatStyle = SelfTest.BreakReadback ? FlatStyle.Flat : FlatStyle.Standard
        };
        readonly Label _connectionText = new Label { Dock = DockStyle.Fill, Padding = new Padding(8, 6, 0, 0), ForeColor = System.Drawing.Color.White };
        // Spec 7.7: shown while the script's TargetEnv names another alias than the tab's connection, with a button that writes the
        // connection's alias into the const. Laid over the editor's top edge under the lock bar, as the lock bar is (no resize).
        readonly Panel _mismatchBar = new Panel { Height = 28, Visible = false, BackColor = System.Drawing.Color.FromArgb(0xc2, 0x41, 0x0c) };
        readonly Label _mismatchText = new Label { Dock = DockStyle.Fill, Padding = new Padding(8, 6, 0, 0), ForeColor = System.Drawing.Color.White, AutoEllipsis = true };
        readonly Button _mismatchFix = new Button { Dock = DockStyle.Right, AutoSize = true, FlatStyle = FlatStyle.Flat, ForeColor = System.Drawing.Color.White };
        TargetEnvMismatch _mismatch;
        readonly Label _prodBanner = Bar(TagColors.ProdBanner, "PRODUCTION · real writes change live data and need the environment name typed first.");
        readonly Label _status = new Label { Dock = DockStyle.Bottom, Height = 22, Padding = new Padding(4, 3, 0, 0), Font = new System.Drawing.Font("Consolas", 9) };
        readonly LogPane _log = new LogPane { Dock = DockStyle.Bottom, Height = PaneLayout.DefaultOf(ResizablePane.Log) };
        public readonly EditorPane Pane = new EditorPane();
        // Spec 10.1, 10.5: the side pane on the right, from the top to the status line: Params, Steps, Policy, APIs.
        readonly TabControl _side = new TabControl { Dock = DockStyle.Right, Width = PaneLayout.DefaultOf(ResizablePane.SidePane) };
        // Spec 10.1: the splitters of the side pane and of the log (under the editor), and the size each pane shows now, in pixels (0
        // folded; -1 before the first). Their size and fold state are the tool's (XrmRunControl.Panes), the same in every tab.
        readonly PaneSplitter _sideSplitter, _logSplitter;
        int _sideShown = -1, _logShown = -1;
        readonly ParamsPane _params = new ParamsPane { Dock = DockStyle.Fill };
        readonly StepsPane _steps = new StepsPane { Dock = DockStyle.Fill };
        // Spec 10.10: the Policy and APIs panes are built the first time their tab is shown (or read by the self-test), the Policy
        // pane earlier when the tab is idle (_prewarm); null before. Built with the tab, the Policy pane's nested auto-sized tables
        // took most of a new tab's 290 ms. What they show is the connection's policy, which the tab reads when it builds them.
        PolicyPane _policy;
        ApisPane _apis;
        readonly TabPage _policyPage = new TabPage("Policy"), _apisPage = new TabPage(PolicyLabels.ApisTab);
        // Spec 10.10: its first show still made its 90 windows (240 ms) and laid them out (130 ms). While the tab is shown and no run
        // holds it, a timer (whose ticks come only when the UI thread has nothing else to do) builds the Policy pane, then makes its
        // windows a few at a time, about 15 ms a tick; the first show then lays it out once. The self-test's noprewarm break mode
        // leaves it all to the first show.
        readonly Timer _prewarm = new Timer { Interval = 100 };
        Queue<Control> _prewarmQueue;
        // Reads the buffer's consts and steps a moment after typing stops, off the UI thread.
        readonly Timer _sidePaneTimer = new Timer { Interval = 300 };
        int _sidePaneVersion;
        // A read that came back while a run held the tab: done again once the run ends.
        bool _sidePaneStale;
        ConstListing _consts;
        // Spec 4.6, 10.5: the buffer's scenarios as last read, the one picked in the Params tab (null for the file's own values; kept
        // per tab, never in the file), and the one whose steps the Steps tab shows and Reset state acts on: a run's, else the pick.
        IReadOnlyList<ScriptScenario> _scenarios = new ScriptScenario[0];
        string _scenario, _shownScenario;
        // The series of scenarios in progress (their names, in run order) and the run at work, from 1; null outside a series.
        IReadOnlyList<string> _series;
        int _seriesRun;
        // A run's log lines, queued on its thread and shown in order on the UI thread; the run's end shows the rest before its own
        // lines, so they never come before the run header.
        readonly System.Collections.Concurrent.ConcurrentQueue<(string Line, string Prefix)> _pendingLog = new System.Collections.Concurrent.ConcurrentQueue<(string, string)>();
        int _logFlushPosted;
        // An outside change to the file seen during a run, handled once the run ends (the editor is locked meanwhile).
        bool _diskChangePending;
        bool _running, _validating, _runFolderLinked;
        RunCancel _runCancel;
        // The step a one-step run runs; null for a run of all steps.
        int? _runStep;
        bool _forceStopOffered;
        // The starter tab (no file) as it was made: neither edited nor run. A file opened next takes its place.
        bool _starter, _touched, _ran;

        const string CancelText = "Cancel", StoppingText = "Stopping...", ForceStopText = "Force stop";
        const string LockedCancelTip = "Stops the run at its next safe point: before a request, between steps, or at a checkpoint.";

        // The editor's IsModified, which the header's dirty marker follows; the handler goes with the tab.
        static readonly DependencyPropertyDescriptor DirtyMarker = DependencyPropertyDescriptor.FromProperty(TextEditor.IsModifiedProperty, typeof(TextEditor));
        readonly EventHandler _onModified;

        // A hidden bar above the editor: white text on a coloured band.
        static Label Bar(System.Drawing.Color color, string text) => new Label
        {
            Dock = DockStyle.Top, Height = 28, Visible = false, Padding = new Padding(8, 6, 0, 0), ForeColor = System.Drawing.Color.White, BackColor = color, Text = text
        };

        /// <param name="starterText">The buffer of a starter tab; null for a tab that opens a file next.</param>
        public ScriptTab(XrmRunControl owner, TabConnection connection, string starterText)
        {
            _owner = owner;
            Connection = connection;
            // Spec 10.10: laid out once, when the tab is whole, not at each control added.
            SuspendLayout();
            _side.SuspendLayout();
            Dock = DockStyle.Fill;
            // Added in reverse order for docking: the last added at the top. The lock bar is undocked below, over the editor's top edge.
            Controls.Add(Pane);
            _lockBar.Font = new System.Drawing.Font(Font, System.Drawing.FontStyle.Bold);
            Controls.Add(_lockBar); // docked only in the self-test's lockdock mode: then between the other bars and the editor
            _survivingScriptBar.Font = _lockBar.Font;
            Controls.Add(_survivingScriptBar);
            _prodBanner.Font = _lockBar.Font;
            Controls.Add(_prodBanner);
            _connectionBar.Controls.Add(_connectionText);
            _connectionBar.Controls.Add(_connectionPick);
            Controls.Add(_connectionBar);
            _mismatchBar.Controls.Add(_mismatchText);
            _mismatchBar.Controls.Add(_mismatchFix);
            Controls.Add(_mismatchBar);
            _mismatchBar.BringToFront();
            // Spec 10.10: each handler is timed by the debug traces when they are on.
            _connectionPick.SelectionChangeCommitted += DebugTraces.Wrap("connection dropdown pick", (s, e) => PickConnection(_connectionPick.SelectedItem));
            _mismatchFix.Click += DebugTraces.Wrap("TargetEnv fix", (s, e) => FixTargetEnv());
            foreach (var (title, pane) in new (string, Control)[] { ("Params", _params), ("Steps", _steps) })
            {
                var page = new TabPage(title);
                page.Controls.Add(pane);
                _side.TabPages.Add(page);
            }
            _side.TabPages.Add(_policyPage);
            _side.TabPages.Add(_apisPage);
            // Spec 10.1: the status line across the bottom, the side pane above it on the right, the log under the editor only.
            _logSplitter = new PaneSplitter(ResizablePane.Log, DockStyle.Bottom, "log", owner.PaneTips);
            _sideSplitter = new PaneSplitter(ResizablePane.SidePane, DockStyle.Right, "side pane", owner.PaneTips);
            foreach (var splitter in new[] { _logSplitter, _sideSplitter })
            {
                splitter.ShownSize = () => Math.Max(0, splitter == _sideSplitter ? _sideShown : _logShown);
                splitter.DropSize = size => _owner.PaneDropSize(splitter.Pane, size);
                splitter.Acted += DebugTraces.Wrap<SplitterAction, int>(splitter.Pane == ResizablePane.Log ? "log splitter" : "side pane splitter",
                    (action, size) => _owner.OnSplitter(splitter.Pane, action, size));
            }
            Controls.Add(_logSplitter);
            Controls.Add(_log);
            Controls.Add(_sideSplitter);
            Controls.Add(_side);
            Controls.Add(_status);
            if (!LockBarDocked)
            {
                _lockBar.Dock = DockStyle.None;
                _lockBar.BringToFront();
            }
            Pane.LocationChanged += (s, e) => PlaceOverlayBars();
            Pane.SizeChanged += (s, e) => PlaceOverlayBars();
            _side.Selecting += (s, e) =>
            {
                BuildPaneOf(e.TabPage, shown: false);
                HoldLayout(e.TabPage);
            };
            // Spec 10.5: loaded on demand, the first time the tab is shown.
            _side.SelectedIndexChanged += DebugTraces.Wrap("side pane tab switch", async (s, e) =>
            {
                BuildPaneOf(_side.SelectedTab, shown: true); // a tab picked before the side pane had its window raises no Selecting
                ReleaseLayout();
                // A Policy pane built before its first show (on Selecting, or made ahead) is laid out now, its windows made.
                if (_side.SelectedTab == _policyPage) _policy?.LayOut();
                // The self-test's slowclick break mode holds this handler 200 ms (the uiclicks scenario FAILS).
                if (SelfTest.BreakSlowClick) System.Threading.Thread.Sleep(200);
                if (_side.SelectedTab?.Text != PolicyLabels.ApisTab) return;
                // A run may have read the list already: show it, else read it now.
                if (Connection.CustomApis?.Loaded is CustomApiList loaded) ApisTab.ShowList(loaded);
                else await ReadCustomApisAsync(refresh: false);
            });
            ShowLayerA();
            ShowConnections(_owner.Connections);
            Pane.ApplySettings(_owner.Settings);
            if (starterText != null)
            {
                Pane.Editor.Text = starterText;
                Pane.Editor.IsModified = false;
                _starter = true;
            }
            Pane.Editor.TextChanged += DebugTraces.Wrap("editor text changed", (s, e) => { _touched = true; _sidePaneTimer.Stop(); _sidePaneTimer.Start(); });
            // The dirty marker follows the buffer: an edit, a save, an undo back to the saved text, a reload.
            _onModified = DebugTraces.Wrap("editor dirty marker", new EventHandler((s, e) => _owner.TabChanged(this)));
            DirtyMarker.AddValueChanged(Pane.Editor, _onModified);
            _sidePaneTimer.Tick += DebugTraces.Wrap("side pane read after typing", (s, e) => ReadSidePaneAsync());
            _steps.RunStep += DebugTraces.Wrap<int>("Steps tab Run step", async step => await RunAsync(step));
            _steps.ResetState += DebugTraces.Wrap("Steps tab Reset state", ResetState);
            _params.ScenarioChosen += DebugTraces.Wrap<string>("Params scenario pick", ChooseScenario);
            _params.ConstEdited += DebugTraces.Wrap<string, object>("Params const edit", EditConst);
            _params.PickUserRequested += DebugTraces.Wrap<string>("Params user picker", PickUserFor);
            Pane.DiskChanged += OnDiskChanged;
            Pane.Saved += path => SetStatus("Saved " + path);
            Pane.SaveRequested += () => _owner.Save(this);
            _side.ResumeLayout();
            ResumeLayout();
            if (starterText != null) ReadSidePaneAsync();
            _prewarm.Tick += (s, e) => PrewarmPolicyPane();
            if (!SelfTest.BreakNoPrewarm) _prewarm.Start();
        }

        // One step of the Policy pane's making ahead (see _prewarm): nothing while the tab isn't shown or runs.
        void PrewarmPolicyPane()
        {
            if (!Visible || !IsHandleCreated || _running) return;
            if (_policy == null)
            {
                BuildPolicyPane(layOut: false); // laid out at its first show (SelectedIndexChanged)
                return;
            }
            if (_prewarmQueue == null)
            {
                _prewarmQueue = new Queue<Control>();
                void Add(Control control)
                {
                    _prewarmQueue.Enqueue(control);
                    foreach (Control child in control.Controls) Add(child);
                }
                Add(_policyPage);
            }
            var took = System.Diagnostics.Stopwatch.StartNew();
            while (_prewarmQueue.Count > 0 && took.ElapsedMilliseconds < 15)
            {
                var control = _prewarmQueue.Dequeue();
                if (!control.IsDisposed && !control.IsHandleCreated) _ = control.Handle;
            }
            if (_prewarmQueue.Count == 0) _prewarm.Stop();
        }

        public TabConnection Connection { get; private set; }

        /// <summary>The tab's name on its header: the file name, or Untitled; a dirty buffer starts with ● (prototype), a running tab with ▶.</summary>
        public string Title => (_running ? "▶ " : "") + (Pane.IsDirty ? "● " : "") + (Pane.FilePath == null ? "Untitled" : Path.GetFileName(Pane.FilePath));

        /// <summary>True from the click on Run until the result is shown, and while Reset state deletes the state: no other run starts.</summary>
        public bool Running => _running;

        /// <summary>The script file of the bridge run in progress in this tab; null when none (no run, or a manual one).</summary>
        public string BridgeRunFile { get; private set; }

        /// <summary>
        /// The bridge run in progress as the toolbar names it (spec 10.1): its file, then the scenario it runs (<c>Sync.cs · Outlook</c>,
        /// in a series the one at work); null when none. The toolbar keeps what follows the last slash, as a path's file name, so a
        /// slash or a character a path can't hold in a scenario name shows as -.
        /// </summary>
        public string BridgeRunLabel => BridgeRunFile == null ? null
            : BridgeRunFile + (_shownScenario == null ? "" : " · " + new string(_shownScenario.Select(c => c == '\\' || c == '/' || InvalidPathChars.Contains(c) ? '-' : c).ToArray()));

        static readonly HashSet<char> InvalidPathChars = new HashSet<char>(Path.GetInvalidPathChars());

        // The series' run at work as the status line and the Steps tab name it: Scenario 2/3 · Outlook; null outside a series.
        string SeriesProgress => _series == null ? null : ScenarioSeries.Progress(_seriesRun, _series.Count, _shownScenario);

        /// <summary>The scenario picked in the Params tab; null for the file's own values (spec 4.6, 10.5).</summary>
        public string Scenario => _scenario;

        /// <summary>The names of the buffer's scenarios, as last read: Run all scenarios runs them (spec 10.1).</summary>
        public IReadOnlyList<string> ScenarioNames => _scenarios.Select(s => s.Name).ToList();

        /// <summary>The starter tab as it was made (<see cref="ScriptTabs"/>).</summary>
        bool UntouchedStarter => _starter && !_touched && !_ran && !_running && Pane.FilePath == null;

        public TabEntry Entry => new TabEntry(Pane.FilePath, Connection.Key, _running, UntouchedStarter);

        // The toolbar's Cancel button for this tab (spec 6.7), as the toolbar shows it while this tab is the one shown.
        public string CancelLabel { get; private set; } = CancelText;
        public bool CancelEnabled { get; private set; }
        public string CancelTip { get; private set; } = "Stops the run in progress.";
        public bool ValidateInProgress => _validating;

        /// <summary>The result of the tab's last run, or null before its first.</summary>
        public RunResult LastResult { get; private set; }

        /// <summary>The outcome of the tab's last Validate click, or null before the first.</summary>
        public ValidateResult LastValidate { get; private set; }

        public string LogText => _log.Text;
        public string StatusText => _status.Text;
        public LogPane LogPane => _log;
        /// <summary>The Policy and APIs panes, built now if their tab was never shown.</summary>
        public PolicyPane PolicyTab => _policy ?? BuildPolicyPane(layOut: true);
        public ApisPane ApisTab => _apis ?? BuildApisPane();
        /// <summary>Whether the Policy and APIs panes are built (self-test: a new tab builds neither).</summary>
        public bool LayerAPanesBuilt => _policy != null || _apis != null;
        public StepsPane StepsTab => _steps;
        public ParamsPane ParamsTab => _params;
        public string SideTabShown => _side.SelectedTab?.Text;
        /// <summary>True while the tab shows its lock bar, the tab itself shown or not (Visible reads false in a tab not shown).</summary>
        public bool LockBarShown { get; private set; }
        public string LockBarText => _lockBar.Text;
        public bool SurvivingScriptBarShown => _survivingScriptBar.Visible;
        public string SurvivingScriptBarText => _survivingScriptBar.Text;
        public System.Drawing.Color ConnectionBarColor => _connectionBar.BackColor;
        /// <summary>The bar as it reads: the connection's name, then its tag and URL.</summary>
        public string ConnectionBarText => (Connection.Name ?? "No connection") + (_connectionText.Text.Length == 0 ? "" : " · " + _connectionText.Text);
        /// <summary>The connection dropdown, as the user sees it.</summary>
        public ComboBox ConnectionBox => _connectionPick;
        /// <summary>True while the tab shows its TargetEnv mismatch bar, the tab itself shown or not.</summary>
        public bool MismatchBarShown { get; private set; }
        public string MismatchBarText => _mismatchText.Text;
        public Button MismatchFixButton => _mismatchFix;
        public bool ProdBannerShown => _prodBanner.Visible;

        /// <summary>The editor's window size and its text's top margin inside WPF, for the self-test's lock check.</summary>
        public (System.Drawing.Size Size, double TopMargin) EditorLayout => (Pane.Size, Pane.Editor.Margin.Top);

        // Spec 10.10: a side pane tab shown again had WinForms lay out each panel in it, nothing in it having changed (a change lays
        // out its own part when it happens, shown or not): the Policy tab's nested auto-sized tables measured every button and label
        // again, 450-480 ms on the UI thread each time (uiclicks, 150 %, DPI-unaware). Its panels' layout is held while the tab is
        // shown and let go without running, unless the tab's size changed meanwhile. The self-test's sidelayout break mode lets it run.
        // A tab's first show creates its windows, each laying out the auto-sized panels around it again (the Policy tab's first show:
        // 1.2 s); held too, it is laid out once, when it is shown.
        readonly List<Control> _heldLayout = new List<Control>();
        System.Drawing.Size _heldSize;
        TabPage _heldPage;
        bool _heldFirstShow;

        void HoldLayout(TabPage page)
        {
            ReleaseLayout();
            if (page == null || SelfTest.BreakSideLayout) return;
            _heldPage = page;
            _heldSize = page.ClientSize;
            _heldFirstShow = !page.IsHandleCreated;
            void Hold(Control control)
            {
                if (control.Controls.Count == 0) return;
                control.SuspendLayout();
                _heldLayout.Add(control);
                foreach (Control child in control.Controls) Hold(child);
            }
            Hold(page);
        }

        void ReleaseLayout()
        {
            if (_heldLayout.Count == 0) return;
            var layOut = _heldFirstShow || _heldPage.ClientSize != _heldSize;
            for (var i = _heldLayout.Count - 1; i >= 0; i--) _heldLayout[i].ResumeLayout(layOut);
            _heldLayout.Clear();
            _heldPage = null;
        }

        int Scaled(int pixels) => (int)Math.Round(pixels * DeviceDpi / 96.0);
        int Unscaled(int pixels) => (int)Math.Round(pixels * 96.0 / DeviceDpi);

        /// <summary>
        /// The room the side pane or the log may take at 100 % scaling, the editor keeping its minimum (spec 10.1): the tab's width
        /// beside the side pane's splitter; the editor column's height under the bars above the editor, beside the status line and the
        /// log's splitter.
        /// </summary>
        public int RoomFor(ResizablePane pane) => pane == ResizablePane.SidePane
            ? Unscaled(ClientSize.Width - _sideSplitter.Width) - PaneLayout.EditorMinWidth
            : Unscaled(ClientSize.Height - _status.Height - Pane.Top - _logSplitter.Height) - PaneLayout.EditorMinHeight;

        /// <summary>The width the side pane and its splitter take now, in pixels: the Explorer's room counts it.</summary>
        public int SidePaneTakes => Math.Max(0, _sideShown) + _sideSplitter.Width;

        /// <summary>The side pane's width and the log's height as the tab shows them now, in pixels (0 folded; self-test).</summary>
        public (int Side, int Log) PanesShown => (_sideShown, _logShown);

        /// <summary>
        /// Where the safety signals are now, in a line (self-test: a folded side pane hides none): the connection bar across the
        /// editor's top, the lock bar over the editor's top edge, the status line across the tab's bottom.
        /// </summary>
        public string SignalsShown =>
            "connection bar " + (_connectionBar.Top == 0 && _connectionBar.Width > 0 && _connectionBar.Width == Pane.Width)
            + ", lock bar " + (LockBarShown && _lockBar.Top == Pane.Top && _lockBar.Width == Pane.Width && _lockBar.Height > 0)
            + ", status line " + (_status.Bottom == ClientSize.Height && _status.Width == ClientSize.Width && _status.Height > 0);

        /// <summary>The splitters of the side pane and of the log (self-test).</summary>
        public PaneSplitter SideSplitter => _sideSplitter;
        public PaneSplitter LogSplitter => _logSplitter;

        // Spec 10.1: a smaller window shows the panes smaller (their saved size comes back when it grows).
        protected override void OnResize(EventArgs e)
        {
            ShowPanes(layoutNow: false); // the resize lays the tab out next, once
            base.OnResize(e);
        }

        /// <summary>
        /// Gives the side pane and the log the size and fold state of the tool's layout, fitted to the tab; nothing when they have it.
        /// A side pane unfolded lays its tab out only if its size changed meanwhile (the side pane tab switch's held layout).
        /// </summary>
        public void ShowPanes(bool layoutNow = true)
        {
            var layout = _owner.Panes;
            var side = Scaled(layout.Shown(ResizablePane.SidePane, RoomFor(ResizablePane.SidePane)));
            var log = Scaled(layout.Shown(ResizablePane.Log, RoomFor(ResizablePane.Log)));
            if (side == _sideShown && log == _logShown) return;
            var unfolding = side > 0 && _sideShown <= 0 && _side.TabCount > 0;
            if (unfolding) HoldLayout(_side.SelectedTab);
            SuspendLayout();
            if (side != _sideShown)
            {
                if (side > 0) _side.Width = side;
                _side.Visible = side > 0;
                _sideSplitter.Folded = side == 0;
                _sideShown = side;
            }
            if (log != _logShown)
            {
                if (log > 0) _log.Height = log;
                _log.Visible = log > 0;
                _logSplitter.Folded = log == 0;
                _logShown = log;
            }
            ResumeLayout(layoutNow);
            if (unfolding) ReleaseLayout();
        }

        /// <summary>Shows the side pane tab with this title (Params, Steps, Policy, APIs).</summary>
        public void SelectSideTab(string title) => _side.SelectedTab = _side.TabPages.Cast<TabPage>().First(t => t.Text == title);

        public void SetStatus(string text) => _status.Text = text;

        /// <summary>Loads a script file into the tab, clean, and watches it for outside changes.</summary>
        public void Open(string path)
        {
            Pane.Open(path);
            SetStatus("Opened " + path);
            _owner.TabChanged(this);
        }

        /// <summary>The Policy tab, the APIs tab and the connection bar for the tab's connection, as it is now (spec 10.5, 10.7).</summary>
        public void ShowLayerA()
        {
            var policy = Connection.Policy();
            ShowPolicyPane(policy);
            ShowPolicyElsewhere(policy);
            _apis?.ShowList(Connection.CustomApis?.Loaded);
        }

        void ShowPolicyPane(LayerAPolicy policy)
        {
            if (_policy == null) return;
            var (name, alias, aliasEditable, shown) = PolicyPaneView(policy);
            _policy.ShowConnection(name, alias, aliasEditable, shown);
        }

        // What the Policy tab shows for the tab's connection: the fake's alias is fixed; no connection, nothing.
        (string Name, string Alias, bool AliasEditable, LayerAPolicy Policy) PolicyPaneView(LayerAPolicy policy) =>
            Connection.IsFake ? (Connection.Name, Connection.Alias, false, policy)
            : Connection.Id == null ? (null, string.Empty, false, null)
            : (Connection.Name, Connection.Alias, true, policy);

        /// <summary>A policy saved: the APIs tab and the connection bar follow; the side pane rereads the Cleanup default its tag sets.</summary>
        public void ShowPolicyElsewhere(LayerAPolicy policy)
        {
            _apis?.ShowConnection(Connection.Name, policy);
            ShowConnectionBar(policy);
            _sidePaneTimer.Stop();
            _sidePaneTimer.Start();
        }

        // The Policy or APIs pane of a side pane tab about to show, built if it isn't yet. A Policy pane built before its tab is shown
        // is laid out when the tab's held layout is let go (ReleaseLayout), its windows then made.
        void BuildPaneOf(TabPage page, bool shown)
        {
            if (page == _policyPage && _policy == null) BuildPolicyPane(layOut: shown);
            else if (page == _apisPage && _apis == null) BuildApisPane();
        }

        PolicyPane BuildPolicyPane(bool layOut)
        {
            // The self-test's firstshow break mode builds it showing no connection.
            var (name, alias, aliasEditable, policyShown) = SelfTest.BreakFirstShow ? (null, string.Empty, false, null) : PolicyPaneView(Connection.Policy());
            var pane = _policy = new PolicyPane(name, alias, aliasEditable, policyShown) { Dock = DockStyle.Fill };
            pane.AliasChanged += DebugTraces.Wrap<string>("alias typed", typed => _owner.SaveAlias(Connection, typed));
            // A confirmed tag is a new policy, with no override: the APIs tab shows it.
            pane.PolicyChanged += DebugTraces.Wrap<LayerAPolicy>("Policy tab edit", policy => { _owner.SavePolicy(Connection, policy, this); _apis?.ShowConnection(Connection.Name, policy); });
            // Without a repo folder yet, the run checks the run root when it starts.
            pane.CheckRunRoot = runRoot => string.IsNullOrEmpty(_owner.RepoRoot) || !Directory.Exists(_owner.RepoRoot) ? null : ScriptHost.CheckRunRoot(_owner.RepoRoot, runRoot);
            pane.Enabled = !_running;
            _policyPage.Controls.Add(pane);
            if (layOut) pane.LayOut();
            return pane;
        }

        ApisPane BuildApisPane()
        {
            var pane = _apis = new ApisPane { Dock = DockStyle.Fill };
            // Its own edits change the policy it shows.
            pane.PolicyChanged += DebugTraces.Wrap<LayerAPolicy>("APIs tab edit", policy => _owner.SavePolicy(Connection, policy, this));
            pane.RefreshRequested += DebugTraces.Wrap("APIs tab refresh", async () => await ReadCustomApisAsync(refresh: true));
            if (!SelfTest.BreakFirstShow)
            {
                pane.ShowConnection(Connection.Name, Connection.Policy());
                pane.ShowList(Connection.CustomApis?.Loaded);
            }
            pane.Enabled = !_running;
            _apisPage.Controls.Add(pane);
            return pane;
        }

        // Spec 10.7: the bar's colour follows the tag runs follow (an unconfirmed guess counts as Other, or as Prod when Prod is the
        // guess), and a Prod connection gets the red banner.
        void ShowConnectionBar(LayerAPolicy policy)
        {
            var name = Connection.Name;
            var url = Connection.Url;
            var enforced = policy.Enforced(out _).Tag;
            _connectionBar.BackColor = _connectionText.BackColor = TagColors.Of(name == null ? EnvironmentTag.Other : enforced);
            _connectionText.Text = name == null ? ""
                : (policy.TagConfirmed ? policy.Tag.ToString() : "tag not confirmed (guess: " + policy.Tag + ")") + (string.IsNullOrEmpty(url) ? "" : " · " + url);
            _prodBanner.Visible = name != null && enforced == EnvironmentTag.Prod;
            ShowMismatchBar();
        }

        /// <summary>
        /// Spec 10.2: the dropdown lists the tool's connections, this tab's selected, then the item that adds one. Its names follow
        /// the aliases as they are saved.
        /// </summary>
        public void ShowConnections(IReadOnlyList<TabConnection> connections)
        {
            _connectionPick.BeginUpdate();
            try
            {
                _connectionPick.Items.Clear();
                foreach (var connection in connections) _connectionPick.Items.Add(connection);
                _connectionPick.Items.Add(AddConnectionItem);
                _connectionPick.SelectedItem = Connection;
            }
            finally { _connectionPick.EndUpdate(); }
        }

        /// <summary>The dropdown's last item: XrmToolBox's Connect dialog adds a connection to the tool, which this tab then runs on.</summary>
        internal const string AddConnectionItem = "Add a connection...";

        /// <summary>
        /// A pick in the connection dropdown (spec 10.2): another connection retargets the tab, Add a connection asks XrmToolBox for
        /// one. The dropdown shows the tab's connection again until the retarget is done.
        /// </summary>
        internal void PickConnection(object item)
        {
            _connectionPick.SelectedItem = Connection;
            if (_running) return;
            if (Equals(item, AddConnectionItem)) _owner.AddConnection(this);
            else if (item is TabConnection connection && connection != Connection) _owner.Retarget(this, connection);
        }

        /// <summary>
        /// Moves the tab to another connection (spec 10.2): its Policy and APIs tabs, connection bar, users and TargetEnv bar follow
        /// that connection; the buffer, its file and the log stay. Nothing is copied from one connection to the other.
        /// </summary>
        public void MoveTo(TabConnection connection)
        {
            // The self-test's retarget break mode leaves the tab on its connection.
            if (!SelfTest.BreakRetarget) Connection = connection;
            _connectionPick.SelectedItem = Connection;
            ShowLayerA();
            if (_side.SelectedTab?.Text == PolicyLabels.ApisTab && Connection.CustomApis?.Loaded == null) _ = ReadCustomApisAsync(refresh: false);
            ReadSidePaneAsync();
            _owner.TabChanged(this);
        }

        /// <summary>Spec 7.7: the bar shows while the script's TargetEnv names another alias than the tab's connection.</summary>
        public void ShowMismatchBar()
        {
            _mismatch = _consts?.TargetEnvMismatch(Connection.Alias, Connection.Name);
            var shown = _mismatch != null;
            if (shown)
            {
                _mismatchText.Text = _mismatch.Message;
                _mismatchFix.Text = _mismatch.FixLabel;
            }
            if (shown == MismatchBarShown) return;
            _mismatchBar.Visible = MismatchBarShown = shown;
            PlaceOverlayBars();
        }

        // The fix button: the TargetEnv literal becomes the connection's alias, by the Params tab's rules (a clean file is saved at once).
        void FixTargetEnv()
        {
            if (_running || _mismatch == null) return;
            var rewrite = ScriptHost.FixTargetEnv(Pane.Editor.Text, _mismatch.FixValue);
            ApplyRewrite(TargetEnvConst, rewrite);
            if (rewrite.Error != null) SetStatus("TargetEnv not changed: " + rewrite.Error);
        }

        const string TargetEnvConst = "TargetEnv";

        // Spec 10.5: reads the connection's customapi table off the UI thread (a UI read, not gated by Layer A); every tab on the
        // connection shows it.
        async Task ReadCustomApisAsync(bool refresh)
        {
            var cache = Connection.CustomApis;
            if (cache == null) return;
            ApisTab.ShowReading();
            try
            {
                var list = await Task.Run(() => refresh ? cache.Refresh() : cache.Get());
                if (cache == Connection.CustomApis) _owner.ShowCustomApis(Connection, list);
            }
            catch (Exception failed)
            {
                if (cache == Connection.CustomApis && !IsDisposed) ApisTab.ShowReadError(failed.Message);
            }
        }

        public void ShowCustomApis(CustomApiList list) => _apis?.ShowList(list);

        /// <summary>
        /// The Validate button (spec 6.1): checks the buffer (even unsaved) off the UI thread, as a manual validate, so the code guard
        /// stays out of it. The log gets its lines, the status line its outcome; nothing is run or sent.
        /// </summary>
        public async Task ValidateAsync()
        {
            if (_running || _validating) return;
            _validating = true;
            _owner.TabChanged(this);
            var request = new ValidateRequest(Pane.Editor.Text, RunMode.Manual)
            {
                Alias = Connection.Alias, ConnectionName = Connection.Name, Policy = Connection.Policy().Enforced(out _), RepoRoot = _owner.RepoRoot,
                ScriptsRoot = _owner.Settings.ScriptsFolder, ScriptPath = Pane.FilePath
            };
            try
            {
                var result = await Task.Run(() => FirstUse(CompilePart, () => ScriptHost.Validate(request)));
                LastValidate = result;
                // Spec 10.8: the log shows the last Validate or run alone, so it starts empty like a run's.
                _log.ClearLines();
                _log.RepoRoot = _owner.RepoRoot;
                _log.AppendLine("Validate · " + (Pane.FilePath ?? "unsaved script"));
                foreach (var line in result.Log) _log.AppendLine(line);
                SetStatus(result.Summary);
            }
            catch (Exception ex)
            {
                SetStatus("Validate failed: XrmRun hit an unexpected error. " + ex.GetType().Name + ": " + ex.Message);
            }
            finally
            {
                _validating = false;
                _owner.TabChanged(this);
            }
        }

        /// <summary>
        /// Runs the buffer (even if unsaved, spec 6.2): all its steps, or only <paramref name="step"/>. Compile and run happen off the
        /// UI thread; the log and the Steps tab fill as the run goes. Other tabs keep working, and may run too.
        /// </summary>
        public async Task RunAsync(int? step = null)
        {
            if (_running || !HasRepoRoot()) return;
            var request = StartRun(Pane.Editor.Text, Pane.FilePath, step, RunMode.Manual, line => AppendLogLine(line), _scenario);
            RunResult result = null;
            try { result = await Task.Run(() => FirstUse(CompilePart, () => ScriptHost.Run(request))); }
            catch (Exception ex) { SetStatus("Failed: XrmRun hit an unexpected error. " + ex.GetType().Name + ": " + ex.Message); }
            finally { EndRun(result, request.Cancel, null); }
        }

        // A manual run needs the repo folder: asked for now when there is none.
        bool HasRepoRoot()
        {
            if ((!string.IsNullOrEmpty(_owner.RepoRoot) && Directory.Exists(_owner.RepoRoot)) || _owner.PickRepoRoot(this)) return true;
            SetStatus("Run not started: pick the repo folder first.");
            return false;
        }

        /// <summary>
        /// The Run menu's Run all scenarios (spec 4.6, 10.1): every scenario of the buffer in turn, one full run each, through the
        /// series the bridge runs too. The status line counts them as they go and sums them up at the end.
        /// </summary>
        public async Task RunAllScenariosAsync()
        {
            if (_running || !HasRepoRoot()) return;
            var source = Pane.Editor.Text;
            // Off the UI thread: reading the scenarios parses the source.
            var names = await Task.Run(() => ScriptHost.ReadScenarios(source).Select(s => s.Name).ToList());
            if (_running) return; // a run started meanwhile
            if (names.Count == 0)
            {
                SetStatus(ScriptHost.NoScenarios);
                return;
            }
            var path = Pane.FilePath;
            Action<string> log = line => AppendLogLine(line);
            var first = StartRun(source, path, null, RunMode.Manual, log, null);
            StartSeries(names);
            SeriesResult series = null;
            try
            {
                // Each later run's request is made on the UI thread, which the series' thread waits for.
                series = await Task.Run(() => ScriptHost.RunSeries(first, () => _owner.FromUiThread(() => NextSeriesRun(source, path, null, RunMode.Manual, log))));
            }
            catch (Exception ex) { SetStatus("Failed: XrmRun hit an unexpected error. " + ex.GetType().Name + ": " + ex.Message); }
            finally { EndSeries(series, _runCancel ?? first.Cancel, null); }
        }

        /// <summary>
        /// Spec 8.2, 8.5: the tab takes a bridge run of <paramref name="path"/>, read from disk as <paramref name="source"/>: it locks,
        /// the side pane shows Steps, each log line goes to the client and, prefixed [bridge], to the tab's log. The buffer stays as it is.
        /// </summary>
        /// <param name="scenario">The scenario the agent asked for; null for the file's own values, or for a series.</param>
        /// <param name="allScenarios">A series of every scenario (spec 4.6): the status line and the Steps tab follow it.</param>
        public RunRequest StartBridgeRun(string path, int? step, string scenario, bool allScenarios, string source, BridgeChannel channel)
        {
            // The self-test's bridgerun break mode leaves the Steps tab out, and the prefix (BridgeRunPrefix).
            if (!SelfTest.BreakBridgeRun) SelectSideTab("Steps");
            var run = StartRun(source, path, step, RunMode.Bridge, BridgeLog(channel), scenario);
            if (allScenarios) StartSeries(ScriptHost.ReadScenarios(source).Select(s => s.Name).ToList());
            return WithApprovals(run, channel);
        }

        /// <summary>
        /// Spec 4.6: the request of the next run of a bridge series of scenarios, in the tab that holds the series' lock: a Cancel of
        /// its own (the Cancel button stops this run, which stops the series), the Steps tab back to Pending.
        /// </summary>
        public RunRequest NextBridgeRun(string path, int? step, string source, BridgeChannel channel) =>
            WithApprovals(NextSeriesRun(source, path, step, RunMode.Bridge, BridgeLog(channel)), channel);

        /// <summary>Spec 4.6: once a bridge series ended, shows its last run and its summary, and unlocks the tab.</summary>
        public void EndBridgeSeries(SeriesResult series, RunCancel cancel, string bridgeFile) => EndSeries(series, cancel, bridgeFile);

        // A series starts, its first run's request made: the status line, the Steps tab and the toolbar name the run at work.
        void StartSeries(IReadOnlyList<string> names)
        {
            if (names.Count == 0) return; // RunSeries refuses it: nothing runs
            _series = names;
            _seriesRun = 1;
            ShowSeriesRun();
        }

        // On the UI thread, between two runs of a series (manual or bridge): the next run's request, with a Cancel of its own that the
        // Cancel button now stops; the log goes on under the last run's lines, the Steps tab back to Pending.
        RunRequest NextSeriesRun(string source, string path, int? step, RunMode mode, Action<string> onLog)
        {
            FlushLog();
            var run = NewRequest(source, path, step, mode, onLog, _owner.ReloadSettings(), Connection.Policy());
            _forceStopOffered = false;
            _runFolderLinked = false;
            SetCancel(CancelText, true, LockedCancelTip);
            _steps.ShowSteps(StepListing.AtRunStart(_steps.Steps, step));
            _steps.ShowCleanup(_steps.Cleanup?.Reset());
            if (_series != null && _seriesRun < _series.Count) _seriesRun++;
            ShowSeriesRun();
            // Spec 10.3: the run history shows the run that just ended.
            _owner.RunEnded();
            return run;
        }

        // The status line, the Steps tab's head and the toolbar name the series' run at work: Scenario 2/3 · Outlook.
        void ShowSeriesRun()
        {
            if (_series == null) return;
            _shownScenario = _series[_seriesRun - 1];
            ShowScenarioHead();
            SetStatus(SeriesProgress + (BridgeRunFile != null ? " · Bridge run..." : " · Running..."));
            _owner.TabChanged(this);
        }

        // Once a series ended (manual or bridge): its last run's result, then its summary in the status line, and the unlock.
        void EndSeries(SeriesResult series, RunCancel cancel, string bridgeFile)
        {
            var total = _series?.Count ?? 0;
            _series = null;
            ShowScenarioHead();
            var last = series?.Runs.LastOrDefault()?.Result;
            // Nothing ran (the log already has the errors that kept the series from running, and its summary): only the unlock.
            EndRun(last, cancel, last == null && series != null ? null : bridgeFile);
            if (series == null) return;
            SetStatus(series.Runs.Count == 0 || total == 0 ? series.Summary : ScenarioSeries.StatusLine(series.Runs.Select(r => r.Result.Status).ToList(), total));
        }

        Action<string> BridgeLog(BridgeChannel channel) => line =>
        {
            channel.Log(line);
            AppendLogLine(line, BridgeRunPrefix);
        };

        // Spec 7.3, 8.2: the client hears when the run waits for an approval, which XrmRun's dialog asks.
        RunRequest WithApprovals(RunRequest run, BridgeChannel channel)
        {
            run.OnWaiting = channel.Waiting;
            run.Approve = _owner.AskApproval;
            run.ApprovalTimeout = XrmRunControl.ApprovalTimeout;
            return run;
        }

        // What starts a bridge run's lines in XrmRun's log (spec 10.8); nothing in the self-test's bridgerun break mode.
        public static string BridgeRunPrefix => SelfTest.BreakBridgeRun ? "" : BridgeResponse.LogPrefix;

        /// <summary>
        /// Locks the tab for a run of <paramref name="source"/> (spec 8.5) and returns its request: the tab's connection, policy and
        /// the settings as they are now, the log cleared, the Steps tab showing the steps. <see cref="EndRun"/> unlocks.
        /// </summary>
        /// <param name="scriptPath">The script file; null for a buffer never saved.</param>
        /// <param name="mode">Bridge for an agent's request: its steps come from its source, its lock bar names its file.</param>
        /// <param name="onLog">Receives each log line, on the run's thread.</param>
        /// <param name="scenario">The scenario the run takes (spec 4.6); null for the file's own values, and for a series.</param>
        RunRequest StartRun(string source, string scriptPath, int? step, RunMode mode, Action<string> onLog, string scenario)
        {
            var bridge = mode == RunMode.Bridge;
            // A run root the user is still typing (Run takes no focus, so its box hasn't been left) applies before the tab locks; an
            // agent's request applies nothing the user hasn't finished.
            if (!bridge) _policy?.CommitTyped();
            // Spec 7.2, 11: the run follows the overrides and separator saved when it starts, whichever tab saved them.
            var settings = _owner.ReloadSettings();
            _ran = true;
            _lockBar.Text = bridge ? "Bridge run of " + Path.GetFileName(scriptPath) + (scenario == null ? "" : " (scenario " + scenario + ")") + " in progress. " + LockRule
                : "Run in progress. " + LockRule;
            // The Steps tab heads with the run's scenario; a bridge run's may not be the one picked in the Params tab.
            _shownScenario = scenario;
            ShowScenarioHead();
            var policy = Connection.Policy();
            // A bridge run's file may not be the buffer's: its steps are the file's.
            var shown = bridge ? ScriptHost.ReadSteps(source) : _steps.Steps;
            var cleanup = bridge ? ScriptHost.ReadCleanup(source, policy.Tag) : _steps.Cleanup;
            // Set before the lock, whose TabChanged updates the toolbar's bridge state: a new agent run clears the stopped runs' warning.
            BridgeRunFile = bridge ? scriptPath : null;
            if (bridge) Connection.StoppedAgentRuns.Clear();
            _runStep = step;
            Lock(true);
            _steps.ShowSteps(StepListing.AtRunStart(shown, step));
            _steps.ShowCleanup(cleanup?.Reset());
            _log.ClearLines();
            _log.RepoRoot = _owner.RepoRoot;
            _runFolderLinked = false;
            SetStatus(bridge ? "Bridge run" + (step == null ? "" : " of step " + step) + "..." : step == null ? "Running..." : "Running step " + step + "...");
            var request = NewRequest(source, scriptPath, step, mode, onLog, settings, policy);
            request.Scenario = scenario;
            return request;
        }

        // The request of one run, with a Cancel of its own that the Cancel button now stops: the tab's connection, the policy and the
        // settings given.
        RunRequest NewRequest(string source, string scriptPath, int? step, RunMode mode, Action<string> onLog, XrmRunSettings settings, LayerAPolicy policy)
        {
            var bridge = mode == RunMode.Bridge;
            var cancel = new RunCancel(XrmRunControl.ForceStopDelay);
            cancel.ForceStopAvailable += () => OfferForceStop(cancel);
            cancel.SurvivingScriptEnded += () => _owner.OnUiThread(() => ShowSurvivingScript(cancel, false));
            cancel.CleanupStarted += () => OnCleanupStarted(cancel);
            _runCancel = cancel;
            var request = new RunRequest(source, _owner.RepoRoot)
            {
                ScriptPath = scriptPath, ScriptsRoot = settings.ScriptsFolder, Mode = mode, OnLog = onLog, OnSteps = steps => ShowRunSteps(cancel, steps, step), OnCleanup = status => ShowRunCleanup(cancel, status), Step = step, Alias = Connection.Alias,
                Cancel = cancel, Policy = policy, CustomApis = Connection.CustomApis, EnvironmentKey = Connection.PublishEnvironment,
                MessageOverrides = settings.Overrides(), CsvSeparator = CsvSeparators.Of(settings.CsvSeparator, System.Globalization.CultureInfo.CurrentCulture)
            };
            // Spec 10.7: a bridge run is never asked the Prod confirmation.
            if (!bridge) request.ConfirmProd = _owner.AskProdConfirmation;
            // Each run gets a service of its own (spec 6.4): the fake records every request; a real connection's run opens its own
            // client on its thread and disposes it, never XrmToolBox's shared one.
            if (Connection.IsFake) { request.Service = Connection.FakeService; request.ConnectionName = Connection.Name; request.WebUrl = Connection.Url; }
            else if (Connection.Service != null)
            {
                request.OwnService = CrmOwnService.Ways(Connection.Service, Connection.Detail);
                request.NoServiceReason = CrmOwnService.NoOwnService;
                request.ConnectionName = Connection.Detail?.ConnectionName;
                request.WebUrl = Connection.Detail?.WebApplicationUrl;
            }
            return request;
        }

        /// <summary>
        /// Once a run ended: shows its result (null after an unexpected error) and unlocks the tab. After a bridge run of another file
        /// than the buffer's, or of its file with unsaved edits, the Steps tab shows the buffer's steps again.
        /// </summary>
        public void EndRun(RunResult result, RunCancel cancel, string bridgeFile)
        {
            try
            {
                // The run's own lines still on their way come first: its end adds its compile errors under them, never above its
                // header. The self-test's logorder break mode leaves them to their posts.
                if (!SelfTest.BreakLogOrder) FlushLog();
                if (result != null)
                {
                    LastResult = result;
                    // The Steps tab ends on the run's final statuses, whatever status change is still on its way (ShowRunUpdate drops
                    // it). A run that never listed its steps (a compile error, a block before the first step) leaves them as shown.
                    if (!SelfTest.BreakLateSteps)
                    {
                        if (result.Steps.Count > 0) _steps.ShowSteps(StepListing.AfterRunUpdate(_steps.Steps, result.Steps, _runStep));
                        if (result.Cleanup != null) _steps.ShowCleanup(result.Cleanup);
                    }
                    // Spec 10.1: an agent run stopped midway stays on the toolbar until looked at; the unlock below shows it.
                    if (bridgeFile != null && BridgeStatus.StoppedMidway(result.Status)) Connection.StoppedAgentRuns.Add((bridgeFile, this));
                    var prefix = bridgeFile == null ? "" : BridgeRunPrefix;
                    foreach (var error in result.CompileErrors) _log.AppendLine(prefix + "ERROR " + error);
                    SetStatus(result.Summary());
                    // The tab unlocks below even if the script survived the Force stop. If its thread ended meanwhile, this reads
                    // false, and an end that comes later is posted after this line.
                    if (cancel.IsScriptSurviving) ShowSurvivingScript(cancel, true, result.Cleanup?.BesideSurvivingScript == true);
                }
                else if (bridgeFile != null) SetStatus("Bridge run failed: XrmRun hit an unexpected error. The agent got the details.");
            }
            finally
            {
                _runCancel = null;
                BridgeRunFile = null;
                Lock(false);
                if (_diskChangePending) SyncWithDisk();
                // The disk file ran, so its steps are the buffer's only for the buffer's own file, saved. A read the run held back
                // (the buffer changed just before it started) is done now.
                var otherSource = bridgeFile != null && (Pane.IsDirty || !ScriptTabs.SamePath(bridgeFile, Pane.FilePath));
                // Steps back to the buffer's: so is their scenario, the one picked.
                if (otherSource) _shownScenario = _scenario;
                if (_sidePaneStale || otherSource) ReadSidePaneAsync();
                // Spec 10.3: the run history shows the run that ended.
                _owner.RunEnded();
            }
        }

        /// <summary>
        /// The ScriptName a run of the buffer uses (spec 4.3, 9), as of the side pane's last read: it names the run folders the run
        /// history lists.
        /// </summary>
        public string ScriptName => ScriptHost.ScriptName(_consts, Pane.FilePath);

        /// <summary>
        /// Spec 10.3: the run history's All environments box while this tab is shown: false lists only the runs of the tab's alias.
        /// Kept per tab for the session.
        /// </summary>
        public bool HistoryAllEnvironments { get; set; }

        /// <summary>How many lines of a past run's log the log pane shows at most: the last ones.</summary>
        internal const int PastLogMaxLines = 5000;

        /// <summary>
        /// Spec 10.3: shows a past run's log in the tab's log pane, marked as a past run, with its links; read off the UI thread. Not
        /// while the tab runs: its log shows that run.
        /// </summary>
        public async Task ShowPastRunAsync(RunHistoryEntry entry)
        {
            if (_running)
            {
                SetStatus("This tab is running: its log shows this run until it ends.");
                return;
            }
            var repoRoot = _owner.RepoRoot;
            IReadOnlyList<string> lines;
            List<IReadOnlyList<LogLinkTarget>> links;
            int total;
            try
            {
                (lines, links, total) = await Task.Run(() =>
                {
                    var read = ScriptHost.ReadRunLog(entry.Folder, PastLogMaxLines, out var count);
                    return (read, read.Select(line => ScriptHost.FindLogLinks(repoRoot, line)).ToList(), count);
                });
            }
            // Called from the history's click, an async void: nothing may escape it (a bad path, a link that can't be checked).
            catch (Exception unreadable)
            {
                if (IsDisposed) return;
                SetStatus("Could not read the log of run " + entry.RunId + ": " + unreadable.Message);
                return;
            }
            // A run started meanwhile: its log stays.
            if (_running || IsDisposed) return;
            // Spec 10.3: a run of another environment (listed under All environments) says so in the band.
            var header = entry.PastLogHeader(lines.Count, total, Connection.Alias);
            var runFolder = total == lines.Count && lines.Count > 0 ? RunHeader.FolderOf(lines[0]) : null;
            _log.RepoRoot = repoRoot;
            _log.ShowPastRun(entry.RunId, header, entry.Folder, lines, links, runFolder);
            SetStatus("Showing the log of past run " + entry.RunId + ". The next run or Validate shows its own.");
        }

        // Spec 8.5, 10.9: while a run is in progress the editor is read-only, the Params, Policy and APIs tabs and the Steps tab's
        // buttons are off, and the lock bar says why. The toolbar follows for the tab shown (Run, Settings off; Cancel on).
        void Lock(bool locked)
        {
            _running = locked;
            Pane.Editor.IsReadOnly = locked;
            ShowLockBar(locked);
            _steps.EnableRun(!locked);
            _params.Enabled = !locked;
            // A pane not built yet takes the lock when it is built.
            if (_policy != null) _policy.Enabled = !locked;
            if (_apis != null) _apis.Enabled = !locked;
            // Spec 8.5: the connection selector and the TargetEnv fix are locked too.
            _connectionPick.Enabled = !locked;
            _mismatchFix.Enabled = !locked;
            _forceStopOffered = false;
            CancelLabel = CancelText;
            CancelEnabled = locked;
            CancelTip = locked ? LockedCancelTip : "Stops the run in progress.";
            _owner.TabChanged(this);
            if (!locked) _owner.TabFreed();
        }

        void ShowLockBar(bool shown)
        {
            _lockBar.Visible = LockBarShown = shown;
            PlaceOverlayBars();
        }

        // Over the editor's top edge, as wide as the editor: the lock bar, then the TargetEnv mismatch bar under it. The editor's text
        // moves down under the bars shown, inside WPF, so no window resizes.
        void PlaceOverlayBars()
        {
            var top = Pane.Top;
            var inset = 0;
            if (!LockBarDocked)
            {
                _lockBar.SetBounds(Pane.Left, top, Pane.Width, _lockBar.Height);
                if (LockBarShown) { top += _lockBar.Height; inset += _lockBar.Height; }
            }
            _mismatchBar.SetBounds(Pane.Left, top, Pane.Width, _mismatchBar.Height);
            if (MismatchBarShown) inset += _mismatchBar.Height;
            Pane.SetTopInset(inset);
        }

        /// <summary>
        /// The Cancel button (spec 6.7): the first click asks the run to stop at its next safe point; once Force stop is offered, the
        /// click aborts the script.
        /// </summary>
        public void CancelRun()
        {
            var cancel = _runCancel;
            if (cancel == null) return;
            if (_forceStopOffered)
            {
                if (cancel.ForceStop()) _log.AppendLine("Force stop: stopping the script now.");
            }
            else
            {
                cancel.Cancel();
                _log.AppendLine("Cancel requested · stopping at the next safe point");
            }
            SetCancel(StoppingText, false, CancelTip);
        }

        void SetCancel(string text, bool enabled, string tip)
        {
            CancelLabel = text;
            CancelEnabled = enabled;
            CancelTip = tip;
            _owner.TabChanged(this);
        }

        // Called on a timer thread when the run is still going after the Force stop delay.
        void OfferForceStop(RunCancel cancel) => _owner.OnUiThread(() =>
        {
            if (_runCancel != cancel) return; // that run has ended
            _forceStopOffered = true;
            SetCancel(ForceStopText, true, "Stops the script now. It may stop in the middle of a write.");
        });

        // Called from the run thread when the cleanup starts (spec 6.7): it has its own Cancel, so the button is Cancel again.
        void OnCleanupStarted(RunCancel cancel) => _owner.OnUiThread(() =>
        {
            if (_runCancel != cancel) return; // that run has ended
            _forceStopOffered = false;
            SetCancel(CancelText, true, "Stops the cleanup at its next safe point.");
        });

        /// <summary>
        /// Called on the bridge's thread when the client left in the middle of its run. Spec 8.2: a cleanup already running goes on to its
        /// end; the user's Cancel still stops it.
        /// </summary>
        public void OnBridgeClientGone(RunCancel cancel, string reason)
        {
            var stops = cancel.CancelSteps(reason);
            _owner.OnUiThread(() =>
            {
                if (_runCancel != cancel) return; // that run has ended
                _log.AppendLine(BridgeResponse.LogPrefix + reason + (stops ? " Stopping the run at its next safe point." : " The cleanup goes on to its end."));
                if (stops) SetCancel(StoppingText, false, CancelTip);
            });
        }

        // The surviving-script bar stays while any run's script survives, and says when a cleanup ran beside one.
        void ShowSurvivingScript(RunCancel cancel, bool surviving, bool cleanupBeside = false)
        {
            if (IsDisposed) return; // the tab closed while the script still ran
            if (surviving) _survivingScripts[cancel] = cleanupBeside;
            else _survivingScripts.Remove(cancel);
            _survivingScriptBar.Text = _survivingScripts.ContainsValue(true) ? SurvivingScriptCleanedText : SurvivingScriptText;
            _survivingScriptBar.Visible = _survivingScripts.Count > 0;
        }

        // Spec 6.3, 10.5: deletes the state of the buffer's script on the tab's alias once the user confirms: the state of the
        // scenario the Steps tab shows (state.<scenario>@<alias>.json), else state@<alias>.json. The question and the status line name
        // that scenario.
        async void ResetState()
        {
            if (_running) return;
            var repoRoot = _owner.RepoRoot;
            if (string.IsNullOrEmpty(repoRoot)) { SetStatus("No saved state: pick the repo folder first."); return; }
            var scenario = _shownScenario;
            var of = scenario == null ? "" : " of scenario " + scenario;
            var confirm = _owner.ConfirmReset ?? (() => MessageBox.Show(this,
                "Delete the values this script keeps in ctx.State" + of + "? Its next run" + (scenario == null ? "" : " of that scenario") + " starts with an empty state.",
                "Reset state", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes);
            if (!confirm()) { SetStatus("State kept."); return; }
            // No run starts while the file is being deleted.
            _running = true;
            try
            {
                // Off the UI thread: finding the ScriptName parses the source.
                string source = Pane.Editor.Text, path = Pane.FilePath, alias = Connection.Alias;
                var policy = Connection.Policy();
                var deleted = await Task.Run(() => ScriptHost.ResetState(repoRoot, source, path, alias, policy, scenario));
                SetStatus(deleted.Count == 0 ? "No saved state" + of + " to reset." : "State" + of + " reset: deleted " + string.Join(", ", deleted));
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException)
            {
                SetStatus("Could not reset the state: " + ex.Message);
            }
            finally
            {
                _running = false;
                _owner.TabFreed();
            }
        }

        // Called from the run thread at each step status change (and each ctx.Expect check). Each change carries all the steps, so
        // only the latest one waiting for the UI thread matters: changes that come while one is posted replace it rather than queue
        // a second post (P7-11: three checks in a row laid the Steps tab out three times back to back, a 140-280 ms UI stall).
        void ShowRunSteps(RunCancel run, IReadOnlyList<StepResult> steps, int? onlyStep)
        {
            lock (_stepsPost)
            {
                var posted = _stepsWaiting != null;
                _stepsWaiting = (run, steps, onlyStep);
                if (posted) return;
            }
            _owner.OnUiThread(() =>
            {
                (RunCancel Run, IReadOnlyList<StepResult> Steps, int? OnlyStep) latest;
                lock (_stepsPost)
                {
                    latest = _stepsWaiting.Value;
                    _stepsWaiting = null;
                }
                ShowRunUpdate(latest.Run, () => _steps.ShowSteps(StepListing.AfterRunUpdate(_steps.Steps, latest.Steps, latest.OnlyStep)));
            });
        }

        readonly object _stepsPost = new object();
        (RunCancel Run, IReadOnlyList<StepResult> Steps, int? OnlyStep)? _stepsWaiting;

        // Called from the run thread at each cleanup status change.
        void ShowRunCleanup(RunCancel run, CleanupResult cleanup) => _owner.OnUiThread(() => ShowRunUpdate(run, () => _steps.ShowCleanup(cleanup)));

        // A status change posted by a run, on the UI thread. The run's end reaches the UI by another post (RunAsync's await, or the
        // bridge thread's), and EndRun shows the final statuses from the result, so the tab never depends on the order the two posts
        // land in. A change from a run that has ended (or from an earlier run of this tab) is dropped: it could only show an older
        // status. The self-test's latesteps break mode applies it anyway, and EndRun leaves the steps as the last change showed them.
        async void ShowRunUpdate(RunCancel run, Action show)
        {
            // Self-test only: each change comes late, as the out-of-order post makes it.
            if (StepUpdateDelayMs > 0) await Task.Delay(StepUpdateDelayMs);
            if (IsDisposed) return;
            if (_runCancel != run && !SelfTest.BreakLateSteps)
            {
                LateRunUpdates++;
                return;
            }
            show();
        }

        /// <summary>Self-test only: how long each run status change waits before it shows; 0 shows it at once.</summary>
        internal static int StepUpdateDelayMs { get; set; }

        /// <summary>How many run status changes came after their run's end and were dropped, in all tabs (self-test).</summary>
        internal static int LateRunUpdates { get; private set; }

        // Lists the buffer's consts and steps (spec 10.5). The read runs off the UI thread: its first call loads Roslyn.
        async void ReadSidePaneAsync()
        {
            _sidePaneTimer.Stop();
            _sidePaneStale = false;
            var version = ++_sidePaneVersion;
            var source = Pane.Editor.Text;
            var tag = Connection.Policy().Tag;
            var (consts, steps, cleanup, scenarios) = await Task.Run(() => FirstUse(RoslynPart, () =>
                (ScriptHost.ReadConsts(source), ScriptHost.ReadSteps(source), ScriptHost.ReadCleanup(source, tag), ScriptHost.ReadScenarios(source))));
            // A later edit has the newer list; a run that started meanwhile reads it again once it ends.
            if (version != _sidePaneVersion || IsDisposed) return;
            if (_running) { _sidePaneStale = true; return; }
            DebugTraces.Time("side pane shows a read", () => ShowSidePane(consts, steps, cleanup, scenarios));
        }

        // Spec 10.10: the first use of Roslyn (the side pane's first read) and of the compiler (the first Validate or run), off the UI
        // thread, with their time.
        const string RoslynPart = "Roslyn, first read of a script (off the UI thread)", CompilePart = "first compile, in the first Validate or run (off the UI thread)";

        static T FirstUse<T>(string part, Func<T> work)
        {
            if (DebugTraces.Used(part)) return work();
            var took = System.Diagnostics.Stopwatch.StartNew();
            var result = work();
            DebugTraces.FirstUse(part, took.ElapsedMilliseconds);
            return result;
        }

        void ShowSidePane(ConstListing consts, IReadOnlyList<StepResult> steps, CleanupResult cleanup, IReadOnlyList<ScriptScenario> scenarios)
        {
            _scenarios = scenarios;
            // Spec 10.5: a scenario no longer in the script (renamed, removed) gives way to the file's own values.
            if (_scenario != null && ScenarioOf(_scenario) == null) _scenario = null;
            if (_shownScenario != null && ScenarioOf(_shownScenario) == null) _shownScenario = _scenario;
            ShowConsts(consts);
            _steps.ShowSteps(StepListing.AfterBufferRead(_steps.Steps, steps));
            _steps.ShowCleanup(StepListing.CleanupAfterBufferRead(_steps.Cleanup, cleanup));
            ShowScenarioHead();
        }

        ScriptScenario ScenarioOf(string name) => name == null ? null : _scenarios.FirstOrDefault(s => s.Name == name);

        void ShowConsts(ConstListing consts)
        {
            var scriptName = ScriptName;
            _consts = consts;
            // Spec 10.3: the run history follows the ScriptName const.
            if (ScriptName != scriptName) _owner.TabChanged(this);
            _params.ShowConsts(consts, consts.EnvAliases(Connection.Alias), Connection.Users, _scenarios, ScenarioOf(_scenario));
            if (Connection.Users == null && consts.Consts.Any(c => c.Keys.Picker == ConstPicker.User)) _ = _owner.LoadUsersAsync(Connection, this);
            ShowMismatchBar();
        }

        /// <summary>The connection's users came: the Params tab names the type=user consts with them.</summary>
        public void UsersLoaded()
        {
            if (_consts != null) ShowConsts(_consts);
        }

        // Spec 4.6, 10.5: the Params tab's Scenario dropdown. The pick is the tab's (not the file's, not kept across sessions): the
        // Params tab shows its values, the next Run and step buttons take it, the Steps tab and Reset state follow it. Steps shown for
        // another scenario's run go back to Pending.
        void ChooseScenario(string name)
        {
            if (_running) return;
            // The self-test's scenarios break mode drops the pick, so the tab stays on the file's own values.
            _scenario = SelfTest.BreakScenarios ? null : ScenarioOf(name)?.Name;
            if (_shownScenario != _scenario)
            {
                _shownScenario = _scenario;
                _steps.ShowSteps(StepListing.AtRunStart(_steps.Steps, null));
                _steps.ShowCleanup(_steps.Cleanup?.Reset());
            }
            _params.ShowScenarios(_scenarios, ScenarioOf(_scenario));
            ShowScenarioHead();
            _owner.TabChanged(this);
        }

        // The Steps tab's head names the scenario its steps show, and Reset state names it; nothing for a script without scenarios.
        void ShowScenarioHead()
        {
            if (_series != null) _steps.ShowHead(SeriesProgress);
            else if (_scenarios.Count == 0 && _shownScenario == null) _steps.ShowHead(null);
            else _steps.ShowHead("Scenario: " + (_shownScenario ?? ScenarioSeries.FileValues));
            _steps.ShowResetFor(_scenarios.Count == 0 && _shownScenario == null ? null : _shownScenario ?? ScenarioSeries.FileValues);
        }

        // Spec 10.6: the user picker of a type=user const. Picking stores the email; a GUID in the file stays until the user picks.
        async void PickUserFor(string name)
        {
            if (_running) return;
            if (Connection.UserSource == null) { SetStatus("Connect to an environment to search its users."); return; }
            if (Connection.Users == null)
            {
                SetStatus("Loading the users...");
                await _owner.LoadUsersAsync(Connection, this);
                if (Connection.Users == null || _running) return;
                SetStatus("");
            }
            var pick = _owner.PickUser ?? (users =>
            {
                using (var dialog = new UserPickerDialog(users)) return dialog.ShowDialog(this) == DialogResult.OK ? dialog.PickedValue : null;
            });
            var picked = pick(Connection.Users);
            if (picked != null) EditConst(name, picked);
        }

        // Spec 10.4, 10.5: a side pane edit rewrites the const's literal in the buffer; a clean buffer is saved at once so the agent
        // sees it. A refused value shows under the control and changes nothing.
        void EditConst(string name, object value)
        {
            if (_running) return;
            ApplyRewrite(name, ScriptHost.RewriteConst(Pane.Editor.Text, name, value));
        }

        void ApplyRewrite(string name, ConstRewrite rewrite)
        {
            _params.ShowError(name, rewrite.Error);
            if (rewrite.Error != null) return;
            var wasClean = !Pane.IsDirty;
            Pane.ReplaceText(rewrite.Source);
            if (!wasClean || Pane.FilePath == null)
            {
                SetStatus(name + " changed in the editor. Save to write it to the file.");
                return;
            }
            try { Pane.Save(); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                SetStatus(name + " changed in the editor, but the file could not be saved: " + ex.Message);
            }
        }

        // Spec 10.4: the file changed on disk. Handled after the run when one is in progress.
        void OnDiskChanged()
        {
            if (_running) { _diskChangePending = true; return; }
            SyncWithDisk();
        }

        void SyncWithDisk()
        {
            _diskChangePending = false;
            var ask = _owner.ConfirmReload ?? (() => MessageBox.Show(this, Path.GetFileName(Pane.FilePath) + " changed on disk. Load it and lose your unsaved edits?",
                "File changed", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes);
            // The question is about this tab's edits: the tab is shown first, even when another one was.
            bool confirm()
            {
                _owner.ShowTab(this);
                return ask();
            }
            try
            {
                var status = Pane.SyncWithDisk(confirm);
                if (status != null) SetStatus(status);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                SetStatus("Could not read the changed file: " + ex.Message);
            }
        }

        /// <summary>One line in the tab's log, on the UI thread.</summary>
        public void AppendLine(string line)
        {
            // A bridge validate's line doesn't go under a past run's log: the log then holds that line alone (spec 10.8).
            if (_log.PastRunId != null) _log.ClearLines();
            _log.AppendLine(line);
        }

        // Called from the run thread. A bridge run's lines carry the [bridge] prefix (spec 10.8). The line waits in the tab's queue;
        // one post shows every line queued by then, in order, and the run's end shows what is left before its own lines (EndRun).
        void AppendLogLine(string line, string prefix = "")
        {
            _pendingLog.Enqueue((line, prefix));
            if (System.Threading.Interlocked.Exchange(ref _logFlushPosted, 1) == 1) return;
            // Self-test only: the post comes late, as a slow UI thread makes it.
            if (LogPostDelayMs > 0) _owner.OnUiThread(async () => { await Task.Delay(LogPostDelayMs); FlushLog(); });
            else _owner.OnUiThread(FlushLog);
        }

        // On the UI thread: shows the run's queued log lines, in order.
        void FlushLog()
        {
            System.Threading.Interlocked.Exchange(ref _logFlushPosted, 0);
            if (IsDisposed) return;
            while (_pendingLog.TryDequeue(out var queued))
            {
                // The first line of a run names its run folder (spec 9): make it a link.
                var folder = _runFolderLinked ? null : RunHeader.FolderOf(queued.Line);
                _runFolderLinked = true;
                _log.AppendLine(queued.Prefix + queued.Line, folder);
            }
        }

        /// <summary>Self-test only: how long the post that shows a run's queued log lines waits; 0 shows them at once.</summary>
        internal static int LogPostDelayMs { get; set; }

        /// <summary>
        /// Creates the log's window now: a tab not shown yet still writes its run's lines there (a rich text box formats them through
        /// its window).
        /// </summary>
        public void CreateLogWindow()
        {
            if (!_log.IsHandleCreated) _ = _log.Handle;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _sidePaneTimer.Dispose();
                _prewarm.Dispose();
                DirtyMarker.RemoveValueChanged(Pane.Editor, _onModified);
            }
            base.Dispose(disposing);
        }
    }
}
