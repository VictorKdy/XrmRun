using System;
using System.Linq;
using System.Text.RegularExpressions;

namespace XrmRun.Core
{
    /// <summary>
    /// The names a connection's alias gives its bridge (spec 8.1): the pipe <c>\\.\pipe\xrmrun-&lt;alias&gt;</c>, the discovery file
    /// <c>&lt;alias&gt;.json</c> and the lock that keeps a second bridge off the same alias. Pipe and file names ignore case, so the lock does too.
    /// </summary>
    public static class BridgeAlias
    {
        const int MaxLength = 64;
        static readonly Regex Usable = new Regex("^[A-Za-z0-9][A-Za-z0-9_.-]*$", RegexOptions.CultureInvariant);
        static readonly string[] DeviceNames = new[] { "con", "prn", "aux", "nul" }
            .Concat(Enumerable.Range(1, 9).SelectMany(n => new[] { "com" + n, "lpt" + n })).ToArray();

        public static string PipeName(string alias) => "xrmrun-" + alias;

        public static string PipePath(string alias) => @"\\.\pipe\" + PipeName(alias);

        /// <summary>The name of the per-session lock one bridge holds for its alias.</summary>
        public static string LockName(string alias) => @"Local\XrmRun.bridge." + alias.ToLowerInvariant();

        /// <summary>Why this alias can't name a bridge; null when it can.</summary>
        public static string Check(string alias)
        {
            if (string.IsNullOrWhiteSpace(alias)) return "Set this connection's alias in the Policy tab first.";
            if (alias.Length > MaxLength) return "The alias can't name a bridge: keep it to " + MaxLength + " characters.";
            if (!Usable.IsMatch(alias)) return "The alias \"" + alias + "\" can't name a bridge: use letters, digits, - _ and . only, starting with a letter or a digit.";
            if (DeviceNames.Contains(alias.Split('.')[0], StringComparer.OrdinalIgnoreCase)) return "The alias \"" + alias + "\" can't name a bridge: Windows keeps that name for a device.";
            return null;
        }
    }
}
