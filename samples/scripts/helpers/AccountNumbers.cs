using System;
using System.Linq;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;

// Shared helper, pulled into a script by its line "// @include helpers/AccountNumbers.cs". It knows the account number format
// the (made-up) Contoso numbering plugin writes: a region prefix, then digits, such as "EU-004211".
public static class AccountNumbers
{
    /// <summary>The prefix the plugin puts before the digits for <paramref name="region"/>: <c>EU-</c>, <c>US-</c>, <c>AP-</c>.</summary>
    public static string PrefixOf(string region) => region == "APAC" ? "AP-" : region + "-";

    /// <summary>The account's accountnumber as Dataverse holds it, or null when it has none.</summary>
    public static string Read(IOrganizationService service, Guid accountId) =>
        service.Retrieve("account", accountId, new ColumnSet("accountnumber")).GetAttributeValue<string>("accountnumber");

    /// <summary>True when <paramref name="number"/> is <paramref name="prefix"/> followed by exactly <paramref name="digits"/> digits.</summary>
    public static bool HasDigits(string number, string prefix, int digits) =>
        number.StartsWith(prefix, StringComparison.Ordinal) && number.Length == prefix.Length + digits && number.Skip(prefix.Length).All(char.IsDigit);
}
