using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using XrmRun.Core;

namespace XrmRun.Host
{
    /// <summary>Compiles a script source in process with Roslyn (ADR-0001).</summary>
    static class ScriptCompiler
    {
        public const string AssemblyPrefix = "XrmRunScript_";

        static readonly object ReferenceGate = new object();
        static List<MetadataReference> _references;

        // A script assembly is loaded from bytes, so it cannot find assemblies another loader already holds
        // (XrmRun.Abstractions, loaded by the plugin from Plugins\XrmRun\). Hand it the loaded ones.
        static ScriptCompiler()
        {
            AppDomain.CurrentDomain.AssemblyResolve += (sender, e) =>
            {
                var requester = e.RequestingAssembly?.GetName().Name;
                if (requester != null && !requester.StartsWith(AssemblyPrefix, StringComparison.Ordinal)) return null;
                var wanted = new AssemblyName(e.Name).Name;
                return AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => !a.IsDynamic && a.GetName().Name == wanted);
            };
        }

        /// <summary>
        /// Compiles the source with its included files (spec 4.2) in one compilation and checks its step rules without loading it,
        /// so none of its code can run (spec 6.1): the build, or null and the compile errors (line and column start at 1; an error
        /// in an included file names it).
        /// </summary>
        public static ScriptBuild Build(string source, IReadOnlyList<IncludedSource> includes, out IReadOnlyList<CompileDiagnostic> errors)
        {
            var tree = CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Latest));
            var compilation = CSharpCompilation.Create(
                AssemblyPrefix + Guid.NewGuid().ToString("N"), new[] { tree }.Concat(includes.Select(i => i.Tree)), References(),
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
            using (var stream = new MemoryStream())
            {
                var emit = compilation.Emit(stream);
                if (!emit.Success)
                {
                    errors = emit.Diagnostics
                        .Where(d => d.Severity == DiagnosticSeverity.Error)
                        .Select(d =>
                        {
                            var span = d.Location.GetLineSpan();
                            var position = span.StartLinePosition;
                            return new CompileDiagnostic(d.Id, position.Line + 1, position.Character + 1, d.GetMessage(System.Globalization.CultureInfo.InvariantCulture), span.Path);
                        })
                        .ToList();
                    return null;
                }
                var scriptClass = ScriptSteps.ScriptClass(compilation);
                var stepErrors = new List<CompileDiagnostic>();
                var steps = scriptClass == null ? new ScriptSteps.DeclaredStep[0] : ScriptSteps.Find(compilation, scriptClass, stepErrors);
                var cleanup = scriptClass == null ? null : ScriptSteps.FindCleanup(compilation, scriptClass, stepErrors);
                errors = stepErrors.OrderBy(e => e.Line).ThenBy(e => e.Column).ToList();
                if (stepErrors.Count > 0) return null;
                return new ScriptBuild(compilation, stream.ToArray(), scriptClass, steps, cleanup);
            }
        }

        /// <summary>A source that compiled and kept the step rules, not loaded yet.</summary>
        public sealed class ScriptBuild
        {
            readonly byte[] _image;
            readonly INamedTypeSymbol _scriptClass;

            public ScriptBuild(Compilation compilation, byte[] image, INamedTypeSymbol scriptClass, IReadOnlyList<ScriptSteps.DeclaredStep> steps, string cleanupMethodName)
            {
                Compilation = compilation;
                _image = image;
                _scriptClass = scriptClass;
                Steps = steps;
                CleanupMethodName = cleanupMethodName;
            }

            /// <summary>The compilation, for the code guard's semantic model (spec 7.6).</summary>
            public Compilation Compilation { get; }

            /// <summary>False when the source has no public class that implements IScript.</summary>
            public bool HasScriptClass => _scriptClass != null;

            /// <summary>The [Step] methods in ascending number order; empty when the script has none.</summary>
            public IReadOnlyList<ScriptSteps.DeclaredStep> Steps { get; }

            /// <summary>The name of the [Cleanup] method; null when the script has none.</summary>
            public string CleanupMethodName { get; }

            /// <summary>True when the script class has <c>public void Run(Ctx ctx)</c>, its one step when it has no [Step] (spec 4.4).</summary>
            public bool HasRunMethod => _scriptClass != null && ScriptSteps.HasRunMethod(Compilation, _scriptClass);

            /// <summary>Loads the assembly into this AppDomain: from here on its code can run.</summary>
            public CompiledScript Load()
            {
                var assembly = Assembly.Load(_image);
                return new CompiledScript(_scriptClass == null ? null : assembly.GetType(MetadataName(_scriptClass), true), Steps, CleanupMethodName);
            }
        }

        static string MetadataName(INamedTypeSymbol type) =>
            type.ContainingNamespace.IsGlobalNamespace ? type.MetadataName : type.ContainingNamespace.ToDisplayString() + "." + type.MetadataName;

        static List<MetadataReference> References()
        {
            lock (ReferenceGate)
            {
                if (_references != null) return _references;
                var assemblies = new List<Assembly>
                {
                    typeof(object).Assembly,
                    typeof(Uri).Assembly,
                    typeof(Enumerable).Assembly,
                    typeof(System.Xml.XmlDocument).Assembly,
                    typeof(System.Xml.Linq.XDocument).Assembly,
                    typeof(System.Runtime.Serialization.DataContractAttribute).Assembly,
                    // What the scripts csproj template gives scripts too (spec 4.1), so a script that builds there compiles here:
                    // FaultException<OrganizationServiceFault>, the .NET Framework assemblies the SDK adds by default.
                    typeof(System.ServiceModel.FaultException).Assembly,
                    Assembly.Load("System.Numerics, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089"),
                    Assembly.Load("System.Drawing, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b03f5f7f11d50a3a"),
                    Assembly.Load("System.IO.Compression.FileSystem, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089"),
                    typeof(XrmRun.IScript).Assembly,
                    typeof(Microsoft.Xrm.Sdk.IOrganizationService).Assembly,
                    typeof(Microsoft.Crm.Sdk.Messages.WhoAmIRequest).Assembly,
                    // The facades a netstandard2.0 library (XrmRun.Abstractions) points at.
                    Assembly.Load("System.Runtime, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b03f5f7f11d50a3a"),
                    Assembly.Load("netstandard, Version=2.0.0.0, Culture=neutral, PublicKeyToken=cc7b13ffcd2ddd51")
                };
                _references = assemblies.Distinct().Select(a => (MetadataReference)MetadataReference.CreateFromFile(a.Location)).ToList();
                return _references;
            }
        }
    }
}
