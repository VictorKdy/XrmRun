using System.Linq;
using XrmRun.Core;
using Xunit;

namespace XrmRun.Core.Tests
{
    // Spec 7.3 (category grid, presets), 7.4 (defaults per tag), 7.5 (other switches), 9 (run root).
    public class LayerAPolicyTests
    {
        static readonly Category[] Categories = { Category.Read, Category.DataWrite, Category.MetadataWrite, Category.Solution, Category.CustomAPI, Category.Unknown };

        // One letter per category, in the order above: A Allow, D Deny, R DryRun only, P Approval.
        static string Column(LayerAPolicy policy, RunMode mode) =>
            new string(Categories.Select(c => Letter(policy.Get(c, mode))).ToArray());

        static char Letter(GridValue value)
        {
            switch (value)
            {
                case GridValue.Allow: return 'A';
                case GridValue.Deny: return 'D';
                case GridValue.DryRunOnly: return 'R';
                case GridValue.Approval: return 'P';
                default: return '?';
            }
        }

        [Theory]
        //                                   Read Data Meta Sol API Unknown
        [InlineData(EnvironmentTag.Dev, "AAAAAA", "AADDAD")]
        [InlineData(EnvironmentTag.UAT, "AAAAAD", "ARDDPD")]
        [InlineData(EnvironmentTag.Sandbox, "AAAAAD", "ARDDPD")]
        [InlineData(EnvironmentTag.Other, "AAAAAD", "ARDDPD")]
        [InlineData(EnvironmentTag.Prod, "AAAAAD", "ADDDDD")]
        public void Each_tag_starts_with_the_grid_of_spec_7_4(EnvironmentTag tag, string manual, string bridge)
        {
            var policy = LayerAPolicy.Defaults(tag);

            Assert.Equal(tag, policy.Tag);
            Assert.Equal(manual, Column(policy, RunMode.Manual));
            Assert.Equal(bridge, Column(policy, RunMode.Bridge));
        }

        [Theory]
        //                                 Read Data Meta Sol API Unknown
        [InlineData(BridgePreset.ReadOnly, "ADDDDD")]
        [InlineData(BridgePreset.Data, "AADDAD")]
        [InlineData(BridgePreset.Metadata, "ADAADD")]
        [InlineData(BridgePreset.Full, "AAAAAD")]
        public void A_preset_fills_the_Bridge_column_and_leaves_Manual_as_it_was(BridgePreset preset, string bridge)
        {
            var policy = LayerAPolicy.Defaults(EnvironmentTag.UAT);

            policy.ApplyPreset(preset);

            Assert.Equal(bridge, Column(policy, RunMode.Bridge));
            Assert.Equal("AAAAAD", Column(policy, RunMode.Manual));
        }

        [Fact]
        public void A_preset_fills_a_grid_that_lacks_rows()
        {
            var policy = new LayerAPolicy();

            policy.ApplyPreset(BridgePreset.Data);

            Assert.Equal("AADDAD", Column(policy, RunMode.Bridge));
            Assert.Equal("DDDDDD", Column(policy, RunMode.Manual));
        }

        // Spec 7.5: the RunAs allowed users, edited in the Policy tab, per kind of run.
        [Fact]
        public void An_allowed_user_is_added_by_email_or_id_to_one_kind_of_run()
        {
            var policy = LayerAPolicy.Defaults(EnvironmentTag.Dev);

            Assert.Null(policy.AddAllowedUser(RunMode.Manual, " alex@contoso.example "));
            Assert.Null(policy.AddAllowedUser(RunMode.Manual, "{7C1E9A40-2B5D-4F0E-9D33-0A8B6E21F4C7}"));

            Assert.Equal(new[] { "alex@contoso.example", "7c1e9a40-2b5d-4f0e-9d33-0a8b6e21f4c7" }, policy.Manual.AllowedUsers);
            Assert.Empty(policy.Bridge.AllowedUsers);
        }

