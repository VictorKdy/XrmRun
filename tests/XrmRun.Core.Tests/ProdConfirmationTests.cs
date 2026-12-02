using XrmRun.Core;
using Xunit;

namespace XrmRun.Core.Tests
{
    // Spec 6.2 step 5, 7.4, 10.7: real writes in a manual run on a Prod connection need the environment name typed first.
    public class ProdConfirmationTests
    {
        const string Url = "https://contoso.crm4.example/";

        static LayerAPolicy Confirmed(EnvironmentTag tag) => LayerAPolicy.Defaults(tag).ConfirmedAs(tag);

        static ProdConfirmation For(LayerAPolicy policy, RunMode mode = RunMode.Manual, bool dryRun = false, string connection = "Contoso Prod", string url = Url, string alias = "prod") =>
            ProdConfirmation.For(policy, mode, dryRun, connection, url, alias, "MigrateAccounts");

        [Fact]
        public void A_manual_run_with_real_writes_on_Prod_needs_it()
        {
            var confirmation = For(Confirmed(EnvironmentTag.Prod));

            Assert.NotNull(confirmation);
            Assert.Equal("Contoso Prod", confirmation.ConnectionName);
            Assert.Equal(Url, confirmation.WebUrl);
            Assert.Equal("MigrateAccounts", confirmation.ScriptName);
        }

        [Fact]
        public void A_DryRun_run_on_Prod_does_not_need_it()
        {
            Assert.Null(For(Confirmed(EnvironmentTag.Prod), dryRun: true));
        }

        [Fact]
        public void A_bridge_run_on_Prod_does_not_need_it()
        {
            Assert.Null(For(Confirmed(EnvironmentTag.Prod), RunMode.Bridge));
        }

        [Theory]
        [InlineData(EnvironmentTag.Dev)]
        [InlineData(EnvironmentTag.UAT)]
        [InlineData(EnvironmentTag.Sandbox)]
        [InlineData(EnvironmentTag.Other)]
        public void A_run_off_Prod_does_not_need_it(EnvironmentTag tag)
        {
            Assert.Null(For(Confirmed(tag)));
        }

        // Stricter than the tag alone: a Prod guess the user has not confirmed counts as Prod (spec 10.7).
        [Fact]
        public void An_unconfirmed_Prod_guess_needs_it()
        {
            Assert.NotNull(For(LayerAPolicy.Defaults(EnvironmentTag.Prod)));
        }

        [Fact]
        public void An_unconfirmed_Dev_guess_does_not_need_it()
        {
            Assert.Null(For(LayerAPolicy.Defaults(EnvironmentTag.Dev)));
        }

        [Theory]
        [InlineData("https://contoso.crm4.example/", "contoso")]
        [InlineData("https://contoso-prod.crm.example", "contoso-prod")]
        [InlineData("contoso.crm4.example", "contoso")]
        [InlineData("https://CONTOSO.crm4.example/", "contoso")]
        public void The_name_to_type_is_the_first_part_of_the_URL_host(string url, string expected)
        {
            Assert.Equal(expected, For(Confirmed(EnvironmentTag.Prod), url: url).ExpectedName);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("not a url")]
        public void Without_a_usable_URL_the_name_to_type_is_the_connection_name(string url)
        {
            Assert.Equal("Contoso Prod", For(Confirmed(EnvironmentTag.Prod), connection: "  Contoso Prod ", url: url).ExpectedName);
        }

        [Theory]
        [InlineData("contoso", true)]
        [InlineData("  contoso  ", true)] // spaces around are ignored
        [InlineData("Contoso", false)] // case counts
        [InlineData("contoso-dev", false)]
        [InlineData("contos", false)]
        [InlineData("", false)]
        [InlineData(null, false)] // Cancel
        public void Only_the_exact_name_confirms(string typed, bool accepted)
        {
            Assert.Equal(accepted, For(Confirmed(EnvironmentTag.Prod)).Accepts(typed));
        }

        [Fact]
        public void Without_a_URL_or_a_connection_name_the_name_to_type_is_the_alias()
        {
            Assert.Equal("prod", For(Confirmed(EnvironmentTag.Prod), connection: " ", url: null, alias: " prod ").ExpectedName);
        }

        [Fact]
        public void With_no_name_to_type_nothing_confirms()
        {
            var confirmation = For(Confirmed(EnvironmentTag.Prod), connection: null, url: null, alias: "");

            Assert.Equal(string.Empty, confirmation.ExpectedName);
            Assert.False(confirmation.Accepts(""));
            Assert.False(confirmation.Accepts("  "));
        }

