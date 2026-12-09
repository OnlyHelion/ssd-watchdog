using System.Windows;
using SsdWatchdog.Startup;

namespace SsdWatchdog;

/// <summary>
/// The first-run "start with Windows" dialog (ticket 9).
///
/// The toggle applies the moment it changes (so closing the dialog without
/// pressing Done still keeps the choice), and closing the dialog - by Done or
/// by X - marks the first run complete so the offer is never repeated.
/// </summary>
public partial class FirstRunDialog : Window
{
    private readonly FirstRunStartupOffer _offer;
    private bool _initialising = true;

    public FirstRunDialog(FirstRunStartupOffer offer)
    {
        InitializeComponent();
        _offer = offer;

        // Reflect the current state without re-applying it.
        StartWithWindowsCheckBox.IsChecked = offer.IsStartWithWindowsEnabled;
        _initialising = false;

        Closed += (_, _) => _offer.MarkOffered();
    }

    private void StartWithWindowsCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (_initialising)
        {
            return;
        }

        _offer.ApplyStartWithWindows(StartWithWindowsCheckBox.IsChecked == true);
    }

    private void DoneButton_Click(object sender, RoutedEventArgs e) => Close();
}