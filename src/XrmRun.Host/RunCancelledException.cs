using System;

namespace XrmRun.Host
{
    /// <summary>
    /// Thrown at a safe point once Cancel was asked (spec 6.7). The step ends Cancelled even if the script catches it: Cancel stays
    /// asked, so every later safe point throws again, and the run remembers that one was reached.
    /// </summary>
    sealed class RunCancelledException : Exception
    {
        public RunCancelledException() : base("The run was cancelled.") { }
    }
}
