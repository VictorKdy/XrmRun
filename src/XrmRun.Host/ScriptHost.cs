using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.ServiceModel;
using Microsoft.Xrm.Sdk;
using XrmRun.Core;
using XrmRun.Host.Consts;

namespace XrmRun.Host
{
    /// <summary>The one entry point of the script host: a script source, an alias and a service in, a run result and a run folder out.</summary>
    public static class ScriptHost
    {
        /// <summary>
        /// Writes the run folder, compiles the source and runs its <c>Run(Ctx ctx)</c> method. Never throws for a script problem:
        /// the result carries the status. The first log line names the run folder.
        /// </summary>
        public static RunResult Run(RunRequest request)
        {
            var timer = Stopwatch.StartNew();
            // Spec 7: the run follows the connection's Layer A as enforced (an unconfirmed tag counts as Other, invalid cells as Deny).
            // The user's message overrides (spec 7.2) go with it: the wrapper classifies by them, a block names them.
            // A bridge run follows the Bridge column, overrides and switches; a manual run the Manual ones.
            var layerA = new LayerACheck(request.Policy, request.Mode, request.ConnectionName, request.Alias, request.MessageOverrides);
            var consts = ScriptConsts.Read(request.Source, request.ScriptPath, layerA.Policy.Tag);
            // Spec 4.6: a scenario's values go into the source that runs (the run folder's script.cs and the compiled copy), never
            // into the file. A script whose consts or scenarios are broken ends CompileError below, whatever the scenario asked.
            var source = request.Source;
            ScriptScenario scenario = null;
            string scenarioProblem = null;
            if (request.Scenario != null && consts.Errors.Count == 0)
            {
                scenario = Scenarios.Find(consts.Scenarios, request.Scenario);
                if (scenario == null) scenarioProblem = Scenarios.Unknown(request.Scenario, consts.Scenarios);
                else
                {
                    // Reading the scenarios already refused any value the rewrite would; a refusal here fails the run, never throws.
                    try
                    {
                        source = Scenarios.Apply(source, scenario);
                        consts = ScriptConsts.Read(source, request.ScriptPath, layerA.Policy.Tag);
                    }
                    catch (InvalidOperationException refused)
                    {
                        source = request.Source;
                        scenarioProblem = refused.Message;
                    }
                }
            }
            var scenarioFolder = request.Scenario == null ? null : scenario?.FolderName ?? Scenarios.FolderName(request.Scenario);
            if (scenarioFolder?.Length == 0) scenarioFolder = null;
            // Spec 9: Layer A's run root. One that can't be used blocks the run, whose folder still goes to the default run root.
            BlockReason runRootBlocked = null;
            string runRoot;
            try { runRoot = RepoPaths.RunRoot(request.RepoRoot, layerA.Policy.RunRoot); }
            catch (ArgumentException unusable)
            {
                runRootBlocked = new BlockReason(BlockLayer.A, unusable.Message);
                runRoot = RepoPaths.RunRoot(request.RepoRoot, null);
            }
            using (var folder = RunFolder.Create(request.RepoRoot, runRoot, request.ScriptPath, consts.ScriptName, scenarioFolder, source, consts.Parameters))
            {
                var lines = new List<string>();
                var closed = false;
                // Called from the script's thread and from this one; a Force stop never cuts a line in half. Once the log is closed, a
                // script thread a Force stop could not end writes nothing more (not to the run folder, not to the caller).
                void WriteLine(string line) => Uninterruptible.Run(() =>
                {
                    lock (lines)
                    {
                        if (closed) return;
                        lines.Add(line);
                        folder.AppendLog(line);
                    }
                    request.OnLog?.Invoke(line);
                });

                // Every call the script makes goes through the service wrapper (spec 3): DryRun, classification, writes.
                var cancel = request.Cancel ?? new RunCancel();
                var tracker = new ChangeTracker(consts.TrackChanges, consts.DryRun, folder.AppendTracked);
                // Spec 7.3: a bridge run asks before the first real request of an Approval category.
                var approvals = new ApprovalGate(layerA, cancel, WriteLine, request.Approve, request.OnWaiting, (asked, category) =>
                    new ApprovalRequest(request.ConnectionName, request.Alias, consts.ScriptName, request.ScriptPath, asked, category, consts.DryRun, request.ApprovalTimeout));
                // Spec 6.4: Solution requests go out one at a time per environment, across tabs and runs.
                var publishLock = new PublishLock(request.EnvironmentKey ?? request.WebUrl, consts.ScriptName, cancel, WriteLine, request.OnWaiting);
                ServiceWrapper Wrap(IOrganizationService inner) =>
                    new ServiceWrapper(inner, consts.DryRun, consts.BypassPlugins, consts.BypassFlows, WriteLine, folder.AppendWrite, cancel, tracker, layerA, request.CustomApis, approvals, publishLock);
                var service = request.Service == null ? null : Wrap(request.Service);
                // Spec 6.4: with no service handed over, the run opens its own once the script passed its checks, and disposes it at the end.
                IDisposable own = null;
                ServiceWrapper OpenOwnService()
                {
                    var opened = OwnServices.Open(request.OwnService, WriteLine);
                    if (opened == null) return null;
                    own = opened as IDisposable;
                    return service = Wrap(opened);
                }
                var progress = new StepProgress(request.OnSteps, request.OnCleanup);
                var run = new RunState(folder.RunId, request.Alias, request.Mode, consts.DryRun);
                var files = new OutputFiles(request.RepoRoot, request.CsvSeparator);
                IReadOnlyList<IncludedFile> includes = NoIncludes;
                Outcome outcome;
                try
                {
                    WriteLine(RunHeader.Format(folder.RunId, folder.FullPath, scenario?.Name ?? request.Scenario));
                    if (scenario != null) WriteLine("Scenario: " + scenario.Name + " · " + scenario.Describe());
                    foreach (var fix in layerA.Fixes) WriteLine(fix);
                    // Spec 4.2: the included files are read fresh from disk; once all can be, the run folder keeps a copy of each.
                    var compileErrors = consts.Errors.ToList();
                    var included = runRootBlocked == null ? ScriptIncludes.Read(request.Source, request.ScriptsRoot ?? request.RepoRoot, request.ScriptPath, compileErrors) : NoIncludedSources;
                    if (compileErrors.Count == 0 && included.Count > 0)
                    {
                        foreach (var file in included) folder.CopyIncluded(file);
                        includes = included.Select(i => i.ToResult()).ToList();
                        WriteLine("Included: " + string.Join(", ", included.Select(i => i.Path)));
                    }
                    // An invalid const or @include line ends the run before compiling, listed like a compile error (spec 6.1).
                    Func<Outcome, Outcome> cleanup = null;
                    outcome = runRootBlocked != null ? Outcome.BlockedBy(runRootBlocked)
                        : compileErrors.Count > 0 ? Outcome.CompileError(compileErrors)
                        : scenarioProblem != null ? Outcome.FailedBy(scenarioProblem)
                        : Execute(request, source, consts, included, layerA, service, OpenOwnService, cancel, run, progress, folder.StateFilePath(request.Alias), folder.StateFilePathWithoutAlias, files, WriteLine, out cleanup);
                    if (outcome.Status == RunStatus.Blocked) WriteBlocked(outcome.Blocked, "Blocked: " + outcome.Message, WriteLine);
                    // Spec 6.7: a Cancel the script never reached a safe point for leaves the run as it ended; the log says why.
                    if (outcome.Status == RunStatus.Success && cancel.IsRequested) WriteLine(CancelTooLate);
                    // A Cancel given a reason (the bridge client left) ends the run with that reason rather than "Cancelled by the user".
                    if (outcome.Status == RunStatus.Cancelled && outcome.Message.Length == 0 && cancel.Reason != null)
                    {
                        outcome = outcome.WithMessage(cancel.Reason);
                        WriteLine("Cancelled: " + cancel.Reason);
                    }
                    if (cleanup != null) outcome = cleanup(outcome);
                    // Spec 8.2: the steps' Cancel came during the cleanup (the bridge client left), which went on to its end: a run whose
                    // steps and cleanup passed ends Cancelled with that Cancel's reason.
                    if (cancel.CleanupSpared && outcome.Status == RunStatus.Success && cancel.Reason != null)
                    {
                        WriteLine(cancel.Reason + " The cleanup went on to its end.");
                        WriteLine("Cancelled: " + cancel.Reason);
                        outcome = Outcome.CancelledBy(cancel.Reason);
                    }
                    // Spec 7.2: after the steps and the cleanup, one highlighted line per kind of external send, real or simulated.
                    if (service != null)
                        foreach (var sends in ExternalSendKind.Describe(service.Writes)) WriteLine(ExternalSendKind.Marker + sends);
                    progress.Finish();
                }
                catch (Exception unexpected)
                {
                    // Not the script's fault (the compiler, a log write): the run still ends with its run.json (spec 6.2 step 8).
                    var message = "XrmRun hit an unexpected error. " + unexpected.GetType().Name + ": " + unexpected.Message;
                    outcome = Outcome.Failed(message, new RunError(message, null, RunErrorType.Exception, TypeName(unexpected.GetType())));
                    run.End(RunStatus.Failed);
                    progress.Finish(notify: false);
                }
                finally
                {
                    // Spec 6.4: the service's CallerId goes back to the connected user, so nothing after this run runs as its user.
                    service?.EndRun();
                    if (own != null) OwnServices.DisposeOnceFree(own, cancel);
                }
                cancel.End();
                List<string> log;
                lock (lines)
                {
                    closed = true;
                    log = lines.ToList();
                }
                var result = new RunResult(outcome.Status, request.Alias, outcome.Message, log, outcome.Errors, outcome.CompileErrors,
                    timer.ElapsedMilliseconds, folder.RunId, folder.FullPath, consts.DryRun, service?.Writes ?? new WriteRecord[0], outcome.Blocked, progress.Steps, run.LastCheckpoint, progress.Cleanup, files.Files,
                    includes, scenario?.Name ?? request.Scenario);
                result.SetRunJson(folder.WriteResult(result, request.ConnectionName, layerA.Policy.Tag, run.Mode));
                return result;
            }
        }

