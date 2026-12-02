using System;
using System.Threading;
using Microsoft.Xrm.Sdk;

namespace XrmRun.Host
{
    /// <summary>
    /// Sends a run's requests to the service under it, as the user each one runs as (spec 4.3, 6.4): CallerId is set on the service
    /// first when it differs. One per run, shared by the run's service wrappers (the steps' one, and the cleanup's own one when the
    /// steps' script survived a Force stop), so they agree on the CallerId the service holds. Thread-safe.
    /// </summary>
    sealed class ServiceSender
    {
        readonly IOrganizationService _inner;
        // The run's own service, when it can send requests as another user; null when it can't.
        readonly ICallerIdService _callerIdService;
        // The CallerId last set on the service. Until the run chooses a user, requests are sent side by side under the read lock;
        // from then on, setting CallerId and sending happen under the write lock, so two threads of a script never send a request
        // with the other's CallerId, and no request sent side by side is still in flight when CallerId changes.
        Guid _applied;
        // Set as soon as the run chooses a user, before any request runs as one.
        volatile bool _callerChosen;
        readonly ReaderWriterLockSlim _sendGate = new ReaderWriterLockSlim();

        public ServiceSender(IOrganizationService inner)
        {
            _inner = inner;
            _callerIdService = inner as ICallerIdService;
        }

        /// <summary>Whether the service can send requests as another user (spec 6.4: the run's own instance).</summary>
        public bool CanImpersonate => _callerIdService != null;

        /// <summary>The run chose a user: from now on every request sets CallerId first, under the write lock.</summary>
        public void CallerChosen() => _callerChosen = true;

        /// <summary>
        /// Sends <paramref name="request"/> as <paramref name="callerId"/> (<see cref="Guid.Empty"/>: the connected user). A Force stop
        /// waits until it returns (spec 6.7: a request already sent finishes), so an abort never lands inside a service other code may
        /// share.
        /// </summary>
        /// <param name="mayGo">Called last, under the lock, before CallerId is set and the request leaves; it throws to refuse the
        /// request (a wrapper closed meanwhile), so a request is either refused or already sent.</param>
        public OrganizationResponse Send(OrganizationRequest request, Guid callerId, Action mayGo)
        {
            OrganizationResponse response = null;
            Uninterruptible.Run(() =>
            {
                if (_callerIdService == null)
                {
                    mayGo();
                    response = _inner.Execute(request);
                    return;
                }
                if (callerId == Guid.Empty && !_callerChosen)
                {
                    _sendGate.EnterReadLock();
                    try
                    {
                        // Checked again under the lock: a user chosen meanwhile may already be set on the service.
                        if (!_callerChosen)
                        {
                            mayGo();
                            response = _inner.Execute(request);
                            return;
                        }
                    }
                    finally { _sendGate.ExitReadLock(); }
                }
                _sendGate.EnterWriteLock();
                try
                {
                    mayGo();
                    if (callerId != _applied)
                    {
                        _callerIdService.CallerId = callerId;
                        _applied = callerId;
                    }
                    response = _inner.Execute(request);
                }
                finally { _sendGate.ExitWriteLock(); }
            });
            return response;
        }

        /// <summary>
        /// The run is over: the service's CallerId goes back to the connected user, so no other use of that service instance runs
        /// as a user this run chose (spec 6.4).
        /// </summary>
        public void ResetCallerId()
        {
            if (_callerIdService == null) return;
            Uninterruptible.Run(() =>
            {
                _sendGate.EnterWriteLock();
                try
                {
                    if (_applied == Guid.Empty) return;
                    _callerIdService.CallerId = Guid.Empty;
                    _applied = Guid.Empty;
                }
                finally { _sendGate.ExitWriteLock(); }
            });
        }
    }
}