        [Theory]
        [InlineData("", "Name a user by email or by systemuser id.")]
        [InlineData("alex", "Name a user by email or by systemuser id.")]
        [InlineData("ALEX@contoso.example", "ALEX@contoso.example is already in the list.")]
        public void An_allowed_user_that_is_empty_not_a_user_or_already_listed_is_refused(string user, string refusal)
        {
            var policy = LayerAPolicy.Defaults(EnvironmentTag.Dev);
            policy.AddAllowedUser(RunMode.Bridge, "alex@contoso.example");

            Assert.Equal(refusal, policy.AddAllowedUser(RunMode.Bridge, user));
            Assert.Single(policy.Bridge.AllowedUsers);
        }

        [Fact]
        public void Removing_an_allowed_user_matches_it_by_its_text()
        {
            var policy = LayerAPolicy.Defaults(EnvironmentTag.Dev);
            policy.AddAllowedUser(RunMode.Manual, "alex@contoso.example");
            policy.AddAllowedUser(RunMode.Manual, "sam@contoso.example");

            policy.RemoveAllowedUser(RunMode.Manual, "ALEX@contoso.example");

            Assert.Equal(new[] { "sam@contoso.example" }, policy.Manual.AllowedUsers);
        }

        // Spec 7.4: an empty list lets RunAs name any user, so removing the last Bridge user on Prod (RunAs on for bridge runs) widens it.
        [Fact]
        public void Removing_the_last_bridge_allowed_user_on_Prod_raises_the_Bridge_column()
        {
            var policy = LayerAPolicy.Defaults(EnvironmentTag.Prod).ConfirmedAs(EnvironmentTag.Prod);
            policy.Set(BridgeSwitch.RunAs, true);
            policy.AddAllowedUser(RunMode.Bridge, "alex@contoso.example");
            policy.AddAllowedUser(RunMode.Manual, "alex@contoso.example");

            Assert.True(policy.RaisesProdBridgeByRemoving(RunMode.Bridge, "ALEX@contoso.example"));
            Assert.False(policy.RaisesProdBridgeByRemoving(RunMode.Manual, "alex@contoso.example"));
            policy.AddAllowedUser(RunMode.Bridge, "sam@contoso.example");
            Assert.False(policy.RaisesProdBridgeByRemoving(RunMode.Bridge, "alex@contoso.example"));
            policy.Set(BridgeSwitch.RunAs, false);
            policy.RemoveAllowedUser(RunMode.Bridge, "sam@contoso.example");
            Assert.False(policy.RaisesProdBridgeByRemoving(RunMode.Bridge, "alex@contoso.example"));
        }

        [Fact]
        public void Approval_is_refused_in_the_Manual_column()
        {
            var policy = LayerAPolicy.Defaults(EnvironmentTag.Dev);

            var error = Assert.Throws<System.ArgumentException>(() => policy.Set(Category.CustomAPI, RunMode.Manual, GridValue.Approval));

            Assert.Equal("Approval is for bridge runs only.", error.Message);
            Assert.Equal(GridValue.Allow, policy.Get(Category.CustomAPI, RunMode.Manual));
        }

        [Theory]
        [InlineData(RunMode.Manual)]
        [InlineData(RunMode.Bridge)]
        public void DryRun_only_is_refused_for_Read(RunMode mode)
        {
            var policy = LayerAPolicy.Defaults(EnvironmentTag.Dev);

            var error = Assert.Throws<System.ArgumentException>(() => policy.Set(Category.Read, mode, GridValue.DryRunOnly));

            Assert.Equal("DryRun only is for categories that write.", error.Message);
            Assert.Equal(GridValue.Allow, policy.Get(Category.Read, mode));
        }

        [Fact]
        public void Set_changes_one_cell_only()
        {
            var policy = LayerAPolicy.Defaults(EnvironmentTag.Prod);

            policy.Set(Category.Solution, RunMode.Bridge, GridValue.Approval);
            policy.Set(Category.Unknown, RunMode.Manual, GridValue.DryRunOnly);

            Assert.Equal("ADDPDD", Column(policy, RunMode.Bridge));
            Assert.Equal("AAAAAR", Column(policy, RunMode.Manual));
        }

