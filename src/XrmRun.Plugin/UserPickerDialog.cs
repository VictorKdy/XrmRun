using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using XrmRun.Host;

namespace XrmRun.Plugin
{
    // Spec 10.6: search the connection's enabled systemusers by name, email or business unit; picking one stores its email.
    sealed class UserPickerDialog : Form
    {
        readonly UserDirectory _users;
        readonly TextBox _search = new TextBox { Dock = DockStyle.Top };
        readonly ListBox _list = new ListBox { Dock = DockStyle.Fill, IntegralHeight = false };
        readonly Label _empty = new Label { Dock = DockStyle.Top, AutoSize = false, Height = 24, ForeColor = SystemColors.GrayText, Text = "No user matches.", Visible = false };
        readonly Button _pick = new Button { Text = "Pick", AutoSize = true, Enabled = false };
        // The rows of the list: null for the connected user, then the matching users.
        readonly List<SystemUser> _shown = new List<SystemUser>();

        /// <summary>The value to write into the const once a user is picked: an email, or "" for the connected user.</summary>
        public string PickedValue { get; private set; }

        public UserPickerDialog(UserDirectory users)
        {
            _users = users;
            Text = "Pick a user (systemuser)";
            StartPosition = FormStartPosition.CenterParent;
            Size = new Size(460, 420);
            MinimizeBox = MaximizeBox = false;
            ShowInTaskbar = false;
            var note = new Label
            {
                Dock = DockStyle.Top, AutoSize = false, Height = 52, ForeColor = SystemColors.GrayText, Padding = new Padding(0, 0, 0, 6),
                Text = "Search runs against the tab's connection. The script stores the user's email (domainname), which is the same in every environment; the GUID is not."
            };
            var searchLabel = new Label { Dock = DockStyle.Top, AutoSize = false, Height = 18, Text = "Name, email or business unit" };
            var close = new Button { Text = "Close", AutoSize = true, DialogResult = DialogResult.Cancel };
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(0, 6, 0, 0) };
            buttons.Controls.Add(close);
            buttons.Controls.Add(_pick);
            var body = new Panel { Dock = DockStyle.Fill, Padding = new Padding(12) };
            // Added in reverse order for docking: the list fills what the labels and the search box leave.
            body.Controls.Add(_list);
            body.Controls.Add(_empty);
            body.Controls.Add(_search);
            body.Controls.Add(searchLabel);
            body.Controls.Add(note);
            body.Controls.Add(buttons);
            Controls.Add(body);
            AcceptButton = _pick;
            CancelButton = close;
            _search.TextChanged += (s, e) => ShowMatches();
            _list.SelectedIndexChanged += (s, e) => _pick.Enabled = _list.SelectedIndex >= 0;
            _list.DoubleClick += (s, e) => Pick(_list.SelectedIndex);
            _pick.Click += (s, e) => Pick(_list.SelectedIndex);
            ShowMatches();
        }

        /// <summary>What the search box holds; setting it filters the list as typing does.</summary>
        public string SearchText
        {
            get => _search.Text;
            set => _search.Text = value;
        }

        /// <summary>The rows as shown.</summary>
        public IReadOnlyList<string> RowTexts => _list.Items.Cast<string>().ToList();

        /// <summary>Picks the row at <paramref name="index"/> and closes the dialog with OK.</summary>
        public void Pick(int index)
        {
            if (index < 0 || index >= _shown.Count) return;
            PickedValue = _shown[index]?.DomainName ?? string.Empty;
            DialogResult = DialogResult.OK; // closes the dialog when shown modal
        }

        void ShowMatches()
        {
            _shown.Clear();
            _list.BeginUpdate();
            _list.Items.Clear();
            // The connected user (spec 4.3: RunAs "" means no impersonation) is offered when the search is empty.
            if (_search.Text.Trim().Length == 0)
            {
                _shown.Add(null);
                _list.Items.Add(ParamsPane.ConnectedUser + " · no impersonation");
            }
            foreach (var user in _users.Search(_search.Text))
            {
                _shown.Add(user);
                _list.Items.Add(user.FullName + " · " + user.DomainName + (string.IsNullOrEmpty(user.BusinessUnit) ? "" : " · " + user.BusinessUnit));
            }
            _list.EndUpdate();
            _empty.Visible = _shown.Count == 0;
            _pick.Enabled = false;
        }
    }
}
