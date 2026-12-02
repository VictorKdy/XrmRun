using System;
using System.Collections.Generic;
using System.Linq;

namespace XrmRun.Core
{
    /// <summary>
    /// The Prod confirmation (spec 6.2 step 5, 7.4, 10.7): before a manual run with real writes starts on a Prod connection, the user
    /// types the environment name. Holds what the dialog shows and decides whether the typed text confirms.
    /// </summary>
    public sealed class ProdConfirmation
    {
        /// <summary>Why a run whose confirmation was cancelled, or answered with another name, ends Cancelled before it starts.</summary>
        public const string RefusedReason = "Prod confirmation refused";

        ProdConfirmation(string connectionName, string webUrl, string scriptName, string expectedName, IReadOnlyList<Category> realWrites, IReadOnlyList<Category> blocked,
            int allowedApis, int deniedApis)
        {
            ConnectionName = connectionName;
            WebUrl = webUrl;
            ScriptName = scriptName;
            ExpectedName = expectedName;
            RealWrites = realWrites;
            var overrides = new List<string>();
            if (allowedApis > 0) overrides.Add(allowedApis + " Allow");
            if (deniedApis > 0) overrides.Add(deniedApis + " Deny");
            Summary = (realWrites.Count > 0 ? "Layer A lets this run really write: " + Labels(realWrites) + "." + (blocked.Count == 0 ? "" : " Blocked: " + Labels(blocked) + ".")
                    : allowedApis > 0 ? "Layer A blocks every write category in this run."
                    : "Layer A blocks every write in this run.")
                + (overrides.Count == 0 ? "" : " Custom API overrides: " + string.Join(", ", overrides) + ".");
        }

        /// <summary>
        /// The confirmation a run needs, or null when it needs none: only a manual run with DryRun off on a connection whose enforced
        /// tag is Prod (so a Prod guess not yet confirmed counts too). Bridge runs follow the Bridge column instead.
        /// </summary>
        /// <param name="policy">The connection's policy as stored; the run follows <see cref="LayerAPolicy.Enforced"/> of it.</param>
        /// <param name="connectionName">The connection's name; null when it has none.</param>
        /// <param name="webUrl">The web address of the connection's environment; null when unknown.</param>
        /// <param name="alias">The connection's alias; empty when it has none.</param>
        /// <param name="knownApis">
        /// The connection's Custom APIs as last read: an override of an API no longer in it does nothing, so it isn't counted. Null
        /// when the list is unknown: every override is counted.
        /// </param>
        public static ProdConfirmation For(LayerAPolicy policy, RunMode mode, bool dryRun, string connectionName, string webUrl, string alias, string scriptName,
            CustomApiList knownApis = null)
        {
            var enforced = (policy ?? LayerAPolicy.Defaults(EnvironmentTag.Other)).Enforced(out _);
            if (enforced.Tag != EnvironmentTag.Prod || mode != RunMode.Manual || dryRun) return null;
            var writing = ((Category[])Enum.GetValues(typeof(Category))).Where(c => c != Category.Read).ToList();
            var realWrites = writing.Where(c => enforced.Get(c, RunMode.Manual) == GridValue.Allow).ToList();
            var blocked = writing.Except(realWrites).ToList();
            // An API named like an SDK message keeps the SDK category (spec 7.2): its override does nothing, so it isn't counted.
            var apis = enforced.CustomApiOverrides.Where(o => !MessageClassifier.IsListed(o.UniqueName) && (knownApis == null || knownApis.Contains(o.UniqueName)))
                .Select(o => o.Manual).ToList();
            return new ProdConfirmation(connectionName, webUrl, scriptName, NameOf(webUrl, connectionName, alias), realWrites, blocked,
                apis.Count(v => v == ApiOverride.Allow), apis.Count(v => v == ApiOverride.Deny));
        }

        public string ConnectionName { get; }
        public string WebUrl { get; }
        public string ScriptName { get; }

        /// <summary>
        /// The text to type: the environment name, the first part of the URL's host (<c>contoso</c> for
        /// <c>https://contoso.crm4.dynamics.com/</c>), else the connection's name, else its alias; empty when there is none of them,
        /// and nothing confirms.
        /// </summary>
        public string ExpectedName { get; }

        /// <summary>
        /// The categories whose Manual cell is Allow, Read left out: the real writes Layer A lets this run send, besides the Custom APIs
        /// an Allow override lets through one by one (spec 7.5, counted in <see cref="Summary"/>).
        /// </summary>
        public IReadOnlyList<Category> RealWrites { get; }

        /// <summary>
        /// The real writes Layer A allows for this run and the write categories it blocks, then the count of Manual Custom API overrides
        /// by value, if any.
        /// </summary>
        public string Summary { get; }

        /// <summary>Whether the typed text confirms: the expected name exactly, case included, spaces around it ignored. Null (Cancel) never does.</summary>
        public bool Accepts(string typed) => ExpectedName.Length > 0 && typed != null && string.Equals(typed.Trim(), ExpectedName, StringComparison.Ordinal);

        static string NameOf(string webUrl, string connectionName, string alias)
        {
            var url = webUrl?.Trim() ?? string.Empty;
            if (url.Length > 0 && !url.Contains("://")) url = "https://" + url;
            if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Host.Length > 0) return uri.Host.Split('.')[0];
            var name = connectionName?.Trim() ?? string.Empty;
            return name.Length > 0 ? name : alias?.Trim() ?? string.Empty;
        }

        static string Labels(IEnumerable<Category> categories) => string.Join(", ", categories.Select(PolicyLabels.Of));
    }
}