        [Theory]
        [InlineData(Category.Read, RunMode.Manual, "Deny,Allow")]
        [InlineData(Category.Read, RunMode.Bridge, "Deny,Approval,Allow")]
        [InlineData(Category.DataWrite, RunMode.Manual, "Deny,DryRunOnly,Allow")]
        [InlineData(Category.Unknown, RunMode.Bridge, "Deny,DryRunOnly,Approval,Allow")]
        public void Each_cell_offers_only_the_values_it_may_hold(Category category, RunMode mode, string values)
        {
            Assert.Equal(values, string.Join(",", LayerAPolicy.ValuesFor(category, mode)));
        }

        [Theory]
        [InlineData(EnvironmentTag.Dev, true, true)]
        [InlineData(EnvironmentTag.UAT, false, false)]
        [InlineData(EnvironmentTag.Sandbox, false, false)]
        [InlineData(EnvironmentTag.Other, false, false)]
        [InlineData(EnvironmentTag.Prod, false, false)]
        public void Each_tag_starts_with_the_switches_of_spec_7_4_and_7_5(EnvironmentTag tag, bool bridgeOn, bool bridgeBypass)
        {
            var policy = LayerAPolicy.Defaults(tag);

            Assert.Equal(bridgeOn, policy.BridgeOn);
            Assert.Equal(bridgeBypass, policy.Bridge.BypassAllowed);
            Assert.False(policy.Bridge.RunAsAllowed);
            Assert.True(policy.Manual.BypassAllowed);
            Assert.True(policy.Manual.RunAsAllowed);
            Assert.Empty(policy.Manual.AllowedUsers);
            Assert.Empty(policy.Bridge.AllowedUsers);
            Assert.False(policy.UnrestrictedCodeViaBridge);
            Assert.Equal("", policy.RunRoot);
            Assert.False(policy.TagConfirmed);
        }

        // P3-01 decisions: an unconfirmed tag counts as Other (Prod stays Prod, stricter still); invalid cells count as Deny.
        [Theory]
        [InlineData(EnvironmentTag.Dev, EnvironmentTag.Other)]
        [InlineData(EnvironmentTag.UAT, EnvironmentTag.Other)]
        [InlineData(EnvironmentTag.Sandbox, EnvironmentTag.Other)]
        [InlineData(EnvironmentTag.Other, EnvironmentTag.Other)]
        [InlineData(EnvironmentTag.Prod, EnvironmentTag.Prod)]
        public void An_unconfirmed_tag_is_enforced_with_the_defaults_of_Other_or_Prod(EnvironmentTag guess, EnvironmentTag enforcedTag)
        {
            var guessed = LayerAPolicy.Defaults(guess);
            guessed.Manual.BypassAllowed = false; // a change the run must not follow either while the tag is a guess
            guessed.RunRoot = "runs";

            var enforced = guessed.Enforced(out var fixes);

            var expected = LayerAPolicy.Defaults(enforcedTag);
            Assert.Equal(enforcedTag, enforced.Tag);
            Assert.Equal(Column(expected, RunMode.Manual), Column(enforced, RunMode.Manual));
            Assert.Equal(Column(expected, RunMode.Bridge), Column(enforced, RunMode.Bridge));
            Assert.True(enforced.Manual.BypassAllowed);
            Assert.Equal(expected.BridgeOn, enforced.BridgeOn);
            Assert.Equal("runs", enforced.RunRoot);
            Assert.Empty(fixes);
        }

        [Fact]
        public void A_confirmed_policy_is_enforced_as_it_is_and_left_unchanged()
        {
            var policy = LayerAPolicy.Defaults(EnvironmentTag.Dev);
            policy.TagConfirmed = true;
            policy.Set(Category.Solution, RunMode.Manual, GridValue.DryRunOnly);

            var enforced = policy.Enforced(out var fixes);

            Assert.NotSame(policy, enforced);
            Assert.Equal("AAARAA", Column(enforced, RunMode.Manual));
            Assert.Equal("AADDAD", Column(enforced, RunMode.Bridge));
            Assert.Empty(fixes);
            enforced.Set(Category.Read, RunMode.Manual, GridValue.Deny);
            Assert.Equal(GridValue.Allow, policy.Get(Category.Read, RunMode.Manual));
        }

