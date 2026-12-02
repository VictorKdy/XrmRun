# Non-assembly files in a Tool Library package (a .ps1, a .template)

Researched on 2026-12-02 for shipping `cli/xrmrun.ps1` and a scripts csproj template inside the XrmRun package, in `Plugins\XrmRun\cli\` ([XrmRun-spec.md](../../XrmRun-spec.md) §8.3, §13.5). Primary sources only: the XrmToolBox developer docs and the XrmToolBox source on GitHub (`master`, last commit to `ToolLibrary.cs` on 2026-09-30, `1fd775b`). Builds on [xrmtoolbox-plugin-development.md](xrmtoolbox-plugin-development.md) §3.3.

## Answer

**Accepted and installed.** Nothing in the publishing rules or in the Tool Library's installer refuses a file because of its type. Every package part under a `Plugins` folder is copied, sub-folders kept, so `lib\net48\Plugins\XrmRun\cli\xrmrun.ps1` lands at `<XrmToolBox>\Plugins\XrmRun\cli\xrmrun.ps1`. [verified]

## Evidence

1. **The publishing rules allow extra files in a sub-folder, and their own sample ships a non-assembly file.** The page "Deploy your plugin in plugins store" gives two rules for package content: a `Plugins` sub-folder holding the tool assembly, and "Only your assemblies (if you are using third party assemblies, please read this documentation)". The second rule is about third-party DLLs, not file types: the same page's sample nuspec ships a text file beside the DLLs. [verified]

   ```xml
   <file src="SweetestPlugin\bin\Release\ExtraFiles\AnotherFile.dll" target="lib\net452\Plugins\Extra" />
   <file src="SweetestPlugin\bin\Release\ExtraFiles\VeryImportantFile.txt" target="lib\net452\Plugins\Extra" />
   ```

   Source: https://www.xrmtoolbox.com/documentation/for-developers/deploy-your-plugin-in-plugins-store/

2. **The validation checklist has no rule on file types, scripts or executables.** Its package items are: an icon URL, a project URL, the tool library under a `Plugins` folder, and the tool version equal to the package version. [verified] Source: https://www.xrmtoolbox.com/documentation/for-developers/deploy-your-plugin-in-plugins-store/plugin-validation-check-list/

3. **The installer copies every part under `/plugins/`, whatever its extension.** `ToolLibrary.DownloadPackage` (the path a tool install or update takes, through `InstallOneToolUpdate`) opens the nupkg with `System.IO.Packaging` and, for each part, skips only those whose URI has no `/plugins/`; it keeps the path after `/Plugins/` and writes it under `Paths.PluginsPath`, creating the sub-folder. [verified]

   ```csharp
   if (part.Uri.ToString().ToLower().IndexOf("/plugins/") < 0) continue;
   var fileName = part.Uri.ToString().Split(new string[] { "/Plugins/", "/plugins/" }, StringSplitOptions.RemoveEmptyEntries).Last();
   destinationFile = Path.Combine(Paths.PluginsPath, fileName);
   ```

   When the package is already in the cache, `AddFilesToUpdate` walks the cached folder and its sub-folders with `Directory.GetFiles`, again with no filter. The files are then copied by `PerformInstallation` (`File.Copy(pu.Source, pu.Destination, true)`), or at the next start when a restart is needed. The only `.dll` filter in the file (`if (!part.Uri.ToString().EndsWith(".dll")) continue;`) is in `AddPackageToInstall`, used only for the connection controls update (`PrepareConnectionControlsUpdate`), not for tools. Source: https://github.com/MscrmTools/XrmToolBox/blob/master/XrmToolBox.ToolLibrary/ToolLibrary.cs (lines ~258-290, ~710-737, ~739-760).

4. **XrmToolBox's tool loader reads only DLLs, so the extra files are inert.** `PluginManagerExtended` scans the plugins folder with `Directory.EnumerateFiles(PluginPath, "*.dll")` and its sub-folders with `GetFiles("*.dll")`; a `.ps1` or `.template` file is never loaded. [verified] Source: https://github.com/MscrmTools/XrmToolBox/blob/master/XrmToolBox/PluginManagerExtended.cs (lines ~82-97, ~262).

## Notes for the package (P6-03)

- File names: keep them plain ASCII with no spaces. `System.IO.Packaging` part URIs are percent-encoded, and the installer splits the raw URI string, so a name with a space would install as `%20`. `xrmrun.ps1` and `XrmRun.Scripts.csproj.template` are safe. [inferred from the code above]
- NuGet itself treats `.ps1` files specially only under `tools\` (`init.ps1`, `install.ps1`); a `.ps1` under `lib\net48\Plugins\...` is a plain file. [inferred; standard NuGet behaviour]
- Uninstall: `PrepareUninstallPlugins` lists the tool's files by `Path.GetFileName`, so whether files in sub-folders are removed depends on the portal's file list; this applies to the private DLLs already shipped in `Plugins\XrmRun\` just as to `cli\`. [verified that the code drops the folder] Checked on 2026-12-02 in the test copy (`scripts/dev/check-package.ps1`, XrmToolBox 1.2026.9.78): `PerformUninstallation` writes `Deletion.xml` in `Paths.XrmToolBoxPath` (the root: `%APPDATA%\MscrmTools\XrmToolBox` or the `/overridepath` folder, not the exe folder), and at the next start `Program.RemovePlugins` deletes `<root>\<name>`, or else `<root>\Plugins\<name>`, with no recursive search and no folder removal. With the package's 13 files listed, only `Plugins\XrmRun.dll` went; `Plugins\XrmRun\` and its `cli\` stayed. [verified] Source: https://github.com/MscrmTools/XrmToolBox/blob/master/XrmToolBox/Program.cs (`RemovePlugins`), https://github.com/MscrmTools/XrmToolBox/blob/master/XrmToolBox.Extensibility/Paths.cs.
- Files written by the installer (`File.Create`, `File.Copy`) carry no "downloaded from the internet" mark. [inferred] (Since 2026-12-02 the CLI command XrmRun gives sets `-ExecutionPolicy RemoteSigned` for its own process, which refuses a marked unsigned script, and XrmRun removes the mark from its cli folder itself, for installs unzipped by hand.)
