# XrmToolBox plugin development: research for XrmRun

Researched on 2026-11-30 for the XrmRun spike ([XrmRun-spec.md](../../XrmRun-spec.md) §14). Sources are primary only: the XrmToolBox developer docs, the XrmToolBox and MscrmTools.Xrm.Connection GitHub source (`master`), the nuget.org packages and their nuspecs and binaries, Microsoft Learn, and local inspection of the installed XrmToolBox and the CodeNow reference plugin.

Conventions:
- **[verified]** means read in the cited source. **[inferred]** means my conclusion from that source. **[unverified]** means I could not confirm it in a primary source, and the spike must test it.
- The GitHub source citations point at `master` as of 2026-11-30. The last push to the repo was 2026-09-30, and the installed build is 1.2026.9.78, so the source matches the installed build closely but not necessarily line for line.
- "Installed XTB" means `%USERPROFILE%\Downloads\XrmToolbox` (read-only inspection, nothing changed).

---

## 1. Target framework, package, base classes and contracts

### 1.1 Target framework and XrmToolBoxPackage version

- **Target: .NET Framework 4.8 (`net48`).** [verified]
  - XrmToolBoxPackage 1.2026.9.78 (latest, listed 2026-11-29) ships only `lib/net48/XrmToolBox.exe`, `XrmToolBox.Extensibility.dll` and `XrmToolBox.ToolLibrary.dll`. It declares `frameworkAssembly System.ComponentModel.Composition targetFramework=".NETFramework4.8"`. Sources: https://www.nuget.org/packages/XrmToolBoxPackage and https://api.nuget.org/v3-flatcontainer/xrmtoolboxpackage/1.2026.9.78/xrmtoolboxpackage.nuspec (nupkg listing inspected).
  - 1.2025.7.71 and 1.2025.10.74 are also `lib/net48`. The last `lib/net462` version is 1.2023.10.67. Source: the nupkgs at `https://api.nuget.org/v3-flatcontainer/xrmtoolboxpackage/<version>/xrmtoolboxpackage.<version>.nupkg`.
  - The XrmToolBox source projects say `<TargetFrameworkVersion>v4.8</TargetFrameworkVersion>`: https://github.com/MscrmTools/XrmToolBox/blob/master/XrmToolBox/XrmToolBox.csproj and https://github.com/MscrmTools/XrmToolBox/blob/master/XrmToolBox.Extensibility/XrmToolBox.Extensibility.csproj.
  - Installed XTB: `XrmToolBox.exe` and `XrmToolBox.Extensibility.dll` both carry `TargetFrameworkAttribute(".NETFramework,Version=v4.8")`, and `XrmToolBox.exe.config` has `<supportedRuntime version="v4.0" sku=".NETFramework,Version=v4.8" />` (local: `%USERPROFILE%\Downloads\XrmToolbox\XrmToolBox.exe.config`).
- **XrmToolBoxPackage version to reference: 1.2026.9.78**, matching the installed XTB (file version 1.2026.9.78). [verified] Its nuspec dependencies (all ">= x"): DockPanelSuite 3.0.6, DockPanelSuite.ThemeVS2015 3.0.6, jacobslusser.ScintillaNET 3.6.3, Newtonsoft.Json 13.0.1, Microsoft.CrmSdk.CoreAssemblies 9.0.2.59, MscrmTools.Xrm.Connection 1.2025.7.63, Microsoft.Web.WebView2 1.0.3351.48, Microsoft.Extensions.AI 9.7.1, Microsoft.Toolkit.Uwp.Notifications 7.1.3 (same nuspec URL).
  - Referencing an older package (for example 1.2025.7.71) lets the plugin run on older XTB builds. The Tool Library compares the nuspec `XrmToolBox` dependency with the running XTB version (§3.4). [inferred]
