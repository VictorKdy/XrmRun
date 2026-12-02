using System.Collections.Generic;
using System.IO;

namespace XrmRun.Core
{
    /// <summary>
    /// Whether a tab's connection serves its bridge (spec 8.1, 10.1): its bridge switch is on, its tag is confirmed (a guess runs as
    /// Other, which has no bridge) and its alias can name a pipe. The toolbar shows the outcome.
    /// </summary>
    public static class BridgeStatus
    {
        /// <summary>True when the tab has a connection whose Policy tab has the bridge switch on.</summary>
        public static bool SwitchedOn(bool connected, LayerAPolicy policy) => connected && policy != null && policy.BridgeOn;

        /// <summary>Why a connection whose switch is on can't serve its bridge; null when it can.</summary>
        public static string Problem(string alias, LayerAPolicy policy)
        {
            if (!policy.Enforced(out _).BridgeOn) return "Confirm the connection's tag in the Policy tab first.";
            return BridgeAlias.Check(alias?.Trim());
        }

        /// <summary>
        /// True for a run stopped before its end (Cancel, Force stop, the agent's client gone, an approval timed out); Success,
        /// Failed and Blocked ran to their end, and a CompileError never started.
        /// </summary>
        public static bool StoppedMidway(RunStatus status) => status == RunStatus.Cancelled || status == RunStatus.TimedOut;

        /// <summary>
        /// The toolbar's dot (spec 10.1): AgentRunning while a bridge run is in progress on the connection, even once its bridge was
        /// turned off (that run goes on); else AgentRunStopped while a stopped agent run is still to be seen; else Off without a pipe,
        /// Listening with one.
        /// </summary>
        /// <param name="pipePath">The pipe the bridge serves; null when it serves none.</param>
        /// <param name="bridgeRuns">How many bridge runs are in progress on the connection.</param>
        /// <param name="stoppedRuns">How many agent runs on the connection stopped midway and are still to be seen.</param>
        public static BridgeIndicator Indicator(string pipePath, int bridgeRuns, int stoppedRuns = 0) =>
            bridgeRuns > 0 ? BridgeIndicator.AgentRunning
            : stoppedRuns > 0 ? BridgeIndicator.AgentRunStopped
            : pipePath == null ? BridgeIndicator.Off : BridgeIndicator.Listening;

        /// <param name="pipePath">The pipe the bridge serves; null when it serves none.</param>
        /// <param name="problem">Why it does not serve although its switch is on (<see cref="Problem"/>, or a start that failed); null for a switch that is off.</param>
        /// <param name="bridgeRunFiles">The script files of the bridge runs in progress on the connection; null or empty for none.</param>
        /// <param name="stoppedRunFiles">The script files of the agent runs that stopped midway, oldest first; null or empty for none.</param>
        public static string ToolbarText(string pipePath, string problem, IReadOnlyList<string> bridgeRunFiles = null, IReadOnlyList<string> stoppedRunFiles = null)
        {
            switch (Indicator(pipePath, bridgeRunFiles?.Count ?? 0, stoppedRunFiles?.Count ?? 0))
            {
                case BridgeIndicator.AgentRunning:
                    var runs = bridgeRunFiles.Count == 1 ? "Agent running · " + Path.GetFileName(bridgeRunFiles[0]) : bridgeRunFiles.Count + " agent runs";
                    return pipePath == null ? runs + " · bridge off" : runs;
                case BridgeIndicator.AgentRunStopped:
                    return "Agent run stopped · " + Path.GetFileName(stoppedRunFiles[stoppedRunFiles.Count - 1]);
                case BridgeIndicator.Listening:
                    return "Bridge on · " + pipePath;
                default:
                    return problem != null ? "Bridge off · " + problem : "Bridge off";
            }
        }

        /// <summary>The toolbar state's tooltip, for the same arguments as <see cref="ToolbarText"/>.</summary>
        public static string ToolbarTip(string pipePath, string problem, IReadOnlyList<string> bridgeRunFiles = null, IReadOnlyList<string> stoppedRunFiles = null)
        {
            var several = (bridgeRunFiles?.Count ?? 0) > 1;
            switch (Indicator(pipePath, bridgeRunFiles?.Count ?? 0, stoppedRunFiles?.Count ?? 0))
            {
                case BridgeIndicator.AgentRunning:
                    if (pipePath == null)
                        return "Bridge turned off. " + (several ? "These runs go on to their end" : "This run goes on to its end") + "; no new agent request is accepted.";
                    return (several ? "Lists the agent runs in progress; pick one to show its tab." : "Shows the tab of this agent run.") + " The bridge listens on " + pipePath + ".";
                case BridgeIndicator.AgentRunStopped:
                    var stopped = stoppedRunFiles.Count == 1 ? "This agent run stopped before its end. Click to show its tab and clear this."
                        : stoppedRunFiles.Count + " agent runs stopped before their end. Click to list them and clear this.";
                    return stopped + (pipePath == null ? " The bridge is off." : " The bridge listens on " + pipePath + ".");
                default:
                    return problem == null ? Tip : problem + " " + Tip;
            }
        }

        /// <summary>The tooltip of a bridge that is off or listening.</summary>
        public const string Tip = "The agent bridge of this connection. Its switch is in the Policy tab.";
    }

    /// <summary>The toolbar's bridge dot (spec 10.1).</summary>
    public enum BridgeIndicator
    {
        /// <summary>No pipe: a solid grey dot.</summary>
        Off,
        /// <summary>The pipe is open and no bridge run is in progress on the connection: a hollow light-grey circle.</summary>
        Listening,
        /// <summary>A bridge run is in progress on the connection, its bridge on or turned off since: a dot in its tag colour.</summary>
        AgentRunning,
        /// <summary>An agent run on the connection stopped midway and nobody has looked yet: an amber warning triangle.</summary>
        AgentRunStopped
    }
}