        [Theory]
        // Approval may send a real write once the user approves it; DryRun only never does.
        [InlineData(GridValue.DryRunOnly, GridValue.Approval, GridValue.DryRunOnly)]
        [InlineData(GridValue.Allow, GridValue.Approval, GridValue.Approval)]
        [InlineData(GridValue.Allow, GridValue.DryRunOnly, GridValue.DryRunOnly)]
        [InlineData(GridValue.Approval, GridValue.Deny, GridValue.Deny)]
        public void A_category_listed_twice_is_enforced_with_its_stricter_Bridge_value(GridValue first, GridValue second, GridValue enforcedValue)
        {
            var policy = LayerAPolicy.Defaults(EnvironmentTag.Dev);
            policy.TagConfirmed = true;
            policy.Grid.Single(r => r.Category == Category.DataWrite).Bridge = first;
            policy.Grid.Add(new CategoryRule { Category = Category.DataWrite, Manual = GridValue.Allow, Bridge = second });

            Assert.Equal(enforcedValue, policy.Enforced(out _).Get(Category.DataWrite, RunMode.Bridge));
        }

        [Fact]
        public void Cells_that_cannot_hold_their_value_are_enforced_as_Deny_with_one_line_each()
        {
            var policy = LayerAPolicy.Defaults(EnvironmentTag.Dev);
            policy.TagConfirmed = true;
            policy.Grid.Single(r => r.Category == Category.DataWrite).Manual = GridValue.Approval;
            policy.Grid.Single(r => r.Category == Category.Read).Bridge = GridValue.DryRunOnly;
            policy.Grid.Single(r => r.Category == Category.CustomAPI).Manual = (GridValue)9;

            var enforced = policy.Enforced(out var fixes);

            Assert.Equal("ADAADA", Column(enforced, RunMode.Manual));
            Assert.Equal("DADDAD", Column(enforced, RunMode.Bridge));
            Assert.Equal(new[]
            {
                "Layer A: Read › Bridge holds DryRunOnly, which it can't, so it counts as Deny. Fix it in the Policy tab.",
                "Layer A: DataWrite › Manual holds Approval, which it can't, so it counts as Deny. Fix it in the Policy tab.",
                "Layer A: CustomAPI › Manual holds 9, which it can't, so it counts as Deny. Fix it in the Policy tab."
            }, fixes);
        }

        // Spec 7.4: raising a Prod Bridge value above Read asks "at your own risk" first.
        [Theory]
        [InlineData(EnvironmentTag.Prod, Category.DataWrite, RunMode.Bridge, GridValue.DryRunOnly, true)]
        [InlineData(EnvironmentTag.Prod, Category.CustomAPI, RunMode.Bridge, GridValue.Approval, true)]
        [InlineData(EnvironmentTag.Prod, Category.Unknown, RunMode.Bridge, GridValue.Allow, true)]
        [InlineData(EnvironmentTag.Prod, Category.Read, RunMode.Bridge, GridValue.Approval, false)]
        [InlineData(EnvironmentTag.Prod, Category.DataWrite, RunMode.Bridge, GridValue.Deny, false)]
        [InlineData(EnvironmentTag.Prod, Category.DataWrite, RunMode.Manual, GridValue.DryRunOnly, false)]
        [InlineData(EnvironmentTag.UAT, Category.Solution, RunMode.Bridge, GridValue.Allow, false)]
        [InlineData(EnvironmentTag.Dev, Category.Unknown, RunMode.Bridge, GridValue.Allow, false)]
        public void Raising_a_Prod_Bridge_cell_above_Read_needs_a_warning(EnvironmentTag tag, Category category, RunMode mode, GridValue value, bool warn)
        {
            var policy = LayerAPolicy.Defaults(tag);
            policy.TagConfirmed = true;

            Assert.Equal(warn, policy.RaisesProdBridge(category, mode, value));
        }

        [Fact]
        public void Lowering_or_keeping_a_raised_Prod_Bridge_cell_needs_no_warning()
        {
            var policy = LayerAPolicy.Defaults(EnvironmentTag.Prod);
            policy.Set(Category.DataWrite, RunMode.Bridge, GridValue.DryRunOnly);

            Assert.False(policy.RaisesProdBridge(Category.DataWrite, RunMode.Bridge, GridValue.DryRunOnly));
            Assert.False(policy.RaisesProdBridge(Category.DataWrite, RunMode.Bridge, GridValue.Deny));
            // Approval lets real writes through once approved, so it raises DryRun only.
            Assert.True(policy.RaisesProdBridge(Category.DataWrite, RunMode.Bridge, GridValue.Approval));
            Assert.True(policy.RaisesProdBridge(Category.DataWrite, RunMode.Bridge, GridValue.Allow));
            policy.Set(Category.DataWrite, RunMode.Bridge, GridValue.Approval);
            Assert.False(policy.RaisesProdBridge(Category.DataWrite, RunMode.Bridge, GridValue.DryRunOnly));
        }

