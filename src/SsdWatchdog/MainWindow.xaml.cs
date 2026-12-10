using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Interop;
using System.Windows.Shell;
using SsdWatchdog.Config;
using SsdWatchdog.Detection;
using SsdWatchdog.Smart;
using SsdWatchdog.Updates;

namespace SsdWatchdog;

/// <summary>
/// The main window: the two-tier information design (ticket #8). The Simple
/// view is the default plain-language per-drive list; the Advanced view is
/// the A1 dashboard (<see cref="AdvancedDashboard"/>), revealed by the ghost
/// toggle and persisted across restarts via the config file's view section.
/// The pinned header is one anatomy in both views (hand-check r2): brand +
/// subtitle left, a single ghost-family action right that is the view's way
/// out. The follow-up capture (issue #2) unified the header's copy further:
/// the subtitle is the SAME tagline in both views (no per-view HISTORY &amp;
/// WEAR line), and the way back reads just "Simple view".
/// <see cref="UpdateFromResult"/> is fed by the monitor loop (via the UI
/// dispatcher) as snapshots arrive - both panels are projected from every
/// result, so the round trip returns to the SAME Simple view.
///
/// Closing the window hides it - the watchdog lives in the tray and keeps
/// watching. Only <see cref="RequestExit"/> (wired to the tray menu's Exit)
/// really closes the app.
///
/// Ticket #36: the window is borderless (WindowStyle=None + WindowChrome) -
/// the OS title bar is gone and the unified header is the window's bar: a
/// draggable caption band plus the app's own min/max/close chips. The close
/// chip carries the OS button's exact hide-to-tray semantics; the minimize
/// chip minimizes like the OS button did, and the tray stays the only way
/// back from it (ShowInTaskbar stays false).
/// </summary>
public partial class MainWindow : Window
{
    /// <summary>
    /// The window height BOTH views share (hand-check r3): the user's capture
    /// needs ~980 px so the Simple view shows all six drive rows AND the
    /// allowlisted-writer footer at once; the Advanced view matches it
    /// vertically (its width stays 1300 - four cards per row, round 1).
    /// Measured at 980 the Simple column overflowed its viewport by ~3 px
    /// (a scrollbar appeared), so the shared height carries headroom: 1000
    /// leaves ~17 px of slack over the six-row content and still renders
    /// unclamped on a 1080p-class work area (1032-40 = 992 clamps to 992,
    /// whose viewport still fits the content). ResizeForView clamps to the
    /// work area, so shorter screens still fit.
    /// </summary>
    private const double SharedViewHeight = 1000;

    /// <summary>The Simple view's window size.</summary>
    private static readonly Size SimpleViewSize = new(780, SharedViewHeight);

    /// <summary>
    /// The Advanced view's window size (the A1 dashboard is wide). The width
    /// carries FOUR drive cards per row on a 1080p-class screen (hand-check
    /// round 1): 4 x 264 px cards + 3 x 14 px gaps = 1098 px of WrapPanel.
    /// Since hand-check r4 (ticket #2) the dashboard's content column spans
    /// the whole shell cell (measured: 1300 window - ~16 chrome - 2 x 28
    /// shell margins = ~1228 px; the overlay scrollbar no longer eats width
    /// and the dashboard's own horizontal margins are gone), which still
    /// fits the four-column minimum with slack - measured ~296 px cards -
    /// while five columns (1376 px) do not. The height is the shared
    /// <see cref="SharedViewHeight"/> (hand-check r3). ResizeForView clamps
    /// to the work area, so smaller screens never overflow.
    /// </summary>
    private static readonly Size AdvancedViewSize = new(1300, SharedViewHeight);

    private bool _allowClose;
    private string? _updateReleaseUrl;
    private string? _updateVersion;
    private UpdateActionKind? _updateAction;
    private bool _updateNoticeShown;
    private UiSnapshot? _lastSnapshot;
    private ViewMode _viewMode = ViewMode.Simple;

