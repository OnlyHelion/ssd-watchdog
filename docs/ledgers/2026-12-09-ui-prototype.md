# Session ledger - SSD Watchdog UI prototype + grill wrap-up (2026-12-09)

## Repo state (verified from tool output)
- Repo: `K:\SSD Watchdog`, GitHub `OnlyHelion/ssd-watchdog`, now **PUBLIC** (verified via `gh repo view`: `"visibility": "PUBLIC"`).
- main commits: `2580650` (agent skills), `964ca1c` (research report), `8e7e8a2` (GLOSSARY.md + docs/adr/0001-implement-in-csharp-dotnet.md). Nothing pushed yet.
- Prototype branch `prototype/ui-variations` (checked out), commits verified via `git log --oneline`: `40d749f` (round 1: A/B/C), `3e15127` (round 2: A1/A2/A3), `0a7eac7` (round 3: S1/S2/S3). main untouched.
- Prototype file: `K:\SSD Watchdog\prototype\ui\index.html` (single offline file, variants via `?variant=` + floating bar; bar cycles S1->S2->S3->A1, default S1; prototype-only "Preview: all-clear state" button).
- Prototype verdict file written this session: `K:\SSD Watchdog\prototype\ui\VERDICT.md` (uncommitted at time of ledger write).
- Notes file (subagent): `%TEMP%\opencode\ssd-watchdog-notes\ui-prototype.md`.

## Settled decisions this session (grill complete; user confirmed shared understanding)
- Stack: C#/.NET 10 LTS self-contained single-file (ADR-0001, committed in 8e7e8a2). UI framework: **WPF**. Packaging: single exe + Inno Setup + portable zip via GitHub Releases; release-check notice only, no auto-update MVP; per-user install; first-run start-with-Windows toggle; winget later. Code signing: none (user cannot afford OV/EV); README documents SmartScreen caveat + hashes.
- v1 scope: per-process/per-drive rates, known-artifact watching, SMART wear (bundled smartctl, graceful degradation, core never admin), composite idle detection, signature-first alerting, exposure scan, 4 seeded signatures (NVIDIA 621.14-621.24 nvlog, AMD atieclxx 26.10.x, Razer rzappengine, Adobe Acrobat extension), SQLite rollups (floor-based recording, self-footprint displayed), zero telemetry, MIT, English UI, Windows 10 22H2+/11, x64-only MVP.
- v1 out: companion browser extension, deep scan/ETW (v2 opt-in), auto-update, chat bots, CSV export.

## UI prototype verdict (user, verbatim)
- Iter 1: "I like a, but the design is a bit boring and hard to read even for me." -> structure A settled, skin open.
- Iter 2: "A1 looks better, now the user facing data need to be simplified a bit so a layman can look and understand that something is wrong, with an option for advanced users." -> A1 skin settled; NEW requirement: two-tier info design.
- Iter 3: **"S2 is the one."** -> final verdict: S2 (per-drive traffic-light rows) as the Simple view default on A1's dark skin; Advanced toggle reveals the A1 dashboard. No steals requested.

## Remaining actions
1. DONE: `prototype/ui/VERDICT.md` committed on `prototype/ui-variations` (`196ee7a`). Prototype stays throwaway; never merge to main; rewrite properly in implementation.
2. DONE: `GLOSSARY.md` on main gained "Simple view" and "Advanced view" entries (alphabetical order preserved).
3. NEXT: report verdict capture to user; next step is user-invoked: `/to-spec` -> `/to-tickets` -> `/implement`.
4. Env facts for first ticket: no .NET SDK installed (winget `Microsoft.DotNet.SDK.10` v10.0.405 available); no smartmontools/sqlite3; Node v26.12.1 + Rust present. Repo-protection setup (Dependabot, CodeQL, CI, branch protection, dependency review, templates) lands in first implementation ticket. Nothing pushed to remote yet; repo is PUBLIC.