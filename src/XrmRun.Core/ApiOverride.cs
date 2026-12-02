namespace XrmRun.Core
{
    /// <summary>A Custom API override (spec 7.5): what one Custom API may do in one kind of run, whatever the grid's Custom API cell says.</summary>
    public enum ApiOverride
    {
        /// <summary>No override: the grid's Custom API cell applies.</summary>
        Inherit,
        /// <summary>The API is sent (simulated under DryRun, spec 6.5).</summary>
        Allow,
        /// <summary>Calling the API ends the run as Blocked, in DryRun too.</summary>
        Deny
    }
}
