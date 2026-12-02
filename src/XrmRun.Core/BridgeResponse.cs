using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;

namespace XrmRun.Core
{
    /// <summary>
    /// The lines the bridge streams back (spec 8.2, protocol v1), one JSON object per line: <c>{"type":"log","line":"..."}</c>,
    /// <c>{"type":"waiting","reason":"approval"|"publishLock"}</c>, then <c>{"type":"result","result":{...run.json...}}</c>, always last.
    /// <see cref="Parse"/> reads one back, for a client written in C#.
    /// </summary>
    public sealed class BridgeResponse
    {
        BridgeResponse(string type, string line, string reason, string status, string error)
        {
            Type = type;
            Line = line;
            Reason = reason;
            Status = status;
            Error = error;
        }

        /// <summary><c>log</c>, <c>waiting</c> or <c>result</c>.</summary>
        public string Type { get; }
        /// <summary>The log line; null for the other types.</summary>
        public string Line { get; }
        /// <summary>Why the run waits; null for the other types.</summary>
        public string Reason { get; }
        /// <summary>The result's run status; null for the other types.</summary>
        public string Status { get; }
        /// <summary>The message of the result's first error; null when it has none.</summary>
        public string Error { get; }

        public static string LogLine(string line) => "{\"type\":\"log\",\"line\":" + JsonText.Quote(line) + "}";

        public static string WaitingLine(BridgeWait reason) => "{\"type\":\"waiting\",\"reason\":" + JsonText.Quote(reason == BridgeWait.Approval ? "approval" : "publishLock") + "}";

        /// <summary>The last line of a request: its run.json (spec 8.4) as it is, on one line.</summary>
        public static string ResultLine(string runJson) => "{\"type\":\"result\",\"result\":" + OneLine(runJson) + "}";

        // JSON allows a line break only between tokens, never inside a string, so dropping them keeps the same object.
        static string OneLine(string json) => json.Replace("\r", "").Replace("\n", "");

        /// <summary>
        /// The result of a request XrmRun did not take (a line it can't read, an unknown version or command, a path outside the repo
        /// folder, a bridge turned off): status Failed, the reason as the one error (type Fail), no run and so no run folder.
        /// </summary>
        /// <param name="alias">The alias the bridge serves.</param>
        /// <param name="path">The path the request named; null when it named none.</param>
        public static string RefusedLine(string alias, string path, string message) => ResultLine(RefusedResult(alias, path, message));

        /// <summary>The result object of <see cref="RefusedLine"/>, for a handler that refuses a request it was given.</summary>
        public static string RefusedResult(string alias, string path, string message) =>
            "{\"v\":" + BridgeRequest.ProtocolVersion + ",\"status\":\"Failed\",\"reason\":null,\"env\":" + JsonText.Quote(alias) + ",\"mode\":\"Bridge\",\"file\":" + JsonText.Quote(path)
            + ",\"steps\":[],\"blocked\":null,\"errors\":[{\"message\":" + JsonText.Quote(message) + ",\"step\":null,\"type\":\"Fail\",\"exception\":null}],\"compileErrors\":[],\"runFolder\":null}";

        /// <summary>
        /// What starts each bridge line in XrmRun's log (spec 10.8): a bridge run's own lines and what the bridge says about a request.
        /// The client gets the lines without it.
        /// </summary>
        public const string LogPrefix = "[bridge] ";

        /// <summary>Reads one line the bridge sent; null when it isn't a response object.</summary>
        public static BridgeResponse Parse(string line)
        {
            if (string.IsNullOrWhiteSpace(line) || !line.TrimStart().StartsWith("{", StringComparison.Ordinal)) return null;
            Wire wire;
            try { wire = JsonText.Read<Wire>(line); }
            catch (SerializationException) { return null; }
            if (wire?.Type == null) return null;
            string error = null;
            if (wire.Result?.Errors != null)
                foreach (var e in wire.Result.Errors) { error = e?.Message; break; }
            return new BridgeResponse(wire.Type, wire.Line, wire.Reason, wire.Result?.Status, error);
        }

        [DataContract]
        sealed class Wire
        {
            [DataMember(Name = "type")] public string Type { get; set; }
            [DataMember(Name = "line")] public string Line { get; set; }
            [DataMember(Name = "reason")] public string Reason { get; set; }
            [DataMember(Name = "result")] public WireResult Result { get; set; }
        }

        [DataContract]
        sealed class WireResult
        {
            [DataMember(Name = "status")] public string Status { get; set; }
            [DataMember(Name = "errors")] public List<WireError> Errors { get; set; }
        }

        [DataContract]
        sealed class WireError
        {
            [DataMember(Name = "message")] public string Message { get; set; }
        }
    }
}
