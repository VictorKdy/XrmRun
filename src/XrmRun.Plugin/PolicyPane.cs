using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using XrmRun.Core;

namespace XrmRun.Plugin
{
    // Spec 10.5: the Policy tab, with the APIs tab the only place Layer A changes (spec 7.1). The connection's alias, its environment tag (the guess
    // is a suggestion until the user confirms a tag), the Bridge presets, the category grid, the spec 7.5 switches, the run root and
    // the bridge switch. The rules (which values a cell may hold, what a preset sets, when Prod needs a warning, what confirming a
    // tag does) are LayerAPolicy's; this pane draws them and raises the edits.
    sealed class PolicyPane : UserControl
    {
        // A grid value as a dropdown item.
        sealed class ValueItem
        {
            public GridValue Value;
            public override string ToString() => PolicyLabels.Of(Value);
        }

        static readonly Category[] Categories = (Category[])Enum.GetValues(typeof(Category));
        static readonly RunMode[] Modes = { RunMode.Manual, RunMode.Bridge };

        readonly TableLayoutPanel _layout = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1, Padding = new Padding(6, 6, 6, 6) };
        readonly Label _header = new Label { AutoSize = true, ForeColor = SystemColors.GrayText, Margin = new Padding(3, 0, 3, 6) };
        readonly TextBox _alias = new TextBox { Width = 120 };
        readonly ComboBox _tag = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 90 };
        readonly Button _confirmTag = new Button { AutoSize = true };
        readonly Label _tagNote = new Label { AutoSize = true, MaximumSize = new Size(250, 0), Margin = new Padding(3, 0, 3, 6) };
        readonly TableLayoutPanel _editable = new TableLayoutPanel { AutoSize = true, ColumnCount = 1, Dock = DockStyle.Fill, Margin = new Padding(0) };
        readonly Dictionary<BridgePreset, Button> _presets = new Dictionary<BridgePreset, Button>();
        readonly Dictionary<(Category, RunMode), ComboBox> _cells = new Dictionary<(Category, RunMode), ComboBox>();
        readonly CheckBox _runAsManual = Box(), _runAsBridge = Box(), _bypassManual = Box(), _bypassBridge = Box(), _unrestricted = Box();
        readonly Dictionary<RunMode, AllowedUsersBox> _allowedUsers = new Dictionary<RunMode, AllowedUsersBox>
        {
            { RunMode.Manual, new AllowedUsersBox(RunMode.Manual.ToString()) }, { RunMode.Bridge, new AllowedUsersBox(RunMode.Bridge.ToString()) }
        };
        readonly CheckBox _bridgeOn = new CheckBox { AutoSize = true, Text = "Agent bridge on for this connection" };
        readonly TextBox _runRoot = new TextBox { Width = 170 };
        readonly Button _browse = new Button { Text = "Browse...", AutoSize = true };
        readonly Label _runRootError = new Label { AutoSize = true, MaximumSize = new Size(250, 0), ForeColor = Color.Firebrick, Visible = false };
        readonly ToolTip _tips = new ToolTip();
        readonly Font _bold;
        LayerAPolicy _policy;
        string _shownRunRoot = string.Empty;
        // True while the pane sets its controls' values, so the change events they raise are not taken for edits.
        bool _showing;
        bool _askingTagChange;

        /// <summary>Raised as the user types the alias, with the text as typed.</summary>
        public event Action<string> AliasChanged;

        /// <summary>Raised after each edit with the policy to store: the same instance changed, or a new one once a tag is confirmed.</summary>
        public event Action<LayerAPolicy> PolicyChanged;

        /// <summary>Spec 7.4: asked before a Prod Bridge value goes above Read, with the warning; true to go on. Replaced by the self-test.</summary>
        public Func<string, bool> ConfirmProdRaise { get; set; }

        /// <summary>Asked before changing a confirmed tag resets the grid and switches, with the question; true to go on. Replaced by the self-test.</summary>
        public Func<string, bool> ConfirmTagChange { get; set; }

        /// <summary>Why a run root can't be used, or null when it can (spec 9).</summary>
        public Func<string, string> CheckRunRoot { get; set; }

        // Spec 10.10: the panels being built, their layout held until LayOut. Each control added to an auto-sized panel laid out that
        // panel and every auto-sized panel around it again.
        readonly List<Control> _building = new List<Control>();

        T Building<T>(T panel) where T : Control
        {
            panel.SuspendLayout();
            _building.Add(panel);
            return panel;
        }

        /// <summary>Builds the pane showing a connection's Layer A (the arguments of <see cref="ShowConnection"/>), held until <see cref="LayOut"/>.</summary>
        public PolicyPane(string connection, string alias, bool aliasEditable, LayerAPolicy policy)
        {
            AutoScroll = true;
            Building<Control>(this);
            Building(_layout);
            Building(_editable);
            _bold = new Font(Font, FontStyle.Bold);
            _layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            _layout.Controls.Add(_header);
            _layout.Controls.Add(Line(Caption("Alias"), _alias));
            _tips.SetToolTip(_alias, "The short name TargetEnv uses for this connection, such as dev or prod.");
            foreach (EnvironmentTag tag in Enum.GetValues(typeof(EnvironmentTag))) _tag.Items.Add(tag);
            _layout.Controls.Add(Line(Caption("Tag"), _tag, _confirmTag));
            _layout.Controls.Add(_tagNote);

            _editable.Controls.Add(Section("Bridge presets"));
            var presets = Building(new FlowLayoutPanel { AutoSize = true, WrapContents = true, Margin = new Padding(0, 0, 0, 4), MaximumSize = new Size(260, 0) });
            foreach (BridgePreset preset in Enum.GetValues(typeof(BridgePreset)))
            {
                var button = new Button { Text = preset.ToString(), AutoSize = true, Margin = new Padding(2) };
                button.Click += (s, e) => ApplyPreset(preset);
                _presets[preset] = button;
                presets.Controls.Add(button);
            }
            _tips.SetToolTip(presets, "A preset fills the Bridge column; the Manual column stays as it is.");
            _editable.Controls.Add(presets);
            _editable.Controls.Add(Grid());
            _editable.Controls.Add(Switches());
            _editable.Controls.Add(Section("RunAs " + PolicyLabels.AllowedUsers.ToLowerInvariant()));
            _editable.Controls.Add(new Label
            {
                AutoSize = true, MaximumSize = new Size(250, 0), ForeColor = SystemColors.GrayText, Margin = new Padding(3, 0, 3, 2),
                Text = "Empty: RunAs, As and TryAs may name any user. Otherwise only these, written as the script writes them (email or id)."
            });
            foreach (var mode in Modes)
            {
                var box = _allowedUsers[mode];
                box.Adding = user => AddAllowedUser(mode, user);
                box.Removing += user => RemoveAllowedUser(mode, user);
                _editable.Controls.Add(box);
            }
            _editable.Controls.Add(_bridgeOn);
            _tips.SetToolTip(_bridgeOn, "The agent bridge itself comes in a later version.");
            _editable.Controls.Add(Section("Run root"));
            _editable.Controls.Add(Line(_runRoot, _browse));
            _editable.Controls.Add(_runRootError);
            _editable.Controls.Add(new Label
            {
                AutoSize = true, MaximumSize = new Size(250, 0), ForeColor = SystemColors.GrayText, Margin = new Padding(3, 6, 3, 0),
                Text = "Empty: .xrmrun/runs in the repo folder. A relative folder stays inside the repo."
            });
            _layout.Controls.Add(_editable);
            Controls.Add(_layout);

            _alias.TextChanged += (s, e) => { if (!_showing) AliasChanged?.Invoke(_alias.Text); };
            _tag.SelectedIndexChanged += (s, e) => { if (!_showing) ShowTagButton(); };
            _confirmTag.Click += (s, e) => ConfirmTag();
            // A tag picked but not applied goes back to the applied one once focus leaves both the dropdown and its button.
            _tag.Leave += (s, e) => RevertUnappliedTagSoon();
            _confirmTag.Leave += (s, e) => RevertUnappliedTagSoon();
            _runAsManual.CheckedChanged += (s, e) => EditSwitch(p => p.Manual.RunAsAllowed = _runAsManual.Checked);
            _bypassManual.CheckedChanged += (s, e) => EditSwitch(p => p.Manual.BypassAllowed = _bypassManual.Checked);
            _runAsBridge.CheckedChanged += (s, e) => EditBridgeSwitch(BridgeSwitch.RunAs, _runAsBridge.Checked, PolicyLabels.RunAs + " for bridge runs");
            _bypassBridge.CheckedChanged += (s, e) => EditBridgeSwitch(BridgeSwitch.Bypass, _bypassBridge.Checked, PolicyLabels.BypassFlags + " for bridge runs");
            _unrestricted.CheckedChanged += (s, e) => EditBridgeSwitch(BridgeSwitch.UnrestrictedCode, _unrestricted.Checked, PolicyLabels.UnrestrictedCode + " for bridge runs");
            _bridgeOn.CheckedChanged += (s, e) => EditBridgeSwitch(BridgeSwitch.BridgeOn, _bridgeOn.Checked, "the agent bridge");
            _runRoot.Leave += (s, e) => CommitRunRoot();
            _runRoot.KeyDown += (s, e) =>
            {
                if (e.KeyCode != Keys.Enter) return;
                e.SuppressKeyPress = true;
                CommitRunRoot();
            };
            _browse.Click += (s, e) => BrowseRunRoot();
            ShowConnection(connection, alias, aliasEditable, policy);
        }

        /// <summary>
        /// Lays the pane out, once, after it is built: it stays held until then, so a pane built for its tab's first show is laid out
        /// once its windows exist, not before and again for each of them. Does nothing the second time.
        /// </summary>
        public void LayOut()
        {
            // Innermost first, so each panel is laid out once, then the ones around it.
            for (var i = _building.Count - 1; i >= 0; i--) _building[i].ResumeLayout(true);
            _building.Clear();
        }

        /// <summary>The alias box, as the user sees and types in it.</summary>
        public TextBox AliasBox => _alias;

        /// <summary>The tag dropdown.</summary>
        public ComboBox TagBox => _tag;

        /// <summary>Confirm tag, or Change tag once a tag is confirmed.</summary>
        public Button TagButton => _confirmTag;

        /// <summary>The note under the tag: the guess while the tag is not confirmed.</summary>
        public string TagNote => _tagNote.Text;

        /// <summary>The button of a preset.</summary>
        public Button PresetButton(BridgePreset preset) => _presets[preset];

        /// <summary>The value a cell shows, as its label.</summary>
        public string CellText(Category category, RunMode mode) => _cells[(category, mode)].SelectedItem?.ToString();

        /// <summary>Whether the grid, presets and switches can be changed (the tag confirmed, no run in progress).</summary>
        public bool GridEditable => Enabled && _editable.Enabled;

        /// <summary>The bypass flags switch for bridge runs.</summary>
        public CheckBox BridgeBypassBox => _bypassBridge;
        /// <summary>The bridge switch (spec 8.1), as the user sees it.</summary>
        public CheckBox BridgeOnBox => _bridgeOn;
        /// <summary>The Unrestricted code switch (spec 7.5, 7.6): on, bridge runs skip the code guard.</summary>
        public CheckBox UnrestrictedCodeBox => _unrestricted;

        /// <summary>The run root box and the error under it (empty when none).</summary>
        public TextBox RunRootBox => _runRoot;
        public string RunRootError => _runRootError.Visible ? _runRootError.Text : string.Empty;

        /// <summary>Picks a value in a cell's dropdown, as the user would.</summary>
        public void Choose(Category category, RunMode mode, GridValue value)
        {
            var box = _cells[(category, mode)];
            box.SelectedItem = box.Items.Cast<ValueItem>().First(i => i.Value == value);
            EditCell(category, mode, box); // SelectionChangeCommitted is raised by the user's pick only
        }

        /// <summary>Types a run root and presses Enter, as the user would.</summary>
        public void EnterRunRoot(string text)
        {
            _runRoot.Text = text;
            CommitRunRoot();
        }

        /// <summary>
        /// Shows a connection's Layer A. The grid, presets, switches and run root can be changed only once the tag is confirmed;
        /// until then they show the guess's defaults.
        /// </summary>
        /// <param name="connection">The connection's name; null when there is no connection (everything off).</param>
        /// <param name="aliasEditable">False for the self-test fake service, whose alias is fixed.</param>
        /// <param name="policy">The stored policy, or the guess's defaults while the tag is not confirmed.</param>
        public void ShowConnection(string connection, string alias, bool aliasEditable, LayerAPolicy policy)
        {
            _policy = connection == null ? null : policy;
            _showing = true;
            try
            {
                _header.Text = connection == null ? "Connect to an environment to set its policy." : connection + " · scripts can't change this";
                _alias.Text = alias ?? string.Empty;
                _alias.Enabled = connection != null;
                _alias.ReadOnly = !aliasEditable;
                _tag.Enabled = _policy != null;
            }
            finally { _showing = false; }
            Redraw(null);
        }

        // The grid, switches and run root from _policy (must be called with _showing set).
        void ShowPolicy()
        {
            var policy = _policy ?? LayerAPolicy.Defaults(EnvironmentTag.Other);
            _editable.Enabled = _policy != null && _policy.TagConfirmed;
            foreach (var cell in _cells)
            {
                var value = policy.Get(cell.Key.Item1, cell.Key.Item2);
                cell.Value.SelectedItem = cell.Value.Items.Cast<ValueItem>().FirstOrDefault(i => i.Value == value);
            }
            _runAsManual.Checked = policy.Manual?.RunAsAllowed ?? false;
            _runAsBridge.Checked = policy.Bridge?.RunAsAllowed ?? false;
            _allowedUsers[RunMode.Manual].ShowUsers(policy.Manual?.AllowedUsers);
            _allowedUsers[RunMode.Bridge].ShowUsers(policy.Bridge?.AllowedUsers);
            _bypassManual.Checked = policy.Manual?.BypassAllowed ?? false;
            _bypassBridge.Checked = policy.Bridge?.BypassAllowed ?? false;
            _unrestricted.Checked = policy.UnrestrictedCodeViaBridge;
            _bridgeOn.Checked = policy.BridgeOn;
            _runRoot.Text = _shownRunRoot = policy.RunRoot ?? string.Empty;
            _runRootError.Visible = false;
            if (_policy == null) _tagNote.Text = string.Empty;
            else if (_policy.TagConfirmed) _tagNote.Text = "Changing the tag puts back that tag's grid and switches. It also clears the Custom API overrides.";
            else _tagNote.Text = "Guessed from the connection: " + _policy.Tag + ". Until you confirm a tag, runs follow the "
                + _policy.Enforced(out _).Tag + " defaults and this policy can't be changed.";
        }

        // Leave comes before the next control takes focus, so the check waits for it.
        void RevertUnappliedTagSoon()
        {
            if (!IsHandleCreated) return;
            BeginInvoke((Action)(() =>
            {
                if (_askingTagChange || _tag.Focused || _confirmTag.Focused || _policy == null || Equals(_tag.SelectedItem, _policy.Tag)) return;
                Redraw(null);
            }));
        }

        void ShowTagButton()
        {
            var picked = _tag.SelectedItem as EnvironmentTag?;
            _confirmTag.Text = _policy != null && _policy.TagConfirmed ? "Change tag" : "Confirm tag";
            _confirmTag.Enabled = _policy != null && picked != null && (!_policy.TagConfirmed || picked != _policy.Tag);
        }

        // Spec 7.4: the user confirms the guess (or picks another tag). Changing a confirmed tag starts from that tag's defaults, so
        // it asks first.
        void ConfirmTag()
        {
            if (_policy == null || !(_tag.SelectedItem is EnvironmentTag tag)) return;
            if (_policy.TagConfirmed && tag != _policy.Tag)
            {
                var question = "Change the tag from " + _policy.Tag + " to " + tag + "? The grid and the switches go back to the " + tag + " defaults, and the Custom API overrides are cleared.";
                var ask = ConfirmTagChange ?? (q => MessageBox.Show(this, q, "Change tag", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes);
                bool yes;
                _askingTagChange = true; // the question takes focus: the pick stays shown meanwhile
                try { yes = ask(question); }
                finally { _askingTagChange = false; }
                if (!yes)
                {
                    Redraw(null); // back to the stored tag
                    return;
                }
            }
            _policy = _policy.ConfirmedAs(tag);
            Redraw(_policy);
        }

        void ApplyPreset(BridgePreset preset)
        {
            if (!Editing() || (_policy.RaisesProdBridge(preset) && !AskProdRaise())) return;
            _policy.ApplyPreset(preset);
            Redraw(_policy);
        }

        void EditCell(Category category, RunMode mode, ComboBox box)
        {
            if (_showing || !Editing() || !(box.SelectedItem is ValueItem item)) return;
            if (item.Value == _policy.Get(category, mode)) return;
            if (_policy.RaisesProdBridge(category, mode, item.Value) && !AskProdRaise())
            {
                Redraw(null); // back to the stored value
                return;
            }
            _policy.Set(category, mode, item.Value);
            Redraw(_policy);
        }

        void EditSwitch(Action<LayerAPolicy> edit)
        {
            if (_showing || !Editing()) return;
            edit(_policy);
            PolicyChanged?.Invoke(_policy);
        }

        // Spec 7.4: on Prod, turning on a switch that lets bridge runs do more asks first, as a cell does; No turns the box back off.
        void EditBridgeSwitch(BridgeSwitch setting, bool on, string what)
        {
            if (_showing || !Editing()) return;
            if (_policy.RaisesProdBridge(setting, on) && !AskProdRaise("This connection is tagged Prod. Turning on " + what + " is at your own risk. Go on?"))
            {
                Redraw(null); // back to the stored value
                return;
            }
            _policy.Set(setting, on);
            PolicyChanged?.Invoke(_policy);
        }

        string AddAllowedUser(RunMode mode, string user)
        {
            if (!Editing()) return null;
            var refusal = _policy.AddAllowedUser(mode, user);
            if (refusal == null) Redraw(_policy);
            return refusal;
        }

        // Spec 7.4: on Prod, removing the last Bridge user lets RunAs name any user, so it asks first.
        void RemoveAllowedUser(RunMode mode, string user)
        {
            if (!Editing()) return;
            if (_policy.RaisesProdBridgeByRemoving(mode, user)
                && !AskProdRaise("This connection is tagged Prod. With no allowed user left, bridge runs may run as any user. That is at your own risk. Go on?")) return;
            _policy.RemoveAllowedUser(mode, user);
            Redraw(_policy);
        }

        /// <summary>The RunAs allowed users of a kind of run.</summary>
        public AllowedUsersBox AllowedUsers(RunMode mode) => _allowedUsers[mode];

        void CommitRunRoot()
        {
            if (_showing || !Editing()) return;
            var runRoot = _runRoot.Text.Trim();
            if (runRoot == _shownRunRoot) { _runRootError.Visible = false; return; }
            var problem = CheckRunRoot?.Invoke(runRoot);
            _runRootError.Text = problem == null ? string.Empty : "Not saved. " + problem;
            _runRootError.Visible = problem != null;
            if (problem != null) return;
            _policy.RunRoot = _shownRunRoot = runRoot;
            PolicyChanged?.Invoke(_policy);
        }

        void BrowseRunRoot()
        {
            if (!Editing()) return;
            using (var dialog = new FolderBrowserDialog { Description = "Pick the folder that holds the run folders of this connection." })
            {
                if (dialog.ShowDialog(this) == DialogResult.OK) EnterRunRoot(dialog.SelectedPath);
            }
        }

        // Disabled during a run (spec 8.5): a Leave raised by the lock must not save anything.
        bool Editing() => Enabled && _policy != null && _policy.TagConfirmed;

        /// <summary>Saves a run root typed but not yet applied (Enter or leaving the box), so a run started now follows it.</summary>
        public void CommitTyped() => CommitRunRoot();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _bold.Dispose();
                _tips.Dispose();
            }
            base.Dispose(disposing);
        }

        const string CellWarning = "This connection is tagged Prod. Letting bridge runs do more than read here is at your own risk. Go on?";

        bool AskProdRaise(string warning = CellWarning)
        {
            var ask = ConfirmProdRaise ?? (w => MessageBox.Show(this, w, "Production", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes);
            return ask(warning);
        }

        // Shows the policy again; with a policy, raises it as changed.
        void Redraw(LayerAPolicy changed)
        {
            _showing = true;
            try
            {
                _tag.SelectedItem = _policy?.Tag;
                ShowPolicy();
            }
            finally { _showing = false; }
            ShowTagButton();
            if (changed != null) PolicyChanged?.Invoke(changed);
        }

        Control Grid()
        {
            var grid = Building(new TableLayoutPanel { AutoSize = true, ColumnCount = 3, Margin = new Padding(0, 6, 0, 4) });
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            grid.Controls.Add(Header("Category"));
            grid.Controls.Add(Header("Manual"));
            grid.Controls.Add(Header("Bridge"));
            foreach (var category in Categories)
            {
                grid.Controls.Add(new Label { Text = PolicyLabels.Of(category), AutoSize = true, Margin = new Padding(3, 7, 3, 3) });
                foreach (var mode in Modes)
                {
                    var box = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 82, Margin = new Padding(2) };
                    foreach (var value in LayerAPolicy.ValuesFor(category, mode)) box.Items.Add(new ValueItem { Value = value });
                    // Only a pick the user commits (not each arrow key or wheel step) asks the Prod question and applies.
                    box.SelectionChangeCommitted += (s, e) => EditCell(category, mode, box);
                    _cells[(category, mode)] = box;
                    grid.Controls.Add(box);
                }
            }
            return grid;
        }

        Control Switches()
        {
            var table = Building(new TableLayoutPanel { AutoSize = true, ColumnCount = 3, Margin = new Padding(0, 6, 0, 4) });
            table.Controls.Add(Header("Allowed"));
            table.Controls.Add(Header("Manual"));
            table.Controls.Add(Header("Bridge"));
            void Row(string label, Control manual, Control bridge, string tip)
            {
                var caption = new Label { Text = label, AutoSize = true, Margin = new Padding(3, 5, 3, 3) };
                _tips.SetToolTip(caption, tip);
                table.Controls.Add(caption);
                table.Controls.Add(manual ?? new Label { AutoSize = true });
                table.Controls.Add(bridge);
            }
            Row(PolicyLabels.RunAs, _runAsManual, _runAsBridge, "Whether a script may set RunAs to run as another user.");
            Row(PolicyLabels.BypassFlags, _bypassManual, _bypassBridge, "Whether a script may set BypassPlugins or BypassFlows.");
            Row(PolicyLabels.UnrestrictedCode, null, _unrestricted, "Whether a bridge run may use reflection, HTTP, processes and other calls the code guard refuses.");
            return table;
        }

        static CheckBox Box() => new CheckBox { AutoSize = true, Margin = new Padding(12, 3, 3, 3) };

        Label Header(string text) => new Label { Text = text, AutoSize = true, Font = _bold, Margin = new Padding(3, 3, 3, 3) };

        Label Section(string text) => new Label { Text = text, AutoSize = true, Font = _bold, Margin = new Padding(3, 8, 3, 2) };

        static Label Caption(string text) => new Label { Text = text, AutoSize = true, Width = 40, Margin = new Padding(3, 6, 3, 3) };

        FlowLayoutPanel Line(params Control[] controls)
        {
            var line = Building(new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) });
            line.Controls.AddRange(controls);
            return line;
        }
    }
}
