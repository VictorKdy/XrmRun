using System.Linq;

namespace XrmRun.Core
{
    public static class RunResultExtensions
    {
        /// <summary>The one-line outcome shown under the log: the status, then the failure message or the error count, then the write counts if the run wrote.</summary>
        public static string Summary(this RunResult result)
        {
            var text = result.Status.ToString();
            if (result.Status == RunStatus.Failed || result.Status == RunStatus.Blocked) text += ": " + result.Message;
            // A Force stop's warning (spec 6.7); a run Cancel stopped at a safe point has no message.
            if (result.Status == RunStatus.Cancelled && !string.IsNullOrEmpty(result.Message)) text += ": " + result.Message;
            if (result.Status == RunStatus.CompileError) text += ": " + result.CompileErrors.Count + (result.CompileErrors.Count == 1 ? " error" : " errors");
            if (result.Writes.Count > 0) text += " (writes: " + result.RealWrites + " real, " + result.SimulatedWrites + " simulated)";
            // Spec 7.2: what really left Dataverse is flagged here; simulated sends have their lines in the log.
            var sent = ExternalSendKind.Describe(result.ExternalSends.Where(w => !w.Simulated));
            if (sent.Count > 0) text += " " + ExternalSendKind.Marker + string.Join(", ", sent);
            return text;
        }
    }
}
