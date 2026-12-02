using System;

namespace XrmRun.Core
{
    public static class RunStatusExtensions
    {
        /// <summary>
        /// The exit code the CLI returns when it gets no result (spec 6.8): no bridge for the TargetEnv, the bridge gone before its
        /// result, no TargetEnv, the script unreadable, bad arguments.
        /// </summary>
        public const int NoResultExitCode = 10;

        /// <summary>The exit code the CLI returns for this status (spec 6.8).</summary>
        public static int ExitCode(this RunStatus status)
        {
            switch (status)
            {
                case RunStatus.Success: return 0;
                case RunStatus.Failed: return 1;
                case RunStatus.CompileError: return 2;
                case RunStatus.Blocked: return 3;
                case RunStatus.Cancelled: return 4;
                case RunStatus.TimedOut: return 5;
                default: throw new ArgumentOutOfRangeException(nameof(status));
            }
        }
    }
}
