# Implement in C#/.NET 10 (self-contained), not Rust or Electron

SSD Watchdog is an always-on Windows tray app needing PDH counter sampling, a future ETW deep scan, bundled smartctl, and SQLite rollups, while keeping its own drive footprint negligible. We chose C#/.NET 10 LTS with self-contained single-file publish: first-class APIs for every piece (PerformanceCounter, TraceEvent, tray/toasts, SQLite), the largest Windows contributor pool, and no runtime dependency on user machines.

## Considered Options

- **Rust, native tray**: 5-10x lighter install (~3-8 MB) and RAM (~10-30 MB); rejected because PDH/ETW glue is hand-rolled (no TraceEvent equivalent), slowing the v2 deep scan and solo development. Drive-wear and CPU parity make the weight difference cosmetic.
- **Rust + Tauri**: light tray-only footprint, but WebView2 RAM when windows are open, the same ETW weakness, and a second UI skill domain.
- **Electron**: rejected - heavy always-on collector, ETW effectively unreachable.
- **PowerShell**: prototyping only; it proved the detection approach in research but is not a product shape.

## Consequences

~50-90 MB install and ~60-100 MB resident RAM are accepted costs (to be measured in the first tracer-bullet ticket). Dev machines need the .NET SDK 10 (one winget command). The app's self-footprint is governed by the rollup design, not the language choice.

Measured in v1 (2026-12, six drives attached): the self-contained single-file exe installs at ~73 MB plus the ~1.4 MB smartmontools bundle - inside the 50-90 MB band. Resident RAM measured ~230 MB private (~366-374 MB working set) for the tray shell - well above the 60-100 MB estimate (the early tracer-bullet shell measured ~141 MB private). Accepted for v1: the estimate predated the full WPF shell and the self-contained runtime; revisit by trimming the WPF surface if the footprint ever becomes a concern.
