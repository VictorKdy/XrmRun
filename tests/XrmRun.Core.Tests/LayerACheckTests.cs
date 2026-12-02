using System.Linq;
using XrmRun.Core;
using Xunit;

namespace XrmRun.Core.Tests
{
    // Spec 7.3 (the block message, Approval, bridge runs), 7.5 (switches). The manual cases run end to end in Host.Tests
    // (ScriptHostLayerATests); bridge runs come with the bridge, so their rules are checked here.
    public class LayerACheckTests
    {
        static LayerAPolicy Stage()
        {
            var policy = LayerAPolicy.Defaults(EnvironmentTag.UAT);
            policy.TagConfirmed = true;
            return policy;
        }

        [Fact]
        public void A_real_write_in_a_DryRun_only_category_of_a_bridge_run_gets_the_spec_message()
        {
            var check = new LayerACheck(Stage(), RunMode.Bridge, "Contoso Stage", "stage");

            var reason = check.CheckRequest(Category.DataWrite, "Update account 3f2a0000-0000-0000-0000-000000000001", dryRun: false);

            Assert.Equal(new[]
            {
                "BLOCKED by Layer A — connection \"Contoso Stage\" (stage)",
                "Request: Update account 3f2a0000-0000-0000-0000-000000000001  (category DataWrite)",
                "Rule: DataWrite = DryRun only for bridge runs; script set DryRun=false",
                "Unblock: Policy › Data write › Bridge, or set DryRun=true, or run it manually"
            }, reason.Details);
            Assert.Equal(BlockLayer.A, reason.Layer);
            Assert.Equal("DataWrite = DryRun only for bridge runs; script set DryRun=false", reason.Rule);
            Assert.Equal(Category.DataWrite, reason.Category);
            Assert.Equal("Update account 3f2a0000-0000-0000-0000-000000000001", reason.Request);
        }

        [Fact]
        public void A_request_blocked_in_the_category_a_message_override_gave_it_names_the_override()
        {
            var overrides = new MessageOverrides(new[] { new MessageOverride { Message = "Delete", Category = Category.Unknown } });
            var check = new LayerACheck(Stage(), RunMode.Manual, "Contoso Stage", "stage", overrides);

            var reason = check.CheckRequest(Category.Unknown, "Delete account 3f2a0000-0000-0000-0000-000000000001", dryRun: false, "Delete");

            Assert.Equal(new[]
            {
                "BLOCKED by Layer A — connection \"Contoso Stage\" (stage)",
                "Request: Delete account 3f2a0000-0000-0000-0000-000000000001  (category Unknown, from Settings › SDK messages)",
                "Rule: Unknown = Deny for manual runs",
                "Unblock: Policy › Unknown message › Manual, or Settings › SDK messages › Delete"
            }, reason.Details);
            // Without the override, the same block names no setting.
            Assert.Equal("Request: contoso_Other  (category Unknown)", check.CheckRequest(Category.Unknown, "contoso_Other", dryRun: false, "contoso_Other").Details[1]);
        }

        // Spec 7.3: a real request in an Approval category waits for the user's answer, once per category and run.
        static LayerAPolicy StageWith(Category category, GridValue value)
        {
            var policy = Stage();
            policy.Set(category, RunMode.Bridge, value);
            return policy;
        }

        [Theory]
        [InlineData(Category.Read, false, true)]
        [InlineData(Category.Read, true, true)]
        [InlineData(Category.DataWrite, false, true)]
        [InlineData(Category.DataWrite, true, false)]
        [InlineData(Category.MetadataWrite, false, true)]
        [InlineData(Category.MetadataWrite, true, false)]
        [InlineData(Category.Solution, false, true)]
        [InlineData(Category.Solution, true, false)]
        [InlineData(Category.CustomAPI, false, true)]
        [InlineData(Category.CustomAPI, true, false)]
        [InlineData(Category.Unknown, false, true)]
        [InlineData(Category.Unknown, true, false)]
        public void A_request_in_an_Approval_category_needs_approval_unless_DryRun_only_simulates_it(Category category, bool dryRun, bool needs)
        {
            var check = new LayerACheck(StageWith(category, GridValue.Approval), RunMode.Bridge, "Contoso Stage", "stage");

            Assert.Equal(needs, check.NeedsApproval(category, dryRun, "Request"));
            // A simulated write goes without asking; a real request waiting for its answer is never let through meanwhile.
            Assert.Equal(needs, check.CheckRequest(category, "Request", dryRun, "Request") != null);
        }

