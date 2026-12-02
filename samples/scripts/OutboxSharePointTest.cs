using System;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using XrmRun;

// End-to-end test: writing a new_outbox record fires a flow that creates the SharePoint folder, then a child outbox record
// (new_parentoutboxid) holding the flow's response. The test writes the outbox, waits for the child, saves its response, and
// cleans up after itself. With DryRun = true nothing is created, so no flow runs and step 2 has nothing to wait for: set DryRun
// to false to run the test for real, on Dev.
public class OutboxSharePointTest : IScript
{
    const string ScriptName = "OutboxSharePointTest"; // @host
    const string TargetEnv = "dev";       // @host type=env
    const bool DryRun = true;             // @host desc="Set to false to run the test: the flow fires on real writes only"
    const bool BypassPlugins = false;     // @host desc="Plugins create the child outbox"
    const string RunAs = "";              // @host type=user
    const string Cleanup = "Always";      // @host options=Always|OnSuccess|Never
    const int TimeoutSec = 120;           // @param min=10 max=600 desc="How long to wait for the child outbox"
    const string Target = "SharePoint";   // @param options=SharePoint|Outlook

    [Step(1, "Write outbox record")]
    public void Act(Ctx ctx)
    {
        // State outlives the run: drop what an earlier run found, so this run's cleanup only touches what this run made.
        ctx.State.Remove("childId");
        ctx.State.Remove("folderId");
        var outbox = new Entity("new_outbox");
        outbox["new_name"] = "XrmRun test " + DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss");
        outbox["new_target"] = Target;
        // XrmRun tracks every record this run creates, so the cleanup can delete it with ctx.DeleteTracked().
        outbox.Id = ctx.Service.Create(outbox);
        ctx.State["outboxId"] = outbox.Id;
        ctx.Log("Outbox created: ", outbox.ToEntityReference());
    }

    [Step(2, "Wait for child response")]
    public void Assert(Ctx ctx)
    {
        if (ctx.Run.DryRun)
        {
            ctx.Log("DryRun: the outbox was not created, so no flow runs and there is no child to wait for.");
            return;
        }
        var outboxId = (Guid)ctx.State["outboxId"];
        var child = ctx.PollUntil(() => FindChild(ctx, outboxId), TimeoutSec, 5);
        if (child == null) ctx.Fail("No child outbox after " + TimeoutSec + " s");
        ctx.State["childId"] = child.Id;
        ctx.State["folderId"] = child.GetAttributeValue<string>("new_folderid");
        ctx.Log("Child outbox: ", child.ToEntityReference(), ", SharePoint folder ", child.GetAttributeValue<string>("new_folderid"));
        ctx.Json("out/outbox-response.json", child);
    }

    [Cleanup]
    public void Clean(Ctx ctx)
    {
        // The flow created the child, not this run, so XrmRun did not track it: delete it here, before its parent.
        if (ctx.State.ContainsKey("childId")) ctx.Service.Delete("new_outbox", (Guid)ctx.State["childId"]);
        ctx.DeleteTracked();
        // XrmRun can't undo what happened outside Dataverse.
        if (ctx.State.ContainsKey("folderId")) ctx.Log("Delete the SharePoint folder ", ctx.State["folderId"], " by hand: XrmRun can't undo it.");
        // The child is gone: a later cleanup must not try to delete it again.
        ctx.State.Remove("childId");
        ctx.State.Remove("folderId");
    }

    static Entity FindChild(Ctx ctx, Guid outboxId)
    {
        var query = new QueryExpression("new_outbox") { ColumnSet = new ColumnSet("new_folderid", "new_response"), TopCount = 1 };
        query.Criteria.AddCondition("new_parentoutboxid", ConditionOperator.Equal, outboxId);
        var found = ctx.Service.RetrieveMultiple(query).Entities;
        return found.Count == 0 ? null : found[0];
    }
}
