using System;
using XrmRun.Core;
using Xunit;

namespace XrmRun.Core.Tests
{
    public class ExternalSendKindTests
    {
        static WriteRecord Send(string message, bool simulated) =>
            new WriteRecord(message, Category.DataWrite, null, null, simulated, externalSend: MessageClassifier.ExternalSendOf(message));

        [Fact]
        public void Describes_simulated_sends_with_would_and_real_ones_in_the_past()
        {
            Assert.Equal("would send 3 emails", ExternalSendKind.Email.Describe(3, simulated: true));
            Assert.Equal("sent 1 email", ExternalSendKind.Email.Describe(1, simulated: false));
            Assert.Equal("would send 2 faxes", ExternalSendKind.Fax.Describe(2, simulated: true));
            Assert.Equal("would make 1 AI call", ExternalSendKind.AiCall.Describe(1, simulated: true));
            Assert.Equal("made 2 AI calls", ExternalSendKind.AiCall.Describe(2, simulated: false));
        }

        [Fact]
        public void Describes_the_external_sends_of_a_run_one_phrase_per_kind_in_the_order_they_first_happened()
        {
            var writes = new[]
            {
                new WriteRecord("Create", Category.DataWrite, "email", Guid.NewGuid(), true),
                Send("Predict", true), Send("SendEmail", true), Send("SendEmailFromTemplate", true), Send("SendBulkMail", true), Send("Predict", true)
            };

            Assert.Equal(new[] { "would make 2 AI calls", "would send 3 emails" }, ExternalSendKind.Describe(writes));
        }

        [Fact]
        public void A_run_without_external_sends_has_nothing_to_describe()
        {
            Assert.Empty(ExternalSendKind.Describe(new[] { new WriteRecord("Create", Category.DataWrite, "account", null, false) }));
        }
    }
}
