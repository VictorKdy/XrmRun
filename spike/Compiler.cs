using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace XrmRun.Spike
{
    public interface IScript
    {
        void Run(Action<string> log);
    }

    public static class Compiler
    {
        public const string Sample =
@"using System;
using XrmRun.Spike;

public class Hello : IScript
{
    public void Run(Action<string> log)
    {
        log(""Hello from a compiled script"");
        int sum = 0;
        for (int i = 1; i <= 10; i++) sum += i;
        log(""Sum 1..10 = "" + sum);
    }
}";

        // Roslyn types are only touched in here, so the plugin can register its AssemblyResolve handler first.
        public static List<string> CompileAndRun(string source)
        {
            var lines = new List<string>();
            var sw = Stopwatch.StartNew();
            var tree = CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Latest));
            var refs = new List<MetadataReference>();
            foreach (var a in new[] { typeof(object).Assembly, typeof(Uri).Assembly, typeof(Enumerable).Assembly, typeof(IScript).Assembly })
                refs.Add(MetadataReference.CreateFromFile(a.Location));
            refs.Add(MetadataReference.CreateFromFile(Assembly.Load("System.Runtime, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b03f5f7f11d50a3a").Location));
            var compilation = CSharpCompilation.Create("Script_" + Guid.NewGuid().ToString("N"), new[] { tree }, refs,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
            using (var ms = new MemoryStream())
            {
                var result = compilation.Emit(ms);
                lines.Add("Compile time: " + sw.ElapsedMilliseconds + " ms");
                if (!result.Success)
                {
                    foreach (var d in result.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error))
                    {
                        var p = d.Location.GetLineSpan().StartLinePosition;
                        lines.Add("ERROR " + d.Id + " (" + (p.Line + 1) + "," + (p.Character + 1) + "): " + d.GetMessage());
                    }
                    return lines;
                }
                // The script references XrmRun.Spike by name; a byte-loaded assembly cannot find a plugin loaded by XrmToolBox's MEF.
                ResolveEventHandler self = (s, e) => new AssemblyName(e.Name).Name == "XrmRun.Spike" ? typeof(IScript).Assembly : null;
                AppDomain.CurrentDomain.AssemblyResolve += self;
                var asm = Assembly.Load(ms.ToArray());
                var type = asm.GetTypes().First(t => typeof(IScript).IsAssignableFrom(t));
                ((IScript)Activator.CreateInstance(type)).Run(lines.Add);
            }
            lines.Add("Total time: " + sw.ElapsedMilliseconds + " ms");
            var sci = typeof(ImmutableArray<>).Assembly;
            lines.Add("SCI: " + sci.GetName().Version + " " + sci.Location);
            var ca = typeof(Compilation).Assembly;
            lines.Add("Roslyn: " + ca.GetName().Version + " " + ca.Location);
            return lines;
        }
    }
}
