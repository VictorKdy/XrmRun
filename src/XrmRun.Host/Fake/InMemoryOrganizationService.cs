using System;
using System.Collections.Generic;
using System.Linq;
using System.ServiceModel;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;

namespace XrmRun.Host.Fake
{
    /// <summary>
    /// In-memory stand-in for Dataverse, used by the Host tests and by the self-test (XRMRUN_FAKE_SERVICE=1).
    /// It is strict: it refuses what Dataverse would refuse (an empty id, a missing record, a request type it does not model),
    /// so a script that passes here is not passing on leniency. Wrap it in <see cref="RecordingOrganizationService"/> to see the requests.
    /// </summary>
    public sealed class InMemoryOrganizationService : ICallerIdService
    {
        readonly object _gate = new object();
        readonly Dictionary<string, Entity> _records = new Dictionary<string, Entity>();
        // The privileges each sample role holds (made up); "*" holds them all.
        readonly Dictionary<Guid, HashSet<string>> _rolePrivileges = new Dictionary<Guid, HashSet<string>>();

        static string Key(string logicalName, Guid id) => logicalName + "/" + id.ToString("D");

        static Exception Refuse(string message) =>
            new FaultException<OrganizationServiceFault>(new OrganizationServiceFault { Message = message }, new FaultReason(message));

        static Exception Refuse(int errorCode, string message) =>
            new FaultException<OrganizationServiceFault>(new OrganizationServiceFault { ErrorCode = errorCode, Message = message }, new FaultReason(message));

        // Dataverse's error codes (learn.microsoft.com/power-apps/developer/data-platform/reference/web-service-error-codes).
        const int PrivilegeDenied = unchecked((int)0x80040220);
        const int UserDisabled = unchecked((int)0x80040225);

        /// <summary>
        /// The systemuser the next requests run as (spec 4.3, 5); <see cref="Guid.Empty"/> for the connected user, who holds every
        /// privilege. Another user must exist and be enabled, and needs the privilege a request asks for through one of its roles:
        /// prvCreate, prvRead, prvWrite or prvDelete and the table (<c>prvCreateAccount</c>), the way Dataverse names them. Only
        /// Create, Retrieve, RetrieveMultiple, Update, Delete and Upsert are checked.
        /// </summary>
        public Guid CallerId { get; set; }

        // Refuses the request as Dataverse does when the user it runs as lacks the privilege, or can't be impersonated.
        void Authorize(string verb, string table)
        {
            var caller = CallerId;
            if (caller == Guid.Empty || string.IsNullOrWhiteSpace(table)) return;
            lock (_gate)
            {
                if (!_records.TryGetValue(Key("systemuser", caller), out var user)) throw Refuse("systemuser With Id = " + caller.ToString("D") + " Does Not Exist");
                if (user.GetAttributeValue<bool>("isdisabled"))
                    throw Refuse(UserDisabled, "The specified user(Id = " + caller.ToString("D") + ") is disabled. Consider enabling this user.");
                var privilege = "prv" + verb + (table == "systemuser" ? "User" : char.ToUpperInvariant(table[0]) + table.Substring(1));
                var held = _records.Values.Where(r => r.LogicalName == "systemuserroles" && r.GetAttributeValue<Guid>("systemuserid") == caller)
                    .Select(r => r.GetAttributeValue<Guid>("roleid"))
                    .SelectMany(role => _rolePrivileges.TryGetValue(role, out var privileges) ? privileges : Enumerable.Empty<string>());
                if (held.Any(p => p == "*" || p == privilege)) return;
                throw Refuse(PrivilegeDenied, "Principal user(Id = " + caller.ToString("D") + ") is missing " + privilege + " privilege on " + table
                    + " entity(OTC=0). Consider adding missing privilege to one of the principal (user/team) roles for the request to succeed.");
            }
        }

        static void RequireName(string logicalName)
        {
            if (string.IsNullOrWhiteSpace(logicalName)) throw Refuse("The table logical name is required.");
        }

