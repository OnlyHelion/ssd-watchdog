# Session ledger - implement spec #1 (SSD Watchdog v1) (2026-12-09)

> Finished entries archived unchanged: `archive/2026-12-09-implement-spec-main-run.md` (main run: setup, tickets #2-#10, code-review fix round, wrap-up) and `archive/2026-12-10-handcheck-rounds.md` (hand-check rounds 1-5b, SMART robustness #11/#12 + Enable/spinner rounds, Self-footprint dedupe).

## Current state (2026-12-10)
- v0.1.0 PUBLISHED and live: main (cb7b468 + CI fix 87bf2aa), tag v0.1.0, GitHub Release with 4 assets. Issues #1-#12 all closed; spec branch fully merged.
- Post-publish follow-ups DONE (user go "all three", section below): installer AUMID stamp (+ setup.exe asset replaced, sums regenerated), dependency-review required check on main, ADR-0001 measured-RAM note, E: SMART confirmed enabled, winget PR microsoft/winget-pkgs#502675 open.
- Winget PR: CLA signed, all 10 validation stages passed, MERGEABLE - awaiting moderator approval + maintainer review. Watcher automation aut_260dabbf8001OH5B7U4BDtE7tr checks every 6h; pings on merge (then: README winget badge, delete the watcher), close, or new human comments.
- User switched to the installed v0.1.0 release: dev instance stopped; installed app running from {autopf} (%LOCALAPPDATA%\Programs\SSD Watchdog); Start-menu shortcut present (AUMID-stamped). v2 (ETW deep scan, budget-incident attribution) PARKED per user.
- Repo hygiene: 26 merged branches deleted (spec/handcheck/ticket/fix); prototype/ui-variations kept (unmerged design artifact). K:\wt worktree leftovers removed.

## Hand-check follow-up - #2 header unify + "Simple view" button (fixer, handcheck/header-unify2 @ df80c0f, merged b417a3e)
- Both headers show the SAME tagline ("keeps an eye on what writes to your drives", single XAML binding); the Advanced "HISTORY & WEAR - <ts>" line is gone (HistoryWearSubLabel deleted from the copy seam - zero refs). Advanced's right button reads "Simple view" (Content + UIA Name equal the visible label; HelpText stays the way-back description). RefreshHeaderSubLine + per-view sub-line machinery removed.
- 458/458 tests; UIA + PrintWindow green in both views + round trip + restart persistence; config byte-exact.

## Publish v0.1.0 (2026-12-10, user go after hand-check pass)
- main fast-forwarded to cb7b468 (spec/ssd-watchdog-v1 contained all of main; 0c05580 docs baseline was an ancestor) and pushed; tag v0.1.0 pushed; Release workflow green: tests, publish, portable zip, Inno installer, SHA256SUMS; GitHub Release v0.1.0 live (not draft) with 4 assets.
- CodeQL was failing on every run (docs baseline bug): init got build-mode 'auto', invalid for the CLI (none/autobuild/manual). Fixed to 'none' (C# is source-based). Winget submission remained a separate later step per user until the go below.

## Hand-check follow-up - #2 first-row alignment (fixer, handcheck/first-row-align @ 48f5ffb, merged 0bf3027)
- First content row now starts on the SAME line in both views: the shell header's 16 px bottom margin is the ONE top gap; the dashboard content grid's top margin is gone (0,20,0,22 -> 0,0,0,22, bottom rhythm kept); comments in both XAML files name the shared rule.
- Pre-fix delta +20 px (Simple verdict-card top 111 vs Advanced WRITING NOW strip top 131, window-local pixel scan; the strip Border has no UIA peer, pixels primary); post-fix delta 0 in both views + round trip + restart. 458/458 tests; UIA + PrintWindow green; dashboard OverlayScrollViewer scroll green via UIA ScrollPattern. Config byte-exact.

## Post-publish follow-ups (2026-12-10, user go "all three")
- AUMID stamp: installer/ssd-watchdog.iss now sets AppUserModelID "OnlyHelion.SsdWatchdog" (= AnomalyToastSink constant) on the Start-menu + desktop app shortcuts; rebuilt with Inno Setup 7. Pre-checked on this machine: silent install (the manifest's winget switches) + the Start-menu .lnk property store carries the AUMID (UTF-16 byte probe) + silent uninstall clean. v0.1.0 release assets replaced (--clobber): new setup.exe hash dbe621bc6fdb084af6dbc6f7aeec696495e828551f501095d7d84fd25ba71455; SHA256SUMS.txt regenerated (exe/zip hashes unchanged).
- Branch protection: "Dependency review / Review dependency changes" is now a required status check on main (strict=false, enforce_admins=false). NOTE: the sub-resource PUT 404s; the full PUT /branches/main/protection works but requires required_pull_request_reviews + restrictions keys (null).
- ADR-0001: added the v1 measured note (install ~73 MB exe + 1.4 MB smartmontools; RAM ~230 MB private / ~366-374 MB WS vs the 60-100 MB estimate).
- E: SMART: already Enabled when checked; elevated `-s on` re-asserted (exit 0); smartctl -i confirms Enabled.
- Winget: manifests migrated 1.12.0 -> 1.28.0 (PR template requires 1.28; diff purely additive), InstallerSha256 filled with the new setup hash, `winget validate` green (winget 1.30.320). Fork + one commit bdc52ef on branch OnlyHelion-SSDWatchdog-0.1.0 via the git data API; PR https://github.com/microsoft/winget-pkgs/pull/502675. CLA completion is the user's step. MinimumOSVersion stays 19045 as prepared (app TFM floor 17763; conservative).
- Hazard logged: `gh repo fork microsoft/winget-pkgs --clone false` clones into a directory named "false" (824k files) - removed afterwards; use `--clone=false` or omit --clone.
- Social preview: real Advanced-view capture (UIA scroll-to-top + PrintWindow, cropped 1280x640) with fictional drive models + writer names overlaid on flat patches; overlay.html + regenerate.ps1 in docs/social-preview/. The invented HTML mockup (advanced-view-mockup.*) was removed after user pushback - the preview shows real UI pixels now. E: is SMART-disabled again on the machine (live smartctl says Disabled; the earlier -s on did not stick), so the E: card's switched-off notice is truthful at capture time.
