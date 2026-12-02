using XrmRun.Core;
using Xunit;

namespace XrmRun.Core.Tests
{
    // Spec 7.4: the tag is guessed from the URL and the XrmToolBox environment highlighting, then confirmed by the user.
    public class EnvironmentTagGuessTests
    {
        [Theory]
        [InlineData("https://contoso-dev.crm4.dynamics.com.example/", EnvironmentTag.Dev)]
        [InlineData("https://contosodev2.crm4.dynamics.com.example/", EnvironmentTag.Other)]
        [InlineData("https://dev2-contoso.crm4.dynamics.com.example/", EnvironmentTag.Dev)]
        [InlineData("https://contoso-development.crm.dynamics.com.example", EnvironmentTag.Dev)]
        [InlineData("https://contoso-uat.crm4.dynamics.com.example/", EnvironmentTag.UAT)]
        [InlineData("https://contoso-test.crm4.dynamics.com.example/", EnvironmentTag.UAT)]
        [InlineData("https://contoso-staging.crm4.dynamics.com.example/", EnvironmentTag.UAT)]
        [InlineData("https://contoso-preprod.crm4.dynamics.com.example/", EnvironmentTag.UAT)]
        [InlineData("https://contoso-sandbox.crm4.dynamics.com.example/", EnvironmentTag.Sandbox)]
        [InlineData("https://contoso-sbx.crm4.dynamics.com.example/", EnvironmentTag.Sandbox)]
        [InlineData("https://contoso-prod.crm4.dynamics.com.example/", EnvironmentTag.Prod)]
        [InlineData("https://contoso-prd.crm4.dynamics.com.example/", EnvironmentTag.Prod)]
        [InlineData("https://CONTOSO-PRODUCTION.crm4.dynamics.com.example/", EnvironmentTag.Prod)]
        public void Guesses_the_tag_from_a_word_in_the_host_name(string url, EnvironmentTag expected)
        {
            Assert.Equal(expected, EnvironmentTagGuess.Guess(url, null));
        }

        [Theory]
        [InlineData("https://contoso.crm4.dynamics.com.example/")]
        [InlineData("https://org1a2b3c.crm.dynamics.com.example/")]
        [InlineData("")]
        [InlineData(null)]
        [InlineData("not a url")]
        public void A_connection_with_no_hint_is_Other_never_Prod_or_Dev(string url)
        {
            Assert.Equal(EnvironmentTag.Other, EnvironmentTagGuess.Guess(url, null));
        }

        [Fact]
        public void Only_the_host_name_counts_not_the_path()
        {
            Assert.Equal(EnvironmentTag.Other, EnvironmentTagGuess.Guess("https://contoso.crm4.dynamics.com.example/main.aspx?appname=dev", null));
        }

        [Theory]
        [InlineData("DEV", EnvironmentTag.Dev)]
        [InlineData("UAT", EnvironmentTag.UAT)]
        [InlineData("Sandbox", EnvironmentTag.Sandbox)]
        [InlineData("PRODUCTION - be careful", EnvironmentTag.Prod)]
        [InlineData("Live", EnvironmentTag.Prod)]
        [InlineData("Contoso", EnvironmentTag.Other)]
        public void Guesses_the_tag_from_the_highlighting_text(string text, EnvironmentTag expected)
        {
            Assert.Equal(expected, EnvironmentTagGuess.Guess("https://contoso.crm4.dynamics.com.example/", text));
        }

        [Theory]
        [InlineData("https://contoso-dev.crm4.dynamics.com.example/", "PROD", EnvironmentTag.Prod)]
        [InlineData("https://contoso-prod.crm4.dynamics.com.example/", "DEV", EnvironmentTag.Prod)]
        [InlineData("https://contoso-dev.crm4.dynamics.com.example/", "UAT", EnvironmentTag.UAT)]
        [InlineData("https://contoso-dev-sandbox.crm4.dynamics.com.example/", null, EnvironmentTag.Sandbox)]
        public void When_hints_disagree_the_strictest_tag_wins(string url, string text, EnvironmentTag expected)
        {
            Assert.Equal(expected, EnvironmentTagGuess.Guess(url, text));
        }
    }
}
