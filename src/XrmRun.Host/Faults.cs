using System;
using System.Linq;
using System.ServiceModel;
using System.Text.RegularExpressions;
using Microsoft.Xrm.Sdk;

namespace XrmRun.Host
{
    static class Faults
    {
        /// <summary>Dataverse's own message for a fault (its detail), else the exception's message.</summary>
        public static string MessageOf(Exception thrown) =>
            (thrown as FaultException<OrganizationServiceFault>)?.Detail?.Message ?? thrown.Message ?? "";

        // The codes Dataverse refuses a request with for want of access by the user it runs as
        // (https://learn.microsoft.com/power-apps/developer/data-platform/reference/web-service-error-codes): PrivilegeDenied
        // ("… is missing {privilege} privilege …"), unManagedIdsAccessDenied (no right on a record), PrincipalPrivilegeDenied and
        // AccessDenied. CannotActOnBehalfOfAnotherUser (0x8004A110) is not one: it is the connected user who lacks
        // prvActOnBehalfOfAnotherUser, which no TryAs body can tell anything about.
        static readonly int[] AccessDeniedCodes =
        {
            unchecked((int)0x80040220), unchecked((int)0x80048306), unchecked((int)0x80040231), unchecked((int)0x80048405)
        };

        static readonly Regex Privilege = new Regex(@"\b(prv[A-Za-z0-9_]+)\b", RegexOptions.CultureInvariant);

        /// <summary>
        /// True when Dataverse refused the request for want of access (spec 5, TryAs): a missing privilege or no right on a record. Its
        /// code is looked for in the fault and its inner faults.
        /// </summary>
        public static bool IsAccessDenied(Exception thrown)
        {
            for (var fault = (thrown as FaultException<OrganizationServiceFault>)?.Detail; fault != null; fault = fault.InnerFault)
                if (AccessDeniedCodes.Contains(fault.ErrorCode)) return true;
            return false;
        }

        /// <summary>The privilege an access-denied fault names as missing, like <c>prvDeleteAccount</c>; null when it names none.</summary>
        public static string MissingPrivilegeOf(Exception thrown)
        {
            var match = Privilege.Match(MessageOf(thrown));
            return match.Success ? match.Groups[1].Value : null;
        }
    }
}