        [Theory]
        [InlineData(EnvironmentTag.Prod, BridgePreset.ReadOnly, false)]
        [InlineData(EnvironmentTag.Prod, BridgePreset.Data, true)]
        [InlineData(EnvironmentTag.Prod, BridgePreset.Metadata, true)]
        [InlineData(EnvironmentTag.Prod, BridgePreset.Full, true)]
        [InlineData(EnvironmentTag.UAT, BridgePreset.Full, false)]
        public void A_preset_that_raises_a_Prod_Bridge_cell_above_Read_needs_a_warning(EnvironmentTag tag, BridgePreset preset, bool warn)
        {
            Assert.Equal(warn, LayerAPolicy.Defaults(tag).RaisesProdBridge(preset));
        }

        [Fact]
        public void A_preset_that_raises_nothing_on_Prod_needs_no_warning()
        {
            var policy = LayerAPolicy.Defaults(EnvironmentTag.Prod);
            policy.ApplyPreset(BridgePreset.Full);

            Assert.False(policy.RaisesProdBridge(BridgePreset.Data));
        }

        // Spec 7.4: on Prod, turning on a switch that lets bridge runs do more is at the user's own risk too.
        [Theory]
        [InlineData(BridgeSwitch.RunAs)]
        [InlineData(BridgeSwitch.Bypass)]
        [InlineData(BridgeSwitch.UnrestrictedCode)]
        [InlineData(BridgeSwitch.BridgeOn)]
        public void Turning_on_a_Bridge_switch_on_Prod_needs_a_warning(BridgeSwitch setting)
        {
            Assert.True(LayerAPolicy.Defaults(EnvironmentTag.Prod).RaisesProdBridge(setting, true));
        }

        [Theory]
        [InlineData(EnvironmentTag.Dev)]
        [InlineData(EnvironmentTag.UAT)]
        [InlineData(EnvironmentTag.Sandbox)]
        [InlineData(EnvironmentTag.Other)]
        public void Turning_on_a_Bridge_switch_off_Prod_needs_no_warning(EnvironmentTag tag)
        {
            var policy = LayerAPolicy.Defaults(tag);
            policy.Bridge.BypassAllowed = false;
            policy.BridgeOn = false;

            Assert.False(policy.RaisesProdBridge(BridgeSwitch.Bypass, true));
            Assert.False(policy.RaisesProdBridge(BridgeSwitch.BridgeOn, true));
        }

        [Fact]
        public void Turning_off_a_Prod_Bridge_switch_or_leaving_one_on_needs_no_warning()
        {
            var policy = LayerAPolicy.Defaults(EnvironmentTag.Prod);
            policy.Set(BridgeSwitch.RunAs, true);

            Assert.False(policy.RaisesProdBridge(BridgeSwitch.RunAs, true));
            Assert.False(policy.RaisesProdBridge(BridgeSwitch.RunAs, false));
            Assert.False(policy.RaisesProdBridge(BridgeSwitch.Bypass, false));
        }

        [Fact]
        public void Each_Bridge_switch_sets_its_own_setting_only()
        {
            var policy = LayerAPolicy.Defaults(EnvironmentTag.Prod);

            policy.Set(BridgeSwitch.RunAs, true);
            policy.Set(BridgeSwitch.Bypass, true);
            policy.Set(BridgeSwitch.UnrestrictedCode, true);
            policy.Set(BridgeSwitch.BridgeOn, true);

            Assert.True(policy.Bridge.RunAsAllowed && policy.Bridge.BypassAllowed && policy.UnrestrictedCodeViaBridge && policy.BridgeOn);
            Assert.True(policy.Manual.RunAsAllowed && policy.Manual.BypassAllowed); // the Prod defaults, untouched
            policy.Set(BridgeSwitch.Bypass, false);
            Assert.False(policy.Bridge.BypassAllowed);
            Assert.True(policy.Manual.BypassAllowed);
        }

