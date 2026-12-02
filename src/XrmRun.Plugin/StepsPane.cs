using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using XrmRun.Core;

namespace XrmRun.Plugin
{
    // Spec 10.5: the Steps tab. One row per step: its status, "n. title" and a Run button that runs that step alone.
    sealed class StepsPane : UserControl
    {
        sealed class Row
        {
            public int Number;
            public Label Status, Title;
            public Button Run;
        }

        readonly TableLayoutPanel _table = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 3, Padding = new Padding(4) };
        // The [Cleanup] row under the steps: its status and "Cleanup · Always"; no Run button (it runs after the steps).
        readonly FlowLayoutPanel _cleanupRow = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = false, Padding = new Padding(4, 0, 4, 0), Visible = false };
        readonly Label _cleanupStatus = new Label { AutoSize = true, Margin = new Padding(3, 6, 3, 6) };
        readonly Label _cleanupTitle = new Label { AutoSize = true, Margin = new Padding(3, 6, 3, 6) };
        readonly Label _note = new Label { Dock = DockStyle.Top, AutoSize = false, Height = 48, ForeColor = SystemColors.GrayText, Padding = new Padding(6, 6, 6, 0) };
        readonly List<Row> _rows = new List<Row>();
        readonly Panel _resetBar = new Panel { Dock = DockStyle.Top, Height = 36 };
        readonly ToolTip _tips = new ToolTip();
        readonly Font _bold;
        bool _runEnabled = true;

        /// <summary>Raised with the step number when its Run button is clicked.</summary>
        public event Action<int> RunStep;

        /// <summary>Raised when Reset state is clicked (spec 10.5); the owner asks for confirmation.</summary>
        public event Action ResetState;

        /// <summary>Deletes the script's state.json once confirmed.</summary>
        public Button ResetButton { get; } = new Button { Text = "Reset state", AutoSize = true, Location = new Point(8, 6) };

        public StepsPane()
        {
            AutoScroll = true;
            _bold = new Font(Font, FontStyle.Bold);
            _table.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            _table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            _table.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            _resetBar.Controls.Add(ResetButton);
            _tips.SetToolTip(ResetButton, "Deletes the values this script keeps in ctx.State, so its next run starts empty.");
            ResetButton.Click += (s, e) => ResetState?.Invoke();
            _cleanupStatus.Font = _bold;
            _cleanupRow.Controls.Add(_cleanupStatus);
            _cleanupRow.Controls.Add(_cleanupTitle);
            _tips.SetToolTip(_cleanupTitle, "The script's [Cleanup] method. It runs after the steps, as the Cleanup host const says.");
            // Added in reverse order for docking: the cleanup row under the table, the note under it, Reset state under the note.
            Controls.Add(_resetBar);
            Controls.Add(_note);
            Controls.Add(_cleanupRow);
            Controls.Add(_table);
            ShowSteps(new StepResult[0]);
        }

        /// <summary>Each row as shown: "n Status".</summary>
        public IReadOnlyList<string> RowTexts => _rows.Select(r => r.Number + " " + r.Status.Text).ToList();

        /// <summary>The Run button of a step, or null.</summary>
        public Button RunButtonOf(int number) => _rows.FirstOrDefault(r => r.Number == number)?.Run;

        /// <summary>Raised after the rows changed, with their texts.</summary>
        public event Action<IReadOnlyList<string>> RowsChanged;

        /// <summary>The steps as shown, with their statuses (what to show is decided by <see cref="StepListing"/>).</summary>
        public IReadOnlyList<StepResult> Steps { get; private set; } = new StepResult[0];

        /// <summary>Shows these steps with their statuses.</summary>
        public void ShowSteps(IReadOnlyList<StepResult> steps)
        {
            Steps = steps;
            if (!_rows.Select(r => r.Title.Text).SequenceEqual(steps.Select(TitleText))) Rebuild(steps);
            for (var i = 0; i < _rows.Count; i++)
            {
                _rows[i].Status.Text = steps[i].Status.ToString();
                _rows[i].Status.ForeColor = ColorOf(steps[i].Status);
            }
            _note.Text = steps.Count == 0
                ? "No steps yet. Add [Step(1, \"title\")] methods, or a public void Run(Ctx ctx) method."
                : "Steps run in number order. Click Run on a step to run only that step.";
            RowsChanged?.Invoke(RowTexts);
        }

        /// <summary>The script's [Cleanup] method as shown, with its status; null when the script has none.</summary>
        public CleanupResult Cleanup { get; private set; }

        /// <summary>The cleanup row as shown: "Cleanup Status"; null when hidden.</summary>
        public string CleanupRowText => Cleanup == null ? null : "Cleanup " + _cleanupStatus.Text;

        /// <summary>Raised after the cleanup row changed, with its text (null when hidden).</summary>
        public event Action<string> CleanupRowChanged;

        /// <summary>Shows the cleanup row with its status, or hides it when <paramref name="cleanup"/> is null (spec 10.5).</summary>
        public void ShowCleanup(CleanupResult cleanup)
        {
            Cleanup = cleanup;
            _cleanupRow.Visible = cleanup != null;
            if (cleanup != null)
            {
                _cleanupStatus.Text = cleanup.Status.ToString();
                _cleanupStatus.ForeColor = ColorOf(cleanup.Status);
                _cleanupTitle.Text = "Cleanup · " + cleanup.Mode;
            }
            CleanupRowChanged?.Invoke(CleanupRowText);
        }

        /// <summary>Turns the Run buttons and Reset state off while a run is in progress.</summary>
        public void EnableRun(bool enabled)
        {
            _runEnabled = enabled;
            foreach (var row in _rows) row.Run.Enabled = enabled;
            ResetButton.Enabled = enabled;
        }

        static string TitleText(StepResult step) => step.Number + ". " + step.Title;

        void Rebuild(IReadOnlyList<StepResult> steps)
        {
            _table.SuspendLayout();
            _table.Controls.Clear();
            foreach (var row in _rows) { row.Status.Dispose(); row.Title.Dispose(); row.Run.Dispose(); }
            _rows.Clear();
            _table.RowCount = steps.Count;
            foreach (var step in steps)
            {
                var row = new Row
                {
                    Number = step.Number,
                    Status = new Label { AutoSize = true, Anchor = AnchorStyles.Left, Font = _bold, Margin = new Padding(3, 6, 3, 6) },
                    Title = new Label { AutoSize = true, Anchor = AnchorStyles.Left, Text = TitleText(step), Margin = new Padding(3, 6, 3, 6) },
                    Run = new Button { Text = "Run", AutoSize = true, Enabled = _runEnabled }
                };
                var number = step.Number;
                row.Run.Click += (s, e) => RunStep?.Invoke(number);
                _rows.Add(row);
                _table.Controls.Add(row.Status);
                _table.Controls.Add(row.Title);
                _table.Controls.Add(row.Run);
            }
            _table.ResumeLayout();
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing) { _bold.Dispose(); _tips.Dispose(); }
        }

        static Color ColorOf(StepStatus status)
        {
            switch (status)
            {
                case StepStatus.Success: return Color.SeaGreen;
                case StepStatus.Running: return Color.RoyalBlue;
                case StepStatus.Failed:
                case StepStatus.Blocked: return Color.Firebrick;
                case StepStatus.Cancelled:
                case StepStatus.Skipped: return Color.DarkOrange;
                default: return SystemColors.GrayText;
            }
        }
    }
}
