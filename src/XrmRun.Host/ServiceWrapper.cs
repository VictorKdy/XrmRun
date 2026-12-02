using System;
using System.Collections.Generic;
using System.Linq;
using System.ServiceModel;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using XrmRun.Core;

namespace XrmRun.Host
{
    /// <summary>
    /// The per-run service a script gets as <c>ctx.Service</c> (spec 3, 5). Every call becomes a named request (spec 4.3), classified
    /// by message name (spec 7.2) and checked against Layer A (spec 7.3): a request outside it blocks the run before it is sent (a
    /// batch: before any of its requests is). Reads are sent. With DryRun, writes are not sent: they are logged <c>[dry-run]</c> and
    /// answered with an empty response of their own type (a Create gets a new id), spec 6.5. Every write, real or simulated, is
    /// recorded as it completes.
    /// </summary>
    sealed class ServiceWrapper : IOrganizationService
    {
        // Dataverse's optional parameters (spec 4.3). BypassCustomPluginExecution is the sync-only fallback of BypassBusinessLogicExecution.
        const string BusinessLogic = "BypassBusinessLogicExecution";
        const string SyncPlugins = "BypassCustomPluginExecution";
        const string Flows = "SuppressCallbackRegistrationExpanderJob";
        const string BusinessLogicPrivilege = "prvBypassCustomBusinessLogic";

        // Shared with the cleanup's wrapper when the steps' script survives a Force stop (see HandOver): the service and its
        // CallerId, the writes, the tracked changes, the run's Cancel and log.
        readonly ServiceSender _sender;
        readonly WriteList _writes;
        readonly bool _dryRun;
        readonly bool _bypassPlugins;
        readonly bool _bypassFlows;
        readonly Action<string> _log;
        readonly RunCancel _cancel;
        readonly ChangeTracker _tracker;
        readonly LayerACheck _layerA;
        readonly ApprovalGate _approvals;
        readonly PublishLock _publishLock;
        readonly CustomApiCache _customApis;
        readonly object _gate = new object();
        // Set once the customapi table could not be read: the run goes on with no Custom API known, and says so once.
        bool _customApisUnreadable;
        BlockReason _blocked;
        // Set once Dataverse refused BypassBusinessLogicExecution for want of the privilege: the rest of the run uses the fallback.
        bool _syncOnly;
        // The user requests run as now (RunAs, or an As in progress), and the RunAs user; null for the connected user.
        SystemUser _caller;
        SystemUser _runAs;
        // Set for good once the steps' script survived a Force stop and the run handed over to a new wrapper: every request refused.
        volatile bool _closed;

        /// <param name="bypassPlugins">The BypassPlugins host const: every write gets BypassBusinessLogicExecution.</param>
        /// <param name="bypassFlows">The BypassFlows host const: every write gets SuppressCallbackRegistrationExpanderJob.</param>
        /// <param name="onWrite">Called with each write as it completes, so writes.json is accurate even after a crash.</param>
        /// <param name="cancel">Checked before each request (spec 6.7): once Cancel is asked, no request is sent.</param>
        /// <param name="tracker">Gets each real Create and, with TrackChanges, each real Update's old values once Dataverse confirmed it (spec 6.6).</param>
        /// <param name="layerA">Checks each request before it leaves (spec 7.3).</param>
        /// <param name="customApis">The connection's Custom APIs (spec 7.2), read on the first message the SDK table does not list; null when none is known.</param>
        /// <param name="approvals">Asks the user before the first real request of an Approval category (spec 7.3).</param>
        /// <param name="publishLock">Sends each real Solution request in its turn on the environment (spec 6.4).</param>
        public ServiceWrapper(IOrganizationService inner, bool dryRun, bool bypassPlugins, bool bypassFlows, Action<string> log, Action<WriteRecord> onWrite, RunCancel cancel, ChangeTracker tracker,
            LayerACheck layerA, CustomApiCache customApis, ApprovalGate approvals, PublishLock publishLock)
        {
            _layerA = layerA;
            _approvals = approvals;
            _publishLock = publishLock;
            _customApis = customApis;
            _cancel = cancel;
            _tracker = tracker;
            _sender = new ServiceSender(inner);
            _writes = new WriteList(onWrite);
            _dryRun = dryRun;
            _bypassPlugins = bypassPlugins;
            _bypassFlows = bypassFlows;
            _log = log;
        }