        [Theory]
        [InlineData(GridValue.Allow)]
        [InlineData(GridValue.DryRunOnly)]
        [InlineData(GridValue.Deny)]
        public void Only_the_Approval_value_needs_approval(GridValue value)
        {
            var check = new LayerACheck(StageWith(Category.DataWrite, value), RunMode.Bridge, "Contoso Stage", "stage");

            Assert.False(check.NeedsApproval(Category.DataWrite, dryRun: false, "Update"));
        }

        [Fact]
        public void A_manual_run_never_needs_approval()
        {
            // An Approval stored in the Manual column counts as Deny (spec 7.3), so the run is blocked, never asked.
            var policy = Stage();
            policy.Grid.Single(r => r.Category == Category.DataWrite).Manual = GridValue.Approval;
            var check = new LayerACheck(policy, RunMode.Manual, "Contoso Stage", "stage");

            Assert.False(check.NeedsApproval(Category.DataWrite, dryRun: false, "Update"));
            Assert.Equal("DataWrite = Deny for manual runs", check.CheckRequest(Category.DataWrite, "Update account", dryRun: false, "Update").Rule);
        }

        [Fact]
        public void An_approval_covers_its_category_for_the_rest_of_the_run()
        {
            var policy = StageWith(Category.DataWrite, GridValue.Approval);
            var check = new LayerACheck(policy, RunMode.Bridge, "Contoso Stage", "stage");

            check.Answer(Category.DataWrite, approved: true);

            Assert.False(check.NeedsApproval(Category.DataWrite, dryRun: false, "Update"));
            Assert.Null(check.CheckRequest(Category.DataWrite, "Update account", dryRun: false, "Update"));
            // The other Approval category of the grid (Custom API, on UAT) still asks.
            Assert.True(check.NeedsApproval(Category.CustomAPI, dryRun: false, "contoso_RecalculateScore"));
            // Another run starts without it.
            Assert.True(new LayerACheck(policy, RunMode.Bridge, "Contoso Stage", "stage").NeedsApproval(Category.DataWrite, dryRun: false, "Update"));
        }

        [Fact]
        public void A_refused_category_blocks_its_real_requests_for_the_rest_of_the_run_with_the_spec_message()
        {
            var check = new LayerACheck(Stage(), RunMode.Bridge, "Contoso Stage", "stage");

            check.Answer(Category.CustomAPI, approved: false);
            var reason = check.CheckRequest(Category.CustomAPI, "contoso_RecalculateScore", dryRun: false, "contoso_RecalculateScore");

            Assert.False(check.NeedsApproval(Category.CustomAPI, dryRun: false, "contoso_RecalculateScore"));
            Assert.Equal(BlockLayer.Approval, reason.Layer);
            Assert.Equal(Category.CustomAPI, reason.Category);
            Assert.Equal("contoso_RecalculateScore", reason.Request);
            Assert.Equal("CustomAPI = Approval for bridge runs, not approved in XrmRun", reason.Rule);
            Assert.Equal(new[]
            {
                "BLOCKED by approval — connection \"Contoso Stage\" (stage)",
                "Request: contoso_RecalculateScore  (category CustomAPI)",
                "Rule: CustomAPI = Approval for bridge runs, not approved in XrmRun",
                "Unblock: approve it when XrmRun asks, Policy › Custom API › Bridge, or run it manually"
            }, reason.Details);
            // DryRun never sends a Custom API, so a refused category still lets simulated ones through.
            Assert.Null(check.CheckRequest(Category.CustomAPI, "contoso_RecalculateScore", dryRun: true, "contoso_RecalculateScore"));
        }

