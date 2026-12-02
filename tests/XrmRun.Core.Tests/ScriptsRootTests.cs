using XrmRun.Core;
using Xunit;

namespace XrmRun.Core.Tests
{
    // Spec 10.3, 11: the scripts root setting, a folder inside the repo saved relative to the repo root (empty: the repo root).
    public class ScriptsRootTests
    {
        const string Repo = @"C:\repos\contoso";

        [Theory]
        [InlineData(null, @"C:\repos\contoso")]
        [InlineData("", @"C:\repos\contoso")]
        [InlineData("scripts", @"C:\repos\contoso\scripts")]
        [InlineData(@"scripts\migrations\", @"C:\repos\contoso\scripts\migrations")]
        public void Resolves_against_the_repo_root(string setting, string expected)
        {
            Assert.Equal(expected, ScriptsRoot.Resolve(Repo, setting));
        }

        [Fact]
        public void Without_a_repo_root_there_is_no_scripts_root()
        {
            Assert.Null(ScriptsRoot.Resolve(null, "scripts"));
            Assert.Null(ScriptsRoot.Resolve("", null));
        }

        [Theory]
        [InlineData(@"C:\repos\contoso", "")]
        [InlineData(@"C:\repos\contoso\", "")]
        [InlineData(@"C:\repos\contoso\scripts", "scripts")]
        [InlineData(@"c:\REPOS\contoso\scripts\migrations\", @"scripts\migrations")]
        public void A_folder_picked_inside_the_repo_is_saved_relative_to_it(string picked, string expected)
        {
            Assert.Equal(expected, ScriptsRoot.ToSetting(Repo, picked, out var error));
            Assert.Null(error);
        }

        [Theory]
        [InlineData(@"C:\repos\other")]
        [InlineData(@"C:\repos\contoso-old\scripts")]
        [InlineData(@"C:\repos")]
        public void A_folder_outside_the_repo_is_refused(string picked)
        {
            Assert.Null(ScriptsRoot.ToSetting(Repo, picked, out var error));
            Assert.Equal("Pick a folder inside the repo folder (" + Repo + ").", error);
        }

        [Fact]
        public void A_scripts_root_inside_a_hidden_folder_is_refused()
        {
            Assert.Null(ScriptsRoot.ToSetting(Repo, @"C:\repos\contoso\.xrmrun\runs", out var error));
            Assert.Equal("The Explorer hides .git, .xrmrun, bin and obj. Pick another folder.", error);
        }

        [Fact]
        public void Without_a_repo_root_no_scripts_root_can_be_picked()
        {
            Assert.Null(ScriptsRoot.ToSetting(null, @"C:\repos\contoso\scripts", out var error));
            Assert.Equal("Pick the repo folder first.", error);
        }
    }
}
