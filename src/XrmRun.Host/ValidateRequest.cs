using XrmRun.Core;

namespace XrmRun.Host
{
    /// <summary>
    /// What <see cref="ScriptHost.Validate"/> needs (spec 6.1). It holds no service: a validate sends nothing to Dataverse.
    /// </summary>
    public sealed class ValidateRequest
    {
        /// <param name="source">The source to check: the editor buffer for the Validate button, the file on disk for the bridge.</param>
        /// <param name="mode">Bridge runs the code guard (spec 7.6) unless Layer A's "Unrestricted code" is on; Manual never does.</param>
        public ValidateRequest(string source, RunMode mode)
        {
            Source = source ?? string.Empty;
            Mode = mode;
        }

        public string Source { get; }
        public RunMode Mode { get; }

        /// <summary>The alias the script's TargetEnv must name: the tab's connection, or the bridge's. Empty when there is none.</summary>
        public string Alias { get; set; } = string.Empty;

        /// <summary>
        /// The connection's Layer A policy, followed as enforced (spec 7): its tag sets the host const defaults, its switches for
        /// <see cref="Mode"/> bound the host consts, and its "Unrestricted code" switch turns the guard off. Defaults to the policy
        /// of an Other-tagged connection.
        /// </summary>
        public LayerAPolicy Policy { get; set; } = LayerAPolicy.Defaults(EnvironmentTag.Other);

        /// <summary>The connection's name, for the result's <c>connection</c> and a block's message; null when there is none.</summary>
        public string ConnectionName { get; set; }

        /// <summary>The repo root, so the result names the file relative to it; null leaves the path full.</summary>
        public string RepoRoot { get; set; }

        /// <summary>
        /// The scripts folder (spec 10.3, Settings window), a full path: the script's <c>// @include</c> paths are relative to it
        /// (spec 4.2). Null: <see cref="RepoRoot"/>; with neither, a script with an @include line can't be validated.
        /// </summary>
        public string ScriptsRoot { get; set; }

        /// <summary>The script file, or null for a buffer never saved. Its name without <c>.cs</c> is the ScriptName.</summary>
        public string ScriptPath { get; set; }
    }
}