        // Confirming the tag is the user's choice in the Policy tab; until then runs follow the guess's stricter defaults.
        [Fact]
        public void Confirming_the_guessed_tag_starts_from_its_defaults_and_keeps_the_run_root()
        {
            var guess = LayerAPolicy.Defaults(EnvironmentTag.Dev);
            guess.RunRoot = "runs";

            var confirmed = guess.ConfirmedAs(EnvironmentTag.Dev);

            Assert.True(confirmed.TagConfirmed);
            Assert.Equal(EnvironmentTag.Dev, confirmed.Tag);
            Assert.Equal("AAAAAA", Column(confirmed, RunMode.Manual));
            Assert.Equal("AADDAD", Column(confirmed, RunMode.Bridge));
            Assert.True(confirmed.BridgeOn);
            Assert.Equal("runs", confirmed.RunRoot);
            Assert.False(guess.TagConfirmed);
        }

        [Fact]
        public void Confirming_another_tag_than_the_guess_starts_from_that_tags_defaults()
        {
            var confirmed = LayerAPolicy.Defaults(EnvironmentTag.Dev).ConfirmedAs(EnvironmentTag.Prod);

            Assert.True(confirmed.TagConfirmed);
            Assert.Equal(EnvironmentTag.Prod, confirmed.Tag);
            Assert.Equal("ADDDDD", Column(confirmed, RunMode.Bridge));
            Assert.False(confirmed.BridgeOn);
        }

        [Fact]
        public void Changing_a_confirmed_tag_resets_the_grid_and_switches_to_the_new_tags_defaults()
        {
            var policy = LayerAPolicy.Defaults(EnvironmentTag.Dev).ConfirmedAs(EnvironmentTag.Dev);
            policy.Set(Category.Unknown, RunMode.Bridge, GridValue.Allow);
            policy.Bridge.RunAsAllowed = true;
            policy.UnrestrictedCodeViaBridge = true;
            policy.RunRoot = @"D:\runs";

            var prod = policy.ConfirmedAs(EnvironmentTag.Prod);

            Assert.Equal("ADDDDD", Column(prod, RunMode.Bridge));
            Assert.False(prod.Bridge.RunAsAllowed);
            Assert.False(prod.UnrestrictedCodeViaBridge);
            Assert.Equal(@"D:\runs", prod.RunRoot);
            Assert.Equal(GridValue.Allow, policy.Get(Category.Unknown, RunMode.Bridge));
        }

        [Fact]
        public void Confirming_the_tag_a_policy_already_has_keeps_its_changes()
        {
            var policy = LayerAPolicy.Defaults(EnvironmentTag.UAT).ConfirmedAs(EnvironmentTag.UAT);
            policy.Set(Category.Solution, RunMode.Bridge, GridValue.Approval);

            var same = policy.ConfirmedAs(EnvironmentTag.UAT);

            Assert.Equal(GridValue.Approval, same.Get(Category.Solution, RunMode.Bridge));
            Assert.True(same.TagConfirmed);
        }

        // Spec 7.5: Custom API overrides, per API and per kind of run.
        static LayerAPolicy ConfirmedDev() => LayerAPolicy.Defaults(EnvironmentTag.Dev).ConfirmedAs(EnvironmentTag.Dev);

        [Fact]
        public void An_API_without_an_override_inherits_and_one_back_to_Inherit_in_both_columns_loses_its_entry()
        {
            var policy = ConfirmedDev();
            Assert.Equal(ApiOverride.Inherit, policy.GetOverride("contoso_RecalculateScore", RunMode.Manual));

            policy.SetOverride("contoso_RecalculateScore", RunMode.Bridge, ApiOverride.Deny);
            policy.SetOverride("contoso_RecalculateScore", RunMode.Manual, ApiOverride.Allow);
            policy.SetOverride("Contoso_RecalculateScore", RunMode.Bridge, ApiOverride.Inherit);
            Assert.Equal(ApiOverride.Allow, Assert.Single(policy.CustomApiOverrides).Manual);

            policy.SetOverride("contoso_RecalculateScore", RunMode.Manual, ApiOverride.Inherit);
            Assert.Empty(policy.CustomApiOverrides);
        }

