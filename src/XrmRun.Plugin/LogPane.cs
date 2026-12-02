using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using XrmRun.Core;
using XrmRun.Host;

namespace XrmRun.Plugin
{
    // Spec 10.8: the live log. Links are blue and underlined: the run folder on the first line, URLs (record links) and repo
    // paths that exist. A click opens a folder in Explorer, selects a file in Explorer, or opens a URL in the browser.
    sealed class LogPane : RichTextBox
    {
        public sealed class Link
        {
            public int Line, Start, Length;
            public LinkOpens Kind;
            public string Target;
        }

        readonly List<Link> _links = new List<Link>();
        readonly HashSet<int> _highlighted = new HashSet<int>();
        // The ctx.Expect lines: true for ✓, false for ✗.
        readonly Dictionary<int, bool> _checkLines = new Dictionary<int, bool>();
        readonly Font _linkFont;
        readonly Font _highlightFont;

        public LogPane()
        {
            ReadOnly = true;
            WordWrap = false;
            DetectUrls = false;
            ScrollBars = RichTextBoxScrollBars.Both;
            BackColor = SystemColors.Window;
            Font = new Font("Consolas", 10);
            _linkFont = new Font(Font, FontStyle.Underline);
            _highlightFont = new Font(Font, FontStyle.Bold);
            OpenLink = Open;
        }

        /// <summary>The repo root that repo paths in the log resolve against; null: they are not links.</summary>
        public string RepoRoot { get; set; }

        /// <summary>
        /// Self-test only: each append that held the UI thread 50 ms or more, with its line, the log's length before it and the
        /// collections that ran meanwhile, so a UI stall under <see cref="AppendLine"/> says what it was appending.
        /// </summary>
        internal static readonly List<Dictionary<string, object>> SlowAppends = new List<Dictionary<string, object>>();

        /// <summary>What a click on a link does; the self-test swaps it to record clicks instead of opening windows.</summary>
        public Action<Link> OpenLink { get; set; }

        /// <summary>
        /// Appends a line. When <paramref name="folder"/> is set, the part of the line that names it becomes a link to it. URLs
        /// and repo paths that exist under <see cref="RepoRoot"/> become links too.
        /// </summary>
        public void AppendLine(string text, string folder = null)
        {
            if (!SelfTest.Active)
            {
                Append(text, folder);
                return;
            }
            var timer = Stopwatch.StartNew();
            int gen0 = GC.CollectionCount(0), gen2 = GC.CollectionCount(2), before = TextLength;
            Append(text, folder);
            if (timer.ElapsedMilliseconds < 50) return;
            lock (SlowAppends)
                SlowAppends.Add(new Dictionary<string, object>
                {
                    { "ms", timer.ElapsedMilliseconds }, { "text", text.Length > 120 ? text.Substring(0, 120) : text }, { "chars", before },
                    { "focused", Focused }, { "gcGen0", GC.CollectionCount(0) - gen0 }, { "gcGen2", GC.CollectionCount(2) - gen2 }
                });
        }

        void Append(string text, string folder)
        {
            var lineStart = TextLength;
            AppendText(text + "\n");
            var line = GetLineFromCharIndex(lineStart);
            // Spec 5: a ctx.Expect line, ✓ or ✗, in the success or error colour (a bridge run's too, after its prefix).
            var body = text.StartsWith(BridgeResponse.LogPrefix, StringComparison.Ordinal) ? text.Substring(BridgeResponse.LogPrefix.Length) : text;
            if (CheckOf(body) is bool ok)
            {
                _checkLines[line] = ok;
                Select(lineStart, text.Length);
                SelectionColor = ok ? StepsPane.PassedColor : StepsPane.FailedColor;
            }
            var added = new List<Link>();
            var at = folder == null ? -1 : text.LastIndexOf(folder, StringComparison.Ordinal);
            // The run header links its folder only; any other line gets its URLs and existing repo paths.
            if (at >= 0) added.Add(new Link { Line = line, Start = lineStart + at, Length = folder.Length, Kind = LinkOpens.Folder, Target = folder });
            else
                added.AddRange(ScriptHost.FindLogLinks(RepoRoot, text).Select(l => new Link { Line = line, Start = lineStart + l.Start, Length = l.Length, Kind = l.Opens, Target = l.Target }));
            foreach (var link in added)
            {
                _links.Add(link);
                Select(link.Start, link.Length);
                SelectionColor = Color.Blue;
                SelectionFont = _linkFont;
            }
            // Spec 7.2: a line about external sends (emails, AI calls) stands out, a bridge run's too (spec 10.8: after its prefix).
            if (body.StartsWith(ExternalSendKind.Marker, StringComparison.Ordinal))
            {
                _highlighted.Add(line);
                Select(lineStart, text.Length);
                SelectionBackColor = ExternalSendBack;
                SelectionFont = _highlightFont;
            }
            if (added.Count > 0 || _highlighted.Contains(line) || _checkLines.ContainsKey(line)) Select(TextLength, 0);
        }

        // True for a check that held, false for one that failed, null for any other line.
        static bool? CheckOf(string line) =>
            line.StartsWith(CheckResult.PassedMark, StringComparison.Ordinal) ? true : line.StartsWith(CheckResult.FailedMark, StringComparison.Ordinal) ? false : (bool?)null;

        public void ClearLines()
        {
            Clear();
            _links.Clear();
            _highlighted.Clear();
            _checkLines.Clear();
            PastRunId = null;
        }

        /// <summary>The run id of the past run the log shows (spec 10.3), null while it shows the tab's own run or Validate.</summary>
        public string PastRunId { get; private set; }

