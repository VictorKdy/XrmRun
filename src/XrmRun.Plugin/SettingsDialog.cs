using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using XrmRun.Core;

namespace XrmRun.Plugin
{
    // The Settings window (toolbar Settings button): General (repo folder, CSV separator, editor, TargetEnv of a new script, and the
    // installed agent CLI and Abstractions DLL with their Copy buttons and Copy agent snippet, spec 8.3) and SDK
    // messages (the default classification with the user's overrides, spec 7.2). Every change is saved at once through Changed. The
    // rules (separators, overrides, loosening, the list and its search) are XrmRunSettings', CsvSeparators' and SdkMessageList's;
    // this window draws them and raises the edits.
    sealed class SettingsDialog : Form
    {
        const string MessageColumn = "message", DefaultColumn = "default", SendsColumn = "sends", CategoryColumn = "category", ResetColumn = "reset";

        XrmRunSettings _settings;
        readonly CultureInfo _culture;
        readonly TabControl _tabs = new TabControl { Dock = DockStyle.Fill };

        readonly TextBox _repoRoot = new TextBox { ReadOnly = true, Width = 300 };
        readonly Button _browse = new Button { Text = "Browse...", AutoSize = true };
        // Spec 10.3: the folder the Explorer shows, inside the repo; the repo folder itself by default.
        readonly TextBox _scriptsRoot = new TextBox { ReadOnly = true, Width = 300 };
        readonly Button _browseScripts = new Button { Text = "Browse...", AutoSize = true };
        readonly Label _scriptsError = new Label { AutoSize = true, ForeColor = Color.Firebrick, Margin = new Padding(3, 7, 3, 0) };
        readonly ComboBox _separator = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 220 };
        readonly NumericUpDown _fontSize = new NumericUpDown { Minimum = XrmRunSettings.MinFontSize, Maximum = XrmRunSettings.MaxFontSize, Width = 60 };
        readonly NumericUpDown _tabWidth = new NumericUpDown { Minimum = XrmRunSettings.MinTabWidth, Maximum = XrmRunSettings.MaxTabWidth, Width = 60 };
        readonly TextBox _targetEnv = new TextBox { Width = 160 };
        // Spec 8.3, 11: the installed CLI and Abstractions DLL, each with Copy, and the agent snippet; install-wide, not saved.
        readonly AgentSetup _agent;
        readonly TextBox _cliPath = new TextBox { ReadOnly = true, Width = 400 };
        readonly TextBox _abstractionsPath = new TextBox { ReadOnly = true, Width = 400 };
        readonly Label _cliMissing = MissingLabel(), _abstractionsMissing = MissingLabel();
        readonly Label _copied = new Label { AutoSize = true, ForeColor = SystemColors.GrayText, Margin = new Padding(3, 7, 3, 0) };
        // Spec 10.10: the debug traces, kept with the settings; Copy traces copies this session's trace, Open folder shows the files.
        readonly CheckBox _traces = new CheckBox { Text = "Record slow clicks and pauses", AutoSize = true, Margin = new Padding(3, 5, 3, 3) };
        readonly Label _tracesCopied = new Label { AutoSize = true, ForeColor = SystemColors.GrayText, Margin = new Padding(3, 7, 3, 0) };

