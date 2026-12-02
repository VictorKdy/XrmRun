using System.Collections.ObjectModel;

namespace XrmRun
{
    /// <summary>What a script can know about the run it is part of (spec 5, <c>ctx.Run</c>).</summary>
    public abstract class RunInfo
    {
        /// <summary><c>yyyyMMdd-HHmmss-xxxx</c>: names the run folder.</summary>
        public abstract string RunId { get; }

        /// <summary>The alias of the connection the run targets.</summary>
        public abstract string Env { get; }

        public abstract RunMode Mode { get; }

        /// <summary>The run's status so far: Success until a step fails or is blocked.</summary>
        public abstract RunStatus Status { get; }

        /// <summary>The steps this run completed, in the order they ran.</summary>
        public abstract ReadOnlyCollection<int> CompletedSteps { get; }

        /// <summary>The DryRun host const: true when writes are simulated, not sent.</summary>
        public abstract bool DryRun { get; }

        /// <summary>The label of the last <c>ctx.Checkpoint</c> the script reached; null until it reaches one.</summary>
        public abstract string LastCheckpoint { get; }
    }

    /// <summary>Manual: started in XrmRun. Bridge: requested through the bridge.</summary>
    public enum RunMode
    {
        Manual,
        Bridge
    }
}
