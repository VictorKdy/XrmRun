using System;
using System.Runtime.ExceptionServices;
using System.Threading;

namespace XrmRun.Host
{
    /// <summary>
    /// Runs the script's own code on a thread XrmRun creates for it (spec 6.7, risk 16): the only thread Force stop ever aborts,
    /// never the caller's, the UI's or XrmToolBox's.
    /// </summary>
    static class ScriptThread
    {
        /// <summary>How long a Force stop waits for the aborted thread to end.</summary>
        static readonly TimeSpan AbortWait = TimeSpan.FromSeconds(2);

        /// <summary>Runs <paramref name="body"/> on its own thread and waits for it, or for a Force stop.</summary>
        /// <param name="ended">False when the thread was still running <see cref="AbortWait"/> after the abort (in a finally block, or
        /// outside .NET): it is left to end in the background.</param>
        /// <returns>What <paramref name="body"/> returned; null when Force stop aborted it before it returned.</returns>
        public static T Run<T>(Func<T> body, RunCancel cancel, out bool ended) where T : class
        {
            T result = null;
            ExceptionDispatchInfo failure = null;
            var thread = new Thread(() =>
            {
                try { result = body(); }
                catch (ThreadAbortException) { Thread.ResetAbort(); }
                catch (Exception unexpected) { failure = ExceptionDispatchInfo.Capture(unexpected); }
            })
            { IsBackground = true, Name = "XrmRun script" };
            thread.Start();
            while (!thread.Join(50))
            {
                if (!cancel.IsForceStopped) continue;
                thread.Abort();
                ended = thread.Join(AbortWait);
                if (!ended) cancel.Survived(thread);
                // Still null unless the body returned just before the abort.
                return ended ? result : null;
            }
            failure?.Throw();
            ended = true;
            return result;
        }
    }

    /// <summary>Code a Force stop must not cut in the middle (a log line, a writes.json entry, state.json).</summary>
    static class Uninterruptible
    {
        /// <summary>Runs <paramref name="action"/> in a finally block: the CLR delays a thread abort until a finally block ends.</summary>
        public static void Run(Action action)
        {
            try { }
            finally { action(); }
        }
    }
}
