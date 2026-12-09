using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using SsdWatchdog.Updates;

namespace SsdWatchdog;

/// <summary>
/// The main window: Simple view shell with an Advanced toggle.
///
/// Closing the window hides it - the watchdog lives in the tray and keeps
/// watching. Only <see cref="RequestExit"/> (wired to the tray menu's Exit)
/// really closes the app.
/// </summary>
public partial class MainWindow : Window
{
    private bool _allowClose;
    private string? _updateReleaseUrl;

    public MainWindow()
    {
        InitializeComponent();
        Closing += OnClosing;
    }

    /// <summary>Really close the app (tray menu Exit).</summary>
    public void RequestExit()
    {
        _allowClose = true;
        Close();
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (!_allowClose)
        {
            // Tray app: hide instead of quit, so watching continues.
            e.Cancel = true;
            Hide();
        }
    }

    private void AdvancedToggleButton_Click(object sender, RoutedEventArgs e)
    {
        bool showAdvanced = SimplePanel.Visibility == Visibility.Visible;
        SimplePanel.Visibility = showAdvanced ? Visibility.Collapsed : Visibility.Visible;
        AdvancedPanel.Visibility = showAdvanced ? Visibility.Visible : Visibility.Collapsed;
        AdvancedToggleButton.Content = showAdvanced ? "Simple" : "Advanced";
    }

    /// <summary>
    /// Show the "new version available" notice (ticket 9). The spec allows a
    /// notice only - never an update action - so the button opens the release
    /// page in the browser and nothing else happens.
    /// </summary>
    public void ShowUpdateNotice(string? version, string? releaseUrl)
    {
        _updateReleaseUrl = releaseUrl;
        UpdateNoticeText.Text = string.Format(UpdateCopy.AvailableFormat, version);
        UpdateNoticeButton.Visibility = string.IsNullOrEmpty(releaseUrl)
            ? Visibility.Collapsed
            : Visibility.Visible;
        UpdateNoticePanel.Visibility = Visibility.Visible;
    }

    /// <summary>Result of an explicit "Check for updates": already the latest.</summary>
    public void ShowUpToDateNotice()
    {
        _updateReleaseUrl = null;
        UpdateNoticeText.Text = UpdateCopy.UpToDate;
        UpdateNoticeButton.Visibility = Visibility.Collapsed;
        UpdateNoticePanel.Visibility = Visibility.Visible;
    }

    private void UpdateNoticeButton_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrEmpty(_updateReleaseUrl))
        {
            Process.Start(new ProcessStartInfo(_updateReleaseUrl) { UseShellExecute = true });
        }
    }
}