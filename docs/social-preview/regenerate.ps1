# regenerate.ps1 - rebuilds social-preview.png from the LIVE app.
# Pipeline:
#   1. Restore the window if minimized, UIA scroll-to-top + CLIENT-AREA
#      PrintWindow (flag 3 = PW_CLIENTONLY|PW_RENDERFULLCONTENT, sized from
#      GetClientRect) of the running SSD Watchdog window (Advanced view).
#      Since #36 the app is borderless (WindowStyle=None + WindowChrome): the
#      in-window header IS the window's bar, so window == client and the
#      capture carries the app's own bar with its min/max/close chips.
#      Client-only keeps any OS chrome out of the capture entirely.
#   2. GDI+ crop 1280x876 from client (10,9): app bar (chips top-right) +
#      WRITING NOW strip + both drive-card rows + Top-writers + Incident
#      timeline, cut between the 2nd and 3rd writer rows.
#   3. Headless Edge screenshot of overlay.html (the crop plus flat patches
#      carrying fictional drive models / writer names) at 1280x876.
# Re-tune the patch/new coordinates in overlay.html when the drive layout or
# window metrics change. The fictional names must stay fictional - never bake
# real drive models, serials, or process names into the shipped preview.
param(
  [string]$OutDir = $PSScriptRoot,
  [string]$WorkDir = "$env:TEMP\opencode\ssd-watchdog-notes"
)
$ErrorActionPreference = "Stop"
New-Item -ItemType Directory -Force $WorkDir | Out-Null
New-Item -ItemType Directory -Force $OutDir | Out-Null

# 1. capture: restore + scroll-to-top + client-only PrintWindow (no OS chrome).
# Several ssd-watchdog processes can coexist (installed app, windowless stray
# dev instances); pick the one that owns the main window, not the first pid.
$procs = @(Get-Process ssd-watchdog -ErrorAction Stop)
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type @"
using System;
using System.Runtime.InteropServices;
public static class RegHero {
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr hWnd, IntPtr hdcBlt, uint nFlags);
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L, T, R, B; }
    [DllImport("user32.dll")] public static extern bool GetClientRect(IntPtr hWnd, out RECT rect);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr hWnd, int cmd);
    [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr hWnd);
}
"@
Add-Type -AssemblyName System.Drawing
$root = [System.Windows.Automation.AutomationElement]::RootElement
# the real main window (title 'SSD Watchdog'), not WPF helper/hidden windows
$win = $null
foreach ($p in $procs) {
    $cond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ProcessIdProperty, $p.Id)
    $w = @($root.FindAll([System.Windows.Automation.TreeScope]::Children, $cond) |
        Where-Object { [IntPtr]$_.Current.NativeWindowHandle -ne [IntPtr]::Zero -and $_.Current.Name -eq 'SSD Watchdog' }) |
        Select-Object -First 1
    if ($w) { $win = $w; $procId = $p.Id; break }
}
if (-not $win) { "MAIN WINDOW NOT FOUND among ssd-watchdog pids: $($procs.Id -join ', ')"; exit 1 }
$hwnd = [IntPtr]$win.Current.NativeWindowHandle
if ([RegHero]::IsIconic($hwnd)) { [void][RegHero]::ShowWindow($hwnd, 9); Start-Sleep -Milliseconds 900 }
$svCond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ClassNameProperty, "ScrollViewer")
foreach ($sv in @($win.FindAll([System.Windows.Automation.TreeScope]::Descendants, $svCond))) {
    $spObj = $null
    if ($sv.TryGetCurrentPattern([System.Windows.Automation.ScrollPattern]::Pattern, [ref]$spObj)) {
        $sp = [System.Windows.Automation.ScrollPattern]$spObj
        try { $sp.SetScrollPercent(-1.0, 0.0) } catch { try { $sp.SetScrollPercent(0.0, 0.0) } catch { "scroll skipped: $($_.Exception.Message)" } }
        Start-Sleep -Milliseconds 800
    }
}
$cr = New-Object RegHero+RECT
[void][RegHero]::GetClientRect($hwnd, [ref]$cr)
$cw = $cr.R - $cr.L; $ch = $cr.B - $cr.T
$bmp = New-Object System.Drawing.Bitmap ([int]$cw), ([int]$ch), ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
$g = [System.Drawing.Graphics]::FromImage($bmp)
$hdc = $g.GetHdc()
$ok = [RegHero]::PrintWindow($hwnd, $hdc, 3)
$g.ReleaseHdc($hdc)
$g.Dispose()
if (-not $ok) { "PrintWindow failed for pid $procId"; exit 1 }
$bmp.Save("$WorkDir\advanced-top.png", [System.Drawing.Imaging.ImageFormat]::Png)
"captured client ${cw}x${ch}"

