using System.Linq;
using XrmRun.Core;
using Xunit;

namespace XrmRun.Core.Tests
{
    // Spec 7.2: the user's message overrides, as a run looks them up.
    public class MessageOverridesTests
    {
        static MessageOverride Entry(string message, Category category) => new MessageOverride { Message = message, Category = category };

        [Fact]
        public void An_override_is_found_by_its_name_ignoring_case_and_spaces_around_it()
        {
            var overrides = new MessageOverrides(new[] { Entry(" SendEmail ", Category.Unknown) });

            Assert.Equal(Category.Unknown, overrides.Of("sendemail"));
            Assert.Null(overrides.Of("SendFax"));
            Assert.Null(overrides.Of(null));
        }

        [Fact]
        public void A_saved_entry_a_run_could_not_use_is_left_out()
        {
            // Settings edited by hand: an empty name, a wrapper (classified by its inner requests), CustomAPI (a per-connection
            // category), a null entry.
            var overrides = new MessageOverrides(new[]
            {
                Entry("", Category.Read), Entry("ExecuteMultiple", Category.Read), Entry("contoso_NewMessage", Category.CustomAPI), null
            });

            Assert.Equal(0, overrides.Count);
            Assert.Null(overrides.Of("ExecuteMultiple"));
            Assert.Null(overrides.Of("contoso_NewMessage"));
        }

        [Fact]
        public void The_last_entry_for_a_name_wins()
        {
            var overrides = new MessageOverrides(new[] { Entry("Create", Category.Read), Entry("create", Category.Unknown) });

            Assert.Equal(Category.Unknown, overrides.Of("Create"));
            Assert.Equal(1, overrides.Count);
        }

        [Fact]
        public void None_has_no_override()
        {
            Assert.Equal(0, MessageOverrides.None.Count);
            Assert.Null(MessageOverrides.None.Of("Create"));
            Assert.Equal(0, new MessageOverrides(null).Count);
        }
    }
}
