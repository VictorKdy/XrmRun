using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Xrm.Sdk;
using XrmRun.Core;

namespace XrmRun.Host
{
    /// <summary>What <see cref="ScriptHost.Run"/> needs for one run.</summary>
    public sealed class RunRequest
    {
        /// <param name="source">The exact source to run (the editor buffer for a manual run, even unsaved).</param>
        /// <param name="repoRoot">The repo root (spec 11), a full path. The run folder goes under <c>&lt;repoRoot&gt;/.xrmrun/runs</c>.</param>
        public RunRequest(string source, string repoRoot)
        {
            if (string.IsNullOrEmpty(repoRoot) || !System.IO.Path.IsPathRooted(repoRoot))
                throw new ArgumentException("The repo root must be a full path.", nameof(repoRoot));
            Source = source ?? string.Empty;
            RepoRoot = repoRoot;
        }

        public string Source { get; }
        public string RepoRoot { get; }

        /// <summary>The connection's alias; empty when there is none.</summary>
        public string Alias { get; set; } = string.Empty;

        /// <summary>
        /// Manual (Run in XrmRun) or Bridge (an agent's request, spec 8.2). A bridge run follows the Bridge column, overrides and
        /// switches of Layer A, passes the code guard before its code loads (spec 7.6) and is never asked the Prod confirmation.
        /// Defaults to Manual.
        /// </summary>
        public RunMode Mode { get; set; } = RunMode.Manual;

        /// <summary>
        /// The connection's Layer A policy (spec 7): the run follows it as enforced, and on Prod the host consts a script leaves out
        /// get the Prod defaults (spec 4.3). Defaults to the policy of an Other-tagged connection.
        /// </summary>
        public LayerAPolicy Policy { get; set; } = LayerAPolicy.Defaults(EnvironmentTag.Other);

        /// <summary>The connection's name as XrmToolBox shows it, for run.json <c>connection</c>; null when there is none.</summary>
        public string ConnectionName { get; set; }

        /// <summary>
        /// The web address of the connection's environment (<c>https://contoso-dev.crm.example/</c>), for record links
        /// (<c>ctx.Link</c>, EntityReferences in the log); null when unknown: the log then shows records without a link.
        /// </summary>
        public string WebUrl { get; set; }

        /// <summary>
        /// The environment the connection points at (spec 6.4): its organization unique name, or its URL; never the alias, so two
        /// aliases on one environment share it. The real Solution requests of every run on the same environment go out one at a time
        /// (case and a trailing slash don't count). Null: <see cref="WebUrl"/> stands for it; with neither, the run shares one lock
        /// with every other run that knows no environment.
        /// </summary>
        public string EnvironmentKey { get; set; }

        /// <summary>
        /// The service the script talks to. Null when there is none: the run then opens one through <see cref="OwnService"/>, else
        /// fails with <see cref="NoServiceReason"/>.
        /// </summary>
        public IOrganizationService Service { get; set; }

        /// <summary>
        /// Spec 6.4: the ways to open the run's own service instance when <see cref="Service"/> is null, tried in order on the run's
        /// thread once the script compiled and passed its TargetEnv and Layer A switch checks; the first that gives a service (neither null nor a throw) is the run's. None does: the
        /// run fails with <see cref="NoServiceReason"/>. The run disposes the service it opened (when it is <see cref="IDisposable"/>)
        /// once it ended and no script of it survives a Force stop (spec 6.7). Never a way that returns a service XrmToolBox shares.
        /// The log names the way that worked by its label, with how long it took to open.
        /// </summary>
        public IReadOnlyList<OwnServiceWay> OwnService { get; set; }

        /// <summary>
        /// The connection's Custom API cache (spec 7.2): a message the SDK table does not list is CustomAPI when the cache holds it, read
        /// on first need. Null: no Custom API is known, and such a message is Unknown.
        /// </summary>
        public CustomApiCache CustomApis { get; set; }

        /// <summary>
        /// The user's message overrides (spec 7.2, Settings window): each one replaces the default category of its message for this
        /// run. Defaults to none.
        /// </summary>
        public MessageOverrides MessageOverrides { get; set; } = MessageOverrides.None;

        /// <summary>The separator ctx.Csv writes (Settings window); run.json lists it with each CSV. Defaults to a comma.</summary>
        public char CsvSeparator { get; set; } = ',';

