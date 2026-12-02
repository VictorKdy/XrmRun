using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using XrmRun.Core;

namespace XrmRun.Host.Consts
{
    /// <summary>One scenario of a script (spec 4.6): its name and the <c>@param</c> values it sets, from its <c>[Scenario]</c> attribute.</summary>
    public sealed class ScriptScenario
    {
        internal ScriptScenario(string name, int line, IReadOnlyList<ScenarioValue> values, string folderName)
        {
            Name = name;
            Line = line;
            Values = values;
            FolderName = folderName;
        }

        public string Name { get; }
        /// <summary>The line of its attribute, from 1.</summary>
        public int Line { get; }
        /// <summary>The values it sets, in the attribute's order.</summary>
        public IReadOnlyList<ScenarioValue> Values { get; }
        /// <summary>
        /// The name as it goes into file names (spec 9): path characters, <c>..</c> and spaces stripped. Names its run folders
        /// (<c>&lt;runId&gt;-&lt;FolderName&gt;</c>) and its state file (<c>state.&lt;FolderName&gt;.json</c>).
        /// </summary>
        public string FolderName { get; }

        /// <summary>The values in one line, as the log shows them: <c>Target=Outlook, TimeoutSec=300</c>.</summary>
        public string Describe() => Values.Count == 0 ? "no values set" : string.Join(", ", Values.Select(v => v.Name + "=" + v.Text));
    }

    /// <summary>One <c>Name=value</c> of a scenario: a <c>@param</c> const and its value there (a bool, an int or a string).</summary>
    public sealed class ScenarioValue
    {
        internal ScenarioValue(string name, object value, string text)
        {
            Name = name;
            Value = value;
            Text = text;
        }

        public string Name { get; }
        /// <summary>A bool, an int or a string, per the const's type.</summary>
        public object Value { get; }
        /// <summary>The value as the attribute writes it.</summary>
        public string Text { get; }
    }

    /// <summary>
    /// Reads and applies a script's scenarios (spec 4.6, ADR-0006): the <c>[Scenario("Name", "Const=value", ...)]</c> attributes on
    /// its class, read from the syntax tree. A broken scenario rule is an <see cref="RuleCode"/> error; a value its const refuses is an
    /// <see cref="ConstParser.ErrorCode"/> error, as a value in the file is. Both are on the attribute's line.
    /// </summary>
    static class Scenarios
    {
        public const string RuleCode = "XR0003";

        /// <summary>What the file's own values are called where a scenario could be chosen.</summary>
        public const string FileValues = ScenarioSeries.FileValues;

        static readonly Regex WholeNumber = new Regex(@"^-?[0-9]+$");

        /// <summary>
        /// The scenarios of the source, in file order. Each broken rule adds its error to <paramref name="errors"/>; a scenario with an
        /// error is left out.
        /// </summary>
        /// <param name="consts">The source's valid const lines.</param>
        /// <param name="constErrors">The const lines that break the grammar: a scenario naming one of them gets no second error.</param>
        public static IReadOnlyList<ScriptScenario> Read(string source, IReadOnlyList<ScriptConst> consts, IReadOnlyList<CompileDiagnostic> constErrors, List<CompileDiagnostic> errors)
        {
            var tree = CSharpSyntaxTree.ParseText(source ?? string.Empty, new CSharpParseOptions(LanguageVersion.Latest));
            var root = tree.GetRoot();
            var scriptClass = ScriptSteps.ReadScriptClass(root);
            var scenarios = new List<ScriptScenario>();
            foreach (var type in root.DescendantNodes().OfType<ClassDeclarationSyntax>())
                foreach (var attribute in type.AttributeLists.SelectMany(l => l.Attributes).Where(IsScenario))
                {
                    var reader = new AttributeReader(tree, attribute, consts, constErrors);
                    if (type != scriptClass)
                    {
                        errors.Add(reader.Error(RuleCode, attribute, "[Scenario] goes on the script class, the one that implements IScript."));
                        continue;
                    }
                    var scenario = reader.Read(errors);
                    if (scenario == null) continue;
                    var problem = Clash(scenario, scenarios);
                    if (problem != null) errors.Add(reader.Error(RuleCode, attribute, problem));
                    else scenarios.Add(scenario);
                }
            return scenarios;
        }

