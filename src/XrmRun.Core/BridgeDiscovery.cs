using System;
using System.Globalization;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;

namespace XrmRun.Core
{
    /// <summary>
    /// The discovery file of a bridge (spec 8.1), <c>%LOCALAPPDATA%\XrmRun\bridges\&lt;alias&gt;.json</c>: the alias, the pipe, the
    /// connection's name, URL and tag, the XrmToolBox process id and when the pipe started. No secrets.
    /// </summary>
    public sealed class BridgeDiscovery
    {
        public BridgeDiscovery(string alias, string connectionName, string url, EnvironmentTag tag, int pid, DateTime startedUtc)
            : this(alias, BridgeAlias.PipePath(alias), connectionName, url, tag.ToString(), pid, startedUtc) { }

        BridgeDiscovery(string alias, string pipe, string connectionName, string url, string tag, int pid, DateTime startedUtc)
        {
            Alias = alias;
            Pipe = pipe;
            ConnectionName = connectionName;
            Url = url;
            Tag = tag;
            Pid = pid;
            StartedUtc = startedUtc;
        }

        public string Alias { get; }
        public string Pipe { get; }
        public string ConnectionName { get; }
        public string Url { get; }
        /// <summary>The environment tag runs follow on that connection.</summary>
        public string Tag { get; }
        /// <summary>The process id of the XrmToolBox that serves the bridge.</summary>
        public int Pid { get; }
        public DateTime StartedUtc { get; }

        public static string FileName(string alias) => alias + ".json";

        public string ToJson() =>
            "{\"alias\":" + JsonText.Quote(Alias) + ",\"pipe\":" + JsonText.Quote(Pipe) + ",\"connectionName\":" + JsonText.Quote(ConnectionName)
            + ",\"url\":" + JsonText.Quote(Url) + ",\"tag\":" + JsonText.Quote(Tag) + ",\"pid\":" + Pid.ToString(CultureInfo.InvariantCulture)
            + ",\"startedUtc\":" + JsonText.Quote(StartedUtc.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture)) + "}";

        /// <summary>Reads a discovery file's text; null when it isn't one.</summary>
        public static BridgeDiscovery Parse(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return null;
            Wire wire;
            try { wire = JsonText.Read<Wire>(json); }
            catch (SerializationException) { return null; }
            if (wire?.Alias == null || wire.Pid == null) return null;
            DateTime.TryParse(wire.StartedUtc, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var started);
            return new BridgeDiscovery(wire.Alias, wire.Pipe, wire.ConnectionName, wire.Url, wire.Tag, wire.Pid.Value, started);
        }

        [DataContract]
        sealed class Wire
        {
            [DataMember(Name = "alias")] public string Alias { get; set; }
            [DataMember(Name = "pipe")] public string Pipe { get; set; }
            [DataMember(Name = "connectionName")] public string ConnectionName { get; set; }
            [DataMember(Name = "url")] public string Url { get; set; }
            [DataMember(Name = "tag")] public string Tag { get; set; }
            [DataMember(Name = "pid")] public int? Pid { get; set; }
            [DataMember(Name = "startedUtc")] public string StartedUtc { get; set; }
        }
    }
}
