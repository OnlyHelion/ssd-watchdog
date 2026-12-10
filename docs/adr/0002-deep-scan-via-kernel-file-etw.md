# Deep scan attributes via Microsoft-Windows-Kernel-File ETW

The v2 Deep scan must answer "which process wrote how many bytes to which file" - the always-on rate tier is deliberately file-blind and cannot. Feasibility research (docs/research/etw-file-write-attribution.md) identified Microsoft-Windows-Kernel-File ETW as the only viable source, but three red flags gated the feature tickets: unmeasured mmap/lazy-writer attribution, unmeasured event volume, and the tracing library's publish weight. Ticket #22's spike measured all three on real hardware under real desktop load. Verdict: **GO** - the feature tickets proceed.

## Considered Options

- **No-go, return to the user** (the ticket's explicit no-go clause was "catastrophic mmap misses"): not triggered. A controlled 128 MB mmap writer was attributed 100% at flush time under its own PID - zero System-attributed, zero missed within the window. A real browser (Outlook's WebView2) was attributed 322 MB in the same window.
- **Hybrid fallback - attribute only leaderboard writers** (spec Q2's fallback if volume looked bad): not needed. The WRITE+CREATE keyword subset measured 2,626 ev/s average under load with 0% event loss and 0.35% of one core of consumer CPU - far inside ETW's ~100k ev/s ceiling.
- **Non-ETW sources** (USN journal, FileSystemWatcher, 4663 auditing): already rejected by the research (Area 4) - none can answer process-to-file-to-bytes.

## Consequences

The Deep scan inherits ETW's best-effort semantics: attribution is enrichment, never a loss signal; the spec's degraded-attribution copy (Q8) covers the gaps, and System (PID 4) stays an honest writer row. Non-obvious downstream effects, all measured in the spike:

- mmap dirty pages are invisible to Kernel-File until flushed: a writer's bytes surface in bursts at flush time under the writer's PID, so continuous mode shows lumpy waves rather than smooth rates. A writer killed without flushing leaves the late system-flush PID attribution untested (a third elevation prompt was declined for this edge; the in-window result already rules out catastrophic misses).
- FileObject-pointer correlation is approximate. In the measured window 14.5% of write bytes (upper bound ~18% counting suspicious rows) landed on stale or impossible names - 124 MiB attributed to a 190 KB DLL whose LastWriteTime proved it untouched. Mechanism: a freed FileObject pointer reused by a file created before the window, with no Close/Cleanup eviction signal (the FILEIO keyword was excluded; the ticket fixed the keyword subset). Ticket #24 must decide whether FILEIO's eviction events are worth their volume cost, keep the bounded LRU + TTL, and never present rows as exact.
- File names arrive as `\Device\HarddiskVolumeN\...` paths, not drive letters - normalization plus volume-to-drive mapping is required for the per-drive rows (decoding details in the research doc addendum).
- Delivery latency averages ~1-3 s (real-time buffer batching), EventsLost polling feeds the degraded state, and elevation remains required (SeSystemProfilePrivilege) - the elevated-helper posture (SmartEnableLauncher precedent) is unchanged.

Measured in the spike (2026-12-10, Win11 26H2 build 26300, 32 GB, 150 s window under real desktop load plus two controlled 128 MB writers): 393,904 events (2,626 ev/s average; peak second 37,960 writes / 134.4 MB); EventsLost 0; consumer CPU 0.35% of one core; mmap writer 128/128 MB attributed under its own PID at flush (0 System, 0 missed); browser traffic 322 MB attributed; stripped TraceEvent 4.0.2 single-file publish verified - 2.52 MB of unneeded native binaries removed from the publish payload, exe 77.4 MB, smoke test passed. The throwaway tracer and raw artifacts live outside the repo (%TEMP%\opencode\spike-22-tracer\, ephemeral); the durable record is this ADR plus the research doc addendum.