        /// <summary>
        /// Spec 6.1: parses the source's consts and steps, checks the const grammar, compiles it, checks that its TargetEnv names
        /// the request's alias and, for the bridge, runs the code guard (spec 7.6) unless Layer A's "Unrestricted code" is on. The
        /// script is never loaded, so none of its code runs, and nothing is sent to Dataverse. Never throws for a script problem.
        /// </summary>
        public static ValidateResult Validate(ValidateRequest request)
        {
            var policy = (request.Policy ?? LayerAPolicy.Defaults(EnvironmentTag.Other)).Enforced(out _);
            var consts = ScriptConsts.Read(request.Source, request.ScriptPath, policy.Tag);
            var name = consts.ScriptName;
            var lineErrors = consts.Errors.ToList();
            var included = ScriptIncludes.Read(request.Source, request.ScriptsRoot ?? request.RepoRoot, request.ScriptPath, lineErrors);
            if (lineErrors.Count > 0) return ValidateResult.CompileError(request, name, lineErrors);
            var includes = included.Select(i => i.ToResult()).ToList();
            var build = ScriptCompiler.Build(request.Source, included, out var compileErrors);
            if (build == null) return ValidateResult.CompileError(request, name, compileErrors, includes);
            // Spec 4.6: every scenario was checked with the consts; a scenario changes literals only, so the file's compile stands for all.
            var scenarios = consts.Scenarios.Select(s => s.Name).ToList();
            if (!build.HasScriptClass) return ValidateResult.Failed(request, name, NoScriptClass, includes).WithScenarios(scenarios);
            var steps = build.Steps.Select(s => new StepResult(s.Number, s.Title, StepStatus.Pending)).ToList();
            if (steps.Count == 0)
            {
                if (!build.HasRunMethod) return ValidateResult.Failed(request, name, NoRunMethod, includes).WithScenarios(scenarios);
                steps.Add(ScriptSteps.RunStep);
            }
            // The run's order: TargetEnv, the code guard (bridge), then the host consts against the Layer A switches of the mode.
            var blocked = TargetEnvRule.Check(consts.TargetEnv, request.Alias);
            if (blocked == null && request.Mode == RunMode.Bridge && !policy.UnrestrictedCodeViaBridge)
                blocked = CodeGuard.Check(build.Compilation, request.ConnectionName, request.Alias);
            if (blocked == null)
                blocked = new LayerACheck(policy, request.Mode, request.ConnectionName, request.Alias).CheckSwitches(consts.BypassPlugins, consts.BypassFlows, consts.RunAs);
            return (blocked != null ? ValidateResult.BlockedBy(request, name, blocked, includes) : ValidateResult.Valid(request, name, consts.All.Count, steps, includes)).WithScenarios(scenarios);
        }

        /// <summary>
        /// The source's scenarios (spec 4.6), in file order, for the Params tab's Scenario list: the valid ones only. Reads the syntax
        /// only, like <see cref="ReadSteps"/>; validate and run report the broken ones.
        /// </summary>
        public static IReadOnlyList<ScriptScenario> ReadScenarios(string source) => ScriptConsts.Read(source ?? string.Empty, null, EnvironmentTag.Other).Scenarios;