    /// <summary>The unified header's right-hand action: one ghost button whose
    /// label and meaning follow the view (hand-check r2; the follow-up capture
    /// asked for just "Simple view" on the way back - screen-reader text
    /// matches the visible label).</summary>
    private const string AdvancedViewLabel = "Advanced view";
    private const string SimpleViewLabel = "Simple view";
    private const string AdvancedViewHelp = "Show the full dashboard with all technical details";
    private const string SimpleViewHelp = "Return to the plain-language Simple view";

    public MainWindow()
    {
        InitializeComponent();
        Closing += OnClosing;
        // The shell owns the way out in BOTH views now (hand-check r2): the
        // dashboard carries no back chrome, so the unified header's button is
        // the only back control and it is wired straight to the view toggle.
        Dashboard.DismissRequested += (_, incidentId) => DismissIncident?.Invoke(incidentId);

        // The dashboard's switched-off cards carry the same one action as the
        // Simple rows (ticket #12's refinement): one event up to the App.
        Dashboard.SmartEnableRequested += request => SmartEnableRequested?.Invoke(request);

        // The dashboard's Deep-scan control (ticket #26): one event up to the
        // App - it owns the enable/disable flows and the state.
        Dashboard.DeepScanToggleRequested += (_, _) => DeepScanToggleRequested?.Invoke(this, EventArgs.Empty);

        // Ticket #36: the bar is app-drawn - wire the window controls, the
        // caption band's measured height, and the borderless maximize clamp.
        Loaded += (_, _) => ApplyCaptionBand();
        StateChanged += (_, _) => UpdateMaximizeRestoreGlyph();
        SourceInitialized += OnSourceInitialized;
        UpdateMaximizeRestoreGlyph();
    }

    /// <summary>
    /// The view the window opens in (set by the App from the config file
    /// before the window is shown; the choice persists across restarts).
    /// </summary>
    public ViewMode InitialViewMode
    {
        set => ApplyViewMode(value, persist: false);
    }

    /// <summary>
    /// The Signature-note resolver for the timeline's Signature titles (the
    /// App builds it from the curated feed).
    /// </summary>
    public Func<string?, string?>? SignatureNoteResolver
    {
        set => Dashboard.SetSignatureNoteResolver(value ?? (_ => null));
    }

    /// <summary>Raised when the user dismisses an incident (the row's id); the App owns the engine.</summary>
    public event Action<string>? DismissIncident;

    /// <summary>
    /// Raised when the user clicks a switched-off notice's [Enable] button
    /// (ticket #12's refinement - the Simple row's or the dashboard's card).
    /// The App owns the one elevated path: it launches the bundled smartctl
    /// (UAC) and, only on a successful launch, schedules the SMART loop's
    /// single post-enable re-read.
    /// </summary>
    public event Action<SmartEnableRequest>? SmartEnableRequested;

    /// <summary>
    /// Raised when the user clicks the update notice's [Update] button
    /// (ticket #28's update handoff), carrying the action the pure selector
    /// picked for this notice. The App owns the handoff: winget upgrade, or
    /// download + verify + launch. The app never patches itself; a
    /// verification failure falls back to the release page.
    /// </summary>
    public event Action<UpdateActionKind>? UpdateActionRequested;

    /// <summary>
    /// Raised when the user clicks the Deep-scan control's [Enable] or
    /// [Disable] button (ticket #26). The App owns the flows: the disclosed
    /// enable (one admin prompt + the per-user sign-in task) and the stop +
    /// task removal.
    /// </summary>
    public event EventHandler? DeepScanToggleRequested;

    private Func<string, bool> _smartEnableInProgress = _ => false;

