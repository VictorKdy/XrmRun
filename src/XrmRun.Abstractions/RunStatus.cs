namespace XrmRun
{
    /// <summary>The outcome of a run (spec 6.8). A script reads it as <c>ctx.Run.Status</c>.</summary>
    public enum RunStatus
    {
        Success,
        Failed,
        CompileError,
        Blocked,
        Cancelled,
        TimedOut
    }
}
