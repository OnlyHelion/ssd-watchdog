using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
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
/// back bar of its own; the actions left inside are the timeline's dismiss,
/// the switched-off cards' Enable button (ticket #12's refinement), and the
/// Deep-scan control + the leaderboard rows' drill-down (ticket #26) - all
/// raised as events, the App owns the engine, the one elevated path, and the
/// Deep-scan flows.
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

    /// <summary>
    /// Raised when the user clicks the Deep-scan control's [Enable] or
    /// [Disable] button (ticket #26). The App owns the flows (the disclosed
    /// enable - one admin prompt + the per-user sign-in task - and the stop
    /// + task removal) and the state the control reads back.
    /// </summary>
    public event EventHandler? DeepScanToggleRequested;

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
    /// The Deep-scan control's state resolver (ticket #26): the App reads it
    /// from the controller at projection time (the resolver pattern - the
    /// SmartEnableInProgress precedent). Default: plainly off (the headless
    /// hosts never wire it).
    /// </summary>
    private Func<DeepScanControlState> _deepScanState =
        () => new DeepScanControlState(IsEnabled: false, IsConnected: false, IsDegraded: false, IsBusy: false, Message: null);

    /// <summary>
    /// The last snapshot's attribution projection (ticket #25): the timeline
    /// rows' budget detail reads it; the dismissal refresh (which does not
    /// carry a fresh snapshot) reuses it - at most one monitor tick stale.
    /// The drill-down (ticket #26) reads the same projection for its join.
    /// </summary>
    private IReadOnlyList<ProcessAttribution> _lastAttribution = [];

    /// <summary>
    /// The loss signal's state at the last projection (ticket #26): the
    /// timeline rows' standing note and the drill-down's note wording read
    /// it; the dismissal refresh reuses it like the attribution projection.
    /// </summary>
    private bool _lastDeepScanDegraded;

    /// <summary>
    /// The writer whose drill-down is open (ticket #26): the leaderboard
    /// row's own name (the PDH instance form). Null = nothing selected; the
    /// panel hides. The join to the attribution projection happens at
    /// build time (AdvancedViewData.FindAttributionForWriter).
    /// </summary>
    private string? _selectedWriter;

    /// <summary>
    /// The drill-down panel's home (ticket #31): the card StackPanel that owns
    /// it in the XAML. While open the panel is re-parented into the clicked
    /// row's StackPanel so it renders directly below that row (inside the list
    /// flow); when it closes it returns here, collapsed. Captured once at
    /// construction, before any re-parenting moves it.
    /// </summary>
    private Panel? _drillDownHome;

    public AdvancedDashboard()
    {
        InitializeComponent();
        _drillDownHome = (Panel)DrillDownPanel.Parent;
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

    /// <summary>
    /// Sets the Deep-scan control's state resolver (ticket #26): the App
    /// reads the controller's state (enabled/connected/degraded + the last
    /// flow's message + busy) through it, per projection. Null = plainly off.
    /// </summary>
    public void SetDeepScanStateProvider(Func<DeepScanControlState>? provider) =>
        _deepScanState = provider ?? (() => new DeepScanControlState(false, false, false, false, null));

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

        // Deep-scan control + drill-down (ticket #26): the controller's state
        // is read at projection time (the resolver pattern), the degraded
        // flag rides the timeline's standing note, and an open drill-down
        // rebuilds from the fresh projection.
        DeepScanControlState deepScan = _deepScanState();
        _lastDeepScanDegraded = deepScan.IsDegraded;
        ApplyDeepScanControl(AdvancedViewData.BuildDeepScanControl(deepScan));

        UpdateTimeline(snapshot.Timeline);
        if (_selectedWriter is not null)
        {
            UpdateDrillDownPanel();
            // Ticket #31: the ItemsSource reset above regenerated the row
            // containers, so the open panel's parent row was discarded with
            // them. Re-place it below the (new) selected row once layout has
            // rebuilt the row's template (the re-parent target).
            ScheduleDrillDownPlacement();
        }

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
    /// projection (ticket #25) and the degraded flag (ticket #26) are the
    /// last projection's: the dismissal refresh does not carry them, and one
    /// monitor tick of staleness is invisible.
    /// </summary>
    public void UpdateTimeline(IReadOnlyList<IncidentEpisode> timeline)
    {
        var rows = AdvancedViewData.BuildTimeline(timeline, _softwareNoteFor, _lastAttribution, _lastDeepScanDegraded);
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

    // ---------- Deep-scan control + writer drill-down (ticket #26) ----------

    /// <summary>
    /// Projects the Deep-scan control's view model onto its named elements:
    /// the status line, which button shows (Enable while off, Disable while
    /// on, neither while a flow is in flight), and the degraded chip (the
    /// loss signal's distinct state).
    /// </summary>
    private void ApplyDeepScanControl(DeepScanControlViewModel control)
    {
        DeepScanStatusText.Text = control.StatusText;

        DeepScanEnableButton.Content = control.EnableButtonLabel;
        AutomationProperties.SetName(DeepScanEnableButton, control.EnableButtonUiaName);
        DeepScanEnableButton.Visibility = control.ShowEnableButton ? Visibility.Visible : Visibility.Collapsed;

        DeepScanDisableButton.Content = control.DisableButtonLabel;
        AutomationProperties.SetName(DeepScanDisableButton, control.DisableButtonUiaName);
        DeepScanDisableButton.Visibility = control.ShowDisableButton ? Visibility.Visible : Visibility.Collapsed;

        DeepScanDegradedChip.Visibility = control.ShowDegradedChip ? Visibility.Visible : Visibility.Collapsed;
    }

    private void DeepScanEnableButton_Click(object sender, RoutedEventArgs e) =>
        DeepScanToggleRequested?.Invoke(this, EventArgs.Empty);

    private void DeepScanDisableButton_Click(object sender, RoutedEventArgs e) =>
        DeepScanToggleRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>
    /// A leaderboard row's click (ticket #26): opens that writer's drill-down
    /// - re-clicking the selected writer closes it (toggle). The selection is
    /// the row's own name (the PDH instance form); the join to the
    /// attribution projection happens at build time.
    /// </summary>
    private void WriterRow_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: WriterRowViewModel row })
        {
            _selectedWriter = string.Equals(_selectedWriter, row.Name, StringComparison.OrdinalIgnoreCase)
                ? null
                : row.Name;
            UpdateDrillDownPanel();
            // Ticket #31: open the panel directly below the clicked row (the row
            // is laid out - it was just clicked - so placement is synchronous) and
            // scroll it into view; a re-click (close) returns it to its home.
            PlaceDrillDownPanel(scrollIntoView: true);
        }
    }

    private void DrillDownClose_Click(object sender, RoutedEventArgs e)
    {
        _selectedWriter = null;
        UpdateDrillDownPanel();
        PlaceDrillDownPanel(scrollIntoView: false); // return the panel to its home (ticket #31)
    }

    /// <summary>
    /// Rebuilds the drill-down panel from the last attribution projection +
    /// the Deep-scan state (the click's data is at most one monitor tick
    /// stale - the same honesty as the timeline's detail). Hides the panel
    /// when no writer is selected.
    /// </summary>
    private void UpdateDrillDownPanel()
    {
        if (_selectedWriter is not { } writer)
        {
            DrillDownPanel.Visibility = Visibility.Collapsed;
            return;
        }

        ProcessAttribution? attribution = AdvancedViewData.FindAttributionForWriter(_lastAttribution, writer);
        DeepScanControlState deepScan = _deepScanState();
        WriterDrillDownViewModel data = AdvancedViewData.BuildDrillDown(
            writer, attribution, deepScan.IsEnabled, deepScan.IsDegraded);

        DrillDownTitleText.Text = data.Title;
        AutomationProperties.SetName(DrillDownPanel, data.Title);

        SetOptionalText(DrillDownWindowNoteText, data.WindowNote);
        SetOptionalText(DrillDownVolumesHeadingText, data.VolumesHeading);
        SetOptionalText(DrillDownVolumesTextBlock, data.VolumesText);
        SetOptionalText(DrillDownFilesHeadingText, data.FilesHeading);
        SetOptionalText(DrillDownFilesShownNoteText, data.FilesShownNote);
        SetOptionalText(DrillDownNoDataNoteText, data.NoDataNote);
        SetOptionalText(DrillDownEnableHintText, data.EnableHint);
        SetOptionalText(DrillDownBestEffortNoteText, data.BestEffortNote);

        DrillDownFilesList.ItemsSource = data.Files;

        DrillDownCloseButton.Content = data.CloseButtonLabel;
        AutomationProperties.SetName(DrillDownCloseButton, data.CloseButtonUiaName);

        DrillDownPanel.Visibility = Visibility.Visible;
    }

    // ---------- drill-down placement (ticket #31) ----------

    /// <summary>
    /// Places the drill-down panel directly below the selected writer's row,
    /// inside the leaderboard's list flow (ticket #31). With nothing selected,
    /// the panel returns to its home (the card StackPanel), detached from any
    /// row. <paramref name="scrollIntoView"/> scrolls the freshly placed panel
    /// into view - true on open, false on a tick's re-place so the re-place
    /// never yanks the user's scroll position.
    /// </summary>
    private void PlaceDrillDownPanel(bool scrollIntoView)
    {
        if (_drillDownHome is not { } home)
        {
            return;
        }

        if (_selectedWriter is not { } writer)
        {
            ReparentDrillDownPanel(home);
            return;
        }

        // The selected writer's row is gone from the leaderboard: close honestly
        // (the panel had no row to hang under) instead of leaving a detached but
        // still-"visible" panel, or snapping it back to the bottom-pinned home.
        if (!WriterIsListed(writer))
        {
            _selectedWriter = null;
            UpdateDrillDownPanel();
            ReparentDrillDownPanel(home);
            return;
        }

        StackPanel? rowStack = FindRowStackPanel(writer);
        if (rowStack is null)
        {
            // The row's template has not been applied yet (its container was
            // regenerated this tick and layout has not run): there is no re-parent
            // target. The caller re-schedules (ScheduleDrillDownPlacement).
            return;
        }

        ReparentDrillDownPanel(rowStack);

        if (scrollIntoView)
        {
            DrillDownPanel.BringIntoView();
        }
    }

    /// <summary>
    /// Moves the drill-down panel to <paramref name="target"/>, disconnecting it
    /// from its current parent first. WPF refuses to add an element that is
    /// already the logical child of another element ("Disconnect it first"), so
    /// a bare <c>Children.Add</c> would throw the moment the panel moves between
    /// its home and a row (ticket #31). No-op when it is already there.
    /// </summary>
    private void ReparentDrillDownPanel(Panel target)
    {
        if (ReferenceEquals(DrillDownPanel.Parent, target))
        {
            return;
        }

        if (DrillDownPanel.Parent is Panel current)
        {
            current.Children.Remove(DrillDownPanel);
        }

        target.Children.Add(DrillDownPanel);
    }

    /// <summary>
    /// Schedules a drill-down re-placement after the next layout pass (ticket
    /// #31). The leaderboard's ItemsSource is reset every tick, which regenerates
    /// the row containers; a row's re-parent target (its template StackPanel)
    /// only exists once layout has applied the template. Deferring to the Loaded
    /// priority runs the placement after that layout pass - without scrolling, so
    /// a tick never moves the user's viewport.
    /// </summary>
    private void ScheduleDrillDownPlacement()
    {
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, PlaceDrillDownPanelForTick);
    }

    private void PlaceDrillDownPanelForTick() => PlaceDrillDownPanel(scrollIntoView: false);

    /// <summary>
    /// The selected row's re-parent target: the StackPanel inside that row's
    /// template, below the row's content (the DrillDownPanel is added there).
    /// Returns null when the writer is not listed or the row's template has not
    /// been applied yet (container regenerated, layout pending).
    /// </summary>
    private StackPanel? FindRowStackPanel(string writer)
    {
        foreach (object item in WritersList.Items)
        {
            if (item is not WriterRowViewModel row ||
                !string.Equals(row.Name, writer, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (WritersList.ItemContainerGenerator.ContainerFromItem(item) is not FrameworkElement container ||
                VisualTreeHelper.GetChildrenCount(container) == 0)
            {
                return null; // container missing, or its template is not applied yet
            }

            // container (ContentPresenter) -> row Border -> the template's StackPanel.
            return VisualTreeHelper.GetChild(container, 0) is FrameworkElement rowBorder &&
                   VisualTreeHelper.GetChildrenCount(rowBorder) > 0 &&
                   VisualTreeHelper.GetChild(rowBorder, 0) is StackPanel rowStack
                ? rowStack
                : null;
        }

        return null;
    }

    /// <summary>True when the writer still has a row in the leaderboard.</summary>
    private bool WriterIsListed(string writer)
    {
        foreach (object item in WritersList.Items)
        {
            if (item is WriterRowViewModel row &&
                string.Equals(row.Name, writer, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>An optional figure's line: the text when present, collapsed
    /// when null (the panel's honest hiding - the same rule as the timeline's
    /// detail lines).</summary>
    private static void SetOptionalText(TextBlock target, string? text)
    {
        target.Text = text ?? string.Empty;
        target.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
    }
}