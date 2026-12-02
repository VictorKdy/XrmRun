using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;
using XrmRun.Core;
using XrmRun.Host;
using XrmRun.Host.Consts;

namespace XrmRun.Plugin
{
    // Spec 10.5: the Params tab. The Scenario dropdown of a script with scenarios (spec 4.6), then the @host section, then the @param
    // section, one control per const (spec 4.2), its desc= under it. An edit is raised with ConstEdited; the owner rewrites the buffer
    // and reports a refused value back with ShowError. A scenario picked is raised with ScenarioChosen: the consts it sets show its
    // values, can't be changed and are marked; the file keeps its own.
    sealed class ParamsPane : UserControl
    {
        sealed class Row
        {
            public ScriptConst Const;
            public TableLayoutPanel Panel;
            public Control Input;
            public Label Mark, Desc, Warning, Error;
            public bool Marked;
        }

        /// <summary>The colour of what a scenario sets (the mockup's violet).</summary>
        internal static readonly Color ScenarioColor = Color.FromArgb(0x7a, 0x3f, 0xd1);
        const string ScenarioMark = "◆ scenario";
        const string FileValuesText = "The values written in the file. Changing a control rewrites its const.";

        readonly Panel _scenarioBox = new Panel { Dock = DockStyle.Top, Visible = false, Padding = new Padding(6, 6, 6, 0) };
        readonly Label _scenarioLabel = new Label { AutoSize = true, Text = "Scenario", Location = new Point(6, 9) };
        readonly ComboBox _scenarioPick = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Location = new Point(70, 5), Width = 170 };
        readonly Label _scenarioDesc = new Label { AutoSize = true, MaximumSize = new Size(250, 0), ForeColor = SystemColors.GrayText, Location = new Point(6, 32) };
        IReadOnlyList<ScriptScenario> _scenarios = new ScriptScenario[0];
        ScriptScenario _chosen;

        /// <summary>Raised when the user picks a scenario: its name, or null for the file's own values.</summary>
        public event Action<string> ScenarioChosen;

        /// <summary>What the user picker shows for an empty type=user const (spec 4.3: RunAs "" is the connected user).</summary>
        public const string ConnectedUser = "(me, the connected user)";
        const string GuidWarning = "GUID: only valid in this environment; pick again to store the email.";