        // Spec 7.3, 7.5: a Custom API override wins over an Approval cell: Allow sends without asking, Deny blocks, Inherit asks.
        [Theory]
        [InlineData(ApiOverride.Inherit, true, false)]
        [InlineData(ApiOverride.Allow, false, false)]
        [InlineData(ApiOverride.Deny, false, true)]
        public void A_Bridge_Custom_API_override_wins_over_an_Approval_cell(ApiOverride value, bool needs, bool blocked)
        {
            var policy = Stage(); // CustomAPI: Approval for bridge runs
            policy.SetOverride("contoso_RecalculateScore", RunMode.Bridge, value);
            var check = new LayerACheck(policy, RunMode.Bridge, "Contoso Stage", "stage");

            Assert.Equal(needs, check.NeedsApproval(Category.CustomAPI, dryRun: false, "contoso_RecalculateScore"));
            var reason = check.CheckRequest(Category.CustomAPI, "contoso_RecalculateScore", dryRun: false, "contoso_RecalculateScore");
            Assert.Equal(blocked, reason?.Layer == BlockLayer.A);
            // Another Custom API without an override follows the Approval cell.
            Assert.True(check.NeedsApproval(Category.CustomAPI, dryRun: false, "contoso_GetScoreHistory"));
        }

        [Theory]
        [InlineData(Category.Read, false, true)]
        [InlineData(Category.Read, true, true)]
        [InlineData(Category.DataWrite, true, true)]
        [InlineData(Category.DataWrite, false, false)]
        [InlineData(Category.MetadataWrite, true, false)]
        [InlineData(Category.Solution, true, false)]
        [InlineData(Category.Unknown, true, false)]
        public void A_bridge_run_on_a_UAT_connection_follows_its_Bridge_column(Category category, bool dryRun, bool allowed)
        {
            var check = new LayerACheck(Stage(), RunMode.Bridge, "Contoso Stage", "stage");

            Assert.Equal(allowed, check.CheckRequest(category, "Request", dryRun) == null);
        }

        // Spec 7.5: a Custom API override is set per kind of run; the bridge cases come with the bridge, so they are checked here.
        [Fact]
        public void A_bridge_run_follows_the_Bridge_override_of_a_Custom_API()
        {
            var policy = Stage(); // CustomAPI: Allow for manual runs, Approval for bridge runs
            policy.SetOverride("contoso_RecalculateScore", RunMode.Bridge, ApiOverride.Allow);
            policy.SetOverride("contoso_ArchiveOldCases", RunMode.Bridge, ApiOverride.Deny);
            var bridge = new LayerACheck(policy, RunMode.Bridge, "Contoso Stage", "stage");
            var manual = new LayerACheck(policy, RunMode.Manual, "Contoso Stage", "stage");

            Assert.Null(bridge.CheckRequest(Category.CustomAPI, "contoso_RecalculateScore", dryRun: false, message: "contoso_RecalculateScore"));
            Assert.Equal("Unblock: APIs › contoso_ArchiveOldCases › Bridge",
                bridge.CheckRequest(Category.CustomAPI, "contoso_ArchiveOldCases", dryRun: true, message: "contoso_ArchiveOldCases").Details[3]);
            Assert.Null(manual.CheckRequest(Category.CustomAPI, "contoso_ArchiveOldCases", dryRun: false, message: "contoso_ArchiveOldCases"));
            Assert.True(bridge.NeedsApproval(Category.CustomAPI, dryRun: false, message: "contoso_GetScoreHistory"));
        }

        [Fact]
        public void An_override_applies_only_to_a_request_classified_CustomAPI()
        {
            var policy = Stage();
            policy.Set(Category.Unknown, RunMode.Manual, GridValue.Deny);
            policy.SetOverride("contoso_RecalculateScore", RunMode.Manual, ApiOverride.Allow);

            Assert.NotNull(new LayerACheck(policy, RunMode.Manual, "Contoso Stage", "stage").CheckRequest(Category.Unknown, "contoso_RecalculateScore", dryRun: false, message: "contoso_RecalculateScore"));
        }

