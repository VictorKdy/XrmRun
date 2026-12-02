using System;
using System.Collections.Generic;
using System.Linq;

namespace XrmRun.Host.Consts
{
    public enum ConstTag { Host, Param }

    public enum ConstType { Bool, Int, String }

    /// <summary>The <c>type=</c> key of a string const (spec 4.2).</summary>
    public enum ConstPicker
    {
        /// <summary><c>type=user</c>: the user picker (spec 10.6).</summary>
        User,
        /// <summary><c>type=env</c>: a dropdown of connection aliases.</summary>
        Env
    }

    /// <summary>One tagged const line of a script (spec 4.2): <c>const &lt;type&gt; &lt;Name&gt; = &lt;literal&gt;; // @host|@param [key=value ...]</c>.</summary>
    public sealed class ScriptConst
    {
        internal ScriptConst(string name, ConstTag tag, ConstType type, object value, int line, ConstKeys keys, int literalStart, int literalLength)
        {
            Name = name;
            Tag = tag;
            Type = type;
            Value = value;
            Line = line;
            Keys = keys;
            LiteralStart = literalStart;
            LiteralLength = literalLength;
            Choices = keys.Options ?? (tag == ConstTag.Host ? HostConsts.AllowedValues(name) : null);
        }

        public string Name { get; }
        public ConstTag Tag { get; }
        public ConstType Type { get; }
        /// <summary>A bool, an int or a string, per <see cref="Type"/>.</summary>
        public object Value { get; }
        /// <summary>Starts at 1.</summary>
        public int Line { get; }
        public ConstKeys Keys { get; }
        /// <summary>
        /// The only values a string const may take, for a dropdown: its <c>options=</c> key, else the values a host const
        /// allows (Cleanup: Always, OnSuccess, Never); null when any value goes.
        /// </summary>
        public IReadOnlyList<string> Choices { get; }

        /// <summary>Where the literal (<c>120</c>, <c>-5</c>, <c>"dev"</c>) starts in the source, counted in characters.</summary>
        internal int LiteralStart { get; }
        internal int LiteralLength { get; }
    }

    /// <summary>The keys of a const line, for the side pane (spec 4.2). Each is null when absent.</summary>
    public sealed class ConstKeys
    {
        public string Desc { get; internal set; }
        /// <summary>The dropdown values of a string const.</summary>
        public IReadOnlyList<string> Options { get; internal set; }
        public int? Min { get; internal set; }
        public int? Max { get; internal set; }
        /// <summary>The <c>type=</c> key of a string const.</summary>
        public ConstPicker? Picker { get; internal set; }
    }

    /// <summary>A script's tagged const lines as the side pane shows them (spec 10.5).</summary>
    public sealed class ConstListing
    {
        internal ConstListing(IReadOnlyList<ScriptConst> consts, IReadOnlyList<Core.CompileDiagnostic> errors)
        {
            Consts = consts;
            Errors = errors;
        }

        /// <summary>The valid const lines: the <c>@host</c> ones, then the <c>@param</c> ones, each in file order.</summary>
        public IReadOnlyList<ScriptConst> Consts { get; }
        /// <summary>The const lines that break the grammar (XR0001); the side pane shows them as errors, without a control.</summary>
        public IReadOnlyList<Core.CompileDiagnostic> Errors { get; }

        /// <summary>
        /// The aliases a type=env dropdown offers (spec 4.2), for now those XrmRun knows: the connection's alias, then those the
        /// script's type=env consts already name, without blanks or repeats.
        /// </summary>
        public IReadOnlyList<string> EnvAliases(string connectionAlias) =>
            new[] { connectionAlias }.Concat(Consts.Where(c => c.Keys.Picker == ConstPicker.Env).Select(c => (string)c.Value))
                .Where(a => !string.IsNullOrWhiteSpace(a)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        /// <summary>
        /// Spec 7.7: the TargetEnv mismatch bar for a tab on the connection with this alias and name; null when none shows (the
        /// TargetEnv host const matches, is missing, or its line breaks the grammar).
        /// </summary>
        public Core.TargetEnvMismatch TargetEnvMismatch(string connectionAlias, string connectionName) =>
            Core.TargetEnvRule.Mismatch((string)Consts.FirstOrDefault(c => c.Tag == ConstTag.Host && c.Name == HostConsts.TargetEnv)?.Value, connectionAlias, connectionName);
    }
}
