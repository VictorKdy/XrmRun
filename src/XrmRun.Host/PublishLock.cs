using System;
using System.Collections.Generic;
using System.Threading;
using XrmRun.Core;

namespace XrmRun.Host
{
    /// <summary>
    /// Spec 6.4: the publish lock, as one run uses it. Dataverse rejects concurrent publishes, so the real Solution requests of every
    /// run on the same environment (keyed by the environment, never the alias) go out one at a time, in the order they asked, across
    /// the tabs of this XrmToolBox and across manual and bridge runs. A request that has to wait says so in the log (and to the
    /// bridge client), and stops waiting at once on Cancel. The lock goes to the next request as soon as the one holding it came
    /// back, failed, or its run was Force stopped (a Force stop waits for a request already sent, spec 6.7). A surviving script never
    /// holds it: after Cancel, every request it tries is refused before it asks for its turn. Thread-safe.
    /// </summary>
    sealed class PublishLock
    {
        // Every environment's line: the turn at its head holds the lock, the others wait behind it in order. Guarded by itself.
        static readonly Dictionary<string, List<Turn>> Lines = new Dictionary<string, List<Turn>>(StringComparer.OrdinalIgnoreCase);

        readonly string _environment;
        readonly string _scriptName;
        readonly RunCancel _cancel;
        readonly Action<string> _log;
        readonly Action<BridgeWait> _onWaiting;

        /// <param name="environment">The environment's organization unique name or URL (case and a trailing slash don't count); null or
        /// empty: one line for every run that knows none.</param>
        /// <param name="scriptName">The run's ScriptName, for the log line of a request that waits behind this run.</param>
        /// <param name="cancel">The run's Cancel: a wait ends at once when it is asked.</param>
        /// <param name="onWaiting">Told each time a request starts waiting (spec 8.2 <c>waiting</c> line); null: nobody is.</param>
        public PublishLock(string environment, string scriptName, RunCancel cancel, Action<string> log, Action<BridgeWait> onWaiting)
        {
            _environment = (environment ?? string.Empty).Trim().TrimEnd('/');
            _scriptName = scriptName;
            _cancel = cancel;
            _log = log;
            _onWaiting = onWaiting;
        }

        /// <summary>
        /// Sends a Solution request once it holds the environment's lock, and gives the lock to the next request in line once it came
        /// back or failed. Throws <see cref="RunCancelledException"/> when Cancel is asked while it waits; nothing is sent then.
        /// </summary>
        /// <param name="request">The request as the log names it (<c>PublishAllXml</c>).</param>
        /// <param name="send">Sends it; called on this thread.</param>
        public void Send(string request, Action send)
        {
            Turn turn = null;
            try
            {
                // In a finally block: a Force stop never falls between joining the line and holding the turn to leave it.
                Uninterruptible.Run(() => turn = Join(request));
                WaitFor(turn);
                send();
            }
            finally
            {
                if (turn != null)
                {
                    Leave(turn);
                    // Disposed once out of the line: no Leave can set it any more.
                    turn.Go.Dispose();
                }
            }
        }

        Turn Join(string request)
        {
            lock (Lines)
            {
                if (!Lines.TryGetValue(_environment, out var line)) Lines[_environment] = line = new List<Turn>();
                var turn = new Turn(this, request);
                line.Add(turn);
                if (line.Count == 1) turn.Go.Set();
                else turn.Behind = line[line.Count - 2];
                return turn;
            }
        }

        // Waits until the turn holds the lock. Cancel ends the wait at once; a Force stop aborts it (Send's finally leaves the line).
        void WaitFor(Turn turn)
        {
            if (!turn.Go.IsSet)
            {
                var ahead = turn.Behind;
                _log("Waiting for publish lock: " + turn.Request + " goes out once " + ahead.Request + " of " + ahead.Owner._scriptName
                    + " ends (one Solution request at a time on this environment).");
                _onWaiting?.Invoke(BridgeWait.PublishLock);
                WaitHandle.WaitAny(new[] { turn.Go.WaitHandle, _cancel.Requested });
                if (!_cancel.IsRequested) _log("Publish lock free: " + turn.Request + " goes out.");
            }
            // A safe point (spec 6.7): the request has not left yet.
            _cancel.ThrowIfRequested();
        }

        // Out of the line, whether it held the lock or still waited; the turn now at the head goes. An empty line is forgotten.
        void Leave(Turn turn)
        {
            lock (Lines)
            {
                var line = Lines[_environment];
                line.Remove(turn);
                if (line.Count == 0) Lines.Remove(_environment);
                else line[0].Go.Set();
            }
        }

        // One request's place in an environment's line.
        sealed class Turn
        {
            public Turn(PublishLock owner, string request)
            {
                Owner = owner;
                Request = request;
            }

            /// <summary>The publish lock of the run that sends the request.</summary>
            public PublishLock Owner { get; }
            public string Request { get; }
            /// <summary>Set once the turn holds the lock.</summary>
            public ManualResetEventSlim Go { get; } = new ManualResetEventSlim();
            /// <summary>The turn just ahead of this one when it joined; null when this one held the lock at once.</summary>
            public Turn Behind { get; set; }
        }
    }
}
