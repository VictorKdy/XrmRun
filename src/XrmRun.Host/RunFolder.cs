using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.Xrm.Sdk;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using XrmRun.Core;

namespace XrmRun.Host
{
    /// <summary>
    /// Writes one run's folder (spec 9): <c>&lt;run root&gt;/&lt;ScriptName&gt;/&lt;runId&gt;/</c> with script.cs, params.json,
    /// log.txt (written line by line as the run goes), writes.json and tracked.json (entry by entry), and run.json, plus
    /// <c>&lt;ScriptName&gt;/latest.json</c>. The run root is <see cref="RepoPaths.RunRoot"/>.
    /// </summary>
    sealed class RunFolder : IDisposable
    {
        static readonly Encoding Utf8 = new UTF8Encoding(false);
        static readonly Random Random = new Random();

        readonly string _repoRoot;
        readonly string _runRoot;
        readonly string _scriptPath;
        readonly string _scriptFolder;
        readonly StreamWriter _log;
        readonly LiveJsonArray _writes;
        readonly LiveJsonArray _tracked;

        RunFolder(string repoRoot, string runRoot, string scriptPath, string scriptName, string runId, string path, DateTime startedUtc)
        {
            _repoRoot = repoRoot;
            _runRoot = runRoot;
            _scriptPath = scriptPath;
            ScriptName = scriptName;
            RunId = runId;
            FullPath = path;
            StartedUtc = startedUtc;
            _scriptFolder = Path.GetDirectoryName(path);
            // Others may read log.txt, writes.json and tracked.json while the run writes them (the user, the agent).
            _log = new StreamWriter(new FileStream(Path.Combine(path, "log.txt"), FileMode.CreateNew, FileAccess.Write, FileShare.ReadWrite), Utf8) { AutoFlush = true };
            try
            {
                _writes = new LiveJsonArray(Path.Combine(path, "writes.json"));
                _tracked = new LiveJsonArray(Path.Combine(path, "tracked.json"));
            }
            catch
            {
                _writes?.Dispose();
                _log.Dispose();
                throw;
            }
        }

        public string ScriptName { get; }
        public string RunId { get; }
        /// <summary>The full path of the run folder.</summary>
        public string FullPath { get; }
        public DateTime StartedUtc { get; }

        /// <summary>Creates the run folder and writes the source that runs and the resolved parameters.</summary>
        /// <param name="runRoot">The run root, a full path (<see cref="RepoPaths.RunRoot"/>).</param>
        /// <param name="scriptName">Already safe as a folder name.</param>
        public static RunFolder Create(string repoRoot, string runRoot, string scriptPath, string scriptName, string source, object parameters)
        {
            var scriptFolder = ScriptFolder(runRoot, scriptName);
            Directory.CreateDirectory(scriptFolder);
            while (true)
            {
                var startedUtc = DateTime.UtcNow;
                var runId = startedUtc.ToString("yyyyMMdd-HHmmss") + "-" + RandomHex();
                var path = Path.Combine(scriptFolder, runId);
                if (Directory.Exists(path)) continue;
                Directory.CreateDirectory(path);
                File.WriteAllText(Path.Combine(path, "script.cs"), source, Utf8);
                File.WriteAllText(Path.Combine(path, "params.json"), JsonConvert.SerializeObject(parameters, Formatting.Indented), Utf8);
                return new RunFolder(repoRoot, runRoot, scriptPath, scriptName, runId, path, startedUtc);
            }
        }

        /// <summary><c>&lt;run root&gt;/&lt;ScriptName&gt;</c>: the script's run folders, latest.json and state.json.</summary>
        static string ScriptFolder(string runRoot, string scriptName) => Path.Combine(runRoot, scriptName);

        /// <summary>The script's state.json (spec 6.3, 9), shared by all its runs.</summary>
        /// <param name="runRoot">The run root, a full path (<see cref="RepoPaths.RunRoot"/>).</param>
        public static string StatePath(string runRoot, string scriptName) => Path.Combine(ScriptFolder(runRoot, scriptName), "state.json");

        public string StateFilePath => StatePath(_runRoot, ScriptName);

        public void AppendLog(string line) => _log.WriteLine(line);

        /// <summary>
        /// Adds one write to writes.json as soon as it completes (spec 9), so a crash leaves an accurate list. The file stays a valid
        /// JSON array after each write. Not thread-safe: the service wrapper calls it under its lock.
        /// </summary>
        public void AppendWrite(WriteRecord write) => _writes.Append(new
        {
            message = write.Message,
            category = write.Category.ToString(),
            target = write.TargetTable == null ? null : new { logicalName = write.TargetTable, id = write.TargetId },
            simulated = write.Simulated,
            runAs = write.RunAs,
            parameters = write.Parameters.ToDictionary(p => p.Key, p => p.Value)
        });

