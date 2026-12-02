using System.Linq;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using XrmRun.Host.Fake;
using Xunit;

namespace XrmRun.Host.Tests
{
    // Spec 10.6: the user picker searches the connection's enabled systemusers. These tests read the fake's sample users
    // (made-up Contoso people), so they run against the fake only: a real environment has other users.
    public class ScriptHostUserTests
    {
        const string ManagerId = "7c1e9a40-2b5d-4f0e-9d33-0a8b6e21f4c7";

        static RecordingOrganizationService SampleService() => new RecordingOrganizationService(new InMemoryOrganizationService().AddSampleUsers());

        [Fact]
        public void Loads_the_enabled_users_by_name_with_one_query()
        {
            var service = SampleService();

            var users = ScriptHost.LoadUsers(service);

            Assert.Equal(new[] { "Dev Admin", "Integration user", "Test Sales Manager", "Test Sales Rep", "Test Support Agent" }, users.All.Select(u => u.FullName));
            var query = (QueryExpression)Assert.IsType<RetrieveMultipleRequest>(Assert.Single(service.Requests)).Query;
            Assert.Equal("systemuser", query.EntityName);
        }

        [Theory]
        [InlineData("", "Dev Admin, Integration user, Test Sales Manager, Test Sales Rep, Test Support Agent")]
        [InlineData("sales fr", "Test Sales Manager, Test Sales Rep")]
        [InlineData("SUPPORT.test", "Test Support Agent")]
        [InlineData("integration", "Integration user")]
        [InlineData("former", "")]
        public void Searches_by_name_email_or_business_unit(string text, string found)
        {
            var users = ScriptHost.LoadUsers(SampleService());

            Assert.Equal(found, string.Join(", ", users.Search(text).Select(u => u.FullName)));
        }

        [Theory]
        [InlineData("rep.test@contoso.com", "Test Sales Rep")]
        [InlineData(ManagerId, "Test Sales Manager")]
        [InlineData("{7C1E9A40-2B5D-4F0E-9D33-0A8B6E21F4C7}", "Test Sales Manager")]
        [InlineData("nobody@contoso.com", null)]
        [InlineData("", null)]
        public void Finds_the_user_a_const_names_by_email_or_GUID(string value, string fullName)
        {
            var users = ScriptHost.LoadUsers(SampleService());

            Assert.Equal(fullName, users.Find(value)?.FullName);
        }

        [Fact]
        public void The_picked_user_stores_the_email()
        {
            var manager = ScriptHost.LoadUsers(SampleService()).Find(ManagerId);

            Assert.Equal("manager.test@contoso.com", manager.DomainName);
            Assert.Equal("Sales FR", manager.BusinessUnit);
        }
    }
}
