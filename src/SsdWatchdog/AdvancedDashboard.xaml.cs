using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using SsdWatchdog.Detection;

namespace SsdWatchdog;

/// <summary>
/// The Advanced view (ticket #8): the A1 dashboard - live strip, drive wear
/// cards, top-writers leaderboard, incident timeline, Exposure scan, and
/// Self-footprint. A thin projection: <see cref="Update"/> takes one
/// <see cref="UiSnapshot"/> (built on the monitor thread by the App), and
/// the pure factory (<see cref="AdvancedViewData"/>) shapes it. The only
/// actions are the way back to the Simple view and the timeline's dismiss
/// (raised as events - the App owns the engine).
/// </summary>
public partial class AdvancedDashboard : UserControl
{
    /// <summary>Raised when the user dismisses an incident (the row's incident id).</summary>
    public event EventHandler<string>? DismissRequested;

    /// <summary>Raised when the user heads back to the Simple view.</summary>
    public event EventHandler? BackRequested;

    private Func<string?, string?> _softwareNoteFor = _ => null;

    public AdvancedDashboard()
    {
        InitializeComponent();
    }

    /// <summary>
    /// Sets the Signature-note resolver used by the timeline's Signature
    /// titles (the App builds it from the curated feed; a Signature missing
    /// from the feed degrades gracefully to the generic title).
    /// </summary>
    public void SetSignatureNoteResolver(Func<string?, string?> softwareNoteFor) =>
        _softwareNoteFor = softwareNoteFor ?? (_ => null);

    /// <summary>Projects one snapshot onto the whole dashboard.</summary>
    public void Update(UiSnapshot snapshot)
    {
        var data = AdvancedViewData.Build(snapshot, _softwareNoteFor);

        // Header sub-line: HISTORY & WEAR · <generated> (local time).
        HeaderSubText.Text = string.Join(
            " · ",
            AdvancedViewCopy.HistoryWearSubLabel,
            snapshot.Result.Timestamp.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture));

        // Live strip: total + who is writing right now.
        LiveTotalText.Text = data.LiveTotalText;
        LiveWritersList.ItemsSource = data.LiveWriters;

        // Drive wear cards.
        DriveCardsList.ItemsSource = data.DriveCards;

        // Named devices (code-review finding 7): devices no drive-letter card
        // covers; the section hides when there are none.
        NamedDevicesList.ItemsSource = data.NamedDevices;
        NamedDevicesPanel.Visibility = data.NamedDevices.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        // Top-writers leaderboard.
        WritersList.ItemsSource = data.Writers;
        NoWritersNote.Visibility = data.Writers.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        // The documented bar maximum (hand-check round 1): stated under the
        // heading so every bar's fraction reads against a figure.
        BarScaleNote.Text = AdvancedViewCopy.LeaderboardBarScaleNote(data.LeaderboardScaleGbPerDay);
        BarScaleNote.Visibility = data.Writers.Count == 0 ? Visibility.Collapsed : Visibility.Visible;

        // Incident timeline (newest first).
        UpdateTimeline(snapshot.Timeline);

        // Exposure scan table.
        ExposuresList.ItemsSource = data.Exposures;
        NoExposuresNote.Visibility = data.Exposures.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        // Self-footprint figures (the dogfooding claim rides along).
        SelfFootprintViewModel footprint = data.SelfFootprint;
        FootprintTodayPanel.Visibility = footprint.HasToday ? Visibility.Visible : Visibility.Collapsed;
        FootprintTodayValueText.Text = footprint.TodayValue;
        FootprintTodayUnitText.Text = footprint.TodayUnit;
        FootprintTotalPanel.Visibility = footprint.HasTotal ? Visibility.Visible : Visibility.Collapsed;
        FootprintTotalValueText.Text = footprint.TotalValue;
        FootprintTotalUnitText.Text = footprint.TotalUnit;
        NoFootprintNote.Visibility =
            !footprint.HasToday && !footprint.HasTotal ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>
    /// Refreshes the timeline rows from fresh episodes - used for the
    /// immediate refresh after a dismissal (the store's mark is synchronous;
    /// the next tick's snapshot would show it anyway).
    /// </summary>
    public void UpdateTimeline(IReadOnlyList<IncidentEpisode> timeline)
    {
        var rows = AdvancedViewData.BuildTimeline(timeline, _softwareNoteFor);
        IncidentsList.ItemsSource = rows;
        NoIncidentsNote.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void BackButton_Click(object sender, RoutedEventArgs e) => BackRequested?.Invoke(this, EventArgs.Empty);

    private void DismissButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: IncidentRowViewModel row })
        {
            DismissRequested?.Invoke(this, row.IncidentId);
        }
    }
}