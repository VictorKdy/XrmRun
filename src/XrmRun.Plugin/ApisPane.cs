using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using XrmRun.Core;

namespace XrmRun.Plugin
{
    // Spec 7.5, 10.5: the APIs tab. The connection's Custom APIs, read from its customapi table when the tab is first shown, with a
    // search and the Microsoft ones behind a toggle, and one override per API for manual and bridge runs. The list and its search
    // are CustomApiList's, the overrides and the Prod warning LayerAPolicy's; this pane draws them and raises the edits.
    sealed class ApisPane : UserControl
    {
        static readonly object[] Values = { ApiOverride.Inherit, ApiOverride.Allow, ApiOverride.Deny };
        const string NameColumn = "api", ManualColumn = "manual", BridgeColumn = "bridge";

        readonly Label _header = new Label { AutoSize = true, ForeColor = SystemColors.GrayText, Margin = new Padding(3, 0, 3, 6), MaximumSize = new Size(260, 0) };
        readonly TextBox _search = new TextBox { Width = 170 };
        readonly Button _refresh = new Button { AutoSize = true, Text = "Refresh" };
        readonly CheckBox _showMicrosoft = new CheckBox { AutoSize = true, Text = "Show Microsoft APIs" };
        readonly Label _status = new Label { AutoSize = true, MaximumSize = new Size(260, 0), Margin = new Padding(3, 4, 3, 4) };
        readonly DataGridView _grid = new DataGridView
        {
            Dock = DockStyle.Fill, AllowUserToAddRows = false, AllowUserToDeleteRows = false, AllowUserToResizeRows = false, RowHeadersVisible = false,
            AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCells, SelectionMode = DataGridViewSelectionMode.CellSelect, EditMode = DataGridViewEditMode.EditOnEnter,
            BackgroundColor = SystemColors.Window, BorderStyle = BorderStyle.None
        };
        readonly Label _note = new Label
        {
            Dock = DockStyle.Bottom, Height = 34, ForeColor = SystemColors.GrayText, Padding = new Padding(3, 2, 3, 0),
            Text = "Inherit uses the Custom API row of the Policy tab."
        };
        LayerAPolicy _policy;
        CustomApiList _list;
        // True while the pane fills the grid, so the change events it raises are not taken for edits.
        bool _showing;

        /// <summary>Raised after each override edit with the policy to store (the same instance, changed).</summary>
        public event Action<LayerAPolicy> PolicyChanged;

        /// <summary>Raised when the list should be read again from the connection (the Refresh button).</summary>
        public event Action RefreshRequested;

        /// <summary>Spec 7.4: asked before an override lets bridge runs on Prod call an API, with the warning; true to go on. Replaced by the self-test.</summary>
        public Func<string, bool> ConfirmProdRaise { get; set; }

        public ApisPane()
        {
            _grid.Columns.Add(new DataGridViewTextBoxColumn
            {
                Name = NameColumn, HeaderText = "Custom API", ReadOnly = true, AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill,
                DefaultCellStyle = { WrapMode = DataGridViewTriState.True }
            });
            foreach (var (name, header) in new[] { (ManualColumn, "Manual"), (BridgeColumn, "Bridge") })
            {
                var column = new DataGridViewComboBoxColumn { Name = name, HeaderText = header, Width = 70, FlatStyle = FlatStyle.Flat, DisplayStyle = DataGridViewComboBoxDisplayStyle.DropDownButton };
                column.Items.AddRange(Values);
                column.ValueType = typeof(ApiOverride);
                _grid.Columns.Add(column);
            }
            var top = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1, Padding = new Padding(6, 6, 6, 0) };
            top.Controls.Add(_header);
            var searchLine = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
            searchLine.Controls.AddRange(new Control[] { _search, _refresh });
            top.Controls.Add(searchLine);
            top.Controls.Add(_showMicrosoft);
            top.Controls.Add(_status);
            Controls.Add(_grid);
            Controls.Add(_note);
            Controls.Add(top);

            _search.TextChanged += (s, e) => ShowRows();
            _showMicrosoft.CheckedChanged += (s, e) => ShowRows();
            _refresh.Click += (s, e) => RefreshRequested?.Invoke();
            // A pick in a dropdown applies at once, not when the cell is left.
            _grid.CurrentCellDirtyStateChanged += (s, e) => { if (_grid.IsCurrentCellDirty) _grid.CommitEdit(DataGridViewDataErrorContexts.Commit); };
            _grid.CellValueChanged += (s, e) => EditCell(e.RowIndex, e.ColumnIndex);
            _grid.DataError += (s, e) => e.ThrowException = false;
            ShowConnection(null, null);
        }

        /// <summary>The unique names of the APIs the grid shows, in order.</summary>
        public string[] RowNames => _grid.Rows.Cast<DataGridViewRow>().Select(r => (string)r.Tag).ToArray();

        /// <summary>The line above the grid: not read yet, reading, the count, or why it could not be read.</summary>
        public string StatusText => _status.Text;

        /// <summary>The search box and the Microsoft toggle.</summary>
        public TextBox SearchBox => _search;
        public CheckBox ShowMicrosoftBox => _showMicrosoft;

