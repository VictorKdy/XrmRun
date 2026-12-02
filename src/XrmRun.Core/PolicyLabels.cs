namespace XrmRun.Core
{
    /// <summary>
    /// The names the Policy tab shows for Layer A's rows and values (spec 10.5). The spec 7.3 message's Unblock line names the same
    /// rows, so the user finds the row it points to.
    /// </summary>
    public static class PolicyLabels
    {
        /// <summary>The row of the bypass flags switch (spec 7.5).</summary>
        public const string BypassFlags = "Bypass flags";

        /// <summary>The row of the RunAs switch (spec 7.5).</summary>
        public const string RunAs = "RunAs";

        /// <summary>The list of users RunAs may name, under the RunAs row (spec 7.5).</summary>
        public const string AllowedUsers = "Allowed users";

        /// <summary>The row of the switch that turns the code guard off for bridge runs (spec 7.5, 7.6).</summary>
        public const string UnrestrictedCode = "Unrestricted code";

        /// <summary>The side pane tab that holds the Custom API overrides (spec 7.5, 10.5).</summary>
        public const string ApisTab = "APIs";

        /// <summary>The category's row in the grid.</summary>
        public static string Of(Category category)
        {
            switch (category)
            {
                case Category.DataWrite: return "Data write";
                case Category.MetadataWrite: return "Metadata write";
                case Category.Solution: return "Solution / publish";
                case Category.CustomAPI: return "Custom API";
                case Category.Unknown: return "Unknown message";
                default: return category.ToString();
            }
        }

        /// <summary>The value as a cell shows it.</summary>
        public static string Of(GridValue value) => value == GridValue.DryRunOnly ? "DryRun only" : value.ToString();
    }
}
