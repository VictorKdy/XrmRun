using XrmRun.Core;
using Xunit;

namespace XrmRun.Core.Tests
{
    public class TargetEnvRuleTests
    {
        [Fact]
        public void A_TargetEnv_equal_to_the_alias_lets_the_run_go_on()
        {
            Assert.Null(TargetEnvRule.Check("dev", "dev"));
        }

        [Fact]
        public void A_missing_TargetEnv_blocks_and_says_which_line_to_add()
        {
            var reason = TargetEnvRule.Check(null, "dev");

            Assert.Equal(BlockLayer.TargetEnv, reason.Layer);
            Assert.Equal("TargetEnv is missing. Add const string TargetEnv = \"dev\"; // @host to run against dev.", reason.Rule);
            Assert.Null(reason.Category);
            Assert.Null(reason.Request);
        }

        [Fact]
        public void A_missing_TargetEnv_on_a_connection_without_alias_still_says_TargetEnv_is_missing()
        {
            Assert.StartsWith("TargetEnv is missing", TargetEnvRule.Check(null, "").Rule);
        }

        [Fact]
        public void A_different_alias_blocks_with_both_values()
        {
            Assert.Equal("TargetEnv is \"prod\" but this connection's alias is \"dev\".", TargetEnvRule.Check("prod", "dev").Rule);
        }

        [Theory]
        [InlineData("Dev", "dev")]
        [InlineData("DEV", "dev")]
        [InlineData(" dev ", "dev")]
        [InlineData("dev", " Dev ")]
        public void The_match_ignores_case_and_surrounding_spaces(string targetEnv, string alias)
        {
            Assert.Null(TargetEnvRule.Check(targetEnv, alias));
        }

        [Fact]
        public void Spaces_inside_the_value_still_count()
        {
            Assert.NotNull(TargetEnvRule.Check("de v", "dev"));
        }

        [Fact]
        public void An_alias_of_only_spaces_counts_as_no_alias()
        {
            Assert.Equal("This connection has no alias yet, so no TargetEnv can match it. Set its alias first.", TargetEnvRule.Check("dev", "  ").Rule);
        }

        [Fact]
        public void A_connection_without_alias_blocks_any_TargetEnv()
        {
            Assert.Equal("This connection has no alias yet, so no TargetEnv can match it. Set its alias first.", TargetEnvRule.Check("dev", null).Rule);
        }

        // Spec 7.7: the TargetEnv mismatch bar of a script tab.
        [Fact]
        public void A_TargetEnv_naming_another_alias_shows_the_bar_with_a_fix_to_the_tab_alias()
        {
            var bar = TargetEnvRule.Mismatch("dev", "uat", "Contoso UAT");

            Assert.Equal("TargetEnv is \"dev\" but this tab runs on Contoso UAT (alias \"uat\"). XrmRun blocks runs here until they match.", bar.Message);
            Assert.Equal("Set TargetEnv to \"uat\"", bar.FixLabel);
            Assert.Equal("uat", bar.FixValue);
        }

        [Theory]
        [InlineData("uat", "uat")]
        [InlineData(" UAT ", "uat")]
        [InlineData("uat", " Uat ")]
        public void A_TargetEnv_the_run_accepts_shows_no_bar(string targetEnv, string alias)
        {
            Assert.Null(TargetEnvRule.Mismatch(targetEnv, alias, "Contoso UAT"));
        }

        [Theory]
        [InlineData(null, "uat")]
        [InlineData("dev", "")]
        [InlineData("dev", "  ")]
        [InlineData("dev", null)]
        public void No_bar_without_a_TargetEnv_to_rewrite_or_an_alias_to_write(string targetEnv, string alias)
        {
            Assert.Null(TargetEnvRule.Mismatch(targetEnv, alias, "Contoso UAT"));
        }

        [Fact]
        public void The_fix_writes_the_alias_without_its_surrounding_spaces()
        {
            Assert.Equal("uat", TargetEnvRule.Mismatch("dev", " uat ", "Contoso UAT").FixValue);
        }

        [Fact]
        public void A_connection_without_a_name_is_named_by_its_alias_alone()
        {
            Assert.Equal("TargetEnv is \"dev\" but this tab runs on alias \"uat\". XrmRun blocks runs here until they match.", TargetEnvRule.Mismatch("dev", "uat", null).Message);
        }
    }
}
