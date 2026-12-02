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
        // Spec 10.3: the history of one alias needs every run.json (to know which runs are its own, and whether other aliases ran
        // the script). A finished run's run.json never changes, so what was read is kept per file, while its size and write time stay
        // the same: a refresh after a run reads one new file, not hundreds. Shared by all tabs and windows of the process.
        static readonly Dictionary<string, (long Length, DateTime WrittenUtc, RunHistoryEntry Entry)> Cache =
            new Dictionary<string, (long, DateTime, RunHistoryEntry)>(StringComparer.OrdinalIgnoreCase);
        const int CacheLimit = 20000;

        /// <param name="alias">
        /// The tab's alias: only its runs are listed (and those whose alias isn't known yet), unless <paramref name="allEnvironments"/>;
        /// either way the others are counted. Null lists all and counts nothing (no run.json read past <paramref name="limit"/>).
        /// </param>
        public static RunHistory Read(string repoRoot, string scriptName, LayerAPolicy policy, int limit, string alias = null, bool allEnvironments = false)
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
            if (alias == null)
            {
                var all = runs.Take(Math.Max(0, limit)).Select(r => CachedEntry(r.RunId, Path.Combine(folder, r.RunId))).ToList();
                return new RunHistory(all, runs.Count);
            }
            var listed = new List<RunHistoryEntry>();
            int matching = 0, others = 0;
            foreach (var run in runs)
            {
                var entry = CachedEntry(run.RunId, Path.Combine(folder, run.RunId));
                var own = RunHistory.Lists(entry, alias);
                if (!own) others++;
                if (!own && !allEnvironments) continue;
                if (matching++ < limit) listed.Add(entry);
            }
            return new RunHistory(listed, matching, otherEnvironments: others);
        }

        static RunHistoryEntry CachedEntry(string runId, string folder)
        {
            var path = Path.Combine(folder, "run.json");
            FileInfo file;
            try
            {
                file = new FileInfo(path);
                if (!file.Exists) return ReadEntry(runId, folder);
            }
            catch (Exception unreadable) when (unreadable is IOException || unreadable is UnauthorizedAccessException || unreadable is System.Security.SecurityException)
            {
                return ReadEntry(runId, folder);
            }
            lock (Cache)
                if (Cache.TryGetValue(path, out var kept) && kept.Length == file.Length && kept.WrittenUtc == file.LastWriteTimeUtc) return kept.Entry;
            var entry = ReadEntry(runId, folder);
            lock (Cache)
            {
                if (Cache.Count >= CacheLimit) Cache.Clear();
                Cache[path] = (file.Length, file.LastWriteTimeUtc, entry);
            }
            return entry;
        }

        // What the history shows of one run: its run.json's status, alias, tag, mode, DryRun and duration. A run.json that is missing, not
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
                return RunHistoryEntry.Read(runId, folder, status, Text(json, "env"), Text(json, "mode"), Value<bool>(json, "dryRun"), Value<long>(json, "durationMs"),
                    Text(json, "scenario"), Checks(json), Text(json, "tag"));
            }
            catch (Exception unreadable) when (unreadable is JsonException || unreadable is IOException || unreadable is UnauthorizedAccessException || unreadable is System.Security.SecurityException)
            {
                return RunHistoryEntry.Unreadable(runId, folder, "run.json can't be read: " + unreadable.Message);
            }
        }

        static string Text(JObject json, string name) => json[name]?.Type == JTokenType.String ? (string)json[name] : null;

        // Spec 5, 8.4: run.json's checks, each with its ok; null when it lists none (or not as an array).
        static (int Passed, int Total)? Checks(JObject json)
        {
            if (!(json["checks"] is JArray checks) || checks.Count == 0) return null;
            return (checks.Count(c => c is JObject check && check["ok"]?.Type == JTokenType.Boolean && (bool)check["ok"]), checks.Count);
        }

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