        /// <summary>
        /// Runs every scenario of the script in turn (spec 4.6, ADR-0006): one full run each, with its own run folder, cleanup and
        /// state, in file order. The file's own values are not one of them. Every scenario is checked first, with the consts, the
        /// <c>@include</c> lines and the compile: an error there runs nothing (CompileError). A Failed run lets the series go on; a
        /// Blocked, Cancelled or CompileError one stops it. The Prod confirmation is asked once, at the first run that needs it, and
        /// its answer stands for the others. Never throws for a script problem.
        /// </summary>
        /// <param name="request">The first run's request; its <see cref="RunRequest.Scenario"/> must be null.</param>
        /// <param name="next">
        /// The request of each later run, made when it starts (a <see cref="RunCancel"/> serves one run, so each needs its own); its
        /// scenario and Prod confirmation are set here. Null, or a null answer: <paramref name="request"/> with a new Cancel.
        /// </param>
        public static SeriesResult RunSeries(RunRequest request, Func<RunRequest> next = null)
        {
            if (request.Scenario != null) throw new ArgumentException("A series runs every scenario: leave the request's Scenario null.", nameof(request));
            var validate = Validate(new ValidateRequest(request.Source, request.Mode)
            {
                Alias = request.Alias, ConnectionName = request.ConnectionName, Policy = request.Policy, RepoRoot = request.RepoRoot, ScriptsRoot = request.ScriptsRoot, ScriptPath = request.ScriptPath
            });
            SeriesResult Said(SeriesResult said)
            {
                foreach (var line in said.Log) request.OnLog?.Invoke(line);
                return said;
            }
            if (validate.Status == ValidateStatus.CompileError) return Said(SeriesResult.CompileError(request, validate.ScriptName, validate.CompileErrors));
            var scenarios = ScriptConsts.Read(request.Source, request.ScriptPath, EnvironmentTag.Other).Scenarios;
            if (scenarios.Count == 0) return Said(SeriesResult.Refused(request, validate.ScriptName, NoScenarios));

            // Asked once for the series: the answer typed stands for every later run that needs it.
            var ask = request.ConfirmProd;
            var asked = false;
            string typed = null;
            Func<ProdConfirmation, string> confirmOnce = ask == null ? (Func<ProdConfirmation, string>)null : confirmation =>
            {
                if (!asked)
                {
                    typed = ask(confirmation);
                    asked = true;
                }
                return typed;
            };

            var runs = new List<SeriesRun>();
            for (var i = 0; i < scenarios.Count; i++)
            {
                var run = i == 0 ? request : next?.Invoke() ?? request.WithCancel(new RunCancel());
                run.Scenario = scenarios[i].Name;
                run.ConfirmProd = confirmOnce;
                var result = Run(run);
                runs.Add(new SeriesRun(scenarios[i].Name, result));
                if (ScenarioSeries.Stops(result.Status)) break;
            }
            return Said(SeriesResult.Ran(request, validate.ScriptName, runs));
        }

        /// <summary>Why a series of a script without scenarios runs nothing.</summary>
        public const string NoScenarios = "This script has no scenarios.";
        /// <summary>
        /// A bridge validate (spec 6.1, 8.2): reads the script <paramref name="path"/> from disk (never an editor buffer) and
        /// validates it for the bridge, streaming its log lines through <paramref name="log"/>.
        /// </summary>
        /// <param name="alias">The bridge's alias, which the script's TargetEnv must name.</param>
        /// <param name="policy">The connection's Layer A policy: its "Unrestricted code" switch turns the guard off.</param>
        /// <returns>The run.json-like result the bridge's result line carries; a Failed one when the file can't be read.</returns>
        public static string ValidateFile(string path, string alias, string connectionName, LayerAPolicy policy, string repoRoot, Action<string> log) =>
            ValidateFile(path, alias, connectionName, policy, repoRoot, null, log, out _);

        /// <summary><see cref="ValidateFile(string, string, string, LayerAPolicy, string, Action{string})"/>, with the summary XrmRun's log shows.</summary>
        /// <param name="scriptsRoot">The scripts folder the script's @include paths are relative to (spec 4.2); null for the repo root.</param>
        /// <param name="summary">The outcome in one line (<c>Valid: 1 const, 2 steps</c>), or why the file could not be read.</param>
        public static string ValidateFile(string path, string alias, string connectionName, LayerAPolicy policy, string repoRoot, string scriptsRoot, Action<string> log, out string summary)
        {
            var source = ReadBridgeFile(path, alias, out var refusal, out summary);
            if (source == null) return refusal;
            var result = Validate(new ValidateRequest(source, RunMode.Bridge)
            {
                Alias = alias, ConnectionName = connectionName, Policy = policy, RepoRoot = repoRoot, ScriptsRoot = scriptsRoot, ScriptPath = path
            });
            foreach (var line in result.Log) log?.Invoke(line);
            summary = result.Summary;
            return result.ToJson();
        }

        /// <summary>
        /// The script a bridge request names, read from disk (spec 6.2 step 1, 10.4: never an editor buffer).
        /// </summary>
        /// <param name="alias">The bridge's alias, for the refusal.</param>
        /// <param name="refusal">When the file can't be read: the Failed result its result line carries (spec 8.2); else null.</param>
        /// <param name="problem">When the file can't be read: why, in one line; else null.</param>
        /// <returns>The source; null when the file can't be read.</returns>
        public static string ReadBridgeFile(string path, string alias, out string refusal, out string problem)
        {
            refusal = problem = null;
            try { return ScriptFile.Read(path, out _); }
            catch (Exception unreadable) when (unreadable is IOException || unreadable is UnauthorizedAccessException || unreadable is NotSupportedException || unreadable is System.Security.SecurityException
                || unreadable is ArgumentException)
            {
                problem = "XrmRun can't read the script " + path + ": " + unreadable.Message;
                refusal = BridgeResponse.RefusedResult(alias, path, problem);
                return null;
            }
        }

        static readonly IncludedFile[] NoIncludes = new IncludedFile[0];
        static readonly IncludedSource[] NoIncludedSources = new IncludedSource[0];

        const string NoScriptClass = "The script has no public class that implements IScript.";
        const string NoRunMethod = "The script has no public void Run(Ctx ctx) method.";

        /// <summary>
        /// The steps a source declares, all Pending, for the Steps tab before a run (spec 10.5). Reads the syntax only, so it is
        /// quick and works on a buffer that does not compile; the run checks the step rules.
        /// </summary>
        public static IReadOnlyList<StepResult> ReadSteps(string source) => ScriptSteps.Read(source);

