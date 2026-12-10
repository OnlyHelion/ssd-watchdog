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

## Hand-check round 1 - ticket #8 Advanced view (handcheck/r1-8, e44c060; merged 87ea204)
- User hand-check: Writing-now strip bled into the title/HISTORY & WEAR line; stray two-point sparkline fragment on history-less drives; full-width bar on a 0.0 GB/day row; truncated model names unreadable; 3 cards per row at default size.
- Fix: header restacked (strip below title, never overlaps); sparkline requires two complete days else an honest pending note; bars scale to a documented maximum (top writer, 1 GB/day floor) with a scale note; new MarqueeText rolls truncated names (30 px/s clock-phase, hover pause) with the interface tag locked at the edge and the full name in UIA; Advanced default 1300x780 = 4 cards per row on 1080p-class, work-area clamp kept.
- Idle contract unchanged: amber presentation consumes DetectionResult.IdleWritersNow (raw names) only. 345 tests green (12 new); publish + UIA verified (no header collision default/narrow, 4 cards/row, marquee + locked chip, round trip); PrintWindow capture in the r1-8 work log.
- Coordinator: hand-check r1 fixes all merged (#2 c7f8ace, #3 e434f29, #8 87ea204); local app state reset before round-2 test; tickets #2/#3/#8 stay open until the user's round-2 results pass.

## Hand-check r2 #2 - unified header + right-edge spacing (fixer, handcheck/r2-2 @ fd6bb56, merged ac76cae)
- Unified pinned header in BOTH views (Simple anatomy reference): brand + subtitle left, ONE ghost button right, label/UIA name/HelpText view-dependent (Simple: Advanced view; Advanced: Back to simple view); Advanced subtitle carries "HISTORY & WEAR - <generated>"; shell no longer wires Dashboard.BackRequested (single back control; #8 removes its backbar). AdvancedDashboard.xaml untouched.
- Right edge: SimpleContent 12 px right inset (card->scrollbar thumb gap ~7 -> ~19 px); scrollbar edge gap 36 = left pad 36; shell margins stay symmetric.
- UIA: simple advancedButtons=1/backButtons=0; advanced back button on simple's toggle row + HISTORY & WEAR sub on simple's sub row; backButtons=2 mid-flight (old dashboard bar) -> 1 after #8 merge; round trip + restart persistence green. Captures hc2r2-fix-{simple,advanced,relaunch}.png.
- Checks: build 0/0; tests 345/345; publish single exe 73.4 MB; config restored byte-exact; no strays.
- Notes: mid-flight double back control until #8 lands (expected); if hand-check still tight, knobs are SimpleContent right margin / shell right grid margin.

## Hand-check round 2 - ticket #8 Advanced view (handcheck/r2-8, fbb597d, merged 5b299e7)
- User hand-check: name marquee rolls continuously and freezes mid-name; the card row stops short of the bottom panel's right edge; the dashboard carries its own back bar + duplicate title; the scrollbar hugs the window edge.
- Fix: MarqueeText rolls ONLY on card hover and ONLY when the name overflows (static = ellipsised from the right, never mid-roll at rest; one 30 px/s pass clamped at the end; 0.25s ease-out return on leave; chip locked, full name in UIA); new AutoFitGridPanel (CSS auto-fit equal-width columns) stretches the row to the panels' width - right edges inline (delta=0, 4x282px at default); back bar + title row removed (shell's unified header owns them; live strip kept as content); ScrollViewer 12px off the edge (same inset as the Simple side).
- Container stability: persistent ObservableCollections + INPC VMs + in-place reconcile seams (RefreshDriveCards/RefreshNamedDeviceCards) so the ~10s tick never rebuilds a hovered card; vestigial BackRequested event removed once #2's header took the way back.
- Checks: build 0/0; tests 369/369 (24 new: marquee math 8, grid 11, reconcile/INPC 5); publish + UIA/PrintWindow (chrome header-only per anatomy probe, 4 cards/row, alignment delta=0, spacing 48/58, static marquee stable, chips locked, narrow wrap); hover roll pixel-verified (1330/5742 px shift; ENTER/BEGIN/TICK/LEAVE log at 30 px/s); shell round-trip back/forward PASS; Simple-side launch sanity; config restored byte-exact.
- Notes: shared-desktop hover testing needed a fake-ALT+TOPMOST shuffle (maximized Edge above the app; PrintWindow evidence z-order-blind). HistoryWearSubLabel stays in the copy seam - #2's header sub-line names it.
- Coordinator: hand-check r2 fixes all merged (#2 ac76cae, #8 5b299e7); integration tip 5b299e7; rebuild + relaunch for round-3 test next. Tickets #2/#3/#8 stay open until the user's round-3 results pass.

## Hand-check r3 #2 - shared view height (fixer, handcheck/r3-2 @ 3c7831e)
- User hand-check (capture ~780x980): Simple must show all six rows + the allowlisted footer at once; Advanced must match that height vertically; widths unchanged (780/1300, 4 cards per row).
- Fix (shell-only): new SharedViewHeight const 1000 feeds both SimpleViewSize (780x1000) and AdvancedViewSize (1300x1000); XAML initial Height 540->1000; ResizeForView work-area clamp untouched. 980 (the user's floor) measured to overflow the Simple viewport by ~3 px (scrollbar appeared), so 1000 carries ~17 px headroom; on a 1080p work area (1032-40=992) the clamp still yields a viewport that fits the content.
- UIA/capture (this machine 2560x1440 @100%, work area 2560x1392 - not 1080p; clamp never engaged, effective height 1000 both views): Simple 780x1000 with six rows + allowlisted line + warnings + privacy line inside the scroll viewport (bottom 1151 vs 1168) and zero ScrollBar nodes; Advanced 1300x1000 with 4 cards/row; round trip 1000 both ways; restart reopens Simple 780x1000. hc3-{advanced,simple,relaunch}.png.
- Checks: build 0/0; tests 369/369; publish single exe 73.4 MB; config restored byte-exact; path-scoped kills only, user PID 41744 untouched; merge of spec/ssd-watchdog-v1 already up to date (tip 209c133).