        // A wrapper of the same run, sharing what HandOver says, with no block and the RunAs user as caller.
        ServiceWrapper(ServiceWrapper run)
        {
            _sender = run._sender;
            _writes = run._writes;
            _dryRun = run._dryRun;
            _bypassPlugins = run._bypassPlugins;
            _bypassFlows = run._bypassFlows;
            _log = run._log;
            _cancel = run._cancel;
            _tracker = run._tracker;
            _layerA = run._layerA;
            _approvals = run._approvals;
            _publishLock = run._publishLock;
            _customApis = run._customApis;
            lock (run._gate)
            {
                _customApisUnreadable = run._customApisUnreadable;
                _syncOnly = run._syncOnly;
                _runAs = _caller = run._runAs;
            }
        }

        /// <summary>
        /// Spec 6.7: the steps' script survived a Force stop and goes on in the background. Closes this wrapper for good, so that
        /// script sends no request any more (each one it tries is refused and logged, and CallerId is never set for it again), and
        /// returns the wrapper the rest of the run (the cleanup) uses: the same service, writes, tracked changes and Layer A, as the
        /// RunAs user, with no block.
        /// </summary>
        public ServiceWrapper HandOver()
        {
            _closed = true;
            return new ServiceWrapper(this);
        }

        /// <summary>The writes so far, real or simulated, in order, by every wrapper of the run.</summary>
        public IReadOnlyList<WriteRecord> Writes => _writes.All;

        /// <summary>Why the run is blocked, once a request was refused; null until then. Every later request is refused too.</summary>
        public BlockReason Blocked
        {
            get { lock (_gate) return _blocked; }
        }

        /// <summary>
        /// The steps are over and the cleanup starts: a block during the steps no longer refuses every request, so the cleanup can
        /// still delete what the steps created. Each request is still checked against Layer A as before.
        /// </summary>
        public void BeginCleanup()
        {
            lock (_gate)
            {
                _blocked = null;
                // The cleanup runs as the RunAs user, like the steps outside any As.
                _caller = _runAs;
            }
        }

        /// <summary>Whether the service under this wrapper can send requests as another user (spec 6.4: the run's own instance).</summary>
        public bool CanImpersonate => _sender.CanImpersonate;

        /// <summary>The RunAs user (spec 4.3): every request runs as this user outside an As; null for the connected user.</summary>
        public void StartRunAs(SystemUser user)
        {
            if (user != null) _sender.CallerChosen();
            lock (_gate) _runAs = _caller = user;
        }

        /// <summary>Requests run as <paramref name="user"/> from now on (null: the connected user); returns the user they ran as.</summary>
        public SystemUser SwapCaller(SystemUser user)
        {
            if (user != null) _sender.CallerChosen();
            lock (_gate)
            {
                var previous = _caller;
                _caller = user;
                return previous;
            }
        }

        /// <summary>
        /// The run is over: the service's CallerId goes back to the connected user, so no other use of that service instance runs
        /// as a user this run chose (spec 6.4). Any wrapper of the run may call it: they share the service.
        /// </summary>
        public void EndRun() => _sender.ResetCallerId();

        /// <summary>Ends the run Blocked for <paramref name="reason"/>, as a refused request does: every later request is refused too.</summary>
        public void Block(BlockReason reason)
        {
            lock (_gate) _blocked = _blocked ?? reason;
            throw new RunBlockedException(reason);
        }

