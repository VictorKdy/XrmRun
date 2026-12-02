using System.Linq;
using XrmRun.Host.Consts;
using Xunit;

namespace XrmRun.Host.Tests
{
    // Spec 4.1, 4.2, 10.4, 10.5: a side pane edit rewrites one const's literal and nothing else in the source.
    public class ScriptHostRewriteTests
    {
        const string Outbox =
            "using XrmRun;\n" +
            "\n" +
            "public class Outbox : IScript\n" +
            "{\n" +
            "    const string TargetEnv = \"dev\";       // @host type=env\n" +
            "    const bool DryRun = true;             // @host desc=\"Real writes: the flow must fire\"\n" +
            "    const string Cleanup = \"Always\";      // @host\n" +
            "    const int TimeoutSec = 120;           // @param min=10 max=600 desc=\"PollUntil timeout\"\n" +
            "    const string Target = \"SharePoint\";   // @param options=SharePoint|Outlook\n" +
            "    const string Folder = \"Contoso\";      // @param\n" +
            "    public void Run(Ctx ctx) { ctx.Log(\"TimeoutSec = 120\"); }\n" +
            "}";

        [Fact]
        public void Rewrites_an_int_const_literal_and_nothing_else()
        {
            var rewrite = ScriptHost.RewriteConst(Outbox, "TimeoutSec", 300);

            Assert.Null(rewrite.Error);
            Assert.Equal(Outbox.Replace("TimeoutSec = 120;", "TimeoutSec = 300;"), rewrite.Source);
        }

        [Theory]
        [InlineData("DryRun", false, "DryRun = true;", "DryRun = false;")]
        [InlineData("TimeoutSec", -5, "TimeoutSec = 120;", "TimeoutSec = -5;")]
        [InlineData("Folder", "Fabrikam Ltd", "Folder = \"Contoso\";", "Folder = \"Fabrikam Ltd\";")]
        [InlineData("Folder", "", "Folder = \"Contoso\";", "Folder = \"\";")]
        [InlineData("Target", "Outlook", "Target = \"SharePoint\";", "Target = \"Outlook\";")]
        [InlineData("TargetEnv", "stage", "TargetEnv = \"dev\";", "TargetEnv = \"stage\";")]
        [InlineData("Cleanup", "OnSuccess", "Cleanup = \"Always\";", "Cleanup = \"OnSuccess\";")]
        public void Rewrites_each_type_of_const(string name, object value, string before, string after)
        {
            var source = Outbox.Replace("min=10 ", "");

            Assert.Equal(source.Replace(before, after), ScriptHost.RewriteConst(source, name, value).Source);
        }

        [Fact]
        public void Rewrites_a_negative_literal_whole()
        {
            var source = Outbox.Replace("TimeoutSec = 120;", "TimeoutSec = -20;").Replace("min=10 ", "");

            Assert.Equal(Outbox.Replace("min=10 ", ""), ScriptHost.RewriteConst(source, "TimeoutSec", 120).Source);
        }

        [Theory]
        [InlineData("\n", false)]
        [InlineData("\r\n", false)]
        [InlineData("\n", true)]
        [InlineData("\r\n", true)]
        public void Keeps_the_BOM_the_line_endings_and_the_trailing_comment(string newLine, bool bom)
        {
            var source = (bom ? "﻿" : "") + Outbox.Replace("\n", newLine);

            var rewritten = ScriptHost.RewriteConst(source, "Target", "Outlook").Source;

            Assert.Equal(source.Replace("\"SharePoint\";", "\"Outlook\";"), rewritten);
            Assert.Contains("const string Target = \"Outlook\";   // @param options=SharePoint|Outlook" + newLine, rewritten);
        }

        [Theory]
        [InlineData("TimeoutSec", 601, "TimeoutSec: 601 is above max=600.")]
        [InlineData("TimeoutSec", 9, "TimeoutSec: 9 is below min=10.")]
        [InlineData("Target", "Teams", "Target: \"Teams\" isn't one of the options SharePoint|Outlook.")]
        [InlineData("Cleanup", "Sometimes", "Cleanup must be Always, OnSuccess or Never.")]
        [InlineData("Folder", "Say \"hi\"", "Folder: the value can't hold a quote (\"), a backslash (\\) or a line break.")]
        [InlineData("Folder", "C:\\temp", "Folder: the value can't hold a quote (\"), a backslash (\\) or a line break.")]
        [InlineData("Folder", "two\nlines", "Folder: the value can't hold a quote (\"), a backslash (\\) or a line break.")]
        [InlineData("DryRun", "yes", "DryRun takes true or false.")]
        [InlineData("TimeoutSec", "300", "TimeoutSec takes a whole number.")]
        [InlineData("Folder", 3, "Folder takes text.")]
        [InlineData("Missing", 3, "Missing isn't a // @host or // @param const of this script.")]
        public void Refuses_a_value_the_const_rules_refuse(string name, object value, string error)
        {
            var rewrite = ScriptHost.RewriteConst(Outbox, name, value);

            Assert.Equal(error, rewrite.Error);
            Assert.Null(rewrite.Source);
        }

