# pwsh -File scripts\dev\run-bridge-check.ps1 [-Break bridgeswitch|guard|bridgerun|approval|publishlock|closingapproval]      (about 8 minutes; sends no mouse or keyboard input)
# The bridge check (spec 8.1 to 8.3, ADR-0003): builds XrmRun, starts the TEST XrmToolBox (.xtb\app) with XRMRUN_SELFTEST=bridge
# and XRMRUN_FAKE_SERVICE=1 (the fake connection is a confirmed Dev with alias dev and its bridge switch on, so it serves
# \\.\pipe\xrmrun-dev), then checks from outside: the discovery file, the pipe ACL read back, cli\xrmrun.ps1 in Windows
# PowerShell 5.1 (powershell.exe) AND PowerShell 7 (pwsh) (status; validate of a valid file -> exit 0 Valid, of a compile
# error -> exit 2 with the errors in the JSON, of a guarded call -> exit 3 Blocked by the code guard (spec 6.1, 7.6); real runs
# on the fake (spec 6.2, 8.2): a streamed run -> 0 with the full run.json (mode Bridge), ctx.Fail -> 1, a failing ctx.Expect -> 1
# with run.json checks (the step's and the cleanup's), a compile error -> 2,
# the code guard and a Layer A Deny -> 3, the user's Cancel in XrmRun -> 4, -Step 2 runs step 2 only; approvals (spec 7.3: the
# fake's Custom API cell is Approval for bridge runs, the self-test answers the dialog by file name): one "waiting: approval" line,
# approved -> 0, refused -> 3 Blocked (layer Approval), no answer -> 4 "Approval timed out" after the 3 s this check sets
# (XRMRUN_APPROVAL_TIMEOUT_MS), DryRun -> 0 and nothing asked; the CLI itself (spec 8.3): log lines stream over time, non-ASCII
# text reaches redirected output intact, -TimeoutSec -> 5 with a TimedOut result naming the run folder and that run ends Cancelled
# in XrmRun, a TargetEnv without a bridge -> 10, no TargetEnv -> 10 with how to fix it, relative paths, a RunAs outside the
# Bridge switches -> validate 3 (Layer A), -All with -Step -> 1 (refused), no path -> 10; -Quiet prints the result line alone (a
# quick run with its whole log in log.txt -> 0, a compile error -> 2, Layer A -> 3), the waiting line then the result on an
# approval (-> 0), and still says why at exit 10; scenarios (spec 4.6): validate lists them, -Scenario runs one with its values
# (the file unchanged, folder -<scenario>), -AllScenarios -Quiet prints the summary alone (Failed goes on -> 1), -Scenario with
# -AllScenarios -> 10, an unknown scenario -> 1, a scenario setting a @host const -> 2 (XR0003); the commands of docs/AGENT.md on the
# shipped samples (copied to samples\ in the repo folder, the tool's scripts folder here): each validates (consts, steps, includes),
# a missing @include -> 2 (XR0004 on its line), MigrateAccounts runs in DryRun with its CSV
# in files and its separator, then -Step 2 alone, OutboxSharePointTest runs with its cleanup and its included helper (run.json
# includes with the sha256, the copy under included/), CheckSalesRoles ends Blocked (exit 3) at
# its TryAs while RunAs is off for bridge runs, AccountNumberPluginTest (an included file, scenarios, checks) passes with the file's
# values and with -AllScenarios -Quiet (every scenario Success, -> 0); a planted stale discovery file (pid gone)
# flagged by status and run -> 10; a busy tab (a second run of the same file waits with a log line, then runs), two files at once
# (each runs in its own script tab, nothing waits), two connections at once (bridge.uat: a tab moves to the made-up Contoso UAT,
# alias uat, its switch on -> xrmrun-uat beside xrmrun-dev with its own discovery file, status lists both live, a run on each pipe
# at once lands on its own connection; bridge.uatclose: the last UAT tab closes -> its pipe and file go, dev stays), a client killed mid-run (the run ends
# Cancelled with the reason, the tab unlocks), raw protocol lines (malformed, unknown v or cmd, paths outside the repo
# folder or not full), a second test XrmToolBox on the same alias (it must report the conflict and leave the first serving),
# the Policy tab's switch off (pipe and discovery file gone, a request sent after on a connection opened before is refused,
# the CLI exits 10) and on again, closing the tool (discovery file gone). Session 2 kills XrmToolBox while one shell streams and
# the other waits for the tab: both CLIs must exit 10 at once, not hang, and status must flag the discovery file left behind as stale.
# The tool and this script talk through files in .xtb\selftest (see src\XrmRun.Plugin\SelfTest.cs, BridgeScenario).
# -Break bridgeswitch turns the switch off outside the Policy tab: the pipe stays up and the "switch off" checks FAIL, as expected.
# -Break guard ticks the Policy tab's Unrestricted code first: the guarded file is Valid and runs, so its checks FAIL, as expected.
# -Break bridgerun leaves the [bridge] prefix out of XrmRun's log for bridge runs: the run checks that read the tab's log FAIL.
# -Break approval leaves the fake's Custom API cell at Allow: nothing is asked, so the approve, refuse and timeout checks FAIL.
# Publish lock (spec 6.4): bridge.holdpublish makes another run on the fake's environment (as another tab's) hold the lock 6 s with
# its PublishAllXml; publish-wait.cs then gets one "waiting: publishLock" line and the log line, and exits 0 once the lock is
# free; publish-dry.cs (DryRun) doesn't wait; the user's Cancel while publish-cancel.cs waits -> exit 4.
# -Break publishlock gives each run an environment of its own: nothing waits, so the waiting and Cancel checks FAIL.
# Closing the tool also asks an approval question just before (queued, not shown yet): it must be refused at once.
# -Break closingapproval leaves it waiting, so that check FAILS.
# Only XrmToolBox processes under .xtb\app are ever killed. Results: console table and .xtb\selftest\bridge-check.json.
param([ValidateSet('', 'bridgeswitch', 'guard', 'bridgerun', 'approval', 'publishlock', 'closingapproval')][string]$Break = '')
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent | Split-Path -Parent
$app = Join-Path $repo '.xtb\app'
$exe = Join-Path $app 'XrmToolBox.exe'
$outDir = Join-Path $repo '.xtb\selftest'
$cli = Join-Path $repo 'cli\xrmrun.ps1'
$work = Join-Path $repo '.xtb\bridge-check'      # the tool's repo folder in this check (SelfTest.BridgeScenario)
$disc = Join-Path $env:LOCALAPPDATA 'XrmRun\bridges\dev.json'
$discUat = Join-Path $env:LOCALAPPDATA 'XrmRun\bridges\uat.json'
$pipeName = 'xrmrun-dev'
$uatPipe = 'xrmrun-uat'
$fakeUrl = 'https://contoso-dev.crm.example/'
$shells = [ordered]@{ 'PS 5.1' = (Get-Command powershell.exe).Source; 'PS 7' = (Get-Command pwsh.exe).Source }
$utf8 = New-Object System.Text.UTF8Encoding($false)