        /// <summary>
        /// Shows a past run's log in place of the tab's (spec 10.3): <paramref name="header"/> lines on a grey band that say whose log
        /// it is, then its lines with their links, found off the UI thread (<paramref name="links"/>, one list per line). The text goes
        /// in at once and the window redraws once, so a long log does not hold the UI thread line by line.
        /// </summary>
        /// <param name="headerFolder">A folder the second header line names, linked.</param>
        /// <param name="runFolder">The folder the log's first line names when it is the run header (spec 9), linked; else null.</param>
        public void ShowPastRun(string runId, IReadOnlyList<string> header, string headerFolder, IReadOnlyList<string> lines, IReadOnlyList<IReadOnlyList<LogLinkTarget>> links, string runFolder)
        {
            ClearLines();
            var text = new StringBuilder();
            var added = new List<Link>();
            var headerEnd = 0;
            void Add(string line, IEnumerable<Link> lineLinks)
            {
                var start = text.Length;
                foreach (var link in lineLinks) { link.Start += start; added.Add(link); }
                text.Append(line).Append('\n');
            }
            for (var i = 0; i < header.Count; i++)
            {
                var at = headerFolder == null ? -1 : header[i].LastIndexOf(headerFolder, StringComparison.Ordinal);
                Add(header[i], at < 0 ? new Link[0] : new[] { new Link { Line = i, Start = at, Length = headerFolder.Length, Kind = LinkOpens.Folder, Target = headerFolder } });
            }
            headerEnd = text.Length;
            for (var i = 0; i < lines.Count; i++)
            {
                var line = header.Count + i;
                var at = i == 0 && runFolder != null ? lines[0].LastIndexOf(runFolder, StringComparison.Ordinal) : -1;
                if (at >= 0) Add(lines[i], new[] { new Link { Line = line, Start = at, Length = runFolder.Length, Kind = LinkOpens.Folder, Target = runFolder } });
                else Add(lines[i], links[i].Select(l => new Link { Line = line, Start = l.Start, Length = l.Length, Kind = l.Opens, Target = l.Target }));
                if (lines[i].StartsWith(ExternalSendKind.Marker, StringComparison.Ordinal)) _highlighted.Add(line);
                if (CheckOf(lines[i]) is bool ok) _checkLines[line] = ok;
            }
            SendMessage(Handle, WmSetRedraw, IntPtr.Zero, IntPtr.Zero);
            try
            {
                Text = text.ToString();
                Select(0, headerEnd);
                SelectionBackColor = PastRunBack;
                SelectionFont = _highlightFont;
                foreach (var check in _checkLines)
                {
                    Select(GetFirstCharIndexFromLine(check.Key), lines[check.Key - header.Count].Length);
                    SelectionColor = check.Value ? StepsPane.PassedColor : StepsPane.FailedColor;
                }
                foreach (var link in added)
                {
                    _links.Add(link);
                    Select(link.Start, link.Length);
                    SelectionColor = Color.Blue;
                    SelectionFont = _linkFont;
                }
                foreach (var line in _highlighted)
                {
                    var start = GetFirstCharIndexFromLine(line);
                    Select(start, lines[line - header.Count].Length);
                    SelectionBackColor = ExternalSendBack;
                    SelectionFont = _highlightFont;
                }
                Select(0, 0);
            }
            finally
            {
                SendMessage(Handle, WmSetRedraw, (IntPtr)1, IntPtr.Zero);
                Invalidate();
            }
            PastRunId = runId;
        }

        static readonly Color PastRunBack = Color.FromArgb(0xe5, 0xe7, 0xeb), ExternalSendBack = Color.FromArgb(255, 236, 179);
        const int WmSetRedraw = 0x000B;

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);

        /// <summary>Whether a line is highlighted as an external-send line.</summary>
        public bool IsHighlighted(int line) => _highlighted.Contains(line);

        /// <summary>The colour a line is drawn in, read back from the text box (the self-test's check of ✓/✗ lines).</summary>
        public Color ColorOfLine(int line)
        {
            var (start, length) = (SelectionStart, SelectionLength);
            Select(GetFirstCharIndexFromLine(line), 1);
            var color = SelectionColor;
            Select(start, length);
            return color;
        }

        /// <summary>The folder a line links to, or null.</summary>
        public string LinkOnLine(int line) => _links.FirstOrDefault(l => l.Line == line && l.Kind == LinkOpens.Folder)?.Target;

        /// <summary>The links of a line, in order.</summary>
        public IReadOnlyList<Link> LinksOnLine(int line) => _links.Where(l => l.Line == line).OrderBy(l => l.Start).ToList();

        Link LinkAt(Point point)
        {
            // GetCharIndexFromPosition returns the nearest character, also for a point past the end of the line.
            var index = GetCharIndexFromPosition(point);
            var link = _links.FirstOrDefault(l => index >= l.Start && index < l.Start + l.Length);
            if (link == null) return null;
            var lastChar = GetPositionFromCharIndex(link.Start + link.Length - 1);
            return point.X <= lastChar.X + TextRenderer.MeasureText("M", Font).Width ? link : null;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            Cursor = LinkAt(e.Location) != null ? Cursors.Hand : Cursors.IBeam;
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left || SelectionLength > 0) return;
            var link = LinkAt(e.Location);
            if (link != null) OpenLink(link);
        }

        static void Open(Link link)
        {
            switch (link.Kind)
            {
                case LinkOpens.Folder: Process.Start("explorer.exe", "\"" + link.Target + "\""); break;
                case LinkOpens.File: Process.Start("explorer.exe", "/select,\"" + link.Target + "\""); break;
                // Only http and https URLs are links: the default browser opens it.
                case LinkOpens.Url: Process.Start(new ProcessStartInfo(link.Target) { UseShellExecute = true }); break;
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _linkFont.Dispose();
                _highlightFont.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
