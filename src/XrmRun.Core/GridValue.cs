namespace XrmRun.Core
{
    /// <summary>What Layer A lets a run do with one category of requests (spec 7.3, one cell of the category grid).</summary>
    public enum GridValue
    {
        /// <summary>Any request of the category ends the run as Blocked.</summary>
        Deny,
        /// <summary>Requests of the category may only be simulated: a real write ends the run as Blocked. Not for Read.</summary>
        DryRunOnly,
        /// <summary>
        /// The run pauses before its first real request of the category until the user approves it in XrmRun; the answer covers the
        /// category for the rest of the run. Bridge column only.
        /// </summary>
        Approval,
        Allow
    }
}
