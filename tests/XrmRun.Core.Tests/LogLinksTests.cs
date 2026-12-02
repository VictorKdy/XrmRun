using System.Linq;
using XrmRun.Core;
using Xunit;

namespace XrmRun.Core.Tests
{
    // Spec 10.8: the parts of a log line the log pane makes clickable.
    public class LogLinksTests
    {
        static string[] Found(string line, LogLinkKind kind) =>
            LogLinks.Find(line).Where(l => l.Kind == kind).Select(l => line.Substring(l.Start, l.Length)).ToArray();

        const string Form = "https://contoso-dev.crm.example/main.aspx?etn=account&id=6f1c2b9e-3a4d-4e5f-8a7b-0c1d2e3f4a01&pagetype=entityrecord";

        [Fact]
        public void Finds_a_record_link_between_angle_brackets()
        {
            var line = "created account 6f1c2b9e-3a4d-4e5f-8a7b-0c1d2e3f4a01 <" + Form + ">";

            Assert.Equal(new[] { Form }, Found(line, LogLinkKind.Url));
            Assert.Empty(Found(line, LogLinkKind.RepoPath));
        }

        [Theory]
        [InlineData("see https://contoso.example/docs.", "https://contoso.example/docs")]
        [InlineData("(http://contoso.example/a?b=1), then", "http://contoso.example/a?b=1")]
        [InlineData("\"https://contoso.example/x\"", "https://contoso.example/x")]
        public void Finds_a_url_without_the_punctuation_around_it(string line, string url)
        {
            Assert.Equal(new[] { url }, Found(line, LogLinkKind.Url));
        }

        [Theory]
        [InlineData("Csv · out/accounts.csv (2 rows)", "out/accounts.csv")]
        [InlineData("wrote out/accounts.csv.", "out/accounts.csv")]
        [InlineData(@"opened scripts\migrations\Migrate.cs", @"scripts\migrations\Migrate.cs")]
        [InlineData("→ out/contrats/été.pdf", "out/contrats/été.pdf")]
        [InlineData("see \"out/data.json\"", "out/data.json")]
        [InlineData(".xrmrun/runs/S/latest.json", ".xrmrun/runs/S/latest.json")]
        [InlineData("SaveFile · report.pdf (12 bytes)", "report.pdf")]
        public void Finds_a_repo_relative_path_with_a_file_extension(string line, string path)
        {
            Assert.Equal(new[] { path }, Found(line, LogLinkKind.RepoPath));
        }

        [Theory]
        [InlineData("and/or 1/2 then 1.2/3.4")]
        [InlineData(@"C:\repo\out\a.csv")]
        [InlineData("../secret.txt")]
        [InlineData("out/../../secret.txt")]
        [InlineData("Sum 1..10 = 55")]
        [InlineData("out/contrats/été 2026")] // a space ends a path, and a folder alone has no extension
        public void Finds_no_repo_path_in_text_that_only_looks_like_one(string line)
        {
            Assert.Empty(Found(line, LogLinkKind.RepoPath));
        }

        [Fact]
        public void A_path_inside_a_url_is_not_found_again()
        {
            var line = "https://contoso.example/files/out/a.csv and out/b.csv";

            Assert.Equal(new[] { "https://contoso.example/files/out/a.csv" }, Found(line, LogLinkKind.Url));
            Assert.Equal(new[] { "out/b.csv" }, Found(line, LogLinkKind.RepoPath));
        }

        [Fact]
        public void Links_come_in_line_order()
        {
            var links = LogLinks.Find("out/a.csv then <" + Form + "> then out/b.json");

            Assert.Equal(new[] { LogLinkKind.RepoPath, LogLinkKind.Url, LogLinkKind.RepoPath }, links.Select(l => l.Kind));
        }
    }
}
