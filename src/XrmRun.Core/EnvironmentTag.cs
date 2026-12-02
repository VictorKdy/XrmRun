namespace XrmRun.Core
{
    /// <summary>The kind of environment a connection points to (spec 7.4), set by the user. It picks Layer A's defaults.</summary>
    public enum EnvironmentTag
    {
        Dev,
        UAT,
        Sandbox,
        Prod,
        /// <summary>Anything else, and every connection whose tag can't be guessed: UAT's defaults.</summary>
        Other
    }
}
