namespace XrmRun.Core
{
    /// <summary>What ended a run as Failed, or what failed in its cleanup (spec 8.4 <c>errors</c>).</summary>
    public sealed class RunError
    {
        /// <param name="cleanup">True for an error of the script's [Cleanup] method (its step is then null).</param>
        public RunError(string message, int? step, RunErrorType type, string exception, bool cleanup = false)
        {
            Message = message;
            Step = step;
            Type = type;
            Exception = exception;
            Cleanup = cleanup;
        }

        public string Message { get; }
        /// <summary>The step that failed; null when the run has no steps or failed outside them (in its cleanup, for one).</summary>
        public int? Step { get; }
        /// <summary>True when the script's [Cleanup] method failed; the run keeps the status its steps gave it, unless they all passed.</summary>
        public bool Cleanup { get; }
        public RunErrorType Type { get; }
        /// <summary>The full name of the exception type, such as <c>System.InvalidOperationException</c>; null for a Fail.</summary>
        public string Exception { get; }
    }

    /// <summary>Fail: the run was ended with a reason (<c>ctx.Fail</c>, or XrmRun itself). Exception: an exception ended it (the script's, or an unexpected one in XrmRun). Dataverse: Dataverse refused a request.</summary>
    public enum RunErrorType
    {
        Fail,
        Exception,
        Dataverse
    }
}
