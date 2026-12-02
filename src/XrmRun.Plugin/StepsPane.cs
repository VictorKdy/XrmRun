using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using XrmRun.Core;

namespace XrmRun.Plugin
{
    // Spec 10.5: the Steps tab. One row per step: its status, "n. title", its checks ("2/3 checks", a click lists them) and a Run
    // button that runs that step alone.
    sealed class StepsPane : UserControl
    {
        sealed class Row
        {
            public int Number;
            public Label Status, Title;
            public Button Run;
            public ChecksView Checks;
        }

        // The colours of a check that held and of one that failed, in the Steps tab and the log.
        internal static readonly Color PassedColor = Color.SeaGreen, FailedColor = Color.Firebrick;

        // A step's or the cleanup's ctx.Expect checks: "2/3 checks ▸" (error colour when one failed), a click shows or hides the list
        // of ✓/✗ lines. A failed check opens the list.
        sealed class ChecksView : IDisposable
        {
            public readonly LinkLabel Count = new LinkLabel { AutoSize = true, Margin = new Padding(3, 6, 3, 6), LinkBehavior = LinkBehavior.HoverUnderline, Visible = false };
            public readonly FlowLayoutPanel List = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = new Padding(3, 0, 3, 6), Visible = false };
            IReadOnlyList<CheckResult> _shown = new CheckResult[0];
            bool _expanded, _countShown, _listShown;

            public ChecksView(ToolTip tips)
            {
                Count.LinkClicked += (s, e) => Toggle();
                tips.SetToolTip(Count, "The ctx.Expect checks of the last run. Click to show or hide them.");
            }

            public void Toggle()
            {
                _expanded = !_expanded;
                Refresh();
            }

            public void Show(IReadOnlyList<CheckResult> checks)
            {
                // checks: the self-test's break mode shows no checks, so the checks case FAILS.
                if (SelfTest.BreakChecks) checks = new CheckResult[0];
                if (checks.Count == 0) _expanded = false;
                else if (!CheckResult.AnyFailed(_shown) && CheckResult.AnyFailed(checks)) _expanded = true;
                if (!checks.Select(c => c.LogLine).SequenceEqual(_shown.Select(c => c.LogLine)))
                {
                    // The lines are added with the list's layout held: one layout for the list, not one per line.
                    List.SuspendLayout();
                    try
                    {
                        foreach (Control line in List.Controls.Cast<Control>().ToList()) line.Dispose();
                        foreach (var check in checks)
                            List.Controls.Add(new Label { AutoSize = true, Text = check.LogLine, ForeColor = check.Ok ? PassedColor : FailedColor, Margin = new Padding(0, 1, 0, 1) });
                    }
                    finally { List.ResumeLayout(true); }
                }
                _shown = checks;
                Refresh();
            }

            // Each step update calls this for every row: a property is set only when it changes, since each change of an AutoSize
            // control lays the whole steps table out again (the UI stall of P7-11: 256-280 ms).
            void Refresh()
            {
                var text = CheckResult.Count(_shown);
                // Visible reads false while the Steps tab is hidden, so the wanted state is kept here.
                if (_countShown != (text != null)) Count.Visible = _countShown = text != null;
                if (_listShown != (text != null && _expanded)) List.Visible = _listShown = text != null && _expanded;
                if (text == null) return;
                text += _expanded ? " ▾" : " ▸";
                if (Count.Text != text) Count.Text = text;
                var color = CheckResult.AnyFailed(_shown) ? FailedColor : SystemColors.ControlText;
                if (Count.LinkColor != color) Count.LinkColor = Count.ActiveLinkColor = Count.VisitedLinkColor = color;
            }

            /// <summary>"2/3 checks", or null when hidden.</summary>
            public string Text => Count.Visible ? CheckResult.Count(_shown) : null;

            public bool ShowsFailed => Count.Visible && Count.LinkColor == FailedColor;

            /// <summary>The ✓/✗ lines as shown; empty while the list is hidden.</summary>
            public IReadOnlyList<string> Lines => List.Visible ? List.Controls.Cast<Control>().Select(c => c.Text).ToList() : new List<string>();

            public void Dispose()
            {
                Count.Dispose();
                List.Dispose();
            }
        }

