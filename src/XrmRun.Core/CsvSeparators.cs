using System.Globalization;

namespace XrmRun.Core
{
    /// <summary>The CSV separators the Settings window offers; the user's settings save the choice by name.</summary>
    public enum CsvSeparatorChoice
    {
        /// <summary>The list separator of the PC's regional settings (<c>;</c> on a French Windows), so Excel opens the file in columns.</summary>
        WindowsListSeparator,
        Comma,
        Semicolon,
        Tab,
        Pipe
    }

    /// <summary>The separator ctx.Csv writes between fields (spec 5): the user's choice, by default the PC's list separator.</summary>
    public static class CsvSeparators
    {
        /// <summary>
        /// The separator a choice stands for. The Windows list separator is the culture's, or a comma when that is not one character
        /// a CSV can split on (a letter, a digit, a space, a quote or a line break).
        /// </summary>
        public static char Of(CsvSeparatorChoice choice, CultureInfo culture)
        {
            switch (choice)
            {
                case CsvSeparatorChoice.Semicolon: return ';';
                case CsvSeparatorChoice.Tab: return '\t';
                case CsvSeparatorChoice.Pipe: return '|';
                case CsvSeparatorChoice.WindowsListSeparator:
                    var listSeparator = culture?.TextInfo.ListSeparator;
                    return listSeparator != null && listSeparator.Length == 1 && CanSplitOn(listSeparator[0]) ? listSeparator[0] : ',';
                default: return ',';
            }
        }

        /// <summary>The choice as the Settings window lists it: <c>Semicolon (;)</c>, <c>Windows list separator (;)</c>, <c>Tab</c>.</summary>
        public static string Label(CsvSeparatorChoice choice, CultureInfo culture)
        {
            var shown = Of(choice, culture) == '\t' ? "Tab" : Of(choice, culture).ToString();
            switch (choice)
            {
                case CsvSeparatorChoice.WindowsListSeparator: return "Windows list separator (" + shown + ")";
                case CsvSeparatorChoice.Tab: return "Tab";
                default: return choice + " (" + shown + ")";
            }
        }

        static bool CanSplitOn(char c) => c == '\t' || !(char.IsLetterOrDigit(c) || char.IsWhiteSpace(c) || c == '"');
    }
}
