using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;

namespace XrmRun.Core
{
    /// <summary>
    /// The run history of a script (spec 10.3): its run folders under <c>&lt;run root&gt;/&lt;ScriptName&gt;/</c>, newest first, the
    /// first <see cref="PageSize"/> (or more after "Show more") read from their run.json.
    /// </summary>
    public sealed class RunHistory
    {
        /// <param name="otherEnvironments">How many runs of another alias were left out (spec 10.3: "All environments" shows them).</param>
        public RunHistory(IReadOnlyList<RunHistoryEntry> entries, int total, string note = null, int otherEnvironments = 0)
        {
            Entries = entries;
            Total = total;
            OtherEnvironments = otherEnvironments;
            Note = note ?? (total == 0 ? (otherEnvironments > 0 ? NoRunsHere : NoRuns) : null);
        }

        /// <summary>The runs read, newest first.</summary>
        public IReadOnlyList<RunHistoryEntry> Entries { get; }
        /// <summary>How many runs the history lists in all (those of the alias asked for, or every run folder).</summary>
        public int Total { get; }
        /// <summary>How many runs of another alias the history left out; 0 when it lists every alias.</summary>
        public int OtherEnvironments { get; }
        /// <summary>Older runs are left out: "Show more" reads them.</summary>
        public bool HasMore => Total > Entries.Count;
        /// <summary>Why the list is empty (no run yet, no repo folder, a run root that can't be used); null when it isn't.</summary>
        public string Note { get; }

        /// <summary>How many runs the history reads at first, and how many more each "Show more" adds.</summary>
        public const int PageSize = 50;

        public const string NoRuns = "No runs yet.";
        public const string NoRunsHere = "No runs on this connection yet. Tick All environments to see the others.";

        /// <summary>
        /// Spec 10.3: true when this run is listed for a tab on <paramref name="alias"/>: its run.json names that alias (ignoring case
        /// and spaces, as TargetEnv does), or names none (a run still going, or a run.json that can't be read). Null lists every run.
        /// </summary>
        public static bool Lists(RunHistoryEntry entry, string alias) =>
            alias == null || string.IsNullOrWhiteSpace(entry.Alias) || string.Equals(entry.Alias.Trim(), alias.Trim(), StringComparison.OrdinalIgnoreCase);

        /// <summary>An empty history that says why.</summary>
        public static RunHistory Empty(string note) => new RunHistory(new RunHistoryEntry[0], 0, note);

        static readonly Regex RunIdPattern = new Regex(@"^\d{8}-\d{6}-[0-9a-f]{4}(-[^\\/]+)?$", RegexOptions.CultureInvariant);

        /// <summary>
        /// True for a run folder's name: a run id, <c>yyyyMMdd-HHmmss-xxxx</c>, then <c>-&lt;scenario&gt;</c> for a run of a scenario
        /// (spec 4.6, 9).
        /// </summary>
        public static bool IsRunId(string name) => name != null && RunIdPattern.IsMatch(name);

        /// <summary>
        /// The order of the history: the start time a run id names, newest first; runs started in the same second by their folder's
        /// creation time, newest first (the four hex digits after the time are random).
        /// </summary>
        public static int Newest((string RunId, DateTime CreatedUtc) a, (string RunId, DateTime CreatedUtc) b)
        {
            var byTime = string.CompareOrdinal(b.RunId.Substring(0, 15), a.RunId.Substring(0, 15));
            if (byTime != 0) return byTime;
            var byCreation = b.CreatedUtc.CompareTo(a.CreatedUtc);
            return byCreation != 0 ? byCreation : string.CompareOrdinal(b.RunId, a.RunId);
        }

        /// <summary>A run's duration as the history shows it: <c>420 ms</c>, <c>8.3 s</c>, <c>2 min 5 s</c>.</summary>
        public static string Duration(long ms)
        {
            if (ms < 1000) return ms + " ms";
            // 59 960 ms reads as 1 min 0 s, not 60.0 s.
            if (ms < 59950) return (ms / 1000.0).ToString("0.0", CultureInfo.InvariantCulture) + " s";
            var seconds = (ms + 500) / 1000;
            return seconds / 60 + " min " + seconds % 60 + " s";
        }
    }

    /// <summary>One run of the run history: what its run.json says, or why it can't say it.</summary>
    public sealed class RunHistoryEntry
    {
        RunHistoryEntry(string runId, string folder, string status, string alias, string mode, bool? dryRun, long? durationMs, string problem)
        {
            RunId = runId;
            Folder = folder;
            Status = status;
            Alias = alias;
            Mode = mode;
            DryRun = dryRun;
            DurationMs = durationMs;
            Problem = problem;
        }

        /// <summary>A run whose run.json was read.</summary>
        /// <param name="scenario">run.json's scenario (spec 4.6); null for the file's own values.</param>
        /// <param name="checks">run.json's checks (spec 5): how many held, of how many; null when it lists none.</param>
        /// <param name="tag">run.json's tag (the tag the run enforced: Dev, UAT, Prod, Other); null when it has none.</param>
        public static RunHistoryEntry Read(string runId, string folder, string status, string alias, string mode, bool? dryRun, long? durationMs,
            string scenario = null, (int Passed, int Total)? checks = null, string tag = null) =>
            new RunHistoryEntry(runId, folder, status, alias, mode, dryRun, durationMs, null) { Scenario = scenario, ChecksPassed = checks?.Passed, ChecksTotal = checks?.Total, Tag = tag };

        /// <summary>A run folder without run.json: the run is still going, or it stopped before writing one.</summary>
        public static RunHistoryEntry Unfinished(string runId, string folder) =>
            new RunHistoryEntry(runId, folder, UnfinishedStatus, null, null, null, null, "No run.json yet: the run is still going, or it stopped before the end.");

