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
        public RunHistory(IReadOnlyList<RunHistoryEntry> entries, int total, string note = null)
        {
            Entries = entries;
            Total = total;
            Note = note ?? (total == 0 ? NoRuns : null);
        }

        /// <summary>The runs read, newest first.</summary>
        public IReadOnlyList<RunHistoryEntry> Entries { get; }
        /// <summary>How many run folders the script has in all.</summary>
        public int Total { get; }
        /// <summary>Older runs are left out: "Show more" reads them.</summary>
        public bool HasMore => Total > Entries.Count;
        /// <summary>Why the list is empty (no run yet, no repo folder, a run root that can't be used); null when it isn't.</summary>
        public string Note { get; }

        /// <summary>How many runs the history reads at first, and how many more each "Show more" adds.</summary>
        public const int PageSize = 50;

        public const string NoRuns = "No runs yet.";

        /// <summary>An empty history that says why.</summary>
        public static RunHistory Empty(string note) => new RunHistory(new RunHistoryEntry[0], 0, note);

        static readonly Regex RunIdPattern = new Regex(@"^\d{8}-\d{6}-[0-9a-f]{4}$", RegexOptions.CultureInvariant);

        /// <summary>True for a run folder's name: a run id, <c>yyyyMMdd-HHmmss-xxxx</c> (spec 9).</summary>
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
        public static RunHistoryEntry Read(string runId, string folder, string status, string alias, string mode, bool? dryRun, long? durationMs) =>
            new RunHistoryEntry(runId, folder, status, alias, mode, dryRun, durationMs, null);

        /// <summary>A run folder without run.json: the run is still going, or it stopped before writing one.</summary>
        public static RunHistoryEntry Unfinished(string runId, string folder) =>
            new RunHistoryEntry(runId, folder, UnfinishedStatus, null, null, null, null, "No run.json yet: the run is still going, or it stopped before the end.");

        /// <summary>A run whose run.json can't be read; <paramref name="problem"/> says why.</summary>
        public static RunHistoryEntry Unreadable(string runId, string folder, string problem) =>
            new RunHistoryEntry(runId, folder, UnreadableStatus, null, null, null, null, problem);

        public const string UnfinishedStatus = "Unfinished", UnreadableStatus = "Unreadable";

        /// <summary>The run folder's name.</summary>
        public string RunId { get; }
        /// <summary>The run folder's full path.</summary>
        public string Folder { get; }
        /// <summary>run.json's status (Success, Failed...), else <see cref="UnfinishedStatus"/> or <see cref="UnreadableStatus"/>.</summary>
        public string Status { get; }
        public string Alias { get; }
        /// <summary>Manual or Bridge.</summary>
        public string Mode { get; }
        public bool? DryRun { get; }
        public long? DurationMs { get; }
        /// <summary>Why run.json can't be read, or why there is none; null when it was read.</summary>
        public string Problem { get; }

        /// <summary>The line under the status: <c>dev · Bridge · DryRun · 8.3 s</c>, or the problem.</summary>
        public string Details
        {
            get
            {
                if (Problem != null) return Problem;
                var parts = new List<string>();
                if (!string.IsNullOrEmpty(Alias)) parts.Add(Alias);
                if (!string.IsNullOrEmpty(Mode)) parts.Add(Mode);
                if (DryRun is bool dryRun) parts.Add(dryRun ? "DryRun" : "DryRun off");
                if (DurationMs is long ms) parts.Add(RunHistory.Duration(ms));
                return string.Join(" · ", parts);
            }
        }
    }
}
