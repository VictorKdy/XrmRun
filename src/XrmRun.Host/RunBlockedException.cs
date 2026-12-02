using System;
using XrmRun.Core;

namespace XrmRun.Host
{
    /// <summary>
    /// Thrown by the service wrapper when a check refuses a request before it is sent. The run ends Blocked even if the script
    /// catches it: the wrapper keeps the reason and refuses every later request.
    /// </summary>
    sealed class RunBlockedException : Exception
    {
        public RunBlockedException(BlockReason reason) : base(reason.Rule)
        {
            Reason = reason;
        }

        public BlockReason Reason { get; }
    }
}