        /// <summary>
        /// The source's [Cleanup] method, Pending, with its Cleanup const (an invalid one reads as the default, Never on a
        /// Prod-tagged connection), for the Steps tab before a run (spec 10.5); null when it has none. Reads the syntax only, like
        /// <see cref="ReadSteps"/>.
        /// </summary>
        /// <param name="tag">The environment tag of the tab's connection.</param>
        public static CleanupResult ReadCleanup(string source, EnvironmentTag tag) =>
            ScriptSteps.ReadHasCleanup(source) ? new CleanupResult(ScriptConsts.Read(source ?? string.Empty, null, tag).Cleanup, StepStatus.Pending) : null;

        /// <summary>
        /// The source's const lines for the Params tab (spec 10.5): the valid ones, host consts first, and the ones that break the
        /// grammar. Reads the syntax only, like <see cref="ReadSteps"/>.
        /// </summary>
        public static ConstListing ReadConsts(string source)
        {
            var (consts, errors) = ConstParser.Parse(source ?? string.Empty);
            return new ConstListing(consts.OrderBy(c => c.Tag).ToList(), errors);
        }

        /// <summary>
        /// A side pane edit (spec 10.5): the source with the literal of the const <paramref name="name"/> set to
        /// <paramref name="value"/> (a bool, an int or a string) and nothing else changed, or why the value is refused.
        /// </summary>
        public static ConstRewrite RewriteConst(string source, string name, object value) => ConstRewrite.Of(source, name, value);

        /// <summary>
        /// The TargetEnv mismatch bar's fix (spec 7.7): the TargetEnv literal set to <paramref name="alias"/> (without its surrounding
        /// spaces), by the side pane's rewrite rules.
        /// </summary>
        public static ConstRewrite FixTargetEnv(string source, string alias) => ConstRewrite.Of(source, HostConsts.TargetEnv, alias?.Trim() ?? string.Empty);

        /// <summary>
        /// The connection's enabled systemusers for the user picker (spec 10.6): one read, sent straight to
        /// <paramref name="service"/> (it is no run). Call it off the UI thread.
        /// </summary>
        public static UserDirectory LoadUsers(IOrganizationService service) => UserDirectory.Load(service);

        /// <summary>
        /// The message names in the connection's sdkmessage table, for the Settings window's SDK messages list (spec 7.2): one read,
        /// sent straight to <paramref name="service"/> (a UI read, not gated by Layer A, like the customapi list). The table also holds
        /// the connection's Custom APIs and the messages the tool lists; <see cref="SdkMessageList"/> keeps the others. Call it off the
        /// UI thread; throws what the service throws.
        /// </summary>
        public static IReadOnlyList<string> ReadSdkMessages(IOrganizationService service) => SdkMessageTable.Read(service);

        /// <summary>
        /// The links of a log line for the log pane (spec 10.8): its http and https URLs (record links), and its repo paths that
        /// exist under <paramref name="repoRoot"/>, a junction leading out of it excluded. No repo path is a link without a repo root.
        /// </summary>
        public static IReadOnlyList<LogLinkTarget> FindLogLinks(string repoRoot, string line) => LogLinkTarget.Find(repoRoot, line);

        /// <summary>
        /// The Explorer's tree (spec 10.3): the scripts under <paramref name="folder"/>, hidden folders left out; null when the folder
        /// does not exist. A subfolder that can't be read, or a junction or link, is left out. Reads the disk, so off the UI thread.
        /// </summary>
        public static ScriptTree ReadScriptTree(string folder) => ScriptFolder.Read(folder);

        /// <summary>
        /// Spec 8.3: removes the download mark (Zone.Identifier) from the files under <paramref name="cliFolder"/>, the tool's own cli
        /// folder, so PowerShell runs the agent CLI under the snippet's -ExecutionPolicy RemoteSigned. Deletes only the mark, only
        /// where it is. Reads the disk, so off the UI thread.
        /// </summary>
        public static DownloadMarkResult RemoveDownloadMarks(string cliFolder) => DownloadMark.RemoveUnder(cliFolder);

        /// <summary>True when the file carries the download mark (the self-test checks the cli folder lost it).</summary>
        public static bool HasDownloadMark(string file) => DownloadMark.Has(file);

        /// <summary>
        /// The script New writes to <paramref name="path"/> (spec 10.4): the standard @host block aimed at <paramref name="targetEnv"/>
        /// (the Settings window's TargetEnv of a new script), one [Step], an empty [Cleanup]; ScriptName and the class are named after
        /// the file.
        /// </summary>
        public static string NewScript(string path, string targetEnv) => ScriptTemplate.For(path, targetEnv);

        /// <summary>
        /// Why New or Save As can't put a script at <paramref name="path"/>, or null when it can: a .cs file inside the repo folder,
        /// outside .xrmrun and .git. Reads the disk (junctions are followed).
        /// </summary>
        /// <param name="mustBeNew">True for New, which never writes over a file: one that exists is refused. Save As may.</param>
        public static string CheckScriptPath(string repoRoot, string path, bool mustBeNew = false) => ScriptTemplate.Check(repoRoot, path, mustBeNew);

        /// <summary>
        /// The file New suggests (spec 10.4): in the folder of <paramref name="shownFile"/> (the shown tab's file) when it is inside the
        /// repo folder, else in <paramref name="scriptsFolder"/> (the repo folder when null); a name not taken there yet (NewScript.cs,
        /// NewScript2.cs...). Reads the disk.
        /// </summary>
        public static string SuggestNewScriptPath(string repoRoot, string scriptsFolder, string shownFile) => ScriptTemplate.SuggestNew(repoRoot, scriptsFolder, shownFile);

        /// <summary>
        /// The file Save As suggests (spec 10.4): the tab's own <paramref name="file"/> when it is inside the repo folder, else what New
        /// would suggest. Reads the disk.
        /// </summary>
        public static string SuggestSaveAsPath(string repoRoot, string scriptsFolder, string file, string shownFile) => ScriptTemplate.SuggestSaveAs(repoRoot, scriptsFolder, file, shownFile);

        /// <summary>
        /// The source a Save As from <paramref name="oldPath"/> (null for a buffer never saved) to <paramref name="newPath"/> writes: a
        /// ScriptName const that held the old file name takes the new one; anything else stays.
        /// </summary>
        public static string FollowScriptName(string source, string oldPath, string newPath) => ScriptTemplate.FollowScriptName(source, oldPath, newPath);

        /// <summary>
        /// Why a run would refuse <paramref name="runRoot"/> as Layer A's run root under <paramref name="repoRoot"/> (spec 9), for the
        /// Policy tab before it stores one; null when it can be used. Empty is the default run root.
        /// </summary>
        public static string CheckRunRoot(string repoRoot, string runRoot)
        {
            try
            {
                RepoPaths.RunRoot(repoRoot, runRoot);
                return null;
            }
            catch (ArgumentException unusable) { return unusable.Message; }
        }

