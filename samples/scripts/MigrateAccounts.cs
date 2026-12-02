using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using XrmRun;

// Copies the legacy account number (contoso_legacynumber) into accountnumber, with a prefix, for every active account that has
// one and no account number yet. Run it with DryRun = true first: step 1 writes the plan to out/migrate-accounts.csv and step 2
// logs each update it would send. Switch DryRun to false only once the counts look right.
public class MigrateAccounts : IScript
{
    const string ScriptName = "MigrateAccounts"; // @host
    const string TargetEnv = "dev";              // @host type=env
    const bool DryRun = true;                    // @host desc="Logs the updates without sending them"
    const int BatchSize = 50;                    // @param min=1 max=500 desc="Accounts per checkpoint"
    const string Prefix = "CTS-";                // @param desc="Put before each legacy number"

    [Step(1, "Load legacy accounts")]
    public void Load(Ctx ctx)
    {
        var query = new QueryExpression("account")
        {
            ColumnSet = new ColumnSet("name", "accountnumber", "contoso_legacynumber"),
            PageInfo = new PagingInfo { PageNumber = 1, Count = 5000 }
        };
        query.Criteria.AddCondition("statecode", ConditionOperator.Equal, 0);
        query.AddOrder("name", OrderType.Ascending);

        var plan = new List<Entity>();
        while (true)
        {
            var page = ctx.Service.RetrieveMultiple(query);
            plan.AddRange(page.Entities.Where(a => a.Contains("contoso_legacynumber") && !a.Contains("accountnumber")));
            if (!page.MoreRecords) break;
            query.PageInfo.PageNumber++;
            query.PageInfo.PagingCookie = page.PagingCookie;
        }

        ctx.Csv("out/migrate-accounts.csv", plan.Select(a => new
        {
            id = a.Id,
            name = a.GetAttributeValue<string>("name"),
            legacyNumber = a.GetAttributeValue<string>("contoso_legacynumber"),
            accountNumber = Prefix + a.GetAttributeValue<string>("contoso_legacynumber")
        }));
        // Step 2 reads the plan from State, so it can run alone later on what this step found.
        ctx.State["accountIds"] = plan.Select(a => a.Id).ToList();
        ctx.State["legacyNumbers"] = plan.Select(a => a.GetAttributeValue<string>("contoso_legacynumber")).ToList();
        ctx.Log(plan.Count, " accounts to migrate, listed in out/migrate-accounts.csv");
    }

    [Step(2, "Write account numbers")]
    public void Write(Ctx ctx)
    {
        if (!ctx.State.ContainsKey("accountIds")) ctx.Fail("No plan in State: run step 1 first.");
        var ids = ((List<object>)ctx.State["accountIds"]).Cast<Guid>().ToList();
        var numbers = ((List<object>)ctx.State["legacyNumbers"]).Cast<string>().ToList();
        var batches = (ids.Count + BatchSize - 1) / BatchSize;

        for (var batch = 0; batch < batches; batch++)
        {
            // Logs the progress, and stops here if the user clicked Cancel.
            ctx.Checkpoint("Batch " + (batch + 1) + "/" + batches);
            for (var i = batch * BatchSize; i < Math.Min(ids.Count, (batch + 1) * BatchSize); i++)
            {
                var account = new Entity("account", ids[i]);
                account["accountnumber"] = Prefix + numbers[i];
                ctx.Service.Update(account);
            }
        }
        ctx.Log(ids.Count, ctx.Run.DryRun ? " account updates simulated (DryRun)" : " accounts updated");
    }
}
