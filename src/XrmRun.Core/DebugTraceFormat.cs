using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace XrmRun.Core
{
    /// <summary>
    /// The text of the debug traces (spec 10.10): one file per session, a header, then one line per slow event,
    /// <c>14:03:21.507 · handler · toolbar Run · 42 ms</c>. The kinds are <see cref="Handler"/> (an XrmRun UI handler of at least
    /// <see cref="SlowHandlerMs"/>), <see cref="Stall"/> (the UI thread didn't answer for <see cref="StallMs"/> or more, in a named
    /// XrmRun handler or outside XrmRun) and <see cref="FirstUse"/> (a heavy part's load time). Lines name only XrmRun's own
    /// actions and numbers: never script text, const values, Dataverse data, connection names, URLs or user names.
    /// </summary>
    public static class DebugTraceFormat
    {
        public const int SlowHandlerMs = 30, StallMs = 100;

        /// <summary>How many trace files are kept: the newest ones, this session's included.</summary>
        public const int KeepFiles = 10;

        public const string Handler = "handler", Stall = "stall", FirstUse = "first use";

        /// <summary>What a stall line names when no XrmRun handler ran during it.</summary>
        public const string OutsideXrmRun = "outside XrmRun";

        const string Sep = " · ";
        const string FilePrefix = "trace-", FileExtension = ".txt";

        /// <summary>One event line: its time of day, kind, what it was, and how long it took.</summary>
        public static string Line(DateTime time, string kind, string name, long ms) =>
            time.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture) + Sep + kind + Sep + name + Sep + ms.ToString(CultureInfo.InvariantCulture) + " ms";

        /// <summary>A stall's name: in the XrmRun handler that ran during it, else <see cref="OutsideXrmRun"/>.</summary>
        public static string StallName(string handler) => handler == null ? OutsideXrmRun : "in " + handler;

        /// <summary>
        /// The header of a trace: what the reader needs to compare two machines. A value that can't be read is given as unknown.
        /// </summary>
        public static IReadOnlyList<string> Header(TraceHeader header) => new[]
        {
            "XrmRun debug traces · started " + header.Started.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
            "XrmRun " + Known(header.XrmRunVersion) + " · " + Known(header.Build) + " build",
            "XrmToolBox " + Known(header.XrmToolBoxVersion),
            "Windows " + Known(header.Windows),
            "Screen scaling " + (header.ScalingPercent > 0 ? header.ScalingPercent.ToString(CultureInfo.InvariantCulture) + " %" : "unknown")
                + " · DPI awareness " + Known(header.DpiAwareness),
            "Windows animations " + Known(header.Animations),
            "Script tabs open " + header.OpenTabs.ToString(CultureInfo.InvariantCulture),
            "Lines: time · kind · what · ms. Handlers of " + SlowHandlerMs + " ms or more, UI thread stalls of " + StallMs + " ms or more, first use of heavy parts.",
        };

        static string Known(string value) => string.IsNullOrWhiteSpace(value) ? "unknown" : value.Trim();

        /// <summary>The line a copied trace ends with: the script tabs open when it was copied.</summary>
        public static string TabsNow(int openTabs) => "Script tabs open now " + openTabs.ToString(CultureInfo.InvariantCulture);

        /// <summary>
        /// The text with the user's folder written <c>%USERPROFILE%</c> (ignoring case), so a pasted trace names no user. A user folder
        /// that is empty or shorter than 3 characters changes nothing.
        /// </summary>
        public static string WithoutUserFolder(string text, string userFolder)
        {
            if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(userFolder) || userFolder.TrimEnd('\\').Length < 3) return text;
            var folder = userFolder.TrimEnd('\\');
            var result = new System.Text.StringBuilder(text.Length);
            var at = 0;
            while (true)
            {
                var found = text.IndexOf(folder, at, StringComparison.OrdinalIgnoreCase);
                if (found < 0) break;
                result.Append(text, at, found - at).Append("%USERPROFILE%");
                at = found + folder.Length;
            }
            return result.Append(text, at, text.Length - at).ToString();
        }

        /// <summary>The file name of a session's trace, which sorts by start time: <c>trace-20261202-140321-4120.txt</c>.</summary>
        public static string FileName(DateTime started, int processId) =>
            FilePrefix + started.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + "-" + processId.ToString(CultureInfo.InvariantCulture) + FileExtension;

        /// <summary>The file names a trace folder holds that are traces (others are left alone).</summary>
        public static bool IsTraceFile(string fileName) =>
            fileName != null && fileName.StartsWith(FilePrefix, StringComparison.OrdinalIgnoreCase) && fileName.EndsWith(FileExtension, StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// The trace files to delete before a new one starts, so that with it <see cref="KeepFiles"/> are left: the oldest by name.
        /// Files that aren't traces are never listed.
        /// </summary>
        public static IReadOnlyList<string> ToDelete(IEnumerable<string> fileNames) =>
            fileNames.Where(IsTraceFile).OrderByDescending(n => n, StringComparer.OrdinalIgnoreCase).Skip(KeepFiles - 1).ToList();
    }

    /// <summary>What a trace's header says about the machine and the session (<see cref="DebugTraceFormat.Header"/>).</summary>
    public sealed class TraceHeader
    {
        public DateTime Started { get; set; }
        public string XrmRunVersion { get; set; }
        /// <summary>Debug or Release.</summary>
        public string Build { get; set; }
        public string XrmToolBoxVersion { get; set; }
        public string Windows { get; set; }
        /// <summary>The primary screen's scaling in percent (150 for 150 %); 0 when it can't be read.</summary>
        public int ScalingPercent { get; set; }
        /// <summary>The process's DPI awareness as Windows reports it: Unaware, System aware, Per-monitor aware.</summary>
        public string DpiAwareness { get; set; }
        /// <summary>The Windows animations that run on the UI thread: a dropdown list slides open in 150-200 ms when they are on.</summary>
        public string Animations { get; set; }
        public int OpenTabs { get; set; }
    }
}
