// dotnet run --project spike/Harness   (compile path outside XrmToolBox: success, then a deliberate error)
using System;
using XrmRun.Spike;

static class Program
{
    static void Main()
    {
        Console.WriteLine("--- good script");
        foreach (var l in Compiler.CompileAndRun(Compiler.Sample)) Console.WriteLine(l);
        Console.WriteLine("--- script with errors");
        var bad = Compiler.Sample.Replace("int sum = 0;", "int sum = \"x\";\n        Missing();");
        foreach (var l in Compiler.CompileAndRun(bad)) Console.WriteLine(l);
    }
}