        static bool IsScenario(AttributeSyntax attribute)
        {
            var name = attribute.Name is QualifiedNameSyntax qualified ? qualified.Right.Identifier.Text : (attribute.Name as SimpleNameSyntax)?.Identifier.Text;
            return name == "Scenario" || name == nameof(ScenarioAttribute);
        }

        // Two scenarios can't share a name, nor the run folder and state file their names give (Windows ignores case).
        static string Clash(ScriptScenario scenario, IEnumerable<ScriptScenario> earlier)
        {
            foreach (var other in earlier)
            {
                if (string.Equals(other.Name, scenario.Name, StringComparison.OrdinalIgnoreCase)) return "Scenario \"" + scenario.Name + "\" is declared twice.";
                if (string.Equals(other.FolderName, scenario.FolderName, StringComparison.OrdinalIgnoreCase))
                    return "Scenarios \"" + other.Name + "\" and \"" + scenario.Name + "\" would share the run folder name " + scenario.FolderName + ": give them names that differ in letters or digits.";
            }
            return null;
        }

        /// <summary>The name as it goes into file names: path characters, <c>..</c> and white space stripped (spec 9).</summary>
        public static string FolderName(string name) => new string(HostConsts.Sanitise(name ?? string.Empty).Where(c => !char.IsWhiteSpace(c)).ToArray());

        /// <summary>
        /// The source with the scenario's values written as the literals of their consts (the side pane's rewrite, spec 10.5), every
        /// other character as it was. Throws when a value can't be written: <see cref="Read"/> already refused such a scenario.
        /// </summary>
        public static string Apply(string source, ScriptScenario scenario)
        {
            foreach (var value in scenario.Values)
            {
                var rewrite = ConstRewrite.Of(source, value.Name, value.Value);
                if (rewrite.Source == null) throw new InvalidOperationException("Scenario \"" + scenario.Name + "\": " + rewrite.Error);
                source = rewrite.Source;
            }
            return source;
        }

        /// <summary>The scenario of that name (case counts), or null.</summary>
        public static ScriptScenario Find(IEnumerable<ScriptScenario> scenarios, string name) => scenarios.FirstOrDefault(s => s.Name == name);

        /// <summary>Why a run can't take the scenario <paramref name="name"/>: the script has none of that name; lists the ones it has.</summary>
        public static string Unknown(string name, IReadOnlyList<ScriptScenario> scenarios) =>
            "The script has no scenario \"" + name + "\". " + (scenarios.Count == 0 ? "It has no scenarios." : "Its scenarios: " + string.Join(", ", scenarios.Select(s => s.Name)) + ".");

        sealed class AttributeReader
        {
            readonly SyntaxTree _tree;
            readonly AttributeSyntax _attribute;
            readonly IReadOnlyList<ScriptConst> _consts;
            readonly IReadOnlyList<CompileDiagnostic> _constErrors;

            public AttributeReader(SyntaxTree tree, AttributeSyntax attribute, IReadOnlyList<ScriptConst> consts, IReadOnlyList<CompileDiagnostic> constErrors)
            {
                _tree = tree;
                _attribute = attribute;
                _consts = consts;
                _constErrors = constErrors;
            }

            public ScriptScenario Read(List<CompileDiagnostic> errors)
            {
                var arguments = _attribute.ArgumentList?.Arguments ?? default(SeparatedSyntaxList<AttributeArgumentSyntax>);
                if (arguments.Count == 0 || arguments.Any(a => a.NameEquals != null || a.NameColon != null || !a.Expression.IsKind(SyntaxKind.StringLiteralExpression)))
                {
                    errors.Add(Error(RuleCode, _attribute, "[Scenario] takes plain strings: a name, then Name=value pairs, like [Scenario(\"Outlook\", \"Target=Outlook\")]."));
                    return null;
                }
                var name = Text(arguments[0]);
                if (name.Trim().Length == 0)
                {
                    errors.Add(Error(RuleCode, arguments[0], "A scenario needs a name."));
                    return null;
                }
                if (string.Equals(name.Trim(), FileValues, StringComparison.OrdinalIgnoreCase))
                {
                    errors.Add(Error(RuleCode, arguments[0], FileValues + " stands for the file's own values: give the scenario another name."));
                    return null;
                }
                var folderName = FolderName(name);
                if (folderName.Length == 0)
                {
                    errors.Add(Error(RuleCode, arguments[0], "Scenario \"" + name + "\" needs a letter or a digit in its name: it names the run folders."));
                    return null;
                }
                var values = new List<ScenarioValue>();
                var broken = false;
                foreach (var argument in arguments.Skip(1))
                {
                    var value = ReadValue(name, argument, values, out var error);
                    if (error != null)
                    {
                        errors.Add(error);
                        broken = true;
                    }
                    else values.Add(value);
                }
                return broken ? null : new ScriptScenario(name, Line(_attribute), values, folderName);
            }

