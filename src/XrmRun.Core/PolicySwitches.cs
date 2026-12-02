using System.Collections.Generic;

namespace XrmRun.Core
{
    /// <summary>The Layer A switches of spec 7.5 for one kind of run (Manual or Bridge). Stored as XML, so plain properties.</summary>
    public sealed class PolicySwitches
    {
        /// <summary>Whether a script may set RunAs.</summary>
        public bool RunAsAllowed { get; set; }

        /// <summary>The users RunAs may name (email or GUID) when <see cref="RunAsAllowed"/>; empty means any user.</summary>
        public List<string> AllowedUsers { get; set; } = new List<string>();

        /// <summary>Whether a script may set BypassPlugins or BypassFlows.</summary>
        public bool BypassAllowed { get; set; }
    }
}
