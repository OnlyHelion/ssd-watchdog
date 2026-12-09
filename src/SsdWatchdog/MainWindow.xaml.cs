using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using SsdWatchdog.Detection;
using SsdWatchdog.Updates;

namespace SsdWatchdog;

/// <summary>
/// The main window: Simple view with real per-drive status and an Advanced
/// toggle. <see cref="UpdateFromResult"/> is fed by the monitor loop (via the
/// UI dispatcher) as detection results arrive - the view is a thin, dumb
/// projection of engine output.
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

    /// <summary>
    /// Projects one DetectionResult onto the Simple view: verdict line,
    /// per-drive rows, named problems and early warnings (ticket #4), the
    /// Self-footprint footer (ticket #6), and the honest note while data is
    /// still gathering (or when drive activity cannot be read at all).
    /// </summary>
    /// <param name="selfFootprintTodayBytes">
    /// Bytes this app has written since local midnight; null while the meter
    /// is not measuring (the footer hides itself rather than show a fake zero).
    /// </param>
    public void UpdateFromResult(DetectionResult result, bool driveSignalHealthy, long? selfFootprintTodayBytes = null)
    {
        var affected = result.DriveStatuses
            .Where(s => s.State != DriveState.Healthy)
            .Select(s => s.Drive)
            .ToList();

        // Red when a signature-confirmed problem affects a drive; amber for
        // generic anomalies (ticket #4: red is reserved).
        var hasKnownProblem = result.DriveStatuses.Any(s => s.State == DriveState.KnownProblem);

        VerdictText.Text = affected.Count == 0
            ? SimpleViewCopy.AllClearVerdict
            : SimpleViewCopy.ProblemVerdict(affected);
        VerdictDot.Fill = (Brush)FindResource(affected.Count == 0
            ? "HealthyBrush"
            : hasKnownProblem ? "ProblemBrush" : "AmberBrush");

        DriveList.ItemsSource = result.DriveStatuses
            .OrderBy(s => s.Drive, StringComparer.OrdinalIgnoreCase)
            .Select(s => new DriveRowViewModel
            {
                Drive = s.Drive,
                State = s.State,
                WearSentence = s.Wear is { } wear ? WearCopy.WearSentence(wear) : null,
            })
            .ToList();

        // Named problems (ticket #4): each one a title + its single fix action.
        var namedProblems = result.SignatureMatches
            .Select(m => new NamedProblemRowViewModel
            {
                Title = SimpleViewCopy.NamedProblemTitle(m),
                FixAction = SimpleViewCopy.NamedProblemDetail(m),
            })
            .ToList();
        KnownProblemsList.ItemsSource = namedProblems;
        KnownProblemsPanel.Visibility = namedProblems.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        // Early warnings (ticket #4): installed versions inside affected ranges.
        var exposures = result.Exposures
            .Select(e => new ExposureRowViewModel
            {
                Headline = SimpleViewCopy.ExposureHeadline(e),
                FixAction = e.FixAction,
            })
            .ToList();
        ExposureList.ItemsSource = exposures;
        ExposurePanel.Visibility = exposures.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        // Allowlisted writers (ticket #7): visible without alarm - a calm
        // muted line when a known-normal writer is writing.
        int allowlistedCount = result.AllowlistedWritersActive.Count;
        AllowlistedNote.Text = allowlistedCount > 0
            ? SimpleViewCopy.AllowlistedWritersNote(allowlistedCount)
            : string.Empty;
        AllowlistedNote.Visibility = allowlistedCount > 0 ? Visibility.Visible : Visibility.Collapsed;

        bool hasRows = result.DriveStatuses.Count > 0;
        DriveNote.Visibility = hasRows ? Visibility.Collapsed : Visibility.Visible;
        DriveNote.Text = driveSignalHealthy
            ? SimpleViewCopy.GatheringNote
            : SimpleViewCopy.UnavailableNote;

        // Self-footprint footer (ticket #6): the plain-language figure once
        // the meter measures, hidden until then.
        if (selfFootprintTodayBytes is long footprintBytes)
        {
            SelfFootprintText.Text = SimpleViewCopy.SelfFootprintLine(footprintBytes);
            SelfFootprintText.Visibility = Visibility.Visible;
        }
        else
        {
            SelfFootprintText.Visibility = Visibility.Collapsed;
        }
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