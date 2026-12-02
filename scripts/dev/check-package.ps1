# pwsh -File scripts\dev\check-package.ps1      (after pwsh -File scripts\pack.ps1; -Scenarios run,round1 to pick; -NoSelfTests; -NoUninstall)
# Checks the local package (artifacts\XrmRun.<version>.nupkg, spec 13.5) in the TEST copy only (.xtb, ADR-0004), never the user's
# XrmToolBox or %APPDATA%\MscrmTools:
#   1. Install: removes the XrmRun files a Debug build deployed (Plugins\XrmRun.dll, .pdb, Plugins\XrmRun\), then installs the package
#      the way the Tool Library does (ToolLibrary.DownloadPackage): every part whose URI holds /plugins/ is written under Plugins, at
#      the path after /Plugins/, sub-folders kept, the URI not unescaped. Deletes Plugins\manifest.json so XrmToolBox rescans.
#   2. Self-tests: run-xtb-selftest.ps1 -NoBuild for each scenario (default run, round1, oldlib, editor), then checks the installed
#      files are still the package's (no build replaced them).
#   3. Uninstall: writes Deletion.xml in the XrmToolBox root (Paths.XrmToolBoxPath: %APPDATA%\MscrmTools\XrmToolBox for a user, here
#      the /overridepath root .xtb\root) as the Tool Library's PrepareUninstallPlugins does (each file reduced to its name by
#      Path.GetFileName; the file list taken from the package, standing in for the portal's), starts the test XrmToolBox, whose start-up
#      (Program.RemovePlugins) deletes <root>\<name> or else <root>\Plugins\<name>, then closes it and lists what was removed and what
#      is left. A Debug build afterwards deploys XrmRun to the test copy again.
# Exit 0 = installed, every self-test passed (the uninstall part reports, it does not fail). Sends no input; kills only an XrmToolBox
# whose path is under .xtb\app.
param(
    [string]$Package,
    [string[]]$Scenarios = @('run', 'round1', 'oldlib', 'editor'),
    [switch]$NoSelfTests,
    [switch]$NoUninstall
)
$ErrorActionPreference = 'Stop'
if ($NoSelfTests) { $Scenarios = @() }
$repo = Split-Path $PSScriptRoot -Parent | Split-Path -Parent
$app = Join-Path $repo '.xtb\app'
$root = Join-Path $repo '.xtb\root'
$plugins = Join-Path $root 'Plugins'
if (-not (Test-Path (Join-Path $app 'XrmToolBox.exe')) -or -not (Test-Path $plugins)) { throw 'No test copy in .xtb (run scripts\setup-xtb.ps1).' }
function Get-TestXtb { Get-Process XrmToolBox -ErrorAction SilentlyContinue | Where-Object { $_.Path -and $_.Path.StartsWith($app + '\', 'OrdinalIgnoreCase') } }
if (Get-TestXtb) { throw 'The test XrmToolBox (.xtb\app) is running; close it first.' }
if (-not $Package) {
    $Package = Get-ChildItem (Join-Path $repo 'artifacts\XrmRun.*.nupkg') -ErrorAction SilentlyContinue | Sort-Object LastWriteTime | Select-Object -Last 1 -ExpandProperty FullName
    if (-not $Package) { throw 'No package in artifacts\ (run scripts\pack.ps1).' }
}
Write-Host "Package: $Package"

# 1. Install, as ToolLibrary.DownloadPackage does.
Remove-Item (Join-Path $plugins 'XrmRun.dll'), (Join-Path $plugins 'XrmRun.pdb') -Force -ErrorAction SilentlyContinue
Remove-Item (Join-Path $plugins 'XrmRun') -Recurse -Force -ErrorAction SilentlyContinue
Add-Type -AssemblyName System.IO.Compression.FileSystem
$installed = @()   # relative paths under Plugins, as installed
$hashes = @{}
$zip = [IO.Compression.ZipFile]::OpenRead($Package)
try {
    foreach ($e in $zip.Entries) {
        if ($e.FullName.EndsWith('/')) { continue }
        $uri = '/' + $e.FullName                                   # a part URI starts at the package root
        if ($uri.ToLower().IndexOf('/plugins/') -lt 0) { continue }
        $rel = ($uri -split '/Plugins/|/plugins/' | Where-Object { $_ })[-1]
        if ($rel.Contains('..') -or $rel.Contains('%')) { throw "Unexpected part name: $uri" }
        $dest = Join-Path $plugins $rel.Replace('/', '\')
        New-Item -ItemType Directory (Split-Path $dest -Parent) -Force | Out-Null
        [IO.Compression.ZipFileExtensions]::ExtractToFile($e, $dest, $true)
        $installed += $rel.Replace('/', '\')
        $hashes[$rel.Replace('/', '\')] = (Get-FileHash $dest -Algorithm SHA256).Hash
    }
}
finally { $zip.Dispose() }
Remove-Item (Join-Path $plugins 'manifest.json') -Force -ErrorAction SilentlyContinue
Write-Host "Installed $($installed.Count) files under $plugins :"
$installed | ForEach-Object { Write-Host "  $_" }

# 2. Self-tests against the installed files.
$allOk = $true
foreach ($s in $Scenarios) {
    Write-Host "== self-test $s (installed package) =="
    $log = Join-Path $repo ".xtb\selftest\package-$s.log"
    $out = & pwsh -NoProfile -File (Join-Path $PSScriptRoot 'run-xtb-selftest.ps1') -Scenario $s -NoBuild 2>&1
    $code = $LASTEXITCODE
    $out | Set-Content $log
    $out | Where-Object { "$_" -match '^(FAIL|ERROR|PASS|WARN|No build)' } | ForEach-Object { Write-Host "  $_" }
    Write-Host ("self-test {0}: {1} (output: {2})" -f $s, $(if ($code -eq 0) { 'PASS' } else { "FAIL (exit $code)" }), $log)
    if ($code -ne 0) { $allOk = $false }
}
$changed = @($installed | Where-Object { -not (Test-Path (Join-Path $plugins $_)) -or (Get-FileHash (Join-Path $plugins $_) -Algorithm SHA256).Hash -ne $hashes[$_] })
if ($changed) { Write-Host "FAIL: installed files changed during the self-tests: $($changed -join ', ')"; $allOk = $false }
elseif ($Scenarios) { Write-Host 'The installed files are still the package''s.' }

# 3. Uninstall, as PrepareUninstallPlugins (file names only) and Program.RemovePlugins (at the next start) do.
if (-not $NoUninstall) {
    $names = @($installed | ForEach-Object { Split-Path $_ -Leaf })
    Write-Host '== uninstall =='
    foreach ($n in $names) {
        if (Test-Path (Join-Path $root $n)) { Write-Host "WARN: $n is in the XrmToolBox root: the uninstall deletes that file, not ours." }
        elseif ($n -ne 'XrmRun.dll' -and (Test-Path (Join-Path $plugins $n))) { Write-Host "WARN: $n is at the top of Plugins (another tool's): the uninstall deletes it." }
    }
    # The real types, so the file is what the Tool Library writes.
    $lib = [Reflection.Assembly]::LoadFrom((Join-Path $app 'XrmToolBox.ToolLibrary.dll'))
    $deletion = [Activator]::CreateInstance($lib.GetType('XrmToolBox.ToolLibrary.AppCode.PluginDeletion'))
    $deletion.Name = 'XrmRun'
    $deletion.Files = [Collections.Generic.List[string]]::new([string[]]$names)
    $deletions = [Activator]::CreateInstance($lib.GetType('XrmToolBox.ToolLibrary.AppCode.PluginDeletions'))
    $deletions.Plugins.Add($deletion)
    $file = Join-Path $root 'Deletion.xml'
    $writer = [IO.StreamWriter]::new($file)
    try { [Xml.Serialization.XmlSerializer]::new($deletions.GetType()).Serialize($writer, $deletions) } finally { $writer.Dispose() }
    $p = Start-Process (Join-Path $app 'XrmToolBox.exe') -ArgumentList "/overridepath:`"$root`"" -WindowStyle Minimized -PassThru
    Write-Host "Started test XrmToolBox pid $($p.Id) to apply Deletion.xml..."
    $deadline = (Get-Date).AddSeconds(60)
    while ((Test-Path $file) -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 500 }
    $applied = -not (Test-Path $file)
    Start-Sleep -Seconds 3
    Get-TestXtb | ForEach-Object { Stop-Process -Id $_.Id -Force }
    if (-not $applied) { Write-Host 'WARN: XrmToolBox did not apply Deletion.xml within 60 s; removing it.'; Remove-Item $file -Force }
    $removed = @($installed | Where-Object { -not (Test-Path (Join-Path $plugins $_)) })
    $left = @($installed | Where-Object { Test-Path (Join-Path $plugins $_) })
    Write-Host "Removed by the uninstall ($($removed.Count)):"; $removed | ForEach-Object { Write-Host "  $_" }
    Write-Host "Left on disk ($($left.Count)):"; $left | ForEach-Object { Write-Host "  $_" }
    Write-Host 'The test copy has no working XrmRun now: a Debug build of the Plugin deploys it again.'
}
Write-Host $(if ($allOk) { 'PASS' } else { 'FAIL' })
exit $(if ($allOk) { 0 } else { 1 })
