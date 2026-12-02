using System;
using System.Collections.Generic;

namespace XrmRun.Host
{
    /// <summary>A script that compiled: its class, its [Step] methods and its [Cleanup] method.</summary>
    sealed class CompiledScript
    {
        public CompiledScript(Type scriptType, IReadOnlyList<ScriptSteps.DeclaredStep> steps, string cleanupMethodName)
        {
            ScriptType = scriptType;
            Steps = steps;
            CleanupMethodName = cleanupMethodName;
        }

        /// <summary>The first public class that implements IScript; null when there is none.</summary>
        public Type ScriptType { get; }

        /// <summary>The [Step] methods in ascending number order; empty when the script has none.</summary>
        public IReadOnlyList<ScriptSteps.DeclaredStep> Steps { get; }

        /// <summary>The name of the [Cleanup] method; null when the script has none.</summary>
        public string CleanupMethodName { get; }
    }
}
