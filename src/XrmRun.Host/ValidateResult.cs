using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using XrmRun.Core;

namespace XrmRun.Host
{
    /// <summary>
    /// What a validate found (spec 6.1): Valid with the script's const and step counts, or the compile errors, the block or the
    /// failure that would stop a run before its first step. No run happened, so there is no run folder.
    /// </summary>
    public sealed class ValidateResult
    {
        static readonly CompileDiagnostic[] NoCompileErrors = new CompileDiagnostic[0];
        static readonly StepResult[] NoSteps = new StepResult[0];
        static readonly IncludedFile[] NoIncludes = new IncludedFile[0];

        ValidateResult(ValidateStatus status, ValidateRequest request, string scriptName, string message, int constCount, IReadOnlyList<StepResult> steps,
            IReadOnlyList<CompileDiagnostic> compileErrors, BlockReason blocked, IReadOnlyList<IncludedFile> includes)
        {
            Includes = includes ?? NoIncludes;
            Status = status;
            Alias = request.Alias;
            Mode = request.Mode;
            ConnectionName = request.ConnectionName;
            File = RepoPaths.ForRunJson(request.RepoRoot, request.ScriptPath);
            ScriptName = scriptName;
            Message = message;
            ConstCount = constCount;
            Steps = steps;
            CompileErrors = compileErrors;
            Blocked = blocked;
        }

        internal static ValidateResult Valid(ValidateRequest request, string scriptName, int constCount, IReadOnlyList<StepResult> steps, IReadOnlyList<IncludedFile> includes) =>
            new ValidateResult(ValidateStatus.Valid, request, scriptName, string.Empty, constCount, steps, NoCompileErrors, null, includes);

        internal static ValidateResult CompileError(ValidateRequest request, string scriptName, IReadOnlyList<CompileDiagnostic> errors, IReadOnlyList<IncludedFile> includes = null) =>
            new ValidateResult(ValidateStatus.CompileError, request, scriptName, string.Empty, 0, NoSteps, errors, null, includes);

        internal static ValidateResult Failed(ValidateRequest request, string scriptName, string reason, IReadOnlyList<IncludedFile> includes) =>
            new ValidateResult(ValidateStatus.Failed, request, scriptName, reason, 0, NoSteps, NoCompileErrors, null, includes);

        internal static ValidateResult BlockedBy(ValidateRequest request, string scriptName, BlockReason reason, IReadOnlyList<IncludedFile> includes) =>
            new ValidateResult(ValidateStatus.Blocked, request, scriptName, reason.Request == null ? reason.Rule : reason.Rule + ": " + reason.Request + ".", 0, NoSteps, NoCompileErrors, reason, includes);

        public ValidateStatus Status { get; }
        public string Alias { get; }
        public RunMode Mode { get; }
        public string ConnectionName { get; }
        /// <summary>The ScriptName the run folder would take.</summary>
        public string ScriptName { get; }
        /// <summary>The script file as run.json names it (repo-relative when under the repo root); null for a buffer never saved.</summary>
        public string File { get; }
        /// <summary>Why a Failed or Blocked validate stopped, as the status line shows it; empty otherwise.</summary>
        public string Message { get; }
        /// <summary>The number of @host and @param const lines of a Valid script.</summary>
        public int ConstCount { get; }
        /// <summary>The steps a run would take, all Pending, for a Valid script; empty otherwise.</summary>
        public IReadOnlyList<StepResult> Steps { get; }
        public IReadOnlyList<CompileDiagnostic> CompileErrors { get; }
        /// <summary>What a Blocked validate hit (TargetEnv, the code guard for the bridge, or a Layer A switch); null otherwise.</summary>
        public BlockReason Blocked { get; }
        /// <summary>The files the script's <c>// @include</c> lines pulled in, in their order, once all could be read; empty otherwise (spec 4.2).</summary>
        public IReadOnlyList<IncludedFile> Includes { get; }
        /// <summary>The names of the script's scenarios, in file order (spec 4.6); empty when it has none, or for a CompileError.</summary>
        public IReadOnlyList<string> Scenarios { get; private set; } = new string[0];

        internal ValidateResult WithScenarios(IReadOnlyList<string> scenarios)
        {
            Scenarios = scenarios;
            return this;
        }

        /// <summary>The one-line outcome, as the status line and the CLI show it.</summary>
        public string Summary
        {
            get
            {
                switch (Status)
                {
                    case ValidateStatus.Valid:
                        return "Valid: " + Count(ConstCount, "const") + ", " + Count(Steps.Count, "step") + (Includes.Count == 0 ? "" : ", " + Count(Includes.Count, "included file"))
                            + (Scenarios.Count == 0 ? "" : ", " + Count(Scenarios.Count, "scenario"));
                    case ValidateStatus.CompileError: return "CompileError: " + Count(CompileErrors.Count, "error");
                    default: return Status + ": " + Message;
                }
            }
        }

        static string Count(int n, string noun) => n + " " + noun + (n == 1 ? "" : "s");

        /// <summary>The line a Valid validate logs before its summary (spec 6.1): the category grid is a run-time check.</summary>
        public const string GridCheckedAtRunTime = "The category grid is checked when the script runs: a request in a Deny category still blocks it then.";

        /// <summary>The lines the log shows for it: each compile error, or the block's message (spec 7.3, 7.6), then the summary.</summary>
        public IReadOnlyList<string> Log
        {
            get
            {
                var lines = CompileErrors.Select(e => "ERROR " + e).ToList();
                if (Blocked?.Details != null) lines.AddRange(Blocked.Details);
                if (Status == ValidateStatus.Valid) lines.Add(GridCheckedAtRunTime);
                lines.Add(Summary);
                return lines;
            }
        }

        /// <summary>
        /// The result a bridge client gets (spec 8.2, 8.4): run.json's fields that apply to a validate, with <c>constCount</c>,
        /// <c>stepCount</c>, the steps (all Pending) and the included files; <c>runFolder</c> null.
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
            reason = Status == ValidateStatus.Blocked ? Message : null,
            constCount = ConstCount,
            stepCount = Steps.Count,
            steps = Steps.Select(s => new { n = s.Number, title = s.Title, status = s.Status.ToString() }),
            blocked = Blocked == null ? null : new { layer = Blocked.Layer.ToString(), rule = Blocked.Rule, category = Blocked.Category?.ToString(), request = Blocked.Request },
            errors = Status == ValidateStatus.Failed ? new[] { new { message = Message, step = (int?)null, type = RunErrorType.Fail.ToString(), exception = (string)null } } : new object[0],
            compileErrors = CompileErrors.Select(RunFolder.CompileErrorJson),
            includes = Includes.Select(RunFolder.IncludeJson),
            scenarios = Scenarios,
            runFolder = (string)null
        });
    }
}
