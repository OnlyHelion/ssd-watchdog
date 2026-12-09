using System.Net.Http;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Hardcodet.Wpf.TaskbarNotification;
using SsdWatchdog.Startup;
using SsdWatchdog.Updates;

namespace SsdWatchdog;

/// <summary>
/// Application shell: owns the tray icon and the main window.
///
/// Documented tray behaviour (also in README.md):
///   - left-click on the tray icon opens the main window;
///   - right-click opens the tray menu with "Open SSD Watchdog",
///     "Start with Windows" (checkable), "Check for updates" and "Exit";
///   - closing the main window hides it (the watchdog keeps watching);
///   - "Exit" from the tray menu is the only way to quit.
///
/// Distribution duties (ticket 9):
///   - first run offers the "start with Windows" toggle, exactly once;
///   - a lightweight release check (startup, delayed + non-blocking, and on
///     demand from the tray menu) compares the installed version against the
///     GitHub Releases API and shows a notice when a newer version exists.
///     This is the app's only outbound call, by design: no telemetry, no
///     auto-update patching (spec).
/// </summary>
public partial class App : Application
{
    /// <summary>Delay before the startup release check, so it never competes with start-up.</summary>
    private static readonly TimeSpan StartupCheckDelay = TimeSpan.FromSeconds(5);

    private TaskbarIcon? _trayIcon;
    private MainWindow? _mainWindow;
    private MenuItem? _startWithWindowsMenuItem;

    private IStartWithWindowsEntry _startWithWindows = null!;
    private FirstRunStartupOffer _firstRunOffer = null!;
    private GitHubReleasesFeed? _releaseFeed;
    private readonly CancellationTokenSource _shutdownCts = new();
    private bool _updateCheckInFlight;

    /// <summary>The installed version as a plain string, e.g. "0.1.0" (from the assembly version).</summary>
    private static string AppVersion =>
        Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.0.0";

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _mainWindow = new MainWindow();

        // Start-with-Windows state + the one-time first-run offer (ticket 9).
        _startWithWindows = new WindowsStartWithWindowsEntry();
        _firstRunOffer = new FirstRunStartupOffer(new FileFirstRunMarker(), _startWithWindows);

        _trayIcon = new TaskbarIcon
        {
            IconSource = (DrawingImage)FindResource("TrayIconImage"),
            ToolTipText = SimpleViewPlaceholder.BrandName + " - " + SimpleViewPlaceholder.Verdict,
            ContextMenu = BuildTrayMenu(),
        };

        // Documented click action: left-clicking the tray icon opens the main window.
        _trayIcon.TrayLeftMouseUp += (_, _) => ShowMainWindow();

        // First run shows the window so the user sees the state straight away.
        ShowMainWindow();

        // Release check: startup check is delayed and non-blocking (ticket 9).
        _releaseFeed = new GitHubReleasesFeed(
            new HttpClient { Timeout = TimeSpan.FromSeconds(15) },
            AppVersion);
        _ = CheckForUpdatesAsync(manual: false, startupDelay: StartupCheckDelay);

        // First run: offer the start-with-Windows toggle, exactly once.
        if (_firstRunOffer.ShouldOffer)
        {
            var dialog = new FirstRunDialog(_firstRunOffer) { Owner = _mainWindow };
            dialog.ShowDialog();
            SyncStartWithWindowsMenuItem();
        }
    }

    private ContextMenu BuildTrayMenu()
    {
        var openItem = new MenuItem { Header = "Open SSD Watchdog" };
        openItem.Click += (_, _) => ShowMainWindow();

        _startWithWindowsMenuItem = new MenuItem
        {
            Header = "Start with Windows",
            IsCheckable = true,
            IsChecked = _startWithWindows.IsEnabled,
        };
        // Checkable items flip IsChecked before Click fires, so the handler
        // simply persists whatever the item now shows.
        _startWithWindowsMenuItem.Click += (_, _) =>
            _startWithWindows.SetEnabled(_startWithWindowsMenuItem.IsChecked);

        var checkForUpdatesItem = new MenuItem { Header = "Check for updates" };
        checkForUpdatesItem.Click += (_, _) =>
        {
            // Bring the window up so the result of an explicit check is visible.
            ShowMainWindow();
            _ = CheckForUpdatesAsync(manual: true);
        };

        var exitItem = new MenuItem { Header = "Exit" };
        exitItem.Click += (_, _) => ExitApp();

        var menu = new ContextMenu();
        menu.Items.Add(openItem);
        menu.Items.Add(_startWithWindowsMenuItem);
        menu.Items.Add(checkForUpdatesItem);
        menu.Items.Add(new Separator());
        menu.Items.Add(exitItem);
        return menu;
    }

    private void SyncStartWithWindowsMenuItem()
    {
        if (_startWithWindowsMenuItem is not null)
        {
            _startWithWindowsMenuItem.IsChecked = _startWithWindows.IsEnabled;
        }
    }

    private void ShowMainWindow()
    {
        if (_mainWindow is null)
        {
            return;
        }

        _mainWindow.Show();
        _mainWindow.Activate();
    }

    /// <summary>
    /// One release-check cycle: fetch the latest release, compare, and show the
    /// notice only when there is something to say. Everything else - rate
    /// limits, offline, no releases yet, already up to date on a startup check -
    /// stays silent (spec: a notice, never a nag, never an error, never a patch).
    /// </summary>
    private async Task CheckForUpdatesAsync(bool manual, TimeSpan? startupDelay = null)
    {
        if (_updateCheckInFlight || _releaseFeed is null)
        {
            return;
        }

        _updateCheckInFlight = true;
        try
        {
            if (startupDelay is { } delay)
            {
                await Task.Delay(delay, _shutdownCts.Token);
            }

            var check = await ReleaseChecker.CheckAsync(_releaseFeed, AppVersion, _shutdownCts.Token);
            if (_shutdownCts.IsCancellationRequested)
            {
                return;
            }

            var window = _mainWindow;
            if (window is not null && !window.Dispatcher.HasShutdownFinished)
            {
                _ = window.Dispatcher.BeginInvoke(() => ShowUpdateCheckResult(check, manual));
            }
        }
        catch (OperationCanceledException)
        {
            // App shutting down mid-check: silence, like every other non-answer.
        }
        finally
        {
            _updateCheckInFlight = false;
        }
    }

    private void ShowUpdateCheckResult(UpdateCheck check, bool manual)
    {
        switch (check.Outcome)
        {
            case UpdateCheckOutcome.UpdateAvailable:
                _mainWindow?.ShowUpdateNotice(check.LatestVersion, check.ReleaseUrl);
                break;

            case UpdateCheckOutcome.UpToDate when manual:
                _mainWindow?.ShowUpToDateNotice();
                break;

            // UpToDate on a startup check, and every Unavailable: stay silent.
        }
    }

    private void ExitApp()
    {
        if (_mainWindow is not null)
        {
            _mainWindow.RequestExit();
        }

        _trayIcon?.Dispose();
        _trayIcon = null;
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _shutdownCts.Cancel();
        _shutdownCts.Dispose();
        _trayIcon?.Dispose();
        _trayIcon = null;
        base.OnExit(e);
    }
}