namespace XrmRun.Core
{
    /// <summary>
    /// What XrmRun stores for one XrmToolBox connection (spec 11): its alias and its Layer A policy. XrmToolBox's SettingsManager
    /// saves it as XML under the connection id, so plain public properties only, and a file saved before a property existed
    /// still loads (the property keeps its default).
    /// </summary>
    public sealed class LayerASettings
    {
        /// <summary>The connection's alias (glossary: Alias); empty until the user sets one.</summary>
        public string Alias { get; set; } = string.Empty;

        /// <summary>The connection's Layer A policy; null until one is saved (settings from before policies existed have none).</summary>
        public LayerAPolicy Policy { get; set; }

        /// <summary>
        /// The policy in force: the saved one, else the defaults of the tag guessed from the connection (spec 7.4), unconfirmed and
        /// not saved, so the user still confirms the tag.
        /// </summary>
        /// <param name="url">The connection's web address.</param>
        /// <param name="highlightText">The connection's XrmToolBox environment highlighting text; null when it has none.</param>
        public LayerAPolicy PolicyOrGuess(string url, string highlightText) =>
            Policy ?? LayerAPolicy.Defaults(EnvironmentTagGuess.Guess(url, highlightText));
    }
}
