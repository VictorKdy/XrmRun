# powershell -NoProfile -ExecutionPolicy RemoteSigned -File cli\xrmrun.ps1 status
# The agent CLI of XrmRun (spec 8.3): a named-pipe client for Windows PowerShell 5.1 and PowerShell 7 (pwsh -File works the same).
#   xrmrun.ps1 validate <path> [-Quiet]
#   xrmrun.ps1 run <path> [-All | -Step N] [-Scenario <name> | -AllScenarios] [-TimeoutSec 1800] [-Quiet]
#   xrmrun.ps1 status                       # lists the bridges of %LOCALAPPDATA%\XrmRun\bridges, live or stale
# <path> may be relative to the current folder. The script's TargetEnv const (simple regex) names the bridge to use, the pipe
# \\.\pipe\xrmrun-<alias>. Log lines print as they stream, a wait as "(waiting: approval)" or "(waiting: publishLock)", then the
# result JSON as the final line, prefixed "XRMRUN-RESULT ". -Scenario runs one of the script's [Scenario] value sets; -AllScenarios
# runs each in turn and ends with one summary result, {"v":1,"status":...,"scenarios":[...]}. -Quiet leaves out the log lines (the run folder's log.txt keeps them
# all) and prints the rest: the waiting lines, the result line and the CLI's own "xrmrun:" messages. Exit codes (spec 6.8): 0 Success or Valid, 1 Failed, 2 CompileError,
# 3 Blocked, 4 Cancelled, 5 TimedOut (-TimeoutSec expired: the CLI closes the connection, which cancels the run in XrmRun at its
# next safe point), 10 no result (no bridge for the alias, bridge unreachable or gone mid-run, script unreadable or without
# TargetEnv, bad arguments). Closing the CLI (Ctrl+C, killed) cancels the run the same way.
param(
    [Parameter(Position = 0)][string]$Command,
    [Parameter(Position = 1)][string]$Path,
    [switch]$All,
    [Nullable[int]]$Step,
    [int]$TimeoutSec = 1800,
    [switch]$Quiet,
    [string]$Scenario,
    [switch]$AllScenarios
)
$ErrorActionPreference = 'Stop'
$bridgeDir = Join-Path $env:LOCALAPPDATA 'XrmRun\bridges'
$utf8 = New-Object System.Text.UTF8Encoding($false)
$usage = 'Usage: xrmrun.ps1 validate <path> [-Quiet] | run <path> [-All | -Step N] [-Scenario <name> | -AllScenarios] [-TimeoutSec 1800] [-Quiet] | status'
$hasScenario = $PSBoundParameters.ContainsKey('Scenario')
# This file stays ASCII (Windows PowerShell 5.1 reads a file without BOM as ANSI): non-ASCII characters are written as [char] codes.
$arrow = [char]0x2192

