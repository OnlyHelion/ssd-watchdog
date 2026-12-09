# SSD Watchdog

Watches what writes to your SSDs and tells you, in plain language, whether something is wrong. Free, MIT-licensed, open source. Zero telemetry: every byte stays on your machine.

> Status: early development (v1). This ticket wires the core detection loop: live per-drive write-rate sampling, idle-aware anomaly detection, and a plain-language toast when something is writing too much.

## Using the app

- SSD Watchdog lives in the system tray (the notification area, bottom-right).
- **Left-click the tray icon** to open the main window.
- **Right-click the tray icon** for the menu: *Open SSD Watchdog* or *Exit*.
- Closing the main window only hides it - the watchdog keeps watching. Use **Exit** in the tray menu to quit.
- The window opens with the **Simple view**: one calm verdict and one row per drive ("Healthy" / "Writing too much"), updated live. The **Advanced** toggle (top-right) reveals the power-user dashboard in a later update.
- If something writes excessively while your PC is idle - or a single program writes far more than usual in a day - SSD Watchdog tells you here and raises one notification naming the biggest writer.

## Requirements

- Windows 10 version 22H2 or later, or Windows 11 (x64).
- Nothing else - the app is published self-contained; no .NET runtime installation is needed.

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

The published executable is `src/SsdWatchdog/bin/Release/net10.0-windows/win-x64/publish/ssd-watchdog.exe`.

## Privacy

SSD Watchdog has **zero telemetry** by design. The app makes no outbound network calls; everything it measures stays on your PC.

## License

MIT - see [LICENSE](LICENSE).