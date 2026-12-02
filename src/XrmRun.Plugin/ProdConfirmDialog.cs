using System.Drawing;
using System.Windows.Forms;
using XrmRun.Core;

namespace XrmRun.Plugin
{
    // Spec 6.2 step 5, 7.4, 10.7: before a manual run with real writes on a Prod connection, the user types the environment name.
    // What it shows and which text confirms are ProdConfirmation's; Run stays off until the text matches.
    sealed class ProdConfirmDialog : Form
    {
        readonly ProdConfirmation _confirmation;
        readonly TextBox _typed = new TextBox { Dock = DockStyle.Top };
        readonly Button _run = new Button { Text = "Run", AutoSize = true, Enabled = false };
        readonly Label _details = new Label { Dock = DockStyle.Top, AutoSize = true, MaximumSize = new Size(420, 0), Padding = new Padding(0, 0, 0, 8) };

        public ProdConfirmDialog(ProdConfirmation confirmation)
        {
            _confirmation = confirmation;
            Text = "Real writes on production";
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            MinimizeBox = MaximizeBox = false;
            ShowInTaskbar = false;
            _details.Text = "Connection: " + (confirmation.ConnectionName ?? "(no name)") + "\n"
                + (string.IsNullOrEmpty(confirmation.WebUrl) ? "" : "URL: " + confirmation.WebUrl + "\n")
                + "Script: " + confirmation.ScriptName + "\n\n"
                + "DryRun is off, so this run changes live data. " + confirmation.Summary;
            var prompt = new Label { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(0, 0, 0, 4), Text = "Type " + confirmation.ExpectedName + " to run it." };
            var cancel = new Button { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(0, 10, 0, 0) };
            buttons.Controls.Add(cancel);
            buttons.Controls.Add(_run);
            var body = new Panel { Dock = DockStyle.Fill, Padding = new Padding(12), AutoSize = true, MinimumSize = new Size(440, 0) };
            // Added in reverse order for docking: the last added at the top.
            body.Controls.Add(buttons);
            body.Controls.Add(_typed);
            body.Controls.Add(prompt);
            body.Controls.Add(_details);
            Controls.Add(body);
            AcceptButton = _run;
            CancelButton = cancel;
            _typed.TextChanged += (s, e) => _run.Enabled = _confirmation.Accepts(_typed.Text);
            _run.Click += (s, e) => Confirm();
            Shown += (s, e) => _typed.Focus();
        }

        /// <summary>What the box holds; setting it is typing.</summary>
        public string TypedText
        {
            get => _typed.Text;
            set => _typed.Text = value;
        }

        /// <summary>Whether Run can be clicked: the text typed is the environment name.</summary>
        public bool CanRun => _run.Enabled;

        /// <summary>The details and the prompt, as shown.</summary>
        public string ShownText => _details.Text;

        /// <summary>The text typed once Run was clicked; null after Cancel or closing.</summary>
        public string Answer => DialogResult == DialogResult.OK ? _typed.Text : null;

        /// <summary>Clicks Run, as the user would: closes with OK only when the name typed matches.</summary>
        public void Confirm()
        {
            if (_run.Enabled) DialogResult = DialogResult.OK;
        }
    }
}
