using System.Globalization;
using XrmRun.Core;
using Xunit;

namespace XrmRun.Core.Tests
{
    // Settings window, General: the CSV separator ctx.Csv uses, by default the list separator of the PC's regional settings.
    public class CsvSeparatorsTests
    {
        static CultureInfo WithListSeparator(string separator)
        {
            var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
            culture.TextInfo.ListSeparator = separator;
            return culture;
        }

        [Fact]
        public void The_default_is_the_list_separator_of_the_culture()
        {
            Assert.Equal(';', CsvSeparators.Of(CsvSeparatorChoice.WindowsListSeparator, new CultureInfo("fr-FR")));
            Assert.Equal(',', CsvSeparators.Of(CsvSeparatorChoice.WindowsListSeparator, new CultureInfo("en-US")));
            Assert.Equal('|', CsvSeparators.Of(CsvSeparatorChoice.WindowsListSeparator, WithListSeparator("|")));
        }

        [Theory]
        [InlineData("")]
        [InlineData(";;")]
        [InlineData("\"")]
        [InlineData("a")]
        [InlineData("7")]
        [InlineData(" ")]
        [InlineData("\n")]
        public void A_list_separator_a_CSV_cannot_use_falls_back_to_a_comma(string listSeparator)
        {
            Assert.Equal(',', CsvSeparators.Of(CsvSeparatorChoice.WindowsListSeparator, WithListSeparator(listSeparator)));
        }

        [Theory]
        [InlineData(CsvSeparatorChoice.Comma, ',')]
        [InlineData(CsvSeparatorChoice.Semicolon, ';')]
        [InlineData(CsvSeparatorChoice.Tab, '\t')]
        [InlineData(CsvSeparatorChoice.Pipe, '|')]
        public void A_chosen_separator_ignores_the_culture(CsvSeparatorChoice choice, char separator)
        {
            Assert.Equal(separator, CsvSeparators.Of(choice, new CultureInfo("fr-FR")));
        }

        [Fact]
        public void Each_choice_has_a_label_that_shows_its_character()
        {
            var french = new CultureInfo("fr-FR");
            Assert.Equal("Windows list separator (;)", CsvSeparators.Label(CsvSeparatorChoice.WindowsListSeparator, french));
            Assert.Equal("Comma (,)", CsvSeparators.Label(CsvSeparatorChoice.Comma, french));
            Assert.Equal("Semicolon (;)", CsvSeparators.Label(CsvSeparatorChoice.Semicolon, french));
            Assert.Equal("Tab", CsvSeparators.Label(CsvSeparatorChoice.Tab, french));
            Assert.Equal("Pipe (|)", CsvSeparators.Label(CsvSeparatorChoice.Pipe, french));
            Assert.Equal("Windows list separator (Tab)", CsvSeparators.Label(CsvSeparatorChoice.WindowsListSeparator, WithListSeparator("\t")));
        }
    }
}
