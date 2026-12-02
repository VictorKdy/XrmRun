# pwsh -File scripts\dev\run-xtb-selftest.ps1 -Scenario run      (run | round1 | round2 | oldlib | editor | alias | screenshots | uiclicks; add -TimeoutSec 180 if needed; -NoBuild tests the files in place)
# Self-test loop (ADR-0005): builds the XrmRun plugin (deploys to .xtb\root\Plugins), starts the TEST XrmToolBox minimized with
# XRMRUN_SELFTEST=<scenario> and XRMRUN_FAKE_SERVICE=1, waits for .xtb\selftest\<scenario>.json (the XrmRun tool runs the
# scenario and closes XrmToolBox), prints a summary. On timeout: window screenshots to .xtb\selftest\<scenario>-timeout*.png,
# kills the test process (only one whose path is under .xtb\app), exit 1. Sends no mouse or keyboard input.
# The run scenario runs scripts through the tool's UI path (editor buffer, Run, log, status) against the fake service, and checks
# each run's folder under .xtb\selftest\repo\.xrmrun\runs and the linked first log line. Set XRMRUN_SELFTEST_BREAK=runfolder to
# delete each run folder before the check (the run folder checks then FAIL, as expected). Set XRMRUN_SELFTEST_BREAK=consts to strip
# the // @host and // @param tags from the const cases (the "ScriptName const" and "invalid const" cases then FAIL, as expected).
# Set XRMRUN_SELFTEST_BREAK=dryrun to set DryRun = false in the DryRun case (its writes are then sent and the case FAILS, as expected).
# Set XRMRUN_SELFTEST_BREAK=bypass to set BypassPlugins and BypassFlows to false in the "bypass in DryRun" case (it then FAILS, as expected).
# The "external sends in DryRun" case runs a SendEmail and a Predict in DryRun: nothing sent, the log ends with the highlighted lines
# "would send 1 email" and "would make 1 AI call" (after the warning sign), run.json externalSends counts 2; "real external send" sends a SendEmail and
# the status line warns. Set XRMRUN_SELFTEST_BREAK=externalsend to drop the sends from the DryRun script (it then FAILS, as expected).
# The alias scenario starts XrmToolBox twice without the fake service: alias-save types an alias in the Policy tab for a made-up
# connection id, confirms the UAT tag, applies the Metadata preset and changes a cell, a switch and the run root there; alias-check
# expects them back after the restart (in the tab too) and loads a settings file in the format saved before policies existed
# (alias only). Set XRMRUN_SELFTEST_BREAK=alias to delete the saved setting in between, or =policy to drop the saved policy (FAILS).
# Set XRMRUN_SELFTEST_BREAK=targetenv to aim the "TargetEnv mismatch" case at dev (it then runs and the case FAILS, as expected).
# The "Layer A Deny" case denies Data write for manual runs on the fake connection: a Create must be Blocked before it is sent,
# with the spec 7.3 message in the log. Set XRMRUN_SELFTEST_BREAK=layera to leave Data write allowed (the case then FAILS, as expected).
# The "Policy tab" case picks the Prod tag in the tab (red connection bar and banner), raises a Prod Bridge cell and applies a
# preset (each asks "at your own risk", answered by the test). Set XRMRUN_SELFTEST_BREAK=prodwarn to raise the cell without the tab
# (no question asked, the case FAILS, as expected). It also turns on a Bridge switch on Prod (asks too; =prodswitch turns it on
# without the tab, FAILS) and leaves a tag picked but not applied (back to the applied tag once focus leaves; =tagrevert keeps the
# focus in the dropdown, FAILS). The "Prod confirmation" cases tag the fake connection Prod and answer the typed-name dialog: a wrong
# name keeps Run off and the run ends Cancelled with nothing sent, the right name (contoso-dev) runs it, DryRun asks nothing.
# Set XRMRUN_SELFTEST_BREAK=prodconfirm to type the right name in the wrong-name case (it then runs and FAILS, as expected).
# The "APIs tab" case shows the tab (it reads the fake's customapi rows: 3 Contoso APIs listed, 2 Microsoft ones behind the toggle),
# searches, picks a Deny override for contoso_RecalculateScore (a script calling it is then Blocked before it is sent, run.json
# reason set) and Inherit again (sent). Set XRMRUN_SELFTEST_BREAK=apioverride to set the override outside the tab (the run is then
# sent and the case FAILS, as expected).
# The "RunAs" cases run a script with RunAs = a made-up fake user: the log names the user, the fake gets its CallerId on the
# Create and the Delete, writes.json says runAs. With RunAs off for manual runs the script is Blocked with nothing sent; with
# another user typed in the Policy tab's allowed users it is Blocked too (then removed again). Set XRMRUN_SELFTEST_BREAK=runas
# to leave RunAs empty, =runasblock to leave RunAs allowed, or =allowedusers to skip the Policy tab's Add (each case then FAILS).
# The alias scenario also saves a RunAs allowed user (Policy tab) and a Custom API Deny override (APIs tab) and expects both back.
# It also changes the Settings window (CSV separator Tab, font 12, tab width 2, TargetEnv of a new script, Create reclassified as
# Unknown, contoso_NewMessage added as Read and SendFax tried as Read: both loosen, so both ask, answered Yes then No) and expects
# them back after the restart (window, editor, starter script), then puts the defaults back. Set XRMRUN_SELFTEST_BREAK=settings to
# save the defaults over them before the restart, or =loosen to add contoso_NewMessage outside the window (no question; each FAILS).
# The "SDK message override" case (run scenario) reclassifies Create as Unknown in the Settings window with Unknown denied: the
# Create is Blocked before it is sent and the log names the setting; Find in this environment lists the fake's two unknown
# sdkmessage names (not its Custom API), and classifying one as Read asks first; Reset puts Data write back and the script runs.
# Set XRMRUN_SELFTEST_BREAK=override to skip the reclassification (the case FAILS). The "Csv and a record link" case picks the pipe
# separator in the Settings window: the CSV and run.json files use it; =csvseparator skips the pick (the case FAILS).
# The "bridge" case (spec 8.1, 8.2): the fake connection serves \\.\pipe\xrmrun-dev (toolbar shows it) with its discovery file;
# a run of a file that isn't there gets a Failed "can't read" result and a path outside the repo folder a refusal; the Policy tab's
# switch off closes the pipe and deletes the file, on again brings both back. =bridgeswitch turns the switch off outside the
# Policy tab (the pipe stays up, the case FAILS). The bridge across processes is scripts\dev\run-bridge-check.ps1.
# The "bridge validate" case (spec 6.1, 7.6) validates files on disk over the pipe: Valid, CompileError (CS1525 on line 7), and a
# Process.Start Blocked by the code guard (layer Guard, rule and source line); with the Policy tab's Unrestricted code ticked the same
# file is Valid; the fake service gets no request; XrmRun's log gets a [bridge] Validate line. =guard ticks Unrestricted code first
# (the guarded file is Valid, the case FAILS).
# The "bridge run" case (spec 6.2, 8.2, 8.5, 10.8) runs a 2-step file over the pipe: while it runs the tab is locked, the lock bar
# names the file and the Steps tab is shown; XrmRun's log lines all start with [bridge], the client gets them without it, then the
# run.json (mode Bridge, both steps Success); the file isn't open, so a new tab runs it and is shown, and the tab shown before keeps
# its buffer. =bridgerun leaves the prefix and the Steps tab out (the case FAILS).
# The "script tabs" case (spec 6.4, 8.5, 10.1, 10.4), last of the run scenario: opening an open file shows its tab; two tabs run at
# once, each locked alone, each with its own log and Steps; a running tab refuses to close; a bridge run of an open file lands in
# its tab (shown), one of a file not open while the tab shown runs lands in a new tab behind it; a dirty tab asks before it closes
# (answered Cancel, then No); the session's files come back clean. =tabroute runs every bridge run in the tab shown (FAILS).
# The "script files" case (spec 10.4), after it: New refuses a file outside the repo folder, then writes the template (Validate:
# Valid, ScriptName = file name) and opens it clean; a Params edit on that clean buffer is saved at once; Save As writes the buffer
# to another folder and the tab follows it (header, session, outside edits, ScriptName), the old file stays; an outside edit asks
# in the dirty tab only (shown first) and reloads the clean one; a file deleted on disk leaves its tab dirty with its text, Save
# writes it back; closing the tool with dirty tabs asks once, listing them (Cancel kept when the tab alone closes, not offered when
# XrmToolBox closes all; Save all saves both). =saveas leaves the tab on its old file, =deleted ignores the deletion (each FAILS).
# The "multi-connection" case (spec 7.7, 8.1, 10.2), after it: a file aimed at uat open on Contoso Dev shows the TargetEnv mismatch
# bar over the editor (its size kept); Add a connection in the tab's dropdown adds the made-up Contoso UAT (alias uat) and moves the
# tab there (bar, Policy tab, alias follow; the bar goes); a tab on each connection runs at once (run.json names each connection);
# UAT's bridge switch on gives xrmrun-uat beside xrmrun-dev and a bridge run on it lands in its tab; moving the tab back to Contoso
# Dev brings the bar back and stops the uat pipe; the bar's fix writes "dev" into the file. =retarget leaves the tab on its
# connection when another is picked (FAILS).
# The "run history" case (spec 10.3), last: a run folder with a broken run.json is listed as Unreadable; two runs show newest
# first above it; a click on the older one shows its log in the tab's log pane marked as a past run (header linked to its folder);
# "Open the run folder" opens it (recorded, no window); the next run clears the mark; 55 run folders list 50 and "Show more",
# then all 55. =history doesn't read the history again when a run ends (FAILS).
# The "state and history per alias" case (spec 6.3, 10.3), after it: step 1 on Contoso Dev saves state@dev.json; the tab moves to
# Contoso UAT, the TargetEnv fix writes uat, step 2 alone there sees no id; the history lists only the uat run, the All environments
# box shown unticked; ticked, the dev run too, with alias and tag, marked as another tag, its log's band naming the other environment;
# Reset state on uat deletes only state@uat.json; another tab shows the box unticked, the first one ticked again. =historyalias lists
# every alias's runs unticked too (FAILS).
# The "explorer" case (spec 10.1, 10.3), before it: the Explorer shows the repo folder (scripts written before, no .xrmrun); files
# created on disk show (a burst read at most three times), one under bin never; a file and a folder renamed move; search keeps the
# matching file names and says when none does; a click opens a tab, a second one shows it again; the connections list Contoso Dev
# and Contoso UAT with their tags, a click moves the shown tab, the list is locked while it runs; a file deleted goes.
# =explorer watches nothing (FAILS). The alias scenario also picks the scripts folder in the Settings window (one outside the repo
# folder refused) and expects it back after the restart, then puts the repo folder back.
# The "validate (manual)" case clicks the toolbar's Validate on a buffer using Process: Valid (no guard for manual), nothing run or sent.
# The "agent CLI in Settings" case (spec 8.3, 11, 13.5, 17): the deploy put cli\xrmrun.ps1, the csproj template, AGENT.md and
# skills\xrmrun\SKILL.md in .xtb\root\Plugins\XrmRun\cli;
# Settings > General shows the CLI and XrmRun.Abstractions.dll there, the Copy buttons copy them (to the test, not the clipboard), the
# agent snippet holds the guide's and the skill's paths, the commands, the template path and the dotnet build line, and its status command run from %TEMP% exits 0.
# Set XRMRUN_SELFTEST_BREAK=agentpaths to look for them in Plugins\ instead (the case then FAILS, as expected).
# Before the start this script puts the download mark (Zone.Identifier) on every cli file and sets no policy for XrmToolBox: the case
# expects the marks gone and the status command (which sets -ExecutionPolicy RemoteSigned for itself, nothing looser) to exit 0. Set
# XRMRUN_SELFTEST_BREAK=downloadmark to keep the marks (the case then FAILS, as expected).
# The "tool logo" case: the export metadata's SmallImageBase64 and BigImageBase64 decode as 32 x 32 and 80 x 80 PNGs, XrmToolBox's
# Plugins\manifest.json holds the same images and BackgroundColor, and the tab icon is set at the small icon size. Set
# XRMRUN_SELFTEST_BREAK=logo to read SmallImageBase64 as null (the case then FAILS, as expected).
# Cases that wait for a log line wait until it shows (bounded), never a fixed delay.
# The run scenario also runs a 3-step script (the Steps tab must show each status live) and clicks step 3's Run button (only step 3
# may run). Set XRMRUN_SELFTEST_BREAK=steps to run every step instead of clicking (the "Run button of step 3" case then FAILS, as expected).
# The "Reset state" case stores state in step 1, reads it in a run of step 2 alone, then clicks Reset state (answered No, then Yes).
# Set XRMRUN_SELFTEST_BREAK=resetstate to answer No twice (the case then FAILS, as expected).
# The Cancel cases (spec 6.7, 8.5) cancel a long script at a checkpoint, then Force stop a script stuck in a tight loop; the run
# scenario sets XRMRUN_FORCE_STOP_DELAY_MS=1500 so Force stop is offered after 1.5 s instead of 10 s. Both check the run lock (lock
# bar, read-only editor, disabled Policy tab and buttons) during the run and its release after. Set XRMRUN_SELFTEST_BREAK=cancel to never
# click Cancel, =forcestop to never click Force stop, or =lock to read the lock before the run starts (that case then FAILS, as expected).
# The lock bar lies over the editor's top edge, so a lock resizes no window (the editor keeps its size, its text moves down inside
# WPF): a resize made WPF wait on its composition, up to 550 ms on the UI thread. =lockdock docks the bar as before (the Cancel case FAILS).
# The lock also turns the tab's connection dropdown off and on. Flat, WinForms paints it through GDI+ (4-6 ms a paint against 0.3 ms,
# and 170-470 ms stalls were once sampled there), so Windows draws it. =readback makes it flat again (the Cancel case FAILS).
# A script whose finally block outlasts the Force stop must unlock the tab and show the surviving-script bar until its thread ends;
# =surviving reads the bar before the Force stop (that case then FAILS, as expected). Its [Cleanup] still runs beside the surviving
# script (spec 6.7): it deletes the record step 1 created, the log, the bar and run.json say it ran beside the script, and the Create
# the script tries after the run is refused (the fake gets only Create, Delete); =survivingcleanup leaves out the [Cleanup] attribute
# (that case then FAILS, as expected). The PollUntil case polls an outbox record the
# self-test fills after the second attempt; =poll never fills it (the poll times out and the case FAILS, as expected).
# The tracking case creates 3 records for real, then calls ctx.DeleteTracked: none may be left in the fake service and tracked.json
# lists the 3 creates. Set XRMRUN_SELFTEST_BREAK=deletetracked to leave out the DeleteTracked call (the case then FAILS, as expected).
# The cleanup case cancels a step after 3 real creates: the [Cleanup] method must still run (the Cancel button is offered again for
# it), delete the 3 records with DeleteTracked, and show in the Steps tab's cleanup row. Set XRMRUN_SELFTEST_BREAK=cleanup to leave
# out the [Cleanup] attribute (the case then FAILS, as expected).
# The ctx.Expect checks case makes three checks in step 2, one failing, and one in the cleanup: step 2 Failed with "1 of 3 checks
# failed", the tick and cross log lines in the success and error colours, "2/3 checks" and its list in the Steps tab, run.json checks. Set
# XRMRUN_SELFTEST_BREAK=checks to show no checks in the Steps tab (the case then FAILS, as expected).
# The @include cases run a script that pulls in helpers\IncludeFinders.cs from the scripts folder (the log names it, run.json lists it
# with its sha256, the run folder copies it under included\), then one whose @include names a missing file (CompileError, XR0004 on
# line 1). Set XRMRUN_SELFTEST_BREAK=include to leave the first script's @include line out (that case then FAILS, as expected).
# The "log order" case holds back the post that shows a run's log lines 300 ms and runs a script that ends CompileError: the run
# header must still be the first line, the error under it. Set XRMRUN_SELFTEST_BREAK=logorder to let the run's end add its errors
# without first showing the lines still on their way (the error then comes first and the case FAILS, as expected).
# The "scenarios" case opens a script with three scenarios: the Params dropdown, Outlook picked (its consts marked and disabled, the
# file's bytes unchanged), a run of it (header, run folder and history row name it), Run all scenarios (status line "Scenario 2/3",
# then "Failed, 3 scenarios: 2 passed, 1 failed", a history row each with its checks, the filter), Reset state on Outlook
# only, the same series over the bridge, and a scenario renamed in the buffer. Set XRMRUN_SELFTEST_BREAK=scenarios to drop the pick
# (the case then FAILS, as expected).
# The Params case opens a script with a BOM and CRLF, changes a toggle and a number in the Params tab (the clean file must change
# at once, only in those literals), types a quote (refused inline), picks a fake user (the email is stored), then checks a dirty
# buffer is not saved and an outside change asks (dirty) or reloads (clean). Set XRMRUN_SELFTEST_BREAK=params to skip the toggle
# (the case then FAILS, as expected).
# The outputs case writes out\accounts.csv and logs a record: run.json files lists the CSV, its log line links to the file, the
# record's line links to its made-up form URL, and a click on that link (mouse messages sent to the log pane's own window, the
# opener swapped so no browser opens) reaches it. Set XRMRUN_SELFTEST_BREAK=outputs to log the id instead of the record (FAILS).
# A UI thread gap over 250 ms fails only when stack samples of the UI thread taken during it show XrmRun code; XrmToolBox's own
# work is a WARN line. Set XRMRUN_SELFTEST_BREAK=uistall to hold the UI thread 400 ms in XrmRun code during the cold compile (FAILS).
# The editor scenario also posts key messages to the editor's own window handle (never global input; src\XrmRun.Plugin\KeyTest.cs).
# Set XRMRUN_NO_KEYROUTING=1 to record the baseline without the key routing (the Ctrl+Shift checks then FAIL, as expected).
# Set XRMRUN_NO_RESOLVER=1 before running to test XrmToolBox's own subfolder resolution without the tool's resolver.
# The screenshots scenario takes the README's pictures (docs/images): the samples are copied into -ScreenshotRepo (default
# C:\contoso-scripts, made for the run and deleted after; it must not exist yet), a folder whose path names no user, since the log's
# first line shows the run folder in full. The tool restores XrmToolBox's window without taking focus (it shows on screen for about
# 20 s), prints it per picture, and refuses a picture whose texts name the user. On PASS the pictures replace docs\images\*.png.
# The uiclicks scenario (spec 10.10) runs with XRMRUN_UI_TIMING=1, so the debug traces are on (written to .xtb\selftest\traces). It
# restores XrmToolBox's window without taking focus (it shows on screen for about a minute) and, with two script tabs open and again
# with six, clicks by code four times through the Run menu, the run history's menu, the connection and Scenario dropdowns, each side
# pane tab, each script tab, the Explorer, the run history, the Settings window (shown without focus) and each pane's splitter (drag
# of 6 moves, its drop 40 px further timed alone, fold and unfold by the chevron; mouse messages sent to the splitter's own window). It prints each action's first
# and warm (median of the later rounds) time, from the call to its repaint, and fails when a warm time is over 100 ms (a dropdown's
# counted from a plain Windows dropdown timed beside it, whose slide animation is Windows' own), a new tab over 150 ms, or the
# first Policy tab show over 300 ms. It also checks
# the trace: a slow handler and its stall, a stall outside XrmRun, the header, the first uses, Copy traces, and that no connection
# name, URL, script text or user shows in it. The trace's lines and the UI thread's stalls (with stack samples) are printed too.
# Set XRMRUN_SELFTEST_BREAK=slowclick to hold the side pane's tab switch handler 200 ms (its warm time then FAILS, as expected),
# =noprewarm to leave the Policy pane's making to its first show (the first Policy show check then FAILS), or =settingslayout to lay
# the Settings window out again each time it is shown (about 85 ms instead of 30: slower, still under the limit). The run scenario's "Policy and APIs first show" case (spec 10.5) opens a new tab,
# changes the fake's policy and runs a script before either pane is built, then shows each first: they show the policy as it is
# now, locked during the run. Set XRMRUN_SELFTEST_BREAK=firstshow to build them showing no connection (the case FAILS). The
# run scenario's "debug traces off" case checks no trace is recorded without the setting; the alias scenario ticks Debug traces in
# the Settings window and expects it back, with a trace file, after the restart.
# The run scenario's "panes" case (spec 10.1), last but one, restores the window without focus and drives the splitters of the
# Explorer, the side pane and the log with mouse and key messages sent to their own windows: drag (nothing resizes before the drop),
# chevron fold, Enter unfold, a drag past half the minimum folds, an arrow key, a double-click reset, another tab showing the same
# sizes, the layout saved with the settings, a saved size larger than the window shown smaller, and a run with the side pane folded
# showing its lock bar and status line. alias-save saves a layout (Explorer 9000 px, side pane folded, log 200 px) and alias-check
# expects it back after the restart, the Explorer shown as wide as the window lets it. Set XRMRUN_SELFTEST_BREAK=panes to keep a
# tab shown with the sizes it had (the panes case then FAILS, as expected).
param(
    [Parameter(Mandatory)][ValidateSet('round1', 'round2', 'oldlib', 'editor', 'run', 'alias', 'screenshots', 'uiclicks')][string]$Scenario,
    [int]$TimeoutSec = 120,
    [string]$ScreenshotRepo = 'C:\contoso-scripts',
    # Skip the build and deploy: test the XrmRun files the test copy holds, such as a package installed by check-package.ps1.
    [switch]$NoBuild
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent | Split-Path -Parent
$app = Join-Path $repo '.xtb\app'
$exe = Join-Path $app 'XrmToolBox.exe'
$outDir = Join-Path $repo '.xtb\selftest'
$json = Join-Path $outDir "$Scenario.json"

function Get-TestXtb { Get-Process XrmToolBox -ErrorAction SilentlyContinue | Where-Object { $_.Path -and $_.Path.StartsWith($app, 'OrdinalIgnoreCase') } }
if (Get-TestXtb) { Write-Host 'FAIL: a test XrmToolBox (.xtb\app) is already running; close it first.'; exit 2 }
New-Item -ItemType Directory $outDir -Force | Out-Null
Remove-Item "$outDir\$Scenario*" -Force -ErrorAction SilentlyContinue

Add-Type -AssemblyName System.Drawing
Add-Type @'
using System; using System.Collections.Generic; using System.Runtime.InteropServices; using System.Drawing; using System.Drawing.Imaging;
public static class WinCap {
  delegate bool EnumProc(IntPtr h, IntPtr l);
  [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc p, IntPtr l);
  [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
  [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
  [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int c);
  [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
  [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr h, IntPtr dc, uint f);
  [StructLayout(LayoutKind.Sequential)] struct RECT { public int L, T, R, B; }
  public static int Capture(uint[] pids, string prefix) {
    var list = new List<IntPtr>();
    EnumWindows((h, l) => { uint p; GetWindowThreadProcessId(h, out p); if (Array.IndexOf(pids, p) >= 0 && IsWindowVisible(h)) list.Add(h); return true; }, IntPtr.Zero);
    int n = 0;
    foreach (var h in list) {
      ShowWindow(h, 4); // SW_SHOWNOACTIVATE: restore without taking focus
      System.Threading.Thread.Sleep(500);
      RECT r; GetWindowRect(h, out r);
      int w = r.R - r.L, ht = r.B - r.T; if (w < 20 || ht < 20) continue;
      using (var bmp = new Bitmap(w, ht)) { using (var g = Graphics.FromImage(bmp)) { IntPtr dc = g.GetHdc(); PrintWindow(h, dc, 2); g.ReleaseHdc(dc); }
        bmp.Save(prefix + (n == 0 ? "" : "-" + (n + 1)) + ".png", ImageFormat.Png); n++; }
    }
    return n;
  }
}
'@ -ReferencedAssemblies System.Collections, System.Drawing.Common, System.Drawing.Primitives, System.Private.Windows.GdiPlus, System.Private.Windows.Core,System.Runtime.InteropServices, System.Threading.Thread, System.Linq

$rc = 1
try {
    if ($Scenario -eq 'oldlib') { & (Join-Path $PSScriptRoot 'old-immutable-check.ps1') -Place }
    if ($NoBuild) { Write-Host 'No build: testing the XrmRun files already in .xtb\root\Plugins.' }
    else {
        Write-Host 'Building...'
        $b = & dotnet build (Join-Path $repo 'src\XrmRun.Plugin\XrmRun.Plugin.csproj') -c Debug --nologo -v q 2>&1
        if ($LASTEXITCODE -ne 0) { $b | Where-Object { $_ -match ' error ' } | Select-Object -First 15 | Write-Host; throw 'build failed' }
    }
    # The spike tool is retired: take it out of the test copy so XrmToolBox lists only "XrmRun".
    $plugins = Join-Path $repo '.xtb\root\Plugins'
    $spike = @('XrmRun.Spike.dll', 'XrmRun.Spike.pdb') | ForEach-Object { Join-Path $plugins $_ } | Where-Object { Test-Path $_ }
    if ($spike) { $spike | Remove-Item -Force; Remove-Item (Join-Path $plugins 'manifest.json') -Force -ErrorAction SilentlyContinue }

    # Belt and braces for unattended runs: XrmToolBox's own "close tabs?" confirmation off (test root settings only).
    $settings = Join-Path $repo '.xtb\root\Settings\XrmToolBox.Settings.xml'
    if (Test-Path $settings) {
        $x = Get-Content $settings -Raw
        $x2 = $x -replace '<CloseEachPluginSilently>false</CloseEachPluginSilently>', '<CloseEachPluginSilently>true</CloseEachPluginSilently>' -replace '<CloseOpenedPluginsSilently>false</CloseOpenedPluginsSilently>', '<CloseOpenedPluginsSilently>true</CloseOpenedPluginsSilently>'
        if ($x2 -ne $x) { Set-Content $settings $x2 -NoNewline -Encoding UTF8 }
    }
    # The alias scenario starts XrmToolBox twice (save, then check after the restart), without the fake service.
    $phases = if ($Scenario -eq 'alias') { @('alias-save', 'alias-check') } else { @($Scenario) }
    if ($Scenario -eq 'screenshots') {
        if (Test-Path $ScreenshotRepo) { throw "$ScreenshotRepo already exists: pick another -ScreenshotRepo (it is deleted after the run)." }
        New-Item -ItemType Directory (Join-Path $ScreenshotRepo 'scripts') -Force | Out-Null
        $madeScreenshotRepo = $true
        Copy-Item (Join-Path $repo 'samples\scripts\*') (Join-Path $ScreenshotRepo 'scripts') -Recurse
        $env:XRMRUN_SCREENSHOT_REPO = $ScreenshotRepo
    }
    $allOk = $true
    foreach ($phase in $phases) {
    $json = Join-Path $outDir "$phase.json"
    $env:XRMRUN_SELFTEST = $phase
    if ($Scenario -eq 'alias') { Remove-Item Env:XRMRUN_FAKE_SERVICE -ErrorAction SilentlyContinue } else { $env:XRMRUN_FAKE_SERVICE = '1' }
    $env:XRMRUN_FORCE_STOP_DELAY_MS = '1500'
    if ($Scenario -eq 'run') {
        # The "agent CLI in Settings" case: every cli file gets the download mark of a downloaded file. The snippet's status
        # command sets RemoteSigned for its own process, which refuses a marked script: XrmRun must remove the marks for it to run.
        foreach ($f in Get-ChildItem (Join-Path $plugins 'XrmRun\cli') -File -Recurse) {
            Set-Content -LiteralPath $f.FullName -Stream Zone.Identifier -Value "[ZoneTransfer]`r`nZoneId=3"
        }
    }
    # No policy through the environment: the snippet's command must run as is on this machine's policy (Restricted by default).
    Remove-Item Env:PSExecutionPolicyPreference -ErrorAction SilentlyContinue
    if ($Scenario -eq 'uiclicks') { $env:XRMRUN_UI_TIMING = '1' } else { Remove-Item Env:XRMRUN_UI_TIMING -ErrorAction SilentlyContinue }
    $p = Start-Process $exe -ArgumentList "/overridepath:`"$(Join-Path $repo '.xtb\root')`"", '/plugin:"XrmRun"' -WindowStyle Minimized -PassThru
    Write-Host "Started test XrmToolBox pid $($p.Id), waiting up to $TimeoutSec s..."
    $deadline = (Get-Date).AddSeconds($TimeoutSec)
    while (-not (Test-Path $json) -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 500 }
    if (-not (Test-Path $json)) {
        Write-Host "FAIL: timeout, no $json"
        $pids = [uint32[]]@(Get-TestXtb | ForEach-Object { $_.Id })
        $n = [WinCap]::Capture($pids, (Join-Path $outDir "$phase-timeout"))
        Write-Host "Captured $n window(s) to $outDir\$phase-timeout*.png"
        $allOk = $false
        break
    } else {
        Start-Sleep -Seconds 1
        $r = Get-Content $json -Raw | ConvertFrom-Json
        $ok = $true
        Write-Host "== $phase (own resolver: $($r.resolverOn)) =="
        foreach ($c in $r.compiles) {
            Write-Host ("compile {0,-10} ok={1} status={2} total={3} ms" -f $c.label, $c.ok, $c.status, $c.elapsedMs)
            if ($c.label -ne 'broken' -and -not $c.ok) { $ok = $false }
            if ($c.label -eq 'broken') { $c.lines | Where-Object { $_ -like 'ERROR*' } | ForEach-Object { Write-Host "    $_" }; if ($c.ok) { $ok = $false } }
        }
        Write-Host "SCI: $($r.sci.version)  $($r.sci.location)"
        $srm = $r.assemblyLoads | Where-Object name -eq 'System.Reflection.Metadata' | ForEach-Object { "$($_.version)  $($_.location)" }
        Write-Host "SRM: $($srm -join ' | ')"
        foreach ($t in $r.tools) { Write-Host ("tool {0,-28} {1}  {2}" -f $t.assembly, $t.status, $t.name); if ($t.status -ne 'opened') { $ok = $false } }
        Write-Host "load errors: $(@($r.loadErrors).Count)"
        $r.loadErrors | Select-Object -First 15 | ForEach-Object { Write-Host "    $($_.type): $($_.message)" }
        $r.notes | ForEach-Object { Write-Host "NOTE: $_" }
        if ($Scenario -eq 'run') {      # scripts through the UI path with the fake service, and their run folders
            $idle = $r.extra.runIdle
            Write-Host ("waited {0} ms for XrmToolBox's start-up work on the UI thread (worst gap {1} ms, start-up gap seen {2}, last busy at +{3} ms) before the first run" -f $idle.watchedMs, $idle.uiMaxGapMs, $idle.sawStartupGap, $idle.lastBusyAtMs)
            foreach ($s in @($idle.stalls) | Where-Object { $_ }) { Write-Host ("  start-up stall {0} ms, in XrmRun: {1}, first non-framework frame of {2} sample(s): {3}" -f $s.gapMs, $s.inXrmRun, $s.samples, (@($s.frames) | Where-Object { $_ -notmatch '^(mscorlib|System|WindowsBase|Presentation)' } | Select-Object -First 1)) }
            foreach ($c in $r.extra.run) {
                Write-Host ("{0} {1}: status={2} (expected {3}), status line [{4}], run {5} ms, UI thread: {7} ms before the first await, max gap {6} ms (at +{8} ms; a separate thread's max gap {9} ms; {10})" -f $(if ($c.ok) { 'ok  ' } else { 'FAIL' }), $c.label, $c.status, $c.expected, $c.statusText, $c.elapsedMs, $c.uiMaxGapMs, $c.uiSyncStartMs, $c.uiMaxGapStartedAtMs, $c.otherThreadMaxGapMs, $c.gcs)
                ($c.logText -split "`r?`n") | Where-Object { $_ } | ForEach-Object { Write-Host "      log: $_" }
                $f = $c.runFolder
                Write-Host ("      run folder ok={0}: under run root {1}, files {2}, latest.json {3}, run.json status {4}, errors ok {7} (type {8}), first line names it {5}, linked to {6}" -f $f.ok, $f.underRunRoot, $f.filesPresent, $f.latestPresent, $f.runJsonStatus, $f.firstLineNamesFolder, $f.firstLineLink, $f.errorsOk, $f.runJsonErrorType)
                if ($c.consts) { $k = $c.consts; Write-Host ("      consts ok={0}: script folder {1}, params.json host.ScriptName {2}, host.DryRun {3}, params.TimeoutSec {4}" -f $k.ok, $k.scriptFolder, $k.paramsHostScriptName, $k.paramsHostDryRun, $k.paramsTimeoutSec) }
                if ($c.dryRun) { $d = $c.dryRun; Write-Host ("      dry run ok={0}: fake requests {1} (expected 1), run.json dryRun {2}, writes {3}, writes.json entries {4}" -f $d.ok, $d.fakeRequestsRecorded, $d.runJsonDryRun, $d.runJsonWrites, $d.writesJsonCount) }
                if ($c.bypass) { Write-Host ("      bypass ok={0}: writes.json parameters [{1}]" -f $c.bypass.ok, $c.bypass.writesJsonParameters) }
                if ($c.steps) { $k = $c.steps; Write-Host ("      steps ok={0}: Steps tab [{1}], run.json steps [{2}], step 3 logged {3}" -f $k.ok, $k.paneRows, $k.runJsonSteps, $k.step3Logged); $k.shown | ForEach-Object { Write-Host "        shown: $_" } }
                if ($null -ne $c.listedBeforeRun) { Write-Host ("      listed before the run [{0}] after {1} ms, button found {2}, Steps tab after [{3}], run.json steps [{4}]" -f $c.listedBeforeRun, $c.listedMs, $c.buttonFound, $c.paneRows, $c.runJsonSteps) }
                if ($c.blocked) { $k = $c.blocked; Write-Host ("      blocked ok={0}: fake requests {1} (expected 0), script logged {2}, run.json blocked layer {3}, rule [{4}]" -f $k.ok, $k.fakeRequestsRecorded, $k.scriptLogged, $k.runJsonBlockedLayer, $k.runJsonBlockedRule) }
                if ($null -ne $c.savedAfterStep1) { Write-Host ("      state: saved after step 1 {0}, step 2 alone read it {1}, No kept it {2} [{3}], Yes deleted it {4} [{5}], step 2 after reset found none {6}" -f $c.savedAfterStep1, $c.step2Alone, $c.keptAfterNo, $c.statusAfterNo, $c.goneAfterYes, $c.statusAfterYes, $c.step2AfterReset) }
                if ($null -ne $c.duringRun) { Write-Host ("      lock during the run [{0}], after [{1}], button after the click [{2}{3}], Steps tab [{4}], run.json steps [{5}], lastCheckpoint [{6}], status [{7}]" -f $c.duringRun, $c.afterRun, $c.buttonAfterClick, $c.buttonAfterCancel, $c.paneRows, $c.runJsonSteps, $c.runJsonLastCheckpoint, $c.runJsonStatus) }
                if ($null -ne $c.lockKeptEditorSize) { Write-Host ("      lock kept the editor's size {0}: {1}" -f $c.lockKeptEditorSize, $c.editor) }
                if ($null -ne $c.lockDropdownDrawnByWindows) { Write-Host ("      lock turned off a connection dropdown drawn by Windows {0}: {1}" -f $c.lockDropdownDrawnByWindows, $c.dropdown) }
                if ($null -ne $c.offered) { Write-Host ("      Force stop offered {0} after {1} ms (delay {2} ms), run ended {3}" -f $c.offered, $c.offeredAfterMs, $c.delayMs, $c.ended) }
                if ($null -ne $c.barAfterRun) { Write-Host ("      surviving-script bar before Force stop {0}, after the run {1} [{4}], hidden when the thread ended {2}; tab after [{3}]; cleanup beside it {5}, run.json cleanup {6}, fake requests [{7}]" -f $c.barBeforeForceStop, $c.barAfterRun, $c.barHiddenWhenThreadEnded, $c.afterRun, $c.barText, $c.cleanedBeside, $c.runJsonCleanup, $c.fakeRequestsAfterThreadEnded) }
                if ($c.label -eq 'run history') { 'before', 'twoRuns', 'pastLog', 'openFolder', 'nextRun', 'showMore', 'exception' | Where-Object { $c.$_ } | ForEach-Object { Write-Host "      ${_}: $($c.$_)" } }
                if ($c.runFolder.runJsonConnection) { Write-Host "      run.json env / connection / mode: $($c.runFolder.runJsonConnection)" }
                if (-not $c.ok) { $ok = $false }
                # The cold compile measures 15-26 ms once XrmToolBox's start-up work is out of the way (the idle wait above). A gap
                # fails only when the UI thread's stack samples show XrmRun code (or no sample was taken); XrmToolBox's own work warns.
                foreach ($s in @($c.uiStalls) | Where-Object { $_ -and $_.gapMs -gt 250 }) {
                    Write-Host ("      UI stall {0} ms at +{1} ms, in XrmRun: {2} ({4}), {3} sample(s), GCs meanwhile gen0 +{5} gen2 +{6}, other thread paused {7} ms; top frames:" -f $s.gapMs, $s.atMs, $s.inXrmRun, $s.samples, $s.xrmRunFrame, $s.gcGen0, $s.gcGen2, $s.otherThreadGapMs)
                    @($s.frames) | Select-Object -First 8 | ForEach-Object { Write-Host "        $_" }
                    # Samples taken once the run had ended (the window's paint and layout after it): evidence only, never classify.
                    if ($s.lateFrames) { Write-Host "      after the run ended:"; @($s.lateFrames) | Select-Object -First 8 | ForEach-Object { Write-Host "        $_" } }
                }
                foreach ($a in @($c.slowAppends) | Where-Object { $_ }) { Write-Host ("      slow log append {0} ms (log {1} chars, GCs gen0 +{2} gen2 +{3}): {4}" -f $a.ms, $a.chars, $a.gcGen0, $a.gcGen2, $a.text) }
                if ($c.uiOursMaxGapMs -gt 250) { Write-Host "FAIL: UI thread blocked for $($c.uiOursMaxGapMs) ms in XrmRun code during '$($c.label)'"; $ok = $false }
                if ($c.uiOthersMaxGapMs -gt 250) { Write-Host "WARN: UI thread blocked for $($c.uiOthersMaxGapMs) ms in XrmToolBox's own code during '$($c.label)' (not a failure)" }
            }
        }
        if ($Scenario -eq 'editor') {   # AvalonEdit checks done through its API, no input sent
            foreach ($c in $r.extra.editor) { Write-Host ("{0} {1}: {2}" -f $(if ($c.ok) { 'ok  ' } else { 'FAIL' }), $c.check, $c.detail); if (-not $c.ok) { $ok = $false } }
        }
        if ($Scenario -eq 'alias') {    # the alias box and its saved setting, through the tool's own controls
            foreach ($c in $r.extra.alias) { Write-Host ("{0} {1}: {2}" -f $(if ($c.ok) { 'ok  ' } else { 'FAIL' }), $c.check, $c.detail); if (-not $c.ok) { $ok = $false } }
            if (@($r.extra.alias).Count -eq 0) { $ok = $false }
        }
        if ($Scenario -eq 'uiclicks') {  # UI timings with the debug traces on
            Write-Host ("waited {0} ms for XrmToolBox's start-up work (worst gap {1} ms) before the clicks" -f $r.extra.uiclicksIdle.watchedMs, $r.extra.uiclicksIdle.uiMaxGapMs)
            Write-Host ('{0,-8} {1,-36} {2,8} {3,8} {4,8}  times (ms)' -f 'tabs', 'action', 'first', 'warm', 'max')
            foreach ($a in @($r.extra.uiclicksActions) | Sort-Object phase, @{ Expression = { [int]$_.warmMs }; Descending = $true }) {
                $over = if ($null -ne $a.overReferenceMs) { "  ($($a.overReferenceMs) ms more than the plain one)" } else { '' }
                Write-Host ('{0,-8} {1,-36} {2,8} {3,8} {4,8}  {5}{6}{7}' -f $a.phase, $a.action, $a.firstMs, $a.warmMs, $a.maxMs, (@($a.times) -join ' '), $over, $(if ($a.ok) { '' } else { '  FAIL' }))
            }
            foreach ($s in @($r.extra.uiclicksStalls) | Where-Object { $_ }) {
                Write-Host ("UI stall {0} ms at +{1} ms, in XrmRun: {2} ({3}); top frames:" -f $s.gapMs, $s.atMs, $s.inXrmRun, $s.xrmRunFrame)
                @($s.frames) | Select-Object -First 10 | ForEach-Object { Write-Host "    $_" }
            }
            Write-Host 'trace:'
            @($r.extra.uiclicksTrace) | ForEach-Object { Write-Host "  $_" }
            foreach ($c in $r.extra.uiclicks) { Write-Host ("{0} {1}: {2}" -f $(if ($c.ok) { 'ok  ' } else { 'FAIL' }), $c.check, $c.detail); if (-not $c.ok) { $ok = $false } }
            if (@($r.extra.uiclicks).Count -lt 8) { $ok = $false }
        }
        if ($Scenario -eq 'screenshots') {
            foreach ($c in $r.extra.screenshots) { Write-Host ("{0} {1}: {2}" -f $(if ($c.ok) { 'ok  ' } else { 'FAIL' }), $c.check, $c.detail); if (-not $c.ok) { $ok = $false } }
            if (@($r.extra.screenshots).Count -lt 4) { $ok = $false }
            if ($ok) {
                $images = Join-Path $repo 'docs\images'
                New-Item -ItemType Directory $images -Force | Out-Null
                Copy-Item (Join-Path $outDir 'screenshots\*.png') $images -Force
                Write-Host "Pictures copied to $images"
            }
        }
        Write-Host ($(if ($ok) { 'PASS' } else { 'FAIL' }) + "  (details: $json)")
        if (-not $ok) { $allOk = $false }
    }
    # The next start needs this XrmToolBox gone (it closes itself once its JSON is written).
    Get-TestXtb | ForEach-Object { $_.WaitForExit(15000) | Out-Null }
    }
    if ($allOk) { $rc = 0 }
}
catch { Write-Host "ERROR: $_" }
finally {
    Remove-Item Env:XRMRUN_SELFTEST -ErrorAction SilentlyContinue
    Remove-Item Env:XRMRUN_FAKE_SERVICE -ErrorAction SilentlyContinue
    Remove-Item Env:XRMRUN_FORCE_STOP_DELAY_MS -ErrorAction SilentlyContinue
    Remove-Item Env:XRMRUN_UI_TIMING -ErrorAction SilentlyContinue
    Remove-Item Env:XRMRUN_SCREENSHOT_REPO -ErrorAction SilentlyContinue
    $left = Get-TestXtb
    if ($left) {
        $left | ForEach-Object { $_.WaitForExit(15000) | Out-Null }
        Get-TestXtb | ForEach-Object { Write-Host "Test XrmToolBox pid $($_.Id) did not exit; killing it."; Stop-Process -Id $_.Id -Force }
    }
    if ($Scenario -eq 'oldlib') { & (Join-Path $PSScriptRoot 'old-immutable-check.ps1') -Remove }
    if ($madeScreenshotRepo) { Remove-Item $ScreenshotRepo -Recurse -Force -ErrorAction SilentlyContinue }
}
exit $rc
