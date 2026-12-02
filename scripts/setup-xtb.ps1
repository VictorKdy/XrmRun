# pwsh -File scripts\setup-xtb.ps1
# Creates or refreshes the git-ignored test copy of XrmToolBox in .xtb\ (never touches the originals):
#   .xtb\app          = copy of the XrmToolBox binaries
#   .xtb\root         = the /overridepath dev root
#   .xtb\root\Plugins = copy of your installed tools (existing files are overwritten, our own DLL is kept)
param(
    [string]$XtbSource = (Join-Path $env:USERPROFILE 'Downloads\XrmToolbox'),
    [string]$PluginsSource = (Join-Path $env:APPDATA 'MscrmTools\XrmToolBox\Plugins')
)
$ErrorActionPreference = 'Stop'
$xtb = Join-Path (Split-Path $PSScriptRoot -Parent) '.xtb'
$app = Join-Path $xtb 'app'
$plugins = Join-Path $xtb 'root\Plugins'
New-Item -ItemType Directory -Force $app, $plugins | Out-Null
Copy-Item (Join-Path $XtbSource '*') $app -Recurse -Force
Copy-Item (Join-Path $PluginsSource '*') $plugins -Recurse -Force
Write-Host "XrmToolBox copy: $app"
Write-Host "Dev root:        $(Join-Path $xtb 'root')"
Write-Host "XrmToolBox.exe:  $((Get-Item (Join-Path $app 'XrmToolBox.exe')).VersionInfo.FileVersion)"
