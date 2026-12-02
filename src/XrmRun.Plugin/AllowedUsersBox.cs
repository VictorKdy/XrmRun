using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace XrmRun.Plugin
{
    // Spec 7.5: the RunAs allowed users of one kind of run, in the Policy tab: the list, a box to type an email or a systemuser id,
    // Add and Remove. It draws and raises; the Policy tab checks and stores through LayerAPolicy.
    sealed class AllowedUsersBox : TableLayoutPanel
    {
        readonly ListBox _list = new ListBox { Width = 200, Height = 56, IntegralHeight = false, Margin = new Padding(3, 2, 3, 2) };
        readonly TextBox _input = new TextBox { Width = 150, Margin = new Padding(3, 2, 3, 2) };
        readonly Button _add = new Button { Text = "Add", AutoSize = true, Margin = new Padding(2) };
        readonly Button _remove = new Button { Text = "Remove", AutoSize = true, Margin = new Padding(2) };
        readonly Label _error = new Label { AutoSize = true, MaximumSize = new Size(250, 0), ForeColor = Color.Firebrick, Visible = false };

        /// <summary>Raised by Add with the text typed; returns why it is refused, or null once added.</summary>
        public Func<string, string> Adding { get; set; }

        /// <summary>Raised by Remove with the selected entry.</summary>
        public event Action<string> Removing;

        public AllowedUsersBox(string caption)
        {
            AutoSize = true;
            ColumnCount = 1;
            Margin = new Padding(0, 2, 0, 2);
            Controls.Add(new Label { Text = caption, AutoSize = true, Margin = new Padding(3, 4, 3, 0) });
            Controls.Add(_list);
            var line = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
            line.Controls.AddRange(new Control[] { _input, _add, _remove });
            Controls.Add(line);
            Controls.Add(_error);
            _add.Click += (s, e) => Add();
            _input.KeyDown += (s, e) =>
            {
                if (e.KeyCode != Keys.Enter) return;
                e.SuppressKeyPress = true;
                Add();
            };
            _remove.Click += (s, e) => { if (_list.SelectedItem is string user) Removing?.Invoke(user); };
        }

        /// <summary>The users listed, as shown.</summary>
        public string[] Entries => _list.Items.Cast<string>().ToArray();

        /// <summary>Why the last Add was refused; empty when it was not.</summary>
        public string ErrorText => _error.Visible ? _error.Text : string.Empty;

        /// <summary>Shows the list.</summary>
        public void ShowUsers(IEnumerable<string> users)
        {
            _list.Items.Clear();
            foreach (var user in users ?? Enumerable.Empty<string>()) _list.Items.Add(user);
            _error.Visible = false;
        }

        /// <summary>Types a user and clicks Add, as the user would.</summary>
        public void TypeAndAdd(string text)
        {
            _input.Text = text;
            _add.PerformClick();
        }

        /// <summary>Selects an entry and clicks Remove, as the user would.</summary>
        public void SelectAndRemove(string user)
        {
            _list.SelectedItem = user;
            _remove.PerformClick();
        }

        void Add()
        {
            var refusal = Adding?.Invoke(_input.Text);
            _error.Text = refusal ?? string.Empty;
            _error.Visible = refusal != null;
            if (refusal == null) _input.Text = string.Empty;
        }
    }
}