        /// <summary>
        /// Deletes the script's state file (the Steps tab's Reset state, spec 10.5), so its next run starts with an empty
        /// <c>ctx.State</c>. The script is found the way a run finds it: its ScriptName const, else its file name, under the run root
        /// of <paramref name="policy"/> (spec 9). Each alias and scenario has its own state file (spec 6.3): only the one of
        /// <paramref name="alias"/> and <paramref name="scenario"/> goes, with the file of the same scenario saved before state was kept
        /// per alias (no run reads that one).
        /// </summary>
        /// <param name="alias">The tab's connection alias; empty when it has none (then only the older file goes).</param>
        /// <param name="policy">The connection's Layer A policy; null for the default run root.</param>
        /// <param name="scenario">The scenario whose state goes; null for the file's own values.</param>
        /// <returns>The files deleted; empty when there was none.</returns>
        /// <exception cref="ArgumentException">The policy's run root can't be used; the message says why.</exception>
        public static IReadOnlyList<string> ResetState(string repoRoot, string source, string scriptPath, string alias, LayerAPolicy policy = null, string scenario = null)
        {
            var runRoot = RepoPaths.RunRoot(repoRoot, policy?.Enforced(out _).RunRoot);
            var folderName = scenario == null ? null : Scenarios.FolderName(scenario);
            if (folderName?.Length == 0) return new string[0];
            var scriptName = ScriptConsts.Read(source ?? string.Empty, scriptPath, EnvironmentTag.Other).ScriptName;
            var paths = new List<string>();
            if (!string.IsNullOrWhiteSpace(alias)) paths.Add(RunFolder.StatePath(runRoot, scriptName, alias, folderName));
            paths.Add(RunFolder.StatePathWithoutAlias(runRoot, scriptName, folderName));
            var deleted = paths.Where(File.Exists).ToList();
            foreach (var path in deleted) File.Delete(path);
            return deleted;
        }

        /// <summary>
        /// The ScriptName a run of the script would use (spec 4.3, 9): its ScriptName const, else its file name, else Untitled,
        /// sanitised. Names its run folders. Reads <paramref name="consts"/> (from <see cref="ReadConsts"/>; null before any read).
        /// </summary>
        /// <param name="scriptPath">The script file; null for a buffer never saved.</param>
        public static string ScriptName(ConstListing consts, string scriptPath) =>
            (string)HostConsts.Resolve(consts?.Consts ?? new ScriptConst[0], scriptPath, EnvironmentTag.Other)[HostConsts.ScriptName];

        /// <summary>
        /// The run history of the script named <paramref name="scriptName"/> (spec 10.3): its run folders under the run root of
        /// <paramref name="policy"/>, newest first, the first <paramref name="limit"/> read from their run.json (a run.json missing or
        /// unreadable is listed as such). Never throws for what it finds on disk: an empty history says why. Reads the disk, so off
        /// the UI thread.
        /// </summary>
        /// <param name="policy">The connection's Layer A policy; null for the default run root.</param>
        /// <param name="alias">
        /// The tab's alias (spec 10.3): only the runs whose run.json names it (ignoring case) are listed, with those whose alias isn't
        /// known (a run still going, a run.json that can't be read); <see cref="RunHistory.OtherEnvironments"/> counts the others.
        /// Null lists every run and counts nothing.
        /// </param>
        /// <param name="allEnvironments">The history's All environments box: the other aliases' runs are listed too (still counted).</param>
        public static RunHistory ReadRunHistory(string repoRoot, string scriptName, LayerAPolicy policy, int limit = RunHistory.PageSize, string alias = null, bool allEnvironments = false) =>
            RunHistoryReader.Read(repoRoot, scriptName, policy, limit, alias, allEnvironments);

        /// <summary>
        /// A past run's log (spec 10.3): the last <paramref name="maxLines"/> lines of its log.txt, read while a run may still write
        /// it; <paramref name="total"/> is how many lines it has. Off the UI thread.
        /// </summary>
        /// <exception cref="IOException">log.txt can't be read (also <see cref="UnauthorizedAccessException"/>).</exception>
        public static IReadOnlyList<string> ReadRunLog(string runFolder, int maxLines, out int total) => RunHistoryReader.ReadLog(runFolder, maxLines, out total);

