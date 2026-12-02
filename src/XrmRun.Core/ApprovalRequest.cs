using System;
using System.Globalization;
using System.IO;

namespace XrmRun.Core
{
    /// <summary>
    /// What the approval dialog shows (spec 7.3, 8.3): a bridge run is about to send its first real request in an Approval category,
    /// and waits for the user's answer, which covers that category for the rest of the run.
    /// </summary>
    public sealed class ApprovalRequest
    {
        /// <summary>How long a bridge run waits for the answer before it is cancelled (spec 8.3).</summary>
        public static readonly TimeSpan DefaultTimeout = TimeSpan.FromMinutes(10);

        /// <summary>The reason a run whose approval got no answer in time ends Cancelled with (spec 8.3, 8.4).</summary>
        public const string TimedOutReason = "Approval timed out";

        /// <param name="connectionName">The connection's name; null when it has none (the alias stands in).</param>
        /// <param name="scriptPath">The script file; null when unknown (the script name stands in).</param>
        /// <param name="request">The request as the log names it, like <c>Update account &lt;id&gt;</c>.</param>
        /// <param name="dryRun">The script's DryRun.</param>
        /// <param name="timeout">How long the run waits for the answer.</param>
        public ApprovalRequest(string connectionName, string alias, string scriptName, string scriptPath, string request, Category category, bool dryRun, TimeSpan timeout)
        {
            alias = alias?.Trim() ?? string.Empty;
            Connection = string.IsNullOrEmpty(connectionName) ? alias : connectionName + (alias.Length == 0 ? "" : " (" + alias + ")");
            ScriptPath = scriptPath;
            ScriptFile = string.IsNullOrEmpty(scriptPath) ? scriptName : Path.GetFileName(scriptPath);
            Request = request;
            Category = category;
            DryRun = dryRun;
            Timeout = timeout;
        }

        /// <summary>The connection's name and alias: <c>Contoso Stage (stage)</c>.</summary>
        public string Connection { get; }

        /// <summary>The script's file name, else its ScriptName.</summary>
        public string ScriptFile { get; }

        /// <summary>The script file's full path, for the dialog's link that opens it; null when unknown.</summary>
        public string ScriptPath { get; }

        public string Request { get; }
        public Category Category { get; }
        public bool DryRun { get; }
        public TimeSpan Timeout { get; }

        /// <summary>The category as the Policy tab names it.</summary>
        public string CategoryLabel => PolicyLabels.Of(Category);

        /// <summary>The DryRun value; only a read is asked in DryRun, since a simulated write never leaves.</summary>
        public string DryRunText => DryRun ? "true (reads are still sent)" : "false";

        /// <summary>What each answer does, and what no answer does.</summary>
        public string Note =>
            "Approve lets every " + CategoryLabel + " request of this run go out. Refuse blocks the run. With no answer within " + Words(Timeout) + ", the run is cancelled.";

        /// <summary>A wait in words: <c>10 minutes</c>, <c>1 second</c>, <c>2.5 seconds</c>.</summary>
        public static string Words(TimeSpan wait)
        {
            if (wait.TotalMinutes >= 1 && wait.Ticks % TimeSpan.TicksPerMinute == 0) return Plural(wait.TotalMinutes, "minute");
            return Plural(Math.Round(wait.TotalSeconds, 1), "second");
        }

        static string Plural(double count, string unit) => count.ToString("0.#", CultureInfo.InvariantCulture) + " " + unit + (count == 1 ? "" : "s");
    }
}
