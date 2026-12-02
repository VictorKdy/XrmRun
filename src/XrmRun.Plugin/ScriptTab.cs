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
        readonly LogPane _log = new LogPane { Dock = DockStyle.Bottom, Height = 150 };
        public readonly EditorPane Pane = new EditorPane();
        // Spec 10.1, 10.5: the side pane on the right: Params, Steps, Policy, APIs.
        readonly TabControl _side = new TabControl { Dock = DockStyle.Right, Width = 290 };
        readonly ParamsPane _params = new ParamsPane { Dock = DockStyle.Fill };
        readonly StepsPane _steps = new StepsPane { Dock = DockStyle.Fill };
        readonly PolicyPane _policy = new PolicyPane { Dock = DockStyle.Fill };
        readonly ApisPane _apis = new ApisPane { Dock = DockStyle.Fill };
        // Reads the buffer's consts and steps a moment after typing stops, off the UI thread.
        readonly Timer _sidePaneTimer = new Timer { Interval = 300 };
        int _sidePaneVersion;
        // A read that came back while a run held the tab: done again once the run ends.
        bool _sidePaneStale;
        ConstListing _consts;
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
            _connectionPick.SelectionChangeCommitted += (s, e) => PickConnection(_connectionPick.SelectedItem);
            _mismatchFix.Click += (s, e) => FixTargetEnv();
            foreach (var (title, pane) in new (string, Control)[] { ("Params", _params), ("Steps", _steps), ("Policy", _policy), (PolicyLabels.ApisTab, _apis) })
            {
                var page = new TabPage(title);
                page.Controls.Add(pane);
                _side.TabPages.Add(page);
            }
            Controls.Add(_side);
            Controls.Add(_log);
            Controls.Add(_status);
            if (!LockBarDocked)
            {
                _lockBar.Dock = DockStyle.None;
                _lockBar.BringToFront();
            }
            Pane.LocationChanged += (s, e) => PlaceOverlayBars();
            Pane.SizeChanged += (s, e) => PlaceOverlayBars();
            _policy.AliasChanged += alias => _owner.SaveAlias(Connection, alias);
            // A confirmed tag is a new policy, with no override: the APIs tab shows it. Its own edits change the policy it shows.
            _policy.PolicyChanged += policy => { _owner.SavePolicy(Connection, policy, this); _apis.ShowConnection(Connection.Name, policy); };
            _apis.PolicyChanged += policy => _owner.SavePolicy(Connection, policy, this);
            _apis.RefreshRequested += async () => await ReadCustomApisAsync(refresh: true);
            // Spec 10.5: loaded on demand, the first time the tab is shown.
            _side.SelectedIndexChanged += async (s, e) =>
            {
                if (_side.SelectedTab?.Text != PolicyLabels.ApisTab) return;
                // A run may have read the list already: show it, else read it now.
                if (Connection.CustomApis?.Loaded is CustomApiList loaded) _apis.ShowList(loaded);
                else await ReadCustomApisAsync(refresh: false);
            };
            // Without a repo folder yet, the run checks the run root when it starts.
            _policy.CheckRunRoot = runRoot => string.IsNullOrEmpty(_owner.RepoRoot) || !Directory.Exists(_owner.RepoRoot) ? null : ScriptHost.CheckRunRoot(_owner.RepoRoot, runRoot);
            ShowLayerA();
            ShowConnections(_owner.Connections);
            Pane.ApplySettings(_owner.Settings);
            if (starterText != null)
            {
                Pane.Editor.Text = starterText;
                Pane.Editor.IsModified = false;
                _starter = true;
            }
            Pane.Editor.TextChanged += (s, e) => { _touched = true; _sidePaneTimer.Stop(); _sidePaneTimer.Start(); };
            // The dirty marker follows the buffer: an edit, a save, an undo back to the saved text, a reload.
            _onModified = (s, e) => _owner.TabChanged(this);
            DirtyMarker.AddValueChanged(Pane.Editor, _onModified);
            _sidePaneTimer.Tick += (s, e) => ReadSidePaneAsync();
            _steps.RunStep += async step => await RunAsync(step);
            _steps.ResetState += ResetState;
            _params.ConstEdited += EditConst;
            _params.PickUserRequested += PickUserFor;
            Pane.DiskChanged += OnDiskChanged;
            Pane.Saved += path => SetStatus("Saved " + path);
            Pane.SaveRequested += () => _owner.Save(this);
            if (starterText != null) ReadSidePaneAsync();
        }

        public TabConnection Connection { get; private set; }

        /// <summary>The tab's name on its header: the file name, or Untitled; a dirty buffer starts with ● (prototype), a running tab with ▶.</summary>
        public string Title => (_running ? "▶ " : "") + (Pane.IsDirty ? "● " : "") + (Pane.FilePath == null ? "Untitled" : Path.GetFileName(Pane.FilePath));

        /// <summary>True from the click on Run until the result is shown, and while Reset state deletes the state: no other run starts.</summary>
        public bool Running => _running;

        /// <summary>The script file of the bridge run in progress in this tab; null when none (no run, or a manual one).</summary>
        public string BridgeRunFile { get; private set; }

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
        public PolicyPane PolicyTab => _policy;
        public ApisPane ApisTab => _apis;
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
            if (Connection.IsFake) _policy.ShowConnection(Connection.Name, Connection.Alias, false, policy);
            else if (Connection.Id == null) _policy.ShowConnection(null, string.Empty, false, null);
            else _policy.ShowConnection(Connection.Name, Connection.Alias, true, policy);
            ShowPolicyElsewhere(policy);
            _apis.ShowList(Connection.CustomApis?.Loaded);
        }

        /// <summary>A policy saved: the APIs tab and the connection bar follow; the side pane rereads the Cleanup default its tag sets.</summary>
        public void ShowPolicyElsewhere(LayerAPolicy policy)
        {
            _apis.ShowConnection(Connection.Name, policy);
            ShowConnectionBar(policy);
            _sidePaneTimer.Stop();
            _sidePaneTimer.Start();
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
            _apis.ShowReading();
            try
            {
                var list = await Task.Run(() => refresh ? cache.Refresh() : cache.Get());
                if (cache == Connection.CustomApis) _owner.ShowCustomApis(Connection, list);
            }
            catch (Exception failed)
            {
                if (cache == Connection.CustomApis && !IsDisposed) _apis.ShowReadError(failed.Message);
            }
        }

        public void ShowCustomApis(CustomApiList list) => _apis.ShowList(list);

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
                Alias = Connection.Alias, ConnectionName = Connection.Name, Policy = Connection.Policy().Enforced(out _), RepoRoot = _owner.RepoRoot, ScriptPath = Pane.FilePath
            };
            try
            {
                var result = await Task.Run(() => ScriptHost.Validate(request));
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
            if (_running) return;
            if ((string.IsNullOrEmpty(_owner.RepoRoot) || !Directory.Exists(_owner.RepoRoot)) && !_owner.PickRepoRoot(this))
            {
                SetStatus("Run not started: pick the repo folder first.");
                return;
            }
            var request = StartRun(Pane.Editor.Text, Pane.FilePath, step, RunMode.Manual, line => AppendLogLine(line));
            RunResult result = null;
            try { result = await Task.Run(() => ScriptHost.Run(request)); }
            catch (Exception ex) { SetStatus("Failed: XrmRun hit an unexpected error. " + ex.GetType().Name + ": " + ex.Message); }
            finally { EndRun(result, request.Cancel, null); }
        }

        /// <summary>
        /// Spec 8.2, 8.5: the tab takes a bridge run of <paramref name="path"/>, read from disk as <paramref name="source"/>: it locks,
        /// the side pane shows Steps, each log line goes to the client and, prefixed [bridge], to the tab's log. The buffer stays as it is.
        /// </summary>
        public RunRequest StartBridgeRun(string path, int? step, string source, BridgeChannel channel)
        {
            // The self-test's bridgerun break mode leaves the Steps tab out, and the prefix (BridgeRunPrefix).
            if (!SelfTest.BreakBridgeRun) SelectSideTab("Steps");
            var run = StartRun(source, path, step, RunMode.Bridge, line =>
            {
                channel.Log(line);
                AppendLogLine(line, BridgeRunPrefix);
            });
            // Spec 7.3, 8.2: the client hears when the run waits for an approval, which XrmRun's dialog asks.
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
        RunRequest StartRun(string source, string scriptPath, int? step, RunMode mode, Action<string> onLog)
        {
            var bridge = mode == RunMode.Bridge;
            // A run root the user is still typing (Run takes no focus, so its box hasn't been left) applies before the tab locks; an
            // agent's request applies nothing the user hasn't finished.
            if (!bridge) _policy.CommitTyped();
            // Spec 7.2, 11: the run follows the overrides and separator saved when it starts, whichever tab saved them.
            var settings = _owner.ReloadSettings();
            var cancel = new RunCancel(XrmRunControl.ForceStopDelay);
            cancel.ForceStopAvailable += () => OfferForceStop(cancel);
            cancel.SurvivingScriptEnded += () => _owner.OnUiThread(() => ShowSurvivingScript(cancel, false));
            cancel.CleanupStarted += () => OnCleanupStarted(cancel);
            _runCancel = cancel;
            _ran = true;
            _lockBar.Text = bridge ? "Bridge run of " + Path.GetFileName(scriptPath) + " in progress. " + LockRule : "Run in progress. " + LockRule;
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
            _steps.ShowCleanup(cleanup?.With(StepStatus.Pending));
            _log.ClearLines();
            _log.RepoRoot = _owner.RepoRoot;
            _runFolderLinked = false;
            SetStatus(bridge ? "Bridge run" + (step == null ? "" : " of step " + step) + "..." : step == null ? "Running..." : "Running step " + step + "...");
            var request = new RunRequest(source, _owner.RepoRoot)
            {
                ScriptPath = scriptPath, Mode = mode, OnLog = onLog, OnSteps = steps => ShowRunSteps(cancel, steps, step), OnCleanup = status => ShowRunCleanup(cancel, status), Step = step, Alias = Connection.Alias,
                Cancel = cancel, Policy = policy, CustomApis = Connection.CustomApis, EnvironmentKey = Connection.PublishEnvironment,
                MessageOverrides = settings.Overrides(), CsvSeparator = CsvSeparators.Of(settings.CsvSeparator, System.Globalization.CultureInfo.CurrentCulture)
            };
            // Spec 10.7: a bridge run is never asked the Prod confirmation.
            if (!bridge) request.ConfirmProd = _owner.AskProdConfirmation;
            // Each run gets a service of its own (spec 6.4): the fake records every request; a real connection's comes with the
            // Dataverse checks.
            if (Connection.IsFake) { request.Service = Connection.FakeService; request.ConnectionName = Connection.Name; request.WebUrl = Connection.Url; }
            else if (Connection.Service != null)
            {
                request.NoServiceReason = "Running against a real connection isn't available yet.";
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
                if (_sidePaneStale || (bridgeFile != null && (Pane.IsDirty || !ScriptTabs.SamePath(bridgeFile, Pane.FilePath)))) ReadSidePaneAsync();
                // Spec 10.3: the run history shows the run that ended.
                _owner.RunEnded();
            }
        }

        /// <summary>
        /// The ScriptName a run of the buffer uses (spec 4.3, 9), as of the side pane's last read: it names the run folders the run
        /// history lists.
        /// </summary>
        public string ScriptName => ScriptHost.ScriptName(_consts, Pane.FilePath);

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
            var header = new List<string>
            {
                "Past run " + entry.RunId + " · " + entry.Status + (entry.Details.Length == 0 ? "" : " · " + entry.Details),
                "Run folder: " + entry.Folder
            };
            if (total > lines.Count) header.Add("Showing the last " + lines.Count + " of " + total + " lines. The whole log is in log.txt.");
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
            _policy.Enabled = !locked;
            _apis.Enabled = !locked;
            // Spec 8.5: the connection selector and the TargetEnv fix are locked too.
            _connectionPick.Enabled = !locked;
            _mismatchFix.Enabled = !locked;
            _forceStopOffered = false;
            CancelLabel = CancelText;
            CancelEnabled = locked;
            CancelTip = locked ? "Stops the run at its next safe point: before a request, between steps, or at a checkpoint." : "Stops the run in progress.";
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

        // Spec 6.3, 10.5: deletes the buffer's script's state.json once the user confirms.
        async void ResetState()
        {
            if (_running) return;
            var repoRoot = _owner.RepoRoot;
            if (string.IsNullOrEmpty(repoRoot)) { SetStatus("No saved state: pick the repo folder first."); return; }
            var confirm = _owner.ConfirmReset ?? (() => MessageBox.Show(this, "Delete the values this script keeps in ctx.State? Its next run starts with an empty state.",
                "Reset state", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes);
            if (!confirm()) { SetStatus("State kept."); return; }
            // No run starts while the file is being deleted.
            _running = true;
            try
            {
                // Off the UI thread: finding the ScriptName parses the source.
                string source = Pane.Editor.Text, path = Pane.FilePath;
                var policy = Connection.Policy();
                var deleted = await Task.Run(() => ScriptHost.ResetState(repoRoot, source, path, policy));
                SetStatus(deleted == null ? "No saved state to reset." : "State reset: deleted " + deleted);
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

        // Called from the run thread at each step status change.
        void ShowRunSteps(RunCancel run, IReadOnlyList<StepResult> steps, int? onlyStep) =>
            _owner.OnUiThread(() => ShowRunUpdate(run, () => _steps.ShowSteps(StepListing.AfterRunUpdate(_steps.Steps, steps, onlyStep))));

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
            var (consts, steps, cleanup) = await Task.Run(() => (ScriptHost.ReadConsts(source), ScriptHost.ReadSteps(source), ScriptHost.ReadCleanup(source, tag)));
            // A later edit has the newer list; a run that started meanwhile reads it again once it ends.
            if (version != _sidePaneVersion || IsDisposed) return;
            if (_running) { _sidePaneStale = true; return; }
            ShowConsts(consts);
            _steps.ShowSteps(StepListing.AfterBufferRead(_steps.Steps, steps));
            _steps.ShowCleanup(StepListing.CleanupAfterBufferRead(_steps.Cleanup, cleanup));
        }

        void ShowConsts(ConstListing consts)
        {
            var scriptName = ScriptName;
            _consts = consts;
            // Spec 10.3: the run history follows the ScriptName const.
            if (ScriptName != scriptName) _owner.TabChanged(this);
            _params.ShowConsts(consts, consts.EnvAliases(Connection.Alias), Connection.Users);
            if (Connection.Users == null && consts.Consts.Any(c => c.Keys.Picker == ConstPicker.User)) _ = _owner.LoadUsersAsync(Connection, this);
            ShowMismatchBar();
        }

        /// <summary>The connection's users came: the Params tab names the type=user consts with them.</summary>
        public void UsersLoaded()
        {
            if (_consts != null) ShowConsts(_consts);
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

        // Called from the run thread. A bridge run's lines carry the [bridge] prefix (spec 10.8).
        void AppendLogLine(string line, string prefix = "") => _owner.OnUiThread(() =>
        {
            // The first line of a run names its run folder (spec 9): make it a link.
            var folder = _runFolderLinked ? null : RunHeader.FolderOf(line);
            _runFolderLinked = true;
            _log.AppendLine(prefix + line, folder);
        });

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
                DirtyMarker.RemoveValueChanged(Pane.Editor, _onModified);
            }
            base.Dispose(disposing);
        }
    }
}