        /// <summary>Whether the overrides can be changed (a connection with a confirmed tag, no run in progress).</summary>
        public bool OverridesEditable => Enabled && !_grid.ReadOnly;

        /// <summary>The override an API's row shows for a kind of run.</summary>
        public string OverrideText(string api, RunMode mode) => RowOf(api)?.Cells[ColumnOf(mode)].Value?.ToString();

        /// <summary>Picks an override in an API's row, as the user would.</summary>
        public void Choose(string api, RunMode mode, ApiOverride value)
        {
            var row = RowOf(api) ?? throw new ArgumentException("The APIs tab shows no row for " + api + ".");
            row.Cells[ColumnOf(mode)].Value = value; // raises CellValueChanged, as a committed pick does
        }

        /// <summary>
        /// Shows a connection's overrides. They can be changed only once its tag is confirmed: while the tag is a guess, runs follow
        /// no override (spec 7.4), so the column shows Inherit.
        /// </summary>
        /// <param name="connection">The connection's name; null when there is none (no list, nothing editable).</param>
        public void ShowConnection(string connection, LayerAPolicy policy)
        {
            _policy = connection == null ? null : policy;
            _header.Text = connection == null ? "Connect to an environment to see its Custom APIs." : connection + " · scripts can't change this";
            _refresh.Enabled = connection != null;
            if (connection == null) ShowList(null);
            else ShowRows();
        }

        /// <summary>Says the list is being read.</summary>
        public void ShowReading()
        {
            _status.Text = "Reading the Custom APIs...";
            _refresh.Enabled = false;
        }

        /// <summary>Shows a list read from the connection; null before the first read.</summary>
        public void ShowList(CustomApiList list)
        {
            _list = list;
            _refresh.Enabled = _policy != null;
            _refresh.Text = list == null ? "Load" : "Refresh";
            ShowRows();
        }

        /// <summary>Says why the list could not be read; the list shown before stays.</summary>
        public void ShowReadError(string message)
        {
            _refresh.Enabled = _policy != null;
            _status.Text = "Could not read the Custom APIs: " + message;
        }

        void ShowRows()
        {
            var editable = _policy != null && _policy.TagConfirmed;
            _showing = true;
            try
            {
                _grid.Rows.Clear();
                _grid.ReadOnly = !editable;
                var rows = _list?.Search(_search.Text, _showMicrosoft.Checked) ?? new CustomApi[0];
                foreach (var api in rows)
                {
                    var index = _grid.Rows.Add(api.UniqueName + Environment.NewLine + api.Kind,
                        _policy?.OverrideShown(api, RunMode.Manual) ?? ApiOverride.Inherit, _policy?.OverrideShown(api, RunMode.Bridge) ?? ApiOverride.Inherit);
                    var row = _grid.Rows[index];
                    row.Tag = api.UniqueName;
                    row.ReadOnly = !(_policy?.CanOverride(api) ?? false);
                }
            }
            finally { _showing = false; }
            if (_policy == null) _status.Text = string.Empty;
            else if (_list == null) _status.Text = "Not read yet. Click Load.";
            else _status.Text = _list.CountText(_showMicrosoft.Checked) + (editable ? "." : ". Confirm the tag in the Policy tab to set overrides.");
        }

        void EditCell(int rowIndex, int columnIndex)
        {
            if (_showing || rowIndex < 0 || columnIndex < 0 || _policy == null || !_policy.TagConfirmed || !Enabled) return;
            var column = _grid.Columns[columnIndex].Name;
            if (column == NameColumn) return;
            var mode = column == ManualColumn ? RunMode.Manual : RunMode.Bridge;
            var row = _grid.Rows[rowIndex];
            var api = (string)row.Tag;
            if (!(row.Cells[columnIndex].Value is ApiOverride value) || value == _policy.GetOverride(api, mode)) return;
            // The question is modal: a run may have locked the tab while it was open, so the lock is checked again after it.
            if (_policy.RaisesProdBridge(api, mode, value) && (!AskProdRaise(api) || !Enabled))
            {
                BeginInvokeIfReady(ShowRows); // back to the stored value, once the grid has finished this change
                return;
            }
            _policy.SetOverride(api, mode, value);
            PolicyChanged?.Invoke(_policy);
        }

        bool AskProdRaise(string api)
        {
            var warning = "This connection is tagged Prod. Letting bridge runs call " + api + " is at your own risk. Go on?";
            var ask = ConfirmProdRaise ?? (w => MessageBox.Show(this, w, "Production", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes);
            return ask(warning);
        }

        void BeginInvokeIfReady(Action action)
        {
            if (IsHandleCreated) BeginInvoke(action);
            else action();
        }

        DataGridViewRow RowOf(string api) =>
            _grid.Rows.Cast<DataGridViewRow>().FirstOrDefault(r => string.Equals((string)r.Tag, api, StringComparison.OrdinalIgnoreCase));

        static string ColumnOf(RunMode mode) => mode == RunMode.Manual ? ManualColumn : BridgeColumn;
    }
}
