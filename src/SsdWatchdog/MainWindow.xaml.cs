using System.ComponentModel;
using System.Windows;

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
}