    /// <summary>
    /// Whether one device's Enable action is in progress (ticket #12's
    /// refinement, the spinner round): the projection swaps the switched-off
    /// notice's [Enable] button for the spinner while it is true, in BOTH
    /// views (the setter fans the resolver out to the dashboard's cards).
    /// The App owns the state (Smart.SmartEnableCoordinator); this is its
    /// read side. Null = never in progress.
    /// </summary>
    public Func<string, bool>? SmartEnableInProgress
    {
        set
        {
            _smartEnableInProgress = value ?? (_ => false);
            Dashboard.SetSmartEnableInProgressResolver(_smartEnableInProgress);
        }
    }

    /// <summary>
    /// The Deep-scan control's state resolver (ticket #26): the App reads the
    /// controller's state through it per projection (the resolver pattern,
    /// the SmartEnableInProgress precedent). The setter fans it out to the
    /// dashboard. Null = plainly off.
    /// </summary>
    public Func<DeepScanControlState>? DeepScanStateProvider
    {
        set => Dashboard.SetDeepScanStateProvider(value);
    }

    /// <summary>
    /// Re-projects the last snapshot onto both views (ticket #12's
    /// refinement, the spinner round): the App calls this when the Enable
    /// in-progress state changes (the click's spinner, or its revert), so
    /// the line shows it straight away - the next monitor tick would show
    /// it too, but the user just clicked. Null before the first tick:
    /// nothing to re-project.
    /// </summary>
    public void ReprojectLastSnapshot()
    {
        if (_lastSnapshot is { } snapshot)
        {
            UpdateFromResult(snapshot);
        }
    }

