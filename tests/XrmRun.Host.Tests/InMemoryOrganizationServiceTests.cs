using System;
using System.ServiceModel;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using XrmRun.Host.Fake;
using Xunit;

namespace XrmRun.Host.Tests
{
    // The strict fake's QueryExpression: it answers what it models like Dataverse, and refuses the rest.
    public class InMemoryOrganizationServiceTests
    {
        static QueryExpression Accounts(string attribute, object value) =>
            new QueryExpression("account") { Criteria = { Conditions = { new ConditionExpression(attribute, ConditionOperator.Equal, value) } } };

        [Fact]
        public void Compares_a_choice_or_a_money_column_with_a_plain_value()
        {
            var service = new InMemoryOrganizationService();
            var id = service.Create(new Entity("account") { ["name"] = "Contoso", ["statecode"] = new OptionSetValue(0), ["revenue"] = new Money(10m) });

            Assert.Equal(id, Assert.Single(service.RetrieveMultiple(Accounts("statecode", 0)).Entities).Id);
            Assert.Equal(id, Assert.Single(service.RetrieveMultiple(Accounts("revenue", 10m)).Entities).Id);
            Assert.Equal(id, Assert.Single(service.RetrieveMultiple(Accounts("name", "CONTOSO")).Entities).Id);
        }

        [Fact]
        public void Refuses_a_value_of_another_type_than_the_column()
        {
            var service = new InMemoryOrganizationService();
            service.Create(new Entity("account") { ["accountid"] = Guid.NewGuid(), ["name"] = "Contoso" });

            Assert.Throws<FaultException<OrganizationServiceFault>>(() => service.RetrieveMultiple(Accounts("name", 3)));
        }

        [Fact]
        public void Refuses_to_send_an_email_that_does_not_exist()
        {
            var service = new InMemoryOrganizationService();

            Assert.Throws<FaultException<OrganizationServiceFault>>(() => service.Execute(new SendEmailRequest { EmailId = Guid.NewGuid(), IssueSend = false, TrackingToken = "" }));
        }

        [Fact]
        public void Marks_a_sent_email_completed()
        {
            var service = new InMemoryOrganizationService();
            var id = service.Create(new Entity("email") { ["subject"] = "Contoso welcome" });

            var response = (SendEmailResponse)service.Execute(new SendEmailRequest { EmailId = id, IssueSend = false, TrackingToken = "" });

            Assert.Equal("Contoso welcome", response.Subject);
            Assert.Equal(1, service.Retrieve("email", id, new ColumnSet("statecode")).GetAttributeValue<OptionSetValue>("statecode").Value);
        }
    }
}