        public Guid Create(Entity entity)
        {
            if (entity == null) throw Refuse("Required member 'Target' is missing.");
            RequireName(entity.LogicalName);
            Authorize("Create", entity.LogicalName);
            lock (_gate)
            {
                var stored = Clone(entity);
                if (stored.Id == Guid.Empty) stored.Id = Guid.NewGuid();
                if (_records.ContainsKey(Key(stored.LogicalName, stored.Id))) throw Refuse("Cannot insert duplicate key: " + stored.Id.ToString("D") + ".");
                _records[Key(stored.LogicalName, stored.Id)] = stored;
                return stored.Id;
            }
        }

        public Entity Retrieve(string entityName, Guid id, ColumnSet columnSet)
        {
            RequireName(entityName);
            if (id == Guid.Empty) throw Refuse("The record id is required.");
            if (columnSet == null) throw Refuse("Required member 'ColumnSet' is missing.");
            Authorize("Read", entityName);
            lock (_gate)
            {
                Entity found;
                if (!_records.TryGetValue(Key(entityName, id), out found))
                    throw Refuse(entityName + " With Id = " + id.ToString("D") + " Does Not Exist");
                return Project(found, columnSet);
            }
        }

        // Like Dataverse: only the columns asked for, and an empty column is left out; the primary id column always comes back
        // (named <table>id, as for most tables).
        static Entity Project(Entity found, ColumnSet columnSet)
        {
            var copy = new Entity(found.LogicalName, found.Id);
            foreach (var attribute in found.Attributes)
                if (attribute.Value != null && (columnSet.AllColumns || columnSet.Columns.Contains(attribute.Key))) copy[attribute.Key] = attribute.Value;
            copy[found.LogicalName + "id"] = found.Id;
            return copy;
        }

        public void Update(Entity entity)
        {
            if (entity == null) throw Refuse("Required member 'Target' is missing.");
            RequireName(entity.LogicalName);
            if (entity.Id == Guid.Empty) throw Refuse("Update requires the record id.");
            Authorize("Write", entity.LogicalName);
            lock (_gate)
            {
                Entity found;
                if (!_records.TryGetValue(Key(entity.LogicalName, entity.Id), out found))
                    throw Refuse(entity.LogicalName + " With Id = " + entity.Id.ToString("D") + " Does Not Exist");
                foreach (var attribute in entity.Attributes) found[attribute.Key] = attribute.Value;
            }
        }

        public void Delete(string entityName, Guid id)
        {
            RequireName(entityName);
            if (id == Guid.Empty) throw Refuse("Delete requires the record id.");
            Authorize("Delete", entityName);
            lock (_gate)
            {
                if (!_records.Remove(Key(entityName, id)))
                    throw Refuse(entityName + " With Id = " + id.ToString("D") + " Does Not Exist");
                // The record's files go with it.
                foreach (var file in _files.Keys.Where(k => k.StartsWith(Key(entityName, id) + "/", StringComparison.Ordinal)).ToList()) _files.Remove(file);
            }
        }

        public void Associate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities)
        {
            RequireName(entityName);
            if (entityId == Guid.Empty) throw Refuse("Associate requires the record id.");
            if (relationship == null || string.IsNullOrWhiteSpace(relationship.SchemaName)) throw Refuse("Required member 'Relationship' is missing.");
            if (relatedEntities == null || relatedEntities.Count == 0) throw Refuse("Required member 'RelatedEntities' is missing.");
        }

