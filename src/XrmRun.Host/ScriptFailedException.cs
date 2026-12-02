using System;

namespace XrmRun.Host
{
    /// <summary>Thrown by <c>ctx.Fail</c> to end the run with status Failed.</summary>
    sealed class ScriptFailedException : Exception
    {
        public ScriptFailedException(string reason) : base(reason)
        {
        }
    }
}
