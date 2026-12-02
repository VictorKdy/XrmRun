using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using XrmRun.Core;

namespace XrmRun.Host
{
    /// <summary>
    /// RunAs, ctx.As, ctx.TryAs and ctx.RolesOf for one run (spec 4.3, 5, 7.5). Users are named by email (domainname) or systemuser id
    /// and looked up through the run's wrapper as the connected user. Layer A (RunAs allowed, allowed users) is checked before any
    /// request; CallerId is set by the wrapper, on the run's own service only (spec 6.4).
    /// </summary>
    sealed class Impersonation
    {
        readonly ServiceWrapper _service;
        readonly LayerACheck _layerA;
        readonly Action<string> _log;

        public Impersonation(ServiceWrapper service, LayerACheck layerA, Action<string> log)
        {
            _service = service;
            _layerA = layerA;
            _log = log;
        }

        /// <summary>The same impersonation rules on another wrapper of the run (the cleanup's, spec 6.7).</summary>
        public Impersonation On(ServiceWrapper service) => new Impersonation(service, _layerA, _log);

        /// <summary>
        /// Spec 4.3: the RunAs host const, before step 1 (Layer A already checked it). Every request of the run is then sent as that
        /// user. Returns why the run fails (an unknown or disabled user, a service that can't impersonate), or null.
        /// </summary>
        public string StartRunAs(string runAs)
        {
            if (string.IsNullOrWhiteSpace(runAs)) return null;
            if (!_service.CanImpersonate) return CannotImpersonate("RunAs");
            var user = Find(runAs, "RunAs", out var problem);
            if (problem != null) return problem;
            _service.StartRunAs(user);
            _log("RunAs · " + Describe(user) + ": the run's requests are sent as this user.");
            return null;
        }

        /// <summary>ctx.As (spec 5): <paramref name="body"/> runs with the run's requests sent as <paramref name="user"/>, then as before.</summary>
        public void As(string user, Action<IOrganizationService> body, string call = "As")
        {
            if (body == null) throw new ArgumentNullException(nameof(body), call + ": body is null.");
            // Spec 7.1: outside Layer A, the run ends Blocked before anything is sent.
            var refused = _layerA.CheckImpersonation(user, call);
            if (refused != null) _service.Block(refused);
            if (!_service.CanImpersonate) throw new ScriptFailedException(CannotImpersonate(call));
            var target = Find(user, call, out var problem);
            if (problem != null) throw new ScriptFailedException(problem);
            var previous = _service.SwapCaller(target);
            _log(call + " · " + Describe(target) + " · start");
            try { body(_service); }
            finally
            {
                _service.SwapCaller(previous);
                _log(call + " · " + Describe(target) + " · end, back to " + (previous == null ? "the connected user" : Describe(previous)));
            }
        }

        /// <summary>ctx.TryAs (spec 5): as <see cref="As"/>, but Dataverse refusing a request for want of access returns Denied.</summary>
        public TryResult TryAs(string user, Action<IOrganizationService> body)
        {
            if (body == null) throw new ArgumentNullException(nameof(body), "TryAs: body is null.");
            // Only the body's own requests can be Denied: a refusal of XrmRun's user lookup still fails the step.
            Exception denied = null;
            As(user, service =>
            {
                try { body(service); }
                catch (Exception thrown) when (Faults.IsAccessDenied(thrown)) { denied = thrown; }
            }, "TryAs");
            if (denied == null) return TryResult.Allowed;
            var privilege = Faults.MissingPrivilegeOf(denied);
            _log("TryAs · denied" + (privilege == null ? "" : ": missing " + privilege) + " · " + Faults.MessageOf(denied));
            return TryResult.DeniedBy(privilege, Faults.MessageOf(denied));
        }

        /// <summary>ctx.RolesOf (spec 5): the names of the roles given to the user directly, by name, read as the connected user.</summary>
        public IReadOnlyList<string> RolesOf(string user)
        {
            var found = Find(user, "RolesOf", out var problem, disabledToo: true);
            if (problem != null) throw new ScriptFailedException(problem);
            var links = Read(new QueryExpression("systemuserroles")
            {
                ColumnSet = new ColumnSet("roleid"),
                Criteria = { Conditions = { new ConditionExpression("systemuserid", ConditionOperator.Equal, found.Id) } }
            });
            var roleIds = links.Select(l => l.GetAttributeValue<Guid>("roleid")).Where(id => id != Guid.Empty).Distinct().ToList();
            if (roleIds.Count == 0) return new string[0];
            var roles = new QueryExpression("role") { ColumnSet = new ColumnSet("name"), Criteria = new FilterExpression(LogicalOperator.Or) };
            foreach (var id in roleIds) roles.Criteria.AddCondition("roleid", ConditionOperator.Equal, id);
            return Read(roles).Select(r => r.GetAttributeValue<string>("name")).Where(n => !string.IsNullOrEmpty(n)).Distinct()
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
        }

        // The user a value names: by systemuser id when it is a GUID, else by domainname. Null with the problem when it names no user
        // of this environment, or a disabled one (Dataverse runs no request as a disabled user).
        SystemUser Find(string value, string call, out string problem, bool disabledToo = false)
        {
            problem = null;
            var wanted = value?.Trim() ?? string.Empty;
            if (wanted.Length == 0)
            {
                problem = call + ": no user given. Name one by email or by systemuser id.";
                return null;
            }
            var byId = Guid.TryParse(wanted, out var id);
            var query = new QueryExpression("systemuser")
            {
                ColumnSet = new ColumnSet("fullname", "domainname", "isdisabled"),
                Criteria = { Conditions = { byId ? new ConditionExpression("systemuserid", ConditionOperator.Equal, id) : new ConditionExpression("domainname", ConditionOperator.Equal, wanted) } },
                TopCount = 1
            };
            var row = Read(query).FirstOrDefault();
            if (row == null)
            {
                problem = call + ": no user " + (byId ? "with id " : "with the email ") + wanted + " in this environment.";
                return null;
            }
            var user = new SystemUser(row.Id, row.GetAttributeValue<string>("fullname"), row.GetAttributeValue<string>("domainname"), null, null);
            if (!disabledToo && row.GetAttributeValue<bool>("isdisabled"))
            {
                problem = call + ": " + Describe(user) + " is disabled, and Dataverse runs no request as a disabled user.";
                return null;
            }
            return user;
        }

        IEnumerable<Entity> Read(QueryExpression query) =>
            ((RetrieveMultipleResponse)_service.Lookup(new RetrieveMultipleRequest { Query = query })).EntityCollection.Entities;

        static string CannotImpersonate(string call) => call + ": this connection's service can't send requests as another user.";

        /// <summary>"Test Sales Rep &lt;rep.test@contoso.com&gt;": the user's name and email, as the log shows them.</summary>
        static string Describe(SystemUser user) =>
            (string.IsNullOrWhiteSpace(user.FullName) ? user.Id.ToString("D") : user.FullName) + (string.IsNullOrWhiteSpace(user.DomainName) ? "" : " <" + user.DomainName + ">");
    }
}
