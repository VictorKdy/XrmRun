using System;
using System.Diagnostics;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;
using XrmRun.Core;

namespace XrmRun.Plugin
{
    // Spec 7.3, 8.3: a bridge run waits before its first real request of an Approval category; the user approves or refuses it here.
    // What it shows is ApprovalRequest's. Closing it refuses; the run withdraws it (Withdraw) once it no longer waits. It is not
    // modal, so the tab's Cancel button still stops the run while it waits.
    sealed class ApprovalDialog : Form
    {
        readonly Label _details = new Label { Dock = DockStyle.Top, AutoSize = true, MaximumSize = new Size(460, 0), Padding = new Padding(0, 0, 0, 8) };
        readonly Label _note = new Label { Dock = DockStyle.Top, AutoSize = true, MaximumSize = new Size(460, 0), Padding = new Padding(0, 8, 0, 0) };
        readonly LinkLabel _open = new LinkLabel { Dock = DockStyle.Top, AutoSize = true, Text = "Open the file" };
        readonly Button _approve = new Button { Text = "Approve", AutoSize = true };
        readonly Button _refuse = new Button { Text = "Refuse", AutoSize = true };
        readonly TaskCompletionSource<bool> _done = new TaskCompletionSource<bool>();
        readonly ToolTip _tip = new ToolTip();

        public ApprovalDialog(ApprovalRequest question)
        {
            Question = question;
            Text = "Approve a bridge run request";
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            MinimizeBox = MaximizeBox = false;
            ShowInTaskbar = false;
            _details.Text = "An agent's bridge run waits for your answer before it sends this request.\n\n"
                + "Connection: " + question.Connection + "\n"
                + "Script: " + question.ScriptFile + "\n"
                + "Request: " + question.Request + "\n"
                + "Category: " + question.CategoryLabel + "\n"
                + "DryRun: " + question.DryRunText;
            _note.Text = question.Note;
            _open.Visible = !string.IsNullOrEmpty(question.ScriptPath);
            _tip.SetToolTip(_open, question.ScriptPath ?? "");
            _open.LinkClicked += (s, e) => OpenFile();
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(0, 10, 0, 0) };
            buttons.Controls.Add(_refuse);
            buttons.Controls.Add(_approve);
            var body = new Panel { Dock = DockStyle.Fill, Padding = new Padding(12), AutoSize = true, MinimumSize = new Size(480, 0) };
            // Added in reverse order for docking: the last added at the top.
            body.Controls.Add(buttons);
            body.Controls.Add(_note);
            body.Controls.Add(_open);
            body.Controls.Add(_details);
            Controls.Add(body);
            // No default button: Enter never approves by mistake. Esc and the close box refuse.
            CancelButton = _refuse;
            _approve.Click += (s, e) => Approve();
            _refuse.Click += (s, e) => Refuse();
            Shown += (s, e) => _refuse.Focus();
            FormClosed += (s, e) => _done.TrySetResult(Approved);
        }

        public ApprovalRequest Question { get; }

        /// <summary>The text shown above the buttons.</summary>
        public string ShownText => _details.Text + "\n" + (string.IsNullOrEmpty(Question.ScriptPath) ? "" : _open.Text + "\n") + _note.Text;

        /// <summary>True once Approve was clicked; false after Refuse, closing, or a withdrawal.</summary>
        public bool Approved { get; private set; }

        /// <summary>Done once answered, closed or withdrawn.</summary>
        public Task Done => _done.Task;

        /// <summary>True once the run withdrew the question (it no longer waits: Cancel or timeout).</summary>
        public bool Withdrawn { get; private set; }

        /// <summary>Clicks Approve, as the user would.</summary>
        public void Approve()
        {
            if (_done.Task.IsCompleted) return;
            Approved = true;
            Answered(DialogResult.OK);
        }

        /// <summary>Clicks Refuse, as the user would.</summary>
        public void Refuse() => Answered(DialogResult.Cancel);

        /// <summary>The run no longer waits for the answer: the dialog closes without one.</summary>
        public void Withdraw()
        {
            if (IsDisposed || _done.Task.IsCompleted) return;
            Withdrawn = true;
            Answered(DialogResult.Abort);
        }

        void Answered(DialogResult result)
        {
            if (_done.Task.IsCompleted) return;
            _done.TrySetResult(Approved);
            DialogResult = result;
            if (Visible) Close();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _tip.Dispose();
            base.Dispose(disposing);
        }

        // The script in the app Windows opens .cs files with, to read it before answering.
        void OpenFile()
        {
            try { Process.Start(new ProcessStartInfo(Question.ScriptPath) { UseShellExecute = true }); }
            catch (Exception failed) when (failed is System.ComponentModel.Win32Exception || failed is InvalidOperationException || failed is System.IO.FileNotFoundException)
            {
                _open.Text = "Couldn't open the file: " + failed.Message;
            }
        }
    }
}
