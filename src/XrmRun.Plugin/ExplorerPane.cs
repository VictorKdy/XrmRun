using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;
using XrmRun.Core;
using XrmRun.Host;

namespace XrmRun.Plugin
{
    // Spec 10.1, 10.3: the left pane. On top, the tool's connections (each with its alias and the colour of the tag runs follow), the
    // shown tab's one selected; a click moves the shown tab to that connection, as its connection dropdown does. Under them, the tree
    // of the scripts root (ScriptTree: folders mirrored, hidden folders left out) with a search by file name; a click on a script
    // opens it in a tab or shows its tab. A FileSystemWatcher on the scripts root reads the tree again once changes stop for a moment.
    // Under the tree, the run history of the shown tab's script: its run folders, newest first, read off the UI thread when the
    // shown tab's script (or its run root) changes and when a run ends; a click shows that run's log in the tab's log pane.
    sealed class ExplorerPane : UserControl
    {
        // Changes inside this delay are read once: a git checkout or a folder copy rebuilds the tree once, not per file.
        const int DebounceMs = 300;

        readonly ListBox _connections = new ListBox
        {
            Dock = DockStyle.Top, DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = 24, IntegralHeight = false, BorderStyle = BorderStyle.None,
            SelectionMode = SelectionMode.None // the shown tab's connection is drawn as selected; arrow keys can't move a selection away from it
        };
        TabConnection _shownConnection;
        // What the list shows now (names, tags, the shown one, locked), so an unchanged refresh does nothing.
        string _listed;
        static readonly Color SelectedBack = Color.FromArgb(0xe8, 0xee, 0xfb);
        static readonly Font TitleFont = new Font(SystemFonts.DefaultFont.FontFamily, 8f, FontStyle.Bold);
        readonly Label _scriptsTitle = Title("Scripts");
        readonly TextBox _search = new TextBox { Dock = DockStyle.Top };
        readonly TreeView _tree = new TreeView { Dock = DockStyle.Fill, HideSelection = false, BorderStyle = BorderStyle.None, ShowLines = false, FullRowSelect = true };
        // Says why the tree is empty (no repo folder, no such folder, no script, no match), laid over it.
        readonly Label _note = new Label { Dock = DockStyle.Top, AutoSize = false, Height = 40, ForeColor = SystemColors.GrayText, Padding = new Padding(6, 6, 6, 0), Visible = false };
        readonly Timer _debounce = new Timer { Interval = DebounceMs };
        readonly ToolTip _tip = new ToolTip();

        FileSystemWatcher _watcher;
        // The folder shown, its tree as read last (null when it does not exist) and the read in progress (a newer one wins).
        string _folder;
        ScriptTree _read;
        int _reading;
        // The folders the user collapsed; any other folder shows open, a new one too.
        readonly HashSet<string> _collapsed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // The file of the tab shown, selected in the tree when it is there.
        string _shownFile;
        bool _filling;
        // The selected connection's font; made on first need.
        Font _bold;

        // Spec 10.3: the run history, under the tree, with a splitter to give it more room.
        readonly Panel _historyPanel = new Panel { Dock = DockStyle.Bottom, Height = 190 };
        readonly Label _historyTitle = Title(HistoryTitle);
        const string HistoryTitle = "Run history";
        readonly ListBox _history = new ListBox
        {
            Dock = DockStyle.Fill, DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = 34, IntegralHeight = false, BorderStyle = BorderStyle.None
        };
        readonly Label _historyNote = new Label { Dock = DockStyle.Top, AutoSize = false, Height = 40, ForeColor = SystemColors.GrayText, Padding = new Padding(6, 6, 6, 0), Visible = false };
        // Spec 10.3: the scenario filter, shown once the history holds a run of a scenario: All scenarios, then each name seen.
        readonly ComboBox _historyFilter = new ComboBox { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList, Visible = false };
        const string AllScenarios = "All scenarios";
        // Spec 10.3: the history lists the shown tab's alias's runs; this box, beside the scenario filter, lists the other aliases'
        // runs too. Shown once the script has runs of another alias (or while ticked). Its state belongs to the tab.
        readonly CheckBox _historyAll = new CheckBox { Dock = DockStyle.Right, AutoSize = true, Text = AllEnvironmentsText, Visible = false, Padding = new Padding(4, 0, 0, 0) };
        internal const string AllEnvironmentsText = "All environments";
        // The bar that holds the filter and the box, hidden while both are.
        readonly Panel _historyBar = new Panel { Dock = DockStyle.Top, Height = 24, Visible = false };
        // The shown tab's alias and tag (the tag runs follow), and its All environments box.
        string _historyAlias = string.Empty;
        EnvironmentTag _historyTag = EnvironmentTag.Other;
        bool _historyAllEnvironments, _historyAllShown;
        // The runs as read last (the filter shows some of them), and whether any took a scenario (the Scenario column shows then).
        RunHistory _historyRead = RunHistory.Empty(null);
        bool _scenarioColumn;
        readonly ContextMenuStrip _historyMenu = new ContextMenuStrip();
        // What the history shows (repo, run root, ScriptName) and the run ends it has seen, so an unchanged refresh reads nothing.
        string _historyKey;
        int _historyRunsEnded = -1;
        int _historyLimit = RunHistory.PageSize;
        int _historyReading;
        string _historyRepoRoot, _historyScriptName;
        LayerAPolicy _historyPolicy;
        // The item the list ends with when older runs are left out.
        sealed class ShowMoreItem
        {
            public int Left;
            public override string ToString() => "Show more (" + Left + " older)";
        }
        int _tipIndex = -1;

