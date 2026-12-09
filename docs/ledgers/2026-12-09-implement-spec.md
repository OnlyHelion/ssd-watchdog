# Session ledger - implement spec #1 (SSD Watchdog v1) (2026-12-09)

## Setup (coordinator, verified from tool output)
- Spec: GitHub issue #1 `OnlyHelion/ssd-watchdog` "Spec: SSD Watchdog v1 - runaway-writer detection and drive-wear monitoring", label `ready-for-agent`. Local copy: `%TEMP%\opencode\ssd-watchdog-notes\spec-1.md`.
- Tickets: #2..#9, sub-issues of #1, all `ready-for-agent`. Local copies: `ticket-<n>.md` in the same notes dir. Blocking edges (GitHub native, verified via gh `sub_issues`): #2 = frontier (0 open blockers); #3 by #2; #4 by #3; #5 by #3; #6 by #3; #7 by #3,#4; #8 by #3,#4,#5,#6; #9 by #2.
- Integration branch: `spec/ssd-watchdog-v1` (from main `5a37bda`). `main` stays untouched; deliverable is the integration branch.
- Issue tracker closes work by comment + close per ticket (no PR flow), per `docs/agents/issue-tracker.md`.
- Worktrees: `K:\wt\<ticket>` on branch `ticket/<n>`, based on the integration branch.
- Dispatched in parallel (max 2 subagents): implementer for #2 (`K:\wt\2`), explorer for #2 notes (`ticket-2-exploration.md`).
- Env facts: no .NET SDK installed (winget `Microsoft.DotNet.SDK.10`); repo PUBLIC but nothing pushed to remote yet; gh authenticated as OnlyHelion.

## Entries (appended by coordinator per merge; implementer reports carry them as text)

## Ticket #2 - tray app shell (implementer)
- Landed on ticket/2: .NET 10 WPF solution (src/SsdWatchdog -> ssd-watchdog.exe, self-contained single-file win-x64; tests/SsdWatchdog.Tests xunit 7/7), Hardcodet.NotifyIcon.Wpf 2.0.1 tray (left-click opens window; right-click Open/Exit; window close hides), Simple-view placeholder "All clear - watching your drives." echoing prototype S2 on the A1 dark skin; MIT license, README, CI workflow, dependabot config, issue/PR templates, CodeQL workflow.
- Measurements: install = single exe 66.2 MB (ADR 50-90 MB ok); resident RAM ~209 MB WS / ~141 MB private - ABOVE the ADR 60-100 MB estimate; revisit estimate or trim WPF surface in later tickets.
- Repo: main pushed (docs + CodeQL baseline commit 0c05580); branch protection on main (admin bypass; no force-push/delete); Dependabot alerts on; CodeQL via workflow because default-setup API 404s; dependabot.yml/CI/templates deferred to main at the integration merge.
- Checks: build 0 errors, test 7/7, publish + launch + UIA verify OK; process terminated. Zero network APIs in source (no telemetry).
- Next-ticket risks: RAM over ADR estimate; tray click not machine-simulated; CI unexercised until first push/PR on main; Win10 22H2 untested.

## Ticket #9 - distribution + release (implementer)
- Landed on ticket/9 (6e938f9): release check (ReleaseChecker + IReleaseFeed + GitHub adapter: distinct UA, ETag/304 reuse, silent on 403/429/404), first-run "start with Windows" dialog (HKCU Run key, %LOCALAPPDATA% marker, checkable tray toggle), Inno Setup per-user installer script (PrivilegesRequired=lowest, x64compatible), tag-triggered release workflow (installer + portable zip + single exe + SHA256SUMS.txt, tag-vs-csproj version guard, ISCC detect-or-install), winget manifest prepared under manifests/ (schema-validated; NOT submitted), README SmartScreen/Smart App Control caveat + hash verification + privacy wording (release check = only outbound call).
- Version 0.1.0 wired everywhere (csproj, Inno AppVersion, manifest, comparison). Proposed tag: v0.1.0. Publishing hold respected: no tags/releases/winget PRs; tag push + winget submission await user approval.
- Checks: build 0 errors/0 warnings; tests 35/35 (28 new); publish OK (exe 69.4 MB); hand-verified first-run dialog/toggle/Run key/marker via UIA; Inno 7.1.1 silent install+uninstall dry run OK; winget validate exit 0; workflow staging/hashes/notes simulated OK.
- Risks: release workflow unexercised on Actions; update-check E2E only verifiable post-first-release; csproj untouched (no #3 overlap) but App/MainWindow shell files changed - possible conflict if #3 touches them.

## Ticket #3 - core detection loop (implementer)
- Landed on ticket/3 (merged with spec tip incl. ticket #9): DetectionEngine at the confirmed seam (observations + clock -> Incidents/Alerts/DriveStatuses). Rules: per-drive sustained idle write >= 1 MB/s for >= 10 min (incident names top writer process) + per-process rolling-24h budget > 100 GB (strictly-greater, allowlist-skipped). Incidents persist until dismissed; exactly one alert per incident.
- Adapters behind interfaces, faked in engine tests via scripted observations: PDH-family sampler (primed, churn-safe, graceful degradation, drive-letter filter), composite idle (GetLastInputInfo OR CPU+disk lull w/ enter/exit hysteresis), toast sink (process AUMID + toolkit Show + tag dedup). Simple view: live per-drive rows (Healthy / Writing too much, amber = anomaly), verdict card, plain-language copy tested at the copy seam. TFM -> net10.0-windows10.0.17763 (toast toolkit Windows lib); ticket #9 release workflow/installer/README publish paths updated to match.
- Key decisions: decimal SI units; drive-level sustained rule + top-writer naming (spec's per-process phrasing flagged); lull side requires CPU AND disk lull + sustained window; OR composition per spec wording; shell32 AUMID export is capital-ID (EntryPoint fix - lowercase name crashed startup, caught by launch check).
- Checks: build 0 warn/0 err; tests 65/65 (30 new at the seam + copy); publish single exe 75.5 MB; launch + UIA verified (6 live drive rows, pre- and post-merge); toast probe OK (AUMID 0x0, Show OK, history=1; probe code reverted). No admin rights; zero network in ticket #3 code.
- Next-ticket risks: #4 extends ObservationBatch/DetectionResult (designed for it; red reserved for signature-confirmed); budget incidents lack drive attribution (v2 deep scan); installer should stamp AUMID on the Start-menu shortcut (#9 follow-up); Process counters cover all I/O (accepted approximation); System.Drawing.Common 4.7.0 transitive NU1904 suppressed in tests (verified not shipped).

## Coordinator decisions (after #3 merge)
- Rule shape accepted for v1: sustained idle rule is drive-level with top-writer naming (spec's Detection-model sentence is per-process phrasing; ticket acceptance is satisfied). Re-examine at the step-7 Spec review; fix round can add a per-process sustained rule if the reviewer flags it.
- Installer AUMID stamping on the Start-menu shortcut: open follow-up from #3/#9; fold into the code-review fix round unless addressed earlier.