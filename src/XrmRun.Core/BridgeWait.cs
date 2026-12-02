namespace XrmRun.Core
{
    /// <summary>Why a bridge run waits (spec 8.2 <c>waiting</c> line): <c>"approval"</c> or <c>"publishLock"</c> on the wire.</summary>
    public enum BridgeWait
    {
        /// <summary>The user is asked to approve a request (spec 7.3).</summary>
        Approval,
        /// <summary>Another Solution request holds the environment's publish lock (spec 6.4).</summary>
        PublishLock
    }
}
