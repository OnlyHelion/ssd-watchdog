# regenerate.ps1 - rebuilds social-preview.png from the LIVE app.
# Pipeline:
#   1. UIA scroll-to-top + CLIENT-AREA PrintWindow (flag 3 = PW_CLIENTONLY|
#      PW_RENDERFULLCONTENT, sized from GetClientRect) of the running SSD
#      Watchdog window (Advanced view) -> advanced-top.png (~1284x961 client).
#      Client-only keeps the OS title bar OUT of the capture entirely.
#   2. GDI+ crop 1264x932 from client (10,9): header + WRITING NOW strip +
#      both drive-card rows + Top-writers + Incident timeline.
#   3. Headless Edge screenshot of overlay.html (the crop plus flat patches
#      carrying fictional drive models / writer names) at 1264x932.
# Re-tune the patch/new coordinates in overlay.html when the drive layout or
# window metrics change. The fictional names must stay fictional - never bake
# real drive models, serials, or process names into the shipped preview.
param(
  [string]$OutDir = $PSScriptRoot,
  [string]$WorkDir = "$env:TEMP\opencode\ssd-watchdog-notes"
)
$ErrorActionPreference = "Stop"
New-Item -ItemType Directory -Force $WorkDir | Out-Null

# 1. capture (the helper scrolls the dashboard to the top first)
$proc = Get-Process ssd-watchdog -ErrorAction Stop | Select-Object -First 1
& "$WorkDir\advanced-top.ps1" -ProcId $proc.Id | Out-Null

# 2. crop (source is the CLIENT-AREA capture; the helper must use PrintWindow
#    flag 3 + GetClientRect so no OS chrome is present - see capture-client.ps1)
Add-Type -AssemblyName System.Drawing
$bmp = New-Object System.Drawing.Bitmap "$WorkDir\advanced-top.png"
$crop = New-Object System.Drawing.Bitmap 1264, 932, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
$g = [System.Drawing.Graphics]::FromImage($crop)
$g.DrawImage($bmp, (New-Object System.Drawing.Rectangle(0, 0, 1264, 932)), (New-Object System.Drawing.Rectangle(10, 9, 1264, 932)), [System.Drawing.GraphicsUnit]::Pixel)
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
  "--screenshot=$WorkDir\preview.png", '--window-size=1264,932',
  "file:///$($WorkDir -replace '\\', '/')/overlay.html"
) -Wait -PassThru
Copy-Item "$WorkDir\preview.png" "$OutDir\social-preview.png" -Force
"regenerated: $OutDir\social-preview.png (exit $($p.ExitCode))"