        // Spec 10.5: above the steps, the scenario they show (a script with scenarios only), the one running during a series.
        readonly Label _head = new Label { Dock = DockStyle.Top, Height = 22, Padding = new Padding(7, 6, 6, 0), ForeColor = ParamsPane.ScenarioColor, Visible = false };
        readonly TableLayoutPanel _table = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 4, Padding = new Padding(4) };
        // The [Cleanup] row under the steps: its status, "Cleanup · Always" and its checks; no Run button (it runs after the steps).
        readonly FlowLayoutPanel _cleanupRow = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = false, Padding = new Padding(4, 0, 4, 0), Visible = false };
        readonly Label _cleanupStatus = new Label { AutoSize = true, Margin = new Padding(3, 6, 3, 6) };
        readonly Label _cleanupTitle = new Label { AutoSize = true, Margin = new Padding(3, 6, 3, 6) };
        readonly ChecksView _cleanupChecks;
        readonly Panel _cleanupList = new Panel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(4, 0, 4, 0), Visible = false };
        readonly Label _note = new Label { Dock = DockStyle.Top, AutoSize = false, Height = 48, ForeColor = SystemColors.GrayText, Padding = new Padding(6, 6, 6, 0) };
        readonly List<Row> _rows = new List<Row>();
        readonly Panel _resetBar = new Panel { Dock = DockStyle.Top, Height = 36 };
        readonly ToolTip _tips = new ToolTip();
        readonly Font _bold;
        bool _runEnabled = true, _cleanupShown;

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
            _table.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            _resetBar.Controls.Add(ResetButton);
            _tips.SetToolTip(ResetButton, "Deletes the values this script keeps in ctx.State, so its next run starts empty.");
            ResetButton.Click += (s, e) => ResetState?.Invoke();
            _cleanupStatus.Font = _bold;
            _cleanupChecks = new ChecksView(_tips);
            _cleanupRow.Controls.Add(_cleanupStatus);
            _cleanupRow.Controls.Add(_cleanupTitle);
            _cleanupRow.Controls.Add(_cleanupChecks.Count);
            _cleanupList.Controls.Add(_cleanupChecks.List);
            _tips.SetToolTip(_cleanupTitle, "The script's [Cleanup] method. It runs after the steps, as the Cleanup host const says.");
            // Added in reverse order for docking: the cleanup row under the table, its checks under it, the note under them, Reset
            // state under the note.
            Controls.Add(_resetBar);
            Controls.Add(_note);
            Controls.Add(_cleanupList);
            Controls.Add(_cleanupRow);
            Controls.Add(_table);
            Controls.Add(_head);
            ShowSteps(new StepResult[0]);
        }

        /// <summary>The line above the steps: <c>Scenario: Outlook</c>, or <c>Scenario 2/3 · Outlook</c> in a series; null hides it.</summary>
        public void ShowHead(string text)
        {
            if (text == HeadText) return;
            HeadText = text;
            _head.Text = text ?? string.Empty;
            _head.Visible = text != null;
        }

        /// <summary>The line above the steps as shown; null when hidden.</summary>
        public string HeadText { get; private set; }

        /// <summary>
        /// Spec 6.3: Reset state deletes the state of the scenario shown, which its button names (<c>Reset state · Outlook</c>); null
        /// for the file's own values, or a script without scenarios.
        /// </summary>
        public void ShowResetFor(string scenario)
        {
            var text = scenario == null ? "Reset state" : "Reset state · " + scenario;
            if (ResetButton.Text != text) ResetButton.Text = text;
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
            // Spec 10.5, P7-11: the rows change with the pane's and the table's layout held, so a run's step update lays the table out
            // once, not once per label changed.
            SuspendLayout();
            _table.SuspendLayout();
            try
            {
                if (!_rows.Select(r => r.Title.Text).SequenceEqual(steps.Select(TitleText))) Rebuild(steps);
                for (var i = 0; i < _rows.Count; i++)
                {
                    SetText(_rows[i].Status, steps[i].Status.ToString());
                    var color = ColorOf(steps[i].Status);
                    if (_rows[i].Status.ForeColor != color) _rows[i].Status.ForeColor = color;
                    _rows[i].Checks.Show(steps[i].Checks);
                }
                SetText(_note, steps.Count == 0
                    ? "No steps yet. Add [Step(1, \"title\")] methods, or a public void Run(Ctx ctx) method."
                    : "Steps run in number order. Click Run on a step to run only that step.");
            }
            finally
            {
                _table.ResumeLayout(true);
                ResumeLayout(true);
            }
            RowsChanged?.Invoke(RowTexts);
        }

        static void SetText(Control control, string text)
        {
            if (control.Text != text) control.Text = text;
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
            SuspendLayout();
            _cleanupRow.SuspendLayout();
            try
            {
                if (_cleanupShown != (cleanup != null)) _cleanupRow.Visible = _cleanupList.Visible = _cleanupShown = cleanup != null;
                _cleanupChecks.Show(cleanup?.Checks ?? new CheckResult[0]);
                if (cleanup != null)
                {
                    SetText(_cleanupStatus, cleanup.Status.ToString());
                    var color = ColorOf(cleanup.Status);
                    if (_cleanupStatus.ForeColor != color) _cleanupStatus.ForeColor = color;
                    SetText(_cleanupTitle, "Cleanup · " + cleanup.Mode);
                }
            }
            finally
            {
                _cleanupRow.ResumeLayout(true);
                ResumeLayout(true);
            }
            CleanupRowChanged?.Invoke(CleanupRowText);
        }

        /// <summary>The checks count of a step (or of the cleanup, for null) as shown: "2/3 checks"; null when hidden.</summary>
        public string ChecksTextOf(int? number) => ChecksOf(number)?.Text;

        /// <summary>True when the checks count of a step (or of the cleanup, for null) shows in the error colour.</summary>
        public bool ChecksShowFailed(int? number) => ChecksOf(number)?.ShowsFailed == true;

        /// <summary>The ✓/✗ lines listed under a step (or the cleanup, for null); empty while its list is hidden.</summary>
        public IReadOnlyList<string> CheckLinesOf(int? number) => ChecksOf(number)?.Lines ?? new List<string>();

        /// <summary>Shows or hides the list of a step's (or the cleanup's, for null) checks, as a click on its count does.</summary>
        public void ToggleChecks(int? number) => ChecksOf(number)?.Toggle();

        ChecksView ChecksOf(int? number) => number == null ? _cleanupChecks : _rows.FirstOrDefault(r => r.Number == number)?.Checks;

        /// <summary>Turns the Run buttons and Reset state off while a run is in progress.</summary>
        public void EnableRun(bool enabled)
        {
            _runEnabled = enabled;
            foreach (var row in _rows) row.Run.Enabled = enabled;
            ResetButton.Enabled = enabled;
        }

        static string TitleText(StepResult step) => step.Number + ". " + step.Title;

        // Called with the table's layout held. The rows already there are kept (their title and number change in place); only the
        // missing ones are made and the extra ones disposed, so another script's steps cost no new windows when the count is the same.
        void Rebuild(IReadOnlyList<StepResult> steps)
        {
            for (var i = steps.Count; i < _rows.Count; i++)
            {
                var row = _rows[i];
                foreach (var control in new Control[] { row.Status, row.Title, row.Checks.Count, row.Run, row.Checks.List }) _table.Controls.Remove(control);
                row.Status.Dispose(); row.Title.Dispose(); row.Run.Dispose(); row.Checks.Dispose();
            }
            if (_rows.Count > steps.Count) _rows.RemoveRange(steps.Count, _rows.Count - steps.Count);
            // Two table rows per step: the step, then its checks list under the title.
            _table.RowCount = steps.Count * 2;
            for (var i = 0; i < steps.Count; i++)
            {
                var step = steps[i];
                if (i < _rows.Count)
                {
                    _rows[i].Number = step.Number;
                    SetText(_rows[i].Title, TitleText(step));
                    continue;
                }
                var row = new Row
                {
                    Number = step.Number,
                    Status = new Label { AutoSize = true, Anchor = AnchorStyles.Left, Font = _bold, Margin = new Padding(3, 6, 3, 6) },
                    Title = new Label { AutoSize = true, Anchor = AnchorStyles.Left, Text = TitleText(step), Margin = new Padding(3, 6, 3, 6) },
                    Run = new Button { Text = "Run", AutoSize = true, Enabled = _runEnabled },
                    Checks = new ChecksView(_tips)
                };
                row.Checks.Count.Anchor = AnchorStyles.Left;
                row.Run.Click += (s, e) => RunStep?.Invoke(row.Number);
                _rows.Add(row);
                _table.Controls.Add(row.Status, 0, i * 2);
                _table.Controls.Add(row.Title, 1, i * 2);
                _table.Controls.Add(row.Checks.Count, 2, i * 2);
                _table.Controls.Add(row.Run, 3, i * 2);
                _table.Controls.Add(row.Checks.List, 1, i * 2 + 1);
                _table.SetColumnSpan(row.Checks.List, 3);
            }
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing) { _bold.Dispose(); _tips.Dispose(); _cleanupChecks.Dispose(); }
        }

        static Color ColorOf(StepStatus status)
        {
            switch (status)
            {
                case StepStatus.Success: return PassedColor;
                case StepStatus.Running: return Color.RoyalBlue;
                case StepStatus.Failed:
                case StepStatus.Blocked: return FailedColor;
                case StepStatus.Cancelled:
                case StepStatus.Skipped: return Color.DarkOrange;
                default: return SystemColors.GrayText;
            }
        }
    }
}
