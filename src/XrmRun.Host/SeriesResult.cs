using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using XrmRun.Core;

namespace XrmRun.Host
{
    /// <summary>One run of a series of scenarios: the scenario's name and the run's result.</summary>
    public sealed class SeriesRun
    {
        internal SeriesRun(string scenario, RunResult result)
        {
            Scenario = scenario;
            Result = result;
        }

        public string Scenario { get; }
        public RunResult Result { get; }
    }

    /// <summary>
    /// What a series of scenarios did (spec 4.6, 8.4): each run with its status and run folder, and the series' status (the status
    /// that stopped it, else Failed when any run failed, else Success). A series that ran nothing says why: the compile errors
    /// every scenario shares, or a script without scenarios.
    /// </summary>
    public sealed class SeriesResult
    {
        static readonly CompileDiagnostic[] NoCompileErrors = new CompileDiagnostic[0];
        static readonly SeriesRun[] NoRuns = new SeriesRun[0];

        SeriesResult(RunRequest request, string scriptName, RunStatus status, IReadOnlyList<SeriesRun> runs, IReadOnlyList<CompileDiagnostic> compileErrors, string refusal)
        {
            _repoRoot = request.RepoRoot;
            ScriptName = scriptName;
            File = RepoPaths.ForRunJson(request.RepoRoot, request.ScriptPath);
            Alias = request.Alias;
            ConnectionName = request.ConnectionName;
            Mode = request.Mode;
            Status = status;
            Runs = runs;
            CompileErrors = compileErrors;
            Refusal = refusal;
        }

        readonly string _repoRoot;

        internal static SeriesResult Ran(RunRequest request, string scriptName, IReadOnlyList<SeriesRun> runs) =>
            new SeriesResult(request, scriptName, ScenarioSeries.StatusOf(runs.Select(r => r.Result.Status).ToList()), runs, NoCompileErrors, null);

        internal static SeriesResult CompileError(RunRequest request, string scriptName, IReadOnlyList<CompileDiagnostic> errors) =>
            new SeriesResult(request, scriptName, RunStatus.CompileError, NoRuns, errors, null);

        internal static SeriesResult Refused(RunRequest request, string scriptName, string reason) =>
            new SeriesResult(request, scriptName, RunStatus.Failed, NoRuns, NoCompileErrors, reason);

        /// <summary>The series' status, the CLI's exit code (spec 6.8).</summary>
        public RunStatus Status { get; }
        /// <summary>The runs, in order; the scenarios after the one that stopped the series are left out.</summary>
        public IReadOnlyList<SeriesRun> Runs { get; }
        /// <summary>Why nothing ran: the errors of the consts, the scenarios, the @include lines or the compile; empty otherwise.</summary>
        public IReadOnlyList<CompileDiagnostic> CompileErrors { get; }
        /// <summary>Why a series of a script that has no scenarios ran nothing; null otherwise.</summary>
        public string Refusal { get; }
        public string ScriptName { get; }
        /// <summary>The script file as run.json names it.</summary>
        public string File { get; }
        public string Alias { get; }
        public string ConnectionName { get; }
        public RunMode Mode { get; }

        /// <summary>
        /// The outcome in one line, as the log and the status line show it: <c>All scenarios: Failed · SharePoint Success, Outlook
        /// Failed, Slow flow Success</c>.
        /// </summary>
        public string Summary
        {
            get
            {
                const string head = "All scenarios: ";
                if (Refusal != null) return head + Status + ": " + Refusal;
                if (Runs.Count == 0) return head + Status + ": " + CompileErrors.Count + " error" + (CompileErrors.Count == 1 ? "" : "s") + ". No scenario ran.";
                return head + Status + " · " + string.Join(", ", Runs.Select(r => r.Scenario + " " + r.Result.Status));
            }
        }

        /// <summary>The lines the log shows for the series once it ended: each compile error that kept it from running, then the summary.</summary>
        public IReadOnlyList<string> Log => CompileErrors.Select(e => "ERROR " + e).Concat(new[] { Summary }).ToList();

        /// <summary>
        /// The result a bridge client gets for a series (spec 8.4): <c>{"v":1,"status":...,"scenarios":[{"name","status","runId",
        /// "runFolder","reason"}...]}</c> with the script, its file, the alias and the mode; <c>errors</c> and <c>compileErrors</c> say
        /// why nothing ran.
        /// </summary>
        public string ToJson() => JsonConvert.SerializeObject(new
        {
            v = BridgeRequest.ProtocolVersion,
            script = ScriptName,
            file = File,
            env = Alias,
            connection = ConnectionName,
            mode = Mode.ToString(),
            status = Status.ToString(),
            reason = Refusal,
            scenarios = Runs.Select(r => new
            {
                name = r.Scenario,
                status = r.Result.Status.ToString(),
                runId = r.Result.RunId,
                runFolder = RepoPaths.ForRunJson(_repoRoot, r.Result.RunFolder),
                // run.json's reason (Blocked, Cancelled), else what failed the run.
                reason = r.Result.Reason ?? (r.Result.Status == RunStatus.Failed ? r.Result.Message : null)
            }),
            errors = Refusal == null ? new object[0] : new object[] { new { message = Refusal, step = (int?)null, type = RunErrorType.Fail.ToString(), exception = (string)null } },
            compileErrors = CompileErrors.Select(RunFolder.CompileErrorJson)
        });
    }
}
