using System.Linq;
using XrmRun.Core;
using Xunit;

namespace XrmRun.Core.Tests
{
    // Settings window, SDK messages: the default classification with the user's overrides, and the messages an environment's
    // sdkmessage table has that the tool does not list.
    public class SdkMessageListTests
    {
        static MessageOverride Entry(string message, Category category) => new MessageOverride { Message = message, Category = category };

        [Fact]
        public void Every_default_message_is_listed_once_by_name_with_its_default_category()
        {
            var list = new SdkMessageList(null);

            Assert.Equal(MessageClassifier.DefaultMessages.Count(), list.All.Count);
            Assert.Equal(list.All.Select(r => r.Message).OrderBy(m => m, System.StringComparer.OrdinalIgnoreCase), list.All.Select(r => r.Message));
            var send = list.All.Single(r => r.Message == "SendEmail");
            Assert.Equal(Category.DataWrite, send.Default);
            Assert.Null(send.Override);
            Assert.Equal(Category.DataWrite, send.Effective);
            Assert.Equal(ExternalSendKind.Email, send.ExternalSend);
            Assert.Equal("Data write", send.DefaultText);
            Assert.Null(list.All.Single(r => r.Message == "Create").ExternalSend);
            Assert.DoesNotContain(list.All, r => r.Message == "ExecuteMultiple" || r.Message == "ExecuteAsync");
        }

        [Fact]
        public void An_override_shows_on_its_message_and_a_new_name_is_added_as_not_in_the_tool()
        {
            var list = new SdkMessageList(new[] { Entry("Create", Category.Unknown), Entry("contoso_NewMessage", Category.Read) });

            var create = list.All.Single(r => r.Message == "Create");
            Assert.Equal(Category.DataWrite, create.Default);
            Assert.Equal(Category.Unknown, create.Override);
            Assert.Equal(Category.Unknown, create.Effective);
            var added = list.All.Single(r => r.Message == "contoso_NewMessage");
            Assert.Null(added.Default);
            Assert.Equal(Category.Read, added.Effective);
            Assert.Equal("Unknown (not in the tool's list)", added.DefaultText);
        }

        [Fact]
        public void Messages_found_in_the_environment_that_the_tool_does_not_list_are_shown_as_Unknown()
        {
            // The environment's sdkmessage table also holds its Custom APIs and the messages the tool lists; only the others are new.
            var list = new SdkMessageList(new[] { Entry("contoso_Overridden", Category.Read) },
                new[] { "Create", "contoso_ArchiveSnapshots", "contoso_RecalculateScore", "contoso_Overridden", "ExecuteMultiple", "contoso_archivesnapshots" },
                name => name == "contoso_RecalculateScore");

            var found = list.All.Where(r => r.FoundInEnvironment).Select(r => r.Message).ToArray();
            Assert.Equal(new[] { "contoso_ArchiveSnapshots", "contoso_Overridden" }, found);
            var archive = list.All.Single(r => r.Message == "contoso_ArchiveSnapshots");
            Assert.Equal(Category.Unknown, archive.Effective);
            Assert.Equal("Unknown (found in this environment)", archive.DefaultText);
            Assert.Equal(Category.Read, list.All.Single(r => r.Message == "contoso_Overridden").Effective);
            Assert.False(list.All.Single(r => r.Message == "Create").FoundInEnvironment);
            Assert.DoesNotContain(list.All, r => r.Message == "contoso_RecalculateScore");
        }

        [Fact]
        public void Search_keeps_the_names_that_hold_the_text_ignoring_case()
        {
            var list = new SdkMessageList(null);

            Assert.Equal(new[] { "BackgroundSendEmail", "SendEmail", "SendEmailFromTemplate" }, list.Search("sendemail").Select(r => r.Message));
            Assert.Equal(list.All.Count, list.Search("  ").Count);
        }

        [Fact]
        public void The_count_line_says_how_many_are_overridden_and_how_many_the_environment_added()
        {
            var total = MessageClassifier.DefaultMessages.Count();
            Assert.Equal(total + " messages", new SdkMessageList(null).CountText);
            Assert.Equal((total + 2) + " messages, 2 changed, 1 found in this environment",
                new SdkMessageList(new[] { Entry("Create", Category.Unknown), Entry("contoso_NewMessage", Category.Read) }, new[] { "contoso_ArchiveSnapshots" }).CountText);
        }
    }
}
