using System;
using XrmRun.Host.Fake;

namespace XrmRun.Host.Tests
{
    /// <summary>
    /// The one place a test gets its IOrganizationService. The default target is the strict in-memory fake. A test picks its
    /// target through this provider, never by constructing a service itself: XRMRUN_TEST_TARGET=fake (default). A real Dataverse
    /// target is added later by a self-test scenario inside XrmToolBox, which runs the same tests with the connection's service
    /// (never with credentials outside XrmToolBox). Tests assert only what holds on both targets: statuses, requests sent, files,
    /// and they create only records they delete again.
    /// </summary>
    static class TestTarget
    {
        public static RecordingOrganizationService Service()
        {
            var target = Environment.GetEnvironmentVariable("XRMRUN_TEST_TARGET") ?? "fake";
            if (target == "fake") return new RecordingOrganizationService(new InMemoryOrganizationService());
            throw new NotSupportedException("Test target '" + target + "' is not available here. Real Dataverse runs only inside XrmToolBox.");
        }
    }
}
