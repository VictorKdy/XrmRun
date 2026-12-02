using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using XrmRun.Core;

namespace XrmRun.Host
{
    /// <summary>Finds the script class and its [Step] methods in a compilation that has no errors (spec 4.4).</summary>
    static class ScriptSteps
    {
        /// <summary>Spec 4.4: a script without [Step] but with <c>public void Run(Ctx ctx)</c> is this one step.</summary>
        public static readonly StepResult RunStep = new StepResult(1, "Run", StepStatus.Pending);

        /// <summary>A [Step] method as declared: its number, title and method name.</summary>
        public sealed class DeclaredStep
        {
            public DeclaredStep(int number, string title, string methodName)
            {
                Number = number;
                Title = title;
                MethodName = methodName;
            }

            public int Number { get; }
            public string Title { get; }
            public string MethodName { get; }
        }

        /// <summary>The first public class that implements IScript, or null.</summary>
        public static INamedTypeSymbol ScriptClass(Compilation compilation)
        {
            var script = compilation.GetTypeByMetadataName(typeof(IScript).FullName);
            return Types(compilation.Assembly.GlobalNamespace)
                .FirstOrDefault(t => t.TypeKind == TypeKind.Class && t.DeclaredAccessibility == Accessibility.Public && t.AllInterfaces.Contains(script));
        }

        public const string RuleCode = "XR0002";

        /// <summary>
        /// The [Step] methods of the script class, in ascending number order. A number used twice or a method that is not
        /// <c>public void Name(Ctx ctx)</c> adds an <see cref="RuleCode"/> error on its line (spec 4.4).
        /// </summary>
        public static IReadOnlyList<DeclaredStep> Find(Compilation compilation, INamedTypeSymbol scriptClass, List<CompileDiagnostic> errors)
        {
            var stepAttribute = compilation.GetTypeByMetadataName(typeof(StepAttribute).FullName);
            var ctx = compilation.GetTypeByMetadataName(typeof(Ctx).FullName);
            var steps = new List<DeclaredStep>();
            // In source order, so "used twice" points at the later declaration.
            var marked = scriptClass.GetMembers().OfType<IMethodSymbol>()
                .Select(m => new { Method = m, Attribute = m.GetAttributes().FirstOrDefault(a => SymbolEqualityComparer.Default.Equals(a.AttributeClass, stepAttribute)) })
                .Where(m => m.Attribute != null)
                .OrderBy(m => m.Method.Locations[0].SourceSpan.Start)
                .ToList();
            foreach (var item in marked)
            {
                var method = item.Method;
                var number = (int)item.Attribute.ConstructorArguments[0].Value;
                var step = new DeclaredStep(number, (string)item.Attribute.ConstructorArguments[1].Value, method.Name);
                var first = steps.FirstOrDefault(s => s.Number == number);
                if (first != null)
                    errors.Add(Error(item.Attribute.ApplicationSyntaxReference.GetSyntax().GetLocation(),
                        "Step " + number + " is used twice, by " + first.MethodName + " and " + method.Name + ". Each step needs its own number."));
                else if (!IsStepSignature(method, ctx))
                    errors.Add(Error(method.Locations[0], "Step " + number + " must be declared public void " + method.Name + "(Ctx ctx)."));
                steps.Add(step);
            }
            // Steps and Run(Ctx) together: which one the user meant is unclear, so neither runs.
            var run = steps.Count == 0 ? null : scriptClass.GetMembers("Run").OfType<IMethodSymbol>()
                .FirstOrDefault(m => !marked.Any(s => SymbolEqualityComparer.Default.Equals(s.Method, m)) && m.Parameters.Length == 1 && SymbolEqualityComparer.Default.Equals(m.Parameters[0].Type, ctx));
            if (run != null)
                errors.Add(Error(run.Locations[0], "This script has [Step] methods and a Run method. XrmRun runs either the steps or Run: make Run a step or remove it."));
            return steps.OrderBy(s => s.Number).ToList();
        }

        /// <summary>
        /// The name of the script's [Cleanup] method, or null when it has none. A second [Cleanup] method or one that is not
        /// <c>public void Name(Ctx ctx)</c> adds an <see cref="RuleCode"/> error on its line (spec 4.4).
        /// </summary>
        public static string FindCleanup(Compilation compilation, INamedTypeSymbol scriptClass, List<CompileDiagnostic> errors)
        {
            var cleanupAttribute = compilation.GetTypeByMetadataName(typeof(CleanupAttribute).FullName);
            var ctx = compilation.GetTypeByMetadataName(typeof(Ctx).FullName);
            var marked = scriptClass.GetMembers().OfType<IMethodSymbol>()
                .Where(m => m.GetAttributes().Any(a => SymbolEqualityComparer.Default.Equals(a.AttributeClass, cleanupAttribute)))
                .OrderBy(m => m.Locations[0].SourceSpan.Start)
                .ToList();
            if (marked.Count == 0) return null;
            var first = marked[0];
            if (!IsStepSignature(first, ctx))
                errors.Add(Error(first.Locations[0], "The cleanup must be declared public void " + first.Name + "(Ctx ctx)."));
            foreach (var other in marked.Skip(1))
                errors.Add(Error(other.Locations[0], "A script has at most one [Cleanup] method: " + first.Name + " is already the cleanup, so " + other.Name + " can't be."));
            return first.Name;
        }

