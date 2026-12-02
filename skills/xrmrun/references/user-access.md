# User access: roles, teams, and journeys with several users

## Before the run

Acting as another user (`ctx.As`, `ctx.TryAs`, the `RunAs` const) needs two things. In XrmRun, RunAs allowed for bridge runs on that connection (off by default), with the users in its allowed list when it has one: otherwise the run ends `Blocked` at the first `As`, and validate does not catch it. In Dataverse, the connected user needs `prvActOnBehalfOfAnotherUser`: otherwise the request fails with `CannotActOnBehalfOfAnotherUser`. Either one goes to the user to settle.

Access denials happen only on real requests. Under `DryRun = true` writes are simulated, so a `TryAs` around a write is never `Denied`; reads are real, so read-access checks work in a dry run. A test of write access needs `DryRun = false` on Dev.

Name every user by email (`@param type=user`), never by GUID: a GUID holds in one environment only.

## Log the access of every user in the journey

An access test that fails is readable only if the log says what the user had. Step 1 of any journey with users dumps, for each one: business unit, direct roles, teams, the roles of each team, field security profiles. Read them as the connected user (outside `As`), since the tested user may not be allowed to read the role tables.

`ctx.RolesOf(user)` gives the **direct** roles only; teams and team roles need queries. Put these helpers in an included file (such as `helpers/AccessDump.cs`, pulled in with `// @include helpers/AccessDump.cs`) so every access test shares them:

```csharp
using System.Linq;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using XrmRun;

public static class AccessDump
{
    public static void LogAccess(Ctx ctx, string label, string email)
    {
        var user = FindUser(ctx, email);
        if (user == null) ctx.Fail(label + ": no user " + email + " on this environment");
        var bu = user.GetAttributeValue<EntityReference>("businessunitid");
        ctx.Log(label, ": ", user.ToEntityReference(), " · business unit ", bu.Name);
        ctx.Log(label, " · direct roles: ", string.Join(", ", ctx.RolesOf(email)));

        var teams = new QueryExpression("team") { ColumnSet = new ColumnSet("name", "teamtype") };
        teams.AddLink("teammembership", "teamid", "teamid").LinkCriteria
             .AddCondition("systemuserid", ConditionOperator.Equal, user.Id);
        foreach (var team in ctx.Service.RetrieveMultiple(teams).Entities)
        {
            var roles = new QueryExpression("role") { ColumnSet = new ColumnSet("name") };
            roles.AddLink("teamroles", "roleid", "roleid").LinkCriteria
                 .AddCondition("teamid", ConditionOperator.Equal, team.Id);
            var names = ctx.Service.RetrieveMultiple(roles).Entities
                           .Select(r => r.GetAttributeValue<string>("name")).OrderBy(n => n);
            ctx.Log(label, " · team ", team.GetAttributeValue<string>("name"), ": ", string.Join(", ", names));
        }

        var profiles = new QueryExpression("fieldsecurityprofile") { ColumnSet = new ColumnSet("name") };
        profiles.AddLink("systemuserprofiles", "fieldsecurityprofileid", "fieldsecurityprofileid").LinkCriteria
                .AddCondition("systemuserid", ConditionOperator.Equal, user.Id);
        var p = ctx.Service.RetrieveMultiple(profiles).Entities.Select(e => e.GetAttributeValue<string>("name"));
        ctx.Log(label, " · field security profiles (direct): ", string.Join(", ", p));
    }

    // domainname is the sign-in name, usually the email.
    public static Entity FindUser(Ctx ctx, string email)
    {
        var q = new QueryExpression("systemuser") { ColumnSet = new ColumnSet("fullname", "businessunitid", "isdisabled") };
        q.Criteria.AddCondition("domainname", ConditionOperator.Equal, email);
        return ctx.Service.RetrieveMultiple(q).Entities.FirstOrDefault();
    }
}
```

When the question is about one record, add what Dataverse computes for that user on it:

