# Session ledger - implement spec #1 (SSD Watchdog v1) (2026-12-09)

> Main-run entries (setup, tickets #2-#10, code-review fix round, run wrap-up) archived unchanged in `docs/ledgers/archive/2026-12-09-implement-spec-main-run.md`. Active file keeps the hand-check rounds.

## Hand-check round 1 - ticket #3 idle noise (handcheck/r1-3, db62021, merged e434f29)
- User hand-check: amber "writing while idle" chip on every writer (0.0/0.1-0.3 MB/s rows). Root cause: views derived it from "any write during idle" (AdvancedViewData IsIdle && rate>0), not engine truth.
- Fix: engine publishes DetectionResult.IdleWritersNow (at/above idle-rate threshold while idle, allowlist-excluded, union top writers of open idle-write episodes; raw instance names); AdvancedViewData chip/bar/live-strip consume the set only.
- Seam locks: sub-threshold + bursty streams raise no drive/process episodes; episode naming persists until dismissed; budget episodes excluded; signature-swap keeps naming. 333 tests green; publish + launch sanity OK.
- Spec-inherent, not weakened: input-idle 5-min default makes composite idle frequent; a true >=1 MB/s writer during true idle is a flag target per spec. Levers: detection.idleRateMBPerSecond/idleDurationMinutes, monitoring.inputIdleMinutes/lull*, allowlist.
- #8 contract: amber idle presentation = membership in Result.IdleWritersNow by raw name; never from LiveWritesSnapshot.IsIdle or rate>0.

## Hand-check r1 #2 - Simple view shell (fixer, handcheck/r1-2 @ 2b57841, merged c7f8ace)
- Simple column (verdict, notice, rows, footer) scrolls as one ScrollViewer under the pinned header; Advanced toggle restyled to the prototype S2 ghost (.sm-btn.ghost: radius 8, #444C56 outline, muted text, blue hover tint) shared with the update-notice/first-run buttons; drive letters accent blue.
- UIA: last drive row (M:) outside the 780x540 viewport before scroll, inside after SetScrollPercent(100); toggle round trip + view-mode persistence across 3 restarts; scroll position preserved across the round trip.
- Checks: build 0/0; tests 333/333 post-merge; single-exe publish 76.9 MB; launch + UIA green pre/post merge; config restored byte-exact; path-scoped kills only.
- Notes: this UIA client reads ScrollPattern/RangeValue property values empty against WPF (method calls + rects are the evidence); Simple rows carry no kind chip (data owned by #3/#8); Advanced view untouched - #8's slice follows.