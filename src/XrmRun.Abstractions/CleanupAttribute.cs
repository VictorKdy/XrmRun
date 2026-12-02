using System;

namespace XrmRun
{
    /// <summary>
    /// Marks the one <c>public void Name(Ctx ctx)</c> method a script runs after its steps (spec 4.4), according to the <c>Cleanup</c>
    /// host const, whatever the run's status. Inside it, <c>ctx.Run.Status</c> is the run's status so far.
    /// </summary>
    [AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
    public sealed class CleanupAttribute : Attribute
    {
    }
}