# The discovery files (spec 8.1), each flagged live, or stale when its XrmToolBox process or its pipe is gone.
function Get-Bridges {
    if (-not (Test-Path -LiteralPath $bridgeDir)) { return }
    # .NET Framework can refuse to list the pipes when one has an unusual name; then only the process tells live from stale.
    $pipes = $null
    try { $pipes = @([System.IO.Directory]::GetFiles('\\.\pipe\') | ForEach-Object { $_.Substring($_.LastIndexOf('\') + 1) }) } catch { }
    foreach ($f in Get-ChildItem -LiteralPath $bridgeDir -Filter *.json -ErrorAction SilentlyContinue) {
        $d = $null
        try { $d = [System.IO.File]::ReadAllText($f.FullName) | ConvertFrom-Json } catch { }
        if (-not $d -or -not $d.alias -or -not $d.pipe) {
            [pscustomobject]@{ Alias = $f.BaseName; Pipe = '?'; PipeName = $null; Connection = '?'; Tag = '?'; Url = ''; Pid = $null; Live = $false; State = 'stale: unreadable discovery file' }
            continue
        }
        $pipeName = ([string]$d.pipe).Substring(([string]$d.pipe).LastIndexOf('\') + 1)
        $processId = 0
        [void][int]::TryParse([string]$d.pid, [ref]$processId)
        $alive = $processId -gt 0 -and [bool](Get-Process -Id $processId -ErrorAction SilentlyContinue)
        $hasPipe = ($null -eq $pipes) -or ($pipes -contains $pipeName)
        $state = if (-not $alive) { "stale: XrmToolBox process $processId is gone" } elseif (-not $hasPipe) { 'stale: its pipe is gone' } else { 'live' }
        [pscustomobject]@{ Alias = [string]$d.alias; Pipe = [string]$d.pipe; PipeName = $pipeName; Connection = [string]$d.connectionName; Tag = [string]$d.tag; Url = [string]$d.url
            Pid = $processId; Live = ($alive -and $hasPipe); State = $state }
    }
}

function Write-Bridges($list) {
    foreach ($b in $list) { Write-Host ('  {0,-12} {1}  "{2}" [{3}] {4}  pid {5}  {6}' -f $b.Alias, $b.Pipe, $b.Connection, $b.Tag, $b.Url, $b.Pid, $b.State) }
}

function Write-NoBridge([string]$message) {
    Write-Host "xrmrun: $message"
    $found = @(Get-Bridges)
    if ($found.Count -gt 0) { Write-Host "Bridges in ${bridgeDir}:"; Write-Bridges $found }
    else { Write-Host "No bridge at all in $bridgeDir. Turn one on in XrmRun: Policy tab, bridge switch of the connection." }
}

function Invoke-Status {
    $list = @(Get-Bridges)
    if ($list.Count -eq 0) { Write-Host "No bridge found in $bridgeDir."; return 0 }
    Write-Host "Bridges in ${bridgeDir}:"
    Write-Bridges $list
    return 0
}

function Invoke-Request {
    if (-not $Path) { Write-Host "xrmrun: $Command needs a script path. $usage"; return 10 }
    if ($TimeoutSec -lt 1) { Write-Host "xrmrun: -TimeoutSec must be 1 or more (it is $TimeoutSec)."; return 10 }
    if (($hasScenario -or $AllScenarios) -and $Command -ne 'run') { Write-Host "xrmrun: -Scenario and -AllScenarios go with run; validate checks every scenario. $usage"; return 10 }
    if ($hasScenario -and $AllScenarios) { Write-Host "xrmrun: use -Scenario <name> or -AllScenarios, not both. $usage"; return 10 }
    if ($hasScenario -and -not $Scenario.Trim()) { Write-Host "xrmrun: -Scenario needs a scenario's name. $usage"; return 10 }
    # Spec 8.2: the bridge takes full paths only. A relative one is relative to the current folder.
    try { $full = [System.IO.Path]::GetFullPath([System.IO.Path]::Combine((Get-Location -PSProvider FileSystem).ProviderPath, $Path)) }
    catch { Write-Host "xrmrun: $Path isn't a valid path: $($_.Exception.Message)"; return 10 }
    if (-not (Test-Path -LiteralPath $full -PathType Leaf)) { Write-Host "xrmrun: script not found: $full"; return 10 }
    try { $text = [System.IO.File]::ReadAllText($full) }
    catch { Write-Host "xrmrun: can't read the script ${full}: $($_.Exception.Message)"; return 10 }
    # The first const TargetEnv line not commented out (spec 4.3, 7.7); its alias names the bridge.
    $m = [regex]::Match($text, '(?m)^(?:(?!//)[^\r\n])*?\bconst\s+string\s+TargetEnv\s*=\s*"([^"\r\n]*)"')
    $alias = if ($m.Success) { $m.Groups[1].Value.Trim() } else { '' }
    if (-not $alias) {
        Write-NoBridge "$full has no TargetEnv const, so there is no bridge to send it to. Add the alias of the connection it is for, such as: const string TargetEnv = `"dev`"; // @host"
        return 10
    }
    $bridge = @(Get-Bridges | Where-Object { $_.Live -and $_.Alias -eq $alias }) | Select-Object -First 1
    if (-not $bridge) {
        Write-NoBridge "no bridge is on for TargetEnv '$alias'. Turn it on in XrmRun (Policy tab of the connection whose alias is '$alias'), then retry."
        return 10
    }

    $codes = @{ Success = 0; Valid = 0; Failed = 1; CompileError = 2; Blocked = 3; Cancelled = 4; TimedOut = 5 }
    $resultPrefix = '{"type":"result","result":'
    $pipe = New-Object System.IO.Pipes.NamedPipeClientStream('.', $bridge.PipeName, [System.IO.Pipes.PipeDirection]::InOut)
    try {
        try { $pipe.Connect(5000) }
        catch { Write-Host "xrmrun: the bridge for '$alias' is listed but did not take the connection: $($_.Exception.Message)"; return 10 }
        $reader = New-Object System.IO.StreamReader($pipe, $utf8)
        $writer = New-Object System.IO.StreamWriter($pipe, $utf8)
        $writer.NewLine = "`n"; $writer.AutoFlush = $true
        $request = [ordered]@{ v = 1; cmd = $Command; path = $full; step = $(if ($Command -eq 'run') { $Step } else { $null }); all = ($Command -eq 'run' -and [bool]$All) }
        # The scenario fields only when asked, so a run without them is the request XrmRun has always taken.
        if ($hasScenario) { $request.scenario = $Scenario }
        if ($AllScenarios) { $request.allScenarios = $true }
        $writer.WriteLine(($request | ConvertTo-Json -Compress))

        $deadline = (Get-Date).AddSeconds($TimeoutSec)
        $runId = $null; $runFolder = $null
        $pending = $null
        while ($true) {
            if (-not $pending) { $pending = $reader.ReadLineAsync() }
            while (-not $pending.Wait(200)) {
                if ((Get-Date) -lt $deadline) { continue }
                # Spec 8.3: the CLI gives up and closes the connection (finally below); XrmRun cancels the run at its next safe point.
                Write-Host "xrmrun: no result within -TimeoutSec $TimeoutSec s. Closing the connection cancels the run in XrmRun at its next safe point."
                $timedOut = [ordered]@{ v = 1; status = 'TimedOut'; reason = "No result within -TimeoutSec $TimeoutSec s; the CLI closed the connection, which cancels the run in XrmRun."
                    env = $alias; mode = 'Bridge'; runId = $runId; runFolder = $runFolder }
                Write-Host ('XRMRUN-RESULT ' + ($timedOut | ConvertTo-Json -Compress))
                return 5
            }
            $line = $pending.Result; $pending = $null
            if ($null -eq $line) {
                Write-Host 'xrmrun: the bridge closed the connection before sending a result (XrmToolBox closed or crashed?). The run state is unknown: check XrmRun.'
                return 10
            }
            if (-not $line.Trim()) { continue }
            # The result is printed as the bridge sent it: reading it back into PowerShell objects would change dates and escapes.
            if ($line.StartsWith($resultPrefix, [System.StringComparison]::Ordinal) -and $line.EndsWith('}')) {
                $raw = $line.Substring($resultPrefix.Length, $line.Length - $resultPrefix.Length - 1)
                Write-Host "XRMRUN-RESULT $raw"
                $parsed = $(try { $raw | ConvertFrom-Json } catch { $null })
                $status = if ($parsed) { [string]$parsed.status } else { '' }
                # An XrmRun older than scenarios ignores the scenario fields and runs the file's own values: that is no answer.
                if ($parsed -and $parsed.runFolder) {
                    $names = @($parsed.PSObject.Properties | ForEach-Object { $_.Name })
                    if (($hasScenario -and $names -notcontains 'scenario') -or ($AllScenarios -and $names -notcontains 'scenarios')) {
                        Write-Host "xrmrun: this XrmRun doesn't know scenarios, so it ran the file's own values. Update XrmRun, then retry."
                        return 10
                    }
                }
                if ($codes.ContainsKey($status)) { return $codes[$status] }
                Write-Host "xrmrun: the result has an unknown status '$status'."
                return 10
            }
            $message = $(try { $line | ConvertFrom-Json } catch { $null })
            if (-not $message) { Write-Host "xrmrun: the bridge sent a line that isn't JSON: $line"; continue }
            switch ([string]$message.type) {
                'log' {
                    $logLine = [string]$message.line
                    # The run's first line names its run folder (spec 9): a TimedOut result can point to it.
                    if (-not $runFolder -and $logLine -match ('^Run (\S+) ' + $arrow + ' (.+)$')) { $runId = $Matches[1]; $runFolder = $Matches[2] }
                    if (-not $Quiet) { Write-Host $logLine }
                }
                'waiting' { Write-Host "(waiting: $($message.reason))" }
                # A result line written in another shape than the bridge writes today: printed as PowerShell reads it.
                'result' {
                    Write-Host ('XRMRUN-RESULT ' + ($message.result | ConvertTo-Json -Compress -Depth 20))
                    $status = [string]$message.result.status
                    if ($codes.ContainsKey($status)) { return $codes[$status] }
                    Write-Host "xrmrun: the result has an unknown status '$status'."
                    return 10
                }
            }
        }
    }
    finally { $pipe.Dispose() }
}

# Redirected output (an agent reading it) is written as UTF-8, so the log's non-ASCII characters arrive as they are.
$savedEncoding = $null
if ([Console]::IsOutputRedirected) { try { $savedEncoding = [Console]::OutputEncoding; [Console]::OutputEncoding = $utf8 } catch { $savedEncoding = $null } }
try {
    $code = switch ($Command) {
        'status' { Invoke-Status }
        { $_ -in 'validate', 'run' } { Invoke-Request }
        default { Write-Host $(if ($Command) { "xrmrun: unknown command '$Command'. $usage" } else { $usage }); 10 }
    }
}
catch {
    # Spec 6.8: no result is exit 10, never 1 (which reads as a Failed run).
    Write-Host "xrmrun: no result: $($_.Exception.Message)"
    $code = 10
}
finally { if ($savedEncoding) { try { [Console]::OutputEncoding = $savedEncoding } catch { } } }
exit $code
