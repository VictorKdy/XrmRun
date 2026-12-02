# pwsh -File scripts\dev\old-immutable-check.ps1 -Place     (then -Remove when the check is done)
# Spike 02 extra check: puts a deliberately old System.Collections.Immutable 8.0.0 (from the official NuGet package)
# at the top level of the TEST copy's Plugins folder, or removes it. Close the test XrmToolBox first.
param([switch]$Place, [switch]$Remove)
$ErrorActionPreference = 'Stop'
$target = Join-Path (Split-Path $PSScriptRoot -Parent | Split-Path -Parent) '.xtb\root\Plugins\System.Collections.Immutable.dll'
if ($Remove) { Remove-Item $target -Force -ErrorAction SilentlyContinue; Write-Host "Removed $target"; return }
if (-not $Place) { Write-Host 'Use -Place or -Remove'; return }
$tmp = Join-Path $env:TEMP 'sci8'
Remove-Item $tmp -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory $tmp | Out-Null
Invoke-WebRequest 'https://api.nuget.org/v3-flatcontainer/system.collections.immutable/8.0.0/system.collections.immutable.8.0.0.nupkg' -OutFile "$tmp\p.zip"
Expand-Archive "$tmp\p.zip" "$tmp\x"
Copy-Item "$tmp\x\lib\net462\System.Collections.Immutable.dll" $target -Force
Write-Host "Placed: $target ($([Reflection.AssemblyName]::GetAssemblyName($target).Version))"