            ScenarioValue ReadValue(string scenario, AttributeArgumentSyntax argument, IReadOnlyList<ScenarioValue> earlier, out CompileDiagnostic error)
            {
                error = null;
                var pair = Text(argument);
                var equals = pair.IndexOf('=');
                var constName = equals < 0 ? "" : pair.Substring(0, equals).Trim();
                if (constName.Length == 0)
                {
                    error = Error(RuleCode, argument, "Scenario \"" + scenario + "\": \"" + pair + "\" isn't a Name=value pair.");
                    return null;
                }
                var text = pair.Substring(equals + 1);
                var target = _consts.FirstOrDefault(c => c.Name == constName);
                if (HostConsts.IsReserved(constName) || target?.Tag == ConstTag.Host)
                {
                    error = Error(RuleCode, argument, "Scenario \"" + scenario + "\" sets " + constName + ": a scenario sets @param consts only.");
                    return null;
                }
                if (target == null)
                {
                    // A const line that breaks the grammar already has its error.
                    if (_constErrors.Any(e => ConstRewrite.NamesConst(e, constName))) error = Error(RuleCode, argument, "Scenario \"" + scenario + "\" sets " + constName + ": fix its const line first.");
                    else error = Error(RuleCode, argument, "Scenario \"" + scenario + "\" sets " + constName + ", but the script has no @param const " + constName + ".");
                    return null;
                }
                if (earlier.Any(v => v.Name == constName))
                {
                    error = Error(RuleCode, argument, "Scenario \"" + scenario + "\" sets " + constName + " twice.");
                    return null;
                }
                var problem = CheckValue(target, text, out var value);
                if (problem != null)
                {
                    error = Error(ConstParser.ErrorCode, argument, "Scenario \"" + scenario + "\": " + problem);
                    return null;
                }
                return new ScenarioValue(constName, value, text);
            }

            // Spec 4.2: the value follows the const's type, min/max and options, as a value in the file does.
            static string CheckValue(ScriptConst target, string text, out object value)
            {
                value = null;
                var name = target.Name;
                switch (target.Type)
                {
                    case ConstType.Bool:
                        if (text == "true") value = true;
                        else if (text == "false") value = false;
                        else return name + " takes true or false, not \"" + text + "\".";
                        return null;
                    case ConstType.Int:
                        if (!WholeNumber.IsMatch(text) || !int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number))
                            return name + " takes a whole number, not \"" + text + "\".";
                        value = number;
                        var min = target.Keys.Min;
                        var max = target.Keys.Max;
                        if ((min != null && number < min) || (max != null && number > max))
                            return name + "=" + text + " is " + (min != null && max != null ? "outside min=" + min + " max=" + max : min != null ? "below min=" + min : "above max=" + max) + ".";
                        return null;
                    default:
                        if (text.Any(ConstRewrite.BreaksLiteral)) return name + "=" + text + ": the value can't hold a quote (\"), a backslash (\\) or a line break.";
                        if (target.Keys.Options != null && !target.Keys.Options.Contains(text))
                            return name + "=" + text + " isn't one of the options " + string.Join("|", target.Keys.Options) + ".";
                        value = text;
                        return null;
                }
            }

            static string Text(AttributeArgumentSyntax argument) => ((LiteralExpressionSyntax)argument.Expression).Token.ValueText;

            int Line(SyntaxNode node) => _tree.GetLineSpan(node.Span).StartLinePosition.Line + 1;

            public CompileDiagnostic Error(string code, SyntaxNode at, string message)
            {
                var start = _tree.GetLineSpan(at.Span).StartLinePosition;
                return new CompileDiagnostic(code, start.Line + 1, start.Character + 1, message);
            }
        }
    }
}
