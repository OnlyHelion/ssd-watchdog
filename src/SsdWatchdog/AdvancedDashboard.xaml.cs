using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using SsdWatchdog.Detection;

namespace SsdWatchdog;

/// <summary>
/// The Advanced view (ticket #8): the A1 dashboard - live strip, drive wear
/// cards, top-writers leaderboard, incident timeline, Exposure scan, and
/// Self-footprint. A thin projection: <see cref="Update"/> takes one
/// <see cref="UiSnapshot"/> (built on the monitor thread by the App), and
/// the pure factory (<see cref="AdvancedViewData"/>) shapes it. The shell
/// owns the unified header row (hand-check round 2): the dashboard carries no
/// back bar of its own; the only action left inside is the timeline's
/// dismiss (raised as an event - the App owns the engine).
/// </summary>
public partial class AdvancedDashboard : UserControl
{
    /// <summary>Raised when the user dismisses an incident (the row's incident id).</summary>
    public event EventHandler<string>? DismissRequested;

    // The card containers stay put across ticks (hand-check round 2): the
    // hover-triggered name marquee lives inside them, and the dashboard is
    // fed every monitor tick - rebuilding the ItemsSource each time would
    // destroy the hovered card out from under the mouse. Update refreshes
    // these lists IN PLACE while the drive/device set is unchanged
    // (AdvancedViewData.Refresh*), replacing them only when the set changes.
    private readonly ObservableCollection<DriveCardViewModel> _driveCards = [];
    private readonly ObservableCollection<NamedDeviceCardViewModel> _namedDevices = [];

    private Func<string?, string?> _softwareNoteFor = _ => null;

    public AdvancedDashboard()
    {
        InitializeComponent();
        DriveCardsList.ItemsSource = _driveCards;
        NamedDevicesList.ItemsSource = _namedDevices;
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

        // Live strip: total + who is writing right now.
        LiveTotalText.Text = data.LiveTotalText;
        LiveWritersList.ItemsSource = data.LiveWriters;

        // Drive wear cards: in place while the drive set is unchanged (the
        // containers - and any hover marquee in them - survive the tick).
        if (!AdvancedViewData.RefreshDriveCards(_driveCards, data.DriveCards))
        {
            _driveCards.Clear();
            foreach (DriveCardViewModel card in data.DriveCards)
            {
                _driveCards.Add(card);
            }
        }

        // Named devices (code-review finding 7): devices no drive-letter card
        // covers; the section hides when there are none. Same in-place refresh.
        if (!AdvancedViewData.RefreshNamedDeviceCards(_namedDevices, data.NamedDevices))
        {
            _namedDevices.Clear();
            foreach (NamedDeviceCardViewModel card in data.NamedDevices)
            {
                _namedDevices.Add(card);
            }
        }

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

    // ---------- card hover -> name marquee (hand-check round 2) ----------

    private void Card_MouseEnter(object sender, RoutedEventArgs e) =>
        FindMarqueeText((DependencyObject)sender)?.BeginHoverRoll();

    private void Card_MouseLeave(object sender, RoutedEventArgs e) =>
        FindMarqueeText((DependencyObject)sender)?.EndHoverRoll();

    /// <summary>
    /// Finds the card's marquee in its visual tree: a DataTemplate's names do
    /// not reach the code-behind, and the template owns exactly one
    /// <see cref="MarqueeText"/> (the model-name slot). Breadth-first, so a
    /// template change that nests the marquee deeper still finds it.
    /// </summary>
    private static MarqueeText? FindMarqueeText(DependencyObject root)
    {
        var pending = new Queue<DependencyObject>();
        pending.Enqueue(root);

        while (pending.Count > 0)
        {
            DependencyObject current = pending.Dequeue();
            if (current is MarqueeText marquee)
            {
                return marquee;
            }

            int children = VisualTreeHelper.GetChildrenCount(current);
            for (int i = 0; i < children; i++)
            {
                pending.Enqueue(VisualTreeHelper.GetChild(current, i));
            }
        }

        return null;
    }

    private void DismissButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: IncidentRowViewModel row })
        {
            DismissRequested?.Invoke(this, row.IncidentId);
        }
    }
}