using System;
using System.Collections.Generic;
using System.Linq;

namespace XrmRun.Core
{
    /// <summary>
    /// Layer A at run time (spec 7.1, 7.3, 7.5) for one run: whether a request may leave, and whether the script's host consts stay
    /// within the connection's switches. A refusal is the reason the run ends Blocked, with the spec 7.3 message as its details.
    /// Never a silent downgrade: a value outside Layer A blocks, it is not lowered.
    /// </summary>
    public sealed class LayerACheck
    {
        readonly LayerAPolicy _policy;
        readonly RunMode _mode;
        readonly string _header, _approvalHeader;
        readonly MessageOverrides _overrides;
        // Spec 7.3: the user's answer per Approval category, for the rest of the run (true approved, false refused or no answer in time).
        readonly Dictionary<Category, bool> _answers = new Dictionary<Category, bool>();
        readonly object _gate = new object();

        /// <param name="policy">The connection's policy as stored; the run follows <see cref="LayerAPolicy.Enforced"/> of it.</param>
        /// <param name="connection">The connection's name; null when it has none (the alias stands in).</param>
        /// <param name="alias">The connection's alias; empty when it has none.</param>
        /// <param name="overrides">The user's message overrides the run classifies by, so a block names the one that set its category; null: none.</param>
        public LayerACheck(LayerAPolicy policy, RunMode mode, string connection, string alias, MessageOverrides overrides = null)
        {
            _overrides = overrides ?? MessageOverrides.None;
            _policy = (policy ?? LayerAPolicy.Defaults(EnvironmentTag.Other)).Enforced(out var fixes);
            Fixes = fixes;
            _mode = mode;
            alias = alias?.Trim() ?? string.Empty;
            var name = string.IsNullOrEmpty(connection) ? alias : connection;
            var connectionText = "connection \"" + name + "\"" + (alias.Length == 0 ? "" : " (" + alias + ")");
            _header = "BLOCKED by Layer A — " + connectionText;
            _approvalHeader = "BLOCKED by approval — " + connectionText;
        }

        /// <summary>The user's message overrides the run classifies by.</summary>
        public MessageOverrides Overrides => _overrides;

        /// <summary>The policy the run follows.</summary>
        public LayerAPolicy Policy => _policy;

        /// <summary>One line per cell of the stored grid that could not hold its value and counts as Deny instead.</summary>
        public IReadOnlyList<string> Fixes { get; }

        /// <summary>
        /// Spec 7.3: the approval rule. A request of <paramref name="category"/> waits for the user's answer before it leaves when it
        /// is a bridge run's, its Bridge cell is Approval (for a Custom API, only while its override is Inherit), it is really sent
        /// (a write DryRun simulates never leaves, so it goes without asking; a read in DryRun is sent, so it asks), and the user
        /// has not answered for that category yet in this run.
        /// </summary>
        /// <param name="dryRun">The run's DryRun: true when its writes are simulated.</param>
        /// <param name="message">The request's message name, for a Custom API's override.</param>
        public bool NeedsApproval(Category category, bool dryRun, string message = null)
        {
            if (_mode != RunMode.Bridge || OverrideOf(category, message) != ApiOverride.Inherit || _policy.Get(category, _mode) != GridValue.Approval) return false;
            if (Simulated(category, dryRun)) return false;
            lock (_gate) return !_answers.ContainsKey(category);
        }

        /// <summary>The user's answer for an Approval category (spec 7.3): it holds for the rest of the run. The first answer stays.</summary>
        /// <param name="approved">True: its requests go; false (refused, or no answer in time): its real requests block the run.</param>
        public void Answer(Category category, bool approved)
        {
            lock (_gate) if (!_answers.ContainsKey(category)) _answers[category] = approved;
        }

        // Spec 6.5: under DryRun every request but a read is simulated, never sent.
        static bool Simulated(Category category, bool dryRun) => dryRun && category != Category.Read;

        ApiOverride OverrideOf(Category category, string message) =>
            category == Category.CustomAPI && !string.IsNullOrWhiteSpace(message) ? _policy.GetOverride(message, _mode) : ApiOverride.Inherit;