        /// <summary>
        /// A read XrmRun sends for the script (the systemuser lookups of RunAs, As, TryAs, RolesOf): checked like any request, sent as
        /// the connected user whatever the run's caller is now.
        /// </summary>
        public OrganizationResponse Lookup(OrganizationRequest request)
        {
            ThrowIfClosed(request);
            _cancel.ThrowIfRequested();
            var blocked = Blocked;
            if (blocked != null) throw new RunBlockedException(blocked);
            var category = Classify(request.RequestName);
            CheckLayerA(request, null, category);
            if (category != Category.Read) throw new InvalidOperationException(request.RequestName + " is not a read.");
            return SendNow(request, null);
        }

        SystemUser Caller
        {
            get { lock (_gate) return _caller; }
        }

        // The user a write ran as, for writes.json and the log: its domainname, else its id; null for the connected user.
        static string NameOf(SystemUser user) => user == null ? null : string.IsNullOrWhiteSpace(user.DomainName) ? user.Id.ToString("D") : user.DomainName;

        public Guid Create(Entity entity) => ((CreateResponse)Execute(new CreateRequest { Target = entity })).id;

        public Entity Retrieve(string entityName, Guid id, ColumnSet columnSet) =>
            ((RetrieveResponse)Execute(new RetrieveRequest { Target = new EntityReference(entityName, id), ColumnSet = columnSet })).Entity;

        public void Update(Entity entity) => Execute(new UpdateRequest { Target = entity });

        public void Delete(string entityName, Guid id) => Execute(new DeleteRequest { Target = new EntityReference(entityName, id) });

        public void Associate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) =>
            Execute(new AssociateRequest { Target = new EntityReference(entityName, entityId), Relationship = relationship, RelatedEntities = relatedEntities });

