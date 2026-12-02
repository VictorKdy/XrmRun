using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;

namespace XrmRun.Host
{
    /// <summary>One enabled systemuser, as the user picker lists it (spec 10.6).</summary>
    public sealed class SystemUser
    {
        internal SystemUser(Guid id, string fullName, string domainName, string email, string businessUnit)
        {
            Id = id;
            FullName = fullName;
            DomainName = domainName;
            Email = email;
            BusinessUnit = businessUnit;
        }

        public Guid Id { get; }
        public string FullName { get; }
        /// <summary>What the picker writes into the const: the same in every environment, unlike the id.</summary>
        public string DomainName { get; }
        public string Email { get; }
        public string BusinessUnit { get; }
    }

    /// <summary>The enabled systemusers of a connection, loaded once for the user picker, searched as the user types (spec 10.6).</summary>
    public sealed class UserDirectory
    {
        UserDirectory(IReadOnlyList<SystemUser> all) => All = all;

        /// <summary>Every enabled user with a domainname, by full name.</summary>
        public IReadOnlyList<SystemUser> All { get; }

        /// <summary>The users whose full name, domainname, email or business unit holds <paramref name="text"/>, ignoring case; all of them for an empty text.</summary>
        public IReadOnlyList<SystemUser> Search(string text)
        {
            var wanted = (text ?? string.Empty).Trim();
            if (wanted.Length == 0) return All;
            bool Holds(string field) => field != null && field.IndexOf(wanted, StringComparison.OrdinalIgnoreCase) >= 0;
            return All.Where(u => Holds(u.FullName) || Holds(u.DomainName) || Holds(u.Email) || Holds(u.BusinessUnit)).ToList();
        }

        /// <summary>The user a type=user const names, by domainname or by id; null when none matches.</summary>
        public SystemUser Find(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return null;
            return IsGuid(value) ? All.FirstOrDefault(u => u.Id == Guid.Parse(value.Trim()))
                : All.FirstOrDefault(u => string.Equals(u.DomainName, value.Trim(), StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>True when a type=user const holds a GUID: only valid in the environment it came from (spec 10.6).</summary>
        public static bool IsGuid(string value) => Guid.TryParse(value?.Trim(), out _);

        internal static UserDirectory Load(IOrganizationService service)
        {
            var query = new QueryExpression("systemuser")
            {
                ColumnSet = new ColumnSet("fullname", "domainname", "internalemailaddress", "businessunitid"),
                Criteria = { Conditions = { new ConditionExpression("isdisabled", ConditionOperator.Equal, false) } },
                Orders = { new OrderExpression("fullname", OrderType.Ascending) },
                PageInfo = new PagingInfo { Count = 5000, PageNumber = 1 }
            };
            var users = new List<SystemUser>();
            while (true)
            {
                var page = service.RetrieveMultiple(query);
                foreach (var row in page.Entities)
                {
                    var domainName = row.GetAttributeValue<string>("domainname");
                    // A user without a domainname can't be stored the portable way, so the picker leaves it out.
                    if (string.IsNullOrWhiteSpace(domainName)) continue;
                    users.Add(new SystemUser(row.Id, row.GetAttributeValue<string>("fullname"), domainName, row.GetAttributeValue<string>("internalemailaddress"),
                        row.GetAttributeValue<EntityReference>("businessunitid")?.Name));
                }
                if (!page.MoreRecords) break;
                query.PageInfo.PageNumber++;
                query.PageInfo.PagingCookie = page.PagingCookie;
            }
            return new UserDirectory(users);
        }
    }
}
