using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Hardcodet.Wpf.TaskbarNotification;
using SsdWatchdog.Detection;
using SsdWatchdog.Monitoring;

namespace SsdWatchdog;

/// <summary>
/// Application shell: owns the tray icon, the main window, and the monitoring
/// loop (sampler + idle detector + Detection Engine + toast sink).
///
/// Documented tray behaviour (also in README.md):
///   - left-click on the tray icon opens the main window;
///   - right-click opens the tray menu with "Open SSD Watchdog" and "Exit";
///   - closing the main window hides it (the watchdog keeps watching);
///   - "Exit" from the tray menu is the only way to quit.
/// </summary>
public partial class App : Application
{
    private TaskbarIcon? _trayIcon;
    private MainWindow? _mainWindow;
    private WriteRateSampler? _sampler;
    private IdleSignalDetector? _idleDetector;
    private MonitorLoop? _monitorLoop;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Desktop toasts from an unpackaged app require an explicit
        // AppUserModelID on the process, set before any notification exists.
        // (Non-fatal if it fails: detection and the Simple view keep working.)
        int aumidResult = NativeMethods.SetCurrentProcessExplicitAppUserModelId(AnomalyToastSink.AppUserModelId);
        if (aumidResult != 0)
        {
            Debug.WriteLine($"[ssd-watchdog] SetCurrentProcessExplicitAppUserModelId failed: 0x{aumidResult:X8}");
        }

        _mainWindow = new MainWindow();

        _trayIcon = new TaskbarIcon
        {
            IconSource = (DrawingImage)FindResource("TrayIconImage"),
            ToolTipText = SimpleViewPlaceholder.BrandName + " - " + SimpleViewCopy.AllClearVerdict,
            ContextMenu = BuildTrayMenu(),
        };

        // Documented click action: left-clicking the tray icon opens the main window.
        _trayIcon.TrayLeftMouseUp += (_, _) => ShowMainWindow();

        StartMonitoring();

        // First run shows the window so the user sees the state straight away.
        ShowMainWindow();
    }

    private void StartMonitoring()
    {
        var monitoringConfig = MonitoringConfig.Defaults;
        var detectionConfig = DetectionConfig.Defaults;

        _sampler = new WriteRateSampler();
        _idleDetector = new IdleSignalDetector(monitoringConfig);

        var engine = new DetectionEngine(detectionConfig, SystemClock.Instance);
        var toastSink = new AnomalyToastSink(detectionConfig);

        _monitorLoop = new MonitorLoop(
            _sampler,
            _idleDetector,
            engine,
            monitoringConfig,
            toastSink,
            PublishResult);
        _monitorLoop.Start();
    }

    /// <summary>
    /// Detection results arrive on the monitor loop's background thread; the
    /// Simple view updates on the UI thread.
    /// </summary>
    private void PublishResult(DetectionResult result)
    {
        var window = _mainWindow;
        var sampler = _sampler;
        if (window is null || sampler is null)
        {
            return;
        }

        bool driveSignalHealthy = sampler.DriveSignalHealthy;
        window.Dispatcher.BeginInvoke(() => window.UpdateFromResult(result, driveSignalHealthy));
    }

    private ContextMenu BuildTrayMenu()
    {
        var openItem = new MenuItem { Header = "Open SSD Watchdog" };
        openItem.Click += (_, _) => ShowMainWindow();

        var exitItem = new MenuItem { Header = "Exit" };
        exitItem.Click += (_, _) => ExitApp();

        var menu = new ContextMenu();
        menu.Items.Add(openItem);
        menu.Items.Add(new Separator());
        menu.Items.Add(exitItem);
        return menu;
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

    private void ExitApp()
    {
        DisposeMonitoring();

        if (_mainWindow is not null)
        {
            _mainWindow.RequestExit();
        }

        _trayIcon?.Dispose();
        _trayIcon = null;
        Shutdown();
    }

    private void DisposeMonitoring()
    {
        // Stop sampling before tearing the adapters down.
        _monitorLoop?.Dispose();
        _monitorLoop = null;
        _idleDetector?.Dispose();
        _idleDetector = null;
        _sampler?.Dispose();
        _sampler = null;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        DisposeMonitoring();
        _trayIcon?.Dispose();
        _trayIcon = null;
        base.OnExit(e);
    }
}