        public void Disassociate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) =>
            Execute(new DisassociateRequest { Target = new EntityReference(entityName, entityId), Relationship = relationship, RelatedEntities = relatedEntities });

        /// <summary>
        /// ctx.DeleteTracked (spec 5, 6.6): each delete goes through <see cref="Execute(OrganizationRequest)"/> like any write, as the
        /// RunAs user (else the connected user), even inside an As.
        /// </summary>
        public void DeleteTracked() => AsRunAsUser(() => _tracker.DeleteTracked(Execute, _log));

        /// <summary>
        /// ctx.RollbackUpdates (spec 5, 6.6): each update goes through Execute like any write, without reading old values first,
        /// so a rollback never gets rolled back. As the RunAs user, like <see cref="DeleteTracked"/>.
        /// </summary>
        public void RollbackUpdates() => AsRunAsUser(() => _tracker.RollbackUpdates(request => Execute(request, snapshot: false), _log));

        void AsRunAsUser(Action undo)
        {
            SystemUser runAs;
            lock (_gate) runAs = _runAs;
            var previous = SwapCaller(runAs);
            try { undo(); }
            finally { SwapCaller(previous); }
        }

        public EntityCollection RetrieveMultiple(QueryBase query) =>
            ((RetrieveMultipleResponse)Execute(new RetrieveMultipleRequest { Query = query })).EntityCollection;

        public OrganizationResponse Execute(OrganizationRequest request) => Execute(request, snapshot: true);

        /// <param name="snapshot">False: an Update does not read its old values first, even with TrackChanges.</param>
        OrganizationResponse Execute(OrganizationRequest request, bool snapshot)
        {
            ThrowIfClosed(request);
            _cancel.ThrowIfRequested();
            var blocked = Blocked;
            if (blocked != null) throw new RunBlockedException(blocked);
            if (request == null) return SendNow(null); // Dataverse's own refusal
            var inner = InnerRequests(request);
            // A malformed batch is refused first as Dataverse would refuse it, so the run fails the same way whatever the policy.
            if (inner != null) BatchRules.Check(request, inner);
            // ExecuteAsync is classified and checked by the one request it runs in the background (spec 7.2), and sent whole.
            var background = BackgroundRequest(request);
            var judged = inner ?? background;
            var category = Classify(request.RequestName, judged?.Select(r => r.RequestName));
            CheckLayerA(request, judged, category);
            if (category == Category.Read) return SendNow(request);
            // A simulated batch runs each request through Execute: reads are sent one by one, writes simulated.
            if (_dryRun) return inner == null ? Simulate(request, category) : BatchRules.Run(request, inner, Execute);
            // A request run in the background has no old values worth keeping: it changes its record later.
            var snapshots = snapshot && background == null ? Snapshots(inner ?? new[] { request }) : new Dictionary<OrganizationRequest, Snapshot>();

            // Only a write about to be sent gets the parameters (on the script's own request object); the inner writes of a batch or
            // an ExecuteAsync get them, not the request around them.
            foreach (var write in judged?.Where(r => Classify(r.RequestName) != Category.Read) ?? new[] { request })
                foreach (var parameter in Bypass()) write.Parameters[parameter.Key] = parameter.Value;
            // A Force stop never falls between Dataverse's answer and its record in writes.json and tracked.json.
            OrganizationResponse response = null;
            void SendAndRecord() => Uninterruptible.Run(() =>
            {
                response = Send(request, judged);
                if (inner == null) RecordReal(request, category, response, snapshots);
                else RecordRealBatch(request, inner, response, snapshots);
            });
            // Spec 6.4: a Solution request (or a batch or ExecuteAsync holding one) waits its turn on the environment.
            if (category == Category.Solution || (judged?.Any(r => Classify(r.RequestName) == Category.Solution) ?? false))
                _publishLock.Send(Describe(request.RequestName, Target(request)), SendAndRecord);
            else SendAndRecord();
            return response;
        }

        // Spec 6.6: with TrackChanges, the current values of the columns each Update (or Upsert) changes, read before the write is
        // sent and kept only once Dataverse confirmed the Update. The read goes through Execute like any other read (Cancel, a
        // block) and is not a write. A read Dataverse refuses leaves the Update without old values, not unsent: it would refuse it
        // the same way. An Upsert whose record does not exist yet fails its read too, then creates: RecordReal tracks it as a create.
        Dictionary<OrganizationRequest, Snapshot> Snapshots(IEnumerable<OrganizationRequest> writes)
        {
            var snapshots = new Dictionary<OrganizationRequest, Snapshot>();
            if (!_tracker.SnapshotUpdates) return snapshots;
            foreach (var update in writes.Where(w => w is UpdateRequest || w is UpsertRequest))
            {
                var target = update is UpdateRequest updating ? updating.Target : ((UpsertRequest)update).Target;
                // No record, or nothing to put back: Dataverse refuses the first, the second changes nothing.
                if (target == null || target.Attributes.Count == 0) continue;
                var record = new EntityReference(target.LogicalName, target.Id);
                if (target.Id == Guid.Empty)
                {
                    snapshots[update] = new Snapshot(null, "it names its record by an alternate key");
                    continue;
                }
                var columns = target.Attributes.Keys.ToList();
                try
                {
                    var before = ((RetrieveResponse)Execute(new RetrieveRequest { Target = record, ColumnSet = new ColumnSet(columns.ToArray()) })).Entity;
                    snapshots[update] = new Snapshot(TrackedChange.Update(record, columns, before), null);
                }
                catch (FaultException<OrganizationServiceFault> fault)
                {
                    snapshots[update] = new Snapshot(null, "reading them failed: " + Faults.MessageOf(fault));
                }
            }
            return snapshots;
        }

        // An Update's old values, or why there are none.
        sealed class Snapshot
        {
            public Snapshot(TrackedChange change, string problem)
            {
                Change = change;
                Problem = problem;
            }

            public TrackedChange Change { get; }
            public string Problem { get; }
        }

        // The parameters BypassPlugins and BypassFlows give a write now: what a real write carries, what a simulated one records.
        List<KeyValuePair<string, object>> Bypass()
        {
            var parameters = new List<KeyValuePair<string, object>>();
            if (_bypassPlugins)
                parameters.Add(SyncOnly ? new KeyValuePair<string, object>(SyncPlugins, true) : new KeyValuePair<string, object>(BusinessLogic, "CustomSync,CustomAsync"));
            if (_bypassFlows) parameters.Add(new KeyValuePair<string, object>(Flows, true));
            return parameters;
        }

        bool SyncOnly
        {
            get { lock (_gate) return _syncOnly; }
        }

        // Sends a write. If Dataverse refuses BypassBusinessLogicExecution because the user lacks its privilege, sends it again with
        // the sync-only BypassCustomPluginExecution and warns once (spec 4.3). Not for ExecuteMultiple: its faults come back per
        // request, and sending it again could repeat the writes that went through.
        /// <param name="inner">The requests that carry the bypass parameters: a batch's, ExecuteAsync's; null for the request itself.</param>
        OrganizationResponse Send(OrganizationRequest request, IList<OrganizationRequest> inner)
        {
            try
            {
                return SendNow(request);
            }
            catch (FaultException<OrganizationServiceFault> fault) when (CanFallBack(request, inner, fault))
            {
                bool first;
                lock (_gate)
                {
                    first = !_syncOnly;
                    _syncOnly = true;
                }
                if (first)
                    _log("Warning: BypassPlugins: this user lacks the " + BusinessLogicPrivilege + " privilege, so XrmRun uses BypassCustomPluginExecution instead. "
                        + "Synchronous custom plugins are skipped; asynchronous plugins and workflows still run.");
                foreach (var write in inner ?? new[] { request })
                {
                    if (!write.Parameters.Remove(BusinessLogic)) continue;
                    write.Parameters[SyncPlugins] = true;
                }
                return SendNow(request);
            }
        }

        // The one place a request reaches the caller's service.
        OrganizationResponse SendNow(OrganizationRequest request) => SendNow(request, Caller);

        // Sends as <paramref name="user"/> (null: the connected user). Checked closed again by the sender, under its lock, right
        // before CallerId is set and the request leaves: the wrapper may have closed since Execute checked it.
        OrganizationResponse SendNow(OrganizationRequest request, SystemUser user) =>
            _sender.Send(request, user?.Id ?? Guid.Empty, () => ThrowIfClosed(request));

        // Spec 6.7: once closed (the steps' script survived a Force stop), a request is refused before it is judged or sent, and the
        // log says so while the run's log is still open. The script sees the exception a cancelled run's requests throw.
        void ThrowIfClosed(OrganizationRequest request)
        {
            if (!_closed) return;
            _log("Refused " + (request == null ? "a request" : Describe(request.RequestName, Target(request))) + " from the stopped script: it can send no more requests.");
            throw new RunCancelledException();
        }

        static bool CanFallBack(OrganizationRequest request, IList<OrganizationRequest> inner, FaultException<OrganizationServiceFault> fault)
        {
            if (request is ExecuteMultipleRequest) return false;
            var carried = (inner ?? new[] { request }).Any(r => r.Parameters.ContainsKey(BusinessLogic));
            return carried && Faults.MessageOf(fault).Contains(BusinessLogicPrivilege);
        }

        // The inner requests of ExecuteMultiple and ExecuteTransaction; null for any other request. An empty or nested batch is
        // classified Unknown, so DryRun never sends it: BatchRules.Check refuses it.
        static IList<OrganizationRequest> InnerRequests(OrganizationRequest request)
        {
            if (!MessageClassifier.IsBatch(request.RequestName)) return null;
            return (request.Parameters.TryGetValue("Requests", out var value) ? value as OrganizationRequestCollection : null) ?? new OrganizationRequestCollection();
        }

        // The one request an ExecuteAsync runs in the background, as a list (empty when it has none, which classifies it Unknown);
        // null for any other request.
        static IList<OrganizationRequest> BackgroundRequest(OrganizationRequest request)
        {
            if (!MessageClassifier.IsExecuteAsync(request.RequestName)) return null;
            return request.Parameters.TryGetValue("Request", out var value) && value is OrganizationRequest background ? new[] { background } : new OrganizationRequest[0];
        }

        // The request that does the work: an ExecuteAsync's background request, else the request itself.
        static OrganizationRequest Acting(OrganizationRequest request) => BackgroundRequest(request)?.FirstOrDefault() ?? request;

        // Spec 7.2: by the user's overrides and the SDK table, then the connection's Custom APIs for a name the table does not list.
        Category Classify(string message, IEnumerable<string> inner = null) => MessageClassifier.Classify(message, inner, IsCustomApi, _layerA.Overrides);

        // Reads the Custom API cache on first need. A customapi table Dataverse refuses to read (no privilege) leaves every such
        // message Unknown, which Layer A denies by default, and the log says so once.
        bool IsCustomApi(string message)
        {
            lock (_gate) if (_customApis == null || _customApisUnreadable) return false;
            try { return _customApis.Get().Contains(message); }
            catch (FaultException<OrganizationServiceFault> fault) { return Unreadable(message, Faults.MessageOf(fault)); }
            // A read that times out or loses the connection: the script's own request is not to blame, so it is judged as Unknown.
            catch (TimeoutException failed) { return Unreadable(message, failed.Message); }
            catch (CommunicationException failed) { return Unreadable(message, failed.Message); }
        }

        bool Unreadable(string message, string why)
        {
            bool first;
            lock (_gate)
            {
                first = !_customApisUnreadable;
                _customApisUnreadable = true;
            }
            if (first) _log("Warning: the Custom API list could not be read (" + why + "), so " + message + " and other messages the SDK does not list count as Unknown.");
            return false;
        }

        // Spec 7.3: refuses a request outside Layer A, and every request after it. A batch is checked as a whole before any of its
        // requests leaves: its first inner request outside Layer A blocks it, named with the batch. ExecuteAsync is checked by its
        // background request the same way; one without it is checked as itself (Unknown). An empty batch never gets here. A request
        // that needs approval waits for the user's answer once nothing else in it is refused; a refusal blocks it like a Deny.
        void CheckLayerA(OrganizationRequest request, IList<OrganizationRequest> inner, Category category)
        {
            var judged = inner == null || inner.Count == 0
                ? new[] { new Judged(category, Describe(request.RequestName, Target(request)), request.RequestName) }
                : inner.Select(r => new Judged(Classify(r.RequestName), Describe(r.RequestName, Target(r)) + " inside " + request.RequestName, r.RequestName)).ToArray();
            BlockReason Check(Judged j) => _layerA.CheckRequest(j.Category, j.Request, _dryRun, j.Message);
            bool Waits(Judged j) => _layerA.NeedsApproval(j.Category, _dryRun, j.Message);
            // A Deny anywhere blocks before the user is asked anything.
            var reason = judged.Where(j => !Waits(j)).Select(Check).FirstOrDefault(r => r != null);
            foreach (var waiting in judged)
            {
                if (reason != null) break;
                if (!Waits(waiting)) continue;
                _approvals.Ask(waiting.Category, waiting.Request, _dryRun, waiting.Message);
                reason = Check(waiting);
            }
            reason = reason ?? judged.Select(Check).FirstOrDefault(r => r != null);
            if (reason == null) return;
            lock (_gate) _blocked = _blocked ?? reason;
            throw new RunBlockedException(reason);
        }

        // A request as Layer A judges it: its category, its name in the log, its message.
        sealed class Judged
        {
            public Judged(Category category, string request, string message)
            {
                Category = category;
                Request = request;
                Message = message;
            }

            public Category Category { get; }
            public string Request { get; }
            public string Message { get; }
        }

        // "Update account <id>": the message and the record it targets, if any (a Create's record has no id yet).
        static string Describe(string message, EntityReference target) =>
            message + (target == null ? "" : " " + target.LogicalName + (target.Id == Guid.Empty ? "" : " " + target.Id));

        OrganizationResponse Simulate(OrganizationRequest request, Category category)
        {
            var response = EmptyResponse(request);
            var target = Target(request);
            var acting = Acting(request);
            // The background job the script may wait for: an id of its own, as a Create's.
            if (acting != request) response.Results["AsyncJobId"] = Guid.NewGuid();
            if (request is CreateRequest create)
            {
                var id = create.Target?.Id is Guid chosen && chosen != Guid.Empty ? chosen : Guid.NewGuid();
                response.Results["id"] = id;
                target = new EntityReference(create.Target?.LogicalName, id);
            }
            else if (request is CreateMultipleRequest createMultiple)
            {
                response.Results["Ids"] = (createMultiple.Targets?.Entities ?? Enumerable.Empty<Entity>()).Select(e => e.Id != Guid.Empty ? e.Id : Guid.NewGuid()).ToArray();
            }
            var runAs = NameOf(Caller);
            _log("[dry-run] " + Describe(acting.RequestName, target) + (acting == request ? "" : " inside " + request.RequestName) + " (" + category + ")" + (runAs == null ? "" : " as " + runAs));
            Record(request, category, target, simulated: true);
            return response;
        }

        void RecordReal(OrganizationRequest request, Category category, OrganizationResponse response, Dictionary<OrganizationRequest, Snapshot> snapshots)
        {
            var target = Target(request);
            var acting = Acting(request);
            // Spec 6.6: a request run in the background answers before it ran, so XrmRun has no id to track or old values to keep.
            if (acting != request && (acting is CreateRequest || acting is UpsertRequest || (acting is UpdateRequest && _tracker.SnapshotUpdates)))
                _log("Warning: " + Describe(acting.RequestName, target) + " inside " + request.RequestName + " runs in the background, so XrmRun can't undo it.");
            if (request is CreateRequest create && response is CreateResponse created)
            {
                target = new EntityReference(create.Target?.LogicalName, created.id);
                _tracker.Created(target);
            }
            // An Upsert that created its record says so, and names it (its id may come from an alternate key).
            else if (request is UpsertRequest && response is UpsertResponse upserted && upserted.RecordCreated && upserted.Target != null)
            {
                target = upserted.Target;
                _tracker.Created(target);
            }
            else if (request is DeleteRequest && target != null) _tracker.Deleted(target);
            else if (snapshots.TryGetValue(request, out var snapshot))
            {
                if (snapshot.Change != null) _tracker.Updated(snapshot.Change);
                else _log("Warning: TrackChanges: no old values for " + Describe(request.RequestName, target) + " (" + snapshot.Problem + "), so RollbackUpdates can't restore it.");
            }
            Record(request, category, target, simulated: false);
        }

        // A sent batch: each inner write that did not come back faulted.
        void RecordRealBatch(OrganizationRequest batch, IList<OrganizationRequest> inner, OrganizationResponse response, Dictionary<OrganizationRequest, Snapshot> snapshots)
        {
            var multiple = response as ExecuteMultipleResponse;
            var transaction = response as ExecuteTransactionResponse;
            // ExecuteMultiple stops at the first fault unless ContinueOnError: the requests after it never ran.
            var continueOnError = (batch as ExecuteMultipleRequest)?.Settings?.ContinueOnError ?? false;
            var firstFault = multiple?.Responses?.Where(r => r.Fault != null).Select(r => (int?)r.RequestIndex).Min();
            var untracked = 0;
            for (var index = 0; index < inner.Count; index++)
            {
                var category = Classify(inner[index].RequestName);
                if (category == Category.Read) continue;
                var item = multiple?.Responses?.FirstOrDefault(r => r.RequestIndex == index);
                if (item?.Fault != null || (!continueOnError && firstFault < index)) continue;
                var innerResponse = item?.Response ?? (transaction?.Responses != null && index < transaction.Responses.Count ? transaction.Responses[index] : null);
                if (inner[index] is CreateRequest && innerResponse == null) untracked++;
                RecordReal(inner[index], category, innerResponse, snapshots);
            }
            // Spec 6.6: only the ids Dataverse sent back are tracked.
            if (untracked > 0)
                _log("Warning: " + untracked + (untracked == 1 ? " create inside " + batch.RequestName + " came back without its id" : " creates inside " + batch.RequestName + " came back without their ids")
                    + " (ReturnResponses is off), so DeleteTracked can't delete " + (untracked == 1 ? "it." : "them."));
        }

        void Record(OrganizationRequest request, Category category, EntityReference target, bool simulated)
        {
            // No id rather than an empty one (a real Create in a batch that returns no responses).
            var id = target == null || target.Id == Guid.Empty ? (Guid?)null : target.Id;
            // The parameters XrmRun gives a write (after a fallback, the sync-only one), never ones the script set itself.
            // Spec 7.2: a write that acts outside Dataverse carries its kind; an ExecuteAsync, the kind of its background request.
            _writes.Add(new WriteRecord(request.RequestName, category, target?.LogicalName, id, simulated, Bypass(), NameOf(Caller), MessageClassifier.ExternalSendOf(Acting(request).RequestName)));
        }

        // The run's writes, real or simulated, in order: one list for every wrapper of the run.
        sealed class WriteList
        {
            readonly object _gate = new object();
            readonly List<WriteRecord> _writes = new List<WriteRecord>();
            readonly Action<WriteRecord> _onWrite;

            /// <param name="onWrite">Called with each write as it is added (writes.json), under this list's lock.</param>
            public WriteList(Action<WriteRecord> onWrite) => _onWrite = onWrite;

            public IReadOnlyList<WriteRecord> All
            {
                get { lock (_gate) return _writes.ToList(); }
            }

            public void Add(WriteRecord write)
            {
                // A Force stop never leaves writes.json half written.
                Uninterruptible.Run(() =>
                {
                    lock (_gate)
                    {
                        _writes.Add(write);
                        _onWrite(write);
                    }
                });
            }
        }

        // The record a request targets: its Target parameter, as a reference or an entity, or the email a SendEmail sends. An
        // ExecuteAsync targets what its background request targets.
        static EntityReference Target(OrganizationRequest request)
        {
            request = Acting(request);
            if (request.Parameters.TryGetValue("Target", out var target))
            {
                if (target is EntityReference reference) return reference;
                if (target is Entity entity) return new EntityReference(entity.LogicalName, entity.Id);
                return null;
            }
            // Typed or not, a SendEmail names its email in EmailId.
            return string.Equals(request.RequestName, "SendEmail", StringComparison.OrdinalIgnoreCase) && request.Parameters.TryGetValue("EmailId", out var email) && email is Guid id
                ? new EntityReference("email", id) : null;
        }

        // An empty response of the request's own type (XxxRequest -> XxxResponse), so the script's cast works; else a plain one.
        static OrganizationResponse EmptyResponse(OrganizationRequest request)
        {
            var type = request.GetType();
            OrganizationResponse response = null;
            if (type != typeof(OrganizationRequest) && type.FullName.EndsWith("Request", StringComparison.Ordinal))
            {
                var responseType = type.Assembly.GetType(type.FullName.Substring(0, type.FullName.Length - "Request".Length) + "Response");
                if (responseType != null && typeof(OrganizationResponse).IsAssignableFrom(responseType) && responseType.GetConstructor(Type.EmptyTypes) != null)
                    response = (OrganizationResponse)Activator.CreateInstance(responseType);
            }
            response = response ?? new OrganizationResponse();
            response.ResponseName = request.RequestName;
            return response;
        }
    }
}
