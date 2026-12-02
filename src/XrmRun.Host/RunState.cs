using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace XrmRun.Host
{
    /// <summary>The <c>ctx.Run</c> of one run, kept current as its steps end.</summary>
    sealed class RunState : RunInfo
    {
        readonly List<int> _completed = new List<int>();

        public RunState(string runId, string env, RunMode mode, bool dryRun)
        {
            RunId = runId;
            Env = env;
            Mode = mode;
            DryRun = dryRun;
            CompletedSteps = _completed.AsReadOnly();
        }

        public override string RunId { get; }
        public override string Env { get; }
        public override RunMode Mode { get; }
        public override bool DryRun { get; }
        public override RunStatus Status => _status;
        public override ReadOnlyCollection<int> CompletedSteps { get; }

        public override string LastCheckpoint => _lastCheckpoint;

        RunStatus _status = RunStatus.Success;
        // Read by the run's own thread once a Force stop aborted the script's thread.
        volatile string _lastCheckpoint;

        public void Complete(int step) => _completed.Add(step);

        public void Reach(string checkpoint) => _lastCheckpoint = checkpoint;

        public void End(RunStatus status) => _status = status;
    }
}