        /// <summary>True when the script class, or a class it derives from, has <c>public void Run(Ctx ctx)</c> (spec 4.4).</summary>
        public static bool HasRunMethod(Compilation compilation, INamedTypeSymbol scriptClass)
        {
            var ctx = compilation.GetTypeByMetadataName(typeof(Ctx).FullName);
            for (var type = scriptClass; type != null; type = type.BaseType)
                if (type.GetMembers("Run").OfType<IMethodSymbol>().Any(m => IsStepSignature(m, ctx))) return true;
            return false;
        }

        static bool IsStepSignature(IMethodSymbol method, INamedTypeSymbol ctx) =>
            method.DeclaredAccessibility == Accessibility.Public && !method.IsStatic && method.ReturnsVoid && !method.IsGenericMethod
            && method.Parameters.Length == 1 && method.Parameters[0].RefKind == RefKind.None && SymbolEqualityComparer.Default.Equals(method.Parameters[0].Type, ctx);

        static CompileDiagnostic Error(Location location, string message)
        {
            var position = location.GetLineSpan().StartLinePosition;
            return new CompileDiagnostic(RuleCode, position.Line + 1, position.Character + 1, message);
        }

        /// <summary>
        /// The steps a source declares, read from its syntax only, so a buffer that does not compile still lists them: the
        /// [Step(n, "title")] methods of its first public class that names IScript, in ascending order, or step 1 "Run" for a Run method.
        /// The run itself checks the rules (XR0002).
        /// </summary>
        public static IReadOnlyList<StepResult> Read(string source)
        {
            var script = ReadScriptClass(source);
            if (script == null) return new StepResult[0];
            var steps = new List<StepResult>();
            foreach (var method in script.Members.OfType<MethodDeclarationSyntax>())
            {
                var attribute = method.AttributeLists.SelectMany(l => l.Attributes).FirstOrDefault(a => LastName(a.Name) == "Step" || LastName(a.Name) == "StepAttribute");
                var arguments = attribute?.ArgumentList?.Arguments;
                if (arguments == null || arguments.Value.Count != 2) continue;
                if (!(arguments.Value[0].Expression is LiteralExpressionSyntax number) || !(number.Token.Value is int n)) continue;
                var title = (arguments.Value[1].Expression as LiteralExpressionSyntax)?.Token.Value as string ?? string.Empty;
                steps.Add(new StepResult(n, title, StepStatus.Pending));
            }
            if (steps.Count == 0 && script.Members.OfType<MethodDeclarationSyntax>().Any(m => m.Identifier.Text == "Run"))
                steps.Add(RunStep);
            return steps.OrderBy(s => s.Number).ToList();
        }

        /// <summary>True when the first public class of the source that names IScript has a [Cleanup] method; syntax only, like <see cref="Read"/>.</summary>
        public static bool ReadHasCleanup(string source) =>
            ReadScriptClass(source)?.Members.OfType<MethodDeclarationSyntax>()
                .Any(m => m.AttributeLists.SelectMany(l => l.Attributes).Any(a => LastName(a.Name) == "Cleanup" || LastName(a.Name) == nameof(CleanupAttribute))) ?? false;

        // The first public class of the source that names IScript, read from its syntax only.
        static ClassDeclarationSyntax ReadScriptClass(string source) =>
            ReadScriptClass(CSharpSyntaxTree.ParseText(source ?? string.Empty, new CSharpParseOptions(LanguageVersion.Latest)).GetRoot());

        /// <summary>The first public class under <paramref name="root"/> that names IScript, read from its syntax only; null when none does.</summary>
        internal static ClassDeclarationSyntax ReadScriptClass(SyntaxNode root) =>
            root.DescendantNodes().OfType<ClassDeclarationSyntax>()
                .FirstOrDefault(c => c.Modifiers.Any(m => m.IsKind(SyntaxKind.PublicKeyword)) && c.BaseList != null && c.BaseList.Types.Any(t => LastName(t.Type) == "IScript"));

        static string LastName(NameSyntax name) =>
            name is QualifiedNameSyntax qualified ? qualified.Right.Identifier.Text : (name as SimpleNameSyntax)?.Identifier.Text;

        static string LastName(TypeSyntax type) => type is NameSyntax name ? LastName(name) : null;

        static IEnumerable<INamedTypeSymbol> Types(INamespaceSymbol ns)
        {
            foreach (var type in ns.GetTypeMembers()) yield return type;
            foreach (var child in ns.GetNamespaceMembers())
                foreach (var type in Types(child)) yield return type;
        }
    }
}
