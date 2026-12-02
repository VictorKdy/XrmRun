using System.IO;
using System.Xml.Serialization;
using XrmRun.Core;
using Xunit;

namespace XrmRun.Core.Tests
{
    // Spec 11: XrmToolBox's SettingsManager stores Layer A per connection id as XML through XmlSerializer.
    public class LayerASettingsTests
    {
        static readonly XmlSerializer Serializer = new XmlSerializer(typeof(LayerASettings));

        static string Save(LayerASettings settings)
        {
            using (var writer = new StringWriter())
            {
                Serializer.Serialize(writer, settings);
                return writer.ToString();
            }
        }

        static LayerASettings Load(string xml)
        {
            using (var reader = new StringReader(xml)) return (LayerASettings)Serializer.Deserialize(reader);
        }

        [Fact]
        public void A_changed_policy_comes_back_the_same_from_XML()
        {
            var policy = LayerAPolicy.Defaults(EnvironmentTag.Prod);
            policy.TagConfirmed = true;
            policy.Set(Category.DataWrite, RunMode.Bridge, GridValue.Approval);
            policy.Set(Category.Unknown, RunMode.Manual, GridValue.DryRunOnly);
            policy.Bridge.RunAsAllowed = true;
            policy.Bridge.AllowedUsers.Add("alex@contoso.example");
            policy.Manual.BypassAllowed = false;
            policy.UnrestrictedCodeViaBridge = true;
            policy.RunRoot = @"D:\runs";
            policy.BridgeOn = true;

            var back = Load(Save(new LayerASettings { Alias = "prod", Policy = policy }));

            Assert.Equal("prod", back.Alias);
            Assert.Equal(EnvironmentTag.Prod, back.Policy.Tag);
            Assert.True(back.Policy.TagConfirmed);
            Assert.Equal(6, back.Policy.Grid.Count);
            Assert.Equal(GridValue.Approval, back.Policy.Get(Category.DataWrite, RunMode.Bridge));
            Assert.Equal(GridValue.Allow, back.Policy.Get(Category.DataWrite, RunMode.Manual));
            Assert.Equal(GridValue.DryRunOnly, back.Policy.Get(Category.Unknown, RunMode.Manual));
            Assert.Equal(GridValue.Deny, back.Policy.Get(Category.Unknown, RunMode.Bridge));
            Assert.True(back.Policy.Bridge.RunAsAllowed);
            Assert.Equal(new[] { "alex@contoso.example" }, back.Policy.Bridge.AllowedUsers);
            Assert.Empty(back.Policy.Manual.AllowedUsers);
            Assert.False(back.Policy.Manual.BypassAllowed);
            Assert.True(back.Policy.Manual.RunAsAllowed);
            Assert.True(back.Policy.UnrestrictedCodeViaBridge);
            Assert.Equal(@"D:\runs", back.Policy.RunRoot);
            Assert.True(back.Policy.BridgeOn);
        }

        [Fact]
        public void Custom_API_overrides_come_back_the_same_from_XML()
        {
            var policy = LayerAPolicy.Defaults(EnvironmentTag.Dev).ConfirmedAs(EnvironmentTag.Dev);
            policy.SetOverride("contoso_RecalculateScore", RunMode.Manual, ApiOverride.Deny);
            policy.SetOverride("contoso_RecalculateScore", RunMode.Bridge, ApiOverride.Allow);
            policy.SetOverride("contoso_ArchiveOldCases", RunMode.Bridge, ApiOverride.Deny);

            var back = Load(Save(new LayerASettings { Policy = policy })).Policy;

            Assert.Equal(2, back.CustomApiOverrides.Count);
            Assert.Equal(ApiOverride.Deny, back.GetOverride("contoso_RecalculateScore", RunMode.Manual));
            Assert.Equal(ApiOverride.Allow, back.GetOverride("contoso_RecalculateScore", RunMode.Bridge));
            Assert.Equal(ApiOverride.Inherit, back.GetOverride("contoso_ArchiveOldCases", RunMode.Manual));
            Assert.Equal(ApiOverride.Deny, back.GetOverride("contoso_ArchiveOldCases", RunMode.Bridge));
        }

        [Fact]
        public void A_policy_saved_before_Custom_API_overrides_existed_loads_with_none()
        {
            const string saved = "<?xml version=\"1.0\" encoding=\"utf-16\"?>\r\n"
                + "<LayerASettings xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" xmlns:xsd=\"http://www.w3.org/2001/XMLSchema\">\r\n"
                + "  <Alias>dev</Alias>\r\n"
                + "  <Policy><Tag>Dev</Tag><TagConfirmed>true</TagConfirmed></Policy>\r\n"
                + "</LayerASettings>";

            var policy = Load(saved).Policy;

            Assert.Empty(policy.CustomApiOverrides);
            Assert.Equal(ApiOverride.Inherit, policy.GetOverride("contoso_RecalculateScore", RunMode.Manual));
        }

        [Fact]
        public void Settings_saved_before_policies_existed_still_load_with_their_alias_and_no_policy()
        {
            const string saved = "<?xml version=\"1.0\" encoding=\"utf-16\"?>\r\n"
                + "<LayerASettings xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" xmlns:xsd=\"http://www.w3.org/2001/XMLSchema\">\r\n"
                + "  <Alias>contoso-dev</Alias>\r\n"
                + "</LayerASettings>";

            var settings = Load(saved);

            Assert.Equal("contoso-dev", settings.Alias);
            Assert.Null(settings.Policy);
        }

        [Fact]
        public void Without_a_saved_policy_the_defaults_of_the_guessed_tag_apply_unconfirmed()
        {
            var settings = new LayerASettings { Alias = "prod" };

            var policy = settings.PolicyOrGuess("https://contoso-prod.crm4.dynamics.com.example/", null);

            Assert.Equal(EnvironmentTag.Prod, policy.Tag);
            Assert.False(policy.TagConfirmed);
            Assert.Equal(GridValue.Deny, policy.Get(Category.DataWrite, RunMode.Bridge));
            Assert.Null(settings.Policy);
        }

        [Fact]
        public void A_saved_policy_wins_over_the_guess()
        {
            var saved = LayerAPolicy.Defaults(EnvironmentTag.UAT);
            saved.TagConfirmed = true;
            var settings = new LayerASettings { Policy = saved };

            Assert.Same(saved, settings.PolicyOrGuess("https://contoso-dev.crm4.dynamics.com.example/", "DEV"));
        }

        [Fact]
        public void New_settings_have_no_alias_and_no_policy()
        {
            var settings = Load(Save(new LayerASettings()));

            Assert.Equal("", settings.Alias);
            Assert.Null(settings.Policy);
        }
    }
}
