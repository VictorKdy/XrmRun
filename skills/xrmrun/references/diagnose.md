# Diagnosing a Dataverse bug

A discipline for hard bugs: a plugin that throws for one user, a flow that sometimes doesn't fire, a value that is wrong after an update, a slow save. Take the phases in order; skip one only when you say why.

You will quote log lines, run results and trace logs. In what you show, write `<REDACTED>` for every token, org URL, user email and record value that isn't made up. If the redacted output is not enough to diagnose, say so and ask the user.

## Phase 1: build a feedback loop

**This is the skill.** With a script that goes _red_ on *this* bug, you will find the cause; without one, reading plugin code will not save you. Spend the effort here.

The loop is an XrmRun script, a repro, whose last step checks the **user's exact symptom** with `ctx.Expect`, run with one command: `xrmrun.ps1 run <path> -Quiet`, the path being the repro (such as `Repro_DiscountLostOnReopen.cs`). Ways to build it, in rough order:

1. **Replay the user's action** as that user: `ctx.As(user, ...)` or `ctx.TryAs` with the same request (an Update with the same columns, the same Custom API input).
2. **Replay a captured payload**: the message block of a plugin trace log, or the request a client sent, saved to a file and sent again. It holds real data: keep the file in a git-ignored folder.
3. **Differential run**: the same journey for two users, two records, or before and after a solution import, logging both outcomes side by side. Two scenarios on the class (`[Scenario("Rep", "User=rep@contoso.example")]`, `[Scenario("Manager", "User=manager@contoso.example")]`) run with `xrmrun.ps1 run <path> -AllScenarios -Quiet` give both outcomes in one result.
4. **Raise the rate** of an intermittent bug: loop the trigger N times in one step (with `ctx.Checkpoint`), count the failures, log the rate.

Make it _tight_:

- **Sharp**: check the symptom (`the discount is still 10 after reopen`), not "no exception".
- **Deterministic**: the script creates its own records and waits with `ctx.PollUntil` and an explicit timeout; it never depends on leftovers.
- **Fast enough**: Dataverse counts in seconds. Cut what doesn't feed the symptom, and rerun only the failing stage with `xrmrun.ps1 run <path> -Step N -Quiet` and `ctx.State`.
- **Agent-runnable**: it runs through the CLI without anyone clicking. A step only the user can take (open a form, click a ribbon button) goes to the user as a numbered checklist, with what to look at and what to report back.

**Done when** you can name the one command, you have run it, and it went red on the symptom the user described. If you catch yourself building a theory before that command exists, stop and build it.

When you cannot build a loop, say so, list what you tried, and ask the user for access to an environment where it happens, a redacted trace or log, or permission to add temporary tracing.

## Phase 2: reproduce and minimise

- Check the red is **the user's** failure, not a nearby one: wrong bug, wrong fix.
- Run it several times; for an intermittent bug, pin a rate.
- Minimise: remove one column, one step, one related record, one role at a time, and run again after each cut. Done when every element left is load-bearing.

## Phase 3: hypothesise

List 3 to 5 ranked, falsifiable hypotheses before testing any: "if X is the cause, then changing Y makes the bug disappear". The usual suspects in Dataverse:

- the plugin step registration: message, stage, filtering attributes, pre and post image columns, execution order;
- sync versus async: the value is read before the async step wrote it;
- the calling user: a role, a team, a business unit, a field security profile, a missing privilege;
- a plugin or a flow triggering another (depth, loops), or a flow's trigger condition;
- a solution layer: an unmanaged customisation on top of the managed one.

Show the list to the user before testing; they often re-rank it at once.

## Phase 4: instrument

One probe per prediction, one variable changed at a time.

- **Plugin trace log**: tag temporary trace lines with a unique prefix (`[DEBUG-a4f2]`) and read them back from the script (`plugintracelog`, filtered on `messageblock` containing the prefix and `createdon` after the step started). Cleaning up is then one search for the prefix.
- **A Dataverse error**: catch `FaultException<OrganizationServiceFault>` and log `Detail.ErrorCode` with the message (`cli\AGENT.md` has the `using`).
- **Access**: dump the user's roles, teams and team roles at the start of the run, and `RetrievePrincipalAccess` on the record in question ([user-access.md](user-access.md)).
- **Performance**: measure first. Log the elapsed time of each request in a step (a `Stopwatch` around it), compare with and without `BypassPlugins` or `BypassFlows` on Dev, then narrow down.

## Phase 5: fix and regression test

Turn the minimised repro into a test following [tests.md](tests.md), before the fix, when the script reaches the real bug pattern. If the only seam a script can reach is too shallow (the bug needs a flow chain the script can't start), say so: that finding is the result.

1. Watch the test fail on the symptom.
2. Apply the fix (plugin, configuration, role).
3. Watch it pass.
4. Run the original, un-minimised repro again.

## Phase 6: clean up

- [ ] The original repro no longer reproduces.
- [ ] The regression test passes, or the missing seam is written down.
- [ ] Every `[DEBUG-...]` trace line is gone from the plugin code (search the prefix).
- [ ] Throwaway repro scripts are deleted, or kept as the regression test under a behaviour name.
- [ ] Leftover test records are deleted (search the `[xrmrun]` name prefix).
- [ ] The commit message states the hypothesis that was right.