        /// <summary>
        /// Adds one entry to tracked.json as soon as Dataverse confirmed the write (spec 6.6, 9): a created record, or an updated
        /// record's old values. Not thread-safe: the change tracker calls it under its lock.
        /// </summary>
        public void AppendTracked(TrackedChange change)
        {
            var entry = new JObject
            {
                ["action"] = change.Action.ToString(),
                ["logicalName"] = change.Record.LogicalName,
                ["id"] = change.Record.Id.ToString()
            };
            if (change.Before != null) entry["before"] = new JObject(change.OldValues.Select(v => new JProperty(v.Key, SnapshotValue(v.Value))));
            _tracked.Append(entry);
        }

        // A column value as JSON a person or an agent can read: lookups and choices keep what restores them, any other SDK type
        // its text.
        static JToken SnapshotValue(object value)
        {
            switch (value)
            {
                case null: return JValue.CreateNull();
                case EntityReference reference: return new JObject { ["logicalName"] = reference.LogicalName, ["id"] = reference.Id.ToString() };
                case OptionSetValue option: return new JObject { ["option"] = option.Value };
                case OptionSetValueCollection options: return new JObject { ["options"] = new JArray(options.Select(o => o.Value)) };
                case Money money: return new JObject { ["money"] = money.Value };
                case string _: case bool _: case int _: case long _: case double _: case decimal _: case float _: case Guid _: case DateTime _:
                    return new JValue(value);
                default: return value.ToString();
            }
        }

        /// <summary>Writes run.json and its copy latest.json.</summary>
        /// <param name="connection">The connection's name, or null when there is none.</param>
        /// <param name="tag">The tag the run enforced (an unconfirmed guess counts as Other, or Prod when Prod is the guess).</param>
        /// <returns>The run.json written.</returns>
        public string WriteResult(RunResult result, string connection, EnvironmentTag tag, RunMode mode)
        {
            var json = JsonConvert.SerializeObject(new
            {
                v = 1,
                runId = RunId,
                script = ScriptName,
                file = _scriptPath == null ? null : RepoPath(_scriptPath),
                env = result.Alias,
                connection,
                tag = tag.ToString(),
                mode = mode.ToString(),
                status = result.Status.ToString(),
                reason = result.Reason,
                startedUtc = StartedUtc.ToString("yyyy-MM-ddTHH:mm:ssZ"),
                durationMs = result.ElapsedMs,
                dryRun = result.DryRun,
                steps = result.Steps.Select(s => new { n = s.Number, title = s.Title, status = s.Status.ToString() }),
                lastCheckpoint = result.LastCheckpoint,
                cleanup = result.Cleanup == null ? null : CleanupJson(result.Cleanup),
                writes = new { real = result.RealWrites, simulated = result.SimulatedWrites },
                externalSends = new
                {
                    count = result.ExternalSends.Count,
                    list = result.ExternalSends.Select(s => new
                    {
                        message = s.Message,
                        kind = s.ExternalSend.Name,
                        target = s.TargetTable == null ? null : new { logicalName = s.TargetTable, id = s.TargetId },
                        simulated = s.Simulated
                    })
                },
                blocked = result.Blocked == null ? null : new
                {
                    layer = result.Blocked.Layer.ToString(),
                    rule = result.Blocked.Rule,
                    category = result.Blocked.Category?.ToString(),
                    request = result.Blocked.Request
                },
                errors = result.Errors.Select(ErrorJson),
                compileErrors = result.CompileErrors.Select(e => new { code = e.Code, line = e.Line, column = e.Column, message = e.Message }),
                files = result.Files.Select(f => new { path = f.Path, separator = f.Separator?.ToString() }),
                runFolder = RepoPath(FullPath)
            }, Formatting.Indented);
            File.WriteAllText(Path.Combine(FullPath, "run.json"), json, Utf8);
            File.WriteAllText(Path.Combine(_scriptFolder, "latest.json"), json, Utf8);
            return json;
        }

        // {mode, status}; a cleanup that ran while the steps' script survived a Force stop also has "besideSurvivingScript": true.
        static Dictionary<string, object> CleanupJson(CleanupResult cleanup)
        {
            var json = new Dictionary<string, object> { { "mode", cleanup.Mode.ToString() }, { "status", cleanup.Status.ToString() } };
            if (cleanup.BesideSurvivingScript) json.Add("besideSurvivingScript", true);
            return json;
        }

        // {message, step, type, exception}; an error of the [Cleanup] method also has "cleanup": true (its step is null).
        static Dictionary<string, object> ErrorJson(RunError error)
        {
            var json = new Dictionary<string, object>
            {
                { "message", error.Message },
                { "step", error.Step },
                { "type", error.Type.ToString() },
                { "exception", error.Exception }
            };
            if (error.Cleanup) json.Add("cleanup", true);
            return json;
        }

        public void Dispose()
        {
            _log.Dispose();
            _writes.Dispose();
            _tracked.Dispose();
        }

        string RepoPath(string path) => RepoPaths.ForRunJson(_repoRoot, path);

        static string RandomHex()
        {
            lock (Random) return Random.Next(0x10000).ToString("x4");
        }
    }
}