        [Fact]
        public void Refuses_to_rewrite_a_const_line_that_breaks_the_grammar()
        {
            var source = Outbox.Replace("TimeoutSec = 120;", "TimeoutSec = 900;");

            Assert.Equal("Fix line 8 first: TimeoutSec: 900 is above max=600.",ScriptHost.RewriteConst(source, "TimeoutSec", 300).Error);
        }

        [Fact]
        public void Lists_the_consts_for_the_side_pane_host_first()
        {
            var source = Outbox.Replace("    const string Target ", "    const bool BypassFlows = false; // @host\n    const string Target ");

            var listing = ScriptHost.ReadConsts(source);

            Assert.Empty(listing.Errors);
            Assert.Equal(new[] { "TargetEnv", "DryRun", "Cleanup", "BypassFlows", "TimeoutSec", "Target", "Folder" }, listing.Consts.Select(c => c.Name));
            var timeout = listing.Consts.Single(c => c.Name == "TimeoutSec");
            Assert.Equal((ConstTag.Param, ConstType.Int, (object)120, 10, 600, "PollUntil timeout"), (timeout.Tag, timeout.Type, timeout.Value, timeout.Keys.Min, timeout.Keys.Max, timeout.Keys.Desc));
            Assert.Equal(ConstPicker.Env, listing.Consts.Single(c => c.Name == "TargetEnv").Keys.Picker);
            Assert.Equal(new[] { "SharePoint", "Outlook" }, listing.Consts.Single(c => c.Name == "Target").Choices);
            // The Cleanup host const takes three values even without options= (spec 4.3).
            Assert.Equal(new[] { "Always", "OnSuccess", "Never" }, listing.Consts.Single(c => c.Name == "Cleanup").Choices);
            Assert.Null(listing.Consts.Single(c => c.Name == "Folder").Choices);
        }

        [Theory]
        [InlineData("dev", "dev, stage")]
        [InlineData("DEV", "DEV, stage")]
        [InlineData("", "dev, stage")]
        [InlineData(null, "dev, stage")]
        public void Env_consts_offer_the_connection_alias_then_the_aliases_the_script_names(string current, string offered)
        {
            var source = Outbox.Replace("    const string Folder", "    const string Mirror = \"stage\"; // @param type=env\n    const string Folder");

            Assert.Equal(offered, string.Join(", ", ScriptHost.ReadConsts(source).EnvAliases(current)));
        }

        [Fact]
        public void Lists_the_const_lines_that_break_the_grammar()
        {
            var listing = ScriptHost.ReadConsts(Outbox.Replace("TimeoutSec = 120;", "TimeoutSec = 900;"));

            Assert.DoesNotContain(listing.Consts, c => c.Name == "TimeoutSec");
            Assert.Equal("XR0001 (8,60): TimeoutSec: 900 is above max=600.", Assert.Single(listing.Errors).ToString());
        }

        [Theory]
        [InlineData("DryRun", false)]
        [InlineData("TimeoutSec", 600)]
        [InlineData("Target", "Outlook")]
        [InlineData("Folder", "Northwind Traders")]
        public void A_rewritten_const_reads_back_with_its_new_value(string name, object value)
        {
            var rewritten = ScriptHost.RewriteConst(Outbox, name, value).Source;

            var listing = ScriptHost.ReadConsts(rewritten);
            Assert.Empty(listing.Errors);
            Assert.Equal(value, listing.Consts.Single(c => c.Name == name).Value);
            Assert.Equal(ScriptHost.ReadConsts(Outbox).Consts.Where(c => c.Name != name).Select(c => c.Name + "=" + c.Value), listing.Consts.Where(c => c.Name != name).Select(c => c.Name + "=" + c.Value));
        }

        [Fact]
        public void Never_touches_another_line_with_the_same_literal()
        {
            var source = Outbox.Replace("Folder = \"Contoso\";", "Folder = \"SharePoint\";")
                + "\n// const string Target = \"SharePoint\"; // @param";

            Assert.Equal(source.Replace("Target = \"SharePoint\";   //", "Target = \"Outlook\";   //"), ScriptHost.RewriteConst(source, "Target", "Outlook").Source);
        }
    }
}
