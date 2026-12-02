using System;
using System.Globalization;
using System.Linq;
using XrmRun.Core;

namespace XrmRun.Host.Consts
{
    /// <summary>The outcome of a side pane edit (spec 10.5): the new source, or why the value was refused.</summary>
    public sealed class ConstRewrite
    {
        ConstRewrite(string source, string error)
        {
            Source = source;
            Error = error;
        }

        /// <summary>The source with only the const's literal changed; null when the value was refused.</summary>
        public string Source { get; }
        /// <summary>Why the value was refused, for the inline error; null when the source was rewritten.</summary>
        public string Error { get; }

        /// <summary>
        /// Writes <paramref name="value"/> as the literal of the const <paramref name="name"/>. Every other character of the
        /// source stays as it was (BOM, line endings, indentation, the trailing comment). The new source is read again, so a value
        /// the const rules refuse (spec 4.2, 4.3) is refused here with the same message.
        /// </summary>
        internal static ConstRewrite Of(string source, string name, object value)
        {
            var (consts, errors) = ConstParser.Parse(source);
            var target = consts.FirstOrDefault(c => c.Name == name);
            if (target == null)
            {
                var broken = errors.FirstOrDefault(e => NamesConst(e, name));
                return Refused(broken != null ? "Fix line " + broken.Line + " first: " + broken.Message : name + " isn't a // @host or // @param const of this script.");
            }
            var literal = Literal(target.Type, name, value, out var refused);
            if (literal == null) return Refused(refused);
            var rewritten = source.Substring(0, target.LiteralStart) + literal + source.Substring(target.LiteralStart + target.LiteralLength);

            // The new line must read back as a valid const with this value, else the run would refuse it (XR0001).
            var (after, afterErrors) = ConstParser.Parse(rewritten);
            var error = afterErrors.FirstOrDefault(e => e.Line == target.Line);
            if (error != null) return Refused(error.Message);
            return after.Any(c => c.Name == name && Equals(c.Value, value)) ? new ConstRewrite(rewritten, null) : Refused(name + " could not be rewritten.");
        }

        static ConstRewrite Refused(string error) => new ConstRewrite(null, error);

        // Const errors start with the const's name: "TimeoutSec: 900 is above max=600.", "Cleanup must be ...".
        internal static bool NamesConst(CompileDiagnostic error, string name) =>
            error.Message.StartsWith(name, StringComparison.Ordinal) && error.Message.Length > name.Length && (error.Message[name.Length] == ':' || error.Message[name.Length] == ' ');

        // Spec 4.2: true / false, a whole number, or a "string" with no escape sequences, so no quote, backslash or line break.
        static string Literal(ConstType type, string name, object value, out string refused)
        {
            refused = null;
            switch (type)
            {
                case ConstType.Bool:
                    if (value is bool flag) return flag ? "true" : "false";
                    refused = name + " takes true or false.";
                    return null;
                case ConstType.Int:
                    if (value is int number) return number.ToString(CultureInfo.InvariantCulture);
                    refused = name + " takes a whole number.";
                    return null;
                default:
                    if (!(value is string text)) refused = name + " takes text.";
                    else if (text.Any(BreaksLiteral)) refused = name + ": the value can't hold a quote (\"), a backslash (\\) or a line break.";
                    return refused == null ? "\"" + value + "\"" : null;
            }
        }

        internal static bool BreaksLiteral(char c)
        {
            var category = char.GetUnicodeCategory(c);
            return c == '"' || c == '\\' || char.IsControl(c) || category == UnicodeCategory.LineSeparator || category == UnicodeCategory.ParagraphSeparator;
        }
    }
}
