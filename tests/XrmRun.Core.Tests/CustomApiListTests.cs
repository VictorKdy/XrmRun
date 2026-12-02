using System.Linq;
using XrmRun.Core;
using Xunit;

namespace XrmRun.Core.Tests
{
    // Spec 7.2, 10.5: the Custom APIs of a connection as the APIs tab lists them, and the Microsoft ones it hides until asked.
    public class CustomApiListTests
    {
        static CustomApiList Sample() => new CustomApiList(new[]
        {
            new CustomApi("contoso_RecalculateScore", "Recalculate score", false, "account", false),
            new CustomApi("contoso_GetScoreHistory", "Get score history", true, null, false),
            new CustomApi("msdyn_ProcessQueue", "Process queue", false, null, true),
            new CustomApi("adx_ResetPortalCache", "Reset portal cache", false, null, true),
            new CustomApi("SetFeatureStatus", "Set feature status", false, null, true)
        });

        static string[] Names(System.Collections.Generic.IEnumerable<CustomApi> apis) => apis.Select(a => a.UniqueName).ToArray();

        [Fact]
        public void The_list_is_sorted_by_name_and_matches_a_message_without_case()
        {
            var list = Sample();

            Assert.Equal(new[] { "adx_ResetPortalCache", "contoso_GetScoreHistory", "contoso_RecalculateScore", "msdyn_ProcessQueue", "SetFeatureStatus" }, Names(list.All));
            Assert.True(list.Contains("CONTOSO_recalculatescore"));
            Assert.False(list.Contains("contoso_Recalculate"));
            Assert.False(list.Contains(null));
        }

        [Fact]
        public void Microsoft_APIs_are_hidden_until_asked()
        {
            var list = Sample();

            Assert.Equal(new[] { "contoso_GetScoreHistory", "contoso_RecalculateScore" }, Names(list.Search("", showMicrosoft: false)));
            Assert.Equal(5, list.Search(null, showMicrosoft: true).Count);
        }

        [Fact]
        public void The_search_looks_in_the_unique_and_display_names_without_case()
        {
            var list = Sample();

            Assert.Equal(new[] { "contoso_GetScoreHistory", "contoso_RecalculateScore" }, Names(list.Search(" SCORE ", showMicrosoft: true)));
            Assert.Equal(new[] { "msdyn_ProcessQueue" }, Names(list.Search("process queue", showMicrosoft: true)));
            Assert.Empty(list.Search("process queue", showMicrosoft: false));
        }

        [Theory]
        [InlineData("msdyn_ProcessQueue", true, true)]
        [InlineData("mspp_CreatePortal", true, true)]
        [InlineData("adx_ResetPortalCache", true, true)]
        [InlineData("SetFeatureStatus", true, true)]
        [InlineData("msdyn_ProcessQueue", false, false)] // unmanaged: made in this environment, whatever its prefix
        [InlineData("contoso_RecalculateScore", true, false)] // a customer's managed solution
        [InlineData("smsx_Send", true, false)]
        public void A_managed_API_with_no_prefix_or_a_Microsoft_prefix_is_a_Microsoft_one(string name, bool managed, bool microsoft)
        {
            Assert.Equal(microsoft, new CustomApi(name, name, false, null, managed).IsMicrosoft);
        }

        [Fact]
        public void An_API_named_like_an_SDK_message_keeps_the_SDK_category()
        {
            Assert.Equal(Category.DataWrite, new CustomApi("Merge", "Merge", false, null, true).SdkCategory);
            Assert.Null(new CustomApi("contoso_RecalculateScore", "Recalculate score", false, "account", false).SdkCategory);
        }

        [Fact]
        public void A_row_says_what_the_API_is()
        {
            Assert.Equal("Action · account", new CustomApi("contoso_RecalculateScore", "", false, "account", false).Kind);
            Assert.Equal("Function · unbound", new CustomApi("contoso_GetScoreHistory", "", true, " ", false).Kind);
            Assert.Equal("Action · unbound · SDK message, follows Data write", new CustomApi("Merge", "", false, null, true).Kind);
        }

        [Fact]
        public void The_count_line_says_how_many_Microsoft_APIs_are_hidden()
        {
            Assert.Equal("5 Custom APIs, 3 from Microsoft hidden", Sample().CountText(showMicrosoft: false));
            Assert.Equal("5 Custom APIs", Sample().CountText(showMicrosoft: true));
            Assert.Equal("1 Custom API", new CustomApiList(new[] { new CustomApi("contoso_X", "", false, null, false) }).CountText(false));
        }

        [Fact]
        public void An_override_can_be_set_once_the_tag_is_confirmed_and_never_on_an_SDK_message()
        {
            var api = new CustomApi("contoso_RecalculateScore", "", false, null, false);
            var guessed = LayerAPolicy.Defaults(EnvironmentTag.Dev);
            guessed.SetOverride(api.UniqueName, RunMode.Manual, ApiOverride.Deny);
            var confirmed = LayerAPolicy.Defaults(EnvironmentTag.Dev).ConfirmedAs(EnvironmentTag.Dev);
            confirmed.SetOverride(api.UniqueName, RunMode.Manual, ApiOverride.Deny);
            confirmed.SetOverride("Merge", RunMode.Manual, ApiOverride.Deny);

            Assert.False(guessed.CanOverride(api));
            Assert.Equal(ApiOverride.Inherit, guessed.OverrideShown(api, RunMode.Manual));
            Assert.True(confirmed.CanOverride(api));
            Assert.Equal(ApiOverride.Deny, confirmed.OverrideShown(api, RunMode.Manual));
            var merge = new CustomApi("Merge", "", false, null, true);
            Assert.False(confirmed.CanOverride(merge));
            Assert.Equal(ApiOverride.Inherit, confirmed.OverrideShown(merge, RunMode.Manual));
        }
    }
}