        /// <summary>Compiles the script and runs its steps.</summary>
        /// <param name="service">The wrapper over the service handed over; null when none was.</param>
        /// <param name="openOwnService">Opens the run's own service and wraps it (spec 6.4), when none was handed over; null when it can't.</param>
        /// <param name="cleanup">What runs the script's [Cleanup] method once the steps' outcome is logged; null when there is none to run.</param>
        /// <param name="source">The source that runs: the request's, with the scenario's values when it names one (spec 4.6).</param>
        static Outcome Execute(RunRequest request, string source, ScriptConsts consts, IReadOnlyList<IncludedSource> included, LayerACheck layerA, ServiceWrapper service, Func<ServiceWrapper> openOwnService,
            RunCancel cancel, RunState run, StepProgress progress, string statePath, string stateWithoutAlias, OutputFiles files, Action<string> writeLine, out Func<Outcome, Outcome> cleanup)
        {
            cleanup = null;
            var build = ScriptCompiler.Build(source, included, out var compileErrors);
            if (build == null) return Outcome.CompileError(compileErrors);
            if (!build.HasScriptClass) return Outcome.FailedBy(NoScriptClass);
            // Spec 4.4: a script without [Step] but with Run(Ctx ctx) is one step.
            if (build.Steps.Count == 0 && !build.HasRunMethod) return Outcome.FailedBy(NoRunMethod);
            var declared = build.Steps.Count == 0 ? new[] { ScriptSteps.RunStep } : build.Steps.Select(s => new StepResult(s.Number, s.Title, StepStatus.Pending)).ToArray();
            progress.Start(declared, build.CleanupMethodName == null ? null : new CleanupResult(consts.Cleanup, StepStatus.Pending));

            // Spec 7.6: a bridge run's code passes the code guard before it loads, so none of a refused script's code ever runs. The
            // TargetEnv check comes first, as a bridge validate does it.
            if (request.Mode == RunMode.Bridge && !layerA.Policy.UnrestrictedCodeViaBridge)
            {
                var guarded = TargetEnvRule.Check(consts.TargetEnv, request.Alias) ?? CodeGuard.Check(build.Compilation, request.ConnectionName, request.Alias);
                if (guarded != null) return Outcome.BlockedBy(guarded);
            }

            var script = build.Load();
            var type = script.ScriptType;
            var steps = script.Steps.Select(s => new PlannedStep(s.Number, s.Title, StepMethod(type, s.MethodName))).ToList();
            if (steps.Count == 0) steps.Add(new PlannedStep(ScriptSteps.RunStep.Number, ScriptSteps.RunStep.Title, StepMethod(type, "Run")));
            var cleanupMethod = script.CleanupMethodName == null ? null : StepMethod(type, script.CleanupMethodName);

            if (service == null && request.OwnService == null) return Outcome.FailedBy(request.NoServiceReason);
            // Spec 6.2 step 4: after compiling, before the steps and any call the script makes.
            var blocked = TargetEnvRule.Check(consts.TargetEnv, request.Alias)
                // Spec 7.1: a host const outside Layer A blocks the run before any call; it is never lowered.
                ?? layerA.CheckSwitches(consts.BypassPlugins, consts.BypassFlows, consts.RunAs);
            if (blocked != null) return Outcome.BlockedBy(blocked);
            // Spec 6.4: the run's own service, opened only for a run that passed its checks.
            if (service == null) service = openOwnService();
            if (service == null) return Outcome.FailedBy(request.NoServiceReason);

            if (request.Step is int only)
            {
                // Spec 6.2 step 6: one step only (the step's Run button, --step N); the others stay Skipped.
                if (steps.All(s => s.Number != only))
                    return Outcome.FailedBy("The script has no step " + only + ". Its steps are " + string.Join(", ", steps.Select(s => s.Number)) + ".");
                steps = steps.Where(s => s.Number == only).ToList();
            }

            // Spec 6.2 step 5: real writes in a manual run on Prod wait for the environment name, typed; anything else refuses the run.
            // A bridge run is never asked (spec 10.7): the Bridge column already says what it may write.
            ProdConfirmation Confirmation(CustomApiList apis) =>
                ProdConfirmation.For(request.Policy, request.Mode, consts.DryRun, request.ConnectionName, request.WebUrl, request.Alias, consts.ScriptName, apis);
            // The Custom API list (for the overrides the summary counts) is read only when the run needs the confirmation.
            var confirmation = Confirmation(null);
            if (confirmation != null) confirmation = Confirmation(KnownApis(request.CustomApis));
            if (confirmation != null)
            {
                var typed = request.ConfirmProd?.Invoke(confirmation);
                if (!confirmation.Accepts(typed))
                {
                    writeLine(ProdConfirmation.RefusedReason + ": " + (request.ConfirmProd == null ? "there was no one to ask." : typed == null ? "cancelled." : "the name typed is not " + confirmation.ExpectedName + "."));
                    return Outcome.CancelledBy(ProdConfirmation.RefusedReason);
                }
                writeLine("Prod confirmation given: real writes on " + confirmation.ExpectedName + ".");
            }

            // Spec 4.3: RunAs names its user before step 1; an unknown or disabled one fails the run before the script's first request.
            var impersonation = new Impersonation(service, layerA, writeLine);
            var runAsProblem = StartRunAs(impersonation, consts.RunAs, service, cancel);
            if (runAsProblem != null) return runAsProblem;

            // Spec 6.3: the state is loaded before the first step and saved after each one, whatever its outcome. It is the run's
            // alias's own: a file written before state was kept per alias is never read (it may hold another environment's ids).
            if (File.Exists(stateWithoutAlias)) writeLine(string.Format(OldStateFileNote, stateWithoutAlias));
            Dictionary<string, object> state;
            try { state = StateFile.Load(statePath); }
            catch (StateException unreadable) { return Outcome.FailedBy(unreadable.Message); }
            var context = new RunContext(service, writeLine, run, state, cancel, files, request.WebUrl, impersonation, new CheckRecorder(progress, writeLine));

            // The script's code (its constructor, its steps) runs on a thread of its own, which a Force stop aborts.
            object instance = null;
            Outcome RunSteps()
            {
                try { instance = Activator.CreateInstance(type); }
                catch (Exception thrown) { return FailedByException(thrown, null); }
                foreach (var step in steps)
                {
                    // Spec 6.7: between steps is a safe point; this step and the ones after it stay Skipped.
                    if (cancel.IsRequested)
                    {
                        run.End(RunStatus.Cancelled);
                        return Outcome.Cancelled;
                    }
                    progress.Set(step.Number, StepStatus.Running);
                    if (script.Steps.Count > 0) writeLine("Step " + step.Number + " · " + step.Title);
                    var outcome = RunStep(step, instance, context, service, cancel);
                    Uninterruptible.Run(() => outcome = SaveState(statePath, state, step.Number, outcome, writeLine));
                    progress.Set(step.Number, StepStatusOf(outcome.Status));
                    // Spec 6.2 step 6: the first failure, block or cancel ends the run; the steps after it stay Skipped.
                    if (outcome.Status != RunStatus.Success)
                    {
                        run.End(outcome.Status);
                        return outcome;
                    }
                    run.Complete(step.Number);
                }
                return Outcome.Success;
            }
            var outcome = ScriptThread.Run(RunSteps, cancel, out var ended);
            // Spec 6.7: a script a Force stop could not end keeps its context, whose service refuses every request from now on (before
            // anything else is logged); the rest of the run uses a context of its own.
            var after = ended ? context : context.HandOver();
            outcome = outcome ?? ForceStopped(ended, run, progress, state, statePath, writeLine);
            // Spec 6.2 step 7: once the script's object exists, its cleanup comes after the steps, whatever their status (a run that
            // never got that far never ran script code to clean up after).
            if (cleanupMethod != null && instance != null)
            {
                var plan = new CleanupPlan(new PlannedStep(0, "Cleanup", cleanupMethod, cleanup: true), consts.Cleanup, instance, ended);
                cleanup = steps => RunCleanup(plan, steps, after, cancel, progress, state, statePath, writeLine);
            }
            return outcome;
        }

        // The connection's Custom APIs for the Prod confirmation, read now if never read (a UI read, spec 7.3); null when unknown.
        static CustomApiList KnownApis(CustomApiCache cache)
        {
            if (cache == null) return null;
            try { return cache.Get(); }
            catch (FaultException<OrganizationServiceFault>) { return null; }
            catch (TimeoutException) { return null; }
            catch (CommunicationException) { return null; }
        }

        // The RunAs lookup is a read like the script's: a Layer A block, a Cancel or Dataverse's refusal ends the run as they would.
        static Outcome StartRunAs(Impersonation impersonation, string runAs, ServiceWrapper service, RunCancel cancel)
        {
            try
            {
                var problem = impersonation.StartRunAs(runAs);
                return problem == null ? null : Outcome.FailedBy(problem);
            }
            catch (RunBlockedException) { return Outcome.BlockedBy(service.Blocked); }
            catch (RunCancelledException) when (cancel.IsRequested) { return Outcome.Cancelled; }
            catch (FaultException<OrganizationServiceFault> fault) { return FailedByException(fault, null); }
        }