        /// <summary>A click on a connection: the shown tab moves to it.</summary>
        public event Action<TabConnection> ConnectionClicked;

        /// <summary>A click (or Enter) on a script: the full path of the file, to open or to show.</summary>
        public event Action<string> ScriptClicked;

        /// <summary>A click (or Enter) on a run of the history: the tab shown shows its log.</summary>
        public event Action<RunHistoryEntry> PastRunClicked;

        /// <summary>The All environments box was ticked or unticked: the shown tab keeps it, and the history is shown again with it.</summary>
        public event Action<bool> AllEnvironmentsChanged;

        /// <summary>Opens a run folder in Explorer; the self-test swaps it to record the folder instead of opening a window.</summary>
        public Action<string> OpenFolder { get; set; } = folder => Process.Start("explorer.exe", "\"" + folder + "\"");

        public ExplorerPane()
        {
            BackColor = SystemColors.Window;
            var connectionsTitle = Title("Connections");
            Controls.Add(_tree);
            Controls.Add(new Splitter { Dock = DockStyle.Bottom, Height = 4 });
            _historyPanel.Controls.Add(_history);
            _historyPanel.Controls.Add(_historyNote);
            _historyBar.Controls.Add(_historyFilter);
            _historyBar.Controls.Add(_historyAll);
            _historyPanel.Controls.Add(_historyBar);
            _historyPanel.Controls.Add(_historyTitle);
            _historyFilter.SelectionChangeCommitted += DebugTraces.Wrap("run history filter pick", (s, e) => FillHistory(keepSelection: true));
            _tip.SetToolTip(_historyFilter, "Shows the runs of one scenario.");
            _historyAll.CheckedChanged += DebugTraces.Wrap("run history All environments", (s, e) =>
            {
                if (_historyAll.Checked != _historyAllEnvironments) AllEnvironmentsChanged?.Invoke(_historyAll.Checked);
            });
            _tip.SetToolTip(_historyAll, "Also lists the runs of this script on the other connections' aliases, with their alias and tag.");
            Controls.Add(_historyPanel);
            Controls.Add(_note);
            Controls.Add(_search);
            Controls.Add(_scriptsTitle);
            Controls.Add(_connections);
            Controls.Add(connectionsTitle);
            _connections.DrawItem += DrawConnection;
            _connections.MouseClick += (s, e) =>
            {
                var index = _connections.IndexFromPoint(e.Location);
                if (index >= 0 && _connections.Items[index] is TabConnection connection) ConnectionClicked?.Invoke(connection);
            };
            _tip.SetToolTip(_connections, "Moves the tab shown to the connection you click.");
            _tip.SetToolTip(_search, "Shows the scripts whose file name contains the text.");
            _search.TextChanged += DebugTraces.Wrap("Explorer search typed", (s, e) => Fill());
            _search.HandleCreated += (s, e) => SendMessage(_search.Handle, EmSetCueBanner, (IntPtr)1, "Search scripts");
            _tree.NodeMouseClick += (s, e) =>
            {
                if (e.Button == MouseButtons.Left && e.Node.Tag is string path) ScriptClicked?.Invoke(path);
            };
            _tree.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Enter && _tree.SelectedNode?.Tag is string path) ScriptClicked?.Invoke(path);
            };
            _tree.AfterCollapse += (s, e) => { if (!_filling) _collapsed.Add(FolderKey(e.Node)); };
            _tree.AfterExpand += (s, e) => { if (!_filling) _collapsed.Remove(FolderKey(e.Node)); };
            _debounce.Tick += (s, e) =>
            {
                _debounce.Stop();
                ReadTree();
            };
            _history.DrawItem += DrawRun;
            _history.MouseClick += (s, e) =>
            {
                if (e.Button == MouseButtons.Left) ClickHistoryItem(_history.IndexFromPoint(e.Location));
            };
            _history.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Enter) ClickHistoryItem(_history.SelectedIndex);
            };
            // A right-click selects the run under the mouse, then offers its log and its folder.
            _history.MouseDown += (s, e) =>
            {
                if (e.Button != MouseButtons.Right) return;
                var index = _history.IndexFromPoint(e.Location);
                _history.SelectedIndex = index >= 0 && _history.Items[index] is RunHistoryEntry ? index : -1;
            };
            _historyMenu.Items.Add("Show its log", null, (s, e) => ClickHistoryItem(_history.SelectedIndex));
            _historyMenu.Items.Add("Open the run folder", null, (s, e) => OpenRunFolder(_history.SelectedIndex));
            _historyMenu.Opening += (s, e) => e.Cancel = !(_history.SelectedItem is RunHistoryEntry);
            _history.ContextMenuStrip = _historyMenu;
            _history.MouseMove += (s, e) => ShowRunTip(_history.IndexFromPoint(e.Location));
        }

        static Label Title(string text) => new Label
        {
            Dock = DockStyle.Top, Height = 22, Text = text, Padding = new Padding(6, 5, 0, 0), ForeColor = SystemColors.GrayText,
            Font = TitleFont
        };

        const int EmSetCueBanner = 0x1501;

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wParam, string lParam);

        /// <summary>
        /// Lists the tool's connections, the shown tab's one selected. While the shown tab runs, the list can't be clicked, as its
        /// connection dropdown can't (spec 8.5).
        /// </summary>
        public void ShowConnections(IReadOnlyList<TabConnection> connections, TabConnection shown, bool running)
        {
            // Called at each toolbar refresh (a run's start and end among them): nothing is touched when nothing changed.
            var listed = string.Join("|", connections.Select(c => c + " " + TagOf(c))) + "|" + connections.ToList().IndexOf(shown) + "|" + running;
            if (listed == _listed) return;
            _listed = listed;
            _connections.BeginUpdate();
            try
            {
                _connections.Items.Clear();
                foreach (var connection in connections) _connections.Items.Add(connection);
                _shownConnection = shown;
                _connections.Height = _connections.ItemHeight * Math.Max(1, connections.Count) + 4;
            }
            finally { _connections.EndUpdate(); }
            _connections.Enabled = !running;
            _connections.Invalidate();
        }

        // A coloured dot, the name and alias, and the tag on the right in its colour (an unconfirmed guess shows with a question mark).
        void DrawConnection(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0 || !(_connections.Items[e.Index] is TabConnection connection)) return;
            var selected = connection == _shownConnection;
            using (var back = new SolidBrush(selected ? SelectedBack : SystemColors.Window)) e.Graphics.FillRectangle(back, e.Bounds);
            var (tag, confirmed) = TagOf(connection);
            var color = TagColors.Of(tag);
            using (var dot = new SolidBrush(color)) e.Graphics.FillEllipse(dot, e.Bounds.X + 8, e.Bounds.Y + (e.Bounds.Height - 8) / 2, 8, 8);
            var tagText = connection.Name == null ? "" : tag + (confirmed ? "" : "?");
            var tagSize = TextRenderer.MeasureText(tagText, Font);
            var text = new Rectangle(e.Bounds.X + 22, e.Bounds.Y, e.Bounds.Width - 30 - tagSize.Width, e.Bounds.Height);
            var fore = _connections.Enabled ? SystemColors.ControlText : SystemColors.GrayText;
            if (selected && _bold == null) _bold = new Font(Font, FontStyle.Bold);
            TextRenderer.DrawText(e.Graphics, connection.ToString(), selected ? _bold : Font, text, fore, TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
            if (tagText.Length == 0) return;
            var chip = new Rectangle(e.Bounds.Right - tagSize.Width - 6, e.Bounds.Y + 4, tagSize.Width, e.Bounds.Height - 8);
            using (var back = new SolidBrush(color)) e.Graphics.FillRectangle(back, chip);
            TextRenderer.DrawText(e.Graphics, tagText, Font, chip, Color.White, TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter);
        }

        // Spec 10.7: the tag runs follow (an unconfirmed guess counts as Other, or as Prod when Prod is the guess); Other with no connection.
        static (EnvironmentTag Tag, bool Confirmed) TagOf(TabConnection connection)
        {
            if (connection.Name == null) return (EnvironmentTag.Other, true);
            var policy = connection.Policy();
            return (policy.Enforced(out _).Tag, policy.TagConfirmed);
        }

        /// <summary>
        /// Shows the scripts root: reads its tree off the UI thread and watches it (again, for the same folder: it may have gone and
        /// come back). Null when there is no repo folder yet.
        /// </summary>
        public void ShowFolder(string folder)
        {
            var same = string.Equals(folder, _folder, StringComparison.OrdinalIgnoreCase);
            // A Settings change that leaves the folder as it is (the font size) keeps the watcher and the tree.
            if (same && folder != null && _watcher != null) return;
            if (!same)
            {
                _read = null;
                _collapsed.Clear();
            }
            _folder = folder;
            _scriptsTitle.Text = folder == null ? "Scripts" : "Scripts · " + Path.GetFileName(folder.TrimEnd('\\'));
            _tip.SetToolTip(_scriptsTitle, folder ?? "");
            Watch(folder);
            ReadTree();
        }

        /// <summary>The folder shown; null when none.</summary>
        public string Folder => _folder;

        // Spec 10.3: added, removed and renamed files and folders; a file's content changing doesn't change the tree. Events come on
        // the watcher's threads and go to the UI thread, each one restarting the delay; inside a hidden folder they are ignored, so
        // runs writing under .xrmrun never rebuild the tree. The self-test's explorer break mode watches nothing.
        void Watch(string folder)
        {
            _watcher?.Dispose();
            _watcher = null;
            if (folder == null || !Directory.Exists(folder) || SelfTest.BreakExplorer) return;
            try
            {
                _watcher = new FileSystemWatcher(folder)
                {
                    IncludeSubdirectories = true, NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName, InternalBufferSize = 64 * 1024
                };
            }
            catch (ArgumentException) { return; } // gone since
            _watcher.Created += (s, e) => Later(e.Name);
            _watcher.Deleted += (s, e) => Later(e.Name);
            _watcher.Renamed += (s, e) => Later(e.OldName, e.Name);
            // Too many changes at once (the buffer overflowed), or the folder went: drop this watcher and read it all again; the read
            // watches the folder again when it is there.
            var watcher = _watcher;
            watcher.Error += (s, e) => OnUiThread(() =>
            {
                if (_watcher != watcher) return;
                _watcher.Dispose();
                _watcher = null;
                Restart();
            });
            _watcher.EnableRaisingEvents = true;
        }

        // On a watcher thread: a change that concerns the tree restarts the delay on the UI thread.
        void Later(params string[] paths)
        {
            if (paths.Any(ScriptTree.Concerns)) OnUiThread(Restart);
        }

        void Restart()
        {
            _debounce.Stop();
            _debounce.Start();
        }

        // Nothing once the pane is closed.
        void OnUiThread(Action action)
        {
            if (!IsHandleCreated) return;
            try { BeginInvoke(action); }
            catch (Exception closed) when (closed is InvalidOperationException || closed is ObjectDisposedException) { }
        }

        /// <summary>How many times the tree was read from disk (self-test: changes in a burst are read once).</summary>
        public int Reads { get; private set; }

        // Reads the folder's tree off the UI thread; a read started later wins.
        async void ReadTree()
        {
            var folder = _folder;
            var reading = ++_reading;
            if (folder == null)
            {
                _read = null;
                Fill();
                return;
            }
            ScriptTree tree;
            try { tree = await Task.Run(() => ScriptHost.ReadScriptTree(folder)); }
            catch (Exception) { tree = null; } // nothing may escape an async void on the UI thread: the note says the folder can't be found
            if (reading != _reading || IsDisposed) return;
            Reads++;
            _read = tree;
            // The folder is back after the watcher lost it (deleted, then made again): watch it from now on.
            if (tree != null && _watcher == null) Watch(folder);
            Fill();
        }

        // The tree as read, through the search; folders open unless the user collapsed them (all open while searching).
        void Fill()
        {
            var query = _search.Text.Trim();
            var shown = _read?.Filter(query);
            _note.Text = ScriptTree.EmptyNote(_folder, _read, query) ?? "";
            _note.Visible = _note.Text.Length > 0;
            var top = _tree.TopNode?.FullPath;
            _filling = true;
            _tree.BeginUpdate();
            try
            {
                _tree.Nodes.Clear();
                if (shown != null) Add(_tree.Nodes, shown.Roots, query.Length > 0);
                SelectShownFile();
                if (top != null)
                {
                    var again = Find(_tree.Nodes, n => n.FullPath == top);
                    if (again != null) _tree.TopNode = again;
                }
            }
            finally
            {
                _tree.EndUpdate();
                _filling = false;
            }
        }

        void Add(TreeNodeCollection into, IEnumerable<ScriptTreeNode> nodes, bool searching)
        {
            foreach (var node in nodes)
            {
                if (node.IsFolder)
                {
                    var folder = into.Add(node.Name + "\\");
                    folder.Name = node.Path;
                    folder.ForeColor = SystemColors.GrayText;
                    Add(folder.Nodes, node.Children, searching);
                    if (searching || !_collapsed.Contains(node.Path)) folder.Expand();
                }
                else
                {
                    var file = into.Add(node.Name);
                    file.Name = node.Path;
                    file.Tag = Path.Combine(_folder, node.Path);
                    file.ToolTipText = node.Path;
                }
            }
        }

        static string FolderKey(TreeNode node) => node.Name;

        static TreeNode Find(TreeNodeCollection nodes, Func<TreeNode, bool> match)
        {
            foreach (TreeNode node in nodes)
            {
                if (match(node)) return node;
                var inner = Find(node.Nodes, match);
                if (inner != null) return inner;
            }
            return null;
        }

        /// <summary>The tab shown changed (or its file): its script is selected in the tree when the tree shows it.</summary>
        public void ShowFile(string path)
        {
            if (path == _shownFile) return;
            _shownFile = path;
            if (_filling) return;
            _filling = true;
            try { SelectShownFile(); }
            finally { _filling = false; }
        }

        void SelectShownFile()
        {
            var node = _shownFile == null ? null : Find(_tree.Nodes, n => n.Tag is string path && ScriptTabs.SamePath(path, _shownFile));
            _tree.SelectedNode = node;
        }

        /// <summary>
        /// Spec 10.3: the run history of the shown tab's script, the one named <paramref name="scriptName"/> under the run root of
        /// <paramref name="policy"/>. Read again off the UI thread when that script changes or <paramref name="runsEnded"/> grew (a
        /// run ended, in any tab: a bridge run too); called at each toolbar refresh, so nothing is read when nothing changed.
        /// </summary>
        /// <param name="alias">The shown tab's alias: the history lists its runs (spec 10.3).</param>
        /// <param name="allEnvironments">The shown tab's All environments box: the other aliases' runs are listed too.</param>
        public void ShowHistory(string repoRoot, string scriptName, LayerAPolicy policy, int runsEnded, string alias, bool allEnvironments)
        {
            var enforced = policy?.Enforced(out _);
            alias = alias ?? string.Empty;
            var key = repoRoot + "|" + enforced?.RunRoot + "|" + scriptName;
            var sameScript = key == _historyKey;
            var sameView = string.Equals(alias, _historyAlias, StringComparison.OrdinalIgnoreCase) && allEnvironments == _historyAllEnvironments
                && (enforced?.Tag ?? EnvironmentTag.Other) == _historyTag;
            if (sameScript && sameView && runsEnded == _historyRunsEnded) return;
            _historyKey = key;
            _historyRunsEnded = runsEnded;
            _historyRepoRoot = repoRoot;
            _historyScriptName = scriptName;
            _historyPolicy = policy;
            _historyAlias = alias;
            _historyTag = enforced?.Tag ?? EnvironmentTag.Other;
            _historyAllEnvironments = allEnvironments;
            if (_historyAll.Checked != allEnvironments) _historyAll.Checked = allEnvironments;
            if (!sameScript)
            {
                _historyLimit = RunHistory.PageSize;
                _historyTitle.Text = HistoryTitle + " · " + scriptName;
                _historyFilter.Items.Clear(); // another script: all its runs
            }
            ReadHistory(keepSelection: sameScript);
        }

        /// <summary>How many times the history was read from disk (self-test).</summary>
        public int HistoryReads { get; private set; }

        // Reads the history off the UI thread; a read started later wins.
        async void ReadHistory(bool keepSelection)
        {
            var reading = ++_historyReading;
            string repoRoot = _historyRepoRoot, scriptName = _historyScriptName;
            var policy = _historyPolicy;
            var limit = _historyLimit;
            // historyalias: the history lists every alias's runs whatever the box says (the per-alias history case FAILS).
            var alias = SelfTest.BreakHistoryAlias ? null : _historyAlias;
            var all = _historyAllEnvironments;
            RunHistory history;
            try { history = await Task.Run(() => ScriptHost.ReadRunHistory(repoRoot, scriptName, policy, limit, alias, all)); }
            catch (Exception unexpected) { history = RunHistory.Empty("XrmRun can't read the run history: " + unexpected.Message); } // nothing may escape an async void
            if (reading != _historyReading || IsDisposed) return;
            HistoryReads++;
            _historyRead = history;
            ShowHistoryFilter();
            FillHistory(keepSelection);
            _historyNote.Text = history.Note ?? "";
            _historyNote.Visible = history.Note != null;
        }

        // Spec 10.3: the filter lists All scenarios, then each scenario seen in the runs read ((file values) first), and keeps the pick
        // while it is still there. Hidden, and the Scenario column too, while no run took a scenario.
        void ShowHistoryFilter()
        {
            var seen = _historyRead.Entries.Where(e => e.Problem == null).Select(e => e.Scenario).Distinct().ToList();
            _scenarioColumn = seen.Any(s => s != null);
            var items = new[] { AllScenarios }.Concat(seen.OrderBy(s => s != null).ThenBy(s => s, StringComparer.CurrentCulture).Select(s => s ?? ScenarioSeries.FileValues)).ToList();
            var picked = _historyFilter.SelectedItem as string;
            if (!_historyFilter.Items.Cast<string>().SequenceEqual(items))
            {
                _historyFilter.BeginUpdate();
                _historyFilter.Items.Clear();
                _historyFilter.Items.AddRange(items.Cast<object>().ToArray());
                _historyFilter.EndUpdate();
            }
            _historyFilter.SelectedIndex = Math.Max(0, items.IndexOf(picked ?? AllScenarios));
            _historyFilter.Visible = _scenarioColumn;
            // Visible reads false while the window is minimized, so whether the box shows is kept here.
            _historyAllShown = _historyRead.OtherEnvironments > 0 || _historyAllEnvironments;
            _historyAll.Visible = _historyAllShown;
            _historyBar.Visible = _scenarioColumn || _historyAllShown;
        }

        // The runs read that the filter keeps, then Show more when older runs are left out.
        void FillHistory(bool keepSelection)
        {
            var history = _historyRead;
            var filter = _historyFilter.SelectedIndex > 0 ? (string)_historyFilter.SelectedItem : null;
            var shown = history.Entries.Where(e => filter == null || (e.Problem == null && e.ScenarioText == filter)).ToList();
            var selected = keepSelection ? (_history.SelectedItem as RunHistoryEntry)?.RunId : null;
            _history.BeginUpdate();
            try
            {
                _history.Items.Clear();
                foreach (var entry in shown) _history.Items.Add(entry);
                if (history.HasMore) _history.Items.Add(new ShowMoreItem { Left = history.Total - history.Entries.Count });
                if (selected != null)
                    for (var i = 0; i < shown.Count; i++)
                        if (shown[i].RunId == selected) _history.SelectedIndex = i;
            }
            finally { _history.EndUpdate(); }
            _tipIndex = -1;
            _tip.SetToolTip(_history, "");
        }

        /// <summary>The filter's items, the one picked first marked with "> "; empty while it is hidden (self-test).</summary>
        public IReadOnlyList<string> HistoryFilterItems => !_scenarioColumn ? new List<string>()
            : _historyFilter.Items.Cast<string>().Select((s, i) => (i == _historyFilter.SelectedIndex ? "> " : "") + s).ToList();

        /// <summary>Picks a filter item, as the user's pick does (self-test).</summary>
        public void FilterHistory(string item)
        {
            _historyFilter.SelectedItem = item;
            FillHistory(keepSelection: true);
        }

        void ClickHistoryItem(int index)
        {
            if (index < 0 || index >= _history.Items.Count) return;
            switch (_history.Items[index])
            {
                case RunHistoryEntry entry: PastRunClicked?.Invoke(entry); break;
                case ShowMoreItem _:
                    _historyLimit += RunHistory.PageSize;
                    ReadHistory(keepSelection: true);
                    break;
            }
        }

        void OpenRunFolder(int index)
        {
            if (!(index >= 0 && index < _history.Items.Count && _history.Items[index] is RunHistoryEntry entry)) return;
            try
            {
                if (Directory.Exists(entry.Folder)) OpenFolder(entry.Folder);
            }
            catch (System.ComponentModel.Win32Exception failed) { _tip.Show("Could not open the run folder: " + failed.Message, _history, 2000); }
        }

        // The run under the mouse: its details in full (a long problem is cut on the list) and its folder.
        void ShowRunTip(int index)
        {
            if (index == _tipIndex) return;
            _tipIndex = index;
            var entry = index >= 0 && index < _history.Items.Count ? _history.Items[index] as RunHistoryEntry : null;
            _tip.SetToolTip(_history, entry == null ? "" : (_historyAllEnvironments ? entry.DetailsWithTag : entry.Details) + "\n" + entry.Folder + "\nClick to show its log. Right-click to open its folder.");
        }

        static readonly Color SuccessColor = Color.FromArgb(0x15, 0x80, 0x3d), FailedColor = Color.FromArgb(0xb9, 0x1c, 0x1c), BlockedColor = Color.FromArgb(0xc2, 0x41, 0x0c);

        static Color StatusColor(string status)
        {
            switch (status)
            {
                case nameof(RunStatus.Success): return SuccessColor;
                case nameof(RunStatus.Failed): case nameof(RunStatus.CompileError): return FailedColor;
                case nameof(RunStatus.Blocked): return BlockedColor;
                default: return SystemColors.GrayText;
            }
        }

        // Two lines per run, drawn by GDI (TextRenderer): the status in its colour and the run id, then alias, mode, DryRun and duration.
        void DrawRun(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0 || e.Index >= _history.Items.Count) return;
            var selected = (e.State & DrawItemState.Selected) != 0;
            using (var back = new SolidBrush(selected ? SelectedBack : SystemColors.Window)) e.Graphics.FillRectangle(back, e.Bounds);
            const TextFormatFlags flags = TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix;
            var top = new Rectangle(e.Bounds.X + 6, e.Bounds.Y + 2, e.Bounds.Width - 10, e.Bounds.Height / 2);
            var bottom = new Rectangle(top.X, e.Bounds.Y + e.Bounds.Height / 2, top.Width, e.Bounds.Height / 2 - 1);
            var item = _history.Items[e.Index];
            if (!(item is RunHistoryEntry entry))
            {
                TextRenderer.DrawText(e.Graphics, item.ToString(), Font, new Rectangle(top.X, e.Bounds.Y, top.Width, e.Bounds.Height), SystemColors.HotTrack, flags | TextFormatFlags.VerticalCenter);
                return;
            }
            if (_bold == null) _bold = new Font(Font, FontStyle.Bold);
            var statusWidth = TextRenderer.MeasureText(e.Graphics, entry.Status, _bold, top.Size, flags).Width;
            TextRenderer.DrawText(e.Graphics, entry.Status, _bold, top, StatusColor(entry.Status), flags);
            // Spec 10.3: the Checks column on the right (2/3, in the error colour when one failed).
            var checks = entry.ChecksText;
            var checksWidth = checks.Length == 0 ? 0 : TextRenderer.MeasureText(e.Graphics, checks, Font, top.Size, flags).Width;
            if (checksWidth > 0)
                TextRenderer.DrawText(e.Graphics, checks, Font, new Rectangle(top.Right - checksWidth, top.Y, checksWidth, top.Height), entry.AnyCheckFailed ? FailedColor : SystemColors.GrayText, flags);
            // Then the Scenario column once a run of the history took one, the run id under it; else the run id.
            var middle = new Rectangle(top.X + statusWidth, top.Y, Math.Max(0, top.Width - statusWidth - checksWidth - 4), top.Height);
            var scenario = _scenarioColumn && entry.Problem == null;
            TextRenderer.DrawText(e.Graphics, scenario ? entry.ScenarioText : entry.RunId, Font, middle, scenario ? ParamsPane.ScenarioColor : SystemColors.ControlText, flags);
            // Spec 10.3: under All environments each run names its alias and tag; a run of another tag than the tab's ends with that tag
            // as a chip in its colour (Prod in red).
            var details = _historyAllEnvironments ? entry.DetailsWithTag : entry.Details;
            if (_historyAllEnvironments && entry.HasOtherTag(_historyTag.ToString()))
            {
                var chipText = entry.Tag;
                var chipWidth = TextRenderer.MeasureText(e.Graphics, chipText, Font, bottom.Size, flags).Width + 6;
                var chip = new Rectangle(bottom.Right - chipWidth, bottom.Y + 1, chipWidth, bottom.Height - 2);
                using (var back = new SolidBrush(TagColors.Of(Enum.TryParse(entry.Tag, true, out EnvironmentTag tag) ? tag : EnvironmentTag.Other))) e.Graphics.FillRectangle(back, chip);
                TextRenderer.DrawText(e.Graphics, chipText, Font, chip, Color.White, TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPrefix);
                bottom.Width = Math.Max(0, bottom.Width - chipWidth - 4);
            }
            TextRenderer.DrawText(e.Graphics, scenario ? entry.RunIdOnly + " · " + details : details, Font, bottom, SystemColors.GrayText, flags);
        }

        /// <summary>
        /// The history as listed, one line per item: <c>Success 20261130-115210-a3f9 | dev · Manual · DryRun · 8.3 s</c>, then
        /// <c> | scenario Outlook</c> while the Scenario column shows and <c> | checks 2/3</c> (<c>2/3 failed</c> in the error colour) for a run with checks (self-test).
        /// Under All environments the details name the tag too (<c>uat · UAT · Manual ...</c>), and a run of another tag than the tab's
        /// ends with <c> | other tag UAT</c>.
        /// </summary>
        public IReadOnlyList<string> HistoryLines => _history.Items.Cast<object>().Select(i => i is RunHistoryEntry e
            ? e.Status + " " + e.RunId + " | " + (_historyAllEnvironments ? e.DetailsWithTag : e.Details) + (_scenarioColumn && e.Problem == null ? " | scenario " + e.ScenarioText : "")
                + (e.ChecksText.Length == 0 ? "" : " | checks " + e.ChecksText + (e.AnyCheckFailed ? " failed" : ""))
                + (_historyAllEnvironments && e.HasOtherTag(_historyTag.ToString()) ? " | other tag " + e.Tag : "")
            : i.ToString()).ToList();

        /// <summary>The All environments box as shown: null while hidden, else whether it is ticked (self-test).</summary>
        public bool? HistoryAllEnvironmentsShown => _historyAllShown ? _historyAll.Checked : (bool?)null;

        /// <summary>Ticks or unticks the All environments box, as the user's click does (self-test).</summary>
        public void TickAllEnvironments(bool ticked) => _historyAll.Checked = ticked;

        /// <summary>The runs listed, newest first (self-test).</summary>
        public IReadOnlyList<RunHistoryEntry> HistoryEntries => _history.Items.OfType<RunHistoryEntry>().ToList();

        /// <summary>The title over the history and the note that says why it is empty, empty when none (self-test).</summary>
        public string HistoryText => _historyTitle.Text + (_historyNote.Visible ? " · " + _historyNote.Text : "");

        /// <summary>A click on the history item at this index, as the user's click does (self-test).</summary>
        public void ClickHistory(int index) => ClickHistoryItem(index);

        /// <summary>Opens the history's right-click menu on the run at this index, as a right-click does (self-test); false when shut.</summary>
        public bool ShowHistoryMenu(int index)
        {
            _history.SelectedIndex = index;
            _historyMenu.Show(_history, new Point(10, _history.GetItemRectangle(index).Bottom - 4));
            return _historyMenu.Visible;
        }

        /// <summary>The history's right-click menu (self-test).</summary>
        public ContextMenuStrip HistoryMenu => _historyMenu;

        /// <summary>The scenario filter over the history (self-test).</summary>
        public ComboBox HistoryFilter => _historyFilter;

        /// <summary>The menu's "Open the run folder" on the run at this index (self-test).</summary>
        public void OpenRunFolderAt(int index) => OpenRunFolder(index);

        /// <summary>The tree as shown, one line per node, indented two spaces per level (self-test).</summary>
        public IReadOnlyList<string> TreeLines
        {
            get
            {
                var lines = new List<string>();
                void Walk(TreeNodeCollection nodes, int depth)
                {
                    foreach (TreeNode node in nodes)
                    {
                        lines.Add(new string(' ', depth * 2) + node.Text);
                        Walk(node.Nodes, depth + 1);
                    }
                }
                Walk(_tree.Nodes, 0);
                return lines;
            }
        }

        /// <summary>The note over the tree, empty when none (self-test).</summary>
        public string NoteText => _note.Visible ? _note.Text : "";

        /// <summary>The search box (self-test).</summary>
        public TextBox SearchBox => _search;

        /// <summary>The connections as listed, the selected one first marked with "> ", and whether a click is possible (self-test).</summary>
        public string ConnectionsText => string.Join(" | ", _connections.Items.Cast<object>().Select(c => (c == _shownConnection ? "> " : "") + c + " " + TagOf((TabConnection)c).Tag))
            + (_connections.Enabled ? "" : " (locked)");

        /// <summary>A click on the script at this path from the scripts root, as the user's click does (self-test); false when not shown.</summary>
        public bool ClickScript(string relative)
        {
            var node = Find(_tree.Nodes, n => n.Tag is string && string.Equals(n.Name, relative, StringComparison.OrdinalIgnoreCase));
            if (node == null) return false;
            ScriptClicked?.Invoke((string)node.Tag);
            return true;
        }

        /// <summary>
        /// A click on the connection at this index, as the user's click does (self-test). It goes through even while the list is
        /// locked, so the self-test also proves that a running tab refuses to move.
        /// </summary>
        public void ClickConnection(int index) => ConnectionClicked?.Invoke((TabConnection)_connections.Items[index]);

        /// <summary>The script selected in the tree, its path from the scripts root; null when none (self-test).</summary>
        public string SelectedScript => _tree.SelectedNode?.Tag is string ? _tree.SelectedNode.Name : null;

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _watcher?.Dispose();
                _debounce.Dispose();
                _tip.Dispose();
                _historyMenu.Dispose();
                _bold?.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
