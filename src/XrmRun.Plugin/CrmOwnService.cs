using System;
using System.Collections.Generic;
using McTools.Xrm.Connection;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Microsoft.Xrm.Tooling.Connector;
using XrmRun.Host;

namespace XrmRun.Plugin
{
    /// <summary>
    /// A run's own <see cref="CrmServiceClient"/> (spec 6.4), never the one XrmToolBox shares: the Host sets CallerId on it for
    /// RunAs, As and TryAs, and puts it back when the run ends. The run disposes it.
    /// </summary>
    sealed class CrmOwnService : ICallerIdService, IDisposable
    {
        public const string NoOwnService = "This connection type can't give XrmRun its own service; reconnect with OAuth.";

        readonly CrmServiceClient _client;

        CrmOwnService(CrmServiceClient client) => _client = client;

        /// <summary>
        /// The ways a run opens its own service on a real connection, for <see cref="RunRequest.OwnService"/>: a Clone of the
        /// service XrmToolBox handed over (OAuth connections only; it may give null), else a new client built from a copy of the
        /// connection. Nothing connects here: the run calls them on its own thread.
        /// </summary>
        public static IReadOnlyList<OwnServiceWay> Ways(IOrganizationService shared, ConnectionDetail detail) => new[]
        {
            new OwnServiceWay("Clone of the connection", () => Ready((shared as CrmServiceClient)?.Clone())),
            new OwnServiceWay("new client from a copy of the connection", () => detail == null ? null : Ready(NewClient(detail))),
        };

        // GetCrmServiceClient(forceNewService: true) stores the client it builds in its ConnectionDetail, in place of the one XrmToolBox
        // shares (and clears it when it fails), so it is called on a copy. The copy keeps the original id, under which the connection's
        // token cache is kept (a new id would ask the user to sign in again); Layer A never reads the copy.
        static CrmServiceClient NewClient(ConnectionDetail detail)
        {
            var copy = (ConnectionDetail)detail.Clone();
            copy.ConnectionId = detail.ConnectionId;
            return copy.GetCrmServiceClient(forceNewService: true);
        }

        static CrmOwnService Ready(CrmServiceClient client)
        {
            if (client == null) return null;
            if (client.IsReady) return new CrmOwnService(client);
            client.Dispose();
            return null;
        }

        public Guid CallerId
        {
            get => _client.CallerId;
            set => _client.CallerId = value;
        }

        public Guid Create(Entity entity) => _client.Create(entity);
        public Entity Retrieve(string entityName, Guid id, ColumnSet columnSet) => _client.Retrieve(entityName, id, columnSet);
        public void Update(Entity entity) => _client.Update(entity);
        public void Delete(string entityName, Guid id) => _client.Delete(entityName, id);
        public OrganizationResponse Execute(OrganizationRequest request) => _client.Execute(request);
        public void Associate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) =>
            _client.Associate(entityName, entityId, relationship, relatedEntities);
        public void Disassociate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) =>
            _client.Disassociate(entityName, entityId, relationship, relatedEntities);
        public EntityCollection RetrieveMultiple(QueryBase query) => _client.RetrieveMultiple(query);

        public void Dispose() => _client.Dispose();
    }
}
