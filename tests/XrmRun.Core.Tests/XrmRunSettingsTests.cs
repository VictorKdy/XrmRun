using System.IO;
using System.Linq;
using System.Xml.Serialization;
using XrmRun.Core;
using Xunit;

namespace XrmRun.Core.Tests
{
    // Spec 11: the user's XrmRun settings (Settings window), stored by XrmToolBox's SettingsManager as XML through XmlSerializer.
    public class XrmRunSettingsTests
    {
        static readonly XmlSerializer Serializer = new XmlSerializer(typeof(XrmRunSettings));

        static string Save(XrmRunSettings settings)
        {
            using (var writer = new StringWriter())
            {
                Serializer.Serialize(writer, settings);
                return writer.ToString();
            }
        }

        static XrmRunSettings Load(string xml)
        {
            using (var reader = new StringReader(xml)) return (XrmRunSettings)Serializer.Deserialize(reader);
        }

        [Fact]
        public void Changed_settings_come_back_the_same_from_XML()
        {
            var settings = new XrmRunSettings
            {
                RepoRoot = @"D:\repos\contoso-scripts", ScriptsRoot = @"scripts\migrations", CsvSeparator = CsvSeparatorChoice.Tab, EditorFontSize = 14, TabWidth = 2, NewScriptTargetEnv = "contoso-dev"
            };
            settings.SetOverride("Create", Category.Unknown);
            settings.SetOverride("contoso_NewMessage", Category.Read);

            var back = Load(Save(settings));

            Assert.Equal(@"D:\repos\contoso-scripts", back.RepoRoot);
            Assert.Equal(@"scripts\migrations", back.ScriptsRoot);
            Assert.Equal(@"D:\repos\contoso-scripts\scripts\migrations", back.ScriptsFolder);
            Assert.Equal(CsvSeparatorChoice.Tab, back.CsvSeparator);
            Assert.Equal(14, back.EditorFontSize);
            Assert.Equal(2, back.TabWidth);
            Assert.Equal("contoso-dev", back.NewScriptTargetEnv);
            Assert.Equal(new[] { "Create Unknown", "contoso_NewMessage Read" }, back.SdkMessageOverrides.Select(o => o.Message + " " + o.Category));
        }

        [Fact]
        public void A_file_saved_with_the_repo_folder_only_loads_with_the_defaults()
        {
            // As XrmRun saved its settings before the Settings window existed.
            var back = Load("<?xml version=\"1.0\"?>\r\n<XrmRunSettings xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" xmlns:xsd=\"http://www.w3.org/2001/XMLSchema\">\r\n"
                + "  <RepoRoot>D:\\repos\\contoso-scripts</RepoRoot>\r\n</XrmRunSettings>");

            Assert.Equal(@"D:\repos\contoso-scripts", back.RepoRoot);
            Assert.Equal(string.Empty, back.ScriptsRoot);
            Assert.Equal(@"D:\repos\contoso-scripts", back.ScriptsFolder);
            Assert.Equal(CsvSeparatorChoice.WindowsListSeparator, back.CsvSeparator);
            Assert.Equal(10, back.EditorFontSize);
            Assert.Equal(4, back.TabWidth);
            Assert.Equal("dev", back.NewScriptTargetEnv);
            Assert.Empty(back.SdkMessageOverrides);
            Assert.Empty(back.OpenScripts);
            Assert.Null(back.ShownScript);
        }

        [Fact]
        public void The_open_script_tabs_come_back_from_XML_in_their_order()
        {
            var settings = new XrmRunSettings { ShownScript = @"D:\repos\contoso-scripts\Migrate.cs" };
            settings.OpenScripts.AddRange(new[] { @"D:\repos\contoso-scripts\Cleanup.cs", @"D:\repos\contoso-scripts\Migrate.cs" });

            var back = Load(Save(settings));

            Assert.Equal(new[] { @"D:\repos\contoso-scripts\Cleanup.cs", @"D:\repos\contoso-scripts\Migrate.cs" }, back.OpenScripts);
            Assert.Equal(@"D:\repos\contoso-scripts\Migrate.cs", back.ShownScript);
        }

        [Theory]
        [InlineData(0, 10)]
        [InlineData(5, 10)]
        [InlineData(6, 6)]
        [InlineData(36, 36)]
        [InlineData(37, 10)]
        public void A_font_size_out_of_range_reads_as_the_default(int saved, int used)
        {
            Assert.Equal(used, new XrmRunSettings { EditorFontSize = saved }.EditorFontSizeInUse);
        }

