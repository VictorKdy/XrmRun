# pwsh -File scripts\dev\capture-xtb-windows.ps1 -Name tools -Set "DoNotShowStartPage=true;DisplayOrder=Most used"
#   (-OpenTool opens XrmRun at start; add ;DisplayLargeIcons=false for the list view instead of tiles; -WaitSec 25 by default)
# Starts the TEST XrmToolBox (.xtb\app with /overridepath:.xtb\root, ADR-0004) without a self-test, waits, saves each of its visible
# windows with PrintWindow to .xtb\screens\<Name>*.png, then kills it (only a process whose path is under .xtb\app). Sends no mouse
# or keyboard input. Each Element=value of -Set (separated by ;) sets that element of the test copy's Settings\XrmToolBox.Settings.xml for that start;
# the file is put back after. For looks the self-test cannot judge, such as the tool's logo in XrmToolBox's tool list.
param(
    [Parameter(Mandatory)][string]$Name,
    [switch]$OpenTool,
    [string]$Set = '',
    [int]$WaitSec = 25
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent | Split-Path -Parent
$app = Join-Path $repo '.xtb\app'
$outDir = Join-Path $repo '.xtb\screens'
function Get-TestXtb { Get-Process XrmToolBox -ErrorAction SilentlyContinue | Where-Object { $_.Path -and $_.Path.StartsWith($app, 'OrdinalIgnoreCase') } }
if (Get-TestXtb) { Write-Host 'FAIL: a test XrmToolBox (.xtb\app) is already running; close it first.'; exit 2 }
New-Item -ItemType Directory $outDir -Force | Out-Null

Add-Type @'
using System; using System.Collections.Generic; using System.Runtime.InteropServices; using System.Drawing; using System.Drawing.Imaging;
public static class XtbCap {
  delegate bool EnumProc(IntPtr h, IntPtr l);
  [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc p, IntPtr l);
  [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
  [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
  [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
  [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr h, IntPtr dc, uint f);
  [StructLayout(LayoutKind.Sequential)] struct RECT { public int L, T, R, B; }
  public static int Capture(uint[] pids, string prefix) {
    var list = new List<IntPtr>();
    EnumWindows((h, l) => { uint p; GetWindowThreadProcessId(h, out p); if (Array.IndexOf(pids, p) >= 0 && IsWindowVisible(h)) list.Add(h); return true; }, IntPtr.Zero);
    int n = 0;
    foreach (var h in list) {
      RECT r; GetWindowRect(h, out r);
      int w = r.R - r.L, ht = r.B - r.T; if (w < 200 || ht < 200) continue;
      using (var bmp = new Bitmap(w, ht)) { using (var g = Graphics.FromImage(bmp)) { IntPtr dc = g.GetHdc(); PrintWindow(h, dc, 2); g.ReleaseHdc(dc); }
        bmp.Save(prefix + (n == 0 ? "" : "-" + (n + 1)) + ".png", ImageFormat.Png); n++; }
    }
    return n;
  }
}
'@ -ReferencedAssemblies System.Collections, System.Drawing.Common, System.Drawing.Primitives, System.Private.Windows.GdiPlus, System.Private.Windows.Core, System.Runtime.InteropServices, System.Linq

Remove-Item Env:XRMRUN_SELFTEST -ErrorAction SilentlyContinue
$env:XRMRUN_FAKE_SERVICE = '1'
$argList = @("/overridepath:`"$(Join-Path $repo '.xtb\root')`"")
if ($OpenTool) { $argList += '/plugin:"XrmRun"' }
$settings = Join-Path $repo '.xtb\root\Settings\XrmToolBox.Settings.xml'
$saved = if (Test-Path $settings) { Get-Content $settings -Raw } else { $null }
$pairs = @($Set -split ';' | Where-Object { $_ })
if ($pairs.Count -and -not $saved) { throw "No $settings to change: start the test copy once first." }
if ($pairs.Count) {
    $x = $saved
    foreach ($pair in $pairs) {
        $element, $value = $pair -split '=', 2
        if ($x -notmatch "<$element>[^<]*</$element>") { throw "No <$element> in $settings" }
        $x = $x -replace "<$element>[^<]*</$element>", "<$element>$([Security.SecurityElement]::Escape($value))</$element>"
    }
    Set-Content $settings $x -NoNewline -Encoding UTF8
}
try {
    Start-Process (Join-Path $app 'XrmToolBox.exe') -ArgumentList $argList -WindowStyle Normal | Out-Null
    Start-Sleep -Seconds $WaitSec
    $pids = [uint32[]]@(Get-TestXtb | ForEach-Object { $_.Id })
    $n = [XtbCap]::Capture($pids, (Join-Path $outDir $Name))
    Write-Host "Captured $n window(s) to $outDir\$Name*.png"
}
finally {
    Get-TestXtb | Stop-Process -Force
    Start-Sleep -Seconds 1
    if ($saved) { Set-Content $settings $saved -NoNewline -Encoding UTF8 }
}