    /// <summary>
    /// Projects one snapshot onto both views: the Simple view's verdict
    /// line, per-drive rows, named problems, budget problems (ticket #27),
    /// early warnings, Self-footprint footer, and the honest gathering
    /// notes; and the Advanced dashboard's panels. The Simple view is never
    /// rebuilt from scratch on toggle - it is simply re-shown with the latest
    /// figures.
    /// </summary>
    public void UpdateFromResult(UiSnapshot snapshot)
    {
        _lastSnapshot = snapshot;
        DetectionResult result = snapshot.Result;

        var affected = result.DriveStatuses
            .Where(s => s.State != DriveState.Healthy)
            .Select(s => s.Drive)
            .ToList();

        // Red when a signature-confirmed problem affects a drive; amber for
        // generic anomalies (ticket #4: red is reserved).
        bool hasKnownProblem = result.DriveStatuses.Any(s => s.State == DriveState.KnownProblem);

        VerdictText.Text = affected.Count == 0
            ? SimpleViewCopy.AllClearVerdict
            : SimpleViewCopy.ProblemVerdict(affected);
        VerdictDot.Fill = (System.Windows.Media.Brush)FindResource(affected.Count == 0
            ? "HealthyBrush"
            : hasKnownProblem ? "ProblemBrush" : "AmberBrush");

        // Named problems (ticket #4; code-review finding 5): each one a title
        // + its single fix action, NESTED under the drive's row when the match
        // names a drive that has a row. Matches without a drive (or with one
        // the row list does not carry) stay in the residual KNOWN PROBLEMS
        // panel - an honest fallback, never a silent drop.
        var drivesWithRows = new HashSet<string>(
            result.DriveStatuses.Select(s => s.Drive),
            StringComparer.OrdinalIgnoreCase);

        var problemsByDrive = new Dictionary<string, List<NamedProblemRowViewModel>>(StringComparer.OrdinalIgnoreCase);
        var residualProblems = new List<NamedProblemRowViewModel>();
        foreach (var m in result.SignatureMatches)
        {
            var problem = new NamedProblemRowViewModel
            {
                Title = SimpleViewCopy.NamedProblemTitle(m),
                FixAction = SimpleViewCopy.NamedProblemDetail(m),
            };

            if (m.Drive is { } drive && drivesWithRows.Contains(drive))
            {
                if (!problemsByDrive.TryGetValue(drive, out var nested))
                {
                    nested = [];
                    problemsByDrive[drive] = nested;
                }

                nested.Add(problem);
            }
            else
            {
                residualProblems.Add(problem);
            }
        }

        // Budget problems (ticket #27): the engine's open daily-budget problems
        // + its attribution projection place through the tested pure seam
        // (SimpleViewData): with data the problem names the top drive and
        // nests under that drive's row; without data it keeps today's copy
        // plus the one-line Deep scan discovery hint in the residual panel.
        SimpleViewBudgetProblems budgetProblems = SimpleViewData.BuildBudgetProblems(
            snapshot.Timeline, snapshot.Attribution, drivesWithRows);

        DriveList.ItemsSource = result.DriveStatuses
            .OrderBy(s => s.Drive, StringComparer.OrdinalIgnoreCase)
            .Select(s =>
            {
                WearInfo? wear = s.Wear;
                // Ticket #12's refinement: the switched-off notice pairs with
                // its ONE action - the Enable button - and the button carries
                // the device's identity so the launch can address it. Ticket
                // #12's refinement, the spinner round: while an Enable action
                // is in progress for the device, the spinner takes the
                // button's place (the decision is the row VM's pure seam).
                (bool showButton, bool showSpinner) = DriveRowViewModel.SmartEnableActionFor(wear, _smartEnableInProgress);
                return new DriveRowViewModel
                {
                    Drive = s.Drive,
                    State = s.State,
                    WearSentence = wear is not null ? WearCopy.WearSentence(wear) : null,
                    ShowSmartEnable = wear is not null && WearCopy.IsSmartDisabledNotice(wear),
                    ShowSmartEnableButton = showButton,
                    ShowSmartEnableSpinner = showSpinner,
                    SmartDeviceName = wear?.DeviceName ?? string.Empty,
                    SmartTypeHint = wear?.TypeHint,
                    Problems = problemsByDrive.GetValueOrDefault(s.Drive) ?? [],
                    BudgetProblems = budgetProblems.NestedByDrive.GetValueOrDefault(s.Drive) ?? [],
                };
            })
            .ToList();

        KnownProblemsList.ItemsSource = residualProblems;
        KnownProblemsPanel.Visibility = residualProblems.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        // Budget problems without a drive row to nest under (ticket #27): the
        // residual panel - today's copy + the discovery hint (or the drive
        // mention when the data names a drive the rows do not carry). An
        // honest fallback, never a silent drop.
        BudgetProblemsList.ItemsSource = budgetProblems.Residual;
        BudgetProblemsPanel.Visibility = budgetProblems.Residual.Count > 0
            ? Visibility.Visible
            : Visibility.Collapsed;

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
        DriveNote.Text = snapshot.DriveSignalHealthy
            ? SimpleViewCopy.GatheringNote
            : SimpleViewCopy.UnavailableNote;

        // Self-footprint footer (ticket #6): the plain-language figure once
        // the meter measures, hidden until then.
        if (snapshot.SelfFootprintTodayBytes is long footprintBytes)
        {
            SelfFootprintText.Text = SimpleViewCopy.SelfFootprintLine(footprintBytes);
            SelfFootprintText.Visibility = Visibility.Visible;
        }
        else
        {
            SelfFootprintText.Visibility = Visibility.Collapsed;
        }

        // The Advanced dashboard (ticket #8): same snapshot, technical figures.
        // The unified header's subtitle is view-independent (issue #2
        // follow-up): the SAME tagline in both views, set once in XAML.
        Dashboard.Update(snapshot);
    }

    /// <summary>
    /// Refreshes the dashboard's timeline from fresh episodes (the App calls
    /// this right after an engine dismissal; the next tick would show it too).
    /// </summary>
    public void UpdateTimeline(IReadOnlyList<IncidentEpisode> timeline) => Dashboard.UpdateTimeline(timeline);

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

    private void ViewToggleButton_Click(object sender, RoutedEventArgs e)
    {
        // One button, two meanings (hand-check r2): the unified header's right
        // action is the view's way out - open the dashboard from Simple,
        // return from Advanced.
        if (_viewMode == ViewMode.Advanced)
        {
            ShowSimpleView(persist: true);
        }
        else
        {
            ShowAdvancedView(persist: true);
        }
    }

