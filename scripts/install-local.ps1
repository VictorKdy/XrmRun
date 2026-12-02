# pwsh -File scripts\install-local.ps1
#
# Installs the XrmRun package that scripts\pack.ps1 built (the newest artifacts\XrmRun.<version>.nupkg) into your XrmToolBox, the way
# the Tool Library does: each file under the package's lib\net48\Plugins\ is copied into XrmToolBox's Plugins folder, sub-folders kept
# (Plugins\XrmRun.dll and Plugins\XrmRun\...). Use it until the Tool Library lists XrmRun.
#
#   -Root     the XrmToolBox folder that holds Plugins. Default: %APPDATA%\MscrmTools\XrmToolBox, where an installed XrmToolBox keeps
#             its tools. For a portable XrmToolBox or one started with /overridepath:<folder>, pass that folder.
#   -Package  another .nupkg than the newest one in artifacts\.
#
# Close XrmToolBox first: the script stops if an XrmToolBox using that folder is running. Before copying, it deletes the files an
# earlier XrmRun left (Plugins\XrmRun\, Plugins\XrmRun.dll and .pdb) and Plugins\manifest.json, the list of tools XrmToolBox
# rebuilds at its next start. It changes nothing else: no connection file, no setting, no other tool. It prints every file it copied.
param(
    [string]$Root = (Join-Path $env:APPDATA 'MscrmTools\XrmToolBox'),
    [string]$Package
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
function Fail([string]$message) { Write-Host "FAIL: $message"; exit 1 }

# The package.
if (-not $Package) {
    $Package = Get-ChildItem (Join-Path $repo 'artifacts\XrmRun.*.nupkg') -ErrorAction SilentlyContinue | Sort-Object LastWriteTime | Select-Object -Last 1 -ExpandProperty FullName
    if (-not $Package) { Fail 'no package in artifacts\. Build it first: pwsh -File scripts\pack.ps1' }
}
$Package = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Package)
if (-not (Test-Path -LiteralPath $Package -PathType Leaf)) { Fail "no package at $Package." }

# The XrmToolBox folder.
$Root = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Root).TrimEnd('\')
if (-not (Test-Path -LiteralPath $Root -PathType Container)) { Fail "no XrmToolBox folder at $Root. Start XrmToolBox once, or pass its folder with -Root." }
$plugins = Join-Path $Root 'Plugins'
Write-Host "Package: $Package"
Write-Host "XrmToolBox Plugins folder: $plugins"

# XrmToolBox must be closed: it holds XrmRun.dll open, and reads Plugins at start. A running XrmToolBox uses the folder of its
# /overridepath argument, else the default folder; a portable one may also use its own folder.
$default = [IO.Path]::GetFullPath((Join-Path $env:APPDATA 'MscrmTools\XrmToolBox')).TrimEnd('\')
$running = @(Get-CimInstance Win32_Process -Filter "Name = 'XrmToolBox.exe'" -ErrorAction SilentlyContinue | Where-Object {
    $line = [string]$_.CommandLine
    $exeFolder = if ($_.ExecutablePath) { Split-Path $_.ExecutablePath -Parent } else { '' }
    $m = [regex]::Match($line, '/overridepath:(?:"([^"]+)"|(\S+))', 'IgnoreCase')
    $used = if ($m.Success) { @(($m.Groups[1].Value + $m.Groups[2].Value)) } else { @($default, $exeFolder) }
    @($used | Where-Object { $_ -and [IO.Path]::GetFullPath($_).TrimEnd('\') -eq $Root }).Count -gt 0
})
if ($running) { Fail "XrmToolBox is running on this folder (process $(($running | ForEach-Object { $_.ProcessId }) -join ', ')). Close it, then run this script again." }

# Check the package's Plugins files, remove what an earlier XrmRun left, then copy them.
$prefix = 'lib/net48/Plugins/'
$copied = @()
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = [IO.Compression.ZipFile]::OpenRead($Package)
try {
    $files = @($zip.Entries | Where-Object { -not $_.FullName.EndsWith('/') -and $_.FullName.StartsWith($prefix, 'OrdinalIgnoreCase') })
    foreach ($e in $files) {
        $rel = $e.FullName.Substring($prefix.Length)
        if ($rel.Contains('..') -or $rel.Contains('%') -or $rel.Contains(':') -or $rel.StartsWith('/')) { Fail "unexpected file name in the package: $($e.FullName)" }
    }
    if (-not ($files | Where-Object { $_.FullName -eq "${prefix}XrmRun.dll" })) { Fail "the package has no ${prefix}XrmRun.dll: is it the XrmRun package?" }
    New-Item -ItemType Directory $plugins -Force | Out-Null
    $old = @('XrmRun', 'XrmRun.dll', 'XrmRun.pdb', 'manifest.json') | ForEach-Object { Join-Path $plugins $_ } | Where-Object { Test-Path -LiteralPath $_ }
    foreach ($o in $old) { Remove-Item -LiteralPath $o -Recurse -Force; Write-Host "Removed: $o" }
    foreach ($e in $files) {
        $rel = $e.FullName.Substring($prefix.Length).Replace('/', '\')
        $dest = Join-Path $plugins $rel
        New-Item -ItemType Directory (Split-Path $dest -Parent) -Force | Out-Null
        [IO.Compression.ZipFileExtensions]::ExtractToFile($e, $dest, $true)
        $copied += $rel
    }
}
finally { $zip.Dispose() }
# Files taken from a downloaded package may carry the download mark (Zone.Identifier); the agent CLI runs under
# -ExecutionPolicy RemoteSigned, which refuses a marked script, so the cli folder's files lose it (XrmRun does the same when it loads). Only that folder.
$cliFolder = Join-Path $plugins 'XrmRun\cli'
if (Test-Path -LiteralPath $cliFolder) {
    foreach ($f in Get-ChildItem -LiteralPath $cliFolder -File -Recurse) {
        try { Unblock-File -LiteralPath $f.FullName -ErrorAction Stop } catch { Write-Host "Could not remove the download mark of $($f.FullName): $($_.Exception.Message)" }
    }
}
Write-Host "Copied $($copied.Count) files into ${plugins}:"
$copied | ForEach-Object { Write-Host "  $_" }
Write-Host 'Done. Start XrmToolBox and open XrmRun from the tool list.'
exit 0
