# Compile scripts with Roslyn inside XrmToolBox, from a private subfolder

XrmRun compiles scripts in the XrmToolBox process with Microsoft.CodeAnalysis.CSharp 4.14.x. Roslyn and its dependencies live only in `Plugins\XrmRun\`, never at the top level of `Plugins`. An out-of-process compiler (`XrmRun.Compiler.exe`, a DLL handed back through a temp folder) was kept as a fallback and was not needed.

Why: tested next to Role Editor, Metadata Browser, SQL 4 CDS 10.6.0, Early Bound Generator (V1 and V2), FetchXML Builder and the `Greg.Xrm.*` tools, opening XrmRun first and last: no binding error, and `System.Collections.Immutable` and `System.Reflection.Metadata` 9.0.0.0 always load from `Plugins\XrmRun\`. Compile takes 4 to 9 s cold and 17 to 66 ms warm. The public tools keep their own copies in private subfolders; nothing at the top level clashes. A deliberately old `System.Collections.Immutable` 8.0.0 placed at the top level was also tried and XrmRun still loaded 9.0.0.0 from its own subfolder; that check stays in the self-test loop.

## Rules

- Ship in `Plugins\XrmRun\` only: Microsoft.CodeAnalysis, Microsoft.CodeAnalysis.CSharp, System.Collections.Immutable, System.Reflection.Metadata, System.Text.Encoding.CodePages (and AvalonEdit, see ADR-0002). Never System.Memory, System.Buffers, System.Runtime.CompilerServices.Unsafe, System.Threading.Tasks.Extensions or System.Numerics.Vectors: XrmToolBox provides them with binding redirects, and a copy at the top level would replace the version other tools rely on.
- XrmToolBox's own subfolder resolution is enough on its own, but the plugin still registers its own `AssemblyResolve` handler for `Plugins\XrmRun\`, in the static constructor of the plugin class, before any Roslyn type is touched. It costs nothing and protects against a change in XrmToolBox.
- A script that references the plugin assembly (`IScript`, `Ctx`) needs a second `AssemblyResolve` handler that returns the already loaded plugin assembly. Assemblies loaded from bytes (the compiled script) cannot find assemblies that MEF loaded, by name.
- Roslyn 5.x stays out until its `System.Collections.Immutable` reference can be resolved next to the version XrmToolBox ships.

## Consequences

Compiled script assemblies cannot be unloaded on .NET Framework; they are small, and the compile cache is keyed by hash. If a future XrmToolBox or tool breaks this layout, the fallback is the out-of-process compiler, at about one second more per compile.
