using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using XrmRun;

// Read-only access check: lists each user's security roles, then tries to read accounts, contacts and opportunities as that user.
// Writes the matrix to out/sales-roles.csv and fails when a user lacks the expected role. It sends no write, so DryRun changes
// nothing here. TryAs needs RunAs allowed in the connection's policy (Policy › RunAs), and the connected user needs
// prvActOnBehalfOfAnotherUser.
public class CheckSalesRoles : IScript
{
    const string ScriptName = "CheckSalesRoles"; // @host
    const string TargetEnv = "dev";              // @host type=env
    const bool DryRun = true;                    // @host desc="Read-only: nothing to simulate"
    const string Users = "rep.test@contoso.com;manager.test@contoso.com"; // @param desc="User emails, separated by ;"
    const string ExpectedRole = "Salesperson";   // @param desc="Each user must hold this role directly"

    static readonly string[] Tables = { "account", "contact", "opportunity" };

    static IEnumerable<string> UserList() =>
        Users.Split(';').Select(u => u.Trim()).Where(u => u.Length > 0);

    [Step(1, "Read roles")]
    public void Roles(Ctx ctx)
    {
        var missing = new List<string>();
        foreach (var user in UserList())
        {
            var roles = ctx.RolesOf(user);
            ctx.Log(user, ": ", roles.Count == 0 ? "no role" : string.Join(", ", roles));
            ctx.State["roles:" + user] = string.Join(", ", roles);
            if (!roles.Contains(ExpectedRole, StringComparer.OrdinalIgnoreCase)) missing.Add(user);
        }
        ctx.State["missingRole"] = missing;
    }

    [Step(2, "Try reads as each user")]
    public void Access(Ctx ctx)
    {
        var rows = new List<Dictionary<string, object>>();
        foreach (var user in UserList())
        {
            var row = new Dictionary<string, object> { ["user"] = user, ["roles"] = ctx.State["roles:" + user] };
            foreach (var table in Tables)
            {
                // Denied, with the missing privilege, instead of failing the step.
                var tried = ctx.TryAs(user, s => s.RetrieveMultiple(new QueryExpression(table) { ColumnSet = new ColumnSet(false), TopCount = 1 }));
                row[table] = tried.Denied ? "Denied (" + (tried.Privilege ?? "no access") + ")" : "Allowed";
            }
            rows.Add(row);
        }
        ctx.Csv("out/sales-roles.csv", rows);

        var missing = ((List<object>)ctx.State["missingRole"]).Cast<string>().ToList();
        if (missing.Count > 0) ctx.Fail("Missing the " + ExpectedRole + " role: " + string.Join(", ", missing));
        ctx.Log("Every user holds the ", ExpectedRole, " role");
    }
}
