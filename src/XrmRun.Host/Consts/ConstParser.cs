using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using XrmRun.Core;

namespace XrmRun.Host.Consts
{
    /// <summary>
    /// Reads the tagged const lines of a script from its Roslyn syntax tree (spec 4.2). A const field whose trailing comment starts
    /// with <c>@host</c> or <c>@param</c> is a const line and must follow the grammar; any other line is left to the compiler.
    /// </summary>
    static class ConstParser
    {
        /// <summary>The code of every const error, listed with the compile errors.</summary>
        public const string ErrorCode = "XR0001";

        static readonly string[] KnownKeys = { "desc", "options", "min", "max", "type" };
        static readonly Regex WholeNumber = new Regex(@"^-?[0-9]+$");

        public static (IReadOnlyList<ScriptConst> Consts, IReadOnlyList<CompileDiagnostic> Errors) Parse(string source)
        {
            var tree = CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Latest));
            var consts = new List<ScriptConst>();
            var errors = new List<CompileDiagnostic>();
            foreach (var field in tree.GetRoot().DescendantNodes().OfType<FieldDeclarationSyntax>())
            {
                if (!field.Modifiers.Any(SyntaxKind.ConstKeyword)) continue;
                var comment = field.SemicolonToken.TrailingTrivia.FirstOrDefault(t => t.IsKind(SyntaxKind.SingleLineCommentTrivia));
                if (!comment.IsKind(SyntaxKind.SingleLineCommentTrivia)) continue;
                var line = new ConstLine(tree, field, comment);
                if (line.Tag == null) continue;
                var parsed = line.Read(out var error);
                if (error != null) errors.Add(error);
                else if (consts.Any(c => c.Name == parsed.Name)) errors.Add(line.ErrorAtName(parsed.Name + " is declared twice."));
                else consts.Add(parsed);
            }
            return (consts, errors);
        }

        /// <summary>One const field with a trailing comment.</summary>
        sealed class ConstLine
        {
            readonly SyntaxTree _tree;
            readonly FieldDeclarationSyntax _field;
            readonly string _keysText;
            readonly int _keysStart;

            public ConstLine(SyntaxTree tree, FieldDeclarationSyntax field, SyntaxTrivia comment)
            {
                _tree = tree;
                _field = field;
                var body = comment.ToString().Substring(2);
                var trimmed = body.TrimStart();
                foreach (var candidate in new[] { ConstTag.Host, ConstTag.Param })
                {
                    var tag = TagText(candidate);
                    if (!trimmed.StartsWith(tag, StringComparison.Ordinal) || (trimmed.Length > tag.Length && !char.IsWhiteSpace(trimmed[tag.Length]))) continue;
                    Tag = candidate;
                    _keysText = trimmed.Substring(tag.Length);
                    _keysStart = comment.SpanStart + 2 + (body.Length - trimmed.Length) + tag.Length;
                }
            }

            /// <summary>Null when the comment carries no tag: the line is not a const line.</summary>
            public ConstTag? Tag { get; }

            public ScriptConst Read(out CompileDiagnostic error)
            {
                error = null;
                var declaration = _field.Declaration;
                var tagText = "a // " + TagText(Tag.Value) + " const";
                if (Line(declaration.SpanStart) != Line(_field.SemicolonToken.SpanStart))
                    return Fail(out error, declaration.SpanStart, "A" + tagText.Substring(1) + " must fit on one line.");
                if (declaration.Variables.Count > 1)
                    return Fail(out error, declaration.Variables[1].SpanStart, "Declare one const per // " + TagText(Tag.Value) + " line.");
                var variable = declaration.Variables[0];
                var name = variable.Identifier.Text;
                var type = TypeOf(declaration.Type);
                if (type == null)
                    return Fail(out error, declaration.Type.SpanStart, name + ": " + tagText + " must be bool, int or string.");
                var literal = variable.Initializer?.Value;
                if (!TryValue(literal, type.Value, out var value))
                    return Fail(out error, literal?.SpanStart ?? variable.Span.End, name + ": " + LiteralRule(type.Value));
                var keys = new ConstKeys();
                var keyError = ReadKeys(name, type.Value, value, keys);
                if (keyError != null) { error = keyError; return null; }
                var reservedError = HostConsts.Check(name, Tag.Value, type.Value, value);
                if (reservedError != null) return Fail(out error, variable.Identifier.SpanStart, reservedError);
                return new ScriptConst(name, Tag.Value, type.Value, value, Line(declaration.SpanStart) + 1, keys, literal.SpanStart, literal.Span.Length);
            }

            public CompileDiagnostic ErrorAtName(string message) => Error(_field.Declaration.Variables[0].Identifier.SpanStart, message);

            // Keys: key=value or key="value with spaces", separated by white space (spec 4.2).
            CompileDiagnostic ReadKeys(string name, ConstType type, object value, ConstKeys keys)
            {
                var text = _keysText;
                var seen = new HashSet<string>();
                var i = 0;
                while (true)
                {
                    while (i < text.Length && char.IsWhiteSpace(text[i])) i++;
                    if (i >= text.Length) return null;
                    var keyStart = i;
                    while (i < text.Length && !char.IsWhiteSpace(text[i]) && text[i] != '=') i++;
                    var key = text.Substring(keyStart, i - keyStart);
                    CompileDiagnostic KeyError(string message) => Error(_keysStart + keyStart, name + ": " + message);
                    if (i >= text.Length || text[i] != '=') return KeyError("'" + key + "' isn't a key=value pair.");
                    i++;
                    string keyValue;
                    if (i < text.Length && text[i] == '"')
                    {
                        var close = text.IndexOf('"', i + 1);
                        if (close < 0) return KeyError("the quote after " + key + "= is never closed.");
                        keyValue = text.Substring(i + 1, close - i - 1);
                        i = close + 1;
                    }
                    else
                    {
                        var valueStart = i;
                        while (i < text.Length && !char.IsWhiteSpace(text[i])) i++;
                        keyValue = text.Substring(valueStart, i - valueStart);
                    }
                    if (!KnownKeys.Contains(key)) return KeyError("unknown key '" + key + "'. Keys: " + string.Join(", ", KnownKeys) + ".");
                    if (!seen.Add(key)) return KeyError("the key " + key + " appears twice.");
                    var problem = ApplyKey(key, keyValue, type, value, keys);
                    if (problem != null) return KeyError(problem);
                }
            }

            static string ApplyKey(string key, string text, ConstType type, object value, ConstKeys keys)
            {
                switch (key)
                {
                    case "desc":
                        keys.Desc = text;
                        return null;
                    case "options":
                        if (type != ConstType.String) return "options applies to string consts only.";
                        var options = text.Split('|');
                        if (options.Any(o => o.Length == 0)) return "options takes values separated by |, like A|B|C.";
                        if (!options.Contains((string)value)) return "\"" + value + "\" isn't one of the options " + text + ".";
                        keys.Options = options;
                        return null;
                    case "min":
                    case "max":
                        if (type != ConstType.Int) return key + " applies to int consts only.";
                        if (!TryWholeNumber(text, out var bound)) return key + " must be a whole number, like 10.";
                        if (key == "min") keys.Min = bound; else keys.Max = bound;
                        if (keys.Min > keys.Max) return "min is greater than max.";
                        if (key == "min" && (int)value < bound) return value + " is below min=" + bound + ".";
                        if (key == "max" && (int)value > bound) return value + " is above max=" + bound + ".";
                        return null;
                    default: // type
                        if (type != ConstType.String) return "type applies to string consts only.";
                        if (text != "user" && text != "env") return "type must be user or env.";
                        keys.Picker = text == "user" ? ConstPicker.User : ConstPicker.Env;
                        return null;
                }
            }

            static ConstType? TypeOf(TypeSyntax type)
            {
                switch ((type as PredefinedTypeSyntax)?.Keyword.Kind())
                {
                    case SyntaxKind.BoolKeyword: return ConstType.Bool;
                    case SyntaxKind.IntKeyword: return ConstType.Int;
                    case SyntaxKind.StringKeyword: return ConstType.String;
                    default: return null;
                }
            }

            // true / false, a whole number, or a "string" with no escape sequences (spec 4.2). No verbatim, raw or interpolated strings.
            static bool TryValue(ExpressionSyntax literal, ConstType type, out object value)
            {
                value = null;
                switch (type)
                {
                    case ConstType.Bool:
                        if (literal.IsKind(SyntaxKind.TrueLiteralExpression)) value = true;
                        else if (literal.IsKind(SyntaxKind.FalseLiteralExpression)) value = false;
                        return value != null;
                    case ConstType.Int:
                        var negative = literal is PrefixUnaryExpressionSyntax minus && minus.IsKind(SyntaxKind.UnaryMinusExpression);
                        var number = negative ? ((PrefixUnaryExpressionSyntax)literal).Operand : literal;
                        if (!number.IsKind(SyntaxKind.NumericLiteralExpression)) return false;
                        if (!TryWholeNumber((negative ? "-" : "") + ((LiteralExpressionSyntax)number).Token.Text, out var parsed)) return false;
                        value = parsed;
                        return true;
                    default:
                        if (!literal.IsKind(SyntaxKind.StringLiteralExpression)) return false;
                        var token = ((LiteralExpressionSyntax)literal).Token;
                        var text = token.Text;
                        if (!token.IsKind(SyntaxKind.StringLiteralToken) || text.Length < 2 || text[0] != '"' || text[text.Length - 1] != '"' || text.Contains('\\')) return false;
                        value = token.ValueText;
                        return true;
                }
            }

            static string LiteralRule(ConstType type)
            {
                switch (type)
                {
                    case ConstType.Bool: return "the value must be true or false.";
                    case ConstType.Int: return "the value must be a whole number, like 120.";
                    default: return "the value must be a plain \"string\" with no escape sequences such as \\n or \\\".";
                }
            }

            static bool TryWholeNumber(string text, out int value)
            {
                value = 0;
                return WholeNumber.IsMatch(text) && int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value);
            }

            static string TagText(ConstTag tag) => tag == ConstTag.Host ? "@host" : "@param";

            LinePosition Position(int position) => _tree.GetLineSpan(new TextSpan(position, 0)).StartLinePosition;

            int Line(int position) => Position(position).Line;

            ScriptConst Fail(out CompileDiagnostic error, int position, string message)
            {
                error = Error(position, message);
                return null;
            }

            CompileDiagnostic Error(int position, string message)
            {
                var start = Position(position);
                return new CompileDiagnostic(ErrorCode, start.Line + 1, start.Character + 1, message);
            }
        }
    }
}
