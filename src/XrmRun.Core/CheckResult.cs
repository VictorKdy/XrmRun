using System.Collections.Generic;
using System.Linq;

namespace XrmRun.Core
{
    /// <summary>
    /// One check of a step or of the cleanup (<c>ctx.Expect</c>, spec 5): its message and whether it held. Listed in run.json
    /// <c>checks</c> and in the Steps tab.
    /// </summary>
    public sealed class CheckResult
    {
        public CheckResult(string message, bool ok)
        {
            Message = message;
            Ok = ok;
        }

        public string Message { get; }
        public bool Ok { get; }

        /// <summary>What starts the log line of a check that held, and of one that failed.</summary>
        public const string PassedMark = "✓ ", FailedMark = "✗ ";

        /// <summary>The check as the log shows it: <c>✓ message</c> or <c>✗ message</c>.</summary>
        public string LogLine => (Ok ? PassedMark : FailedMark) + Message;

        /// <summary>How many checks held: <c>2/3 checks</c>; null when there are none.</summary>
        public static string Count(IReadOnlyList<CheckResult> checks) =>
            checks == null || checks.Count == 0 ? null : checks.Count(c => c.Ok) + "/" + checks.Count + (checks.Count == 1 ? " check" : " checks");

        /// <summary>
        /// Why a step or the cleanup fails for its checks: <c>1 of 3 checks failed: the first failed message</c>; null when every
        /// check held.
        /// </summary>
        public static string FailedReason(IReadOnlyList<CheckResult> checks)
        {
            var failed = checks.Where(c => !c.Ok).ToList();
            if (failed.Count == 0) return null;
            return failed.Count + " of " + checks.Count + (checks.Count == 1 ? " check" : " checks") + " failed: " + failed[0].Message;
        }

        /// <summary>True when any of these checks failed.</summary>
        public static bool AnyFailed(IReadOnlyList<CheckResult> checks) => checks != null && checks.Any(c => !c.Ok);
    }
}
