using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using SsdWatchdog.Detection;
using SsdWatchdog.Smart;

namespace SsdWatchdog;

/// <summary>
/// The Advanced view (ticket #8): the A1 dashboard - live strip, drive wear
/// cards, top-writers leaderboard, incident timeline, Exposure scan, and
/// Self-footprint. A thin projection: <see cref="Update"/> takes one
/// <see cref="UiSnapshot"/> (built on the monitor thread by the App), and
/// the pure factory (<see cref="AdvancedViewData"/>) shapes it. The shell
/// owns the unified header row (hand-check round 2): the dashboard carries no
/// back bar of its own; the actions left inside are the timeline's dismiss and
/// the switched-off cards' Enable button (ticket #12's refinement) - both
/// raised as events, the App owns the engine and the one elevated path.
/// </summary>
public partial class AdvancedDashboard : UserControl
{
    /// <summary>Raised when the user dismisses an incident (the row's incident id).</summary>
    public event EventHandler<string>? DismissRequested;

    /// <summary>
    /// Raised when the user clicks a switched-off card's [Enable] button
    /// (ticket #12's refinement - drive cards and named-device cards alike).
    /// The App owns the one elevated path: launch + post-enable re-read.
    /// </summary>
    public event Action<SmartEnableRequest>? SmartEnableRequested;

    // The card containers stay put across ticks (hand-check round 2): the
    // hover-triggered name marquee lives inside them, and the dashboard is
    // fed every monitor tick - rebuilding the ItemsSource each time would
    // destroy the hovered card out from under the mouse. Update refreshes
    // these lists IN PLACE while the drive/device set is unchanged
    // (AdvancedViewData.Refresh*), replacing them only when the set changes.
    private readonly ObservableCollection<DriveCardViewModel> _driveCards = [];
    private readonly ObservableCollection<NamedDeviceCardViewModel> _namedDevices = [];

    private Func<string?, string?> _softwareNoteFor = _ => null;
    private Func<string, bool> _smartEnableInProgress = _ => false;

    /// <summary>
    /// The last snapshot's attribution projection (ticket #25): the timeline
    /// rows' budget detail reads it; the dismissal refresh (which does not
    /// carry a fresh snapshot) reuses it - at most one monitor tick stale.
    /// </summary>
    private IReadOnlyList<ProcessAttribution> _lastAttribution = [];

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

    /// <summary>
    /// Sets the Enable in-progress resolver the switched-off cards consult
    /// (ticket #12's refinement, the spinner round): while a device's
    /// Enable action is in progress, the card shows the spinner in place of
    /// the [Enable] button. Null = never in progress.
    /// </summary>
    public void SetSmartEnableInProgressResolver(Func<string, bool>? resolver) =>
        _smartEnableInProgress = resolver ?? (_ => false);

    /// <summary>Projects one snapshot onto the whole dashboard.</summary>
    public void Update(UiSnapshot snapshot)
    {
        var data = AdvancedViewData.Build(snapshot, _softwareNoteFor, _smartEnableInProgress);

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

        // Incident timeline (newest first). The attribution projection
        // (ticket #25) rides the snapshot: the budget rows' detail reads it.
        _lastAttribution = snapshot.Attribution;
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
    /// the next tick's snapshot would show it anyway). The attribution
    /// projection (ticket #25) is the last snapshot's: the dismissal refresh
    /// does not carry one, and one monitor tick of staleness is invisible.
    /// </summary>
    public void UpdateTimeline(IReadOnlyList<IncidentEpisode> timeline)
    {
        var rows = AdvancedViewData.BuildTimeline(timeline, _softwareNoteFor, _lastAttribution);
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

    /// <summary>
    /// The switched-off notice's [Enable] button (ticket #12's refinement):
    /// drive cards and named-device cards raise the SAME request up - the App
    /// owns the one elevated path (launch + post-enable re-read). The button
    /// only renders when the note IS the switched-off sentence, so the guard
    /// below is belt and braces.
    /// </summary>
    private void SmartEnableButton_Click(object sender, RoutedEventArgs e)
    {
        SmartEnableRequest? request = sender switch
        {
            FrameworkElement { DataContext: DriveCardViewModel { ShowSmartEnable: true } card }
                when !string.IsNullOrEmpty(card.SmartDeviceName)
                => new SmartEnableRequest(card.SmartDeviceName, card.SmartTypeHint),
            FrameworkElement { DataContext: NamedDeviceCardViewModel { ShowSmartEnable: true } named }
                when !string.IsNullOrEmpty(named.SmartDeviceName)
                => new SmartEnableRequest(named.SmartDeviceName, named.SmartTypeHint),
            _ => null,
        };

        if (request is not null)
        {
            SmartEnableRequested?.Invoke(request);
        }
    }
}