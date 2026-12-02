using XrmRun.Core;
using Xunit;

namespace XrmRun.Core.Tests
{
    public class BridgeAliasTests
    {
        [Fact]
        public void The_pipe_is_named_after_the_alias()
        {
            Assert.Equal("xrmrun-dev", BridgeAlias.PipeName("dev"));
            Assert.Equal(@"\\.\pipe\xrmrun-dev", BridgeAlias.PipePath("dev"));
        }

        [Theory]
        [InlineData("dev")]
        [InlineData("Contoso-UAT_2")]
        [InlineData("prod.eu")]
        public void An_alias_of_letters_digits_dashes_underscores_and_dots_can_name_a_bridge(string alias)
        {
            Assert.Null(BridgeAlias.Check(alias));
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("  ")]
        public void A_connection_without_alias_has_no_bridge(string alias)
        {
            Assert.Equal("Set this connection's alias in the Policy tab first.", BridgeAlias.Check(alias));
        }

        [Theory]
        [InlineData("my env")]
        [InlineData(@"dev\prod")]
        [InlineData("dev/prod")]
        [InlineData("dév")]
        [InlineData(".dev")]
        [InlineData("..")]
        public void An_alias_a_pipe_or_file_name_cannot_hold_is_refused(string alias)
        {
            Assert.Equal("The alias \"" + alias + "\" can't name a bridge: use letters, digits, - _ and . only, starting with a letter or a digit.", BridgeAlias.Check(alias));
        }

        [Theory]
        [InlineData("con")]
        [InlineData("NUL")]
        [InlineData("com1")]
        [InlineData("lpt9")]
        public void A_windows_device_name_is_refused(string alias)
        {
            Assert.Equal("The alias \"" + alias + "\" can't name a bridge: Windows keeps that name for a device.", BridgeAlias.Check(alias));
        }

        [Fact]
        public void An_alias_longer_than_64_characters_is_refused()
        {
            Assert.Equal("The alias can't name a bridge: keep it to 64 characters.", BridgeAlias.Check(new string('a', 65)));
        }

        [Fact]
        public void Aliases_that_differ_only_by_case_share_one_lock_name()
        {
            Assert.Equal(BridgeAlias.LockName("Dev"), BridgeAlias.LockName("dev"));
            Assert.Equal(@"Local\XrmRun.bridge.dev", BridgeAlias.LockName("DEV"));
        }
    }
}
