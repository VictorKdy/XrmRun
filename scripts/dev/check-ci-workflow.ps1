# pwsh -File scripts\dev\check-ci-workflow.ps1      (-NoRun: parse and check the file only)
# Checks .github\workflows\ci.yml (spec 13.5) without GitHub: parses it as YAML (Python with PyYAML), checks the build job runs on
# windows-latest and uploads the package, and the publish job can never run (`if: ${{ false }}`, needs the build job), then runs the
# build job's `run` steps locally, in order, from the repo root, with pwsh as the workflow does. `uses` steps (checkout, setup-dotnet,
# upload-artifact) are GitHub's and are listed as skipped. Publishes nothing. Exit 0 = every check and step passed.
param([switch]$NoRun)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent | Split-Path -Parent
$file = Join-Path $repo '.github\workflows\ci.yml'
function Fail([string]$message) { Write-Host "FAIL: $message"; exit 1 }

$json = & python -c "import json, sys, yaml; print(json.dumps(yaml.safe_load(open(sys.argv[1], encoding='utf-8'))))" $file
if ($LASTEXITCODE -ne 0) { Fail 'not valid YAML, or Python with PyYAML is missing (pip install pyyaml).' }
$flow = $json | ConvertFrom-Json -AsHashtable
Write-Host 'Valid YAML.'

# PyYAML reads the key `on` as the boolean true.
$on = if ($flow.ContainsKey('on')) { $flow['on'] } else { $flow['true'] }
Write-Host "Triggers: $(@($on.Keys) -join ', ')"
$build = $flow.jobs.build
$publish = $flow.jobs.publish
if (-not $build) { Fail 'no build job.' }
if ($build.'runs-on' -ne 'windows-latest') { Fail "the build job runs on $($build.'runs-on')." }
if (-not ($build.steps | Where-Object { $_.uses -like 'actions/upload-artifact@*' })) { Fail 'the build job uploads no artifact.' }
if (-not $publish) { Fail 'no publish job.' }
if ("$($publish.if)" -ne '${{ false }}') { Fail "the publish job's condition is [$($publish.if)], not `${{ false }}: it could run." }
if ($publish.needs -ne 'build') { Fail 'the publish job does not wait for the build job.' }
# Only the publish job may push, so running the build job's steps below can never publish.
foreach ($name in $flow.jobs.Keys | Where-Object { $_ -ne 'publish' }) {
    if (($flow.jobs[$name].steps | ForEach-Object { "$($_.run) $($_.uses)" }) -match 'nuget push|NuGet/login') { Fail "job $name publishes." }
}
Write-Host 'The publish job can never run (if: ${{ false }}).'
if ($NoRun) { Write-Host 'PASS (not run: -NoRun)'; exit 0 }

Push-Location $repo
try {
    $i = 0
    foreach ($step in $build.steps) {
        $i++
        if ($step.uses) { Write-Host "step $i skipped (GitHub action): $($step.uses)"; continue }
        Write-Host "step $i $($step.name): $($step.run)"
        & pwsh -NoProfile -Command $step.run
        if ($LASTEXITCODE -ne 0) { Fail "step $i ($($step.name)) exited $LASTEXITCODE." }
    }
}
finally { Pop-Location }
Write-Host 'PASS: every run step of the build job passed locally.'
exit 0