        /// <summary>Why <see cref="Service"/> is null, shown as the Failed message.</summary>
        public string NoServiceReason { get; set; } = "No connection to run against. Connect to an environment first.";

        /// <summary>The script file, or null for a buffer never saved. Its name without <c>.cs</c> is the ScriptName.</summary>
        public string ScriptPath { get; set; }

        /// <summary>
        /// The scripts folder (spec 10.3, Settings window), a full path: the script's <c>// @include</c> paths are relative to it
        /// (spec 4.2). Null: the repo root.
        /// </summary>
        public string ScriptsRoot { get; set; }

        /// <summary>The one step to run (spec 6.2 step 6); null runs them all.</summary>
        public int? Step { get; set; }

        /// <summary>
        /// The scenario to run (spec 4.6): its values go into the copy compiled and the run folder's script.cs, never into the file.
        /// Null runs the file's own values. A name the script doesn't declare fails the run, naming those it does.
        /// </summary>
        public string Scenario { get; set; }

        /// <summary>
        /// Asks the user for the Prod confirmation (spec 6.2 step 5, 10.7) and returns the text typed, or null for Cancel. Called on the
        /// run's thread, once the script compiled and passed the TargetEnv check, only when the run needs it. Null when there is no
        /// one to ask: a run that needs the confirmation is then refused.
        /// </summary>
        public Func<ProdConfirmation, string> ConfirmProd { get; set; }

        /// <summary>
        /// Asks the user to approve a bridge run's request (spec 7.3): called on the run's thread before the first real request of an
        /// Approval category, it shows the question without blocking and returns the answer (true: approve). The run waits for it,
        /// for a Cancel, or for <see cref="ApprovalTimeout"/>; it then cancels the token, so a question no longer awaited goes away.
        /// Null when there is no one to ask: such a request is refused.
        /// </summary>
        public Func<ApprovalRequest, CancellationToken, Task<bool>> Approve { get; set; }

        /// <summary>How long the run waits for an approval before it ends Cancelled (spec 8.3); 10 minutes outside tests.</summary>
        public TimeSpan ApprovalTimeout { get; set; } = ApprovalRequest.DefaultTimeout;

        /// <summary>Told, on the run's thread, each time the run starts waiting (spec 8.2 <c>waiting</c> line); null: nobody is.</summary>
        public Action<BridgeWait> OnWaiting { get; set; }

        /// <summary>The run's Cancel and Force stop (spec 6.7); null when the run can't be cancelled.</summary>
        public RunCancel Cancel { get; set; }

        /// <summary>Receives each log line as it is written, on the run's thread.</summary>
        public Action<string> OnLog { get; set; }

        /// <summary>
        /// Receives every step with its status each time one changes, on the run's thread: first all Pending once the script
        /// compiled, last with the steps the run never started marked Skipped.
        /// </summary>
        public Action<IReadOnlyList<StepResult>> OnSteps { get; set; }

        /// <summary>
        /// Receives the script's [Cleanup] method with its status each time it changes, on the run's thread: first Pending once the
        /// script compiled, last Success, Failed, Blocked, Cancelled or Skipped. Never called for a script without [Cleanup].
        /// </summary>
        public Action<CleanupResult> OnCleanup { get; set; }

        /// <summary>The same request with a Cancel of its own, for the next run of a series (spec 4.6): a <see cref="RunCancel"/> serves one run.</summary>
        internal RunRequest WithCancel(RunCancel cancel) => new RunRequest(Source, RepoRoot)
        {
            Alias = Alias, Mode = Mode, Policy = Policy, ConnectionName = ConnectionName, WebUrl = WebUrl, EnvironmentKey = EnvironmentKey, Service = Service,
            OwnService = OwnService, CustomApis = CustomApis, MessageOverrides = MessageOverrides, CsvSeparator = CsvSeparator, NoServiceReason = NoServiceReason, ScriptPath = ScriptPath,
            ScriptsRoot = ScriptsRoot, Step = Step, Scenario = Scenario, ConfirmProd = ConfirmProd, Approve = Approve, ApprovalTimeout = ApprovalTimeout,
            OnWaiting = OnWaiting, Cancel = cancel, OnLog = OnLog, OnSteps = OnSteps, OnCleanup = OnCleanup
        };
    }
}
