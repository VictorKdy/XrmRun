using System;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;

namespace XrmRun.Core
{
    /// <summary>
    /// One bridge request (spec 8.2, protocol v1): <c>{"v":1,"cmd":"validate"|"run","path":"&lt;full path&gt;","step":2|null,"all":true|false}</c>,
    /// one JSON object on one line. A run with neither a step nor <c>all</c> runs every step. A run may add
    /// <c>"scenario":"&lt;name&gt;"</c> or <c>"allScenarios":true</c> (spec 4.6), never both; a client that sends neither gets the file's values.
    /// </summary>
    public sealed class BridgeRequest
    {
        /// <summary>The protocol version this XrmRun speaks.</summary>
        public const int ProtocolVersion = 1;

        public BridgeRequest(BridgeCommand command, string path, int? step, bool all, string scenario = null, bool allScenarios = false)
        {
            Command = command;
            Path = path;
            Step = step;
            All = all;
            Scenario = scenario;
            AllScenarios = allScenarios;
        }

        public int Version => ProtocolVersion;
        public BridgeCommand Command { get; }
        /// <summary>The script's full path, as the client sent it.</summary>
        public string Path { get; }
        /// <summary>The one step to run; null for every step.</summary>
        public int? Step { get; }
        public bool All { get; }
        /// <summary>The scenario a run takes (spec 4.6); null for the file's own values.</summary>
        public string Scenario { get; }
        /// <summary>True for a run of every scenario in turn (spec 4.6).</summary>
        public bool AllScenarios { get; }

        /// <summary>The request as the client sends it, without the newline. The scenario fields are there only when set.</summary>
        public string ToLine() =>
            "{\"v\":" + ProtocolVersion + ",\"cmd\":" + JsonText.Quote(CommandName(Command)) + ",\"path\":" + JsonText.Quote(Path)
            + ",\"step\":" + (Step?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "null") + ",\"all\":" + (All ? "true" : "false")
            + (Scenario == null ? "" : ",\"scenario\":" + JsonText.Quote(Scenario)) + (AllScenarios ? ",\"allScenarios\":true" : "") + "}";

        static string CommandName(BridgeCommand command) => command == BridgeCommand.Run ? "run" : "validate";

        /// <summary>
        /// Reads one request line and checks it: protocol version 1, a known command, a full path inside the repo root, a step from 1
        /// and not with <c>all</c>. Fields XrmRun does not know are ignored.
        /// </summary>
        /// <param name="repoRoot">The repo folder of the tab the bridge serves; null or empty when none is set yet.</param>
        /// <param name="error">Why the line is refused, written for the client; null when it is taken.</param>
        public static bool TryParse(string line, string repoRoot, out BridgeRequest request, out string error)
        {
            request = null;
            error = Check(line, repoRoot, out var wire);
            if (error != null) return false;
            var run = wire.Cmd == "run";
            // A validate checks every scenario anyway: the scenario fields are a run's only.
            request = new BridgeRequest(run ? BridgeCommand.Run : BridgeCommand.Validate, wire.Path, wire.Step, wire.All ?? false, run ? wire.Scenario : null, run && wire.AllScenarios == true);
            return true;
        }

