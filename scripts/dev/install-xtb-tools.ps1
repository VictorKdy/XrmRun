# pwsh -File scripts\dev\install-xtb-tools.ps1
# Spike 02: installs SQL 4 CDS, Early Bound Generator (V1 and V2) and FetchXML Builder into the TEST copy (.xtb\root\Plugins) the way
# the Tool Library does: every nupkg part whose path contains /plugins/ is written under Plugins, at the path after
# /plugins/ (subfolders included). The packages come from nuget.org; they are only unzipped, nothing is executed.
# Deletes Plugins\manifest.json so XrmToolBox rescans at the next start. Close the test XrmToolBox first.
param(
    [string]$Root = (Split-Path $PSScriptRoot -Parent | Split-Path -Parent),
    # id -> version; "latest" = latest stable on nuget.org. Early Bound Generator V1 and V2 (DLaB.Xrm.EarlyBoundGeneratorV2) are both installed.
    [string[]]$Packages = @('MarkMpn.SQL4CDS', 'DLaB.Xrm.EarlyBoundGenerator', 'DLaB.Xrm.EarlyBoundGeneratorV2', 'Cinteros.Xrm.FetchXMLBuilder')
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem
$plugins = Join-Path $Root '.xtb\root\Plugins'
if (-not (Test-Path $plugins)) { throw "No test Plugins folder: $plugins (run scripts\setup-xtb.ps1)" }
$running = Get-Process XrmToolBox -ErrorAction SilentlyContinue | Where-Object { $_.Path -and $_.Path.StartsWith((Join-Path $Root '.xtb\app'), 'OrdinalIgnoreCase') }
if ($running) { throw 'The test XrmToolBox is running; close it first.' }

$dl = Join-Path $Root ('.xtb\downloads\' + (Get-Date -Format 'yyyyMMdd-HHmmss'))
New-Item -ItemType Directory $dl | Out-Null
foreach ($id in $Packages) {
    $lower = $id.ToLower()
    $index = Invoke-RestMethod "https://api.nuget.org/v3-flatcontainer/$lower/index.json"
    $version = $index.versions | Where-Object { $_ -notmatch '-' } | Select-Object -Last 1
    $file = Join-Path $dl "$lower.$version.nupkg"
    Invoke-WebRequest "https://api.nuget.org/v3-flatcontainer/$lower/$version/$lower.$version.nupkg" -OutFile $file
    $zip = [IO.Compression.ZipFile]::OpenRead($file)
    $count = 0
    try {
        foreach ($e in $zip.Entries) {
            $name = [Uri]::UnescapeDataString($e.FullName)
            $i = $name.IndexOf('/plugins/', [StringComparison]::OrdinalIgnoreCase)
            if ($i -lt 0 -or $name.EndsWith('/')) { continue }
            $rel = $name.Substring($i + '/plugins/'.Length).Replace('/', '\')
            if ($rel.Contains('..')) { throw "Suspicious path in ${id}: $name" }
            $dest = Join-Path $plugins $rel
            New-Item -ItemType Directory (Split-Path $dest -Parent) -Force | Out-Null
            [IO.Compression.ZipFileExtensions]::ExtractToFile($e, $dest, $true)
            $count++
        }
    } finally { $zip.Dispose() }
    Write-Host "$id $version : $count files written under Plugins"
}
Remove-Item (Join-Path $plugins 'manifest.json') -Force -ErrorAction SilentlyContinue
Write-Host 'Deleted Plugins\manifest.json (XrmToolBox rescans at the next start).'
