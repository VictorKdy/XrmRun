using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using XrmRun.Core;

namespace XrmRun.Plugin
{
    // Spec 10.4: closing the tool (or XrmToolBox) with tabs holding unsaved edits asks once, listing them: Save all (Yes), Discard
    // (No), or Cancel, which keeps the tool open. XrmToolBox lets a tool cancel only the close of its own tab; when XrmToolBox itself
    // closes (or closes all its tabs) it goes on whatever the tool answers, so the dialog offers no Cancel then.
    sealed class UnsavedTabsDialog : Form
    {
        public UnsavedTabsDialog(IReadOnlyList<string> files, bool canCancel)
        {
            Text = "Unsaved edits";
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            MinimizeBox = MaximizeBox = ControlBox = false;
            ShowInTaskbar = false;
            var question = new Label { Dock = DockStyle.Top, AutoSize = true, MaximumSize = new Size(420, 0), Text = ScriptTabs.UnsavedOnClose(files) };
            var save = new Button { Text = "Save all", AutoSize = true, DialogResult = DialogResult.Yes };
            var discard = new Button { Text = "Discard", AutoSize = true, DialogResult = DialogResult.No };
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(0, 12, 0, 0) };
            if (canCancel)
            {
                var cancel = new Button { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
                buttons.Controls.Add(cancel);
                CancelButton = cancel;
            }
            buttons.Controls.Add(discard);
            buttons.Controls.Add(save);
            var body = new Panel { Dock = DockStyle.Fill, Padding = new Padding(12), AutoSize = true, MinimumSize = new Size(360, 0) };
            // Added in reverse order for docking: the last added at the top.
            body.Controls.Add(buttons);
            body.Controls.Add(question);
            Controls.Add(body);
            AcceptButton = save;
        }
    }
}
