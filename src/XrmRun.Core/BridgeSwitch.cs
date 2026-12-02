namespace XrmRun.Core
{
    /// <summary>A Layer A switch that lets bridge runs do more when it is on (spec 7.5, 8): one of the Policy tab's Bridge switches.</summary>
    public enum BridgeSwitch
    {
        /// <summary>Bridge runs may set RunAs.</summary>
        RunAs,
        /// <summary>Bridge runs may set BypassPlugins or BypassFlows.</summary>
        Bypass,
        /// <summary>Bridge runs may skip the code guard (spec 7.6).</summary>
        UnrestrictedCode,
        /// <summary>The connection's bridge accepts requests.</summary>
        BridgeOn
    }
}
