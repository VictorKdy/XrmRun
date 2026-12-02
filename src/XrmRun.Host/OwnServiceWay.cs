using System;
using Microsoft.Xrm.Sdk;

namespace XrmRun.Host
{
    /// <summary>
    /// One way to open the run's own service (spec 6.4), for <see cref="RunRequest.OwnService"/>: a short label for the log
    /// (<c>Clone of the connection</c>) and the call that opens it, which gives null or throws when it can't.
    /// </summary>
    public sealed class OwnServiceWay
    {
        public OwnServiceWay(string label, Func<IOrganizationService> open)
        {
            Label = label ?? string.Empty;
            Open = open;
        }

        /// <summary>Names the way in the log line <c>Own service: &lt;label&gt;, opened in 2.1 s</c>.</summary>
        public string Label { get; }

        public Func<IOrganizationService> Open { get; }
    }
}