# 2. crop 1280x876 from client (10,9) - see header for the chosen hero rect
$crop = New-Object System.Drawing.Bitmap 1280, 876, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
$g = [System.Drawing.Graphics]::FromImage($crop)
$g.DrawImage($bmp, (New-Object System.Drawing.Rectangle(0, 0, 1280, 876)), (New-Object System.Drawing.Rectangle(10, 9, 1280, 876)), [System.Drawing.GraphicsUnit]::Pixel)
$g.Dispose()
$crop.Save("$WorkDir\crop.png", [System.Drawing.Imaging.ImageFormat]::Png)
$crop.Dispose()
$bmp.Dispose()

# 3. overlay screenshot -> social-preview.png
Copy-Item "$PSScriptRoot\overlay.html" "$WorkDir\overlay.html" -Force
$edge = @("${env:ProgramFiles(x86)}\Microsoft\Edge\Application\msedge.exe", "$env:ProgramFiles\Microsoft\Edge\Application\msedge.exe") |
  Where-Object { Test-Path $_ } | Select-Object -First 1
$p = Start-Process $edge -ArgumentList @(
  '--headless=new', '--disable-gpu', '--hide-scrollbars',
  "--user-data-dir=$WorkDir\edge-profile", '--virtual-time-budget=3000',
  "--screenshot=$WorkDir\preview.png", '--window-size=1280,876',
  "file:///$($WorkDir -replace '\\', '/')/overlay.html"
) -Wait -PassThru

# 4. fictional-data guard: the WRITING NOW strip auto-sizes to the live writer
# list, so a longer list than at overlay-tuning time pushes real process names
# past the patch's right edge. Refuse to ship a leaking preview - re-measure
# the strip patch in overlay.html (patch right edge crop x 868 = strip card
# right border minus 2, as measured at shoot time) and re-run.
$prev = New-Object System.Drawing.Bitmap "$WorkDir\preview.png"
$pgc = $prev.GetPixel(5, 500)
$leak = 0
for ($y = 76; $y -lt 106; $y++) {
  for ($x = 871; $x -lt 900; $x++) {
    $c = $prev.GetPixel($x, $y)
    $isPage = ([Math]::Abs($c.R - $pgc.R) -le 6 -and [Math]::Abs($c.G - $pgc.G) -le 6 -and [Math]::Abs($c.B - $pgc.B) -le 6)
    $isTint = ([Math]::Abs($c.R - 18) -le 8 -and [Math]::Abs($c.G - 34) -le 10 -and [Math]::Abs($c.B - 29) -le 8)
    if (-not $isPage -and -not $isTint) { $leak++ }
  }
}
$prev.Dispose()
if ($leak -gt 0) {
  "Fictional-data guard: $leak live strip pixels legible right of the WRITING NOW patch."
  "The strip card auto-sizes to the live writer list; re-measure the patch in overlay.html and re-run."
  exit 1
}
Copy-Item "$WorkDir\preview.png" "$OutDir\social-preview.png" -Force
"regenerated: $OutDir\social-preview.png (exit $($p.ExitCode))"