- The docs pages themselves never state a framework version. The project-template page says the VSIX "is only compatible with Visual Studio 2017", while its steps mention 2017/2019/2022 (https://www.xrmtoolbox.com/documentation/for-developers/install-xrmtoolbox-plugin-project-template/). The spec's hand-written SDK-style project is therefore the right call; the template adds nothing a csproj can't express.

### 1.2 Plugin class, export attributes and metadata

Source: https://www.xrmtoolbox.com/documentation/for-developers/create-your-own-plugin-for-xrmtoolbox/ and https://github.com/MscrmTools/XrmToolBox/blob/master/XrmToolBox.Extensibility/Interfaces/IPluginMetadata.cs. [verified]

- The plugin class derives from `PluginBase` (abstract, implements `IXrmToolBoxPlugin`) and overrides `public override IXrmToolBoxPluginControl GetControl()`. `PluginBase` also exposes `GetVersion()` (the assembly version), `GetCompany()` and a virtual `GetId()` (https://github.com/MscrmTools/XrmToolBox/blob/master/XrmToolBox.Extensibility/PluginBase.cs).
- It is exported through MEF: `[Export(typeof(IXrmToolBoxPlugin))]` plus `ExportMetadata` with these keys, which are exactly the `IPluginMetadata` members:
  - `Name`: the name shown in the tool list. It is also the value that `/plugin:"..."` matches.
  - `Description`
  - `SmallImageBase64`: 32 px wide.
  - `BigImageBase64`: 80 px wide.
  - `BackgroundColor`, `PrimaryFontColor`, `SecondaryFontColor`
- Author and version come from `AssemblyCompany` and `AssemblyVersion` ("Update version number and author (company attribute) in AssemblyInfo.cs").
- The control's designer sets `PluginIcon` and `TabIcon` (the docs say `TrayIcon`; the source property is `TabIcon`, see https://github.com/MscrmTools/XrmToolBox/blob/master/XrmToolBox.Extensibility/PluginControlBase.cs).
- `IPluginMetadataExt` adds the fields XTB fills itself (`Categories`, `Company`, `Version`, `Interfaces`, `AssemblyFilename`, and so on) in its cached manifest: https://github.com/MscrmTools/XrmToolBox/blob/master/XrmToolBox.Extensibility/Interfaces/IPluginMetadataExt.cs.

### 1.3 `PluginControlBase`

Docs: https://www.xrmtoolbox.com/documentation/for-developers/plugincontrolbase-base-class/. Source: https://github.com/MscrmTools/XrmToolBox/blob/master/XrmToolBox.Extensibility/PluginControlBase.cs. [verified]

- It is a WinForms `UserControl` that implements `IXrmToolBoxPluginControl` and `IWorkerHost`.
- **Connection members**
  - `IOrganizationService Service { get; private set; }` and `ConnectionDetail ConnectionDetail`.
  - Override `UpdateConnection(IOrganizationService newService, ConnectionDetail detail, string actionName, object parameter)` and call `base`, which sets `Service`, sets `ConnectionDetail` and raises `ConnectionUpdated`.
  - `ExecuteMethod(Action)` and `ExecuteMethod<T>(Action<T>, T)` prompt for a connection first if there is none.
- **The `Service` instance is shared.** XTB passes `connectionDetail.GetCrmServiceClient()`, the `CrmServiceClient` cached in the `ConnectionDetail` (https://github.com/MscrmTools/XrmToolBox/blob/master/XrmToolBox/New/NewForm.cs around line 770). `GetCrmServiceClient(false)` returns the cached `crmSvc` (https://github.com/MscrmTools/MscrmTools.Xrm.Connection/blob/master/McTools.Xrm.Connection/ConnectionDetail.cs around line 560). [verified] So mutating `CallerId` or `BypassPluginExecution` on that instance would affect every other tool open on the same connection. [inferred]
- **`WorkAsync`**
  - It wraps `BackgroundWorker`: `Work` runs on a worker thread and `PostWorkCallBack` runs on the UI thread.
  - Documented fields: `Message`, `Work`, `ProgressChanged`, `PostWorkCallBack`, `AsyncArgument`, `MessageWidth`, `MessageHeight`. Overloads take lambdas, an `enableCancellation` flag and a `progressChanged` callback. `CancelWorker()` and `SetWorkingMessage(message, width, height)` also exist.
- **Logging**: `LogInfo`, `LogWarning`, `LogError` and `LogVerbose(string message, params object[] args)`, plus `OpenLogFile()` and `LogFilePath`.
- **Notifications**
  - `ShowInfoNotification`, `ShowWarningNotification` and `ShowErrorNotification(string message, Uri moreInfoUri, int height = 32)`, and `HideNotification()`.
  - The newer `Notification` control (`NotificationType`, `NotificationAction`, link and button) needs XTB 1.2025.10.74 or later: https://www.xrmtoolbox.com/documentation/for-developers/Use-Notifications/.
- **Errors**: `ShowErrorDialog(Exception, heading, extrainfo, allownewissue)`. It offers to open a GitHub issue if the tool implements `IGitHubPlugin`.
- **Closing**
  - `CloseTool()` closes the tool.
  - `virtual ClosingPlugin(PluginCloseInfo info)`: set `info.Cancel = true` to refuse the close. That covers spec §8.5, refusing to close a tab while a run is in progress.
- **Toasts**: `PluginControlId` (Guid), `ToolName`, and `HandleToastActivation(...)` for Windows toasts (XTB 1.2025.10.74 or later): https://www.xrmtoolbox.com/documentation/for-developers/Use-Windows-Toast-Notification/.

### 1.4 Multiple connections: `MultipleConnectionsPluginControlBase`

Docs: https://www.xrmtoolbox.com/documentation/for-developers/multipleconnectionsplugincontrolbase-base-class/. Source: https://github.com/MscrmTools/XrmToolBox/blob/master/XrmToolBox.Extensibility/MultipleConnectionsPluginControlBase.cs. [verified]

- The class is abstract and derives from `PluginControlBase`.
- `ObservableCollection<ConnectionDetail> AdditionalConnectionDetails`. These connections are scoped to the tool and not visible to other tools.
- `protected void AddAdditionalOrganization()` raises a connection request with `ActionName = "AdditionalOrganization"`. XTB shows its Connect dialog, and `UpdateConnection` adds the detail to the collection (de-duplicated by `ConnectionId`). Only one organisation is added per call.
- `protected void RemoveAdditionalOrganization(ConnectionDetail)`, and `protected abstract void ConnectionDetailsUpdated(NotifyCollectionChangedEventArgs e)`, which is called on every add or remove.
- The docs sample calls `detail.GetCrmServiceClient()` for each additional connection.
- Additional connections arrive without an `IOrganizationService`. The plugin gets one through `ConnectionDetail.GetCrmServiceClient()`, which is cached per detail. [verified in the source above]
- The class carries a `TypeDescriptionProvider` so that the WinForms designer can open abstract subclasses. This doesn't matter for a layout-in-code UI.

### 1.5 Interfaces

Docs: https://www.xrmtoolbox.com/documentation/for-developers/interfaces/. Public types listed from the installed `XrmToolBox.Extensibility.dll` 1.2026.9.78 (metadata read locally). [verified]

| Interface | Implement on | Members / effect |
|---|---|---|
| `IGitHubPlugin` | control | `RepositoryName`, `UserName`: adds an Issues menu, and lets `ShowErrorDialog` offer issue creation. |
| `IHelpPlugin` | control | `HelpUrl`. |
| `IPayPalPlugin` | control and/or plugin | `DonationDescription`, `EmailAccount`. |
| `INoConnectionRequired` | plugin (`PluginBase`) | Marker: the tool opens without asking for a connection (https://github.com/MscrmTools/XrmToolBox/blob/master/XrmToolBox.Extensibility/Interfaces/INoConnectionRequired.cs). |
| `IMessageBusHost` | control | `event EventHandler<MessageBusEventArgs> OnOutgoingMessage; void OnIncomingMessage(MessageBusEventArgs)` (https://github.com/MscrmTools/XrmToolBox/blob/master/XrmToolBox.Extensibility/Interfaces/IMessageBusHost.cs). It also receives the `/data:"..."` of the `xrmtoolbox:` URL protocol (https://www.xrmtoolbox.com/documentation/for-developers/implement-application-protocol/). |
| `IStatusBarMessenger` | control | `SendMessageToStatusBar` event (progress and/or text). |
| `IShortcutReceiver` | control | `ReceiveKeyDownShortcut`, `ReceiveKeyPressShortcut`, `ReceiveKeyUpShortcut`, `ReceivePreviewKeyDownShortcut`, `ReceiveShortcut`. |
| `IAboutPlugin`, `ISettingsPlugin` | control | `ShowAboutDialog()`, `ShowSettings()`. |
| `IDuplicatableTool` | control | `DuplicateRequested`, `GetState()`, `ApplyState(object)`. |
| `IPrivatePlugin` | control | No Application Insights telemetry on open. |
| `ICompanion` | control | Docked side panel (`GetPosition()`). |
| `INoHighlightingPlugin` | control | **Not in the docs.** In the source, XTB skips its own environment-highlight bar for a control that implements it (https://github.com/MscrmTools/XrmToolBox/blob/master/XrmToolBox/New/PluginForm.cs lines ~185, ~270, ~289). [verified in source] |

Also present but undocumented: `IEarlyBoundProxy`, `IConnectionControlUpdateSettings`, `IToolLibrary*`, `IWorkerHost`.

### 1.6 Settings: `SettingsManager`

Docs: https://www.xrmtoolbox.com/documentation/for-developers/add-a-settings-file/. Source: https://github.com/MscrmTools/XrmToolBox/blob/master/XrmToolBox.Extensibility/SettingsManager.cs. [verified]

- `SettingsManager.Instance.Save(Type pluginType, object settings, string name = null)` and `bool TryLoad<T>(Type pluginType, out T settings, string name = null)`.
- **Format: XML, through `XmlSerializerHelper`.** "The class must be serializable in XML", so `Dictionary<,>` and interfaces can't be used.
- **File name**: `<Settings folder>\<assembly simple name>[_<name>].xml`, with invalid characters replaced by `_`. The Settings folder is `Paths.SettingsPath` = `<root>\Settings`, where root is `%APPDATA%\MscrmTools\XrmToolBox` or the `/overridepath` root (§2.1).
- Per connection: the docs use `name = ConnectionDetail.ConnectionId.ToString()`.
  - **Caution**: `ConnectionDetail.Clone()` assigns `ConnectionId = Guid.NewGuid()` (https://github.com/MscrmTools/MscrmTools.Xrm.Connection/blob/master/McTools.Xrm.Connection/ConnectionDetail.cs line ~1112). Key Layer A settings by the id of the detail XTB handed over, never by a clone's id. [verified]
  - All files go to one flat folder. One file per connection id is fine.

### 1.7 Logging: `LogManager`

Docs: https://www.xrmtoolbox.com/documentation/for-developers/implement-logs/. Source: https://github.com/MscrmTools/XrmToolBox/blob/master/XrmToolBox.Extensibility/LogManager.cs. [verified]

- `new LogManager(typeof(MyPlugin), ConnectionDetail /* optional */)`.
- Methods: `LogInfo`, `LogWarning` and `LogError(string, params object[])`, plus `DeleteLog`, `OpenLog`, `OpenLogFolder` and `SetConnection`.
- File: `Paths.LogsPath\<assembly simple name>.log`, where `Paths.LogsPath` = `<root>\Logs`.
- This is XTB's diagnostic log. The spec's per-run log and `run.json` are separate and stay in the repo run folder.

### 1.8 Other XTB behaviour relevant to XrmRun

- **No early-bound entities.**
  - The docs warn: "Do not use Early Bound Entities … will make a conflict with other tools and make XrmToolBox unable to connect to any organization" (create-your-own-plugin page).
  - At start-up XTB warns about any loaded non-`Microsoft.*` assembly carrying `ProxyTypesAssemblyAttribute` (`CheckForEarlyBoundEntities`, https://github.com/MscrmTools/XrmToolBox/blob/master/XrmToolBox/New/NewForm.cs line ~165). [verified]
  - Compiled scripts are loaded into the XTB process, so a script must never carry `[assembly: ProxyTypesAssembly]`. [inferred]
- **Environment highlighting.**
  - `ConnectionDetail.EnvironmentHighlightingInfo` (`Color`, `TextColor`, `Text`) and `IsEnvironmentHighlightSet` (ConnectionDetail.cs lines ~238, ~278, ~1645). [verified]
  - XTB draws a highlight bar for the tool's main connection unless the control implements `INoHighlightingPlugin` (§1.5).
  - XrmRun retargets each tab to its own connection, so it should implement `INoHighlightingPlugin` and draw its own per-tab bar (spec §10.7). The XTB colour can seed the tag colour. [inferred]
- **Keyboard.**
  - The main form has `KeyPreview = true` and reserves **Ctrl+Shift+C** (Connect) before forwarding keys to an `IShortcutReceiver` control (https://github.com/MscrmTools/XrmToolBox/blob/master/XrmToolBox/New/NewForm.cs lines ~2152-2185; `NewForm.Designer.cs` line ~946). [verified]
  - Do not bind Ctrl+Shift+C in the editor.
- **IT restrictions.** `HKCU`/`HKLM\SOFTWARE\MscrmTools\XrmToolBox` can disable XTB or restrict `AllowedPlugins` (https://github.com/MscrmTools/XrmToolBox/blob/master/XrmToolBox.Extensibility/ITSecurityChecker.cs). [verified] This is not a concern on a personal PC.
- **Thread pool.** XTB calls `ThreadPool.SetMinThreads(100, 100)` at start-up (https://github.com/MscrmTools/XrmToolBox/blob/master/XrmToolBox/Program.cs, `OptimizeConnectionSettings`). [verified]
- **Validation checklist** (Tool Library, §3.3): the tool must open without a connection, prompt for one when a control needs it, resize with the window, and run long operations asynchronously.

---

## 2. Deploying, command-line switches and debugging

### 2.1 Where plugins live

Source: https://github.com/MscrmTools/XrmToolBox/blob/master/XrmToolBox.Extensibility/Paths.cs and https://github.com/MscrmTools/XrmToolBox/blob/master/XrmToolBox/Program.cs. [verified]

- **Root folder**: `%APPDATA%\MscrmTools\XrmToolBox`, unless `/overridepath:<folder>` is given. The folder must already exist: `OverrideRootPath` throws `DirectoryNotFoundException` otherwise.
- **Folders under the root**: `Plugins`, `Settings`, `Logs` and `Connections` (the connection list is `Connections\MscrmTools.ConnectionsList.xml`, https://github.com/MscrmTools/XrmToolBox/blob/master/XrmToolBox/New/NewForm.cs line ~1256).
- **A `Plugins` folder next to `XrmToolBox.exe` is not a plugin folder.**
  - At start-up, if `<exe dir>\Plugins` exists and differs from `Paths.PluginsPath`, XTB copies its files into `Paths.PluginsPath` and then **deletes `<exe dir>\Plugins`** (`InitializePluginsFolder`).
  - It then extracts `<exe dir>\Plugins.zip` into the plugins path (only replacing DLLs with a newer file version) and **deletes `Plugins.zip`**.
- **Installed XTB right now** [verified locally]:
  - There is no `Plugins` folder next to the exe.
  - `Plugins.zip` (12 MB, 42 bundled MscrmTools tools, all flat DLLs) is still present, so XTB has never been started from this folder.
  - `%APPDATA%\MscrmTools\XrmToolBox` does not exist yet.
  - The first start will create it and consume `Plugins.zip`.
- **Discovery.**
  - MEF `DirectoryCatalog(Paths.PluginsPath)` scans the top-level `*.dll` of `Plugins` only. A `FileSystemWatcher` on `*.dll` raises "plugins list updated".
  - A cached `Plugins\manifest.json` holds the plugin metadata. A rescan happens only when the count of DLLs, their names or their **assembly versions** change (`RescanIfRequired`, https://github.com/MscrmTools/XrmToolBox/blob/master/XrmToolBox/PluginManagerExtended.cs).
  - Consequence: when a rebuild changes `ExportMetadata` without bumping `AssemblyVersion`, XTB keeps showing stale metadata until `manifest.json` is deleted or the version changes. [inferred from the source]
- **Deploying = copying `XrmRun.dll` (+ PDB + private dependencies) into `<root>\Plugins`**, as CodeNow's `deploy.bat` does with `xcopy ... %APPDATA%\MscrmTools\XrmToolBox\Plugins /y` (`example/TreeCat.XrmToolBox-master/deploy.bat`, a git-ignored reference copy).

### 2.2 Command-line switches

Docs: https://www.xrmtoolbox.com/documentation/for-developers/debug/ and https://www.xrmtoolbox.com/documentation/for-developers/implement-application-protocol/. Source: `Program.Main` and `NewForm` constructor. [verified]

| Switch | Effect | Parsing detail (source) |
|---|---|---|
| `/overridepath:<folder>` | Root for Plugins/Settings/Logs/Connections instead of AppData. | `arg.ToLower().StartsWith("/overridepath:")`, value trimmed of spaces and quotes; folder must exist (`Program.cs`). |
| `/connection:"<name>"` | Connects at start-up to the connection with that exact `ConnectionName`. | `arg.StartsWith("/connection:")` (case-sensitive key), exact name match in the connection list **of the current root** (`NewForm.cs` ~150, ~450). |
| `/plugin:"<name>"` | Opens the tool whose `ExportMetadata("Name")` matches. | Same parsing as `/connection`. |
| `xrmtoolbox:<url-encoded switches>` | URL protocol; supports `/plugin`, `/connection`, `/data` (passed to `IMessageBusHost.OnIncomingMessage`). | Regex `\/([a-zA-Z]*)\:\"(.*?)\"` on the decoded argument. |

- If "Remember session" is on, the last connection and tool are restored when no switch overrides them (`NewForm.cs` ~101-113). [verified]
- **With `/overridepath`, the connection list is the one under the override root**, so `/connection:"Contoso Dev"` only works once that connection exists there. [inferred from `Paths.ConnectionsPath`]

### 2.3 Debugging (attach vs launch)

- **XTB docs** (https://www.xrmtoolbox.com/documentation/for-developers/debug/):
  - Use a post-build event that creates `Plugins` in the output folder and moves the DLL there.
  - Set "Start external program" to an `XrmToolBox.exe` and pass `/overridepath:.` (the build folder becomes the root), `/connection:"[Connection Name]"` and `/plugin:"[Plugin Name]"`.
  - The docs describe launch only; they say nothing about attaching. [verified]
- **VS Code C# extension**: "supports limited full .NET framework debugging. It can only debug 64-bit applications with portable PDBs. … change the configuration type in launch.json to be `clr` … program should be pointing at the exe" (https://github.com/dotnet/vscode-csharp/blob/main/docs/debugger/Desktop-.NET-Framework.md). [verified]
- **Is XTB 64-bit?** The installed `XrmToolBox.exe` PE header reads `Machine=I386, PE32, CorFlags=ILOnly`, without the 32BITREQUIRED or 32BITPREFERRED flags. That makes it AnyCPU with `Prefer32Bit=false` (the source csproj confirms `<Prefer32Bit>false</Prefer32Bit>`), so it **runs as a 64-bit process on x64 Windows** and the `clr` debugger can debug it. [verified locally + source] Bundled native files: `runtimes\win-x64|x86|arm64\native\WebView2Loader.dll`.
- **Requirement on our side**: emit portable PDBs. SDK-style projects default to `DebugType=portable`. Copy the `.pdb` next to the DLL in `Plugins`.
- **Attach**: the `clr` type supports `"request": "attach"` with `processId`. The doc above only gives a launch example; attaching to XTB is the same 64-bit desktop CLR. [unverified, spike item 3]

---

## 3. Dependencies in the shared Plugins folder, packaging, Tool Library

### 3.1 What the docs say about third-party assemblies

https://www.xrmtoolbox.com/documentation/for-developers/create-your-own-plugin-for-xrmtoolbox/#thirdparty [verified]:
- There is no restriction on third-party libraries.
- There are two ways to avoid version conflicts with other tools: **merge** them into the tool assembly (ILMerge, `MSBuild.ILMerge.Task`), or use the template's **`AssemblyResolveEventHandler` "to load DLLs from a folder named after the plugin"**.
- Merging is unnecessary for assemblies XTB already ships (the Dataverse SDK, DockPanelSuite, and so on).

### 3.2 What the XTB loader actually does

https://github.com/MscrmTools/XrmToolBox/blob/master/XrmToolBox/PluginManagerExtended.cs and `Program.cs`. [verified]

1. **Top level of `Plugins`.**
   - Every `*.dll` is fed to MEF `DirectoryCatalog`, so it is loaded (LoadFrom context) and reflected for exports.
   - Two tools that ship the same file name at different versions overwrite each other: one folder can hold only one `System.Collections.Immutable.dll`.
   - The Tool Library comment says "a new plugin shares files with other plugin(s) already installed" requires a restart, so shared top-level files are expected and overwritten (https://github.com/MscrmTools/XrmToolBox/blob/master/XrmToolBox.ToolLibrary/ToolLibrary.cs ~line 280).
2. **Sub-folders of `Plugins` are supported by XTB itself.**
   - `PluginManagerExtended` registers `AppDomain.CurrentDomain.AssemblyResolve += LookupAssembly`. On a failed bind, it indexes `Plugins\<any subfolder>\*.dll` (one level deep) by `Assembly.ReflectionOnlyLoadFrom(file).FullName`.
   - It returns `Assembly.LoadFrom(path)` **only on an exact full-name match** (name + version + culture + public key token).
   - The DLLs in sub-folders are not scanned by MEF.
3. **XTB's own redirects.**
   - `Program.RedirectAssembly(...)` adds version-agnostic resolve handlers for Newtonsoft.Json, McTools.Xrm.Connection(.WinForms), XrmToolBox.Extensibility, XrmToolBox.ToolLibrary, Microsoft.Xrm.Sdk(.Workflow), Microsoft.Crm.Sdk.Proxy, Microsoft.Xrm.Tooling.*, ADAL, DockPanelSuite, ScintillaNET, WebView2 and Toolkit.Uwp.Notifications.
   - Plugins built against older versions of these still load.
4. **`XrmToolBox.exe.config` binding redirects** (installed, local) apply to every bind in the process:

   | Assembly | Redirect `0.0.0.0-x` → | Shipped file (assembly version / file version) |
   |---|---|---|
   | Newtonsoft.Json | 13.0.0.0 | 13.0.0.0 / 13.0.3 |
   | System.Memory | 4.0.5.0 | 4.0.5.0 / 4.600.325 (pkg 4.6.3) |
   | System.Buffers | 4.0.5.0 | 4.0.5.0 / 4.600.125 (pkg 4.6.1) |
   | System.Runtime.CompilerServices.Unsafe | 6.0.3.0 | 6.0.3.0 / 6.100.225 (pkg 6.1.2) |
   | System.Numerics.Vectors | 4.1.6.0 | 4.1.6.0 / 4.600.125 (pkg 4.6.1) |
   | System.Threading.Tasks.Extensions | 4.2.4.0 | 4.2.4.0 / 4.600.325 (pkg 4.6.3) |
   | System.ValueTuple | 4.0.0.0 | 4.0.2.0 (file 4.8.3761) |
   | System.Text.Json, System.Text.Encodings.Web, System.Threading.Channels, System.Diagnostics.DiagnosticSource, Microsoft.Bcl.AsyncInterfaces, Microsoft.Extensions.* | 9.0.0.7 | 9.0.0.7 |
   | Microsoft.Xrm.Sdk / Crm.Sdk.Proxy | 9.0.0.0 | 9.0.0.0 / 9.2.49 |
   | others | Microsoft.Xrm.Tooling.Connector, ADAL, McTools.Xrm.Connection, Microsoft.Web.XmlTransform, System.Security.Cryptography.*, NuGet.*, System.ClientModel, System.Memory.Data | |

   - The config also sets `<loadFromRemoteSources enabled="true" />`.
   - **There is no redirect for System.Collections.Immutable, System.Reflection.Metadata, System.Text.Encoding.CodePages or Microsoft.CodeAnalysis\***, and **XTB doesn't ship those files**.
   - Also shipped: ScintillaNET 3.6.3, Microsoft.Web.WebView2.Core/WinForms/Wpf 1.0.3351.48, WeifenLuo DockPanelSuite 3.0.6, Microsoft.Extensions.AI 9.7.0, Microsoft.Xrm.Tooling.Connector 4.0.0.188, ADAL 5.3.0.0, System.ServiceModel.* 8.1.2.0 (local: `%USERPROFILE%\Downloads\XrmToolbox\*.dll`).
5. **A plugin's own `app.config` binding redirects are ignored.** Only the host exe's config applies. CodeNow's `app.config` redirects are dead weight inside XTB. [inferred; standard .NET Framework behaviour, see https://learn.microsoft.com/en-us/dotnet/framework/configure-apps/redirect-assembly-versions] Any extra redirection must be done in code with an `AssemblyResolve` handler.

### 3.3 NuGet package and Tool Library requirements

https://www.xrmtoolbox.com/documentation/for-developers/deploy-your-plugin-in-plugins-store/ and its checklist https://www.xrmtoolbox.com/documentation/for-developers/deploy-your-plugin-in-plugins-store/plugin-validation-check-list/. [verified]

- **Publish to nuget.org.** Then register the package id at the XTB portal (`/plugins/new/`); an administrator validates it within a few days. Since 2018-03-27 only validated tools are listed.
- **Required nuspec fields**
  - `iconUrl` (refused without it; must be your own icon, not the XTB logo).
  - `projectUrl`.
  - `version` **equal to the tool assembly version**; otherwise the tool always shows an update.
  - `tags` must include `XrmToolBox`. Also give `title`, `authors`, `description`/`summary` and `releaseNotes`.
- **Dependency**: `<dependency id="XrmToolBox" version="<min XTB version>" />`, **not** `XrmToolBoxPackage` ("this is not the dependency that is expected").
- **Layout**
  - The tool DLL goes under a `Plugins` folder, for example `lib\net452\Plugins\Contoso.X.dll`.
  - Extra files may go in a sub-folder, for example `lib\net452\Plugins\Extra\AnotherFile.dll`.
  - "Only your assemblies" (third-party assemblies: see §3.1).
- **What the Tool Library really installs** (https://github.com/MscrmTools/XrmToolBox/blob/master/XrmToolBox.ToolLibrary/ToolLibrary.cs ~lines 255-290). [verified]
  - It takes every package part whose URI contains `/plugins/`, whatever the `lib\<tfm>` folder.
  - It keeps the path after `/Plugins/`, **sub-folders included**, and writes it under `Paths.PluginsPath`.
  - So `lib\net48\Plugins\XrmRun\Microsoft.CodeAnalysis.dll` installs to `Plugins\XrmRun\Microsoft.CodeAnalysis.dll`.
- **Compatibility**: the nuspec `XrmToolBox` dependency version becomes `MinimalXrmToolBoxVersion`. The tool is "Compatible" if it lies between 1.2015.12.20 and the running XTB version; otherwise it is flagged "RequireNewVersionOfXtb" (`IsPluginDependencyCompatible`, same file ~line 835). [verified]
- **Features that need a minimum XTB**: the Notification link/button and Windows toasts need 1.2025.10.74, and the docs say to declare it as the nuspec dependency.
- **Reference nuspec** (CodeNow, `example/TreeCat.XrmToolBox-master/TreeCat.XrmToolBox.CodeNow/NuGetPackage/TreeCat.XrmToolBox.CodeNow.1.0.3.0.nuspec`):
  - It ships the DLL under both `lib\net452\Plugins` and `lib\net461\Plugins`.
  - It declares `XrmToolBoxPackage` as the dependency, which the current docs say is wrong.
  - It has no `iconUrl` (the current checklist refuses that).
- **nuget.org trusted publishing (OIDC)** exists for GitHub Actions (https://learn.microsoft.com/en-us/nuget/nuget-org/trusted-publishing). [verified]
  - Policy on nuget.org: owner, repo, workflow file name.
  - Job permission: `id-token: write`.
  - Step: `NuGet/login@v1` with `user:`, then `dotnet nuget push --api-key ${{steps.login.outputs.NUGET_API_KEY}}`.
  - The temporary key lasts 1 hour. A policy on a private repo is only "temporarily active" for 7 days until the first publish.

---

## 4. Roslyn on .NET Framework and conflicts with XTB

### 4.1 Which Microsoft.CodeAnalysis.CSharp runs on net48

- Every stable version checked (4.8.0, 4.11.0, 4.14.0, 5.0.0, up to the latest **5.12.0**) ships `lib/netstandard2.0`. That build is what a `net48` project consumes (netstandard2.0 works on .NET Framework 4.6.1+; 4.7.2+ is the comfortable minimum, and XTB is 4.8). Source: https://api.nuget.org/v3-flatcontainer/microsoft.codeanalysis.csharp/index.json and each nuspec. [verified]
- Its .NETStandard2.0 dependency group (CSharp + Common), read from the nuspecs and from the actual assembly references in the DLLs (metadata read locally):

| Roslyn | System.Collections.Immutable | System.Reflection.Metadata | System.Text.Encoding.CodePages | System.Memory | Unsafe | Buffers | TTE | Vectors |
|---|---|---|---|---|---|---|---|---|
| 4.14.0 nuspec | 9.0.0 | 9.0.0 | 7.0.0 | 4.5.5 | 6.0.0 | 4.5.1 | 4.5.4 | 4.5.0 |
| 4.14.0 DLL refs | **9.0.0.0** | **9.0.0.0** | 7.0.0.0 | 4.0.1.2 | 6.0.0.0 | 4.0.2.0 | 4.2.0.1 | — |
| 5.12.0 nuspec | 10.0.10 | 10.0.10 | 8.0.0 | 4.6.3 | 6.1.2 | 4.6.1 | 4.6.3 | 4.6.1 |
| 5.12.0 DLL refs | **10.0.0.0** | **10.0.0.0** | 8.0.0.0 | 4.0.2.0 | 6.0.0.0 | 4.0.2.0 | 4.2.1.0 | — |

### 4.2 Conflict analysis against the installed XTB

- **System.Memory, System.Buffers, System.Runtime.CompilerServices.Unsafe, System.Threading.Tasks.Extensions, System.Numerics.Vectors**: XTB ships newer files and the exe.config redirects `0.0.0.0-<shipped>` to them. Roslyn's older references bind to XTB's copies. **Do not ship these.** [verified + inferred]
- **System.Collections.Immutable, System.Reflection.Metadata, System.Text.Encoding.CodePages, Microsoft.CodeAnalysis, Microsoft.CodeAnalysis.CSharp**: XTB doesn't ship them and has no redirect, so XrmRun must ship them, and **the referenced versions must match exactly**.
- **Roslyn 4.14.0 is self-consistent on .NET Framework.** [verified]
  - System.Collections.Immutable 9.0.0 has assembly version 9.0.0.0, and System.Reflection.Metadata 9.0.0 has 9.0.0.0 (it references SCI 9.0.0.0).
  - These are exactly what Microsoft.CodeAnalysis 4.14.0.0 references.
  - Their own references to System.Memory 4.0.1.2, Buffers 4.0.3.0 and Unsafe 6.0.0.0 are covered by XTB's redirects.
- **Roslyn 5.12.0 is not self-consistent without extra code.** [verified]
  - Microsoft.CodeAnalysis 5.12.0.0 references System.Collections.Immutable **10.0.0.0** and System.Reflection.Metadata **10.0.0.0**.
  - The packages its nuspec requires (10.0.10) carry assembly version **10.0.0.10**. .NET 10 servicing packages bump the assembly revision: SCI 10.0.0 → 10.0.0.0, 10.0.1 → 10.0.0.1, 10.0.10 → 10.0.0.10.
  - On .NET Framework, without a binding redirect (which a plugin can't add) the bind fails. XTB's subfolder resolver needs an exact full-name match, so it fails too.
  - Using 5.x needs XrmRun's own version-tolerant `AssemblyResolve` handler, or pinning SCI/SRM 10.0.0 against NuGet's downgrade warning.
- **The other tools in the Plugins folder are the real risk.**
  - Any tool that drops a different `System.Collections.Immutable.dll`, `System.Reflection.Metadata.dll` or `Microsoft.CodeAnalysis*.dll` at the top level of `Plugins` overwrites ours, or ours overwrites theirs.
  - Once one version is loaded in the AppDomain under that identity, a second version can only be loaded from another path through `AssemblyResolve`.
  - I could not check which Tool Library tools ship these files (that would mean installing them). [unverified, spike item 1 with "3 popular tools"]
- **Recommendation**
  - Put Roslyn and its four non-shared dependencies in **`Plugins\XrmRun\`** (a private sub-folder). XTB's own `LookupAssembly` finds them by exact name, and the Tool Library installs sub-folders.
  - Keep only `XrmRun.dll` (and AvalonEdit, or merge AvalonEdit too) at the top level.
  - Add a small `AssemblyResolve` handler in XrmRun that resolves its own folder's DLLs by simple name. That is the pattern the XTB docs recommend in §3.1, and it makes the plugin robust to patch-version drift.
  - Start the spike with **Roslyn 4.14.0** (C# 13, consistent references). Try 5.x (C# 14) only if a C# 14 feature is wanted.

### 4.3 Compiling inside XTB: notes for the spike

These come from general Roslyn and .NET Framework knowledge, not from the XTB sources. [unverified, spike must confirm]
- Metadata references: `typeof(object).Assembly.Location` and the other loaded framework assemblies, `netstandard.dll` (the .NET Framework 4.7.1+ facade in `%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\` is needed because `XrmRun.Abstractions` is netstandard2.0), `Microsoft.Xrm.Sdk.dll` and `Microsoft.Crm.Sdk.Proxy.dll` from the XTB folder, and `XrmRun.Abstractions.dll`.
- Load the emitted bytes with `Assembly.Load(byte[])`. Assemblies never unload on .NET Framework, as spec §16 notes.
- CodeNow does **not** use Roslyn. It uses `Microsoft.CSharp.CSharpCodeProvider` (CodeDom, the C# 5 compiler in the .NET Framework) with `CompilerParameters.ReferencedAssemblies` (`example/TreeCat.XrmToolBox-master/TreeCat.XrmToolBox.CodeNow/Common.cs` lines 89-151). It gives no evidence about Roslyn in XTB.

---

## 5. Dataverse bypass parameters

Sources:
- https://learn.microsoft.com/en-us/power-apps/developer/data-platform/bypass-custom-business-logic (ms.date 2026-10-26)
- https://learn.microsoft.com/en-us/power-apps/developer/data-platform/bypass-power-automate-flows (ms.date 2026-02-11)
- https://learn.microsoft.com/en-us/power-apps/developer/data-platform/optional-parameters (ms.date 2026-11-16)

All [verified].

| Optional parameter | SDK value | Web API header | Privilege | Effect |
|---|---|---|---|---|
| `BypassBusinessLogicExecution` | string `"CustomSync"`, `"CustomAsync"` or `"CustomSync,CustomAsync"` | `MSCRM.BypassBusinessLogicExecution` | `prvBypassCustomBusinessLogic` (id `0ea552b0-a491-4470-9a1b-82068deccf66`) | Bypasses custom sync and/or async plug-ins and workflows. It does **not** bypass Microsoft-published plug-ins and workflows, nor Power Automate flows. |
| `BypassBusinessLogicExecutionStepIds` | comma-separated step GUIDs | `MSCRM.BypassBusinessLogicExecutionStepIds` | `prvBypassCustomBusinessLogic` | Only those steps. Default limit 3 (`BypassBusinessLogicExecutionStepIdsLimit` in OrgDbOrgSettings), 10 at most recommended. |
| `BypassCustomPluginExecution` | `true` | `MSCRM.BypassCustomPluginExecution` | `prvBypassCustomPlugins` (id `148a9eaf-d0c4-4196-9852-c3a38e35f6a1`) | Sync custom logic only. "Supported, but not recommended. Use `BypassBusinessLogicExecution` with the `CustomSync` value." |
| `SuppressCallbackRegistrationExpanderJob` | `true` | `MSCRM.SuppressCallbackRegistrationExpanderJob` | **None** ("no special privilege is required") | No system jobs for Power Automate flow triggers. Flow owners aren't notified. It isn't passed through to operations performed by plug-ins. Microsoft advises using it only against a real backlog of "CallbackRegistration Expander Operation" jobs. |

- **Privileges**: by default only System Administrator has them. They can't be added in the role designer, only through `AddPrivilegesRoleRequest` with `PrivilegeDepth.Global`.
- **SDK usage**
  - `request.Parameters.Add("BypassBusinessLogicExecution", "CustomSync,CustomAsync")` on a named request run through `service.Execute(request)`.
  - "You can't specify these parameters by using the seven shortcut methods exposed by IOrganizationService." The wrapper must turn `Create`, `Update`, `Delete`, `Associate`, `Disassociate`, `Retrieve` and `RetrieveMultiple` into `CreateRequest`, `UpdateRequest` and the rest to add parameters.
  - `CrmServiceClient.BypassPluginExecution = true` sets `BypassCustomPluginExecution` for every request **on that client instance**. Don't use it on XTB's shared client (§1.3).
- **Impersonation**
  - The impersonator needs `prvActOnBehalfOfAnotherUser`.
  - "The actual set of privileges used to modify data is the intersection of the privileges that the impersonator user possesses with that of the impersonated user" (https://learn.microsoft.com/en-us/power-apps/developer/data-platform/impersonate-another-user, ms.date 2026-11-24).
  - SDK: `CrmServiceClient.CallerId`. Web API: `CallerObjectId` (preferred) or `MSCRMCallerID`.
  - The bypass pages don't say whose bypass privilege is checked when `CallerId` is set. Whether it is the caller, the impersonated user or both is **[unverified]**: test with RunAs + bypass in the spike.
- **Inside `ExecuteMultiple`/`ExecuteTransaction`**: none of these pages says whether parameters must sit on the inner requests or on the outer one. **[unverified]** The spec's "each inner request" approach (§6.5) suggests setting them on each inner request; test it.
- **Cloning the service**
  - `CrmServiceClient.Clone()`: "Clones the current CRM Service client with a new connection to CRM. **Clone only works for connections creating using OAuth Protocol.**" It returns "an active CrmService Client or null" (https://learn.microsoft.com/en-us/dotnet/api/microsoft.xrm.tooling.connector.crmserviceclient.clone).
  - Alternative: `ConnectionDetail.GetCrmServiceClient(forceNewService: true)` builds a new client from the stored connection. It throws for SDK-login-control connections ("Connections using the SDK Login Control cannot be created automatically", ConnectionDetail.cs ~line 575).
  - Which XTB auth types count as "OAuth" for `Clone()` (ClientSecret, Certificate, interactive MFA) is **[unverified]**.

---

## 6. Reference plugin: CodeNow (TreeCat.XrmToolBox)

Local files under `example/TreeCat.XrmToolBox-master/`, a reference copy kept outside git (git-ignored, third-party code), so the paths below are plain text. [verified]

- **Project**: old-style csproj, `TargetFrameworkVersion v4.6.1`, `packages.config` with `XrmToolBoxPackage 1.2017.7.18` (net452) plus Dataverse SDK 8.2, Newtonsoft 10.0.3 and NuGet.Core, all referenced with `Private=True` (`TreeCat.XrmToolBox.CodeNow/TreeCat.XrmToolBox.CodeNow.csproj`, `TreeCat.XrmToolBox.CodeNow/packages.config`). It predates the net48 requirement.
- **Plugin class**: `CodeNowPlugin : PluginBase, IHelpPlugin`, with `[Export(typeof(IXrmToolBoxPlugin))]` and the seven `ExportMetadata` keys (`TreeCat.XrmToolBox.CodeNow/CodeNowPlugin.cs`).
- **Compiler**: CodeDom `CSharpCodeProvider`, not Roslyn (`TreeCat.XrmToolBox.CodeNow/Common.cs` line 92). It passes `Service` (the shared XTB client) into the compiled code.
- **Editor**: an embedded source copy of **FastColoredTextBox** (WinForms) under `CodeEditor\`. No ElementHost/WPF, so it says nothing about AvalonEdit.
- **Deploy**: `deploy.bat` runs `xcopy` on the Debug DLL to `%APPDATA%\MscrmTools\XrmToolBox\Plugins`.
- **Package**: hand-written nuspec, DLL under `lib\net452\Plugins` and `lib\net461\Plugins`, dependency `XrmToolBoxPackage` (outdated per the current docs), no `iconUrl`.

## 7. AvalonEdit facts

- AvalonEdit 6.3.1.120 (latest) targets `.NETFramework4.6.2`, `net6.0-windows` and `net8.0-windows`, has **no dependencies**, and is MIT. Source: https://api.nuget.org/v3-flatcontainer/avalonedit/6.3.1.120/avalonedit.nuspec. [verified] One DLL, as spec §13.2 says.
- Hosting needs `WindowsFormsIntegration` (ElementHost), `PresentationCore`, `PresentationFramework` and `WindowsBase` from .NET Framework. XTB has no WPF or ElementHost guidance anywhere in its docs. [verified absence] Focus, Tab and Ctrl+S behaviour under XTB's `KeyPreview` main form and DockPanelSuite is **[unverified]** (spike item 2).

---

## Impact on the spike (spec §14)

**1. Roslyn in-process**
- Target `net48` and reference `XrmToolBoxPackage` 1.2026.9.78 with `PrivateAssets=all` / `ExcludeAssets=runtime`, so that no XTB or SDK DLL is copied.
- Use `Microsoft.CodeAnalysis.CSharp` **4.14.0**.
- Deploy `XrmRun.dll` at `Plugins\` and `Microsoft.CodeAnalysis.dll`, `Microsoft.CodeAnalysis.CSharp.dll`, `System.Collections.Immutable.dll` (9.0.0), `System.Reflection.Metadata.dll` (9.0.0) and `System.Text.Encoding.CodePages.dll` (7.0.0) at `Plugins\XrmRun\`.
- Do **not** deploy System.Memory, Buffers, Unsafe, TTE or Vectors.
- Register an `AssemblyResolve` handler for `Plugins\XrmRun\` early: in a static constructor of the plugin class, before any Roslyn type is touched.
- Pass criterion additions:
  - Compile and run with 3 popular Tool Library tools installed.
  - Log `typeof(ImmutableArray<>).Assembly.Location` and `Version` to prove which copy loaded.
  - Also test a deliberately conflicting `System.Collections.Immutable.dll` (8.0.0) dropped at the top level of `Plugins`.
- Fallback B stays as written. Try "private sub-folder + own resolver" before option B.

**2. AvalonEdit in ElementHost**
- Use AvalonEdit 6.3.1.120 (net462 build).
- Test focus inside a DockPanelSuite document, Tab, Ctrl+S, Ctrl+F, IME and copy/paste.
- Confirm that XTB's Ctrl+Shift+C still opens Connect and that our Ctrl+S doesn't also trigger an XTB menu.
- If keys are swallowed, try `IShortcutReceiver` and/or `ElementHost` + `ForwardingKeyboard` settings.

**3. Debugging from VS Code**
- `launch.json` with `"type": "clr"`, `"program": "<xtb>\\XrmToolBox.exe"`, `"args": ["/overridepath:<dev root>", "/connection:\"<name>\""]`.
- Portable PDB copied with the DLL.
- XTB is AnyCPU, not 32-bit preferred, so it runs 64-bit and the debugger is supported.
- Use a **dedicated dev root** (for example `%LOCALAPPDATA%\XrmRun\xtb-dev`) with its own `Plugins`, plus a **separate copy** of the XTB binaries. The first start consumes `Plugins.zip` next to the exe, and any `Plugins` folder next to the exe gets moved and deleted.
- Create the test connection once inside that root.
- Also test attach (`"request": "attach"`).
- Bump `AssemblyVersion` (or delete `Plugins\manifest.json`) when `ExportMetadata` changes.

**4. Named pipe**
- Nothing in the XTB sources conflicts.
- Run the pipe server on its own thread, not `WorkAsync`, since `BackgroundWorker` is meant for UI-bound work.
- XTB raises the thread-pool minimum to 100, so thread-pool use is fine. [inferred]
- The ACL/PS 5.1/PS 7 tests are outside these sources.

**5. Framework and bypass headers**
- The framework is settled: **net48** (XrmToolBoxPackage ≥ 1.2025.7.71 is net48-only).
- Test on a dev environment:
  - (a) `BypassBusinessLogicExecution = "CustomSync,CustomAsync"` on `CreateRequest`/`UpdateRequest` as System Administrator and as a non-admin without the privilege, to capture the error text.
  - (b) `SuppressCallbackRegistrationExpanderJob = true` with an automated flow on the table: no `operationtype = 79` job created.
  - (c) the same with `CallerId` set (whose privilege counts).
  - (d) parameters on inner requests of `ExecuteMultiple`.
  - (e) `CrmServiceClient.Clone()` on the XTB connection types in use, and `GetCrmServiceClient(true)` as the fallback.

---

## Contradictions with the spec

1. **§13.4 "copies the plugin into `<xtb>/Plugins`".**
   - XTB's plugin folder is `%APPDATA%\MscrmTools\XrmToolBox\Plugins` or `<overridepath>\Plugins`, never the exe folder.
   - A `Plugins` folder next to `XrmToolBox.exe` is copied into the real plugin folder and then **deleted** at start-up (`InitializePluginsFolder`).
   - `<xtb>/Plugins` only works if `/overridepath` points at the exe folder. The targets file should copy to `<dev root>\Plugins` and the launch should pass `/overridepath:<dev root>`.
2. **§14 item 1 fallback: "A private Plugins subfolder is excluded."**
   - The XTB docs recommend loading third-party DLLs "from a folder named after the plugin" through `AssemblyResolve`.
   - XTB itself resolves `Plugins\<subfolder>\*.dll` by exact name.
   - The Tool Library installs sub-folders from the nupkg.
   - This is the documented way to avoid conflicts, so excluding it is not supported by the sources. Recommend making it the primary layout (§4.2).
3. **§6.4 / §18 "Each run uses its own `Clone()` of the connection's service".** Microsoft Learn says `CrmServiceClient.Clone()` "only works for connections creating using OAuth Protocol" and can return null. The spec needs a fallback, `ConnectionDetail.GetCrmServiceClient(forceNewService: true)`, and a clear error for SDK-login-control connections.
4. **§4.3 `BypassPlugins` "falls back to `BypassCustomPluginExecution`".** That parameter bypasses **synchronous logic only** and needs a **different privilege** (`prvBypassCustomPlugins`). A fallback silently drops the `CustomAsync` part. The spec should say so, or not fall back. Also, the bypass applies only to custom logic, not to Microsoft-published plug-ins and workflows.
5. **§4.3 `BypassFlows` and §4.3 note "Dataverse still checks the bypass … privileges".** `SuppressCallbackRegistrationExpanderJob` requires **no privilege**, so any user can suppress flows. Layer A is the only gate for it. Microsoft advises using it only against an actual expander-job backlog.
6. **§4.3 "Adds … to every write".** Optional parameters can't be set through the seven `IOrganizationService` shortcut methods. The wrapper must convert them to named requests. This is not a contradiction, but the spec doesn't say it.
7. **§13.2 "Newtonsoft.Json: … settings".** `SettingsManager` serialises with **XML** (`XmlSerializer`), not JSON. Layer A settings classes must be XML-serialisable, with no dictionaries, or XrmRun must store a JSON string inside the XML.
8. **§13.5 nuspec.**
   - The current docs require `<dependency id="XrmToolBox" version="…"/>` (not `XrmToolBoxPackage`), an `iconUrl`, a `projectUrl`, and nuspec `version` equal to `AssemblyVersion`.
   - With the spec's `1.YYYY.M.N` scheme, the assembly version and the package version must be set together.
9. **§13.2 "Microsoft.CodeAnalysis.CSharp (+ dependencies) … Yes (shipped)".** Only Microsoft.CodeAnalysis, Microsoft.CodeAnalysis.CSharp, System.Collections.Immutable, System.Reflection.Metadata and System.Text.Encoding.CodePages should be shipped. System.Memory, Buffers, Unsafe, Threading.Tasks.Extensions and Numerics.Vectors come from XTB (with redirects), and shipping them at the top level would overwrite XTB-compatible copies for other tools.
10. **§10.7 environment colours.** XTB already draws its own highlight bar from `ConnectionDetail.EnvironmentHighlightingInfo`, but only for the main connection. With per-tab connections, implement `INoHighlightingPlugin` (undocumented, present in the source) so that the two bars don't disagree.

### Not verified (open for the spike)

- Which popular Tool Library tools ship SCI, SRM or Roslyn DLLs at the top level of `Plugins`.
- AvalonEdit keyboard and focus behaviour inside XTB.
- VS Code `attach` to XTB.
- Whose privilege counts for bypass parameters under `CallerId`.
- Bypass parameters inside `ExecuteMultiple`.
- Which XTB auth types support `CrmServiceClient.Clone()`.
- The Roslyn metadata-reference set for in-process compilation (§4.3).
- Spec §12.5: "Disabled or unlicensed users can't be impersonated" is not stated on the Microsoft Learn impersonation page read here.