    // ---------- view toggle (ticket #8) ----------

    /// <summary>
    /// Shows the Advanced dashboard. <paramref name="persist"/> saves the
    /// choice to the config file (user toggles persist; the startup
    /// application of the saved choice does not rewrite the file).
    /// </summary>
    private void ShowAdvancedView(bool persist)
    {
        ApplyViewMode(ViewMode.Advanced, persist);
    }

    private void ShowSimpleView(bool persist)
    {
        ApplyViewMode(ViewMode.Simple, persist);
    }

    private void ApplyViewMode(ViewMode mode, bool persist)
    {
        bool advanced = mode == ViewMode.Advanced;
        _viewMode = mode;

        // The unified header stays pinned in BOTH views (hand-check r2): same
        // anatomy everywhere - brand + subtitle left, one ghost action right.
        // The subtitle is the SAME tagline in both views (issue #2
        // follow-up); only the action's label/meaning change, and the
        // dashboard carries no header or back chrome of its own.
        ViewToggleButton.Content = advanced ? SimpleViewLabel : AdvancedViewLabel;
        AutomationProperties.SetName(ViewToggleButton, advanced ? SimpleViewLabel : AdvancedViewLabel);
        AutomationProperties.SetHelpText(ViewToggleButton, advanced ? SimpleViewHelp : AdvancedViewHelp);

        // Simple-view chrome hides in the Advanced view: the scrolling column
        // hides as one (hand-check r1: the verdict, rows and footer are a
        // single scrollable surface now).
        SimpleScroll.Visibility = advanced ? Visibility.Collapsed : Visibility.Visible;
        AdvancedDashboardHost.Visibility = advanced ? Visibility.Visible : Visibility.Collapsed;

        // The notice belongs to the Simple view's chrome; in the Advanced
        // view it waits until the round trip back.
        UpdateNoticePanel.Visibility = advanced || !_updateNoticeShown ? Visibility.Collapsed : Visibility.Visible;

        // The round trip returns to the SAME Simple view: both panels are
        // fed every tick, so re-showing needs no rebuild - but refresh the
        // dashboard from the latest snapshot in case a toggle happened
        // between ticks.
        if (advanced && _lastSnapshot is { } snapshot)
        {
            Dashboard.Update(snapshot);
        }

        ResizeForView(advanced);

        if (persist)
        {
            ConfigFile.SaveViewMode(mode);
        }
    }

    /// <summary>
    /// Resizes the window for the view: the A1 dashboard is wide, the Simple
    /// view narrow, but BOTH share one height (hand-check r3: the Simple
    /// view's six rows + footer fit at the shared ~1000 px, and the Advanced
    /// view matches it vertically). Clamped to the work area so small
    /// screens still fit - the height may clamp down there, never the
    /// target on a 1080p-class work area.
    /// </summary>
    private void ResizeForView(bool advanced)
    {
        Size target = advanced ? AdvancedViewSize : SimpleViewSize;
        Rect workArea = SystemParameters.WorkArea;

        Width = Math.Min(target.Width, Math.Max(workArea.Width - 40, MinWidth));
        Height = Math.Min(target.Height, Math.Max(workArea.Height - 40, MinHeight));
    }

    /// <summary>
    /// Show the "new version available" notice (ticket 9, action extended by
    /// ticket #28). The button offers the action the App's pure selector
    /// picked (winget upgrade, or download + verify + launch) - shown only
    /// when there IS one to offer; v1's "View release" click is now the
    /// handoff's FAILURE fallback, owned by the App. The notice belongs to
    /// the Simple view's chrome; in the Advanced view it waits until the
    /// round trip back.
    /// </summary>
    public void ShowUpdateNotice(string? version, string? releaseUrl, UpdateActionKind? action)
    {
        _updateVersion = version;
        _updateReleaseUrl = releaseUrl;
        _updateAction = action;
        _updateNoticeShown = true;
        UpdateNoticeText.Text = string.Format(UpdateCopy.AvailableFormat, version);
        UpdateNoticeButton.Visibility = action is not null && !string.IsNullOrEmpty(releaseUrl)
            ? Visibility.Visible
            : Visibility.Collapsed;
        ApplyUpdateNoticeVisibility();
    }

