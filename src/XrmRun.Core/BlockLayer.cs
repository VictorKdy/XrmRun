namespace XrmRun.Core
{
    /// <summary>Which check stopped a Blocked run (spec 8.4 <c>blocked.layer</c>).</summary>
    public enum BlockLayer
    {
        A,
        TargetEnv,
        Guard,
        Approval
    }
}
