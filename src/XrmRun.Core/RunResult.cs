using System.Collections.Generic;
using System.Linq;

namespace XrmRun.Core
{
    /// <summary>What a run produced: its status, the message that explains a failure, the log lines, the errors and its run folder.</summary>
    public sealed class RunResult
    {
        public RunResult(RunStatus status, string alias, string message, IReadOnlyList<string> log, IReadOnlyList<RunError> errors, IReadOnlyList<CompileDiagnostic> compileErrors, long elapsedMs, string runId, string runFolder,
            bool dryRun, IReadOnlyList<WriteRecord> writes, BlockReason blocked, IReadOnlyList<StepResult> steps, string lastCheckpoint = null, CleanupResult cleanup = null,
            IReadOnlyList<OutputFile> files = null, IReadOnlyList<IncludedFile> includes = null, string scenario = null)
        {
            Scenario = scenario;
            Files = files ?? new OutputFile[0];
            Includes = includes ?? new IncludedFile[0];
            Cleanup = cleanup;
            LastCheckpoint = lastCheckpoint;
            Steps = steps;
            Blocked = blocked;
            DryRun = dryRun;
            Writes = writes;
            Status = status;
            Alias = alias;
            Message = message;
            Log = log;
            Errors = errors;
            CompileErrors = compileErrors;
            ElapsedMs = elapsedMs;
            RunId = runId;
            RunFolder = runFolder;
        }

        public RunStatus Status { get; }
        public string Alias { get; }
        /// <summary>The reason for Failed or Blocked, or the warning of a Force stop, as the status line shows it; empty otherwise.</summary>
        public string Message { get; }
        public IReadOnlyList<string> Log { get; }
        /// <summary>What ended a Failed run; empty otherwise.</summary>
        public IReadOnlyList<RunError> Errors { get; }
        /// <summary>The errors of a CompileError run (invalid consts or compile errors); empty otherwise.</summary>
        public IReadOnlyList<CompileDiagnostic> CompileErrors { get; }
        public long ElapsedMs { get; }
        /// <summary><c>yyyyMMdd-HHmmss-xxxx</c>, the start time in UTC and four random hex digits.</summary>
        public string RunId { get; }
        /// <summary>The full path of the folder this run wrote (spec 9).</summary>
        public string RunFolder { get; }
        /// <summary>The DryRun host const of the run (spec 4.3, 6.5).</summary>
        public bool DryRun { get; }
        /// <summary>Every write of the run, real or simulated, in order.</summary>
        public IReadOnlyList<WriteRecord> Writes { get; }
        /// <summary>What stopped a Blocked run; null otherwise.</summary>
        public BlockReason Blocked { get; }
        /// <summary>The script's steps in run order with their final status; empty when the script did not compile.</summary>
        public IReadOnlyList<StepResult> Steps { get; }
        /// <summary>The label of the last <c>ctx.Checkpoint</c> the script reached (spec 6.7); null when it reached none.</summary>
        public string LastCheckpoint { get; }
        /// <summary>The script's [Cleanup] method and how far it got (spec 4.4); null when the script has none or did not compile.</summary>
        public CleanupResult Cleanup { get; }
        /// <summary>
        /// The files the script wrote with ctx.Csv, Json, SaveFile and DownloadFileColumn, each once, in the order first written,
        /// a CSV with its separator (run.json <c>files</c>).
        /// </summary>
        public IReadOnlyList<OutputFile> Files { get; }
        /// <summary>
        /// The files the script's <c>// @include</c> lines pulled in, in the order of those lines (run.json <c>includes</c>, spec 4.2);
        /// empty when it has none or they could not all be read.
        /// </summary>
        public IReadOnlyList<IncludedFile> Includes { get; }
        /// <summary>The scenario the run took (run.json <c>scenario</c>, spec 4.6); null for the file's own values.</summary>
        public string Scenario { get; }
        /// <summary>
        /// Why a Cancelled or Blocked run ended (run.json <c>reason</c>, spec 8.4): its message (the Blocked rule and request, "Prod
        /// confirmation refused", a Force stop's warning), or "Cancelled by the user" for a Cancel that stopped it at a safe point;
        /// null for any other status.
        /// </summary>
        public string Reason
        {
            get
            {
                if (Status != RunStatus.Cancelled && Status != RunStatus.Blocked) return null;
                if (!string.IsNullOrEmpty(Message)) return Message;
                if (Status == RunStatus.Cancelled) return CancelledByUser;
                return Blocked?.Request == null ? Blocked?.Rule : Blocked.Rule + ": " + Blocked.Request + ".";
            }
        }

        /// <summary>The run's run.json (spec 8.4) as the host wrote it, for the bridge's result line; null until it is written.</summary>
        public string RunJson { get; private set; }

        /// <summary>Records the run.json the host wrote for this run, once.</summary>
        public void SetRunJson(string runJson)
        {
            if (RunJson != null) throw new System.InvalidOperationException("The run.json of a run is set once.");
            RunJson = runJson;
        }

        /// <summary>The reason of a run Cancel stopped at a safe point.</summary>
        public const string CancelledByUser = "Cancelled by the user";

        public int RealWrites => Writes.Count(w => !w.Simulated);
        public int SimulatedWrites => Writes.Count(w => w.Simulated);

        /// <summary>The writes that act outside Dataverse (emails, AI calls), real or simulated, in order (run.json <c>externalSends</c>).</summary>
        public IReadOnlyList<WriteRecord> ExternalSends => Writes.Where(w => w.ExternalSend != null).ToList();
    }
}