        [Theory]
        [InlineData(0, 4)]
        [InlineData(1, 1)]
        [InlineData(16, 16)]
        [InlineData(17, 4)]
        public void A_tab_width_out_of_range_reads_as_the_default(int saved, int used)
        {
            Assert.Equal(used, new XrmRunSettings { TabWidth = saved }.TabWidthInUse);
        }

        [Fact]
        public void An_override_replaces_the_previous_one_and_one_equal_to_the_default_is_dropped()
        {
            var settings = new XrmRunSettings();

            settings.SetOverride(" SendEmail ", Category.Unknown);
            settings.SetOverride("sendemail", Category.MetadataWrite);
            Assert.Equal(new[] { "SendEmail MetadataWrite" }, settings.SdkMessageOverrides.Select(o => o.Message + " " + o.Category));
            Assert.Equal(Category.MetadataWrite, settings.OverrideOf("SENDEMAIL"));

            settings.SetOverride("SendEmail", Category.DataWrite); // its default
            Assert.Empty(settings.SdkMessageOverrides);

            settings.SetOverride("contoso_NewMessage", Category.Unknown); // the default of a name the table does not list
            Assert.Empty(settings.SdkMessageOverrides);
        }

        [Fact]
        public void An_override_to_CustomAPI_or_on_a_wrapper_is_refused()
        {
            var settings = new XrmRunSettings();

            Assert.Throws<System.ArgumentException>(() => settings.SetOverride("contoso_NewMessage", Category.CustomAPI));
            Assert.Throws<System.ArgumentException>(() => settings.SetOverride("ExecuteTransaction", Category.Read));
            Assert.Empty(settings.SdkMessageOverrides);
        }

        [Fact]
        public void Reset_removes_the_override()
        {
            var settings = new XrmRunSettings();
            settings.SetOverride("Create", Category.Unknown);

            settings.SetOverride("Create", null);

            Assert.Empty(settings.SdkMessageOverrides);
            Assert.Null(settings.OverrideOf("Create"));
        }

        [Fact]
        public void A_change_loosens_when_the_new_effective_category_reaches_less_far_than_the_current_one()
        {
            var settings = new XrmRunSettings();
            Assert.True(settings.Loosens("contoso_NewMessage", Category.Read)); // Unknown to Read
            Assert.True(settings.Loosens("Create", Category.Read)); // Data write to Read
            Assert.False(settings.Loosens("Create", Category.Unknown));
            Assert.False(settings.Loosens("Create", null)); // already the default

            settings.SetOverride("Create", Category.Unknown);
            Assert.True(settings.Loosens("Create", null)); // the reset goes back to Data write
            Assert.True(settings.Loosens("Create", Category.Solution));
            Assert.False(settings.Loosens("Create", Category.Unknown));
        }

        [Fact]
        public void The_loosening_question_says_where_the_message_goes_and_what_runs_then_do()
        {
            var settings = new XrmRunSettings();

            Assert.Equal("SendEmail goes from Data write to Read. Runs then send it wherever Read is allowed, in DryRun too. Go on?",
                settings.LoosenQuestion("sendemail", Category.Read));
            Assert.Equal("contoso_NewMessage goes from Unknown message to Data write. Runs then send it wherever Data write is allowed. Go on?",
                settings.LoosenQuestion("contoso_NewMessage", Category.DataWrite));
            settings.SetOverride("Create", Category.Unknown);
            Assert.Equal("Create goes from Unknown message to Data write. Runs then send it wherever Data write is allowed. Go on?",
                settings.LoosenQuestion("Create", null));
        }

        [Fact]
        public void The_overrides_a_run_uses_are_the_saved_ones()
        {
            var settings = new XrmRunSettings();
            settings.SetOverride("Create", Category.Unknown);

            Assert.Equal(Category.Unknown, settings.Overrides().Of("Create"));
            Assert.Equal(Category.Unknown, MessageClassifier.Classify("Create", null, null, settings.Overrides()));
        }

        [Theory]
        [InlineData("contoso_NewMessage", null)]
        [InlineData("  SendEmail ", null)]
        [InlineData("", "Type a message name.")]
        [InlineData("   ", "Type a message name.")]
        [InlineData("Send Email", "A message name has only letters, digits and underscores.")]
        [InlineData("contoso-new", "A message name has only letters, digits and underscores.")]
        [InlineData("ExecuteMultiple", "ExecuteMultiple takes the category of the requests it carries. It can't be changed.")]
        [InlineData("executeasync", "executeasync takes the category of the requests it carries. It can't be changed.")]
        public void A_typed_message_name_is_checked_before_it_is_added(string typed, string error)
        {
            Assert.Equal(error, XrmRunSettings.CheckMessageName(typed));
        }
    }
}
