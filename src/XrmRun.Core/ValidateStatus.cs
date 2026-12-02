namespace XrmRun.Core
{
    /// <summary>The outcome of a validate (spec 6.1): <c>Valid</c>, or why the script would not get past its first checks.</summary>
    public enum ValidateStatus
    {
        Valid,
        Failed,
        CompileError,
        Blocked
    }
}
