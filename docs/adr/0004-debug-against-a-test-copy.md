# Develop and debug against a test copy of XrmToolBox with /overridepath

Development never touches the installed XrmToolBox or `%APPDATA%\MscrmTools`. The repo holds a git-ignored `.xtb\` folder with `app\` (a copy of the XrmToolBox binaries) and `root\` (the dev root passed as `/overridepath:`, with its own `Plugins\`, seeded from a copy of the user's own tools). A script creates and refreshes it.

Why: at start-up XrmToolBox unpacks `Plugins.zip` and moves, then deletes, any `Plugins` folder next to its exe, and it keeps connections and settings under the user profile. A separate copy and root cannot damage the real installation or leak connection data.

## Rules

- After a Debug build, a git-ignored `Directory.Build.targets` (copied from `Directory.Build.targets.example`) copies the plugin DLL and its portable PDB to `.xtb\root\Plugins\` and the private DLLs to `.xtb\root\Plugins\XrmRun\`.
- VS Code debugs with `"type": "clr"`: a launch configuration starting `.xtb\app\XrmToolBox.exe /overridepath:<root>` after a build task, and an attach configuration that asks which XrmToolBox process to attach to. A breakpoint in the tool's load code was hit with readable variables. XrmToolBox is AnyCPU, not 32-bit preferred, so it runs as a 64-bit process and the debugger supports it.
- The plugin targets net48 against XrmToolBoxPackage 1.2026.9.78 (the version of the installed XrmToolBox), with `PrivateAssets="all"` and `ExcludeAssets="runtime"` so no XrmToolBox or SDK DLL is copied.
- Bump `AssemblyVersion`, or delete `Plugins\manifest.json` in the dev root, when the export metadata changes: XrmToolBox caches it.
- Builds use the .NET SDK (`dotnet build`) with hand-written SDK-style projects; .NET Framework reference assemblies come from `Microsoft.NETFramework.ReferenceAssemblies`.