        /// <summary>
        /// Spec 7.3: a request of <paramref name="category"/> may leave when its cell is Allow, or DryRun only and the run simulates
        /// writes, or Approval and it needs no approval (<see cref="NeedsApproval"/>) or the user approved its category. Deny, a real
        /// write in a DryRun only category, and a real request in an Approval category not approved block.
        /// </summary>
        /// <param name="request">The request as the message shows it, like <c>Update account &lt;id&gt;</c>.</param>
        /// <param name="dryRun">The run's DryRun: true when its writes are simulated.</param>
        /// <param name="message">The request's message name; for a CustomAPI request, its override (spec 7.5) wins over the cell.</param>
        /// <returns>
        /// Why the run is blocked, or null when the request may go. A request that still needs approval gets the block a refusal
        /// gives, so it never leaves before the answer.
        /// </returns>
        public BlockReason CheckRequest(Category category, string request, bool dryRun, string message = null)
        {
            var api = OverrideOf(category, message);
            if (api == ApiOverride.Allow) return null;
            if (api == ApiOverride.Deny)
            {
                var overridden = PolicyLabels.Of(category) + " " + message + " = Deny for " + RunsOf(_mode) + " (override)";
                return new BlockReason(BlockLayer.A, overridden, category, request, new[]
                {
                    _header, "Request: " + request + "  (category " + category + ")", "Rule: " + overridden, "Unblock: " + PolicyLabels.ApisTab + " › " + message + " › " + _mode
                });
            }
            var value = _policy.Get(category, _mode);
            if (value == GridValue.Allow || (value == GridValue.DryRunOnly && dryRun)) return null;
            var rule = category + " = " + PolicyLabels.Of(value) + " for " + RunsOf(_mode);
            var unblock = "Policy › " + PolicyLabels.Of(category) + " › " + _mode;
            // Enforced turns an Approval in the Manual column into Deny, so only a bridge run gets here with it.
            if (value == GridValue.Approval && _mode == RunMode.Bridge)
            {
                bool approved;
                lock (_gate) approved = _answers.TryGetValue(category, out var answer) && answer;
                if (approved || Simulated(category, dryRun)) return null;
                rule += ", not approved in XrmRun";
                return new BlockReason(BlockLayer.Approval, rule, category, request, new[]
                {
                    _approvalHeader, "Request: " + request + "  (category " + category + ")", "Rule: " + rule, "Unblock: approve it when XrmRun asks, " + unblock + ", or run it manually"
                });
            }
            if (value == GridValue.DryRunOnly)
            {
                rule += "; script set DryRun=false";
                unblock += ", or set DryRun=true";
            }
            if (_mode == RunMode.Bridge) unblock += ", or run it manually";
            // A Custom API keeps CustomAPI whatever the overrides say (spec 7.2), so only another category can come from one.
            var byUser = category != Category.CustomAPI && message != null && _overrides.Of(message) == category;
            if (byUser) unblock += ", or " + SettingsLabels.SdkMessages + " › " + message.Trim();
            var categoryText = "(category " + category + (byUser ? ", from " + SettingsLabels.SdkMessages : "") + ")";
            return new BlockReason(BlockLayer.A, rule, category, request, new[] { _header, "Request: " + request + "  " + categoryText, "Rule: " + rule, "Unblock: " + unblock });
        }

        /// <summary>
        /// Spec 7.1, 7.5: the script's BypassPlugins, BypassFlows and RunAs host consts against the switches for this kind of run,
        /// checked before any request.
        /// </summary>
        /// <param name="runAs">The RunAs host const; empty when the script runs as the connection's user.</param>
        /// <returns>Why the run is blocked, or null when the consts are within Layer A.</returns>
        public BlockReason CheckSwitches(bool bypassPlugins, bool bypassFlows, string runAs)
        {
            var switches = _mode == RunMode.Manual ? _policy.Manual : _policy.Bridge;
            if ((bypassPlugins || bypassFlows) && !switches.BypassAllowed)
            {
                var set = bypassPlugins && bypassFlows ? "BypassPlugins=true and BypassFlows=true" : bypassPlugins ? "BypassPlugins=true" : "BypassFlows=true";
                return Switch("bypass flags are not allowed for " + RunsOf(_mode) + "; script set " + set, PolicyLabels.BypassFlags, "set them to false");
            }
            if (string.IsNullOrWhiteSpace(runAs)) return null;
            return CheckUser(switches, runAs, "script set RunAs=\"" + runAs.Trim() + "\"", "leave RunAs empty");
        }

        /// <summary>
        /// Spec 5, 7.1, 7.5: a <c>ctx.As</c> or <c>ctx.TryAs</c> call against the RunAs switch and its allowed users for this kind of
        /// run, checked before any of its requests.
        /// </summary>
        /// <param name="user">The user the script names, an email or a systemuser id.</param>
        /// <param name="call">The call, <c>As</c> or <c>TryAs</c>.</param>
        /// <returns>Why the run is blocked, or null when Layer A lets the script run as that user.</returns>
        public BlockReason CheckImpersonation(string user, string call)
        {
            var switches = _mode == RunMode.Manual ? _policy.Manual : _policy.Bridge;
            return CheckUser(switches, user ?? string.Empty, "script called " + call + "(\"" + (user ?? string.Empty).Trim() + "\")", "remove the " + call + " call");
        }

        // RunAs must be allowed, and the user in the allowed users when the list holds any. Matched on the text: an email matches the
        // same email (case ignored), a GUID the same GUID however it is written. No request is sent to find out who a value names.
        BlockReason CheckUser(PolicySwitches switches, string user, string what, string scriptFix)
        {
            if (!switches.RunAsAllowed)
                return Switch("RunAs is not allowed for " + RunsOf(_mode) + "; " + what, PolicyLabels.RunAs, scriptFix);
            var allowed = (switches.AllowedUsers ?? new List<string>()).Where(u => !string.IsNullOrWhiteSpace(u)).ToList();
            if (allowed.Count == 0 || allowed.Any(u => SameUser(u, user))) return null;
            return Switch("\"" + user.Trim() + "\" is not in the RunAs allowed users for " + RunsOf(_mode) + "; " + what, PolicyLabels.RunAs + " › " + PolicyLabels.AllowedUsers,
                scriptFix);
        }

        /// <summary>Whether two user values name the same user by their text: the same GUID, or the same email ignoring case.</summary>
        public static bool SameUser(string a, string b)
        {
            a = a?.Trim() ?? string.Empty;
            b = b?.Trim() ?? string.Empty;
            if (Guid.TryParse(a, out var idA)) return Guid.TryParse(b, out var idB) && idA == idB;
            return a.Length > 0 && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        }

        BlockReason Switch(string rule, string setting, string scriptFix) =>
            new BlockReason(BlockLayer.A, Capitalized(rule), null, null, new[] { _header, "Rule: " + Capitalized(rule), "Unblock: Policy › " + setting + " › " + _mode + ", or " + scriptFix });

        static string Capitalized(string text) => char.ToUpperInvariant(text[0]) + text.Substring(1);

        static string RunsOf(RunMode mode) => mode == RunMode.Manual ? "manual runs" : "bridge runs";
    }
}
