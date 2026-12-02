# pwsh -File scripts\dev\check-scripts-csproj.ps1 [-XrmRunFolder <folder holding XrmRun.Abstractions.dll>] [-Break]
# Checks the scripts csproj template (cli\XrmRun.Scripts.csproj.template, spec 4.1, 8.3) as a user's repo would use it: copies
# samples\scripts\*.cs and the template (as XrmRun.Scripts.csproj) to a new folder under %TEMP%, outside the repo, plus a fake
# run folder holding a copy of a sample (.xrmrun\runs\...\script.cs, which the template must not compile), then runs
# dotnet build XrmRun.Scripts.csproj -p:XrmRunFolder=<folder> there. The folder defaults to the dev deploy, .xtb\root\Plugins\XrmRun
# (build the plugin first). Exit 0 when the build passes; the temp folder is deleted either way.
# -Break leaves -p:XrmRunFolder out: the build then FAILS with the template's "XrmRun.Abstractions.dll is not in ..." message
# (exit 1 is the expected outcome; a failure without that message says so).
param(
    [string]$XrmRunFolder,
    [switch]$Break
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent | Split-Path -Parent
if (-not $XrmRunFolder) { $XrmRunFolder = Join-Path $repo '.xtb\root\Plugins\XrmRun' }
$XrmRunFolder = $XrmRunFolder.TrimEnd('\')
if (-not (Test-Path (Join-Path $XrmRunFolder 'XrmRun.Abstractions.dll'))) { Write-Host "FAIL: no XrmRun.Abstractions.dll in $XrmRunFolder (build the plugin first)."; exit 2 }

$work = Join-Path ([System.IO.Path]::GetTempPath()) ('xrmrun-csproj-' + [guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory $work | Out-Null
$rc = 1
try {
    Copy-Item (Join-Path $repo 'samples\scripts\*.cs') $work
    Copy-Item (Join-Path $repo 'cli\XrmRun.Scripts.csproj.template') (Join-Path $work 'XrmRun.Scripts.csproj')
    # A run folder keeps a copy of the script it ran: compiled too, it would clash with the sample (CS0101).
    $runFolder = Join-Path $work '.xrmrun\runs\MigrateAccounts\20261202-090000-ab12'
    New-Item -ItemType Directory $runFolder | Out-Null
    Copy-Item (Join-Path $repo 'samples\scripts\MigrateAccounts.cs') (Join-Path $runFolder 'script.cs')
    $samples = @(Get-ChildItem $work -Filter *.cs).Name -join ', '
    Write-Host "Building $samples in $work (outside the repo) against $XrmRunFolder..."
    Push-Location $work
    try {
        if ($Break) { $out = & dotnet build XrmRun.Scripts.csproj --nologo -v q 2>&1 }
        else { $out = & dotnet build XrmRun.Scripts.csproj --nologo -v q "-p:XrmRunFolder=$XrmRunFolder" 2>&1 }
        $code = $LASTEXITCODE
    }
    finally { Pop-Location }
    $out | Where-Object { $_ -match 'error|warn' } | Select-Object -First 20 | ForEach-Object { Write-Host "    $_" }
    $dll = Join-Path $work 'bin\Debug\net48\XrmRun.Scripts.dll'
    if ($code -eq 0 -and (Test-Path $dll)) {
        Write-Host "PASS: the template builds the samples ($dll)"
        $rc = 0
    }
    elseif ($out -match 'XrmRun\.Abstractions\.dll is not in') { Write-Host "FAIL: dotnet build exit $code, the template's missing-folder message shown" }
    else { Write-Host "FAIL: dotnet build exit $code (not the template's missing-folder message)" }
}
finally { Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue }
exit $rc
