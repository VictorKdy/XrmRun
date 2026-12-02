using System.Collections.Generic;
using System.Linq;
using XrmRun.Core;

namespace XrmRun.Host.Consts
{
    /// <summary>A script's consts, read before it compiles: the tagged lines, their errors and the resolved values for params.json (spec 9).</summary>
    sealed class ScriptConsts
    {
        ScriptConsts(IReadOnlyList<ScriptConst> all, IReadOnlyList<CompileDiagnostic> errors, Dictionary<string, object> hostValues, IReadOnlyList<ScriptScenario> scenarios)
        {
            All = all;
            Errors = errors;
            HostValues = hostValues;
            Scenarios = scenarios;
        }

        /// <summary>The valid tagged const lines, for the side pane later.</summary>
        public IReadOnlyList<ScriptConst> All { get; }
        /// <summary>
        /// One per const line that breaks the grammar, then one per broken scenario rule (spec 4.6); the run ends as CompileError
        /// before compiling when there is any.
        /// </summary>
        public IReadOnlyList<CompileDiagnostic> Errors { get; }
        /// <summary>The script's valid scenarios, in file order (spec 4.6).</summary>
        public IReadOnlyList<ScriptScenario> Scenarios { get; }
        Dictionary<string, object> HostValues { get; }

        /// <summary>The sanitised ScriptName: the const, else the file name, else Untitled. Names the run folder.</summary>
        public string ScriptName => (string)HostValues[HostConsts.ScriptName];

        /// <summary>The TargetEnv host const, null when absent (spec 4.3: the run is then refused).</summary>
        public string TargetEnv => (string)HostValues[HostConsts.TargetEnv];

        /// <summary>The DryRun host const, true when absent (spec 4.3).</summary>
        public bool DryRun => (bool)HostValues[HostConsts.DryRun];

        /// <summary>The BypassPlugins host const, false when absent (spec 4.3).</summary>
        public bool BypassPlugins => (bool)HostValues[HostConsts.BypassPlugins];

        /// <summary>The BypassFlows host const, false when absent (spec 4.3).</summary>
        public bool BypassFlows => (bool)HostValues[HostConsts.BypassFlows];

        /// <summary>The RunAs host const, empty when absent (spec 4.3): the run acts as the connection's user.</summary>
        public string RunAs => (string)HostValues[HostConsts.RunAs] ?? string.Empty;

        /// <summary>The TrackChanges host const; when absent true, false on a Prod-tagged connection (spec 4.3).</summary>
        public bool TrackChanges => (bool)HostValues[HostConsts.TrackChanges];

        /// <summary>The Cleanup host const; when absent Always, Never on a Prod-tagged connection (spec 4.3).</summary>
        public CleanupMode Cleanup => (CleanupMode)System.Enum.Parse(typeof(CleanupMode), (string)HostValues[HostConsts.Cleanup]);

        /// <summary>The params.json content: every host const (the script's value or the default) and every param const.</summary>
        public object Parameters => new
        {
            host = HostValues,
            @params = All.Where(c => c.Tag == ConstTag.Param).ToDictionary(c => c.Name, c => c.Value)
        };

        /// <param name="scriptPath">The script file, or null for a buffer never saved.</param>
        /// <param name="tag">The connection's environment tag: Prod changes the defaults of Cleanup and TrackChanges.</param>
        public static ScriptConsts Read(string source, string scriptPath, EnvironmentTag tag)
        {
            var (all, constErrors) = ConstParser.Parse(source);
            var errors = constErrors.ToList();
            var scenarios = Consts.Scenarios.Read(source, all, constErrors, errors);
            return new ScriptConsts(all, errors, HostConsts.Resolve(all, scriptPath, tag), scenarios);
        }
    }
}