    /// <summary>Result of an explicit "Check for updates": already the latest.</summary>
    public void ShowUpToDateNotice()
    {
        _updateReleaseUrl = null;
        _updateVersion = null;
        _updateAction = null;
        _updateNoticeShown = true;
        UpdateNoticeText.Text = UpdateCopy.UpToDate;
        UpdateNoticeButton.Visibility = Visibility.Collapsed;
        ApplyUpdateNoticeVisibility();
    }

    /// <summary>
    /// Ticket #28: the handoff is running - the notice says so and the
    /// button waits with it (one handoff at a time; a second click is not
    /// possible while the download runs).
    /// </summary>
    public void ShowUpdateDownloading(string? version)
    {
        if (string.IsNullOrEmpty(version))
        {
            return; // nothing to name: leave the notice as it is
        }

        UpdateNoticeText.Text = string.Format(UpdateCopy.DownloadingFormat, version);
        UpdateNoticeButton.Visibility = Visibility.Collapsed;
    }

    /// <summary>
    /// Ticket #28: the handoff could not verify (or obtain) the installer -
    /// the notice says where the user lands instead (the App opens the
    /// release page) and the button returns for a retry. Never a blind launch.
    /// </summary>
    public void ShowUpdateVerificationFailed()
    {
        UpdateNoticeText.Text = UpdateCopy.VerificationFailed;
        UpdateNoticeButton.Visibility = _updateAction is not null
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    /// <summary>
    /// Ticket #28: the handoff launched (or changed nothing) - the notice
    /// returns to the plain "available" state. The button is live for a
    /// user-driven retry; the handoff is never re-run automatically.
    /// </summary>
    public void RestoreUpdateNotice()
    {
        if (_updateVersion is null)
        {
            return;
        }

        UpdateNoticeText.Text = string.Format(UpdateCopy.AvailableFormat, _updateVersion);
        UpdateNoticeButton.Visibility = _updateAction is not null
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void ApplyUpdateNoticeVisibility()
    {
        bool simpleViewShown = SimpleScroll.Visibility == Visibility.Visible;
        UpdateNoticePanel.Visibility =
            _updateNoticeShown && simpleViewShown ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateNoticeButton_Click(object sender, RoutedEventArgs e)
    {
        // Ticket #28: the button raises the selected action up - the App owns
        // the handoff (winget launch, or download + verify + launch). v1's
        // "open the release page" click is now the FAILURE fallback, also
        // owned by the App.
        if (_updateAction is { } action)
        {
            UpdateActionRequested?.Invoke(action);
        }
    }

    /// <summary>
    /// The switched-off notice's [Enable] button (ticket #12's refinement,
    /// Simple-view rows): raise the request up - the App owns the one elevated
    /// path (launch + post-enable re-read). The button only renders when the
    /// wear line IS the switched-off notice, so the guard below is belt and
    /// braces.
    /// </summary>
    private void SmartEnableButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: DriveRowViewModel { ShowSmartEnable: true } row } &&
            !string.IsNullOrEmpty(row.SmartDeviceName))
        {
            SmartEnableRequested?.Invoke(new SmartEnableRequest(row.SmartDeviceName, row.SmartTypeHint));
        }
    }

    // ---------- Ticket #36: the app's own title bar ----------

