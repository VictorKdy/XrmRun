using System;
using System.Threading;
using System.Threading.Tasks;
using XrmRun.Core;

namespace XrmRun.Host
{
    /// <summary>
    /// Spec 7.3, 8.2, 8.3: asks the user to approve a bridge run's request in an Approval category, and waits on the run's thread
    /// for the answer, a Cancel, or the timeout. The answer goes to the run's Layer A check, which holds it for the rest of the run;
    /// no answer in time cancels the run ("Approval timed out").
    /// </summary>
    sealed class ApprovalGate
    {
        readonly LayerACheck _layerA;
        readonly RunCancel _cancel;
        readonly Action<string> _log;
        readonly Func<ApprovalRequest, CancellationToken, Task<bool>> _approve;
        readonly Action<BridgeWait> _onWaiting;
        readonly Func<string, Category, ApprovalRequest> _question;

        /// <param name="question">The question for a request (as the log names it) and its category.</param>
        public ApprovalGate(LayerACheck layerA, RunCancel cancel, Action<string> log, Func<ApprovalRequest, CancellationToken, Task<bool>> approve, Action<BridgeWait> onWaiting,
            Func<string, Category, ApprovalRequest> question)
        {
            _layerA = layerA;
            _cancel = cancel;
            _log = log;
            _approve = approve;
            _onWaiting = onWaiting;
            _question = question;
        }

        /// <summary>
        /// Asks for <paramref name="category"/>, whose request <paramref name="request"/> waits (<see cref="LayerACheck.NeedsApproval"/>),
        /// and gives Layer A the answer. Returns once answered; throws <see cref="RunCancelledException"/> on a Cancel or the timeout,
        /// with the category refused for the rest of the run after the timeout.
        /// </summary>
        /// <param name="dryRun">The run's DryRun, to check again under the lock that the request still waits.</param>
        /// <param name="message">The request's message name, for a Custom API's override.</param>
        public void Ask(Category category, string request, bool dryRun, string message)
        {
            // One question at a time: two requests of the same category on two threads get one dialog, the second one's answer is
            // the first's.
            lock (_asking)
            {
                if (_layerA.NeedsApproval(category, dryRun, message)) AskNow(category, request);
            }
        }

        readonly object _asking = new object();

        void AskNow(Category category, string request)
        {
            _log("Waiting for approval in XrmRun: " + request + " (category " + category + ").");
            _onWaiting?.Invoke(BridgeWait.Approval);
            var question = _question(request, category);
            var answer = Wait(question);
            if (answer == null)
            {
                _layerA.Answer(category, approved: false);
                _log("Approval timed out: no answer in XrmRun within " + ApprovalRequest.Words(question.Timeout) + ".");
                _cancel.Cancel(ApprovalRequest.TimedOutReason);
                _cancel.ThrowIfRequested();
            }
            _layerA.Answer(category, answer == true);
            _log(answer == true ? "Approved in XrmRun: every " + PolicyLabels.Of(category) + " request of this run goes out." : "Approval refused in XrmRun.");
        }

        // The answer, or null when none came in time. A Cancel ends the wait at once and throws.
        bool? Wait(ApprovalRequest question)
        {
            if (_approve == null)
            {
                _log("Approval refused: there was no one to ask.");
                return false;
            }
            var withdraw = new CancellationTokenSource();
            try
            {
                var answer = _approve(question, withdraw.Token) ?? Task.FromResult(false);
                var woke = WaitHandle.WaitAny(new[] { ((IAsyncResult)answer).AsyncWaitHandle, _cancel.Requested }, question.Timeout);
                if (woke == 0) return answer.Status == TaskStatus.RanToCompletion && answer.Result;
                if (woke == WaitHandle.WaitTimeout) return null;
                _cancel.ThrowIfRequested();
                return false;
            }
            finally
            {
                // The question goes away however the wait ended (answer, Cancel, timeout, Force stop).
                try { withdraw.Cancel(); }
                catch (AggregateException) { } // a callback of the asker that failed: the run goes on
                withdraw.Dispose();
            }
        }
    }
}
