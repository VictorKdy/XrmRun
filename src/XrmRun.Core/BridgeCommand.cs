namespace XrmRun.Core
{
    /// <summary>What a bridge request asks for (spec 8.2): <c>"validate"</c> or <c>"run"</c> on the wire.</summary>
    public enum BridgeCommand
    {
        Validate,
        Run
    }
}