        [Fact]
        public void A_connection_without_a_name_is_named_by_its_alias()
        {
            var check = new LayerACheck(Stage(), RunMode.Manual, null, " stage ");

            Assert.Equal("BLOCKED by Layer A — connection \"stage\" (stage)", check.CheckRequest(Category.Unknown, "contoso_X", dryRun: false).Details[0]);
        }

        [Fact]
        public void Bypass_flags_are_checked_against_the_switch_of_the_run_kind()
        {
            var policy = Stage(); // bypass allowed for manual runs, not for bridge runs (spec 7.5)

            Assert.Null(new LayerACheck(policy, RunMode.Manual, "Contoso Stage", "stage").CheckSwitches(true, true, ""));
            var reason = new LayerACheck(policy, RunMode.Bridge, "Contoso Stage", "stage").CheckSwitches(false, true, "");
            Assert.Equal("Bypass flags are not allowed for bridge runs; script set BypassFlows=true", reason.Rule);
            Assert.Null(reason.Category);
            Assert.Null(reason.Request);
        }

        [Fact]
        public void RunAs_is_checked_against_the_switch_of_the_run_kind()
        {
            var policy = Stage(); // RunAs allowed for manual runs, off for bridge runs (spec 7.5)

            Assert.Null(new LayerACheck(policy, RunMode.Manual, "Contoso Stage", "stage").CheckSwitches(false, false, "alex@contoso.example"));
            Assert.Null(new LayerACheck(policy, RunMode.Bridge, "Contoso Stage", "stage").CheckSwitches(false, false, ""));
            Assert.Equal("Unblock: Policy › RunAs › Bridge, or leave RunAs empty",
                new LayerACheck(policy, RunMode.Bridge, "Contoso Stage", "stage").CheckSwitches(false, false, "alex@contoso.example").Details.Last());
        }

        [Fact]
        public void A_bridge_run_checks_RunAs_and_As_against_the_Bridge_allowed_users()
        {
            var policy = Stage();
            policy.Bridge.RunAsAllowed = true;
            policy.Bridge.AllowedUsers.Add("alex@contoso.example");
            var bridge = new LayerACheck(policy, RunMode.Bridge, "Contoso Stage", "stage");

            Assert.Null(bridge.CheckSwitches(false, false, "ALEX@contoso.example"));
            Assert.Null(new LayerACheck(policy, RunMode.Manual, "Contoso Stage", "stage").CheckImpersonation("sam@contoso.example", "As"));
            var reason = bridge.CheckImpersonation("sam@contoso.example", "TryAs");
            Assert.Equal(new[]
            {
                "BLOCKED by Layer A — connection \"Contoso Stage\" (stage)",
                "Rule: \"sam@contoso.example\" is not in the RunAs allowed users for bridge runs; script called TryAs(\"sam@contoso.example\")",
                "Unblock: Policy › RunAs › Allowed users › Bridge, or remove the TryAs call"
            }, reason.Details);
            Assert.Null(reason.Request);
        }

        [Theory]
        [InlineData("alex@contoso.example", "ALEX@Contoso.Example ", true)]
        [InlineData("7c1e9a40-2b5d-4f0e-9d33-0a8b6e21f4c7", "{7C1E9A40-2B5D-4F0E-9D33-0A8B6E21F4C7}", true)]
        [InlineData("7c1e9a40-2b5d-4f0e-9d33-0a8b6e21f4c7", "alex@contoso.example", false)]
        [InlineData("alex@contoso.example", "sam@contoso.example", false)]
        [InlineData("", "", false)]
        public void Users_are_matched_by_their_text(string a, string b, bool same)
        {
            Assert.Equal(same, LayerACheck.SameUser(a, b));
            Assert.Equal(same, LayerACheck.SameUser(b, a));
        }

        [Fact]
        public void The_run_follows_the_enforced_policy_and_reports_its_fixes()
        {
            var policy = Stage();
            policy.Grid.Single(r => r.Category == Category.DataWrite).Manual = GridValue.Approval;

            var check = new LayerACheck(policy, RunMode.Manual, "Contoso Stage", "stage");

            Assert.Equal(GridValue.Deny, check.Policy.Get(Category.DataWrite, RunMode.Manual));
            Assert.Single(check.Fixes);
        }
    }
}
