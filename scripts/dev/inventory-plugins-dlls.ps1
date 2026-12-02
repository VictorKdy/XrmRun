# pwsh -File scripts\dev\inventory-plugins-dlls.ps1
# Spike 02, criterion 1: lists every DLL at the top level of the test copy's Plugins folder (and in its subfolders),
# with assembly and file versions. Column Origin: "seed" = a file name also present in your real Plugins folder (the
# copy made by setup-xtb.ps1), "new" = added since (by the tools you installed from the Tool Library, or by XrmRun).
# Rows flagged CONFLICT are libraries Roslyn also uses; flagged WATCH are other shared runtime libraries.
# Reads file names and versions only; never opens a Connections folder.
param(
    [string]$Plugins = (Join-Path (Split-Path $PSScriptRoot -Parent | Split-Path -Parent) '.xtb\root\Plugins'),
    [string]$RealPlugins = (Join-Path $env:APPDATA 'MscrmTools\XrmToolBox\Plugins')
)
$ErrorActionPreference = 'Stop'
$conflict = 'System.Collections.Immutable', 'System.Reflection.Metadata', 'System.Memory', 'System.Buffers',
    'System.Runtime.CompilerServices.Unsafe', 'System.Threading.Tasks.Extensions', 'System.Numerics.Vectors',
    'System.Text.Encoding.CodePages'
$seed = @{}
if (Test-Path $RealPlugins) { Get-ChildItem $RealPlugins -Filter *.dll | ForEach-Object { $seed[$_.Name.ToLower()] = $true } }

$rows = Get-ChildItem $Plugins -Recurse -Filter *.dll | ForEach-Object {
    $rel = $_.FullName.Substring($Plugins.Length).TrimStart('\')
    $name = [IO.Path]::GetFileNameWithoutExtension($_.Name)
    try { $av = [Reflection.AssemblyName]::GetAssemblyName($_.FullName).Version.ToString() } catch { $av = '(not managed)' }
    $flag = ''
    if ($conflict -contains $name -or $name -like 'Microsoft.CodeAnalysis*') { $flag = 'CONFLICT' }
    elseif ($name -like 'System.*' -or $name -like 'Microsoft.Bcl*' -or $name -like 'Microsoft.Extensions.*') { $flag = 'WATCH' }
    [pscustomobject]@{
        Path = $rel; AssemblyVersion = $av; FileVersion = $_.VersionInfo.FileVersion
        Origin = $(if ($rel.Contains('\')) { 'subfolder' } elseif ($seed.ContainsKey($_.Name.ToLower())) { 'seed' } else { 'new' })
        Flag = $flag
    }
}
Write-Host "Plugins folder: $Plugins ($($rows.Count) DLLs)"
Write-Host "`n== New or subfolder DLLs (not in your real Plugins folder) =="
$rows | Where-Object Origin -ne 'seed' | Format-Table -AutoSize | Out-String -Width 200 | Write-Host
Write-Host "== Flagged DLLs at top level (shared with Roslyn: CONFLICT, other shared libraries: WATCH) =="
$flagged = $rows | Where-Object { $_.Flag -and $_.Origin -ne 'subfolder' }
if ($flagged) { $flagged | Format-Table -AutoSize | Out-String -Width 200 | Write-Host } else { Write-Host "none`n" }
Write-Host "== Roslyn private folder (Plugins\XrmRun) =="
$rows | Where-Object Origin -eq 'subfolder' | Format-Table Path, AssemblyVersion, FileVersion -AutoSize | Out-String -Width 200 | Write-Host
Write-Host "Roslyn 4.14.0 expects System.Collections.Immutable 9.0.0.0 and System.Reflection.Metadata 9.0.0.0."
