# Session ledger - implement spec #1 (SSD Watchdog v1) (2026-12-09)

> Finished entries archived unchanged: `archive/2026-12-09-implement-spec-main-run.md` (main run: setup, tickets #2-#10, code-review fix round, wrap-up) and `archive/2026-12-10-handcheck-rounds.md` (hand-check rounds 1-5b, SMART robustness #11/#12 + Enable/spinner rounds, Self-footprint dedupe).

## Current state (2026-12-10)
- Hand-check PASSED (user: "looks good"); #1-#12 all closed with resolution comments. Integration branch `spec/ssd-watchdog-v1` is the deliverable; `main` stays docs-only until the user's publish go.
- Publishing ON HOLD: merge to main + push, tag v0.1.0 + GitHub Release, winget submission - all await the user's explicit approval.
- Machine state: E: (/dev/sdb) left SMART-disabled at user request for live notice/spinner testing; re-enable with elevated `smartctl -s on /dev/sdb -d ata` or the app's Enable button.
- Optional follow-ups unchanged: dependency-review required check (repo settings), installer AUMID stamp, ADR-0001 RAM estimate note.

## Hand-check follow-up - #2 header unify + "Simple view" button (fixer, handcheck/header-unify2 @ df80c0f, merged b417a3e)
- Both headers show the SAME tagline ("keeps an eye on what writes to your drives", single XAML binding); the Advanced "HISTORY & WEAR - <ts>" line is gone (HistoryWearSubLabel deleted from the copy seam - zero refs). Advanced's right button reads "Simple view" (Content + UIA Name equal the visible label; HelpText stays the way-back description). RefreshHeaderSubLine + per-view sub-line machinery removed.
- 458/458 tests; UIA + PrintWindow green in both views + round trip + restart persistence; config byte-exact.

## Publish v0.1.0 (2026-12-10, user go after hand-check pass)
- main fast-forwarded to cb7b468 (spec/ssd-watchdog-v1 contained all of main; 0c05580 docs baseline was an ancestor) and pushed; tag v0.1.0 pushed; Release workflow green: tests, publish, portable zip, Inno installer, SHA256SUMS; GitHub Release v0.1.0 live (not draft) with 4 assets.
- CodeQL was failing on every run (docs baseline bug): init got build-mode 'auto', invalid for the CLI (none/autobuild/manual). Fixed to 'none' (C# is source-based). Winget submission remains a separate later step per user.
- First content row now starts on the SAME line in both views: the shell header's 16 px bottom margin is the ONE top gap; the dashboard content grid's top margin is gone (0,20,0,22 -> 0,0,0,22, bottom rhythm kept); comments in both XAML files name the shared rule.
- Pre-fix delta +20 px (Simple verdict-card top 111 vs Advanced WRITING NOW strip top 131, window-local pixel scan; the strip Border has no UIA peer, pixels primary); post-fix delta 0 in both views + round trip + restart. 458/458 tests; UIA + PrintWindow green; dashboard OverlayScrollViewer scroll green via UIA ScrollPattern. Config byte-exact.