# SSD Watchdog

![SSD Watchdog - the Advanced view watching six drives](docs/social-preview/social-preview.png)

Watches what writes to your SSDs and tells you, in plain language, whether something is wrong. Free, MIT-licensed, open source. Zero telemetry: every byte stays on your machine.

> Status: early development. The core detection loop is wired: live per-drive write-rate sampling, idle-aware anomaly detection, hourly drive-health (wear) readings with graceful degradation, and a plain-language toast when something is writing too much. Known runaway writers are matched against a curated [signature feed](signatures/): named problems with one fix action each, plus an early warning that checks installed versions before any runaway write starts. Two views ship: the plain-language Simple view and a toggleable power-user Advanced dashboard - the latter also carries the optional **Deep scan**, an opt-in file-level attribution tier that pins writes to the exact files and volumes they land on (off until enabled; 14 days of local-only file history). Daily-budget problems name the top drive and top files, and the update notice hands the update over in one click (winget upgrade, or a verified installer download you confirm). Thresholds, the per-process budget, and an allowlist of known-normal writers are plain-JSON configuration, and incidents persist until you dismiss them. The install and update experience is already in place.

## Install

Grab a build from the [Releases page](https://github.com/OnlyHelion/ssd-watchdog/releases). Every release publishes:

- **Installer** - `SSDWatchdog-<version>-setup.exe` (recommended). Per-user install: no admin rights needed.
- **Portable zip** - `SSDWatchdog-<version>-win-x64-portable.zip`. Unzip anywhere and run `ssd-watchdog.exe`.
- **Single exe** - `ssd-watchdog-<version>-win-x64.exe`. The self-contained executable. Drive-health figures need the bundled smartmontools helper (see [Bundled third-party components](#bundled-third-party-components)): the installer and portable zip include it; the single exe alone runs fine but shows no wear figures.
- **Hashes** - `SHA256SUMS.txt`, the SHA-256 hash of every file above (see [Verifying your download](#verifying-your-download)).

On first run the app offers a **"start with Windows"** toggle - once. You can change it any time from the tray menu.

A winget package (`OnlyHelion.SSDWatchdog`) is under review in the Windows Package Manager community repository ([microsoft/winget-pkgs#502675](https://github.com/microsoft/winget-pkgs/pull/502675)); until it merges, use the installer above.

## Using the app

- SSD Watchdog lives in the system tray (the notification area, bottom-right).
- **Left-click the tray icon** to open the main window.
- **Right-click the tray icon** for the menu: *Open SSD Watchdog*, *Start with Windows* (checkable), *Check for updates*, *Exit*.
- Closing the main window only hides it - the watchdog keeps watching. Use **Exit** in the tray menu to quit.
- The window opens with the **Simple view**: one calm verdict and one row per drive ("Healthy" / "Writing too much") plus a plain-language line about how much of the drive's rated write life it has used, updated live. The **Advanced** toggle (top-right) reveals the power-user dashboard: drive wear cards with rings and figures, today's top writers, the incident timeline, the exposure scan, and the app's own footprint. The choice persists across restarts.
- **Deep scan** (optional, off by default) - the Advanced view's opt-in attribution tier. The always-on watching names the process; Deep scan additionally pins every write to the exact file and volume it lands on, so you can click a writer in the leaderboard and see its files and volumes - and daily-budget problems gain the top drive and top files. Enabling is one deliberate click: the Advanced view asks Windows for admin rights once (a single UAC prompt), then adds one visible, removable per-user task - "SSD Watchdog Deep Scan" in Task Scheduler - that resumes Deep scan at sign-in; turn it off any time and the task goes with it. When you quit SSD Watchdog, the Deep scan component exits too - nothing keeps attributing on its own. Decline the prompt and Deep scan simply stays off; regular write watching is unaffected either way. File-level history is kept for 14 days and never leaves your machine (zero telemetry, unchanged); attribution figures are best-effort, and the app says so wherever they show. The Simple view stays jargon-free: budget problems name the top drive in plain language, and when there is no attribution data a one-line hint points at Deep scan in the Advanced view.
- If something writes excessively while your PC is idle - or a single program writes far more than usual in a day - SSD Watchdog tells you here and raises one notification naming the biggest writer.
- If the writer is a **known problem** (a graphics-driver bug, a reported software defect), SSD Watchdog names it and shows the one thing to do about it - and an **early warning** checks your installed drivers and apps against known affected versions, so you hear about it before any excessive writing starts. The list of known problems is community-curated; see [signatures/](signatures/) to propose one.
- **Configuration** - the detection thresholds, the daily per-process budget, and the **allowlist** of known-normal writers live in a plain JSON file: `%LOCALAPPDATA%\SSD Watchdog\config.json`, written with the defaults on first run. Edit it to match your tolerance, or deploy and audit it across machines alongside the [signature feed](signatures/); missing or invalid values fall back to the defaults, so a bad edit never stops the watchdog. Allowlisted writers are treated as known-normal - they never raise alerts or incidents - but the app still shows them writing, so nothing is hidden from you. The list starts with one conservative entry, System (pagefile, hibernation-file and crash-dump writes - the classic idle-PC false positives); add entries for anything else you know is normal. Remember the trade-off: an allowlisted writer never raises alerts, so only list writers you are sure about - a real problem hiding behind an allowlisted name stays invisible to the alerting (its writing still shows). Signatures can be added or fixed locally without a new build: `*.json` files in `%LOCALAPPDATA%\SSD Watchdog\signatures\` override embedded entries by id and add new ones (bad files are skipped, never fatal) - see the [signature feed](signatures/README.md).
- **Check for updates** asks GitHub whether a newer version exists and shows a notice in the window when there is one - with the update one click away: if the app is winget-installed, the notice offers a one-click winget upgrade; otherwise it downloads the new installer, verifies it against the release's published SHA256 sums, and launches it. You still confirm SmartScreen/UAC yourself - the app never patches itself, and if the download cannot be verified the release page opens instead.

## Requirements

- Windows 10 version 22H2 or later, or Windows 11 (x64).
- Nothing else - the app is published self-contained; no .NET runtime installation is needed.

## Unsigned app: SmartScreen and file hashes

SSD Watchdog is free and MIT-licensed, and ships **unsigned** - no paid code signing. What that means in practice:

- **Microsoft Defender SmartScreen** (all supported Windows versions): the first time you run a downloaded file you may see **"Windows protected your PC"** ("Microsoft Defender SmartScreen prevented an unrecognized app from starting..."). Unsigned files start without a reputation, so this is expected. Click **More info**, then **Run anyway**. (Enterprise policies can prevent this entirely.)
- **Windows 11 Smart App Control**: when Smart App Control is *On*, unsigned files without positive reputation are **blocked** - there is no "Run anyway" escape in that mode. If you keep Smart App Control on, either wait for the file to gain reputation or run the portable build from a location your policy allows; turning Smart App Control off (Settings > Privacy & security > Windows Security > App & browser control) is the straightforward workaround for an unsigned app like this.
- **Verify before you run** - see below.

### Verifying your download

Every release publishes `SHA256SUMS.txt` (SHA-256 for each asset). Check a file before running it:

```powershell
Get-FileHash -Algorithm SHA256 .\SSDWatchdog-0.1.0-setup.exe
```

Compare the result with the matching line in `SHA256SUMS.txt` (hex, case-insensitive). If they differ, do not run the file - re-download it.

Optional: files downloaded from the web carry a Mark-of-the-Web tag; right-click > **Properties** > **Unblock** removes the per-file warning for that file.

## Building from source

Dev machine needs the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) (one command):

```powershell
winget install -e --id Microsoft.DotNet.SDK.10
```

Then, from the repo root:

```powershell
dotnet build                      # debug build
dotnet test                       # run the tests
dotnet publish src/SsdWatchdog -c Release   # self-contained single-file publish
```

The published executable is `src/SsdWatchdog/bin/Release/net10.0-windows10.0.17763/win-x64/publish/ssd-watchdog.exe`.

To build the Windows installer you additionally need [Inno Setup](https://jrsoftware.org/inno-setup/downloads) (free):

```powershell
iscc /DMyAppVersion=0.1.0 installer\ssd-watchdog.iss   # -> artifacts\SSDWatchdog-0.1.0-setup.exe
```

Releases are produced by the tag-triggered workflow in [.github/workflows/release.yml](.github/workflows/release.yml): it publishes the single exe, the portable zip, the installer, and the SHA-256 sums, and enforces that the tag version matches the project version.

## Bundled third-party components

The installer and portable zip include **smartmontools 7.5** in a `smartmontools\` subfolder beside the executable (`smartctl-nc.exe` + `drivedb.h`). SSD Watchdog runs it as a separate process - never linked into its own binary - to read drive health once an hour. smartmontools is licensed under the **GNU General Public License, version 2 or later**; the full license text (`LICENSE.txt`) and a pointer to the exact corresponding source (`NOTICE.txt`) ship in that same folder. The standalone single exe does not carry the helper: the app keeps working (all detection features are unaffected), it just shows no drive-health figures.

## Privacy

SSD Watchdog has **zero telemetry** by design: everything it measures stays on your PC, and nothing is collected, profiled, or reported anywhere. That includes Deep scan's file-level history (which files your programs write to): it stays on your PC too - stored locally, kept for 14 days, and never sent anywhere.

Outbound network calls are update-only and minimal: the release check, and - only when you start it - the update handoff's download of the new installer from the project's Releases. The release check runs once at start-up (delayed, non-blocking) and when you choose **Check for updates**; it asks GitHub's public API (`api.github.com`) whether a newer version exists. The request carries no user, device, or usage data - at most the app's own version number. If GitHub is unreachable or rate-limited, the check silently does nothing. And the app never patches itself: an update is only ever something you start from the notice, and even the one-click handoff ends with you approving the installer's SmartScreen/UAC prompts.

## License

MIT - see [LICENSE](LICENSE).