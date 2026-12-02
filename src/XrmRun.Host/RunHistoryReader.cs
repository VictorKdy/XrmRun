using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using XrmRun.Core;

namespace XrmRun.Host
{
    /// <summary>Reads a script's run folders for the run history (spec 10.3) and a past run's log.txt. Reads the disk only.</summary>
    static class RunHistoryReader
    {
        public static RunHistory Read(string repoRoot, string scriptName, LayerAPolicy policy, int limit)
        {
            if (string.IsNullOrEmpty(repoRoot) || !Directory.Exists(repoRoot)) return RunHistory.Empty("No repo folder yet, so no runs to list.");
            string runRoot;
            try { runRoot = RepoPaths.RunRoot(repoRoot, policy?.Enforced(out _).RunRoot); }
            catch (ArgumentException unusable) { return RunHistory.Empty(unusable.Message); }
            var folder = Path.Combine(runRoot, scriptName);
            List<(string RunId, DateTime CreatedUtc)> runs;
            try
            {
                runs = new DirectoryInfo(folder).EnumerateDirectories().Where(d => RunHistory.IsRunId(d.Name)).Select(d => (d.Name, d.CreationTimeUtc)).ToList();
            }
            catch (DirectoryNotFoundException) { return RunHistory.Empty(RunHistory.NoRuns); }
            catch (Exception unreadable) when (unreadable is IOException || unreadable is UnauthorizedAccessException || unreadable is System.Security.SecurityException)
            {
                return RunHistory.Empty("XrmRun can't read " + folder + ": " + unreadable.Message);
            }
            runs.Sort(RunHistory.Newest);
            var entries = runs.Take(Math.Max(0, limit)).Select(r => ReadEntry(r.RunId, Path.Combine(folder, r.RunId))).ToList();
            return new RunHistory(entries, runs.Count);
        }

        // What the history shows of one run: its run.json's status, alias, mode, DryRun and duration. A run.json that is missing, not
        // JSON, or without a status is listed as such.
        static RunHistoryEntry ReadEntry(string runId, string folder)
        {
            var path = Path.Combine(folder, "run.json");
            try
            {
                if (!File.Exists(path)) return RunHistoryEntry.Unfinished(runId, folder);
                if (!(JToken.Parse(ReadShared(path)) is JObject json)) return RunHistoryEntry.Unreadable(runId, folder, "run.json is not a JSON object.");
                var status = Text(json, "status");
                if (string.IsNullOrEmpty(status)) return RunHistoryEntry.Unreadable(runId, folder, "run.json has no status.");
                return RunHistoryEntry.Read(runId, folder, status, Text(json, "env"), Text(json, "mode"), Value<bool>(json, "dryRun"), Value<long>(json, "durationMs"));
            }
            catch (Exception unreadable) when (unreadable is JsonException || unreadable is IOException || unreadable is UnauthorizedAccessException || unreadable is System.Security.SecurityException)
            {
                return RunHistoryEntry.Unreadable(runId, folder, "run.json can't be read: " + unreadable.Message);
            }
        }

        static string Text(JObject json, string name) => json[name]?.Type == JTokenType.String ? (string)json[name] : null;

        static T? Value<T>(JObject json, string name) where T : struct
        {
            try { return json[name]?.ToObject<T?>(); }
            catch (Exception wrongType) when (wrongType is ArgumentException || wrongType is FormatException || wrongType is InvalidCastException || wrongType is JsonException || wrongType is OverflowException)
            {
                return null;
            }
        }

        static string ReadShared(string path)
        {
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var reader = new StreamReader(stream, Encoding.UTF8)) return reader.ReadToEnd();
        }

        /// <summary>The last <paramref name="maxLines"/> lines of a run's log.txt; <paramref name="total"/> is how many it has.</summary>
        /// <exception cref="IOException">log.txt can't be read (also <see cref="UnauthorizedAccessException"/>).</exception>
        public static IReadOnlyList<string> ReadLog(string runFolder, int maxLines, out int total)
        {
            var lines = new Queue<string>();
            total = 0;
            // A run may still be writing it.
            using (var stream = new FileStream(Path.Combine(runFolder, "log.txt"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var reader = new StreamReader(stream, Encoding.UTF8))
            {
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    total++;
                    lines.Enqueue(line);
                    if (lines.Count > maxLines) lines.Dequeue();
                }
            }
            return lines.ToList();
        }
    }
}
