using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;

namespace XrmRun.Host.Fake
{
    /// <summary>
    /// Wraps any <see cref="IOrganizationService"/> (the fake, or a real connection) and records every request sent, whether it
    /// succeeds or is refused. The shortcut methods are recorded as their named request. Tests assert on these requests, which
    /// hold on both targets. Its CallerId goes to the wrapped service, which must implement <see cref="ICallerIdService"/> to take
    /// one other than the connected user's.
    /// </summary>
    public sealed class RecordingOrganizationService : ICallerIdService
    {
        readonly IOrganizationService _inner;
        readonly object _gate = new object();
        readonly List<OrganizationRequest> _requests = new List<OrganizationRequest>();
        readonly List<Guid> _callers = new List<Guid>();

        public RecordingOrganizationService(IOrganizationService inner)
        {
            _inner = inner;
        }

        public IReadOnlyList<OrganizationRequest> Requests
        {
            get { lock (_gate) return _requests.ToList(); }
        }

        /// <summary>The CallerId each of <see cref="Requests"/> was sent with, in the same order; <see cref="Guid.Empty"/> for the connected user.</summary>
        public IReadOnlyList<Guid> Callers
        {
            get { lock (_gate) return _callers.ToList(); }
        }

        /// <exception cref="NotSupportedException">Setting a user while the wrapped service can't impersonate.</exception>
        public Guid CallerId
        {
            get => (_inner as ICallerIdService)?.CallerId ?? Guid.Empty;
            set
            {
                if (_inner is ICallerIdService impersonating) impersonating.CallerId = value;
                else if (value != Guid.Empty) throw new NotSupportedException("The wrapped service can't send requests as another user.");
            }
        }

        void Record(OrganizationRequest request)
        {
            lock (_gate)
            {
                _requests.Add(request);
                _callers.Add(CallerId);
            }
        }

        public Guid Create(Entity entity)
        {
            Record(new CreateRequest { Target = entity });
            return _inner.Create(entity);
        }

        public Entity Retrieve(string entityName, Guid id, ColumnSet columnSet)
        {
            Record(new RetrieveRequest { Target = new EntityReference(entityName, id), ColumnSet = columnSet });
            return _inner.Retrieve(entityName, id, columnSet);
        }

        public void Update(Entity entity)
        {
            Record(new UpdateRequest { Target = entity });
            _inner.Update(entity);
        }

        public void Delete(string entityName, Guid id)
        {
            Record(new DeleteRequest { Target = new EntityReference(entityName, id) });
            _inner.Delete(entityName, id);
        }

        public void Associate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities)
        {
            Record(new AssociateRequest { Target = new EntityReference(entityName, entityId), Relationship = relationship, RelatedEntities = relatedEntities });
            _inner.Associate(entityName, entityId, relationship, relatedEntities);
        }

        public void Disassociate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities)
        {
            Record(new DisassociateRequest { Target = new EntityReference(entityName, entityId), Relationship = relationship, RelatedEntities = relatedEntities });
            _inner.Disassociate(entityName, entityId, relationship, relatedEntities);
        }

        public EntityCollection RetrieveMultiple(QueryBase query)
        {
            Record(new RetrieveMultipleRequest { Query = query });
            return _inner.RetrieveMultiple(query);
        }

        public OrganizationResponse Execute(OrganizationRequest request)
        {
            Record(request);
            return _inner.Execute(request);
        }
    }
}