        public void Disassociate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities)
        {
            Associate(entityName, entityId, relationship, relatedEntities);
        }

        public EntityCollection RetrieveMultiple(QueryBase query)
        {
            if (query is QueryExpression expression)
            {
                Authorize("Read", expression.EntityName);
                return Query(expression);
            }
            if (!(query is FetchExpression || query is QueryByAttribute))
                throw Refuse("The fake service does not model a query of type " + (query?.GetType().Name ?? "null") + ".");
            // FetchXML and QueryByAttribute are not evaluated: they find nothing.
            return new EntityCollection();
        }

        // A QueryExpression on one table: Equal and NotEqual conditions in And / Or filters, orders, TopCount and the column set.
        // The rest (link-entities, other operators) is refused rather than answered loosely.
        EntityCollection Query(QueryExpression query)
        {
            RequireName(query.EntityName);
            if (query.LinkEntities.Count > 0) throw Refuse("The fake service does not model link-entities.");
            lock (_gate)
            {
                IEnumerable<Entity> rows = _records.Values.Where(r => r.LogicalName == query.EntityName && Matches(r, query.Criteria)).ToList();
                IOrderedEnumerable<Entity> ordered = null;
                foreach (var order in query.Orders)
                {
                    Func<Entity, object> key = r => r.Contains(order.AttributeName) ? r[order.AttributeName] : null;
                    var descending = order.OrderType == OrderType.Descending;
                    ordered = ordered == null
                        ? (descending ? rows.OrderByDescending(key, ValueComparer.Instance) : rows.OrderBy(key, ValueComparer.Instance))
                        : (descending ? ordered.ThenByDescending(key, ValueComparer.Instance) : ordered.ThenBy(key, ValueComparer.Instance));
                }
                rows = ordered ?? rows;
                if (query.TopCount is int top) rows = rows.Take(top);
                return new EntityCollection(rows.Select(r => Project(r, query.ColumnSet ?? new ColumnSet())).ToList()) { EntityName = query.EntityName };
            }
        }

        static bool Matches(Entity row, FilterExpression filter)
        {
            var results = filter.Conditions.Select(c => Matches(row, c)).Concat(filter.Filters.Select(f => Matches(row, f))).ToList();
            return filter.FilterOperator == LogicalOperator.Or ? results.Count == 0 || results.Any(r => r) : results.All(r => r);
        }

        static bool Matches(Entity row, ConditionExpression condition)
        {
            if (condition.Operator != ConditionOperator.Equal && condition.Operator != ConditionOperator.NotEqual)
                throw Refuse("The fake service does not model the condition operator " + condition.Operator + ".");
            if (condition.Values.Count != 1) throw Refuse("The " + condition.Operator + " condition on " + condition.AttributeName + " takes one value.");
            // The primary id column (<table>id) is the record's id, as in Dataverse.
            var value = condition.AttributeName == row.LogicalName + "id" ? row.Id : row.Contains(condition.AttributeName) ? row[condition.AttributeName] : null;
            var equal = ValueComparer.Instance.Compare(value, condition.Values[0]) == 0;
            return condition.Operator == ConditionOperator.Equal ? equal : !equal;
        }

        // Like Dataverse: text compares without case, a lookup by its id, a choice by its number, money by its amount. Values of
        // other types than the column's are refused.
        sealed class ValueComparer : IComparer<object>
        {
            public static readonly ValueComparer Instance = new ValueComparer();

            public int Compare(object x, object y)
            {
                x = Plain(x);
                y = Plain(y);
                if (x == null || y == null) return x == null ? (y == null ? 0 : -1) : 1;
                if (x is string xs && y is string ys) return string.Compare(xs, ys, StringComparison.OrdinalIgnoreCase);
                if (x.GetType() != y.GetType() || !(x is IComparable comparable))
                    throw Refuse("The fake service does not compare a " + x.GetType().Name + " with a " + y.GetType().Name + ".");
                return comparable.CompareTo(y);
            }

            static object Plain(object value)
            {
                switch (value)
                {
                    case EntityReference reference: return reference.Id;
                    case OptionSetValue choice: return choice.Value;
                    case Money money: return money.Value;
                    default: return value;
                }
            }
        }

        /// <summary>
        /// Adds made-up Contoso systemusers for the user picker (spec 10.6), one of them disabled, with made-up security roles
        /// (role and systemuserroles rows) and the privileges <see cref="CallerId"/> checks: a Salesperson creates, reads and writes
        /// accounts and contacts but deletes neither, a Sales Manager also deletes them, a Customer Service Representative only
        /// reads them, a System Administrator holds every privilege. Returns this service.
        /// </summary>
        public InMemoryOrganizationService AddSampleUsers()
        {
            var salesFr = new EntityReference("businessunit", new Guid("1b0e5a52-6f0c-4f2a-9a43-3c7d0e9b1a01")) { Name = "Sales FR" };
            var support = new EntityReference("businessunit", new Guid("1b0e5a52-6f0c-4f2a-9a43-3c7d0e9b1a02")) { Name = "Support" };
            var root = new EntityReference("businessunit", new Guid("1b0e5a52-6f0c-4f2a-9a43-3c7d0e9b1a03")) { Name = "Contoso" };
            Guid Role(string id, string name, params string[] privileges)
            {
                var roleId = Create(new Entity("role", new Guid(id)) { ["name"] = name });
                lock (_gate) _rolePrivileges[roleId] = new HashSet<string>(privileges);
                return roleId;
            }
            var salesperson = Role("5a7c2e90-1d4b-4e6f-8a01-2b3c4d5e6f01", "Salesperson",
                "prvReadAccount", "prvCreateAccount", "prvWriteAccount", "prvReadContact", "prvCreateContact", "prvWriteContact");
            var salesManager = Role("5a7c2e90-1d4b-4e6f-8a01-2b3c4d5e6f02", "Sales Manager",
                "prvReadAccount", "prvCreateAccount", "prvWriteAccount", "prvDeleteAccount", "prvReadContact", "prvCreateContact", "prvWriteContact", "prvDeleteContact");
            var serviceRep = Role("5a7c2e90-1d4b-4e6f-8a01-2b3c4d5e6f03", "Customer Service Representative", "prvReadAccount", "prvReadContact");
            var admin = Role("5a7c2e90-1d4b-4e6f-8a01-2b3c4d5e6f04", "System Administrator", "*");
            void User(string id, string fullName, string email, EntityReference businessUnit, Guid[] roles, bool disabled = false)
            {
                Create(new Entity("systemuser", new Guid(id))
                {
                    ["fullname"] = fullName, ["domainname"] = email, ["internalemailaddress"] = email, ["businessunitid"] = businessUnit, ["isdisabled"] = disabled
                });
                foreach (var role in roles) Create(new Entity("systemuserroles") { ["systemuserid"] = new Guid(id), ["roleid"] = role });
            }
            User("3d9f6c11-8a2b-4c55-b0e1-5f2a7d9c0b01", "Test Sales Rep", "rep.test@contoso.com", salesFr, new[] { salesperson });
            User("7c1e9a40-2b5d-4f0e-9d33-0a8b6e21f4c7", "Test Sales Manager", "manager.test@contoso.com", salesFr, new[] { salesperson, salesManager });
            User("3d9f6c11-8a2b-4c55-b0e1-5f2a7d9c0b03", "Test Support Agent", "support.test@contoso.com", support, new[] { serviceRep });
            User("3d9f6c11-8a2b-4c55-b0e1-5f2a7d9c0b04", "Integration user", "svc.integration@contoso.com", root, new[] { admin });
            User("3d9f6c11-8a2b-4c55-b0e1-5f2a7d9c0b05", "Dev Admin", "admin.dev@contoso.com", root, new[] { admin });
            User("3d9f6c11-8a2b-4c55-b0e1-5f2a7d9c0b06", "Former Employee", "former.employee@contoso.com", salesFr, new[] { salesperson }, disabled: true);
            return this;
        }

        /// <summary>
        /// Adds made-up customapi rows (spec 7.2, 10.5): three Contoso ones (an action bound to account, a function, a global action)
        /// and two managed Microsoft-looking ones. Returns this service.
        /// </summary>
        public InMemoryOrganizationService AddSampleCustomApis()
        {
            void Api(string uniqueName, string displayName, bool isFunction, string boundEntity, bool managed) =>
                Create(new Entity("customapi")
                {
                    ["uniquename"] = uniqueName, ["name"] = uniqueName, ["displayname"] = displayName, ["isfunction"] = isFunction,
                    ["bindingtype"] = new OptionSetValue(boundEntity == null ? 0 : 1), ["boundentitylogicalname"] = boundEntity, ["ismanaged"] = managed
                });
            Api("contoso_RecalculateScore", "Recalculate score", false, "account", false);
            Api("contoso_GetScoreHistory", "Get score history", true, null, false);
            Api("contoso_ArchiveOldCases", "Archive old cases", false, null, false);
            Api("msdyn_ProcessQueue", "Process queue", false, null, true);
            Api("msdyn_RetrieveTemplate", "Retrieve template", true, null, true);
            return this;
        }

        /// <summary>
        /// Adds made-up sdkmessage rows, as an environment lists its messages: two the tool lists (Create, SendEmail), the Custom API
        /// contoso_RecalculateScore (the table holds Custom APIs too), and two names the tool does not know.
        /// </summary>
        public InMemoryOrganizationService AddSampleSdkMessages()
        {
            foreach (var name in new[] { "Create", "SendEmail", "contoso_RecalculateScore", "RetrieveContosoInsights", "SyncContosoFeatures" })
                Create(new Entity("sdkmessage") { ["name"] = name });
            return this;
        }

        bool IsCustomApi(string message)
        {
            lock (_gate)
                return _records.Values.Any(r => r.LogicalName == "customapi" && string.Equals(r.GetAttributeValue<string>("uniquename"), message, StringComparison.OrdinalIgnoreCase));
        }

        public OrganizationResponse Execute(OrganizationRequest request)
        {
            if (request == null) throw Refuse("Required member 'Request' is missing.");
            // Only the messages the fake models: anything else is refused instead of answered with an empty response.
            if (request is CreateRequest create) return Respond(new CreateResponse(), "id", Create(create.Target));
            if (request is UpdateRequest update) { Update(update.Target); return new UpdateResponse(); }
            if (request is UpsertRequest upsert) return Upsert(upsert.Target);
            if (request is DeleteRequest delete) { Delete(delete.Target?.LogicalName, delete.Target?.Id ?? Guid.Empty); return new DeleteResponse(); }
            if (request is RetrieveRequest retrieve) return Respond(new RetrieveResponse(), "Entity", Retrieve(retrieve.Target?.LogicalName, retrieve.Target?.Id ?? Guid.Empty, retrieve.ColumnSet));
            if (request is RetrieveMultipleRequest many) return Respond(new RetrieveMultipleResponse(), "EntityCollection", RetrieveMultiple(many.Query));
            if (request is AssociateRequest associate)
            {
                Associate(associate.Target?.LogicalName, associate.Target?.Id ?? Guid.Empty, associate.Relationship, associate.RelatedEntities);
                return new AssociateResponse();
            }
            if (request is DisassociateRequest disassociate)
            {
                Disassociate(disassociate.Target?.LogicalName, disassociate.Target?.Id ?? Guid.Empty, disassociate.Relationship, disassociate.RelatedEntities);
                return new DisassociateResponse();
            }
            if (request is ExecuteMultipleRequest multiple) return ExecuteBatch(multiple, multiple.Requests);
            if (request is ExecuteTransactionRequest transaction) return ExecuteBatch(transaction, transaction.Requests);
            // Dataverse queues the request as a system job and answers its id; the fake runs it at once.
            if (request is ExecuteAsyncRequest background)
            {
                if (background.Request == null) throw Refuse("Required member 'Request' is missing.");
                Execute(background.Request);
                return Respond(new ExecuteAsyncResponse(), "AsyncJobId", Guid.NewGuid());
            }
            switch (request.RequestName)
            {
                case "InitializeFileBlocksUpload": return InitializeUpload(request);
                case "UploadBlock": return UploadBlock(request);
                case "CommitFileBlocksUpload": return CommitUpload(request);
                case "InitializeFileBlocksDownload": return InitializeDownload(request);
                case "DownloadBlock": return DownloadBlock(request);
                case "SendEmail": return SendEmail(request);
                // The fake has no customizations to publish: it answers as Dataverse does once it published them all.
                case "PublishAllXml": return new PublishAllXmlResponse();
            }
            // A Custom API in the customapi table runs, as one without a plugin does in Dataverse: it does nothing and answers empty.
            if (IsCustomApi(request.RequestName)) return new OrganizationResponse { ResponseName = request.RequestName };
            throw Refuse("The fake service does not model the request " + request.RequestName + ".");
        }

        // SendEmail on an existing email: it becomes Completed, Sent (IssueSend false: marked sent, nothing delivered) or Pending
        // Send (IssueSend true: Dataverse's mail server delivers it later). The fake delivers nothing either way.
        OrganizationResponse SendEmail(OrganizationRequest request)
        {
            var id = request.Parameters.TryGetValue("EmailId", out var value) && value is Guid guid ? guid : Guid.Empty;
            if (id == Guid.Empty) throw Refuse("Required member 'EmailId' is missing.");
            var issueSend = request.Parameters.TryGetValue("IssueSend", out var issue) && issue is bool flag && flag;
            Entity email;
            lock (_gate)
            {
                if (!_records.TryGetValue(Key("email", id), out email)) throw Refuse("email With Id = " + id.ToString("D") + " Does Not Exist");
                email["statecode"] = new OptionSetValue(1);
                email["statuscode"] = new OptionSetValue(issueSend ? 6 : 3);
            }
            return Respond(new SendEmailResponse(), "Subject", email.GetAttributeValue<string>("subject"));
        }

        // File columns, with the SDK's block messages (typed or not, they carry the same parameters). The fake has no metadata:
        // any column of an existing record takes a file. Blocks are at most 4 MB, as in Dataverse.
        const int MaxBlock = 4 * 1024 * 1024;
        readonly Dictionary<string, StoredFile> _files = new Dictionary<string, StoredFile>();
        readonly Dictionary<string, PendingUpload> _uploads = new Dictionary<string, PendingUpload>();
        readonly Dictionary<string, StoredFile> _downloads = new Dictionary<string, StoredFile>();

        sealed class StoredFile
        {
            public string Name;
            public byte[] Content;
        }

        sealed class PendingUpload
        {
            public string FileKey;
            public readonly Dictionary<string, byte[]> Blocks = new Dictionary<string, byte[]>();
        }

        static T Required<T>(OrganizationRequest request, string name) where T : class =>
            request.Parameters.TryGetValue(name, out var value) && value is T typed ? typed : throw Refuse("Required member '" + name + "' is missing.");

        static long RequiredLong(OrganizationRequest request, string name) =>
            request.Parameters.TryGetValue(name, out var value) && (value is long || value is int) ? Convert.ToInt64(value) : throw Refuse("Required member '" + name + "' is missing.");

        // The file key of an existing record's column.
        string FileKey(OrganizationRequest request)
        {
            var target = Required<EntityReference>(request, "Target");
            var column = Required<string>(request, "FileAttributeName");
            if (!_records.ContainsKey(Key(target.LogicalName, target.Id)))
                throw Refuse(target.LogicalName + " With Id = " + target.Id.ToString("D") + " Does Not Exist");
            return Key(target.LogicalName, target.Id) + "/" + column;
        }

        OrganizationResponse InitializeUpload(OrganizationRequest request)
        {
            Required<string>(request, "FileName");
            lock (_gate)
            {
                var token = Guid.NewGuid().ToString("N");
                _uploads[token] = new PendingUpload { FileKey = FileKey(request) };
                return Respond(new OrganizationResponse { ResponseName = request.RequestName }, "FileContinuationToken", token);
            }
        }

        OrganizationResponse UploadBlock(OrganizationRequest request)
        {
            var blockId = Required<string>(request, "BlockId");
            var data = Required<byte[]>(request, "BlockData");
            if (data.Length > MaxBlock) throw Refuse("A block can't be larger than 4 MB.");
            lock (_gate)
            {
                if (!_uploads.TryGetValue(Required<string>(request, "FileContinuationToken"), out var upload)) throw Refuse("The file continuation token is not valid.");
                upload.Blocks[blockId] = data;
                return new OrganizationResponse { ResponseName = request.RequestName };
            }
        }

        OrganizationResponse CommitUpload(OrganizationRequest request)
        {
            var name = Required<string>(request, "FileName");
            Required<string>(request, "MimeType");
            var blockList = Required<string[]>(request, "BlockList");
            lock (_gate)
            {
                var token = Required<string>(request, "FileContinuationToken");
                if (!_uploads.TryGetValue(token, out var upload)) throw Refuse("The file continuation token is not valid.");
                if (blockList.Any(b => !upload.Blocks.ContainsKey(b))) throw Refuse("The block list names a block that was not uploaded.");
                var content = new System.IO.MemoryStream();
                foreach (var block in blockList) content.Write(upload.Blocks[block], 0, upload.Blocks[block].Length);
                _uploads.Remove(token);
                _files[upload.FileKey] = new StoredFile { Name = name, Content = content.ToArray() };
                var response = Respond(new OrganizationResponse { ResponseName = request.RequestName }, "FileId", Guid.NewGuid());
                response.Results["FileSizeInBytes"] = content.Length;
                return response;
            }
        }

        OrganizationResponse InitializeDownload(OrganizationRequest request)
        {
            lock (_gate)
            {
                var key = FileKey(request);
                if (!_files.TryGetValue(key, out var file))
                    throw Refuse("No file attachment found for attribute: " + Required<string>(request, "FileAttributeName") + ".");
                var token = Guid.NewGuid().ToString("N");
                _downloads[token] = file;
                var response = Respond(new OrganizationResponse { ResponseName = request.RequestName }, "FileContinuationToken", token);
                response.Results["FileSizeInBytes"] = (long)file.Content.Length;
                response.Results["FileName"] = file.Name;
                response.Results["IsChunkingSupported"] = true;
                return response;
            }
        }

        OrganizationResponse DownloadBlock(OrganizationRequest request)
        {
            var offset = RequiredLong(request, "Offset");
            var length = RequiredLong(request, "BlockLength");
            if (length <= 0 || length > MaxBlock) throw Refuse("BlockLength must be between 1 byte and 4 MB.");
            lock (_gate)
            {
                if (!_downloads.TryGetValue(Required<string>(request, "FileContinuationToken"), out var file)) throw Refuse("The file continuation token is not valid.");
                if (offset < 0 || offset >= file.Content.Length) throw Refuse("Offset is past the end of the file.");
                var data = new byte[Math.Min(length, file.Content.Length - offset)];
                Buffer.BlockCopy(file.Content, (int)offset, data, 0, data.Length);
                return Respond(new OrganizationResponse { ResponseName = request.RequestName }, "Data", data);
            }
        }

        // Like Dataverse: updates the record if it exists, else creates it with that id; the response says which and names it.
        // The fake models no alternate keys, so a record named by a key is refused rather than matched loosely.
        UpsertResponse Upsert(Entity entity)
        {
            if (entity == null) throw Refuse("Required member 'Target' is missing.");
            RequireName(entity.LogicalName);
            if (entity.Id == Guid.Empty)
                throw Refuse(entity.KeyAttributes.Count == 0 ? "Upsert requires the record id or an alternate key." : "The fake service does not model alternate keys.");
            lock (_gate)
            {
                var exists = _records.ContainsKey(Key(entity.LogicalName, entity.Id));
                if (exists) Update(entity);
                else Create(entity);
                var response = new UpsertResponse();
                response.Results["RecordCreated"] = !exists;
                response.Results["Target"] = new EntityReference(entity.LogicalName, entity.Id);
                return response;
            }
        }

        static OrganizationResponse Respond(OrganizationResponse response, string key, object value)
        {
            response.Results[key] = value;
            return response;
        }

        // Dataverse's batch rules; a transaction that faults rolls every record back before the fault is thrown.
        OrganizationResponse ExecuteBatch(OrganizationRequest batch, OrganizationRequestCollection requests)
        {
            BatchRules.Check(batch, requests);
            lock (_gate)
            {
                var saved = _records.ToDictionary(r => r.Key, r => Clone(r.Value));
                try
                {
                    return BatchRules.Run(batch, requests, Execute);
                }
                catch when (batch is ExecuteTransactionRequest)
                {
                    _records.Clear();
                    foreach (var record in saved) _records[record.Key] = record.Value;
                    throw;
                }
            }
        }

        static Entity Clone(Entity source)
        {
            var copy = new Entity(source.LogicalName, source.Id);
            foreach (var attribute in source.Attributes) copy[attribute.Key] = attribute.Value;
            return copy;
        }
    }
}