        /// <summary>A run whose run.json can't be read; <paramref name="problem"/> says why.</summary>
        public static RunHistoryEntry Unreadable(string runId, string folder, string problem) =>
            new RunHistoryEntry(runId, folder, UnreadableStatus, null, null, null, null, problem);

        public const string UnfinishedStatus = "Unfinished", UnreadableStatus = "Unreadable";

        /// <summary>The run folder's name.</summary>
        public string RunId { get; }

        /// <summary>The run id alone, <c>yyyyMMdd-HHmmss-xxxx</c>, without the <c>-&lt;scenario&gt;</c> a run folder of a scenario ends with.</summary>
        public string RunIdOnly => RunId.Length > RunIdLength && RunId[RunIdLength] == '-' ? RunId.Substring(0, RunIdLength) : RunId;

        const int RunIdLength = 20;
        /// <summary>The run folder's full path.</summary>
        public string Folder { get; }
        /// <summary>run.json's status (Success, Failed...), else <see cref="UnfinishedStatus"/> or <see cref="UnreadableStatus"/>.</summary>
        public string Status { get; }
        public string Alias { get; }
        /// <summary>The tag the run enforced (run.json <c>tag</c>); null when run.json can't say.</summary>
        public string Tag { get; private set; }
        /// <summary>Manual or Bridge.</summary>
        public string Mode { get; }
        public bool? DryRun { get; }
        public long? DurationMs { get; }
        /// <summary>Why run.json can't be read, or why there is none; null when it was read.</summary>
        public string Problem { get; }
        /// <summary>The scenario the run took (spec 4.6); null for the file's own values, or when run.json can't say.</summary>
        public string Scenario { get; private set; }
        /// <summary>How many of the run's checks held; null when it made none.</summary>
        public int? ChecksPassed { get; private set; }
        public int? ChecksTotal { get; private set; }

        /// <summary>What the history's Scenario column shows (spec 10.3): the scenario, else <see cref="ScenarioSeries.FileValues"/>.</summary>
        public string ScenarioText => Scenario ?? ScenarioSeries.FileValues;

        /// <summary>What the history's Checks column shows: <c>2/3</c>; empty when the run made no check.</summary>
        public string ChecksText => ChecksTotal is int total && total > 0 ? ChecksPassed + "/" + total : string.Empty;

        /// <summary>True when one of the run's checks failed: the Checks column is in the error colour.</summary>
        public bool AnyCheckFailed => ChecksTotal is int total && ChecksPassed < total;

        /// <summary>The line under the status: <c>dev · Bridge · DryRun · 8.3 s</c>, or the problem.</summary>
        public string Details => DetailsWith(false);

        /// <summary>
        /// The line under the status while the history lists all environments (spec 10.3): the alias and the tag, then the rest,
        /// <c>prod · Prod · Bridge · DryRun · 8.3 s</c>; or the problem.
        /// </summary>
        public string DetailsWithTag => DetailsWith(true);

        string DetailsWith(bool tag)
        {
            if (Problem != null) return Problem;
            var parts = new List<string>();
            if (!string.IsNullOrEmpty(Alias)) parts.Add(Alias);
            if (tag && !string.IsNullOrEmpty(Tag)) parts.Add(Tag);
            if (!string.IsNullOrEmpty(Mode)) parts.Add(Mode);
            if (DryRun is bool dryRun) parts.Add(dryRun ? "DryRun" : "DryRun off");
            if (DurationMs is long ms) parts.Add(RunHistory.Duration(ms));
            return string.Join(" · ", parts);
        }

        /// <summary>
        /// Spec 10.3: true when the run was on another environment than a tab on <paramref name="alias"/>: its run.json names another
        /// alias. False when it names none.
        /// </summary>
        public bool OnOtherAlias(string alias) => !string.IsNullOrWhiteSpace(Alias) && !RunHistory.Lists(this, alias ?? string.Empty);

        /// <summary>
        /// Spec 10.3: true when the run's tag is not <paramref name="tag"/> (the tab's): the history marks it, in that tag's colour.
        /// False when run.json names no tag.
        /// </summary>
        public bool HasOtherTag(string tag) => !string.IsNullOrEmpty(Tag) && !string.Equals(Tag, tag, StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// The grey band above this run's log when it is shown as a past run (spec 10.3): <c>Past run &lt;id&gt; · &lt;status&gt; · &lt;details&gt;</c>,
        /// a line saying so when the run was on another alias than <paramref name="tabAlias"/>, the run folder, and a line saying the
        /// log was cut when only the last <paramref name="shownLines"/> of <paramref name="totalLines"/> are shown.
        /// </summary>
        /// <param name="tabAlias">The alias of the tab that shows the log; null to leave the line out.</param>
        public IReadOnlyList<string> PastLogHeader(int shownLines, int totalLines, string tabAlias = null)
        {
            var header = new List<string> { "Past run " + RunId + " · " + Status + (Details.Length == 0 ? "" : " · " + Details) };
            if (tabAlias != null && OnOtherAlias(tabAlias))
                header.Add("Another environment: this run was on " + Alias.Trim() + (string.IsNullOrEmpty(Tag) ? "" : " (" + Tag + ")") + ", not on this tab's "
                    + (string.IsNullOrWhiteSpace(tabAlias) ? "connection" : tabAlias.Trim()) + ".");
            header.Add("Run folder: " + Folder);
            if (totalLines > shownLines) header.Add("Showing the last " + shownLines + " of " + totalLines + " lines. The whole log is in log.txt.");
            return header;
        }
    }
}
