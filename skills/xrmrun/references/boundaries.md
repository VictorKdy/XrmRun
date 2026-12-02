# Boundaries: what to fake, what to check, what to clean up

An XrmRun test runs against a real Dev environment. Inside Dataverse there is nothing to mock: the point is that the real plugins, flows, roles and Custom APIs run. The question is what to do at the edges.

## Inside Dataverse: the real thing

- Plugins, workflows, business rules, rollups, Custom APIs, security roles: real, on Dev.
- Data: created by the test, deleted by its `[Cleanup]` with `ctx.DeleteTracked()`. A test relies on records someone else made only for stable reference data (currencies, business units, a test user), which it reads and fails on clearly when absent: `ctx.Fail("Business unit 'Contoso Sales' not found on this environment")`.
- `BypassPlugins`, `BypassFlows`: only when the test is about something else and the plugin or flow is in the way (seeding data, for example), and never in a test of that plugin or flow. Say why in the const's `desc`.

## At the edge: systems outside Dataverse

SharePoint, Outlook, an HTTP API, email delivery, a queue. Pick one choice per edge, and write it in the journey ([tests.md](tests.md), "Before writing").

| Choice | When | How |
|---|---|---|
| **Check it through Dataverse** (the default) | The integration writes its outcome back: a response column, a status, a child record | `ctx.PollUntil` on that column or record. |
| **Accept the side effect and undo it** | The test must prove the external effect happened, and the integration has a Dev target (a Dev SharePoint site) | `[Cleanup]` deletes what it can through Dataverse and logs what it can't, so the user knows what to remove by hand. |
| **Stub it at the integration** | The external system has no Dev target, or costs money | A Dev setting (an environment variable, a settings record) points the integration at a stub. The test reads that setting first and fails if it points to a real system. |
| **Keep it out of the test** | Email delivery, AI credits | Keep those requests in a dry run: XrmRun simulates external sends and lists them in `externalSends`. Check that list. |

## A request table (outbox) for Outlook and SharePoint

Some solutions route Outlook and SharePoint work through a request table, an outbox: a row asks a flow to send or move an email, or to create a file or folder, and the flow writes the outcome back to the row (or to a child row). A script uses it as the application does, to set up a test (put a file in SharePoint) or to check an integration end to end. The repo's own documentation of that table gives its columns, request kinds and statuses; the sample `OutboxSharePointTest.cs` in the XrmRun repo shows the pattern.

- **XrmRun can't see what an outbox row does.** For XrmRun it is a plain Create (`DataWrite`): it is not in `externalSends`, and the log has no "would send" line. In a dry run the row is not created, so nothing goes out; in a real run the email or the file is real.
- Before a real run that creates outbox rows, tell the user what will go out: how many emails and to whom, which SharePoint folder. Recipients are test mailboxes the user named; files go to a folder the test owns, whose name carries the test's id ([tests.md](tests.md), "Readable test ids").
- Wait for the outcome with `ctx.PollUntil` on the row's status, and fail at once on its error status, with its error message.
- `[Cleanup]` undoes what it can through the outbox (delete the test file or folder) and logs what it can't (a sent email can't be unsent).

## HTTP from the script itself

The code guard refuses `System.Net`, WCF clients and building your own Dataverse client in a bridge run: the script works through `ctx.Service` only. Don't call an HTTP endpoint from a script, and don't ask the user to loosen the guard for a test. Check the HTTP call's effect in Dataverse instead, or ask the user to run that one check by hand.

## Unit tests of plugin code

Plugin logic that can run without Dataverse (a calculation, a mapping) belongs in the plugin project's unit tests, not in an XrmRun script. There, mock only at the boundary: pass the `IOrganizationService` and the execution context in (an in-memory fake service), never mock your own classes. An XrmRun test then checks the wiring end to end, with a few cases, not every edge case.