        readonly TextBox _search = new TextBox { Width = 200 };
        readonly Button _find = new Button { Text = "Find in this environment", AutoSize = true };
        readonly Label _status = new Label { AutoSize = true, Margin = new Padding(3, 4, 3, 4) };
        readonly DataGridView _grid = new DataGridView
        {
            Dock = DockStyle.Fill, AllowUserToAddRows = false, AllowUserToDeleteRows = false, AllowUserToResizeRows = false, RowHeadersVisible = false,
            SelectionMode = DataGridViewSelectionMode.CellSelect, EditMode = DataGridViewEditMode.EditOnEnter, BackgroundColor = SystemColors.Window, BorderStyle = BorderStyle.None
        };
        readonly TextBox _newName = new TextBox { Width = 200 };
        readonly ComboBox _newCategory = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 130 };
        readonly Button _add = new Button { Text = "Add", AutoSize = true };
        readonly Label _addError = new Label { AutoSize = true, ForeColor = Color.Firebrick, Margin = new Padding(3, 6, 3, 0) };

        // The names the connection's sdkmessage table holds and its Custom APIs, once read; null before.
        IReadOnlyList<string> _environmentMessages;
        Func<string, bool> _isCustomApi;
        SdkMessageList _list;
        // The font of a row with an override; made on first need.
        Font _bold;
        // True while the window fills its controls, so the change events they raise are not taken for edits.
        bool _showing;

        /// <summary>Raised after each change, with the settings changed in place, so the tool saves and applies them.</summary>
        public event Action Changed;

        /// <summary>
        /// Reads the tab connection's sdkmessage names and its Custom APIs (null when they can't be read), off the UI thread. Null when
        /// the tab has no connection: the button is then off.
        /// </summary>
        public Func<Task<(IReadOnlyList<string> Messages, Func<string, bool> IsCustomApi)>> ReadEnvironment
        {
            get => _readEnvironment;
            set
            {
                _readEnvironment = value;
                _find.Enabled = value != null;
            }
        }
        Func<Task<(IReadOnlyList<string> Messages, Func<string, bool> IsCustomApi)>> _readEnvironment;

        /// <summary>Asked before a change that loosens a message, with the question; true to go on. Replaced by the self-test.</summary>
        public Func<string, bool> ConfirmLoosen { get; set; }

        /// <summary>Picks the repo folder (the Browse button); returns it, or null when cancelled. Set by the tool.</summary>
        public Func<string> PickRepoRoot { get; set; }

        /// <summary>Picks the scripts folder, starting from the one given; returns it, or null when cancelled. Set by the tool.</summary>
        public Func<string, string> PickScriptsRoot { get; set; }

        /// <summary>
        /// A scripts folder picked (the second Browse button): one inside the repo folder is saved relative to it; any other is refused
        /// with a line saying why, which is returned (null when saved).
        /// </summary>
        public string ChooseScriptsRoot(string picked)
        {
            var setting = ScriptsRoot.ToSetting(_settings.RepoRoot, picked, out var error);
            _scriptsError.Text = error ?? string.Empty;
            if (setting == null) return error;
            _settings.ScriptsRoot = setting;
            _scriptsRoot.Text = ScriptsRootText(setting);
            Changed?.Invoke();
            return null;
        }

        /// <summary>The scripts folder as the window shows it (self-test).</summary>
        public string ScriptsRootShown => _scriptsRoot.Text;

        static string ScriptsRootText(string setting) => string.IsNullOrEmpty(setting) ? "The repo folder" : setting;

        /// <summary>Shows the window without taking the focus from another program (the self-test's uiclicks scenario).</summary>
        internal bool ShowWithoutFocus { get; set; }

        protected override bool ShowWithoutActivation => ShowWithoutFocus;

        /// <summary>This session's debug trace (Copy traces); null when there is none yet. Set by the tool.</summary>
        public Func<string> TraceText { get; set; }

        /// <summary>Shows the trace files' folder (Open folder). Set by the tool.</summary>
        public Action OpenTraceFolder { get; set; }

        /// <summary>Puts text on the clipboard (the Copy buttons); replaced by the self-test, which leaves the user's clipboard alone.</summary>
        public Action<string> CopyToClipboard { get; set; } = Clipboard.SetText;

        public SettingsDialog(XrmRunSettings settings, CultureInfo culture, AgentSetup agent)
        {
            _settings = settings;
            _culture = culture;
            _agent = agent;
            Text = SettingsLabels.Window;
            StartPosition = FormStartPosition.CenterParent;
            Size = new Size(720, 560);
            MinimumSize = new Size(560, 400);
            MinimizeBox = MaximizeBox = false;
            ShowInTaskbar = false;
            _tabs.TabPages.Add(GeneralPage());
            var messages = MessagesPage();
            _tabs.TabPages.Add(messages);
            Controls.Add(_tabs);
            var close = new Button { Text = "Close", AutoSize = true, DialogResult = DialogResult.OK };
            var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(6) };
            bottom.Controls.Add(close);
            Controls.Add(bottom);
            CancelButton = close;
            ShowGeneral();
            // Spec 10.10: the SDK messages list fills when its tab is first shown, not when the window opens on General.
            _tabs.SelectedIndexChanged += (s, e) => { if (_tabs.SelectedTab == messages) ListMessages(); };
        }

        /// <summary>
        /// Spec 10.10: the tool builds the window once and shows it again at each Settings click (building it took 210-240 ms on the
        /// UI thread). Before each show, the window starts over from these settings: General, no list read from an environment, no
        /// search, no line left from the last time, and the self-test's replacements gone.
        /// </summary>
        public void StartOver(XrmRunSettings settings)
        {
            var before = ShownTexts();
            _settings = settings;
            _list = null;
            _environmentMessages = null;
            _isCustomApi = null;
            ConfirmLoosen = null;
            CopyToClipboard = Clipboard.SetText;
            ShowWithoutFocus = false;
            _showing = true;
            try
            {
                _tabs.SelectedIndex = 0;
                _search.Text = _newName.Text = string.Empty;
                _newCategory.SelectedIndex = -1;
                _grid.Rows.Clear();
                foreach (var line in new[] { _scriptsError, _copied, _tracesCopied, _status, _addError }) line.Text = string.Empty;
            }
            finally { _showing = false; }
            ShowGeneral();
            _changedSinceShown = ShownTexts() != before;
        }

        // Spec 10.10: shown again, the window laid out each panel again (60 ms on the UI thread, uiclicks, 150 %, DPI-unaware), though
        // nothing in it had changed. Its panels' layout is held while it is shown and let go without running, unless StartOver changed
        // a text it shows. A change made while it is open lays out its own part when it happens.
        bool _changedSinceShown;

        string ShownTexts()
        {
            var texts = new System.Text.StringBuilder();
            void Add(Control control)
            {
                texts.Append(control.Text).Append('\n');
                foreach (Control child in control.Controls) Add(child);
            }
            Add(_tabs);
            return texts.ToString();
        }

        protected override void SetVisibleCore(bool value)
        {
            if (!value || !IsHandleCreated || SelfTest.BreakSettingsLayout)
            {
                base.SetVisibleCore(value);
                return;
            }
            var held = new List<Control>();
            void Hold(Control control)
            {
                if (control.Controls.Count == 0) return;
                control.SuspendLayout();
                held.Add(control);
                foreach (Control child in control.Controls) Hold(child);
            }
            Hold(this);
            try { base.SetVisibleCore(true); }
            finally
            {
                for (var i = held.Count - 1; i >= 0; i--) held[i].ResumeLayout(_changedSinceShown);
                _changedSinceShown = false;
            }
        }

        /// <summary>Raised each time the window is shown, once it is on screen (Shown is raised the first time only).</summary>
        public event Action Opened;

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (Visible && Opened != null) BeginInvoke((Action)(() => Opened?.Invoke()));
        }

        // A window shown without a dialog loop (the self-test's) is hidden on Close, not destroyed, to be shown again. A modal one is
        // hidden by Windows Forms itself; XrmToolBox closing destroys either.
        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            base.OnFormClosing(e);
            if (e.Cancel || Modal || e.CloseReason != CloseReason.UserClosing) return;
            e.Cancel = true;
            Hide();
        }

        // The SDK messages list, filled once; later changes fill it again themselves.
        void ListMessages()
        {
            if (_list == null) ShowMessages();
        }

        TabPage GeneralPage()
        {
            var page = new TabPage(SettingsLabels.GeneralTab) { Padding = new Padding(10) };
            var table = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2 };
            void Row(string label, params Control[] controls)
            {
                table.Controls.Add(new Label { Text = label, AutoSize = true, Margin = new Padding(3, 7, 12, 3) });
                var line = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
                line.Controls.AddRange(controls);
                table.Controls.Add(line);
            }
            Row("Repo folder", _repoRoot, _browse);
            Row("Scripts folder", _scriptsRoot, _browseScripts, _scriptsError);
            Row("CSV separator", _separator);
            Row("Editor font size", _fontSize);
            Row("Tab width", _tabWidth);
            Row("TargetEnv of a new script", _targetEnv);
            var copyCli = new Button { Text = "Copy", AutoSize = true };
            var copyAbstractions = new Button { Text = "Copy", AutoSize = true };
            var copySnippet = new Button { Text = "Copy agent snippet", AutoSize = true };
            Row("Agent CLI", _cliPath, copyCli, _cliMissing);
            Row(AgentSetup.AbstractionsFile, _abstractionsPath, copyAbstractions, _abstractionsMissing);
            Row("", copySnippet, _copied);
            var copyTraces = new Button { Text = "Copy traces", AutoSize = true };
            var traceFolder = new LinkLabel { Text = "Open folder", AutoSize = true, Margin = new Padding(3, 7, 3, 0) };
            Row("Debug traces", _traces, copyTraces, traceFolder, _tracesCopied);
            var note = new Label
            {
                Dock = DockStyle.Top, AutoSize = true, ForeColor = SystemColors.GrayText, Padding = new Padding(3, 12, 3, 0), MaximumSize = new Size(640, 0),
                Text = "Each change is saved at once, for every connection. Scripts and agents can't change these settings. run.json gives the separator of each CSV a run writes.\n\n"
                    + "Agent CLI and " + AgentSetup.AbstractionsFile + " are files this XrmToolBox installed with XrmRun. Copy agent snippet copies the lines to paste into your repo's CLAUDE.md or AGENTS.md: "
                    + "the CLI commands with this path, and how to compile your scripts with dotnet build.\n\n"
                    + "Debug traces write down the clicks in XrmRun that take 30 ms or more and the pauses of the window, with times only: no script text, values, data, "
                    + "connection names or user names. Copy traces copies this session's trace, to paste into a bug report."
            };
            page.Controls.Add(note);
            page.Controls.Add(table);

            foreach (CsvSeparatorChoice choice in Enum.GetValues(typeof(CsvSeparatorChoice))) _separator.Items.Add(new SeparatorItem(choice, CsvSeparators.Label(choice, _culture)));
            _browse.Click += (s, e) =>
            {
                var picked = PickRepoRoot?.Invoke();
                if (picked == null) return;
                _settings.RepoRoot = picked;
                _repoRoot.Text = picked;
                _scriptsError.Text = string.Empty;
                Changed?.Invoke();
            };
            _browseScripts.Click += (s, e) =>
            {
                var picked = PickScriptsRoot?.Invoke(_settings.ScriptsFolder);
                if (picked != null) ChooseScriptsRoot(picked);
            };
            _separator.SelectedIndexChanged += (s, e) => Edit(() => _settings.CsvSeparator = ((SeparatorItem)_separator.SelectedItem).Choice);
            _fontSize.ValueChanged += (s, e) => Edit(() => _settings.EditorFontSize = (int)_fontSize.Value);
            _tabWidth.ValueChanged += (s, e) => Edit(() => _settings.TabWidth = (int)_tabWidth.Value);
            _targetEnv.TextChanged += (s, e) => Edit(() => _settings.NewScriptTargetEnv = _targetEnv.Text.Trim());
            copyCli.Click += (s, e) => CopyCli();
            copyAbstractions.Click += (s, e) => CopyAbstractions();
            copySnippet.Click += (s, e) => CopySnippet();
            _traces.CheckedChanged += (s, e) => Edit(() => _settings.DebugTraces = _traces.Checked);
            copyTraces.Click += (s, e) => CopyTraces();
            traceFolder.LinkClicked += (s, e) => OpenTraceFolder?.Invoke();
            return page;
        }

        static Label MissingLabel() => new Label { AutoSize = true, ForeColor = Color.Firebrick, Margin = new Padding(3, 7, 3, 0) };

        // A file the install should hold but doesn't: the path stays shown, with a line saying what to do.
        static void ShowPath(TextBox box, Label missing, string path)
        {
            box.Text = path;
            missing.Text = System.IO.File.Exists(path) ? string.Empty : "Not found. Reinstall XrmRun from the Tool Library.";
        }

        void Copy(string text, string what)
        {
            try
            {
                CopyToClipboard(text);
                _copied.Text = what + " copied.";
            }
            catch (System.Runtime.InteropServices.ExternalException)
            {
                _copied.Text = "Couldn't copy: another program is using the clipboard. Try again.";
            }
        }

        // What the Copy buttons do.
        public void CopyCli() => Copy(_cliPath.Text, "CLI path");

        public void CopyAbstractions() => Copy(_abstractionsPath.Text, AgentSetup.AbstractionsFile + " path");

        public void CopySnippet() => Copy(_agent.Snippet, "Agent snippet");

        /// <summary>Copy traces: this session's trace, or a line saying how to get one.</summary>
        public void CopyTraces()
        {
            var text = TraceText?.Invoke();
            if (text == null)
            {
                _tracesCopied.Text = "No trace yet. Tick Debug traces, then do what felt slow.";
                return;
            }
            try
            {
                CopyToClipboard(text);
                _tracesCopied.Text = "Traces copied.";
            }
            catch (System.Runtime.InteropServices.ExternalException)
            {
                _tracesCopied.Text = "Couldn't copy: another program is using the clipboard. Try again.";
            }
        }

        /// <summary>The Debug traces box and the line after Copy traces (self-test).</summary>
        public CheckBox TracesBox => _traces;
        public string TracesCopiedShown => _tracesCopied.Text;

        TabPage MessagesPage()
        {
            var page = new TabPage(SettingsLabels.SdkMessagesTab) { Padding = new Padding(6) };
            _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = MessageColumn, HeaderText = "Message", ReadOnly = true, AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill });
            _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = DefaultColumn, HeaderText = "Default", ReadOnly = true, Width = 150 });
            _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = SendsColumn, HeaderText = "Sends outside", ReadOnly = true, Width = 80 });
            var category = new DataGridViewComboBoxColumn
            {
                Name = CategoryColumn, HeaderText = "Category", Width = 130, FlatStyle = FlatStyle.Flat, DisplayStyle = DataGridViewComboBoxDisplayStyle.DropDownButton,
                DataSource = CategoryItem.All, DisplayMember = nameof(CategoryItem.Text), ValueMember = nameof(CategoryItem.Value), ValueType = typeof(Category)
            };
            _grid.Columns.Add(category);
            _grid.Columns.Add(new DataGridViewButtonColumn { Name = ResetColumn, HeaderText = "", Width = 60 });
            _newCategory.Items.AddRange(CategoryItem.All.ToArray<object>());

            var intro = new Label
            {
                AutoSize = true, MaximumSize = new Size(680, 0), ForeColor = SystemColors.GrayText, Margin = new Padding(3, 0, 3, 6),
                Text = "Runs classify each request by this list, on every connection; Layer A then allows or blocks it by category. "
                    + "A message the list doesn't have is Unknown, denied by default. Custom APIs are set per connection in the APIs tab."
            };
            var searchLine = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
            searchLine.Controls.AddRange(new Control[] { new Label { Text = "Search", AutoSize = true, Margin = new Padding(3, 7, 3, 3) }, _search, _find });
            var top = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1 };
            top.Controls.Add(intro);
            top.Controls.Add(searchLine);
            top.Controls.Add(_status);
            var addLine = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, WrapContents = false, Padding = new Padding(0, 6, 0, 0) };
            addLine.Controls.AddRange(new Control[] { new Label { Text = "Add a message", AutoSize = true, Margin = new Padding(3, 7, 3, 3) }, _newName, _newCategory, _add, _addError });
            page.Controls.Add(_grid);
            page.Controls.Add(addLine);
            page.Controls.Add(top);

            _search.TextChanged += (s, e) => ShowRows();
            _find.Click += async (s, e) => await FindInEnvironmentAsync();
            _add.Click += (s, e) => AddTyped();
            _newName.TextChanged += (s, e) => _addError.Text = string.Empty;
            // A pick in a dropdown applies at once, not when the cell is left.
            _grid.CurrentCellDirtyStateChanged += (s, e) => { if (_grid.IsCurrentCellDirty) _grid.CommitEdit(DataGridViewDataErrorContexts.Commit); };
            _grid.CellValueChanged += (s, e) => { if (!_showing && e.RowIndex >= 0 && _grid.Columns[e.ColumnIndex].Name == CategoryColumn) PickCategory(_grid.Rows[e.RowIndex]); };
            _grid.CellContentClick += (s, e) => { if (e.RowIndex >= 0 && _grid.Columns[e.ColumnIndex].Name == ResetColumn) Reset((string)_grid.Rows[e.RowIndex].Tag); };
            _grid.DataError += (s, e) => e.ThrowException = false;
            return page;
        }

        void ShowGeneral()
        {
            _showing = true;
            try
            {
                _repoRoot.Text = _settings.RepoRoot ?? "Not picked yet. The first run asks for it.";
                _scriptsRoot.Text = ScriptsRootText(_settings.ScriptsRoot);
                _separator.SelectedItem = _separator.Items.Cast<SeparatorItem>().First(i => i.Choice == _settings.CsvSeparator);
                _fontSize.Value = _settings.EditorFontSizeInUse;
                _tabWidth.Value = _settings.TabWidthInUse;
                _targetEnv.Text = _settings.NewScriptTargetEnv ?? string.Empty;
                _traces.Checked = _settings.DebugTraces;
                ShowPath(_cliPath, _cliMissing, _agent.CliPath);
                ShowPath(_abstractionsPath, _abstractionsMissing, _agent.AbstractionsPath);
            }
            finally { _showing = false; }
        }

        // A General control's edit, saved at once; ignored while the window fills its controls.
        void Edit(Action change)
        {
            if (_showing) return;
            change();
            Changed?.Invoke();
        }

        void ShowMessages()
        {
            _list = new SdkMessageList(_settings.SdkMessageOverrides, _environmentMessages, _isCustomApi);
            ShowRows();
        }

        void ShowRows()
        {
            if (_list == null) return;
            _showing = true;
            try
            {
                _grid.Rows.Clear();
                foreach (var row in _list.Search(_search.Text))
                {
                    var index = _grid.Rows.Add(row.Message, row.DefaultText, row.ExternalSend?.Name ?? "", row.Effective, row.Override == null ? "" : "Reset");
                    var shown = _grid.Rows[index];
                    shown.Tag = row.Message;
                    if (row.Override != null) shown.DefaultCellStyle.Font = _bold ?? (_bold = new Font(_grid.Font, FontStyle.Bold));
                }
            }
            finally { _showing = false; }
            _status.Text = _list.CountText + ".";
        }

        void PickCategory(DataGridViewRow row)
        {
            if (row.Cells[CategoryColumn].Value is Category picked) Change((string)row.Tag, picked);
        }

        void Reset(string message)
        {
            if (_settings.OverrideOf(message) != null) Change(message, null);
        }

        // A pick in the list or a Reset; a refused one goes back to the stored value, once the grid has finished this change.
        void Change(string message, Category? category)
        {
            Apply(message, category);
            BeginInvokeIfReady(ShowMessages);
        }

        // Spec 7.2: a change that loosens a message asks first. True when the change was saved.
        bool Apply(string message, Category? category)
        {
            if (_settings.Loosens(message, category) && !AskLoosen(_settings.LoosenQuestion(message, category))) return false;
            _settings.SetOverride(message, category);
            Changed?.Invoke();
            return true;
        }

        bool AskLoosen(string question)
        {
            var ask = ConfirmLoosen ?? (q => MessageBox.Show(this, q, "Loosen a message", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes);
            return ask(question);
        }

        void AddTyped()
        {
            var error = XrmRunSettings.CheckMessageName(_newName.Text);
            if (error == null && !(_newCategory.SelectedItem is CategoryItem item)) error = "Pick a category.";
            _addError.Text = error ?? string.Empty;
            if (error != null) return;
            var name = _newName.Text.Trim();
            if (!Apply(name, ((CategoryItem)_newCategory.SelectedItem).Value)) return;
            _newName.Text = string.Empty;
            _search.Text = name; // shows the row just added
            ShowMessages();
        }

        /// <summary>Reads the connection's sdkmessage table and adds the messages the tool does not list, as Unknown.</summary>
        public async Task FindInEnvironmentAsync()
        {
            if (ReadEnvironment == null) return;
            _find.Enabled = false;
            _status.Text = "Reading the environment's messages...";
            try
            {
                var (messages, isCustomApi) = await ReadEnvironment();
                _environmentMessages = messages;
                _isCustomApi = isCustomApi;
                ShowMessages();
                if (isCustomApi == null) _status.Text += " The Custom APIs couldn't be read, so the list may show them as found.";
            }
            catch (Exception failed)
            {
                _find.Enabled = true;
                _status.Text = "Could not read the environment's messages: " + failed.Message;
            }
        }

        void BeginInvokeIfReady(Action action)
        {
            if (IsHandleCreated) BeginInvoke(action);
            else action();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _bold?.Dispose();
            base.Dispose(disposing);
        }

        // What the self-test reads and does, as the user would see and click.

        /// <summary>Picks a CSV separator, as the user would.</summary>
        public void ChooseSeparator(CsvSeparatorChoice choice) => _separator.SelectedItem = _separator.Items.Cast<SeparatorItem>().First(i => i.Choice == choice);

        /// <summary>The CSV separator shown.</summary>
        public string SeparatorText => (_separator.SelectedItem as SeparatorItem)?.Text;

        /// <summary>The General controls.</summary>
        public NumericUpDown FontSizeBox => _fontSize;
        public NumericUpDown TabWidthBox => _tabWidth;
        public TextBox TargetEnvBox => _targetEnv;

        /// <summary>The agent rows as shown: the two paths, their "not found" lines, the line after the last copy.</summary>
        public string CliPathShown => _cliPath.Text;
        public string AbstractionsPathShown => _abstractionsPath.Text;
        public string MissingShown => (_cliMissing.Text + " " + _abstractionsMissing.Text).Trim();
        public string CopiedShown => _copied.Text;

        /// <summary>The SDK messages search box, the add line and the count line.</summary>
        public TextBox SearchBox
        {
            get
            {
                ListMessages();
                return _search;
            }
        }

        public string StatusText
        {
            get
            {
                ListMessages();
                return _status.Text;
            }
        }

        /// <summary>The messages the list shows, in order.</summary>
        public string[] RowNames
        {
            get
            {
                ListMessages();
                return _grid.Rows.Cast<DataGridViewRow>().Select(r => (string)r.Tag).ToArray();
            }
        }

        /// <summary>A message's row as shown: its default, its category, and Reset when it has an override.</summary>
        public string RowText(string message)
        {
            var row = RowOf(message);
            return row == null ? null : row.Cells[DefaultColumn].Value + " | " + PolicyLabels.Of((Category)row.Cells[CategoryColumn].Value) + " | " + row.Cells[ResetColumn].Value;
        }

        /// <summary>Picks a category in a message's row, as the user would.</summary>
        public void Choose(string message, Category category)
        {
            var row = RowOf(message) ?? throw new ArgumentException("The SDK messages list shows no row for " + message + ".");
            row.Cells[CategoryColumn].Value = category; // raises CellValueChanged, as a committed pick does
        }

        /// <summary>Clicks a row's Reset button.</summary>
        public void ClickReset(string message) => Reset(message);

        /// <summary>Types a message name, picks its category and clicks Add; returns the error shown, or null.</summary>
        public string AddMessage(string name, Category category)
        {
            _newName.Text = name;
            _newCategory.SelectedItem = CategoryItem.All.First(i => i.Value == category);
            AddTyped(); // what Add's click does (PerformClick needs the window shown)
            return _addError.Text.Length == 0 ? null : _addError.Text;
        }

        DataGridViewRow RowOf(string message)
        {
            ListMessages();
            return _grid.Rows.Cast<DataGridViewRow>().FirstOrDefault(r => string.Equals((string)r.Tag, message, StringComparison.OrdinalIgnoreCase));
        }

        sealed class SeparatorItem
        {
            public SeparatorItem(CsvSeparatorChoice choice, string text) { Choice = choice; Text = text; }
            public CsvSeparatorChoice Choice { get; }
            public string Text { get; }
            public override string ToString() => Text;
        }

        sealed class CategoryItem
        {
            public static readonly IReadOnlyList<CategoryItem> All = XrmRunSettings.OverrideCategories.Select(c => new CategoryItem { Value = c, Text = PolicyLabels.Of(c) }).ToList();
            public Category Value { get; set; }
            public string Text { get; set; }
            public override string ToString() => Text;
        }
    }
}
