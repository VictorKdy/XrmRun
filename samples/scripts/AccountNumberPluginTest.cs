// @include helpers/AccountNumbers.cs
using System;
using Microsoft.Xrm.Sdk;
using XrmRun;

// Plugin test: on account create, a (made-up) Contoso plugin fills accountnumber with the region's prefix and a run of digits,
// such as "EU-004211". The test creates an account in a region, reads its number back and checks it with ctx.Expect, so one run
// reports every check. Each scenario is the same test with other @param values: run one with -Scenario US, or all of them with
// -AllScenarios. The number format lives in helpers/AccountNumbers.cs, which the first line pulls in. With DryRun = true nothing
// is created, so the plugin doesn't run and step 2 has no number to check: set DryRun to false to test the plugin, on Dev.
[Scenario("US", "Region=US")]
[Scenario("APAC", "Region=APAC", "Digits=7")]
public class AccountNumberPluginTest : IScript
{
    const string ScriptName = "AccountNumberPluginTest"; // @host
    const string TargetEnv = "dev";       // @host type=env
    const bool DryRun = true;             // @host desc="Set to false to test the plugin: it runs on real writes only"
    const string Cleanup = "Always";      // @host options=Always|OnSuccess|Never
    const string Region = "EU";           // @param options=EU|US|APAC desc="Region of the test account"
    const int Digits = 6;                 // @param min=4 max=10 desc="Digits the plugin puts after the prefix"

    [Step(1, "Create account")]
    public void Act(Ctx ctx)
    {
        var account = new Entity("account");
        account["name"] = "XrmRun test " + Region + " " + DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss");
        account["contoso_region"] = Region;
        // XrmRun tracks every record this run creates, so the cleanup can delete it with ctx.DeleteTracked().
        account.Id = ctx.Service.Create(account);
        ctx.Expect(account.Id != Guid.Empty, "the account got an id");
        // Each scenario keeps its own State, so step 2 run alone (-Step 2 -Scenario US) reads the US account.
        ctx.State["accountId"] = account.Id;
        ctx.Log("Account created: ", account.ToEntityReference());
    }

    [Step(2, "Check account number")]
    public void Assert(Ctx ctx)
    {
        if (ctx.Run.DryRun)
        {
            ctx.Log("DryRun: the account was not created, so the plugin did not run and there is no number to check.");
            return;
        }
        var number = AccountNumbers.Read(ctx.Service, (Guid)ctx.State["accountId"]);
        // Nothing below can be checked without a number: Fail stops here, where Expect would go on.
        if (number == null) ctx.Fail("The plugin gave the account no number.");
        ctx.Log("Account number: ", number);
        var prefix = AccountNumbers.PrefixOf(Region);
        ctx.Expect(number.StartsWith(prefix, StringComparison.Ordinal), "the number starts with " + prefix);
        ctx.Expect(AccountNumbers.HasDigits(number, prefix, Digits), "the number has " + Digits + " digits after " + prefix);
    }

    [Cleanup]
    public void Clean(Ctx ctx)
    {
        ctx.DeleteTracked();
    }
}
