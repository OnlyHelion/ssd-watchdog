using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Hardcodet.Wpf.TaskbarNotification;

namespace SsdWatchdog;

/// <summary>
/// Application shell: owns the tray icon and the main window.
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

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _mainWindow = new MainWindow();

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
        _trayIcon?.Dispose();
        _trayIcon = null;
        base.OnExit(e);
    }
}