        // The summary says what Layer A lets this run really write: Allow cells only (DryRun only and Deny block a real write).
        [Fact]
        public void The_summary_names_the_categories_Layer_A_lets_this_run_really_write()
        {
            var policy = Confirmed(EnvironmentTag.Prod); // Manual: all Allow, Unknown Deny
            policy.Set(Category.MetadataWrite, RunMode.Manual, GridValue.DryRunOnly);

            var confirmation = For(policy);

            Assert.Equal(new[] { Category.DataWrite, Category.Solution, Category.CustomAPI }, confirmation.RealWrites);
            Assert.Equal("Layer A lets this run really write: Data write, Solution / publish, Custom API. Blocked: Metadata write, Unknown message.",
                confirmation.Summary);
        }

        [Fact]
        public void The_summary_says_so_when_Layer_A_lets_no_real_write_through()
        {
            var policy = Confirmed(EnvironmentTag.Prod);
            foreach (var category in new[] { Category.DataWrite, Category.MetadataWrite, Category.Solution, Category.CustomAPI })
                policy.Set(category, RunMode.Manual, GridValue.Deny);

            var confirmation = For(policy);

            Assert.Empty(confirmation.RealWrites);
            Assert.Equal("Layer A blocks every write in this run.", confirmation.Summary);
        }

        // Spec 7.5, 10.7: the Custom API overrides of the Manual column are counted; those of the Bridge column don't apply.
        [Fact]
        public void The_summary_counts_the_manual_Custom_API_overrides()
        {
            var policy = Confirmed(EnvironmentTag.Prod);
            policy.Set(Category.MetadataWrite, RunMode.Manual, GridValue.Deny);
            policy.SetOverride("contoso_RecalculateScore", RunMode.Manual, ApiOverride.Deny);
            policy.SetOverride("contoso_ArchiveOldCases", RunMode.Manual, ApiOverride.Deny);
            policy.SetOverride("contoso_GetScoreHistory", RunMode.Manual, ApiOverride.Allow);
            policy.SetOverride("contoso_SendOutbox", RunMode.Bridge, ApiOverride.Allow);
            policy.SetOverride("Merge", RunMode.Manual, ApiOverride.Allow); // an SDK message: no override applies

            Assert.Equal("Layer A lets this run really write: Data write, Solution / publish, Custom API. Blocked: Metadata write, Unknown message."
                + " Custom API overrides: 1 Allow, 2 Deny.", For(policy).Summary);
        }

        // An override for an API no longer in the connection's customapi table does nothing (the message is Unknown now), so it isn't
        // counted; without the list, every override is.
        [Fact]
        public void The_summary_leaves_out_overrides_of_APIs_no_longer_in_the_list()
        {
            var policy = Confirmed(EnvironmentTag.Prod);
            policy.SetOverride("contoso_RecalculateScore", RunMode.Manual, ApiOverride.Allow);
            policy.SetOverride("contoso_RemovedLastWeek", RunMode.Manual, ApiOverride.Deny);
            var apis = new CustomApiList(new[] { new CustomApi("contoso_RecalculateScore", "Recalculate score", false, "account", false) });

            var confirmation = ProdConfirmation.For(policy, RunMode.Manual, false, "Contoso Prod", Url, "prod", "MigrateAccounts", apis);

            Assert.EndsWith(" Custom API overrides: 1 Allow.", confirmation.Summary);
            Assert.EndsWith(" Custom API overrides: 1 Allow, 1 Deny.", For(policy).Summary);
        }

        [Fact]
        public void With_every_write_category_blocked_an_allowed_Custom_API_is_still_named_in_the_summary()
        {
            var policy = Confirmed(EnvironmentTag.Prod);
            foreach (var category in new[] { Category.DataWrite, Category.MetadataWrite, Category.Solution, Category.CustomAPI })
                policy.Set(category, RunMode.Manual, GridValue.Deny);
            policy.SetOverride("contoso_RecalculateScore", RunMode.Manual, ApiOverride.Allow);

            Assert.Equal("Layer A blocks every write category in this run. Custom API overrides: 1 Allow.", For(policy).Summary);
        }

        [Fact]
        public void The_summary_follows_the_policy_as_enforced()
        {
            var guess = LayerAPolicy.Defaults(EnvironmentTag.Prod);
            guess.Set(Category.Unknown, RunMode.Manual, GridValue.Allow); // not in force while the tag is a guess

            Assert.DoesNotContain(Category.Unknown, For(guess).RealWrites);
        }

        [Fact]
        public void The_refusal_reason_is_fixed()
        {
            Assert.Equal("Prod confirmation refused", ProdConfirmation.RefusedReason);
        }
    }
}
