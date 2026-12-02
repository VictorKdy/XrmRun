using System.Collections.Generic;
using System.IO;
using System.Linq;
using XrmRun.Core;

namespace XrmRun.Host.Consts
{
    /// <summary>The reserved <c>@host</c> consts and their defaults (spec 4.3), Prod-tag defaults included.</summary>
    static class HostConsts
    {
        public const string ScriptName = "ScriptName";
        public const string TargetEnv = "TargetEnv";
        public const string DryRun = "DryRun";
        public const string BypassPlugins = "BypassPlugins";
        public const string BypassFlows = "BypassFlows";
        public const string TrackChanges = "TrackChanges";
        public const string RunAs = "RunAs";
        public const string Cleanup = "Cleanup";
        const string Untitled = "Untitled";

        sealed class Reserved
        {
            public Reserved(ConstType type, object defaultValue, params string[] allowed)
            {
                Type = type;
                Default = defaultValue;
                Allowed = allowed;
            }

            public ConstType Type { get; }
            /// <summary>The value when the script leaves the const out (ScriptName's comes from the file name).</summary>
            public object Default { get; }
            /// <summary>The only values a string const may take; empty when any value goes.</summary>
            public string[] Allowed { get; }
        }

        // In spec order: params.json lists them this way.
        static readonly Dictionary<string, Reserved> All = new Dictionary<string, Reserved>
        {
            { ScriptName, new Reserved(ConstType.String, null) },
            { TargetEnv, new Reserved(ConstType.String, null) },
            { DryRun, new Reserved(ConstType.Bool, true) },
            { BypassPlugins, new Reserved(ConstType.Bool, false) },
            { BypassFlows, new Reserved(ConstType.Bool, false) },
            { RunAs, new Reserved(ConstType.String, "") },
            { Cleanup, new Reserved(ConstType.String, nameof(CleanupMode.Always), nameof(CleanupMode.Always), nameof(CleanupMode.OnSuccess), nameof(CleanupMode.Never)) },
            { TrackChanges, new Reserved(ConstType.Bool, true) }
        };

        /// <summary>The only values the host const <paramref name="name"/> may take, or null when any value of its type goes.</summary>
        public static IReadOnlyList<string> AllowedValues(string name) => All.TryGetValue(name, out var found) && found.Allowed.Length > 0 ? found.Allowed : null;

        /// <summary>True for the name of a reserved host const (spec 4.3).</summary>
        public static bool IsReserved(string name) => All.ContainsKey(name);

        /// <summary>Why a const line breaks the host const rules, or null when it doesn't.</summary>
        public static string Check(string name, ConstTag tag, ConstType type, object value)
        {
            var reserved = All.TryGetValue(name, out var found) ? found : null;
            if (tag == ConstTag.Param)
                return reserved == null ? null : name + " is a host const: tag it // @host.";
            if (reserved == null)
                return name + " isn't a host const. Host consts: " + string.Join(", ", All.Keys) + ". Tag your own values // @param.";
            if (reserved.Type != type)
                return name + " must be a " + reserved.Type.ToString().ToLowerInvariant() + " const.";
            if (reserved.Allowed.Length > 0 && !reserved.Allowed.Contains((string)value))
                return name + " must be " + string.Join(", ", reserved.Allowed.Take(reserved.Allowed.Length - 1)) + " or " + reserved.Allowed.Last() + ".";
            return null;
        }

        /// <summary>
        /// Every host const's value, the script's or the default, in spec order. On a Prod-tagged connection Cleanup defaults to
        /// Never and TrackChanges to false (DryRun's default is true everywhere). ScriptName is sanitised.
        /// </summary>
        public static Dictionary<string, object> Resolve(IEnumerable<ScriptConst> consts, string scriptPath, EnvironmentTag tag)
        {
            var values = All.ToDictionary(r => r.Key, r => r.Value.Default);
            if (tag == EnvironmentTag.Prod)
            {
                values[Cleanup] = nameof(CleanupMode.Never);
                values[TrackChanges] = false;
            }
            foreach (var c in consts.Where(c => c.Tag == ConstTag.Host)) values[c.Name] = c.Value;
            var fromFile = Sanitise(scriptPath == null ? "" : Path.GetFileNameWithoutExtension(scriptPath));
            var fromConst = Sanitise((string)values[ScriptName] ?? "");
            values[ScriptName] = fromConst.Length > 0 ? fromConst : fromFile.Length > 0 ? fromFile : Untitled;
            return values;
        }

        // Safe as a folder name: path characters and ".." stripped, no leading or trailing dot or space (spec 4.3, 9).
        internal static string Sanitise(string name)
        {
            var invalid = Path.GetInvalidFileNameChars();
            return new string(name.Where(c => !invalid.Contains(c)).ToArray()).Replace("..", "").Trim(' ', '.');
        }
    }
}
