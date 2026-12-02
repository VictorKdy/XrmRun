# pwsh -File scripts\pack.ps1
#
# Builds XrmRun in Release and packs the XrmToolBox package (XrmRun.nuspec, spec 13.5) into artifacts\, locally. Publishes nothing.
# Refuses to pack when the nuspec version, the Plugin project's Version and AssemblyVersion, and the built XrmRun.dll's assembly
# version are not all equal (1.YYYY.M.N), then checks the package holds exactly XrmRun.dll under Plugins\, the Plugin project's
# XtbPrivateDlls and XtbPrivateFiles under Plugins\XrmRun\ (every file under skills\xrmrun\ among them), and the icon: nothing XrmToolBox ships (SDK, Newtonsoft.Json) and none
# of System.Memory, System.Buffers, System.Runtime.CompilerServices.Unsafe, System.Threading.Tasks.Extensions, System.Numerics.Vectors.
# -NoBuild packs what the last Release build left (the CI workflow builds first). Exit 0 = package written and checked.
param(
    [switch]$NoBuild,
    [string]$Output = (Join-Path (Split-Path $PSScriptRoot -Parent) 'artifacts')
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$project = Join-Path $repo 'src\XrmRun.Plugin\XrmRun.Plugin.csproj'
$nuspec = Join-Path $repo 'XrmRun.nuspec'
$bin = Join-Path $repo 'src\XrmRun.Plugin\bin\Release\net48'

function Fail([string]$message) { Write-Host "FAIL: $message"; exit 1 }

# 1. One version everywhere.
$props = ([xml](Get-Content $project -Raw)).Project.PropertyGroup | Where-Object { $_.AssemblyVersion } | Select-Object -First 1
$spec = [xml](Get-Content $nuspec -Raw)
$version = $spec.package.metadata.version
if ($version -notmatch '^1\.\d{4}\.([1-9]|1[0-2])\.\d+$') { Fail "the nuspec version $version is not 1.YYYY.M.N." }
if ($props.Version -ne $version -or $props.AssemblyVersion -ne $version) {
    Fail "versions differ: XrmRun.nuspec $version, XrmRun.Plugin.csproj Version $($props.Version) and AssemblyVersion $($props.AssemblyVersion). Set all three together."
}
Write-Host "Version $version (nuspec, Version, AssemblyVersion)"

# 2. Build, then the built DLL's version.
if (-not $NoBuild) {
    Write-Host 'Building Release...'
    dotnet build $project -c Release --nologo -v q
    if ($LASTEXITCODE -ne 0) { Fail 'the Release build failed.' }
}
$dll = Join-Path $bin 'XrmRun.dll'
if (-not (Test-Path $dll)) { Fail "no Release build at $dll (run without -NoBuild)." }
$built = [Reflection.AssemblyName]::GetAssemblyName($dll).Version.ToString()
if ($built -ne $version) { Fail "the built XrmRun.dll is $built, the nuspec says $version. Build again." }

# 3. Pack.
New-Item -ItemType Directory $Output -Force | Out-Null
$package = Join-Path $Output "XrmRun.$version.nupkg"
Remove-Item $package -Force -ErrorAction SilentlyContinue
# NU5110, NU5111: NuGet runs .ps1 files only under tools\; xrmrun.ps1 is a plain file the Tool Library copies (spec 13.5).
# NU5128: the dependency is flat, as the XrmToolBox publishing page shows it, not in a net48 group.
dotnet pack $project -c Release --no-build --nologo -v q -o $Output "-p:NuspecFile=$nuspec" "-p:NuspecBasePath=$repo" '-p:NoWarn=NU5110%3BNU5111%3BNU5128'
if ($LASTEXITCODE -ne 0 -or -not (Test-Path $package)) { Fail 'dotnet pack failed.' }

# 4. The package holds exactly the expected files.
$expected = @('images/icon.png', 'lib/net48/Plugins/XrmRun.dll')
$expected += $props.XtbPrivateDlls.Split(';') | Where-Object { $_ } | ForEach-Object { "lib/net48/Plugins/XrmRun/$_" }
$expected += $props.XtbPrivateFiles.Split(';') | Where-Object { $_ } | ForEach-Object { 'lib/net48/Plugins/XrmRun/' + $_.Replace('\', '/') }
# The agent skill ships whole: a file added under skills\xrmrun\ without its XtbPrivateFiles entry would be left out silently.
$skill = Join-Path $repo 'skills\xrmrun'
$unlisted = @(Get-ChildItem $skill -Recurse -File | ForEach-Object { 'lib/net48/Plugins/XrmRun/cli/skills/xrmrun/' + [IO.Path]::GetRelativePath($skill, $_.FullName).Replace('\', '/') } | Where-Object { $expected -notcontains $_ })
if ($unlisted) { Fail "skills\xrmrun\ files missing from XtbPrivateFiles (and the nuspec): $($unlisted -join ', ')" }
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = [IO.Compression.ZipFile]::OpenRead($package)
try {
    $entries = @($zip.Entries | ForEach-Object { $_.FullName } | Where-Object { -not $_.EndsWith('/') })
    $reader = New-Object IO.StreamReader ($zip.GetEntry('XrmRun.nuspec').Open())
    try { $packedSpec = [xml]$reader.ReadToEnd() } finally { $reader.Dispose() }
}
finally { $zip.Dispose() }
# NuGet's own parts: the nuspec, [Content_Types].xml, _rels\ and package\services\.
$files = @($entries | Where-Object { $_ -ne 'XrmRun.nuspec' -and $_ -ne '[Content_Types].xml' -and $_ -notlike '_rels/*' -and $_ -notlike 'package/*' })
Write-Host "Package: $package"
$files | Sort-Object | ForEach-Object { Write-Host "  $_" }
$missing = @($expected | Where-Object { $files -notcontains $_ })
$extra = @($files | Where-Object { $expected -notcontains $_ })
if ($missing) { Fail "missing from the package: $($missing -join ', ')" }
if ($extra) { Fail "not expected in the package: $($extra -join ', ')" }
$never = 'System.Memory', 'System.Buffers', 'System.Runtime.CompilerServices.Unsafe', 'System.Threading.Tasks.Extensions', 'System.Numerics.Vectors', 'Newtonsoft.Json', 'Microsoft.Xrm', 'Microsoft.Crm', 'XrmToolBox', 'McTools'
$shipped = @($files | Where-Object { $name = ($_ -split '/')[-1]; $never | Where-Object { $name -like "$_*" } })
if ($shipped) { Fail "the package ships what XrmToolBox provides: $($shipped -join ', ')" }
if ($packedSpec.package.metadata.version -ne $version) { Fail "the packed nuspec says $($packedSpec.package.metadata.version)." }
if ($packedSpec.package.metadata.projectUrl -match '/OWNER/') { Write-Host 'Note: projectUrl and iconUrl still say OWNER (fine locally; scripts\publish-github.ps1 fills them).' }
Write-Host "PASS: $($files.Count) files, as expected."
exit 0