```csharp
var access = (RetrievePrincipalAccessResponse)ctx.Service.Execute(new RetrievePrincipalAccessRequest
{
    Principal = new EntityReference("systemuser", user.Id),
    Target = record,
});
ctx.Log(label, " · access on ", record, ": ", access.AccessRights);
```

For the full privilege list (large), write a file instead of the log: `RetrieveUserPrivilegesRequest` gives privilege ids and depths; join them with the names in the `privilege` table and write them with `ctx.Json("out/<script>/<label>-privileges.json", rows)`. Every query here is a Read, so it runs in a dry run and under a read-only policy.

## One journey, two users (or more)

When the users meet in one journey ("A can, B can't", "A submits, B approves"), use **one run with both users**, each an `@param type=user` const, each action wrapped in `ctx.As` (must succeed) or `ctx.TryAs` (may be denied; the test checks which outcome it expects).

```csharp
// @include helpers/AccessDump.cs
using System;
using Microsoft.Xrm.Sdk;
using XrmRun;

public class RepCannotApproveOwnDiscount : IScript
{
    const string TargetEnv = "dev";                    // @host type=env
    const bool DryRun = true;                          // @host desc="The test proper needs false on Dev: the denial only happens on a real update"
    const string Rep = "rep@contoso.example";          // @param type=user desc="Sales rep (Contoso Sales Rep role)"
    const string Manager = "manager@contoso.example";  // @param type=user desc="Sales manager (Contoso Sales Manager role)"

    [Step(1, "Log both users' access")]
    public void LogUsers(Ctx ctx) { AccessDump.LogAccess(ctx, "rep", Rep); AccessDump.LogAccess(ctx, "manager", Manager); }

    [Step(2, "Rep requests a 20% discount")]
    public void Request(Ctx ctx)
    {
        ctx.As(Rep, svc => ctx.State["rep.quoteId"] = svc.Create(new Entity("quote") { ["name"] = "[xrmrun] discount " + ctx.Run.RunId, ["discountpercentage"] = 20m }));
    }

    [Step(3, "Rep cannot approve it, the manager can")]
    public void Approve(Ctx ctx)
    {
        var id = (Guid)ctx.State["rep.quoteId"];
        var rep = ctx.TryAs(Rep, svc => svc.Update(new Entity("quote", id) { ["contoso_discountapproved"] = true }));
        ctx.Expect(rep.Denied, "the rep cannot approve their own discount");
        var manager = ctx.TryAs(Manager, svc => svc.Update(new Entity("quote", id) { ["contoso_discountapproved"] = true }));
        ctx.Expect(!manager.Denied, "the manager can approve it" + (manager.Denied ? " (denied: " + (manager.Privilege ?? manager.Message) + ")" : ""));
    }

    [Cleanup] public void Clean(Ctx ctx) => ctx.DeleteTracked();
}
```

- One run keeps both users' actions, the access dump and the outcome in one log and one `run.json`.
- Prefix state keys by actor (`rep.`, `manager.`). Records created inside `As` belong to that user; `[Cleanup]` and `DeleteTracked` run as the connected user (or `RunAs`), who needs delete rights on them.
- When the users never meet (the same journey checked for another user), give the script one user const (`User`, `@param type=user`) and declare one scenario per user, `[Scenario("Manager", "User=manager@contoso.example")]`: each keeps its own `ctx.State`, and `xrmrun.ps1 run <path> -AllScenarios -Quiet` gives one result entry per user. The scenario values sit in the file: made-up accounts, unless the user said the repo may hold the real Dev test accounts.
- **A role matrix** (one journey checked for N users): loop over the users in one step, `TryAs` each, collect `{user, roles, outcome}` rows, write them with `ctx.Csv`, and `ctx.Expect` each user's outcome, so the result lists every user whose outcome differs from the expected one. The sample `CheckSalesRoles.cs` in the XrmRun repo shows the pattern.