function Get-TestXtb { Get-Process XrmToolBox -ErrorAction SilentlyContinue | Where-Object { $_.Path -and $_.Path.StartsWith($app, 'OrdinalIgnoreCase') } }
function Test-Pipe([string]$name = $pipeName) { [bool](@([System.IO.Directory]::GetFiles('\\.\pipe\')) | Where-Object { $_.EndsWith('\' + $name, 'OrdinalIgnoreCase') }) }
if (Get-TestXtb) { Write-Host 'FAIL: a test XrmToolBox (.xtb\app) is already running; close it first.'; exit 2 }
foreach ($p in $pipeName, $uatPipe) { if (Test-Pipe $p) { Write-Host "FAIL: something already serves \\.\pipe\$p (another XrmRun with that alias?); close it first."; exit 2 } }

$results = [System.Collections.Generic.List[object]]::new()
function Check([string]$name, [bool]$ok, [string]$detail = '') {
    $results.Add([pscustomobject]@{ check = $name; ok = $ok; detail = $detail })
    Write-Host ("{0} {1}  {2}" -f $(if ($ok) { 'PASS' } else { 'FAIL' }), $name, $detail)
}

# ---- CLI process helpers: stdout lines are stamped when they arrive here ----
function Start-Cli([string]$shell, [string[]]$cliArgs, [string]$cwd = $repo) {
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = $shells[$shell]
    $psi.WorkingDirectory = $cwd
    $psi.StandardOutputEncoding = $utf8
    $quoted = $cliArgs | ForEach-Object { if ($_ -match '\s') { '"' + $_ + '"' } else { $_ } }
    # The agent snippet's command (AgentSetup.Command), which sets RemoteSigned for its own process. Nothing else sets a policy
    # (no PSExecutionPolicyPreference inherited), so on a Restricted machine this tests the command as an agent runs it.
    $psi.Arguments = '-NoProfile -ExecutionPolicy RemoteSigned -File "' + $cli + '" ' + ($quoted -join ' ')
    [void]$psi.EnvironmentVariables.Remove('PSExecutionPolicyPreference')
    $psi.UseShellExecute = $false; $psi.CreateNoWindow = $true
    $psi.RedirectStandardOutput = $true; $psi.RedirectStandardError = $true
    $p = [System.Diagnostics.Process]::Start($psi)
    [pscustomobject]@{ Shell = $shell; Args = ($cliArgs -join ' '); Proc = $p; T0 = [DateTime]::UtcNow; Lines = [System.Collections.Generic.List[object]]::new(); Task = $null; Eof = $false; Err = $p.StandardError.ReadToEndAsync(); ExitT = $null; Exit = $null }
}
function Step-Cli($h) {
    if ($h.Eof) { return }
    if (-not $h.Task) { $h.Task = $h.Proc.StandardOutput.ReadLineAsync() }
    if ($h.Task.Wait(20)) {
        $l = $h.Task.Result; $h.Task = $null
        if ($null -eq $l) { $h.Eof = $true } else { $h.Lines.Add([pscustomobject]@{ t = [Math]::Round(([DateTime]::UtcNow - $h.T0).TotalSeconds, 2); text = $l }) }
    }
}
function Wait-Cli($handles, [int]$timeoutSec) {
    $deadline = (Get-Date).AddSeconds($timeoutSec)
    while ((Get-Date) -lt $deadline -and ($handles | Where-Object { -not $_.Eof })) { foreach ($h in $handles) { Step-Cli $h } }
    foreach ($h in $handles) {
        if (-not $h.Proc.WaitForExit(3000)) { $h.Proc.Kill(); $h.Exit = -999 } else { $h.Exit = $h.Proc.ExitCode }
        $h.ExitT = [Math]::Round(([DateTime]::UtcNow - $h.T0).TotalSeconds, 2)
    }
}
function Run-Cli([string]$shell, [string[]]$cliArgs, [int]$timeoutSec = 60, [string]$cwd = $repo) { $h = Start-Cli $shell $cliArgs $cwd; Wait-Cli @($h) $timeoutSec; $h }
function Show-Cli($h, [int]$max = 12) {
    Write-Host "    --- [$($h.Shell)] xrmrun.ps1 $($h.Args)  =>  exit $($h.Exit) after $($h.ExitT) s"
    $h.Lines | Select-Object -First $max | ForEach-Object { Write-Host ("    +{0,5} s | {1}" -f $_.t, $_.text) }
    if ($h.Lines.Count -gt $max) { Write-Host "    ... ($($h.Lines.Count) lines)" }
}
function Text($h) { ($h.Lines.text -join ' ') }
function ResultOf($h) {
    $r = $h.Lines | Where-Object { $_.text -like 'XRMRUN-RESULT *' } | Select-Object -Last 1
    if ($r -and $h.Lines[-1].text -eq $r.text) { $r.text.Substring(14) | ConvertFrom-Json } else { $null }
}

# ---- raw protocol client: one line out, every line back until the bridge closes ----
function Open-Raw {
    $c = New-Object System.IO.Pipes.NamedPipeClientStream('.', $pipeName, [System.IO.Pipes.PipeDirection]::InOut)
    $c.Connect(5000)
    $c
}
function Send-Raw($c, [string]$line) {
    $w = New-Object System.IO.StreamWriter($c, $utf8); $w.NewLine = "`n"; $w.AutoFlush = $true
    $w.WriteLine($line)
    $r = New-Object System.IO.StreamReader($c, $utf8)
    $lines = @()
    $deadline = (Get-Date).AddSeconds(10)
    while ((Get-Date) -lt $deadline) {
        $t = $r.ReadLineAsync()
        if (-not $t.Wait(10000)) { break }
        if ($null -eq $t.Result) { break }
        $lines += $t.Result
    }
    $lines
}
function Ask-Raw([string]$line) { $c = Open-Raw; try { Send-Raw $c $line } finally { $c.Dispose() } }
function Request([string]$cmd, [string]$path, $step = $null, [bool]$all = $false) { [ordered]@{ v = 1; cmd = $cmd; path = $path; step = $step; all = $all } | ConvertTo-Json -Compress }

# ---- XrmToolBox helpers ----
function Start-TestXtb([string]$scenario) {
    $env:XRMRUN_SELFTEST = $scenario
    $env:XRMRUN_FAKE_SERVICE = '1'
    $env:XRMRUN_APPROVAL_TIMEOUT_MS = '3000'
    if ($Break) { $env:XRMRUN_SELFTEST_BREAK = $Break }
    try { Start-Process $exe -ArgumentList "/overridepath:`"$(Join-Path $repo '.xtb\root')`"", '/plugin:"XrmRun"' -WindowStyle Minimized -PassThru }
    finally { Remove-Item Env:XRMRUN_SELFTEST, Env:XRMRUN_FAKE_SERVICE, Env:XRMRUN_APPROVAL_TIMEOUT_MS, Env:XRMRUN_SELFTEST_BREAK -ErrorAction SilentlyContinue }
}
# A file the tool may write (bridge.approval.json), read and deleted; null when it doesn't come within the wait.
function Read-Json([string]$name, [int]$timeoutSec = 5) {
    $file = Join-Path $outDir $name
    $deadline = (Get-Date).AddSeconds($timeoutSec)
    while (-not (Test-Path $file) -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 100 }
    if (-not (Test-Path $file)) { return $null }
    Start-Sleep -Milliseconds 100
    $json = Get-Content $file -Raw | ConvertFrom-Json
    Remove-Item $file -Force
    $json
}
function Wait-Json([string]$name, [int]$timeoutSec = 30) {
    $file = Join-Path $outDir $name
    $deadline = (Get-Date).AddSeconds($timeoutSec)
    while (-not (Test-Path $file) -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 200 }
    if (-not (Test-Path $file)) { throw "the tool wrote no $name within $timeoutSec s" }
    Start-Sleep -Milliseconds 200
    Get-Content $file -Raw | ConvertFrom-Json
}
function Send-Command([string]$name) { New-Item (Join-Path $outDir $name) -ItemType File -Force | Out-Null }
function Start-Bridge-Session {
    Remove-Item "$outDir\bridge*" -Force -ErrorAction SilentlyContinue
    $p = Start-TestXtb 'bridge'
    $ready = Wait-Json 'bridge.ready.json' 120
    [pscustomobject]@{ Proc = $p; Ready = $ready }
}
function Stop-TestXtb { Get-TestXtb | ForEach-Object { Stop-Process -Id $_.Id -Force } }

try {
    New-Item -ItemType Directory $outDir, $work -Force | Out-Null
    # Streaming (spec 8.2, 8.3): real runs that log one line every 500 ms (6, 12 and 240 lines), with Cancel's safe points.
    foreach ($n in @(@('hello-slow', 6), @('hello-long', 12), @('hello-endless', 240))) {
        Set-Content (Join-Path $work "$($n[0]).cs") "using XrmRun;`r`npublic class Hello : IScript`r`n{`r`n    const string TargetEnv = `"dev`"; // @host`r`n    public void Run(Ctx ctx) { for (var i = 1; i <= $($n[1]); i++) { ctx.Log(`"[bridge-check `" + i + `"/$($n[1])] at `" + System.DateTime.UtcNow.ToString(`"HH:mm:ss.fff`")); ctx.CheckCancel(); System.Threading.Thread.Sleep(500); } }`r`n}" -Encoding UTF8
    }
    # No TargetEnv (only a commented-out one): the CLI can't tell which bridge to use. RunAs on Dev, where the Bridge switch is off.
    Set-Content (Join-Path $work 'no-target.cs') "using XrmRun;`r`npublic class Hello : IScript`r`n{`r`n    // const string TargetEnv = `"dev`"; // @host`r`n    public void Run(Ctx ctx) { }`r`n}" -Encoding UTF8
    Set-Content (Join-Path $work 'run-as.cs') "using XrmRun;`r`npublic class Hello : IScript`r`n{`r`n    const string TargetEnv = `"dev`"; // @host`r`n    const string RunAs = `"anna@contoso.example`"; // @host type=user`r`n    public void Run(Ctx ctx) { }`r`n}" -Encoding UTF8
    New-Item -ItemType Directory (Join-Path $work 'sub') -Force | Out-Null
    # Validate (spec 6.1): one const and two steps; a compile error on line 7; a System.Net call on line 7 the code guard refuses.
    Set-Content (Join-Path $work 'Hello.cs') "using XrmRun;`r`npublic class Hello : IScript`r`n{`r`n    const string TargetEnv = `"dev`"; // @host`r`n    [Step(1, `"Say hello`")] public void Greet(Ctx ctx) { ctx.Log(`"hello`"); }`r`n    [Step(2, `"Say bye`")] public void Bye(Ctx ctx) { ctx.Log(`"bye`"); }`r`n}" -Encoding UTF8
    foreach ($n in @(@('broken', 'int x = ;'), @('guarded', 'var web = new System.Net.WebClient();'))) {
        Set-Content (Join-Path $work "$($n[0]).cs") "using XrmRun;`r`npublic class Checked : IScript`r`n{`r`n    const string TargetEnv = `"dev`"; // @host`r`n    public void Run(Ctx ctx)`r`n    {`r`n        $($n[1])`r`n    }`r`n}" -Encoding UTF8
    }
    Set-Content (Join-Path $work 'ghost.cs') "public class Ghost { const string TargetEnv = `"ghost`"; // @host`r`n}" -Encoding UTF8
    # Real runs on the fake (spec 6.2): run-ok streams 4 lines over 1.6 s in step 1, then step 2; run-fail calls ctx.Fail; run-blocked
    # sends PublishAllXml, which the Dev Bridge column (Data preset) denies; run-busy runs 3 s, run-wait 60 s, both with Cancel's safe points.
    $real = [ordered]@{
        'run-ok'      = "    [Step(1, `"Stream`")] public void Stream(Ctx ctx) { for (var i = 1; i <= 4; i++) { ctx.Log(`"[real-run `" + i + `"/4]`"); System.Threading.Thread.Sleep(400); } }`r`n    [Step(2, `"Bye`")] public void Bye(Ctx ctx) { ctx.Log(`"[real-run bye]`"); }"
        'run-fail'    = "    public void Run(Ctx ctx) { ctx.Fail(`"Contoso check failed`"); }"
        # ctx.Expect (spec 5, 8.4): step 1 makes two checks, the second fails; step 2 is skipped; the cleanup's check holds.
        'run-checks'  = "    [Step(1, `"Assert`")] public void Assert(Ctx ctx) { ctx.Expect(true, `"a child outbox appears`"); ctx.Expect(false, `"the child targets Outlook`"); ctx.Log(`"[checks] went on`"); }`r`n    [Step(2, `"Report`")] public void Report(Ctx ctx) { ctx.Log(`"[checks] report`"); }`r`n    [Cleanup] public void Clean(Ctx ctx) { ctx.Expect(true, `"nothing left behind`"); }"
        'run-blocked' = "    public void Run(Ctx ctx) { ctx.Service.Execute(new OrganizationRequest(`"PublishAllXml`")); }"
        'run-busy'    = "    public void Run(Ctx ctx) { for (var i = 0; i < 30; i++) { if (i % 10 == 0) ctx.Log(`"[real-wait `" + i + `"]`"); ctx.CheckCancel(); System.Threading.Thread.Sleep(100); } }"
        'run-wait'    = "    public void Run(Ctx ctx) { for (var i = 0; i < 600; i++) { if (i % 10 == 0) ctx.Log(`"[real-wait `" + i + `"]`"); ctx.CheckCancel(); System.Threading.Thread.Sleep(100); } }"
        # Approvals: contoso_RecalculateScore is one of the fake's Custom APIs; the self-test approves approve-ok, refuses
        # approve-refuse, leaves approve-wait unanswered; approve-dry simulates it under DryRun (the fake's default, so the others turn it off).
        'approve-ok'     = "    const bool DryRun = false; // @host`r`n    public void Run(Ctx ctx) { ctx.Service.Execute(new OrganizationRequest(`"contoso_RecalculateScore`")); ctx.Service.Execute(new OrganizationRequest(`"contoso_RecalculateScore`")); ctx.Log(`"[approval] sent twice`"); }"
        'approve-refuse' = "    const bool DryRun = false; // @host`r`n    public void Run(Ctx ctx) { ctx.Service.Execute(new OrganizationRequest(`"contoso_RecalculateScore`")); ctx.Log(`"[approval] sent`"); }"
        'approve-wait'   = "    const bool DryRun = false; // @host`r`n    public void Run(Ctx ctx) { ctx.Service.Execute(new OrganizationRequest(`"contoso_RecalculateScore`")); ctx.Log(`"[approval] sent`"); }"
        'approve-wait-cancel' = "    const bool DryRun = false; // @host`r`n    public void Run(Ctx ctx) { ctx.Service.Execute(new OrganizationRequest(`"contoso_RecalculateScore`")); ctx.Log(`"[approval] sent`"); }"
        'approve-dry'    ="    const bool DryRun = true; // @host`r`n    public void Run(Ctx ctx) { ctx.Service.Execute(new OrganizationRequest(`"contoso_RecalculateScore`")); ctx.Log(`"[approval] simulated`"); }"
        # Publish lock (spec 6.4): each sends PublishAllXml while another run on the environment holds the lock (bridge.holdpublish).
        'publish-wait'   = "    const bool DryRun = false; // @host`r`n    public void Run(Ctx ctx) { ctx.Service.Execute(new OrganizationRequest(`"PublishAllXml`")); ctx.Log(`"[publish] done`"); }"
        'publish-cancel' = "    const bool DryRun = false; // @host`r`n    public void Run(Ctx ctx) { ctx.Service.Execute(new OrganizationRequest(`"PublishAllXml`")); ctx.Log(`"[publish] done`"); }"
        'publish-dry'    = "    const bool DryRun = true; // @host`r`n    public void Run(Ctx ctx) { ctx.Service.Execute(new OrganizationRequest(`"PublishAllXml`")); ctx.Log(`"[publish] simulated`"); }"
    }
    foreach ($n in $real.Keys) {
        Set-Content (Join-Path $work "$n.cs") "using Microsoft.Xrm.Sdk;`r`nusing XrmRun;`r`npublic class Checked : IScript`r`n{`r`n    const string TargetEnv = `"dev`"; // @host`r`n$($real[$n])`r`n}" -Encoding UTF8
    }
    # Scenarios (spec 4.6): three value sets of the same check; Outlook's fails. scenarios-bad sets a @host const on line 2.
    Set-Content (Join-Path $work 'scenarios.cs') "using XrmRun;`r`n[Scenario(`"SharePoint`")]`r`n[Scenario(`"Outlook`", `"Target=Outlook`")]`r`n[Scenario(`"Slow flow`", `"TimeoutSec=300`")]`r`npublic class Outbox : IScript`r`n{`r`n    const string TargetEnv = `"dev`"; // @host`r`n    const int TimeoutSec = 120; // @param min=10 max=600`r`n    const string Target = `"SharePoint`"; // @param options=SharePoint|Outlook`r`n    [Step(1, `"Check`")] public void Check(Ctx ctx) { ctx.Log(`"[scenario] `" + Target + `" `" + TimeoutSec); ctx.Expect(Target == `"SharePoint`", `"the child targets SharePoint`"); }`r`n}" -Encoding UTF8
    Set-Content (Join-Path $work 'scenarios-bad.cs') "using XrmRun;`r`n[Scenario(`"Prod check`", `"DryRun=false`")]`r`npublic class Outbox : IScript`r`n{`r`n    const string TargetEnv = `"dev`"; // @host`r`n    public void Run(Ctx ctx) { }`r`n}" -Encoding UTF8
    # Two connections (spec 8.1, 10.2): uat-hello.cs runs on the made-up Contoso UAT's pipe, logging 4 lines over 1.6 s.
    Set-Content (Join-Path $work 'uat-hello.cs') "using XrmRun;`r`npublic class Hello : IScript`r`n{`r`n    const string TargetEnv = `"uat`"; // @host`r`n    public void Run(Ctx ctx) { for (var i = 1; i <= 4; i++) { ctx.Log(`"[uat-run `" + i + `"/4]`"); System.Threading.Thread.Sleep(400); } }`r`n}" -Encoding UTF8
    foreach ($f in $disc, $discUat) { if (Test-Path $f) { Remove-Item $f -Force; Write-Host "Removed a stale $(Split-Path $f -Leaf) discovery file left by an earlier run." } }

    Write-Host 'Building...'
    $b = & dotnet build (Join-Path $repo 'src\XrmRun.Plugin\XrmRun.Plugin.csproj') -c Debug --nologo -v q 2>&1
    if ($LASTEXITCODE -ne 0) { $b | Where-Object { $_ -match ' error ' } | Select-Object -First 15 | Write-Host; throw 'build failed' }
    # As run-xtb-selftest.ps1: only "XrmRun" in the test copy, and no "close tabs?" question when the tool closes itself.
    $plugins = Join-Path $repo '.xtb\root\Plugins'
    $spike = @('XrmRun.Spike.dll', 'XrmRun.Spike.pdb') | ForEach-Object { Join-Path $plugins $_ } | Where-Object { Test-Path $_ }
    if ($spike) { $spike | Remove-Item -Force; Remove-Item (Join-Path $plugins 'manifest.json') -Force -ErrorAction SilentlyContinue }
    $settings = Join-Path $repo '.xtb\root\Settings\XrmToolBox.Settings.xml'
    if (Test-Path $settings) {
        $x = Get-Content $settings -Raw
        $x2 = $x -replace '<CloseEachPluginSilently>false</CloseEachPluginSilently>', '<CloseEachPluginSilently>true</CloseEachPluginSilently>' -replace '<CloseOpenedPluginsSilently>false</CloseOpenedPluginsSilently>', '<CloseOpenedPluginsSilently>true</CloseOpenedPluginsSilently>'
        if ($x2 -ne $x) { Set-Content $settings $x2 -NoNewline -Encoding UTF8 }
    }

    Write-Host "`n== Session 1: the fake connection's bridge =="
    $s1 = Start-Bridge-Session
    $ready = $s1.Ready
    Check 'bridge on, toolbar shows the pipe' ($ready.on -and $ready.state -eq "Bridge on · \\.\pipe\$pipeName") "[$($ready.state)], pid $($ready.pid)"
    $d = if (Test-Path $disc) { Get-Content $disc -Raw | ConvertFrom-Json } else { $null }
    if ($d) { Write-Host '    discovery file content (no secrets):'; Write-Host ('    ' + (Get-Content $disc -Raw)) }
    $keys = if ($d) { @($d.PSObject.Properties.Name) -join ',' } else { '' }
    Check 'discovery file: exactly alias, pipe, connectionName, url, tag, pid, startedUtc' ($keys -eq 'alias,pipe,connectionName,url,tag,pid,startedUtc') $keys
    # PowerShell 7's ConvertFrom-Json already turns the ISO date into a DateTime.
    $started = if (-not $d) { [DateTime]::MinValue } elseif ($d.startedUtc -is [DateTime]) { $d.startedUtc.ToUniversalTime() } else { [DateTime]::Parse([string]$d.startedUtc, [Globalization.CultureInfo]::InvariantCulture, [Globalization.DateTimeStyles]::AdjustToUniversal) }
    Check 'discovery file: dev, its pipe, Contoso Dev, the fake URL, Dev, the XrmToolBox pid, started in the last 3 minutes' ($d -and $d.alias -eq 'dev' -and $d.pipe -eq "\\.\pipe\$pipeName" -and $d.connectionName -eq 'Contoso Dev' -and $d.url -eq $fakeUrl -and $d.tag -eq 'Dev' -and $d.pid -eq $ready.pid -and $started -gt [DateTime]::UtcNow.AddMinutes(-3)) "pid $($d.pid) vs $($ready.pid), started $started"

    Write-Host "`n-- ACL read-back (Windows PowerShell 5.1, client opens the pipe with READ_CONTROL) --"
    $aclJson = & powershell.exe -NoProfile -ExecutionPolicy RemoteSigned -File (Join-Path $PSScriptRoot 'read-pipe-acl.ps1') -Pipe $pipeName
    Write-Host "    $aclJson"
    $acl = $aclJson | ConvertFrom-Json
    $allow = @($acl.rules | Where-Object type -eq 'Allow'); $deny = @($acl.rules | Where-Object type -eq 'Deny')
    Check "ACL: exactly one Allow rule, for the current user ($($acl.currentUser))" ($allow.Count -eq 1 -and $allow[0].sid -eq $acl.currentSid) (($acl.rules | ForEach-Object { "$($_.type) $($_.identity) [$($_.rights)]" }) -join '; ')
    Check 'ACL: no rule for Everyone / Users / Authenticated Users / SYSTEM / Administrators' (-not ($acl.rules | Where-Object { $_.type -eq 'Allow' -and $_.sid -in 'S-1-1-0', 'S-1-5-11', 'S-1-5-32-545', 'S-1-5-18', 'S-1-5-32-544' })) ''
    Check 'ACL: network logons explicitly denied' ([bool]($deny | Where-Object sid -eq 'S-1-5-2')) ''
    Write-Host '    Not tested: a connection from a second Windows user (needs a second local account). The DACL above is the evidence.'

    foreach ($sh in $shells.Keys) {
        Write-Host "`n-- $sh ($($shells[$sh])) --"
        $h = Run-Cli $sh @('status'); Show-Cli $h
        Check "[$sh] status lists dev as live, exit 0" ($h.Exit -eq 0 -and (Text $h) -match 'dev\s+\\\\\.\\pipe\\xrmrun-dev' -and (Text $h) -match 'live') ''
        $h = Run-Cli $sh @('validate', (Join-Path $work 'Hello.cs')); Show-Cli $h 4
        $r = ResultOf $h
        Check "[$sh] validate a valid file -> exit 0, Valid with 1 const and 2 steps, no run folder" ($h.Exit -eq 0 -and $r.status -eq 'Valid' -and $r.constCount -eq 1 -and $r.stepCount -eq 2 -and $r.mode -eq 'Bridge' -and $r.env -eq 'dev' -and $r.file -eq 'Hello.cs' -and $null -eq $r.runFolder) "$($r.status), consts $($r.constCount), steps $($r.stepCount)"
        $h = Run-Cli $sh @('validate', (Join-Path $work 'broken.cs')); Show-Cli $h 4
        $r = ResultOf $h
        $e = @($r.compileErrors)
        Check "[$sh] validate a compile error -> exit 2, CompileError with code, line, column and message in the JSON" ($h.Exit -eq 2 -and $r.status -eq 'CompileError' -and $e.Count -eq 1 -and $e[0].code -eq 'CS1525' -and $e[0].line -eq 7 -and $e[0].column -gt 0 -and $e[0].message) "$($r.status): $($e | ForEach-Object { "$($_.code) ($($_.line),$($_.column)) $($_.message)" })"
        $h = Run-Cli $sh @('validate', (Join-Path $work 'guarded.cs')); Show-Cli $h 6
        $r = ResultOf $h
        Check "[$sh] validate a guarded call -> exit 3, Blocked by the code guard with the rule and source line" ($h.Exit -eq 3 -and $r.status -eq 'Blocked' -and $r.blocked.layer -eq 'Guard' -and $r.blocked.rule -eq 'System.Net (HTTP, sockets) is not allowed in bridge runs' -and $r.blocked.request -eq 'line 7, var web = new System.Net.WebClient()' -and (Text $h) -match 'Unrestricted code' -and (Text $h) -match 'not a sandbox') "$($r.status) $($r.blocked.layer): $($r.blocked.rule) / $($r.blocked.request)"
        # Real runs on the fake (spec 6.2, 8.2, 8.4): the log streams as the run goes, the result is the full run.json.
        $h = Run-Cli $sh @('run', (Join-Path $work 'run-ok.cs')); Show-Cli $h 8
        $r = ResultOf $h
        $logs = @($h.Lines | Where-Object { $_.text -like '[[]real-run*' })
        $spread = if ($logs.Count -ge 2) { [Math]::Round($logs[-1].t - $logs[0].t, 2) } else { 0 }
        $keys = if ($r) { @($r.PSObject.Properties.Name) -join ',' } else { '' }
        $steps = if ($r) { (@($r.steps) | ForEach-Object { "$($_.n) $($_.status)" }) -join ', ' } else { '' }
        Check "[$sh] real run streams $($logs.Count) lines over $spread s, then the full run.json: exit 0, mode Bridge, tag Dev, steps $steps" ($h.Exit -eq 0 -and $logs.Count -eq 5 -and $spread -ge 1 -and $r.status -eq 'Success' -and $r.mode -eq 'Bridge' -and $r.env -eq 'dev' -and $r.connection -eq 'Contoso Dev' -and $r.tag -eq 'Dev' -and $r.file -eq 'run-ok.cs' -and $r.runId -and $r.runFolder -match 'run-ok' -and $steps -eq '1 Success, 2 Success' -and $keys -match 'externalSends' -and $keys -match 'writes' -and -not ($h.Lines.text -like '[[]bridge]*')) $keys
        $h = Run-Cli $sh @('run', (Join-Path $work 'run-ok.cs'), '-Step', '2'); Show-Cli $h 4
        $r = ResultOf $h
        $steps = if ($r) { (@($r.steps) | ForEach-Object { "$($_.n) $($_.status)" }) -join ', ' } else { '' }
        Check "[$sh] run -Step 2 -> exit 0, step 2 alone ran ($steps)" ($h.Exit -eq 0 -and $steps -eq '1 Skipped, 2 Success' -and (Text $h) -match '\[real-run bye\]' -and (Text $h) -notmatch '\[real-run 1/4\]') $steps
        $h = Run-Cli $sh @('run', (Join-Path $work 'run-fail.cs')); Show-Cli $h 4
        $r = ResultOf $h
        Check "[$sh] run with ctx.Fail -> exit 1, Failed with the message" ($h.Exit -eq 1 -and $r.status -eq 'Failed' -and $r.errors[0].message -eq 'Contoso check failed') "$($r.status): $($r.errors[0].message)"
        $h = Run-Cli $sh @('run', (Join-Path $work 'run-checks.cs')); Show-Cli $h 8
        $r = ResultOf $h
        $checks = if ($r) { (@($r.checks) | ForEach-Object { "$(if ($null -eq $_.step -and $_.cleanup) { 'cleanup' } else { $_.step }) $($_.message) $($_.ok)" }) -join ', ' } else { '' }
        $steps = if ($r) { (@($r.steps) | ForEach-Object { "$($_.n) $($_.status)" }) -join ', ' } else { '' }
        Check "[$sh] run with a failing ctx.Expect -> exit 1, the step goes on then fails, the check lines stream, checks in the result" ($h.Exit -eq 1 -and $r.status -eq 'Failed' -and $r.errors[0].message -eq '1 of 2 checks failed: the child targets Outlook' -and $r.errors[0].step -eq 1 -and $steps -eq '1 Failed, 2 Skipped' -and $r.cleanup.status -eq 'Success' -and $checks -eq '1 a child outbox appears True, 1 the child targets Outlook False, cleanup nothing left behind True' -and (Text $h) -match ([string][char]0x2717 + ' the child targets Outlook') -and (Text $h) -match ([string][char]0x2713 + ' nothing left behind') -and (Text $h) -match '\[checks\] went on' -and (Text $h) -notmatch '\[checks\] report') "$($r.errors[0].message); steps $steps; checks $checks"
        $h = Run-Cli $sh @('run', (Join-Path $work 'broken.cs')); Show-Cli $h 4
        $r = ResultOf $h
        Check "[$sh] run of a compile error -> exit 2, CompileError with a run folder" ($h.Exit -eq 2 -and $r.status -eq 'CompileError' -and @($r.compileErrors)[0].code -eq 'CS1525' -and $r.runFolder) "$($r.status), folder $($r.runFolder)"
        $h = Run-Cli $sh @('run', (Join-Path $work 'guarded.cs')); Show-Cli $h 6
        $r = ResultOf $h
        Check "[$sh] run of a guarded call -> exit 3, Blocked by the code guard" ($h.Exit -eq 3 -and $r.status -eq 'Blocked' -and $r.blocked.layer -eq 'Guard' -and $r.blocked.request -eq 'line 7, var web = new System.Net.WebClient()') "$($r.status) $($r.blocked.layer): $($r.blocked.rule)"
        $h = Run-Cli $sh @('run', (Join-Path $work 'run-blocked.cs')); Show-Cli $h 6
        $r = ResultOf $h
        Check "[$sh] run sending PublishAllXml -> exit 3, Blocked by Layer A for bridge runs" ($h.Exit -eq 3 -and $r.blocked.layer -eq 'A' -and $r.blocked.rule -eq 'Solution = Deny for bridge runs' -and (Text $h) -match 'Solution / publish' -and (Text $h) -match 'Bridge, or run it manually') "$($r.blocked.layer): $($r.blocked.rule)"
        # Approvals (spec 7.3, 8.2, 8.3): the run pauses before its first Custom API call, the client hears it waits, the dialog answers.
        $asking = 'Waiting for approval in XrmRun: contoso_RecalculateScore (category CustomAPI).'
        $h = Run-Cli $sh @('run', (Join-Path $work 'approve-ok.cs')); Show-Cli $h 8
        $r = ResultOf $h
        $dlg = Read-Json 'bridge.approval.json'
        if ($dlg) { Write-Host "    dialog [$($dlg.title)]:"; ([string]$dlg.text -split "`n") | ForEach-Object { Write-Host "    | $_" } }
        $waits = @($h.Lines | Where-Object { $_.text -eq '(waiting: approval)' }).Count
        $asked = @($h.Lines | Where-Object { $_.text -eq $asking }).Count
        Check "[$sh] a Custom API in an Approval cell: one waiting line, the log says so, approved -> exit 0, asked once for two calls" ($h.Exit -eq 0 -and $r.status -eq 'Success' -and $waits -eq 1 -and $asked -eq 1 -and (Text $h) -match 'Approved in XrmRun' -and (Text $h) -match '\[approval\] sent twice' -and $dlg.approved -and $dlg.script -eq 'approve-ok.cs') "waiting lines $waits, asked $asked, $($r.status)"
        $h = Run-Cli $sh @('run', (Join-Path $work 'approve-refuse.cs')); Show-Cli $h 8
        $r = ResultOf $h
        $dlg = Read-Json 'bridge.approval.json'
        $waits = @($h.Lines | Where-Object { $_.text -eq '(waiting: approval)' }).Count
        Check "[$sh] refused -> exit 3, Blocked by the Approval layer, the Custom API never sent" ($h.Exit -eq 3 -and $r.status -eq 'Blocked' -and $r.blocked.layer -eq 'Approval' -and $r.blocked.rule -eq 'CustomAPI = Approval for bridge runs, not approved in XrmRun' -and $waits -eq 1 -and (Text $h) -notmatch '\[approval\] sent' -and (Text $h) -match 'BLOCKED by approval' -and $dlg -and -not $dlg.approved) "$($r.status) $($r.blocked.layer): $($r.blocked.rule)"
        $h = Run-Cli $sh @('run', (Join-Path $work 'approve-wait.cs')); Show-Cli $h 8
        $r = ResultOf $h
        $dlg = Read-Json 'bridge.approval.json'
        Check "[$sh] no answer -> exit 4 after the check's 3 s timeout, Cancelled 'Approval timed out', the dialog withdrawn" ($h.Exit -eq 4 -and $r.status -eq 'Cancelled' -and $r.reason -eq 'Approval timed out' -and $h.ExitT -ge 3 -and $h.ExitT -lt 20 -and (Text $h) -notmatch '\[approval\] sent' -and $dlg.withdrawn) "exit $($h.Exit) after $($h.ExitT) s, $($r.reason), withdrawn $($dlg.withdrawn)"
        Send-Command 'bridge.state'
        $tab = Wait-Json 'bridge.state.json'; Remove-Item (Join-Path $outDir 'bridge.state.json') -Force
        # The user's Cancel in XrmRun while the run waits for the answer (the dialog is not modal, so the button stays usable).
        $h = Start-Cli $sh @('run', (Join-Path $work 'approve-wait-cancel.cs'))
        $until = (Get-Date).AddSeconds(20)
        while ((Get-Date) -lt $until -and -not ($h.Lines | Where-Object { $_.text -eq '(waiting: approval)' })) { Step-Cli $h }
        Send-Command 'bridge.cancel'
        $clicked = Wait-Json 'bridge.cancel.json'; Remove-Item (Join-Path $outDir 'bridge.cancel.json') -Force
        Wait-Cli @($h) 30; Show-Cli $h 6
        $r = ResultOf $h
        $dlg = Read-Json 'bridge.approval.json'
        Check "[$sh] the user's Cancel while it waits for approval -> exit 4, Cancelled by the user before the timeout, the dialog withdrawn" ($clicked.clicked -and $h.Exit -eq 4 -and $r.reason -eq 'Cancelled by the user' -and $h.ExitT -lt 3 -and $dlg.withdrawn -and (Text $h) -notmatch '\[approval\] sent') "exit $($h.Exit) after $($h.ExitT) s, $($r.reason), withdrawn $($dlg.withdrawn)"
        Check "[$sh] XrmRun's log shows the wait and the timeout as [bridge] lines" (([string]$tab.log) -match [regex]::Escape("[bridge] $asking") -and ([string]$tab.log) -match [regex]::Escape('[bridge] Approval timed out: no answer in XrmRun within 3 seconds.')) "status [$($tab.statusText)]"
        $h = Run-Cli $sh @('run', (Join-Path $work 'approve-dry.cs')); Show-Cli $h 4
        $dlg = Read-Json 'bridge.approval.json' 1
        Check "[$sh] DryRun simulates the Custom API -> exit 0, nothing asked, no waiting line" ($h.Exit -eq 0 -and (Text $h) -notmatch 'waiting' -and (Text $h) -match '\[dry-run\] contoso_RecalculateScore' -and -not $dlg) ''
        # Publish lock (spec 6.4, 8.2): another run on the same environment (as another tab's) holds it for 6 s with its PublishAllXml.
        $holding = 'Waiting for publish lock: PublishAllXml goes out once PublishAllXml of other-tab-deploy ends (one Solution request at a time on this environment).'
        Send-Command 'bridge.holdpublish'
        $hold = Wait-Json 'bridge.holdpublish.json'; Remove-Item (Join-Path $outDir 'bridge.holdpublish.json') -Force
        $h = Run-Cli $sh @('run', (Join-Path $work 'publish-wait.cs')); Show-Cli $h 8
        $r = ResultOf $h
        $waits = @($h.Lines | Where-Object { $_.text -eq '(waiting: publishLock)' }).Count
        $asked = @($h.Lines | Where-Object { $_.text -eq $holding }).Count
        Check "[$sh] the publish lock held by another run: one 'waiting: publishLock' line, the log says so, exit 0 once it is free" ($hold.held -and $h.Exit -eq 0 -and $r.status -eq 'Success' -and $waits -eq 1 -and $asked -eq 1 -and (Text $h) -match 'Publish lock free: PublishAllXml goes out\.' -and (Text $h) -match '\[publish\] done' -and $h.ExitT -ge 2) "held $($hold.held), waiting lines $waits, log line $asked, exit $($h.Exit) after $($h.ExitT) s"
        Send-Command 'bridge.holdpublish'
        $hold = Wait-Json 'bridge.holdpublish.json'; Remove-Item (Join-Path $outDir 'bridge.holdpublish.json') -Force
        $h = Run-Cli $sh @('run', (Join-Path $work 'publish-dry.cs')); Show-Cli $h 4
        Check "[$sh] DryRun simulates PublishAllXml while the lock is held -> exit 0, no waiting line" ($hold.held -and $h.Exit -eq 0 -and (Text $h) -notmatch 'aiting' -and (Text $h) -match '\[dry-run\] PublishAllXml' -and (Text $h) -match '\[publish\] simulated') "held $($hold.held), exit $($h.Exit) after $($h.ExitT) s"
        Send-Command 'bridge.holdpublish'
        $hold = Wait-Json 'bridge.holdpublish.json'; Remove-Item (Join-Path $outDir 'bridge.holdpublish.json') -Force
        $h = Start-Cli $sh @('run', (Join-Path $work 'publish-cancel.cs'))
        $until = (Get-Date).AddSeconds(20)
        while ((Get-Date) -lt $until -and -not ($h.Lines | Where-Object { $_.text -eq '(waiting: publishLock)' })) { Step-Cli $h }
        Send-Command 'bridge.cancel'
        $clicked = Wait-Json 'bridge.cancel.json'; Remove-Item (Join-Path $outDir 'bridge.cancel.json') -Force
        Wait-Cli @($h) 30; Show-Cli $h 6
        $r = ResultOf $h
        Check "[$sh] the user's Cancel while it waits for the publish lock -> exit 4 at once, nothing published" ($hold.held -and $clicked.clicked -and $h.Exit -eq 4 -and $r.reason -eq 'Cancelled by the user' -and (Text $h) -match 'waiting: publishLock' -and (Text $h) -notmatch '\[publish\] done') "exit $($h.Exit) after $($h.ExitT) s, $($r.reason)"
        Send-Command 'bridge.publishdone'
        $done = Wait-Json 'bridge.publishdone.json' 40; Remove-Item (Join-Path $outDir 'bridge.publishdone.json') -Force
        Check "[$sh] the other runs ended and Solution is back to Deny for bridge runs" ($done.done -and $done.solutionBridge -eq 'Deny') "done $($done.done), Solution bridge $($done.solutionBridge)"
        $h = Start-Cli $sh @('run', (Join-Path $work 'run-wait.cs'))
        $until = (Get-Date).AddSeconds(30)
        while ((Get-Date) -lt $until -and -not ($h.Lines | Where-Object { $_.text -like '[[]real-wait*' })) { Step-Cli $h }
        Send-Command 'bridge.cancel'
        $clicked = Wait-Json 'bridge.cancel.json'; Remove-Item (Join-Path $outDir 'bridge.cancel.json') -Force
        Wait-Cli @($h) 30; Show-Cli $h 4
        $r = ResultOf $h
        Check "[$sh] the user's Cancel in XrmRun during a bridge run -> exit 4, Cancelled by the user" ($clicked.clicked -and $h.Exit -eq 4 -and $r.status -eq 'Cancelled' -and $r.reason -eq 'Cancelled by the user' -and $h.ExitT -lt 20) "exit $($h.Exit) after $($h.ExitT) s, $($r.reason)"
        $h = Run-Cli $sh @('run', (Join-Path $work 'hello-slow.cs')); Show-Cli $h
        $logs = @($h.Lines | Where-Object { $_.text -like '[[]bridge-check*' })
        $spread = if ($logs.Count -ge 2) { [Math]::Round($logs[-1].t - $logs[0].t, 2) } else { 0 }
        $firstBeforeEnd = if ($logs.Count) { [Math]::Round($h.ExitT - $logs[0].t, 2) } else { 0 }
        Check "[$sh] a run streams: $($logs.Count) log lines over $spread s, the first $firstBeforeEnd s before exit, result last, exit 0" ($logs.Count -eq 6 -and $spread -ge 2 -and $firstBeforeEnd -ge 2 -and $h.Exit -eq 0 -and (ResultOf $h).status -eq 'Success') 'lines must arrive over time, not all at the end'
        # The run's first line, "Run <id> -> <folder>" with a non-ASCII arrow, must reach a redirected stdout intact (UTF-8).
        $header = @($h.Lines | Where-Object { $_.text -like 'Run *' })[0].text
        Check "[$sh] non-ASCII log text arrives intact on redirected output" ($header -match ('^Run \S+ ' + [char]0x2192 + ' .*hello-slow')) "[$header]"
        # -TimeoutSec (spec 8.3): exit 5 with a TimedOut result naming the run folder; closing the pipe cancels the run in XrmRun.
        $h = Run-Cli $sh @('run', (Join-Path $work 'hello-long.cs'), '-TimeoutSec', '2'); Show-Cli $h 4
        $r = ResultOf $h
        $runJson = if ($r.runFolder) { Join-Path $r.runFolder 'run.json' } else { '' }
        $deadline = (Get-Date).AddSeconds(10)
        while ($runJson -and -not (Test-Path $runJson) -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 100 }
        Start-Sleep -Milliseconds 300
        $ran = if ($runJson -and (Test-Path $runJson)) { Get-Content $runJson -Raw | ConvertFrom-Json } else { $null }
        Check "[$sh] -TimeoutSec 2 on a long run -> exit 5 after ~2 s, TimedOut result with the run folder, and the run ends Cancelled in XrmRun" ($h.Exit -eq 5 -and $h.ExitT -lt 8 -and $r.status -eq 'TimedOut' -and $r.env -eq 'dev' -and $r.runId -and $ran.status -eq 'Cancelled' -and $ran.reason -eq "The agent's client closed the connection." -and @($ran.steps)[0].status -eq 'Cancelled') "exit $($h.Exit) after $($h.ExitT) s; run.json $($ran.status): $($ran.reason)"
        $h = Run-Cli $sh @('run', (Join-Path $work 'ghost.cs')); Show-Cli $h 6
        Check "[$sh] TargetEnv without a bridge -> exit 10, names ghost and the live dev bridge" ($h.Exit -eq 10 -and (Text $h) -match "no bridge is on for TargetEnv 'ghost'" -and (Text $h) -match 'xrmrun-dev' -and (Text $h) -match 'live' -and -not (ResultOf $h)) ''
        $h = Run-Cli $sh @('validate', (Join-Path $work 'no-target.cs')); Show-Cli $h 4
        Check "[$sh] no TargetEnv in the file (only a commented-out one) -> exit 10, says so and how to fix it" ($h.Exit -eq 10 -and (Text $h) -match 'has no TargetEnv const' -and (Text $h) -match 'const string TargetEnv = "dev"' -and (Text $h) -match 'xrmrun-dev') ''
        # Relative paths (spec 8.3): made absolute against the current folder before they go to the bridge.
        $h = Run-Cli $sh @('validate', 'Hello.cs') -cwd $work; Show-Cli $h 3
        $r = ResultOf $h
        $h2 = Run-Cli $sh @('run', '..\run-fail.cs') -cwd (Join-Path $work 'sub'); Show-Cli $h2 3
        Check "[$sh] relative paths: validate Hello.cs from the repo folder -> 0, run ..\run-fail.cs from sub -> 1" ($h.Exit -eq 0 -and $r.status -eq 'Valid' -and $r.file -eq 'Hello.cs' -and $h2.Exit -eq 1 -and (ResultOf $h2).file -eq 'run-fail.cs') "exit $($h.Exit) ($($r.file)), exit $($h2.Exit)"
        # Spec 6.1 (Q15): validate checks the host consts against the Bridge switches; RunAs is off for bridge runs on Dev.
        $h = Run-Cli $sh @('validate', (Join-Path $work 'run-as.cs')); Show-Cli $h 5
        $r = ResultOf $h
        Check "[$sh] validate of a RunAs while RunAs is off for bridge runs -> exit 3, Blocked by Layer A" ($h.Exit -eq 3 -and $r.blocked.layer -eq 'A' -and $r.blocked.rule -eq 'RunAs is not allowed for bridge runs; script set RunAs="anna@contoso.example"') "$($r.blocked.layer): $($r.blocked.rule)"
        # A request the bridge refuses (spec 8.2) -> one Failed result, exit 1.
        $h = Run-Cli $sh @('run', (Join-Path $work 'Hello.cs'), '-All', '-Step', '1'); Show-Cli $h 3
        Check "[$sh] -All with -Step -> the bridge refuses it: exit 1, Failed with the reason" ($h.Exit -eq 1 -and (ResultOf $h).status -eq 'Failed' -and $null -eq (ResultOf $h).runFolder) "$((ResultOf $h).errors[0].message)"
        $h = Run-Cli $sh @('run'); Show-Cli $h 2
        Check "[$sh] run without a path -> exit 10 with the usage" ($h.Exit -eq 10 -and (Text $h) -match 'Usage') ''
        # -Quiet (spec 8.3): no log lines, only the waiting lines, the CLI's own messages and the result; exit codes as without it.
        $h = Run-Cli $sh @('run', (Join-Path $work 'run-ok.cs'), '-Quiet'); Show-Cli $h 4
        $r = ResultOf $h
        $log = if ($r.runFolder) { Join-Path $work ($r.runFolder + '/log.txt') } else { '' }
        $logged = $log -and (Test-Path $log) -and (Get-Content $log -Raw) -match '\[real-run 4/4\]' -and (Get-Content $log -Raw) -match '\[real-run bye\]'
        Check "[$sh] run -Quiet -> exit 0, the result line alone, the whole log in the run folder's log.txt" ($h.Exit -eq 0 -and $h.Lines.Count -eq 1 -and $r.status -eq 'Success' -and $logged) "lines $($h.Lines.Count), $($r.status), log.txt has the log: $logged"
        $h = Run-Cli $sh @('validate', (Join-Path $work 'broken.cs'), '-Quiet'); Show-Cli $h 4
        Check "[$sh] validate -Quiet of a compile error -> exit 2, the result line alone" ($h.Exit -eq 2 -and $h.Lines.Count -eq 1 -and (ResultOf $h).status -eq 'CompileError') "lines $($h.Lines.Count)"
        $h = Run-Cli $sh @('run', (Join-Path $work 'run-blocked.cs'), '-Quiet'); Show-Cli $h 4
        Check "[$sh] run -Quiet blocked by Layer A -> exit 3, the result line alone" ($h.Exit -eq 3 -and $h.Lines.Count -eq 1 -and (ResultOf $h).blocked.layer -eq 'A') "lines $($h.Lines.Count)"
        $h = Run-Cli $sh @('run', (Join-Path $work 'approve-ok.cs'), '-Quiet'); Show-Cli $h 4
        $dlg = Read-Json 'bridge.approval.json'
        Check "[$sh] run -Quiet waiting for approval -> exit 0, the waiting line then the result line, nothing else" ($h.Exit -eq 0 -and $h.Lines.Count -eq 2 -and $h.Lines[0].text -eq '(waiting: approval)' -and (ResultOf $h).status -eq 'Success' -and $dlg.approved) "lines: $(($h.Lines.text | ForEach-Object { if ($_.Length -gt 40) { $_.Substring(0, 40) + '...' } else { $_ } }) -join ' | ')"
        $h = Run-Cli $sh @('run', (Join-Path $work 'ghost.cs'), '-Quiet'); Show-Cli $h 4
        Check "[$sh] run -Quiet with no bridge for its TargetEnv -> exit 10, still says why" ($h.Exit -eq 10 -and (Text $h) -match "no bridge is on for TargetEnv 'ghost'") ''
        # Scenarios (spec 4.6, 8.2-8.4): validate lists them; -Scenario runs one with its values; -AllScenarios runs each in turn,
        # Failed goes on, one summary result; -Scenario with -AllScenarios -> 10; a broken scenario -> 2.
        $h = Run-Cli $sh @('validate', (Join-Path $work 'scenarios.cs'), '-Quiet'); Show-Cli $h 4
        $r = ResultOf $h
        Check "[$sh] validate lists the scenarios -> exit 0" ($h.Exit -eq 0 -and $r.status -eq 'Valid' -and (@($r.scenarios) -join ',') -eq 'SharePoint,Outlook,Slow flow') "$($r.status): $(@($r.scenarios) -join ',')"
        $h = Run-Cli $sh @('run', (Join-Path $work 'scenarios.cs'), '-Scenario', 'Outlook'); Show-Cli $h 6
        $r = ResultOf $h
        $ran = if ($r.runFolder) { Join-Path $work ($r.runFolder + '/script.cs') } else { '' }
        $copied = $ran -and (Test-Path $ran) -and (Get-Content $ran -Raw) -match 'const string Target = "Outlook";'
        $file = (Get-Content (Join-Path $work 'scenarios.cs') -Raw) -match 'const string Target = "SharePoint";'
        Check "[$sh] run -Scenario Outlook -> its values in the run (exit 1: its check fails), scenario in the result, folder -Outlook, the file unchanged" ($h.Exit -eq 1 -and $r.scenario -eq 'Outlook' -and $r.runFolder -match '-Outlook$' -and (Text $h) -match 'Scenario: Outlook' -and (Text $h) -match '\[scenario\] Outlook 120' -and $copied -and $file) "$($r.status) $($r.scenario) $($r.runFolder), script.cs has Outlook: $copied, file kept: $file"
        $h = Run-Cli $sh @('run', (Join-Path $work 'scenarios.cs'), '-AllScenarios', '-Quiet'); Show-Cli $h 4
        $r = ResultOf $h
        $each = if ($r) { (@($r.scenarios) | ForEach-Object { "$($_.name) $($_.status)" }) -join ', ' } else { '' }
        $folders = @($r.scenarios | Where-Object { $_.runFolder -match '-(SharePoint|Outlook|Slowflow)$' }).Count
        Check "[$sh] run -AllScenarios -Quiet -> exit 1, the summary line alone, each scenario ran ($each)" ($h.Exit -eq 1 -and $h.Lines.Count -eq 1 -and $r.status -eq 'Failed' -and $each -eq 'SharePoint Success, Outlook Failed, Slow flow Success' -and $folders -eq 3 -and @($r.scenarios)[1].reason -eq '1 of 1 check failed: the child targets SharePoint') "lines $($h.Lines.Count), $($r.status), folders $folders, reason $(@($r.scenarios)[1].reason)"
        $h = Run-Cli $sh @('run', (Join-Path $work 'scenarios.cs'), '-Scenario', 'Outlook', '-AllScenarios'); Show-Cli $h 2
        Check "[$sh] -Scenario with -AllScenarios -> exit 10 with the usage" ($h.Exit -eq 10 -and (Text $h) -match 'not both' -and (Text $h) -match 'Usage') ''
        $h = Run-Cli $sh @('run', (Join-Path $work 'scenarios.cs'), '-Scenario', 'Teams', '-Quiet'); Show-Cli $h 2
        Check "[$sh] an unknown scenario -> exit 1, Failed naming the known ones" ($h.Exit -eq 1 -and (ResultOf $h).errors[0].message -eq 'The script has no scenario "Teams". Its scenarios: SharePoint, Outlook, Slow flow.') "$((ResultOf $h).errors[0].message)"
        $h = Run-Cli $sh @('validate', (Join-Path $work 'scenarios-bad.cs'), '-Quiet'); Show-Cli $h 2
        $e = @((ResultOf $h).compileErrors)
        Check "[$sh] validate a scenario that sets a @host const -> exit 2, XR0003 on its line" ($h.Exit -eq 2 -and $e.Count -eq 1 -and $e[0].code -eq 'XR0003' -and $e[0].line -eq 2 -and $e[0].message -eq 'Scenario "Prod check" sets DryRun: a scenario sets @param consts only.') "$($e | ForEach-Object { "$($_.code) ($($_.line)) $($_.message)" })"
        $h = Run-Cli $sh @('run', (Join-Path $work 'scenarios-bad.cs'), '-AllScenarios', '-Quiet'); Show-Cli $h 2
        $r = ResultOf $h
        Check "[$sh] run -AllScenarios of a broken scenario -> exit 2, nothing ran" ($h.Exit -eq 2 -and $h.Lines.Count -eq 1 -and $r.status -eq 'CompileError' -and @($r.scenarios).Count -eq 0) "$($r.status), scenarios $(@($r.scenarios).Count)"
    }

    # docs/AGENT.md (spec 17): the shipped samples through the CLI, run as the guide and the agent snippet write it
    # (powershell -NoProfile -ExecutionPolicy RemoteSigned -File "<cli>" validate|run <path>, as Start-Cli does), with the fields the guide reads.
    # The samples folder is the tool's scripts folder in this check (SelfTest.BridgeScenario): the Outbox sample's
    # "// @include helpers/OutboxFinders.cs" (spec 4.2) is relative to it.
    $sampleDir = Join-Path $work 'samples'
    New-Item -ItemType Directory $sampleDir -Force | Out-Null
    Copy-Item (Join-Path $repo 'samples\scripts\*') $sampleDir -Recurse -Force
    $helperSha = (Get-FileHash (Join-Path $sampleDir 'helpers\OutboxFinders.cs') -Algorithm SHA256).Hash.ToLowerInvariant()
    function Test-OutboxIncludes($r) { $i = @($r.includes); $i.Count -eq 1 -and $i[0].path -eq 'helpers/OutboxFinders.cs' -and $i[0].sha256 -eq $helperSha }
    $numbersSha = (Get-FileHash (Join-Path $sampleDir 'helpers\AccountNumbers.cs') -Algorithm SHA256).Hash.ToLowerInvariant()
    function Test-NumbersIncludes($r) { $i = @($r.includes); $i.Count -eq 1 -and $i[0].path -eq 'helpers/AccountNumbers.cs' -and $i[0].sha256 -eq $numbersSha }
    Set-Content (Join-Path $sampleDir 'include-missing.cs') "// @include helpers/Missing.cs`r`nusing XrmRun;`r`npublic class IncludeMissing : IScript`r`n{`r`n    const string TargetEnv = `"dev`"; // @host`r`n    public void Run(Ctx ctx) { }`r`n}" -Encoding UTF8
    foreach ($sh in $shells.Keys) {
        Write-Host "`n-- [$sh] the samples, as docs/AGENT.md runs them --"
        foreach ($n in @(@('MigrateAccounts', 5, 2), @('OutboxSharePointTest', 8, 2), @('CheckSalesRoles', 5, 2), @('AccountNumberPluginTest', 6, 2))) {
            $h = Run-Cli $sh @('validate', (Join-Path $sampleDir "$($n[0]).cs")); Show-Cli $h 3
            $r = ResultOf $h
            $includesOk = switch ($n[0]) { 'OutboxSharePointTest' { Test-OutboxIncludes $r } 'AccountNumberPluginTest' { (Test-NumbersIncludes $r) -and (@($r.scenarios) -join ',') -eq 'US,APAC' } default { @($r.includes).Count -eq 0 } }
            Check "[$sh] AGENT.md: validate $($n[0]).cs -> exit 0, Valid, $($n[1]) consts, $($n[2]) steps, its includes, runFolder null" ($h.Exit -eq 0 -and $r.status -eq 'Valid' -and $r.constCount -eq $n[1] -and $r.stepCount -eq $n[2] -and $r.file -eq "samples/$($n[0]).cs" -and $null -eq $r.runFolder -and @($r.compileErrors).Count -eq 0 -and $includesOk) "$($r.status), consts $($r.constCount), steps $($r.stepCount), includes $(@($r.includes).path -join ', ')"
        }
        $h = Run-Cli $sh @('validate', (Join-Path $sampleDir 'include-missing.cs')); Show-Cli $h 3
        $r = ResultOf $h
        $e = @($r.compileErrors)
        Check "[$sh] validate of a missing @include -> exit 2, XR0004 on line 1" ($h.Exit -eq 2 -and $r.status -eq 'CompileError' -and $e.Count -eq 1 -and $e[0].code -eq 'XR0004' -and $e[0].line -eq 1 -and $e[0].message -eq '@include helpers/Missing.cs: no such file in the scripts folder.') "$($r.status): $(($e | ForEach-Object { "$($_.code) line $($_.line) $($_.message)" }) -join '; ')"
        $h = Run-Cli $sh @('run', (Join-Path $sampleDir 'MigrateAccounts.cs')); Show-Cli $h 6
        $r = ResultOf $h
        $steps = if ($r) { (@($r.steps) | ForEach-Object { "$($_.n) $($_.status)" }) -join ', ' } else { '' }
        $csv = @($r.files)[0]
        Check "[$sh] AGENT.md: run MigrateAccounts.cs (DryRun) -> exit 0, dryRun true, both steps, the CSV in files with its separator, runFolder relative" ($h.Exit -eq 0 -and $r.status -eq 'Success' -and $r.dryRun -eq $true -and $steps -eq '1 Success, 2 Success' -and $csv.path -eq 'out/migrate-accounts.csv' -and $csv.separator -and $r.writes.real -eq 0 -and $r.runFolder -like '.xrmrun/runs/MigrateAccounts/*' -and (Test-Path (Join-Path $work ($r.runFolder + '/log.txt'))) -and (Test-Path (Join-Path $work 'out\migrate-accounts.csv'))) "steps $steps, files [$($csv.path) '$($csv.separator)'], runFolder $($r.runFolder)"
        $h = Run-Cli $sh @('run', (Join-Path $sampleDir 'MigrateAccounts.cs'), '-Step', '2'); Show-Cli $h 4
        $r = ResultOf $h
        $steps = if ($r) { (@($r.steps) | ForEach-Object { "$($_.n) $($_.status)" }) -join ', ' } else { '' }
        Check "[$sh] AGENT.md: run MigrateAccounts.cs -Step 2 -> exit 0, step 2 alone, from the State step 1 saved" ($h.Exit -eq 0 -and $steps -eq '1 Skipped, 2 Success' -and (Text $h) -notmatch 'No plan in State') $steps
        $h = Run-Cli $sh @('run', (Join-Path $sampleDir 'OutboxSharePointTest.cs')); Show-Cli $h 6
        $r = ResultOf $h
        $copy = if ($r.runFolder) { Join-Path $work ($r.runFolder + '/included/helpers/OutboxFinders.cs') } else { '' }
        $copied = $copy -and (Test-Path $copy) -and (Get-FileHash $copy -Algorithm SHA256).Hash.ToLowerInvariant() -eq $helperSha
        Check "[$sh] AGENT.md: run OutboxSharePointTest.cs (DryRun) -> exit 0, 1 simulated write, cleanup Always Success, no external send, its helper in includes and included/" ($h.Exit -eq 0 -and $r.status -eq 'Success' -and $r.writes.simulated -eq 1 -and $r.writes.real -eq 0 -and $r.cleanup.mode -eq 'Always' -and $r.cleanup.status -eq 'Success' -and $r.externalSends.count -eq 0 -and (Text $h) -match 'no child to wait for' -and (Test-OutboxIncludes $r) -and $copied) "writes $($r.writes.real) real / $($r.writes.simulated) simulated, cleanup $($r.cleanup.mode) $($r.cleanup.status), includes $(@($r.includes).path -join ', '), copy $copied"
        $h = Run-Cli $sh @('run', (Join-Path $sampleDir 'CheckSalesRoles.cs')); Show-Cli $h 8
        $r = ResultOf $h
        $steps = if ($r) { (@($r.steps) | ForEach-Object { "$($_.n) $($_.status)" }) -join ', ' } else { '' }
        Check "[$sh] AGENT.md: run CheckSalesRoles.cs -> exit 3, step 2's TryAs Blocked by Layer A while RunAs is off for bridge runs" ($h.Exit -eq 3 -and $r.status -eq 'Blocked' -and $r.blocked.layer -eq 'A' -and $r.blocked.rule -like 'RunAs is not allowed for bridge runs*' -and $steps -eq '1 Success, 2 Blocked' -and (Text $h) -match 'Unblock:') "steps $steps; $($r.blocked.layer): $($r.blocked.rule)"
        # AGENT.md "Testing a flow or plugin": the file's values, then every scenario in one call, each run with its check.
        $h = Run-Cli $sh @('run', (Join-Path $sampleDir 'AccountNumberPluginTest.cs'), '-Quiet'); Show-Cli $h 2
        $r = ResultOf $h
        $checks = (@($r.checks) | ForEach-Object { "$($_.step) $($_.ok) $($_.message)" }) -join '; '
        Check "[$sh] AGENT.md: run AccountNumberPluginTest.cs -Quiet (DryRun) -> exit 0, the result alone, scenario null, its check, its helper in includes, cleanup Success" ($h.Exit -eq 0 -and $h.Lines.Count -eq 1 -and $r.status -eq 'Success' -and $null -eq $r.scenario -and $checks -eq '1 True the account got an id' -and (Test-NumbersIncludes $r) -and $r.cleanup.status -eq 'Success' -and $r.writes.real -eq 0) "lines $($h.Lines.Count), $($r.status), scenario '$($r.scenario)', checks [$checks]"
        $h = Run-Cli $sh @('run', (Join-Path $sampleDir 'AccountNumberPluginTest.cs'), '-AllScenarios', '-Quiet'); Show-Cli $h 2
        $r = ResultOf $h
        $runs = (@($r.scenarios) | ForEach-Object { "$($_.name) $($_.status)" }) -join ', '
        $runChecks = @(@($r.scenarios) | ForEach-Object { if ($_.runFolder) { $j = Get-Content (Join-Path $work ($_.runFolder + '/run.json')) -Raw | ConvertFrom-Json; "$($_.name):$(@($j.checks | Where-Object { $_.ok }).Count)/$(@($j.checks).Count):$($j.scenario)" } }) -join ' '
        Check "[$sh] AGENT.md: run AccountNumberPluginTest.cs -AllScenarios -Quiet -> exit 0, the summary alone, US and APAC Success in their own folders, each run.json with its scenario and check" ($h.Exit -eq 0 -and $h.Lines.Count -eq 1 -and $r.status -eq 'Success' -and $runs -eq 'US Success, APAC Success' -and @($r.scenarios)[0].runFolder -like '*-US' -and @($r.scenarios)[1].runFolder -like '*-APAC' -and $runChecks -eq 'US:1/1:US APAC:1/1:APAC') "lines $($h.Lines.Count), $($r.status): $runs; checks $runChecks"
    }

    Write-Host "`n-- a stale discovery file (its process is gone) --"
    $staleFile = Join-Path (Split-Path $disc) 'bridgecheck-stale.json'
    $deadPid = 999999
    while (Get-Process -Id $deadPid -ErrorAction SilentlyContinue) { $deadPid-- }
    [System.IO.File]::WriteAllText($staleFile, "{`"alias`":`"bridgecheck-stale`",`"pipe`":`"\\\\.\\pipe\\xrmrun-bridgecheck-stale`",`"connectionName`":`"Contoso Old`",`"url`":`"https://contoso-old.crm.example/`",`"tag`":`"Dev`",`"pid`":$deadPid,`"startedUtc`":`"2026-11-30T08:00:00Z`"}", $utf8)
    Set-Content (Join-Path $work 'stale.cs') "public class Old { const string TargetEnv = `"bridgecheck-stale`"; // @host`r`n}" -Encoding UTF8
    try {
        foreach ($sh in $shells.Keys) {
            $h = Run-Cli $sh @('status'); Show-Cli $h 4
            Check "[$sh] status lists the stale file as stale (process gone) and dev as live" ($h.Exit -eq 0 -and (Text $h) -match "bridgecheck-stale .*stale: XrmToolBox process $deadPid is gone" -and (Text $h) -match 'dev\s+\\\\\.\\pipe\\xrmrun-dev .* live') ''
            $h = Run-Cli $sh @('run', (Join-Path $work 'stale.cs')); Show-Cli $h 5
            Check "[$sh] run on the stale alias -> exit 10, no bridge on, the stale file flagged" ($h.Exit -eq 10 -and (Text $h) -match "no bridge is on for TargetEnv 'bridgecheck-stale'" -and (Text $h) -match 'stale: XrmToolBox process') ''
        }
    }
    finally { Remove-Item $staleFile -Force -ErrorAction SilentlyContinue }

    Write-Host "`n-- a busy tab: a second run of the same file waits for the first (PowerShell 7) --"
    $a = Start-Cli 'PS 7' @('run', (Join-Path $work 'run-busy.cs'))
    $until = (Get-Date).AddSeconds(30)
    while ((Get-Date) -lt $until -and -not ($a.Lines | Where-Object { $_.text -like '[[]real-wait*' })) { Step-Cli $a }
    $b = Start-Cli 'PS 7' @('run', (Join-Path $work 'run-busy.cs'))
    Wait-Cli @($a, $b) 60
    Show-Cli $a 3; Show-Cli $b 4
    $aLast = $a.T0.AddSeconds(@($a.Lines | Where-Object { $_.text -like '[[]real-wait*' })[-1].t)
    $bWait = @($b.Lines | Where-Object { $_.text -eq 'Waiting for the current run in XrmRun to end.' })
    $bFirst = @($b.Lines | Where-Object { $_.text -like '[[]real-wait*' })
    $order = $bWait.Count -eq 1 -and $bFirst.Count -gt 0 -and $b.T0.AddSeconds($bFirst[0].t) -gt $aLast -and $bWait[0].t -lt $bFirst[0].t
    Check 'busy tab: a second run of the same file says it waits, starts once the first ended, both exit 0' ($a.Exit -eq 0 -and $b.Exit -eq 0 -and $order -and (ResultOf $b).status -eq 'Success') "waiting lines $($bWait.Count), first exit $($a.Exit), second exit $($b.Exit)"

    Write-Host "`n-- two files at once: each runs in its own tab, nothing waits (PowerShell 7) --"
    $a = Start-Cli 'PS 7' @('run', (Join-Path $work 'run-busy.cs'))
    $until = (Get-Date).AddSeconds(30)
    while ((Get-Date) -lt $until -and -not ($a.Lines | Where-Object { $_.text -like '[[]real-wait*' })) { Step-Cli $a }
    $b = Start-Cli 'PS 7' @('run', (Join-Path $work 'run-ok.cs'))
    Wait-Cli @($a, $b) 60
    Show-Cli $a 3; Show-Cli $b 4
    $aLast = $a.T0.AddSeconds(@($a.Lines | Where-Object { $_.text -like '[[]real-wait*' })[-1].t)
    $bWait = @($b.Lines | Where-Object { $_.text -eq 'Waiting for the current run in XrmRun to end.' })
    $bFirst = @($b.Lines | Where-Object { $_.text -like '[[]real-run*' })
    $overlap = $bWait.Count -eq 0 -and $bFirst.Count -gt 0 -and $b.T0.AddSeconds($bFirst[0].t) -lt $aLast
    Check 'two files at once: the second starts while the first still runs, no waiting line, both exit 0' ($a.Exit -eq 0 -and $b.Exit -eq 0 -and $overlap -and (ResultOf $b).status -eq 'Success') "waiting lines $($bWait.Count), first exit $($a.Exit), second exit $($b.Exit)"

    Write-Host "`n-- two connections, two pipes: Contoso UAT added in a tab with its switch on (spec 8.1, 10.2) --"
    Send-Command 'bridge.uat'
    $uat = Wait-Json 'bridge.uat.json'; Remove-Item (Join-Path $outDir 'bridge.uat.json') -Force
    $du = if (Test-Path $discUat) { Get-Content $discUat -Raw | ConvertFrom-Json } else { $null }
    Check 'a tab on Contoso UAT with its switch on: pipes xrmrun-uat and xrmrun-dev up at once, toolbar shows the uat pipe' ($uat.up -and (Test-Pipe) -and (Test-Pipe $uatPipe) -and $uat.state -eq "Bridge on · \\.\pipe\$uatPipe") "[$($uat.connection)], [$($uat.state)]"
    Check 'uat discovery file: uat, its pipe, Contoso UAT, UAT, the same XrmToolBox' ($du -and $du.alias -eq 'uat' -and $du.pipe -eq "\\.\pipe\$uatPipe" -and $du.connectionName -eq 'Contoso UAT' -and $du.tag -eq 'UAT' -and $du.pid -eq $uat.pid -and (Test-Path $disc)) "pid $($du.pid) vs $($uat.pid)"
    $h = Run-Cli 'PS 7' @('status'); Show-Cli $h 4
    Check 'status lists dev and uat, both live' ($h.Exit -eq 0 -and (Text $h) -match 'dev\s+\\\\\.\\pipe\\xrmrun-dev .* live' -and (Text $h) -match 'uat\s+\\\\\.\\pipe\\xrmrun-uat .* live') ''
    $a = Start-Cli 'PS 7' @('run', (Join-Path $work 'run-busy.cs'))
    $until = (Get-Date).AddSeconds(30)
    while ((Get-Date) -lt $until -and -not ($a.Lines | Where-Object { $_.text -like '[[]real-wait*' })) { Step-Cli $a }
    $b = Start-Cli 'PS 7' @('run', (Join-Path $work 'uat-hello.cs'))
    Wait-Cli @($a, $b) 60
    Show-Cli $a 3; Show-Cli $b 4
    $ra = ResultOf $a; $rb = ResultOf $b
    $aLast = $a.T0.AddSeconds(@($a.Lines | Where-Object { $_.text -like '[[]real-wait*' })[-1].t)
    $bFirst = @($b.Lines | Where-Object { $_.text -like '[[]uat-run*' })
    $overlap = $bFirst.Count -gt 0 -and $b.T0.AddSeconds($bFirst[0].t) -lt $aLast
    Check 'one run per pipe at once: dev file on Contoso Dev (tag Dev), uat file on Contoso UAT (tag UAT), both exit 0' ($a.Exit -eq 0 -and $b.Exit -eq 0 -and $overlap -and $ra.env -eq 'dev' -and $ra.connection -eq 'Contoso Dev' -and $ra.tag -eq 'Dev' -and $rb.env -eq 'uat' -and $rb.connection -eq 'Contoso UAT' -and $rb.tag -eq 'UAT') "dev $($ra.status) [$($ra.connection), $($ra.tag)], uat $($rb.status) [$($rb.connection), $($rb.tag)], overlap $overlap"
    Send-Command 'bridge.uatclose'
    $uatClosed = Wait-Json 'bridge.uatclose.json'; Remove-Item (Join-Path $outDir 'bridge.uatclose.json') -Force
    Start-Sleep -Milliseconds 300
    $h = Run-Cli 'PS 7' @('run', (Join-Path $work 'uat-hello.cs')); Show-Cli $h 3
    Check 'the last tab on Contoso UAT closed: its pipe and discovery file go, dev still serves, a uat run -> exit 10' ($uatClosed.closed -and $uatClosed.uatGone -and $uatClosed.devUp -and -not (Test-Pipe $uatPipe) -and -not (Test-Path $discUat) -and (Test-Pipe) -and $h.Exit -eq 10) "closed $($uatClosed.closed), uat gone $($uatClosed.uatGone), dev up $($uatClosed.devUp), exit $($h.Exit)"

    foreach ($sh in $shells.Keys) {
        Write-Host "`n-- [$sh] the client killed in the middle of its run --"
        $h = Start-Cli $sh @('run', (Join-Path $work 'run-wait.cs'))
        $until = (Get-Date).AddSeconds(30)
        while ((Get-Date) -lt $until -and @($h.Lines | Where-Object { $_.text -like '[[]real-wait*' }).Count -lt 2) { Step-Cli $h }
        $runId = @($h.Lines | ForEach-Object { if ($_.text -match '^Run (\d{8}-\d{6}-[0-9a-f]{4}) ') { $Matches[1] } })[0]
        $h.Proc.Kill(); $killAt = Get-Date
        $runJson = Join-Path $work ".xrmrun\runs\run-wait\$runId\run.json"
        while (-not (Test-Path $runJson) -and ((Get-Date) - $killAt).TotalSeconds -lt 15) { Start-Sleep -Milliseconds 100 }
        $endedIn = [Math]::Round(((Get-Date) - $killAt).TotalSeconds, 1)
        Start-Sleep -Milliseconds 300
        $r = if (Test-Path $runJson) { Get-Content $runJson -Raw | ConvertFrom-Json } else { $null }
        Check "[$sh] client killed mid-run -> run $runId ended Cancelled with the reason, $endedIn s after the kill" ($runId -and $r.status -eq 'Cancelled' -and $r.reason -eq "The agent's client closed the connection." -and $endedIn -lt 5) "$($r.status): $($r.reason)"
        Send-Command 'bridge.state'
        $tab = Wait-Json 'bridge.state.json'; Remove-Item (Join-Path $outDir 'bridge.state.json') -Force
        $paneLines = @(([string]$tab.log) -split "`n" | Where-Object { $_ })
        $unprefixed = @($paneLines | Where-Object { -not $_.StartsWith('[bridge] ') })
        Check "[$sh] after the kill the tab is unlocked, shows Steps, and its log says why with [bridge] lines" ($tab.idle -and -not $tab.running -and -not $tab.lockBar -and -not $tab.editorReadOnly -and $tab.sideTab -eq 'Steps' -and $unprefixed.Count -eq 0 -and ([string]$tab.log) -match "closed the connection") "status [$($tab.statusText)], unprefixed lines $($unprefixed.Count): $($unprefixed | Select-Object -First 2)"
    }

    Write-Host "`n-- raw protocol lines (PowerShell 7) --"
    $raw = [ordered]@{
        'malformed line'          = @('run Hello.cs', "The request isn't valid JSON for protocol v1*")
        'unknown version'         = @(((Request 'run' (Join-Path $work 'Hello.cs')) -replace '"v":1', '"v":2'), "Protocol version 2 isn't supported. This XrmRun speaks v1.")
        'text after the object'   = @(((Request 'run' (Join-Path $work 'Hello.cs')) + ' {"v":1}'), "The request isn't valid JSON for protocol v1*")
        'unknown command'         = @((Request 'delete' (Join-Path $work 'Hello.cs')), 'Unknown command "delete". Use validate or run.')
        'path outside the repo'   = @((Request 'run' (Join-Path $repo 'outside.cs')), "The path $(Join-Path $repo 'outside.cs') is outside the repo folder $work. XrmRun runs only scripts inside it.")
        'path with dots outside'  = @((Request 'run' (Join-Path $work '..\outside.cs')), "The path $(Join-Path $work '..\outside.cs') is outside the repo folder*")
        'relative path'           = @((Request 'run' 'scripts\Hello.cs'), "The path scripts\Hello.cs isn't a full path. Send the script's full path.")
        'step 0'                  = @((Request 'run' (Join-Path $work 'Hello.cs') 0), "Step 0 doesn't exist: steps are numbered from 1.")
    }
    foreach ($k in $raw.Keys) {
        $lines = @(Ask-Raw $raw[$k][0])
        $m = if ($lines.Count -eq 1) { ($lines[0] | ConvertFrom-Json) } else { $null }
        Check "raw: $k -> one Failed result line with a clear error" ($m -and $m.type -eq 'result' -and $m.result.status -eq 'Failed' -and $m.result.errors[0].message -like $raw[$k][1] -and $null -eq $m.result.runFolder) "$($m.result.errors[0].message)"
    }

    Write-Host "`n-- a second test XrmToolBox on the same alias (spec 8.1) --"
    $p2 = Start-TestXtb 'bridge-second'
    $second = $null
    try { $second = (Wait-Json 'bridge-second.json' 120).extra.bridge } catch { Write-Host "    $_" }
    if (-not $p2.WaitForExit(20000)) { Stop-Process -Id $p2.Id -Force }
    Check 'second instance: bridge not started, toolbar names the first XrmToolBox' ($second -and -not $second.on -and $second.state -like "Bridge off · XrmToolBox (process $($ready.pid)) already serves the alias `"dev`"*") "[$($second.state)]"
    $d2 = if (Test-Path $disc) { Get-Content $disc -Raw | ConvertFrom-Json } else { $null }
    Check "second instance: the discovery file still names the first (pid $($ready.pid))" ($d2 -and $d2.pid -eq $ready.pid -and $d2.startedUtc -eq $d.startedUtc) "pid $($d2.pid)"
    $h = Run-Cli 'PS 7' @('validate', (Join-Path $work 'Hello.cs')); Show-Cli $h 3
    Check 'second instance gone: the first still serves dev' ($h.Exit -eq 0 -and (ResultOf $h).status -eq 'Valid') ''

    Write-Host "`n== The Policy tab's switch off: pipe and discovery file go, new requests refused =="
    $held = Open-Raw           # a client that connected before the switch went off and sends its request after
    Send-Command 'bridge.off'
    $off = Wait-Json 'bridge.off.json'
    $late = @(Send-Raw $held (Request 'validate' (Join-Path $work 'Hello.cs')))
    $held.Dispose()
    $lm = if ($late.Count -eq 1) { $late[0] | ConvertFrom-Json } else { $null }
    # Spec 10.1: as the switch goes off the toolbar says Bridge off, or still shows a bridge run in progress (· bridge off) or the
    # warning of an agent run the check stopped earlier; once the runs ended and the warning was clicked away, Bridge off.
    $offShown = $off.state -eq 'Bridge off' -or $off.state -like 'Agent run stopped · *' -or $off.state -like '* · bridge off'
    Check 'switch off: toolbar says Bridge off (after a run or a stopped run''s warning), discovery file gone' (-not $off.on -and $offShown -and $off.settled -eq 'Bridge off' -and -not $off.discoveryExists -and -not (Test-Path $disc)) "[$($off.state)] then [$($off.settled)], file $($off.discoveryExists)"
    # The -TimeoutSec and killed clients above left their requests' handlers streaming to nobody: their pipe instances closed when
    # the clients left, so the pipe goes within the stop's own wait (about 2.5 s at worst).
    $deadline = (Get-Date).AddSeconds(3)
    while ((Test-Pipe) -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 200 }
    Check 'switch off: the pipe is gone' (-not (Test-Pipe)) ''
    Check 'switch off: a request sent on a connection opened before is refused' ($lm -and $lm.result.status -eq 'Failed' -and $lm.result.errors[0].message -eq 'The bridge for "dev" stopped in XrmRun (its switch, alias or connection changed). Check the Policy tab, then retry.') "$($lm.result.errors[0].message)"
    foreach ($sh in $shells.Keys) {
        $h = Run-Cli $sh @('validate', (Join-Path $work 'Hello.cs')); Show-Cli $h 4
        Check "[$sh] switch off: validate -> exit 10, says no bridge is on for dev" ($h.Exit -eq 10 -and (Text $h) -match "no bridge is on for TargetEnv 'dev'") ''
        $h = Run-Cli $sh @('status'); Show-Cli $h 3
        Check "[$sh] switch off: status -> 'No bridge found', exit 0" ($h.Exit -eq 0 -and (Text $h) -match 'No bridge found') ''
    }
    Send-Command 'bridge.on'
    $on = Wait-Json 'bridge.on.json'
    $h = Run-Cli 'PS 7' @('validate', (Join-Path $work 'Hello.cs')); Show-Cli $h 3
    Check 'switch on again: pipe, discovery file and answers are back' ($on.on -and $on.discoveryExists -and (Test-Pipe) -and $h.Exit -eq 0) "[$($on.state)]"

    Write-Host "`n== Closing the tool: discovery file goes with it =="
    Send-Command 'bridge.done'
    $closed = (Wait-Json 'bridge.json' 60).extra.bridge
    if (-not $s1.Proc.WaitForExit(15000)) { Stop-TestXtb }
    Check 'tool closed: discovery file deleted, pipe gone' ($closed.discoveryGoneAfterClose -and $closed.toolDisposed -and -not (Test-Path $disc) -and -not (Test-Pipe)) "gone after close $($closed.discoveryGoneAfterClose), disposed $($closed.toolDisposed)"
    Check 'tool closed: an approval question queued before it showed is refused at once' ($closed.queuedApprovalRefused -and $closed.queuedApprovalAnsweredMs -ge 0 -and $closed.queuedApprovalAnsweredMs -lt 3000) "refused $($closed.queuedApprovalRefused) after $($closed.queuedApprovalAnsweredMs) ms"

    Write-Host "`n== Session 2: kill XrmToolBox in the middle of a stream =="
    $s2 = Start-Bridge-Session
    Check 'bridge on again' ([bool]$s2.Ready.on) "[$($s2.Ready.state)]"
    # One tab, so one run streams and the other request waits for it (spec 8.2): both must exit 10 at once when XrmToolBox dies.
    $hs = @(); foreach ($sh in $shells.Keys) { $hs += Start-Cli $sh @('run', (Join-Path $work 'hello-endless.cs')) }
    $until = (Get-Date).AddSeconds(30)
    while ((Get-Date) -lt $until -and -not (($hs | Where-Object { @($_.Lines | Where-Object { $_.text -like '[[]bridge-check*' }).Count -ge 3 }) -and ($hs | Where-Object { $_.Lines.text -contains 'Waiting for the current run in XrmRun to end.' }))) { foreach ($h in $hs) { Step-Cli $h } }
    Write-Host '    one shell streamed 3 log lines, the other waits for the tab; killing the test XrmToolBox now.'
    $killAt = Get-Date
    Stop-TestXtb
    Wait-Cli $hs 30
    $sinceKill = [Math]::Round(((Get-Date) - $killAt).TotalSeconds, 1)
    Write-Host "    both CLIs had exited $sinceKill s after the kill (at most)."
    foreach ($h in $hs) {
        Show-Cli $h 6
        $msg = ($h.Lines.text | Where-Object { $_ -like 'xrmrun:*' }) -join ' '
        Check "[$($h.Shell)] killed mid-stream -> exit 10 with a message, no hang" ($h.Exit -eq 10 -and $msg -match 'closed the connection' -and $sinceKill -lt 15) "exit $($h.Exit) within $sinceKill s of the kill; $msg"
    }
    foreach ($sh in $shells.Keys) {
        $h = Run-Cli $sh @('status'); Show-Cli $h 4
        Check "[$sh] after the kill, status flags the leftover discovery file as stale" ($h.Exit -eq 0 -and (Text $h) -match 'stale') ''
        $h = Run-Cli $sh @('run', (Join-Path $work 'Hello.cs')); Show-Cli $h 6
        Check "[$sh] after the kill, run -> exit 10, lists the stale bridge" ($h.Exit -eq 10 -and (Text $h) -match 'stale') ''
    }
}
catch { Write-Host "ERROR: $_"; Check 'script ran to the end' $false "$_" }
finally {
    Stop-TestXtb
    Remove-Item $disc, $discUat -Force -ErrorAction SilentlyContinue   # left by the kill test (or a failed uat check)
    $results | ConvertTo-Json -Depth 4 | Set-Content (Join-Path $outDir 'bridge-check.json') -Encoding UTF8
}
$failed = @($results | Where-Object { -not $_.ok })
Write-Host "`n$($results.Count - $failed.Count)/$($results.Count) checks passed. Details: $outDir\bridge-check.json"
if ($failed) { Write-Host 'FAILED:'; $failed | ForEach-Object { Write-Host "  - $($_.check)  $($_.detail)" }; exit 1 }
Write-Host 'PASS'
exit 0
