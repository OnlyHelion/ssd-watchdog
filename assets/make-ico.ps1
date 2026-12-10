# make-ico.ps1 - rebuilds assets/ssd-watchdog.ico from assets/ssd-watchdog.svg.
#
# Renders the SVG at every Windows icon size with headless Edge (transparent
# background via --default-background-color=00000000), then assembles the ICO
# container: ICONDIR + one ICONDIRENTRY per size + PNG blobs. PNG-compressed
# entries are valid ICO for Vista+; the 256px entry stores width/height as 0.
#
# The SVG is the single source of truth - it mirrors the AppIconImage
# DrawingImage in src/SsdWatchdog/App.xaml (window titlebar icon). Change one,
# change both, rerun this script.
param(
  [string]$Svg = "$PSScriptRoot\ssd-watchdog.svg",
  [string]$Out = "$PSScriptRoot\ssd-watchdog.ico",
  [string]$WorkDir = "$env:TEMP\opencode\ssd-watchdog-notes\ico",
  [int[]]$Sizes = @(16, 24, 32, 48, 64, 128, 256)
)
$ErrorActionPreference = "Stop"
New-Item -ItemType Directory -Force $WorkDir | Out-Null
$svg = Get-Content $Svg -Raw
$edge = @("${env:ProgramFiles(x86)}\Microsoft\Edge\Application\msedge.exe",
          "$env:ProgramFiles\Microsoft\Edge\Application\msedge.exe") |
  Where-Object { Test-Path $_ } | Select-Object -First 1

$pngs = @{}   # plain hashtable: int keys are keys here, unlike OrderedDictionary
foreach ($s in $Sizes) {
  $html = $svg -replace '<svg ', "<svg width=`"$s`" height=`"$s`" "
  Set-Content "$WorkDir\icon-$s.html" $html -Encoding utf8
  $p = Start-Process $edge -ArgumentList @(
    '--headless=new', '--disable-gpu', '--hide-scrollbars',
    '--default-background-color=00000000',
    "--user-data-dir=$WorkDir\edge", '--virtual-time-budget=2000',
    "--screenshot=$WorkDir\icon-$s.png", "--window-size=$s,$s",
    "file:///$($WorkDir -replace '\\', '/')/icon-$s.html"
  ) -Wait -PassThru
  if ($p.ExitCode -ne 0 -or !(Test-Path "$WorkDir\icon-$s.png")) {
    throw "render failed at ${s}px (exit $($p.ExitCode))"
  }
  $pngs[$s] = [System.IO.File]::ReadAllBytes("$WorkDir\icon-$s.png")
}

# Assemble the ICO container.
$fs = [System.IO.File]::Open($Out, [System.IO.FileMode]::Create)
$bw = New-Object System.IO.BinaryWriter($fs)
$bw.Write([UInt16]0)          # reserved
$bw.Write([UInt16]1)          # type: icon
$bw.Write([UInt16]$Sizes.Count)
$offset = 6 + 16 * $Sizes.Count
foreach ($s in $Sizes) {
  $dim = if ($s -ge 256) { 0 } else { $s }   # 256 is stored as 0 per spec
  $bw.Write([Byte]$dim)      # width
  $bw.Write([Byte]$dim)      # height
  $bw.Write([Byte]0)         # colour count
  $bw.Write([Byte]0)         # reserved
  $bw.Write([UInt16]1)       # colour planes
  $bw.Write([UInt16]32)      # bits per pixel
  $bw.Write([UInt32]$pngs[$s].Length)
  $bw.Write([UInt32]$offset)
  $offset += $pngs[$s].Length
}
foreach ($s in $Sizes) { $bw.Write($pngs[$s]) }
$bw.Dispose()
"ico written: $Out ($([math]::Round((Get-Item $Out).Length / 1KB, 1)) KB, sizes: $($Sizes -join ', '))"
