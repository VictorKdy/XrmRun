using System;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;

// Shared helper, pulled into a script by its line "// @include helpers/OutboxFinders.cs". An included file holds helper code
// (static helpers, small data types): no IScript class, no [Step], no @host or @param consts. XrmRun compiles it with the script, copies it into the run folder
// and lists it with its sha256 in run.json "includes".
public static class OutboxFinders
{
    /// <summary>The child outbox a flow created for <paramref name="outboxId"/> (new_parentoutboxid), or null when there is none yet.</summary>
    public static Entity FindChild(IOrganizationService service, Guid outboxId)
    {
        var query = new QueryExpression("new_outbox") { ColumnSet = new ColumnSet("new_folderid", "new_response"), TopCount = 1 };
        query.Criteria.AddCondition("new_parentoutboxid", ConditionOperator.Equal, outboxId);
        var found = service.RetrieveMultiple(query).Entities;
        return found.Count == 0 ? null : found[0];
    }
}