        [Fact]
        public void An_override_that_cannot_hold_its_value_counts_as_Deny_and_one_listed_twice_takes_the_stricter_value()
        {
            var policy = ConfirmedDev();
            policy.CustomApiOverrides.Add(new CustomApiOverride { UniqueName = "contoso_RecalculateScore", Manual = (ApiOverride)7, Bridge = ApiOverride.Allow });
            policy.CustomApiOverrides.Add(new CustomApiOverride { UniqueName = "contoso_ArchiveOldCases", Manual = ApiOverride.Allow, Bridge = ApiOverride.Allow });
            policy.CustomApiOverrides.Add(new CustomApiOverride { UniqueName = "CONTOSO_ArchiveOldCases", Manual = ApiOverride.Inherit, Bridge = ApiOverride.Deny });
            policy.CustomApiOverrides.Add(new CustomApiOverride { UniqueName = " " });

            var enforced = policy.Enforced(out var fixes);

            Assert.Equal(ApiOverride.Deny, enforced.GetOverride("contoso_RecalculateScore", RunMode.Manual));
            Assert.Equal(ApiOverride.Allow, enforced.GetOverride("contoso_RecalculateScore", RunMode.Bridge));
            Assert.Equal(ApiOverride.Inherit, enforced.GetOverride("contoso_ArchiveOldCases", RunMode.Manual));
            Assert.Equal(ApiOverride.Deny, enforced.GetOverride("contoso_ArchiveOldCases", RunMode.Bridge));
            Assert.Equal(2, enforced.CustomApiOverrides.Count);
            Assert.Equal("Layer A: Custom API contoso_RecalculateScore › Manual holds 7, which it can't, so it counts as Deny. Fix it in the APIs tab.", Assert.Single(fixes));
        }

        [Fact]
        public void While_the_tag_is_a_guess_runs_follow_no_override()
        {
            var guessed = LayerAPolicy.Defaults(EnvironmentTag.Dev);
            guessed.SetOverride("contoso_RecalculateScore", RunMode.Manual, ApiOverride.Allow);

            Assert.Empty(guessed.Enforced(out _).CustomApiOverrides);
        }

        [Fact]
        public void Changing_a_confirmed_tag_drops_the_overrides()
        {
            var policy = ConfirmedDev();
            policy.SetOverride("contoso_RecalculateScore", RunMode.Bridge, ApiOverride.Allow);

            Assert.Empty(policy.ConfirmedAs(EnvironmentTag.Prod).CustomApiOverrides);
            Assert.Single(policy.ConfirmedAs(EnvironmentTag.Dev).CustomApiOverrides);
        }

        [Theory]
        [InlineData(EnvironmentTag.Prod, RunMode.Bridge, ApiOverride.Allow, true)]
        [InlineData(EnvironmentTag.Prod, RunMode.Bridge, ApiOverride.Deny, false)]
        [InlineData(EnvironmentTag.Prod, RunMode.Bridge, ApiOverride.Inherit, false)]
        [InlineData(EnvironmentTag.Prod, RunMode.Manual, ApiOverride.Allow, false)]
        [InlineData(EnvironmentTag.UAT, RunMode.Bridge, ApiOverride.Allow, false)]
        public void An_Allow_override_for_bridge_runs_on_Prod_warns_first(EnvironmentTag tag, RunMode mode, ApiOverride value, bool warns)
        {
            var policy = LayerAPolicy.Defaults(tag).ConfirmedAs(tag);

            Assert.Equal(warns, policy.RaisesProdBridge("contoso_RecalculateScore", mode, value));
        }

        [Fact]
        public void An_override_already_Allow_does_not_warn_again()
        {
            var policy = LayerAPolicy.Defaults(EnvironmentTag.Prod).ConfirmedAs(EnvironmentTag.Prod);
            policy.SetOverride("contoso_RecalculateScore", RunMode.Bridge, ApiOverride.Allow);

            Assert.False(policy.RaisesProdBridge("contoso_RecalculateScore", RunMode.Bridge, ApiOverride.Allow));
        }
    }
}