        static string Check(string line, string repoRoot, out Wire wire)
        {
            wire = null;
            if (string.IsNullOrWhiteSpace(line))
                return "The request is empty. Send one JSON object on one line: {\"v\":1,\"cmd\":\"validate\",\"path\":\"<full path>\"}.";
            try { wire = Read(line); }
            catch (Exception failed) when (failed is SerializationException || failed is System.Xml.XmlException) { return NotJson(failed.Message); }
            if (wire == null) return NotJson("no object");
            if (wire.V == null) return "The request has no protocol version. Send \"v\":" + ProtocolVersion + ".";
            if (wire.V != ProtocolVersion) return "Protocol version " + wire.V + " isn't supported. This XrmRun speaks v" + ProtocolVersion + ".";
            if (wire.Cmd == null) return "The request has no command. Use validate or run.";
            if (wire.Cmd != "run" && wire.Cmd != "validate") return "Unknown command \"" + wire.Cmd + "\". Use validate or run.";
            if (string.IsNullOrWhiteSpace(wire.Path)) return "The request has no path. Send the script's full path.";
            var pathError = CheckPath(wire.Path, repoRoot);
            if (pathError != null) return pathError;
            if (wire.Step < 1) return "Step " + wire.Step + " doesn't exist: steps are numbered from 1.";
            if (wire.Step != null && wire.All == true) return "The request asks for step " + wire.Step + " and for all steps. Send one of them.";
            if (wire.Cmd == "run" && wire.Scenario != null)
            {
                if (wire.Scenario.Trim().Length == 0) return "The request's scenario is empty. Send a scenario's name, or leave scenario out for the file's values.";
                if (wire.AllScenarios == true) return "The request asks for scenario \"" + wire.Scenario + "\" and for all scenarios. Send one of them.";
            }
            return null;
        }

        static string NotJson(string detail) => "The request isn't valid JSON for protocol v" + ProtocolVersion + " (" + detail.TrimEnd('.') + ").";

        static Wire Read(string line)
        {
            var trimmed = line.Trim();
            // The serializer reads a bare number or array into nothing rather than failing.
            if (!trimmed.StartsWith("{", StringComparison.Ordinal)) throw new SerializationException("not a JSON object");
            // The serializer closes an unclosed object at the end of the line, so the line is checked to hold one whole object first.
            if (ObjectEnd(trimmed) != trimmed.Length - 1) throw new SerializationException("not one whole JSON object");
            return JsonText.Read<Wire>(trimmed);
        }

        // The index of the brace that closes the object opened at 0, outside strings; -1 when it never closes.
        static int ObjectEnd(string text)
        {
            var depth = 0;
            var inString = false;
            for (var i = 0; i < text.Length; i++)
            {
                var c = text[i];
                if (inString)
                {
                    if (c == '\\') i++;
                    else if (c == '"') inString = false;
                }
                else if (c == '"') inString = true;
                else if (c == '{' || c == '[') depth++;
                else if ((c == '}' || c == ']') && --depth == 0) return i;
            }
            return -1;
        }

        // Spec 8.2, 9: a full path to a file inside the repo root (case and dots don't matter); the repo root itself is not a script.
        static string CheckPath(string path, string repoRoot)
        {
            if (string.IsNullOrWhiteSpace(repoRoot)) return "XrmRun has no repo folder yet. Pick it in XrmRun's Settings window, then retry.";
            string full, root;
            try
            {
                if (!System.IO.Path.IsPathRooted(path) || System.IO.Path.GetPathRoot(path).TrimEnd('\\', '/').Length == 0)
                    return "The path " + path + " isn't a full path. Send the script's full path.";
                full = System.IO.Path.GetFullPath(path);
                root = System.IO.Path.GetFullPath(repoRoot).TrimEnd('\\', '/') + System.IO.Path.DirectorySeparatorChar;
            }
            catch (Exception invalid) when (invalid is ArgumentException || invalid is NotSupportedException || invalid is PathTooLongException)
            {
                return "The path " + path + " isn't a valid file path.";
            }
            if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase) || full.Length == root.Length)
                return "The path " + path + " is outside the repo folder " + repoRoot.TrimEnd('\\', '/') + ". XrmRun runs only scripts inside it.";
            return null;
        }

        [DataContract]
        sealed class Wire
        {
            [DataMember(Name = "v")] public int? V { get; set; }
            [DataMember(Name = "cmd")] public string Cmd { get; set; }
            [DataMember(Name = "path")] public string Path { get; set; }
            [DataMember(Name = "step")] public int? Step { get; set; }
            [DataMember(Name = "all")] public bool? All { get; set; }
            [DataMember(Name = "scenario")] public string Scenario { get; set; }
            [DataMember(Name = "allScenarios")] public bool? AllScenarios { get; set; }
        }
    }
}