    /// <summary>
    /// The WindowChrome caption band IS the unified header: from the window
    /// top through the header row, including the header's 16 px bottom
    /// margin (the band ends where the first content row begins). The XAML
    /// carries a designed estimate; this pass measures the laid-out header
    /// so the band tracks the anatomy (fonts, margins) instead of
    /// hardcoding its height.
    /// </summary>
    private void ApplyCaptionBand()
    {
        if (HeaderView.ActualHeight <= 0)
        {
            return; // not laid out yet - the XAML estimate stands
        }

        if (WindowChrome.GetWindowChrome(this) is not { } chrome)
        {
            return; // no chrome attached - nothing to resize
        }

        Point headerTop = HeaderView.TransformToVisual(this).Transform(new Point(0, 0));
        double band = headerTop.Y + HeaderView.ActualHeight + 16;
        if (band > 0 && Math.Abs(band - chrome.CaptionHeight) > 0.5)
        {
            chrome.CaptionHeight = band;
        }
    }

    /// <summary>
    /// The minimize chip: the same semantics the OS button carried -
    /// minimize the window. With ShowInTaskbar false the tray is the only
    /// way back (the App's ShowMainWindow restores before showing).
    /// </summary>
    private void MinimizeButton_Click(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState.Minimized;
    }

    /// <summary>The maximize/restore chip: toggles the window state.</summary>
    private void MaxRestoreButton_Click(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState == WindowState.Maximized
            ? WindowState.Normal
            : WindowState.Maximized;
    }

    /// <summary>
    /// The close chip carries the OS button's exact semantics (ticket #36):
    /// Close() through the tray guard - the window hides, the watchdog keeps
    /// watching; only the tray menu's Exit really closes the app.
    /// </summary>
    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();

    /// <summary>
    /// Swaps the maximize/restore glyph and the UIA name with the window
    /// state (the chip is one button with two meanings, the view toggle's
    /// pattern in the bar).
    /// </summary>
    private void UpdateMaximizeRestoreGlyph()
    {
        bool maximized = WindowState == WindowState.Maximized;
        MaximizeGlyph.Visibility = maximized ? Visibility.Collapsed : Visibility.Visible;
        RestoreGlyph.Visibility = maximized ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetName(MaxRestoreButton, maximized ? "Restore" : "Maximize");
        AutomationProperties.SetHelpText(MaxRestoreButton, maximized
            ? "Restore the window to its previous size"
            : "Maximize the window");
    }

    // ---------- Borderless maximize (ticket #36) ----------

    private const int WM_GETMINMAXINFO = 0x0024;
    private const int MonitorDefaultToNearest = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public int dwFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MINMAXINFO
    {
        public POINT ptReserved;
        public POINT ptMaxSize;
        public POINT ptMaxPosition;
        public POINT ptMinTrackSize;
        public POINT ptMaxTrackSize;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, int flags);

    [DllImport("user32.dll")]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO info);

    /// <summary>
    /// Attaches the WM_GETMINMAXINFO hook. A standard-chrome window gets its
    /// maximize rect from the OS (the monitor's work area, so the taskbar
    /// stays visible); a borderless window must clamp it itself, or a
    /// maximized window covers the taskbar.
    /// </summary>
    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        if (PresentationSource.FromVisual(this) is HwndSource source)
        {
            source.AddHook(WmGetMinMaxInfo);
        }
    }

    private IntPtr WmGetMinMaxInfo(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != WM_GETMINMAXINFO)
        {
            return IntPtr.Zero;
        }

        MINMAXINFO minMax = Marshal.PtrToStructure<MINMAXINFO>(lParam);
        IntPtr monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
        if (monitor != IntPtr.Zero)
        {
            var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (GetMonitorInfo(monitor, ref info))
            {
                minMax.ptMaxPosition = new POINT
                {
                    X = info.rcWork.Left - info.rcMonitor.Left,
                    Y = info.rcWork.Top - info.rcMonitor.Top,
                };
                minMax.ptMaxSize = new POINT
                {
                    X = info.rcWork.Right - info.rcWork.Left,
                    Y = info.rcWork.Bottom - info.rcWork.Top,
                };
            }
        }

        Marshal.StructureToPtr(minMax, lParam, true);
        return IntPtr.Zero; // WPF/DefWindowProc finishes with the clamped rect
    }
}