        sealed class CleanupPlan
        {
            public CleanupPlan(PlannedStep method, CleanupMode mode, object instance, bool stepsEnded)
            {
                Method = method;
                Mode = mode;
                Instance = instance;
                StepsEnded = stepsEnded;
            }

            public PlannedStep Method { get; }
            public CleanupMode Mode { get; }
            public object Instance { get; }
            /// <summary>False when the steps' thread survived a Force stop and still runs.</summary>
            public bool StepsEnded { get; }
        }

        // Spec 4.3, 6.2 step 7, 6.7: the cleanup runs per the Cleanup const, on a script thread of its own, with a Cancel of its own,
        // and ctx.State is saved after it as after a step. Spec 6.8: the run is Success only if the cleanup passed too; any other
        // status stays what the steps made it, and the cleanup's problem is logged and added to the errors. Beside a script that
        // survived a Force stop, the cleanup runs on its context's own service wrapper and state.json is not saved after it.
        static Outcome RunCleanup(CleanupPlan plan, Outcome steps, RunContext context, RunCancel cancel, StepProgress progress,
            Dictionary<string, object> state, string statePath, Action<string> writeLine)
        {
            var skipped = plan.Mode == CleanupMode.Never ? "Cleanup = Never"
                : plan.Mode == CleanupMode.OnSuccess && steps.Status != RunStatus.Success ? "Cleanup = OnSuccess and the run is " + steps.Status
                : null;
            if (skipped != null)
            {
                writeLine("Cleanup skipped: " + skipped + ".");
                progress.SetCleanup(StepStatus.Skipped);
                return steps;
            }
            var service = context.Wrapper;
            cancel.BeginCleanup();
            service.BeginCleanup();
            if (!plan.StepsEnded)
            {
                progress.SetCleanupBesideSurvivingScript();
                writeLine(BesideSurvivingScriptWarning);
            }
            progress.SetCleanup(StepStatus.Running);
            writeLine("Cleanup · run " + steps.Status);
            Outcome Clean()
            {
                var ended = RunStep(plan.Method, plan.Instance, context, service, cancel);
                if (plan.StepsEnded) Uninterruptible.Run(() => ended = SaveState(statePath, state, null, ended, writeLine, cleanup: true));
                return ended;
            }
            var cleanup = ScriptThread.Run(Clean, cancel, out var cleanupEnded) ?? CleanupForceStopped(cleanupEnded, plan.StepsEnded, state, statePath, writeLine);
            progress.SetCleanup(StepStatusOf(cleanup.Status));
            if (cleanup.Status == RunStatus.Success)
            {
                if (cancel.IsRequested) writeLine(CancelTooLate);
                return steps;
            }
            var verb = cleanup.Status == RunStatus.Blocked ? "blocked" : cleanup.Status == RunStatus.Cancelled ? "cancelled" : "failed";
            var line = "Cleanup " + verb + (cleanup.Message.Length == 0 ? "." : ": " + cleanup.Message);
            writeLine(line);
            if (cleanup.Blocked?.Details != null) foreach (var detail in cleanup.Blocked.Details) writeLine(detail);
            return steps.Status == RunStatus.Success ? cleanup.WithMessage(line) : steps.WithErrors(cleanup.Errors);
        }

        // Spec 6.7: a Force stop during the cleanup. ctx.State is saved as the cleanup left it, unless its thread still runs or the
        // steps' one does (<paramref name="stepsEnded"/> false).
        static Outcome CleanupForceStopped(bool ended, bool stepsEnded, Dictionary<string, object> state, string statePath, Action<string> writeLine)
        {
            writeLine("Force stop in the cleanup. " + ForceStopWarning);
            if (!ended) writeLine(DidNotStop);
            else if (stepsEnded)
            {
                try { return SaveState(statePath, state, null, Outcome.ForceStopped, writeLine, cleanup: true); }
                catch (Exception unsaved) { writeLine("ctx.State was not saved after the Force stop: " + unsaved.Message); }
            }
            return Outcome.ForceStopped;
        }

        // Spec 6.7: the script's thread was aborted. The step it was in ends Cancelled, and ctx.State is saved as the step left it,
        // unless the thread is still running and may still change it.
        static Outcome ForceStopped(bool ended, RunState run, StepProgress progress, Dictionary<string, object> state, string statePath, Action<string> writeLine)
        {
            var step = progress.Steps.FirstOrDefault(s => s.Status == StepStatus.Running)?.Number;
            var outcome = Outcome.ForceStopped;
            writeLine("Force stop" + (step == null ? "" : " in step " + step) + ". " + ForceStopWarning);
            if (!ended) writeLine(DidNotStop);
            else if (step is int number)
            {
                try { outcome = SaveState(statePath, state, number, outcome, writeLine); }
                // The abort may have left ctx.State half changed: keep the previous state.json and say so.
                catch (Exception unsaved) { writeLine("ctx.State was not saved after the Force stop: " + unsaved.Message); }
            }
            if (step is int running) progress.Set(running, StepStatus.Cancelled);
            run.End(RunStatus.Cancelled);
            return outcome;
        }

        // A block's own lines (spec 7.3 for Layer A), else the one line given.
        static void WriteBlocked(BlockReason reason, string line, Action<string> writeLine)
        {
            if (reason?.Details == null) writeLine(line);
            else foreach (var detail in reason.Details) writeLine(detail);
        }

        const string CancelTooLate = "Cancel came too late: the script had passed its last safe point and finished.";
        const string ForceStopWarning = "The script may have stopped in the middle of a write: check the records it was changing.";
        internal const string OldStateFileNote = "Not read: {0} was saved before XrmRun kept state per alias, so it may hold another environment's values. Reset state or delete the file to remove it.";
        const string DidNotStop ="The script did not stop (it was in a finally block or outside .NET). It goes on in the background until it ends; state.json was not saved.";
        // Spec 6.7: the remaining risk of a cleanup beside a surviving script, said before it starts.
        const string BesideSurvivingScriptWarning ="Cleanup runs while the stopped script is still running: that script can send no more requests, but the two share "
            + "the script's fields and ctx.State, so state.json is not saved after the cleanup.";

        static MethodInfo StepMethod(Type type, string name) =>
            type.GetMethod(name, BindingFlags.Public | BindingFlags.Instance, null, new[] { typeof(Ctx) }, null);

