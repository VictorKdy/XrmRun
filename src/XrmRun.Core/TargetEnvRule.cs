namespace XrmRun.Core
{
    /// <summary>
    /// Spec 4.3, 6.2 step 4, 7.7: a run goes only to the connection whose alias its TargetEnv host const names, ignoring case
    /// and surrounding spaces.
    /// </summary>
    public static class TargetEnvRule
    {
        /// <param name="targetEnv">The script's TargetEnv const; null when the script has none.</param>
        /// <param name="alias">The alias of the connection the run targets; empty when it has none.</param>
        /// <returns>Why the run is blocked, or null when it may go on.</returns>
        public static BlockReason Check(string targetEnv, string alias)
        {
            alias = alias?.Trim();
            if (targetEnv == null)
                return Block(string.IsNullOrEmpty(alias)
                    ? "TargetEnv is missing, and this connection has no alias yet. Set its alias, then add const string TargetEnv = \"<alias>\"; // @host."
                    : "TargetEnv is missing. Add const string TargetEnv = \"" + alias + "\"; // @host to run against " + alias + ".");
            if (string.IsNullOrEmpty(alias))
                return Block("This connection has no alias yet, so no TargetEnv can match it. Set its alias first.");
            if (!string.Equals(targetEnv.Trim(), alias, System.StringComparison.OrdinalIgnoreCase))
                return Block("TargetEnv is \"" + targetEnv + "\" but this connection's alias is \"" + alias + "\".");
            return null;
        }

        static BlockReason Block(string rule) => new BlockReason(BlockLayer.TargetEnv, rule);

        /// <summary>
        /// Spec 7.7: the TargetEnv mismatch bar of a script tab, shown while the script's TargetEnv names another alias than the tab's
        /// connection; its fix writes the connection's alias into the const. No bar when the script has no TargetEnv (there is no
        /// literal to rewrite; Validate and Run say which line to add) or the connection has no alias (there is nothing to write).
        /// </summary>
        /// <param name="targetEnv">The script's TargetEnv const; null when the script has none.</param>
        /// <param name="alias">The alias of the tab's connection; empty when it has none.</param>
        /// <param name="connectionName">The connection's name; null when it has none.</param>
        /// <returns>The bar, or null when none shows.</returns>
        public static TargetEnvMismatch Mismatch(string targetEnv, string alias, string connectionName)
        {
            alias = alias?.Trim();
            if (targetEnv == null || string.IsNullOrEmpty(alias) || Check(targetEnv, alias) == null) return null;
            var connection = string.IsNullOrEmpty(connectionName) ? "alias \"" + alias + "\"" : connectionName + " (alias \"" + alias + "\")";
            return new TargetEnvMismatch(
                "TargetEnv is \"" + targetEnv + "\" but this tab runs on " + connection + ". XrmRun blocks runs here until they match.",
                "Set TargetEnv to \"" + alias + "\"", alias);
        }
    }

    /// <summary>The TargetEnv mismatch bar (spec 7.7): what it says, and the value its fix button writes into the TargetEnv const.</summary>
    public sealed class TargetEnvMismatch
    {
        public TargetEnvMismatch(string message, string fixLabel, string fixValue)
        {
            Message = message;
            FixLabel = fixLabel;
            FixValue = fixValue;
        }

        public string Message { get; }
        public string FixLabel { get; }
        /// <summary>The tab connection's alias, which the fix writes as the TargetEnv literal.</summary>
        public string FixValue { get; }
    }
}