        readonly TableLayoutPanel _table = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1, Padding = new Padding(6, 6, 6, 0) };
        readonly Label _note = new Label
        {
            Dock = DockStyle.Top, AutoSize = false, Height = 60, ForeColor = SystemColors.GrayText, Padding = new Padding(6, 8, 6, 0),
            Text = "A change rewrites the const in the editor. If the editor has no unsaved edits, the file is saved at once so the agent sees it."
        };
        readonly List<Row> _rows = new List<Row>();
        readonly List<Label> _errors = new List<Label>();
        readonly Font _bold, _mono;
        string _signature;
        UserDirectory _users;
        IReadOnlyList<string> _aliases = new string[0];
        // True while the pane sets its controls' values, so the change events they raise are not taken for edits.
        bool _showing;

        /// <summary>Raised when the user changes a const: its name and the new value (a bool, an int or a string).</summary>
        public event Action<string, object> ConstEdited;

        /// <summary>Raised when the user opens the user picker of a type=user const, with the const's name.</summary>
        public event Action<string> PickUserRequested;

        public ParamsPane()
        {
            AutoScroll = true;
            _bold = new Font(Font, FontStyle.Bold);
            _mono = new Font("Consolas", 9.5f, FontStyle.Bold);
            _table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            _scenarioBox.Controls.Add(_scenarioLabel);
            _scenarioBox.Controls.Add(_scenarioPick);
            _scenarioBox.Controls.Add(_scenarioDesc);
            _scenarioPick.SelectionChangeCommitted += (s, e) =>
            {
                if (_showing) return;
                var index = _scenarioPick.SelectedIndex;
                ScenarioChosen?.Invoke(index <= 0 ? null : _scenarios[index - 1].Name);
            };
            // Added in reverse order for docking: the note under the table, the Scenario dropdown above it.
            Controls.Add(_note);
            Controls.Add(_table);
            Controls.Add(_scenarioBox);
            ShowConsts(null, new string[0], null);
        }

        /// <summary>
        /// Shows the script's scenarios in the dropdown (hidden when it has none) and <paramref name="chosen"/> picked; null picks
        /// the file's own values. The consts it sets show its values, disabled and marked; the others stay as the file has them.
        /// </summary>
        public void ShowScenarios(IReadOnlyList<ScriptScenario> scenarios, ScriptScenario chosen)
        {
            _scenarios = scenarios ?? new ScriptScenario[0];
            _chosen = chosen;
            _showing = true;
            try
            {
                ShowScenarioBox();
                foreach (var row in _rows) ShowValue(row);
            }
            finally { _showing = false; }
        }

        // The dropdown, its line, and the box hidden for a script without scenarios. Items are replaced only when the names changed.
        void ShowScenarioBox()
        {
            var chosen = _chosen;
            var names = new[] { ScenarioSeries.FileValues }.Concat(_scenarios.Select(s => s.Name)).ToList();
            if (!_scenarioPick.Items.Cast<string>().SequenceEqual(names))
            {
                _scenarioPick.BeginUpdate();
                _scenarioPick.Items.Clear();
                _scenarioPick.Items.AddRange(names.Cast<object>().ToArray());
                _scenarioPick.EndUpdate();
            }
            var index = chosen == null ? 0 : Math.Max(0, names.IndexOf(chosen.Name));
            if (_scenarioPick.SelectedIndex != index) _scenarioPick.SelectedIndex = index;
            _scenarioDesc.Text = chosen == null ? FileValuesText
                : chosen.Values.Count == 0 ? "Sets nothing for this run: the file's values run."
                : "Sets for this run: " + chosen.Describe() + ". The file keeps its values.";
            _scenarioBox.Height = _scenarioDesc.Bottom + 6;
            _scenarioBox.Visible = _scenarios.Count > 0;
        }

        /// <summary>The dropdown's items as listed, <c>(file values)</c> first; empty while it is hidden (self-test).</summary>
        /// <summary>The Scenario dropdown (self-test: it opens by code).</summary>
        public ComboBox ScenarioBox => _scenarioPick;

        public IReadOnlyList<string> ScenarioItems => _scenarios.Count > 0 ? _scenarioPick.Items.Cast<string>().ToList() : new List<string>();

        /// <summary>The line under the dropdown (self-test).</summary>
        public string ScenarioDescription => _scenarioDesc.Text;

        /// <summary>Picks the scenario of that name, or <c>(file values)</c>, as the user's pick does (self-test).</summary>
        internal void ChooseScenario(string name)
        {
            _scenarioPick.SelectedItem = name;
            ScenarioChosen?.Invoke(name == ScenarioSeries.FileValues ? null : name);
        }

        /// <summary>The consts marked as set by the scenario picked, in order (self-test).</summary>
        public IReadOnlyList<string> MarkedRows => _rows.Where(r => r.Marked).Select(r => r.Const.Name).ToList();

        /// <summary>The consts whose control can't be changed now (self-test).</summary>
        public IReadOnlyList<string> DisabledRows => _rows.Where(r => !r.Input.Enabled).Select(r => r.Const.Name).ToList();

        /// <summary>The value the scenario picked sets for a @param const, or null when it sets none.</summary>
        ScenarioValue OverrideOf(ScriptConst c)
        {
            var over = c.Tag == ConstTag.Param ? _chosen?.Values.FirstOrDefault(v => v.Name == c.Name) : null;
            // A scenario read from an older buffer than the consts may give another type: the file's value shows.
            return over != null && over.Value?.GetType() == c.Value?.GetType() ? over : null;
        }

        /// <summary>Each const as shown: "Name=value".</summary>
        public IReadOnlyList<string> RowTexts => _rows.Select(r => r.Const.Name + "=" + Shown(r)).ToList();

        /// <summary>The control of a const, or null.</summary>
        public Control InputOf(string name) => RowOf(name)?.Input;

        /// <summary>The inline error under a const; empty when none.</summary>
        public string ErrorOf(string name) => RowOf(name) is Row row && row.Error.Visible ? row.Error.Text : string.Empty;

        /// <summary>The GUID warning under a type=user const; empty when none.</summary>
        public string WarningOf(string name) => RowOf(name) is Row row && row.Warning.Visible ? row.Warning.Text : string.Empty;

        /// <summary>The help text under a const.</summary>
        public string DescOf(string name) => RowOf(name)?.Desc.Text;

        /// <summary>The const lines in error, as listed at the top.</summary>
        public IReadOnlyList<string> ErrorTexts => _errors.Select(e => e.Text).ToList();

        /// <summary>The current value of a const, as the pane last read it.</summary>
        public object ValueOf(string name) => RowOf(name)?.Const.Value;

        /// <summary>
        /// Shows the buffer's consts. The controls are rebuilt only when the consts or their keys changed, so a value change (an
        /// edit, a reload from disk) keeps the focus where it is.
        /// </summary>
        /// <param name="aliases">The aliases a type=env dropdown offers.</param>
        /// <param name="users">The connection's users, to name a type=user const; null while not loaded.</param>
        /// <param name="scenarios">The script's scenarios, read with the consts (spec 4.6).</param>
        /// <param name="chosen">The scenario picked for the tab; null for the file's own values.</param>
        public void ShowConsts(ConstListing listing, IReadOnlyList<string> aliases, UserDirectory users, IReadOnlyList<ScriptScenario> scenarios = null, ScriptScenario chosen = null)
        {
            _users = users;
            _aliases = aliases;
            _scenarios = scenarios ?? new ScriptScenario[0];
            _chosen = chosen;
            var consts = listing?.Consts ?? new ScriptConst[0];
            var errors = listing?.Errors.Select(e => "Line " + e.Line + ": " + e.Message).ToList() ?? new List<string>();
            var signature = string.Join("\n", consts.Select(Signature)) + "\n--\n" + string.Join("\n", errors);
            _showing = true;
            // Spec 10.10: the rows' nested auto-sized tables are laid out once, when every row shows its value, not at each control
            // added or text set (a new tab's first fill took 90-100 ms, its first one at start-up 420 ms).
            _table.SuspendLayout();
            foreach (var row in _rows) row.Panel.SuspendLayout();
            var held = _rows.ToList();
            try
            {
                if (signature != _signature) Rebuild(consts, errors);
                _signature = signature;
                ShowScenarioBox();
                for (var i = 0; i < _rows.Count; i++)
                {
                    _rows[i].Const = consts[i];
                    ShowValue(_rows[i]);
                }
            }
            finally
            {
                _showing = false;
                foreach (var row in held.Concat(_rows).Distinct()) if (!row.Panel.IsDisposed) row.Panel.ResumeLayout(true);
                _table.ResumeLayout(true);
            }
        }

        /// <summary>Shows why a value was refused under its const (spec 10.5); null clears it.</summary>
        public void ShowError(string name, string error)
        {
            var row = RowOf(name);
            if (row == null) return;
            row.Error.Text = error ?? string.Empty;
            row.Error.Visible = error != null;
        }

        Row RowOf(string name) => _rows.FirstOrDefault(r => r.Const.Name == name);

        static string Signature(ScriptConst c) => string.Join("|", c.Name, c.Tag, c.Type, c.Keys.Desc, c.Keys.Picker, c.Keys.Min, c.Keys.Max, string.Join(",", c.Choices ?? new string[0]));

        // A line of text that wraps at the pane's width.
        static Label Wrapped(Color color, string text = "", int bottom = 0) =>
            new Label { AutoSize = true, MaximumSize = new Size(250, 0), ForeColor = color, Margin = new Padding(0, 0, 0, bottom), Text = text };

        // Called with the table's layout held. A const whose name and keys didn't change keeps its row (its controls and their windows);
        // the others get new ones.
        void Rebuild(IReadOnlyList<ScriptConst> consts, IReadOnlyList<string> errors)
        {
            var kept = _rows.ToLookup(r => Signature(r.Const));
            var reused = new HashSet<Row>();
            Control RowFor(ScriptConst c)
            {
                var old = kept[Signature(c)].FirstOrDefault(r => !reused.Contains(r));
                if (old == null) return BuildRow(c);
                reused.Add(old);
                old.Const = c;
                _rows.Add(old);
                return old.Panel;
            }
            var previous = _table.Controls.Cast<Control>().ToList();
            _table.Controls.Clear();
            _rows.Clear();
            _errors.Clear();
            foreach (var error in errors)
            {
                var label = Wrapped(Color.Firebrick, error, bottom: 6);
                _errors.Add(label);
                _table.Controls.Add(label);
            }
            if (consts.Count == 0) _table.Controls.Add(Wrapped(SystemColors.GrayText, "No // @host or // @param consts in this script."));
            foreach (var section in new[] { ConstTag.Host, ConstTag.Param })
            {
                var members = consts.Where(c => c.Tag == section).ToList();
                if (members.Count == 0) continue;
                _table.Controls.Add(new Label
                {
                    AutoSize = true, Font = _bold, ForeColor = SystemColors.GrayText, Margin = new Padding(0, _table.Controls.Count == 0 ? 0 : 12, 0, 4),
                    Text = section == ConstTag.Host ? "Host (@host): enforced by XrmRun" : "Script (@param)"
                });
                foreach (var c in members) _table.Controls.Add(RowFor(c));
            }
            foreach (var old in previous) if (!_table.Controls.Contains(old)) old.Dispose();
        }

        Control BuildRow(ScriptConst c)
        {
            var panel = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, Dock = DockStyle.Top, Margin = new Padding(0, 0, 0, 6), Width = 250 };
            panel.SuspendLayout(); // let go by ShowConsts, once the row shows its value
            var row = new Row { Const = c, Panel = panel };
            panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            panel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            var name = new Label { AutoSize = true, Anchor = AnchorStyles.Left, Font = _mono, Text = c.Name, Margin = new Padding(0, 6, 6, 6) };
            row.Input = BuildInput(c);
            row.Input.Anchor = AnchorStyles.Right;
            row.Mark = Wrapped(ScenarioColor, ScenarioMark);
            row.Mark.Visible = false;
            row.Desc = Wrapped(SystemColors.GrayText, bottom: 2);
            row.Warning = Wrapped(Color.DarkOrange, GuidWarning);
            row.Warning.Visible = false;
            row.Error = Wrapped(Color.Firebrick);
            row.Error.Visible = false;
            panel.Controls.Add(name, 0, 0);
            panel.Controls.Add(row.Input, 1, 0);
            var line = 1;
            foreach (var under in new[] { row.Mark, row.Desc, row.Warning, row.Error })
            {
                panel.Controls.Add(under, 0, line++);
                panel.SetColumnSpan(under, 2);
            }
            _rows.Add(row);
            return panel;
        }

        Control BuildInput(ScriptConst c)
        {
            var name = c.Name;
            if (c.Type == ConstType.Bool)
            {
                var toggle = new CheckBox { AutoSize = true };
                toggle.CheckedChanged += (s, e) => { toggle.Text = toggle.Checked ? "true" : "false"; Edit(name, toggle.Checked); };
                return toggle;
            }
            if (c.Type == ConstType.Int)
            {
                // Spec 4.2: min/max clamp what the user types.
                var number = new NumericUpDown { Width = 90, Minimum = c.Keys.Min ?? int.MinValue, Maximum = c.Keys.Max ?? int.MaxValue, TextAlign = HorizontalAlignment.Right };
                number.ValueChanged += (s, e) => Edit(name, (int)number.Value);
                return number;
            }
            if (c.Keys.Picker == ConstPicker.User)
            {
                var pick = new Button { AutoSize = true, MaximumSize = new Size(170, 0), AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
                pick.Click += (s, e) => PickUserRequested?.Invoke(name);
                return pick;
            }
            if (c.Choices != null)
            {
                var list = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 130 };
                list.Items.AddRange(c.Choices.Cast<object>().ToArray());
                list.SelectionChangeCommitted += (s, e) => Edit(name, (string)list.SelectedItem);
                return list;
            }
            if (c.Keys.Picker == ConstPicker.Env)
            {
                // The known aliases (filled by ShowValue); another one can be typed (Enter or leaving the box applies it).
                var env = new ComboBox { DropDownStyle = ComboBoxStyle.DropDown, Width = 130 };
                env.SelectionChangeCommitted += (s, e) => Edit(name, (string)env.SelectedItem);
                CommitOnEnterOrLeave(env, () => env.Text);
                return env;
            }
            var text = new TextBox { Width = 140 };
            CommitOnEnterOrLeave(text, () => text.Text);
            return text;
        }

        // A typed value applies on Enter or when the focus leaves the box, once per change.
        void CommitOnEnterOrLeave(Control box, Func<string> value)
        {
            box.Leave += (s, e) => CommitTyped(box, value());
            box.KeyDown += (s, e) =>
            {
                if (e.KeyCode != Keys.Enter) return;
                e.SuppressKeyPress = true;
                CommitTyped(box, value());
            };
        }

        void CommitTyped(Control box, string value)
        {
            var row = _rows.FirstOrDefault(r => r.Input == box);
            if (row != null && value != (string)row.Const.Value) Edit(row.Const.Name, value);
        }

        /// <summary>Applies what is typed in a const's box, as Enter does (self-test).</summary>
        internal void CommitTyped(string name)
        {
            if (RowOf(name)?.Input is Control box) CommitTyped(box, box.Text);
        }

        void Edit(string name, object value)
        {
            if (_showing) return;
            ConstEdited?.Invoke(name, value);
        }

        void ShowValue(Row row)
        {
            var c = row.Const;
            var desc = c.Keys.Desc ?? string.Empty;
            row.Warning.Visible = false;
            // Spec 4.6, 10.5: a const the scenario picked sets shows that value and can't be changed; the file keeps its own.
            var over = OverrideOf(c);
            var shown = over != null ? over.Value : c.Value;
            // Visible and Enabled read false while the tab isn't shown or the pane is locked: the row keeps what it set.
            if (row.Marked != (over != null))
            {
                row.Mark.Visible = row.Marked = over != null;
                row.Input.Enabled = over == null;
                // A type=env box shows a new value only with a new alias list (below): a scenario picked or dropped shows its own now.
                if (row.Input is ComboBox typed && typed.DropDownStyle == ComboBoxStyle.DropDown) typed.Text = (string)shown;
            }
            if (over != null) row.Error.Visible = false;
            switch (row.Input)
            {
                case CheckBox toggle:
                    toggle.Checked = (bool)shown;
                    toggle.Text = toggle.Checked ? "true" : "false";
                    break;
                case NumericUpDown number:
                    number.Value = (int)shown;
                    break;
                case Button pick:
                    var value = (string)shown;
                    pick.Text = UserLabel(value) + " ▾";
                    desc += (desc.Length > 0 ? " · " : "") + "stored as " + (value.Length == 0 ? "\"\"" : value);
                    row.Warning.Visible = UserDirectory.IsGuid(value);
                    break;
                case ComboBox list when list.DropDownStyle == ComboBoxStyle.DropDownList:
                    list.SelectedItem = shown;
                    break;
                case ComboBox env when !env.Items.Cast<string>().SequenceEqual(_aliases) && !env.Focused:
                    // A new alias refreshes the list in place, so the focus stays where it is.
                    env.Items.Clear();
                    env.Items.AddRange(_aliases.Cast<object>().ToArray());
                    env.Text = (string)shown;
                    break;
                default:
                    // A box the user is typing in keeps what they typed; otherwise it shows the value, and a refused value's error goes.
                    if ((over != null || !row.Input.Focused) && row.Input.Text != (string)shown)
                    {
                        row.Input.Text = (string)shown;
                        row.Error.Visible = false;
                    }
                    break;
            }
            row.Desc.Text = desc;
            row.Desc.Visible = desc.Length > 0;
        }

        string UserLabel(string value)
        {
            if (value.Length == 0) return ConnectedUser;
            return _users?.Find(value)?.FullName ?? value;
        }

        static string Shown(Row row)
        {
            switch (row.Input)
            {
                case CheckBox toggle: return toggle.Checked ? "true" : "false";
                case NumericUpDown number: return ((int)number.Value).ToString(CultureInfo.InvariantCulture);
                default: return row.Input.Text;
            }
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing) { _bold.Dispose(); _mono.Dispose(); }
        }
    }
}