        static Outcome RunStep(PlannedStep step, object instance, RunContext context, ServiceWrapper service, RunCancel cancel)
        {
            // A block or a cancel the script caught still ends the run Blocked or Cancelled.
            Outcome StoppedBy() => service.Blocked != null ? Outcome.BlockedBy(service.Blocked) : cancel.Reached ? Outcome.Cancelled : null;
            var number = step.Cleanup ? (int?)null : step.Number;
            if (step.Cleanup) context.Checks.BeginCleanup();
            else context.Checks.BeginStep(step.Number);
            try
            {
                step.Method.Invoke(instance, new object[] { context });
                // Spec 5: a step whose checks failed ends Failed at its end; a block or a cancel still wins.
                var failedChecks = context.Checks.End();
                return StoppedBy() ?? (failedChecks == null ? Outcome.Success : Outcome.Failed(failedChecks, new RunError(failedChecks, number, RunErrorType.Fail, null, step.Cleanup)));
            }
            catch (Exception thrown)
            {
                // An exception or ctx.Fail after a failed check gives the reason; the checks stay listed.
                context.Checks.End();
                return StoppedBy() ?? FailedByException(thrown, number, step.Cleanup);
            }
        }

        // Saves the state after a step. The values the next step sees are those a later run will read back. A value that can't be
        // saved fails a step that succeeded, and state.json keeps what the step before saved; after a failed or blocked step it is
        // logged and added to the run's errors.
        static Outcome SaveState(string path, Dictionary<string, object> state, int? step, Outcome outcome, Action<string> writeLine, bool cleanup = false)
        {
            try
            {
                var saved = StateFile.Save(path, state);
                state.Clear();
                foreach (var entry in saved) state.Add(entry.Key, entry.Value);
                return outcome;
            }
            catch (StateException unsaved)
            {
                var error = new RunError(unsaved.Message, step, RunErrorType.Fail, null, cleanup);
                if (outcome.Status == RunStatus.Success) return Outcome.Failed(unsaved.Message, error);
                writeLine(unsaved.Message);
                return outcome.WithError(error);
            }
        }

        static Outcome FailedByException(Exception thrown, int? step, bool cleanup = false)
        {
            var error = (thrown as TargetInvocationException)?.InnerException ?? thrown;
            if (error is ScriptFailedException) return Outcome.Failed(error.Message, new RunError(error.Message, step, RunErrorType.Fail, null, cleanup));
            var errorType = error is FaultException<OrganizationServiceFault> ? RunErrorType.Dataverse : RunErrorType.Exception;
            return Outcome.Failed(error.GetType().Name + ": " + error.Message, new RunError(error.Message, step, errorType, TypeName(error.GetType()), cleanup));
        }

        static StepStatus StepStatusOf(RunStatus status) =>
            status == RunStatus.Success ? StepStatus.Success : status == RunStatus.Blocked ? StepStatus.Blocked : status == RunStatus.Cancelled ? StepStatus.Cancelled : StepStatus.Failed;

        sealed class PlannedStep
        {
            public PlannedStep(int number, string title, MethodInfo method, bool cleanup = false)
            {
                Number = number;
                Title = title;
                Method = method;
                Cleanup = cleanup;
            }

            public int Number { get; }
            /// <summary>True for the [Cleanup] method, whose errors carry no step number.</summary>
            public bool Cleanup { get; }
            public string Title { get; }
            public MethodInfo Method { get; }
        }

        // The full name, with generic arguments written as C# does: System.ServiceModel.FaultException<Microsoft.Xrm.Sdk.OrganizationServiceFault>.
        static string TypeName(Type type)
        {
            if (!type.IsGenericType) return type.FullName;
            var name = type.GetGenericTypeDefinition().FullName;
            return name.Substring(0, name.IndexOf('`')) + "<" + string.Join(", ", type.GetGenericArguments().Select(TypeName)) + ">";
        }

        sealed class Outcome
        {
            static readonly RunError[] NoErrors = new RunError[0];
            static readonly CompileDiagnostic[] NoCompileErrors = new CompileDiagnostic[0];

            Outcome(RunStatus status, string message, IReadOnlyList<RunError> errors, IReadOnlyList<CompileDiagnostic> compileErrors, BlockReason blocked = null)
            {
                Status = status;
                Message = message;
                Errors = errors;
                CompileErrors = compileErrors;
                Blocked = blocked;
            }

            public RunStatus Status { get; }
            public string Message { get; }
            public IReadOnlyList<RunError> Errors { get; }
            public IReadOnlyList<CompileDiagnostic> CompileErrors { get; }
            public BlockReason Blocked { get; }

            /// <summary>Stopped by a check; the message names the refused request, if any.</summary>
            public static Outcome BlockedBy(BlockReason reason) =>
                new Outcome(RunStatus.Blocked, reason.Request == null ? reason.Rule : reason.Rule + ": " + reason.Request + ".", NoErrors, NoCompileErrors, reason);

            public static readonly Outcome Success = new Outcome(RunStatus.Success, string.Empty, NoErrors, NoCompileErrors);
            /// <summary>Stopped by Cancel at a safe point (spec 6.7).</summary>
            public static readonly Outcome Cancelled = new Outcome(RunStatus.Cancelled, string.Empty, NoErrors, NoCompileErrors);
            /// <summary>Stopped before it started, for the reason given.</summary>
            public static Outcome CancelledBy(string reason) => new Outcome(RunStatus.Cancelled, reason, NoErrors, NoCompileErrors);
            /// <summary>Stopped by Force stop: the script's thread was aborted (spec 6.7).</summary>
            public static readonly Outcome ForceStopped = new Outcome(RunStatus.Cancelled, "Force stopped. " + ForceStopWarning, NoErrors, NoCompileErrors);
            public static Outcome CompileError(IReadOnlyList<CompileDiagnostic> errors) => new Outcome(RunStatus.CompileError, string.Empty, NoErrors, errors);
            public static Outcome Failed(string message, RunError error) => new Outcome(RunStatus.Failed, message, new[] { error }, NoCompileErrors);
            /// <summary>The same outcome with one more error after the others.</summary>
            public Outcome WithError(RunError error) => WithErrors(new[] { error });
            /// <summary>The same outcome with these errors after the others.</summary>
            public Outcome WithErrors(IEnumerable<RunError> errors) => new Outcome(Status, Message, Errors.Concat(errors).ToList(), CompileErrors, Blocked);
            /// <summary>The same outcome with another message.</summary>
            public Outcome WithMessage(string message) => new Outcome(Status, message, Errors, CompileErrors, Blocked);
            /// <summary>Ended with a reason (ctx.Fail, or XrmRun itself), not by an exception.</summary>
            public static Outcome FailedBy(string reason) => Failed(reason, new RunError(reason, null, RunErrorType.Fail, null));
        }
    }
}
