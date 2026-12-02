# pwsh -File scripts\dev\run-under-cpu-load.ps1 -Suite Host -Cores 2      (Core | Host; -Threads N, default one per logical processor; -Cores N; -MaxSeconds 900; -OutFile <path>)
# Runs one test suite (dotnet test tests\XrmRun.<Suite>.Tests) while every logical processor is kept busy, to check that the timing
# tests hold on a loaded PC. The load is N worker processes, each spinning one core at below-normal priority, each ending itself
# after -MaxSeconds even if this script dies; this script stops them in a finally as soon as the suite ends. Below-normal load
# gives way to the tests' own threads, so -Cores N also pins the test run (and the test host it starts) to its first N logical
# processors (and to N test classes at once), the way a small or busy PC leaves the suite few cores. Set XRMRUN_TEST_TIME_SCALE before it to scale the tests'
# waits (CODING_STANDARDS, Tests). Prints the suite's summary and failed tests, how long the load ran, and exits with the
# suite's exit code.
param(
    [Parameter(Mandatory)][ValidateSet('Core', 'Host')][string]$Suite,
    [int]$Threads = [Environment]::ProcessorCount,
    [int]$Cores = 0,
    [ValidateRange(30, 3600)][int]$MaxSeconds = 900,
    # The suite's whole output (failure messages, stacks), when given.
    [string]$OutFile
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$project = Join-Path $repo "tests\XrmRun.$Suite.Tests"

# Build first, without load, so the load bears on the test run only.
& dotnet build $project --nologo -v q | Out-Null
if ($LASTEXITCODE -ne 0) { Write-Host 'FAIL: the build failed.'; exit 1 }

$spin = "`$end = [DateTime]::UtcNow.AddSeconds($MaxSeconds); while ([DateTime]::UtcNow -lt `$end) { }"
$workers = @()
$started = Get-Date
$rc = 1
try {
    for ($i = 0; $i -lt $Threads; $i++) {
        $w = Start-Process pwsh -ArgumentList '-NoProfile', '-NonInteractive', '-Command', $spin -WindowStyle Hidden -PassThru
        try { $w.PriorityClass = [System.Diagnostics.ProcessPriorityClass]::BelowNormal } catch { }
        $workers += $w
    }
    $pin = if ($Cores -gt 0) { ", test run pinned to $Cores logical processors" } else { '' }
    Write-Host "Load: $Threads busy workers at below-normal priority (each ends itself after $MaxSeconds s)$pin; XRMRUN_TEST_TIME_SCALE=$env:XRMRUN_TEST_TIME_SCALE."
    $t = [Diagnostics.Stopwatch]::StartNew()
    if ($Cores -gt 0) {
        # start /affinity sets the mask on dotnet; the test host it starts inherits it.
        $mask = '{0:X}' -f ([long][Math]::Pow(2, [Math]::Min($Cores, 62)) - 1)
        # xUnit on .NET Framework sizes its parallel threads from every logical processor, affinity or not: a PC with N cores runs
        # N test classes at once, so the run gets N.
        $out = & cmd.exe /c "start `"`" /affinity $mask /b /wait dotnet test `"$project`" --no-build --nologo -v q --logger `"console;verbosity=normal`" -- xUnit.MaxParallelThreads=$Cores" 2>&1
    }
    else { $out = & dotnet test $project --no-build --nologo -v q --logger 'console;verbosity=normal' 2>&1 }
    $rc = $LASTEXITCODE
    $t.Stop()
    # cmd's start returns its own code, not the suite's: a failed test counts from the summary.
    if ($out | Where-Object { $_ -match '^\s*Failed!|^\s*Failed:\s*[1-9]' }) { $rc = 1 }
    if ($OutFile) { $out | Set-Content -LiteralPath $OutFile -Encoding UTF8 }
    $out | Where-Object { $_ -match '^\s*(Passed!|Failed!|Total tests:|Passed:|Failed:)|^\s*Failed |\[FAIL\]' } | Select-Object -First 80 | ForEach-Object { Write-Host $_ }
    Write-Host ("Suite ran {0:N1} s under load, exit {1}." -f $t.Elapsed.TotalSeconds, $rc)
}
finally {
    foreach ($w in $workers) { try { if (-not $w.HasExited) { $w.Kill() } } catch { } }
    Write-Host ("Load stopped after {0:N1} s ({1} workers)." -f ((Get-Date) - $started).TotalSeconds, $workers.Count)
}
exit $rc
