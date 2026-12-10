using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Hardcodet.Wpf.TaskbarNotification;
using SsdWatchdog.Config;
using SsdWatchdog.DeepScan;
using SsdWatchdog.Detection;
using SsdWatchdog.Monitoring;
using SsdWatchdog.Persistence;
using SsdWatchdog.Signatures;
using SsdWatchdog.Smart;
using SsdWatchdog.Startup;
using SsdWatchdog.Updates;

namespace SsdWatchdog;

/// <summary>
/// Application shell: owns the tray icon, the main window, and the monitoring
/// loop (sampler + idle detector + Detection Engine + toast sink).
///
/// Documented tray behaviour (also in README.md):
///   - left-click on the tray icon opens the main window;
///   - right-click opens the tray menu with "Open SSD Watchdog",
///     "Start with Windows" (checkable), "Check for updates" and "Exit";
///   - closing the main window hides it (the watchdog keeps watching);
///   - "Exit" from the tray menu is the only way to quit.
///
/// Distribution duties (ticket 9):
///   - first run offers the "start with Windows" toggle, exactly once;
///   - a lightweight release check (startup, delayed + non-blocking, and on
///     demand from the tray menu) compares the installed version against the
///     GitHub Releases API and shows a notice when a newer version exists.
///     This is the app's only outbound call, by design: no telemetry, no
///     auto-update patching (spec).
///
/// Configuration (ticket 7): thresholds, budget, and the allowlist live in a
/// plain-JSON file at %LOCALAPPDATA%\SSD Watchdog\config.json - written with
/// the built-in defaults on first run, editable by the user or an IT admin
/// (spec user story 23), degrading to defaults when malformed.
/// </summary>
public partial class App : Application
{
    /// <summary>Delay before the startup release check, so it never competes with start-up.</summary>
    private static readonly TimeSpan StartupCheckDelay = TimeSpan.FromSeconds(5);

    private TaskbarIcon? _trayIcon;
    private MainWindow? _mainWindow;
    private WriteRateSampler? _sampler;
    private IdleSignalDetector? _idleDetector;
    private MonitorLoop? _monitorLoop;
    private SmartSamplingLoop? _smartLoop;
    private SmartEnableCoordinator? _smartEnableCoordinator;
    private MenuItem? _startWithWindowsMenuItem;
    private SqliteStore? _sqliteStore;
    private RollupRecorder? _rollupRecorder;
    private SelfFootprintMeter? _selfFootprintMeter;
    private DetectionEngine? _engine;
    private DeepScanController? _deepScanController;

    // Deep-scan control state (ticket #26): ONE small state object (code-
    // review finding - the data clump: the busy flag + the last flow's
    // plain-language message + the last observed controller tuple travelled
    // together through the flows and the resolver) - see DeepScanFlowState.
    private readonly DeepScanFlowState _deepScanFlow = new();

    /// <summary>Days of per-drive history the Advanced view's trend/sparkline reads.</summary>
    private const int DriveDayHistoryDays = 8;

    private IStartWithWindowsEntry _startWithWindows = null!;
    private FirstRunStartupOffer _firstRunOffer = null!;
    private GitHubReleasesFeed? _releaseFeed;
    private HttpClient? _updateHandoffHttp;
    private readonly CancellationTokenSource _shutdownCts = new();
    private bool _updateCheckInFlight;

    /// <summary>
    /// The check behind the currently-shown update notice (ticket #28): the
    /// handoff downloads from its tag, launches its verified installer, and
    /// falls back to its release page. Set when the notice shows; the notice
    /// itself owns the visible state.
    /// </summary>
    private UpdateCheck? _pendingUpdateCheck;

    /// <summary>The installed version as a plain string, e.g. "0.1.0" (from the assembly version).</summary>
    private static string AppVersion =>
        Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.0.0";

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Deep-scan entry modes (ticket #24): the elevated collector and the
        // headless verification hooks branch at the TOP of startup, before any
        // WPF/tray/monitoring init - they are not the tray app. The ordinary
        // tray start falls through to the normal path below.
        DeepScanEntryMode entryMode = DeepScanEntryArgs.Classify(e.Args);
        if (entryMode == DeepScanEntryMode.Collector)
        {
            RunCollectorMode(e.Args);
            return;
        }
        if (entryMode is DeepScanEntryMode.Enable or DeepScanEntryMode.Disable)
        {
            RunHeadlessDeepScanMode(e.Args, entryMode);
            return;
        }

        // Desktop toasts from an unpackaged app require an explicit
        // AppUserModelID on the process, set before any notification exists.
        // (Non-fatal if it fails: detection and the Simple view keep working.)
        int aumidResult = NativeMethods.SetCurrentProcessExplicitAppUserModelId(AnomalyToastSink.AppUserModelId);
        if (aumidResult != 0)
        {
            Debug.WriteLine($"[ssd-watchdog] SetCurrentProcessExplicitAppUserModelId failed: 0x{aumidResult:X8}");
        }

        // Config (ticket #7): the plain-JSON file at
        // %LOCALAPPDATA%\SSD Watchdog\config.json - written with the built-in
        // defaults on first run; a malformed or unreadable file degrades to
        // the defaults, never to a crash. Loaded ONCE per start (code-review
        // finding 11): the view section decides which tier the window opens
        // in, and the same object feeds StartMonitoring.
        AppConfig appConfig = ConfigFile.Load();

        _mainWindow = new MainWindow
        {
            // The view choice survives restarts (ticket #8): the config
            // file's view section decides which tier the window opens in.
            InitialViewMode = appConfig.View.Mode,
        };

        // Start-with-Windows state + the one-time first-run offer (ticket 9).
        _startWithWindows = new WindowsStartWithWindowsEntry();
        _firstRunOffer = new FirstRunStartupOffer(new FileFirstRunMarker(), _startWithWindows);

        _trayIcon = new TaskbarIcon
        {
            IconSource = (DrawingImage)FindResource("TrayIconImage"),
            ToolTipText = SimpleViewPlaceholder.BrandName + " - " + SimpleViewCopy.AllClearVerdict,
            ContextMenu = BuildTrayMenu(),
        };

        // Documented click action: left-clicking the tray icon opens the main window.
        _trayIcon.TrayLeftMouseUp += (_, _) => ShowMainWindow();

        StartMonitoring(appConfig);

        // First run shows the window so the user sees the state straight away.
        ShowMainWindow();

        // Release check: startup check is delayed and non-blocking (ticket 9).
        _releaseFeed = new GitHubReleasesFeed(
            new HttpClient { Timeout = TimeSpan.FromSeconds(15) },
            AppVersion);

        // The update handoff's download client (ticket #28): the installer
        // asset is far larger than any API reply, so the timeout is generous.
        // The check's own client above stays the check's.
        _updateHandoffHttp = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        _ = CheckForUpdatesAsync(manual: false, startupDelay: StartupCheckDelay);

        // First run: offer the start-with-Windows toggle, exactly once.
        if (_firstRunOffer.ShouldOffer)
        {
            var dialog = new FirstRunDialog(_firstRunOffer) { Owner = _mainWindow };
            dialog.ShowDialog();
            SyncStartWithWindowsMenuItem();
        }
    }

    // ---------- Deep-scan entry modes (ticket #24) ----------

    /// <summary>
    /// Collector mode: the app's own binary relaunched ELEVATED with the
    /// helper argument. No window, no tray, no monitoring - the collector owns
    /// the named ETW session and streams semantic write events to the app's
    /// pipe (it never touches the store). The process exits when the collector
    /// does: a shutdown result, the app-gone grace expiry, or a fatal start
    /// (e.g. elevation denied - the Enable flow's pipe wait reports that).
    /// </summary>
    private void RunCollectorMode(string[] args)
    {
        bool registerLogonTask = DeepScanEntryArgs.HasRegisterLogonTaskFlag(args);
        string exePath = Environment.ProcessPath ?? string.Empty;

        _ = Task.Run(async () =>
        {
            try
            {
                await new DeepScanCollector(exePath, registerLogonTask).RunAsync();
            }
            finally
            {
                // The collector exited: nothing left for this process to do.
                // Shutdown is explicit (ShutdownMode=OnExplicitShutdown) and
                // must run on the UI thread.
                _ = Dispatcher.BeginInvoke(new Action(Shutdown));
            }
        });
    }

    /// <summary>
    /// The headless verification hooks (ticket #24: "hardware verification
    /// may drive the mechanism directly"): the Enable/Disable flows without a
    /// UI. Enable launches the collector (one UAC), reports its result, and -
    /// when Enable succeeded - HOSTS the session: the client loop stays alive
    /// (the collector outlives app restarts; THIS process is the app side for
    /// the run) and the harness triggers Disable by creating the sentinel
    /// file. Disable drives the Disable flow against a possibly-running
    /// collector (within its grace window) and exits. No window, no tray, no
    /// monitoring.
    /// </summary>
    private void RunHeadlessDeepScanMode(string[] args, DeepScanEntryMode mode)
    {
        string? sentinelPath = DeepScanEntryArgs.TryGetDisableSentinelPath(args);

        _ = Task.Run(async () =>
        {
            try
            {
                if (mode == DeepScanEntryMode.Enable)
                {
                    await RunHeadlessEnableAsync(sentinelPath);
                }
                else
                {
                    await RunHeadlessDisableAsync(sentinelPath);
                }
            }
            catch (Exception ex)
            {
                // The hooks are verification tools: an unexpected failure is
                // reported, never a crash into the tray app.
                WriteHeadlessResult(sentinelPath, $"error: {ex.Message}");
            }
            finally
            {
                _ = Dispatcher.BeginInvoke(new Action(Shutdown));
            }
        });
    }

    /// <summary>
    /// The headless Enable flow: the real <see cref="DeepScanController.EnableAsync"/>
    /// (the UAC-cancel branch included), then - on success - the session host.
    /// A restart during verification (the config says enabled) skips the flow:
    /// reconnecting IS the flow, and the buffer continuity across the gap is
    /// what the harness checks.
    /// </summary>
    private async Task RunHeadlessEnableAsync(string? sentinelPath)
    {
        AppConfig appConfig = ConfigFile.Load();
        SqliteStore? store = TryOpenHeadlessStore(appConfig.Persistence);
        if (store is null)
        {
            WriteHeadlessResult(sentinelPath, "error: persistence unavailable - the verification host needs the store");
            return;
        }

        var controller = new DeepScanController(appConfig.Persistence, store, appConfig.DeepScan.Enabled);
        controller.Start();

        DeepScanEnableResult enableResult;
        if (controller.IsEnabled)
        {
            enableResult = new DeepScanEnableResult(
                DeepScanEnableOutcome.Enabled,
                "Deep scan was already enabled; this run hosts the reconnection.");
        }
        else
        {
            enableResult = await controller.EnableAsync();
        }

        WriteHeadlessResult(sentinelPath, $"enable: {enableResult.Outcome}: {enableResult.Detail}");

        if (enableResult.Outcome != DeepScanEnableOutcome.Enabled)
        {
            // Cancelled or failed: nothing changed, nothing to host.
            controller.Stop();
            store.Dispose();
            return;
        }

        await HostDeepScanSessionAsync(appConfig, controller, store, sentinelPath);
    }

    /// <summary>
    /// The headless Disable flow: the real <see cref="DeepScanController.DisableAsync"/>.
    /// The controller starts with the connection desired, so a collector still
    /// alive (the host was killed; the grace window covers it) accepts the
    /// shutdown - including the collector-directed task removal the non-
    /// elevated app may be denied.
    /// </summary>
    private async Task RunHeadlessDisableAsync(string? sentinelPath)
    {
        AppConfig appConfig = ConfigFile.Load();
        SqliteStore? store = TryOpenHeadlessStore(appConfig.Persistence);
        if (store is null)
        {
            WriteHeadlessResult(sentinelPath, "error: persistence unavailable - the Disable flow needs the store");
            return;
        }

        // The enable state is irrelevant to this run (Disable sets it false at
        // the end); what matters is the connection attempt to a live collector.
        var controller = new DeepScanController(appConfig.Persistence, store, initialEnabled: true);
        controller.Start();

        // Give a running collector a moment to accept the connection (the pipe
        // is single-instance: a still-alive host blocks it, and the flow then
        // falls back to the app's own schtasks /delete - reported honestly).
        for (int waited = 0; waited < 20 && !controller.IsCollectorConnected; waited++)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(250));
        }

        DeepScanDisableResult disableResult = await controller.DisableAsync();
        WriteHeadlessResult(sentinelPath, $"disable: {disableResult.Outcome}: {disableResult.Detail}");

        controller.Stop();
        store.Dispose();
    }

    /// <summary>
    /// The verification host loop: keep the client loop alive (the app side of
    /// the session), accelerate the flush cadence so rollup rows land inside
    /// the run (the real app flushes on its 10-minute interval - the harness
    /// cannot wait that long; the commit path is identical), run the Self-
    /// footprint meter (dogfooding: the collector's ingestion overhead rides
    /// THIS process's writes - Design A), and watch the disable sentinel: the
    /// harness triggers Disable by deleting (if present) then creating the
    /// file, and the host runs the real Disable flow.
    /// </summary>
    private async Task HostDeepScanSessionAsync(
        AppConfig appConfig, DeepScanController controller, SqliteStore store, string? sentinelPath)
    {
        SelfFootprintMeter meter = new(appConfig.Persistence, store);
        try
        {
            using var tick = new PeriodicTimer(TimeSpan.FromSeconds(1));
            int ticks = 0;

            // The sentinel's trigger state: absent at start = armed for the
            // first appearance. The host's own result writes keep the file
            // present; only a delete-then-create cycle re-triggers.
            bool sentinelArmed = sentinelPath is null || !File.Exists(sentinelPath);

            while (await tick.WaitForNextTickAsync())
            {
                ticks++;

                if (ticks % 30 == 0)
                {
                    controller.Flush();
                }

                if (ticks % 10 == 0)
                {
                    meter.Sample(DateTimeOffset.UtcNow);
                }

                if (sentinelPath is null)
                {
                    continue;
                }

                if (File.Exists(sentinelPath))
                {
                    if (sentinelArmed)
                    {
                        // The harness triggered Disable: run the real flow.
                        DeepScanDisableResult disableResult = await controller.DisableAsync();
                        WriteHeadlessResult(sentinelPath, $"disable: {disableResult.Outcome}: {disableResult.Detail}");
                        break;
                    }
                }
                else
                {
                    sentinelArmed = true; // gone: re-arm for the next appearance.
                }
            }
        }
        catch (Exception ex)
        {
            WriteHeadlessResult(sentinelPath, $"error: host loop failed: {ex.Message}");
        }
        finally
        {
            // Persist the day total, flush the pending rows, close the store -
            // in that order (each step writes; the store closes last).
            meter.Dispose();
            controller.Stop();
            store.Dispose();
        }
    }

    private static SqliteStore? TryOpenHeadlessStore(PersistenceConfig persistenceConfig)
    {
        try
        {
            return new SqliteStore(SqliteStore.GetDefaultDatabasePath(), persistenceConfig);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[ssd-watchdog] headless deep-scan: persistence unavailable: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// The headless hooks' result reporting: stdout (a harness redirecting the
    /// process output reads it) AND the sentinel file (the harness polls it for
    /// the flow's outcome). Never throws - a verification tool reports however
    /// it can.
    /// </summary>
    private static void WriteHeadlessResult(string? sentinelPath, string result)
    {
        try
        {
            Console.WriteLine($"[ssd-watchdog] {result}");
        }
        catch (Exception)
        {
            // No console (a bare GUI launch): the sentinel carries the result.
        }

        if (sentinelPath is null)
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(sentinelPath)!);
            File.WriteAllText(sentinelPath, result + Environment.NewLine);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[ssd-watchdog] headless deep-scan: could not write the sentinel '{sentinelPath}': {ex.Message}");
        }
    }

    private void StartMonitoring(AppConfig appConfig)
    {
        // Config (ticket #7): loaded ONCE in OnStartup (code-review finding
        // 11 - the file used to be read twice per start) and passed in; the
        // sections below are the whole app's runtime configuration.
        var monitoringConfig = appConfig.Monitoring;
        var detectionConfig = appConfig.Detection;

        _sampler = new WriteRateSampler();
        _idleDetector = new IdleSignalDetector(monitoringConfig);

        // Signature feed (ticket #4): curated JSON embedded in the app,
        // merged with the admin's on-disk overrides/extension point
        // (%LOCALAPPDATA%\SSD Watchdog\signatures - code-review finding 4).
        // It feeds the engine's matching, the exposure scan, and the artifact
        // watcher's locations.
        var signatureFeed = SignatureFeed.Load(SignatureFeed.DefaultOnDiskDirectory);

        // Exposure scan + artifact watching (ticket #4): background adapters
        // feeding the same observation batch as the write-rate sampler.
        var versionScanner = new InstalledVersionScanner(monitoringConfig);
        var artifactWatcher = new ArtifactWatcher(
            signatureFeed.Signatures.SelectMany(s => s.Artifacts),
            monitoringConfig);

        // Persistence (ticket #6): one SQLite database under
        // %LOCALAPPDATA%\SSD Watchdog - rollups, Self-footprint totals, and
        // the incident history. Optional: if the database cannot be opened,
        // history degrades to nothing and the watchdog keeps watching.
        var persistenceConfig = appConfig.Persistence;
        try
        {
            _sqliteStore = new SqliteStore(SqliteStore.GetDefaultDatabasePath(), persistenceConfig);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[ssd-watchdog] persistence unavailable, running without history: {ex.Message}");
            _sqliteStore = null;
        }

        // Incident lifecycle (ticket #7): the engine is the single incident
        // writer. The SQLite store backs it when the database is available
        // (episodes survive restarts); the in-process store holds this run's
        // lifecycle otherwise.
        IIncidentStore incidentStore = _sqliteStore is not null
            ? _sqliteStore
            : new InMemoryIncidentStore();

        var engine = new DetectionEngine(
            detectionConfig,
            SystemClock.Instance,
            signatureFeed.Signatures,
            incidentStore: incidentStore);
        _engine = engine;
        var toastSink = new AnomalyToastSink(detectionConfig);

        // The Advanced view's timeline names Signature-confirmed incidents
        // from the curated feed (ticket #8); a Signature missing from the
        // feed degrades gracefully to the generic title (ticket #7). The
        // wording templates live in the copy seam (code-review finding 10).
        MainWindow mainWindow = _mainWindow!; // OnStartup creates the window before StartMonitoring.
        var signaturesById = signatureFeed.Signatures.ToDictionary(s => s.Id, StringComparer.OrdinalIgnoreCase);
        mainWindow.SignatureNoteResolver = signatureId =>
            signatureId is not null && signaturesById.TryGetValue(signatureId, out var signature)
                ? SimpleViewCopy.SignatureNote(
                    signature.Confidence == SignatureConfidence.VendorConfirmed,
                    signature.Software)
                : null;

        // The timeline's dismiss action (ticket #8): the engine is the single
        // incident writer; dismissal is terminal, the episode stays as
        // history, and the timeline refreshes immediately.
        mainWindow.DismissIncident += incidentId =>
        {
            if (_engine?.Dismiss(incidentId) == true)
            {
                mainWindow.UpdateTimeline(_engine.IncidentTimeline());
            }
        };

        // The switched-off notice's Enable action (ticket #12's refinement):
        // the ONE elevated path in the app. A cancelled UAC prompt changes
        // nothing - no re-read, and never an automatic retry of the elevation.
        mainWindow.SmartEnableRequested += HandleSmartEnableRequested;

        // The update notice's Update action (ticket #28): the App owns the
        // handoff - winget upgrade, or download + verify + launch. The app
        // never patches itself; a verification failure falls back to the
        // release page, and nothing is ever retried automatically.
        mainWindow.UpdateActionRequested += HandleUpdateActionRequested;

        // The Deep-scan control (ticket #26): leaderboard-adjacent enable
        // control - the App owns the flows (the disclosed enable: one admin
        // prompt + the per-user sign-in task; the disable: stop + task
        // removal) and the state the control reads per projection (the
        // resolver pattern, the SmartEnableInProgress precedent).
        mainWindow.DeepScanToggleRequested += HandleDeepScanToggleRequested;
        mainWindow.DeepScanStateProvider = () =>
        {
            (bool busy, string? message) = _deepScanFlow.Snapshot();
            return _deepScanController is { } controller
                ? new DeepScanControlState(
                    controller.IsEnabled,
                    controller.IsCollectorConnected,
                    controller.IsDegraded,
                    busy,
                    message)
                : new DeepScanControlState(false, false, false, false, null);
        };

        // Allowlist path verification (ticket #7): resolves image paths only
        // for candidates matching a path-bearing allowlist entry; a no-op
        // when the allowlist is empty or name-only.
        var writeRateEnricher = new AllowlistPathEnricher(
            detectionConfig.Allowlist,
            new ProcessImagePathResolver());

        // Rollup recording + Self-footprint (ticket #6): the app's own writes
        // measured with the same counters it watches. Only available when the
        // database is up. The smart_hourly ingestion seam rides the same
        // recorder: OnSmartSampled below feeds the hourly SMART samples
        // through it (ticket #10), skipping silently when it is unavailable.
        if (_sqliteStore is not null)
        {
            _rollupRecorder = new RollupRecorder(persistenceConfig, _sqliteStore);
            _selfFootprintMeter = new SelfFootprintMeter(persistenceConfig, _sqliteStore);

            // Seed the engine's rolling 24 h budget window from the persisted
            // process-minute rollups so a mid-day restart continues the day's
            // figures (leaderboard + daily budget) instead of resetting them to
            // zero. Best-effort: a failing store degrades to a fresh window and
            // never breaks detection.
            var sinceMinuteUtc = DateTimeOffset.UtcNow.AddHours(-24).ToUnixTimeSeconds() / 60;
            try
            {
                engine.SeedBudgetChunks(
                    _sqliteStore.GetProcessMinutes(sinceMinuteUtc)
                        .Select(r => (r.ProcessName,
                                     DateTimeOffset.FromUnixTimeSeconds(r.MinuteUtc * 60),
                                     (double)r.WriteBytes))
                        .ToList());
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[ssd-watchdog] budget-window seed failed, starting fresh: {ex.Message}");
            }

            // Seed the engine's attribution window (ticket #25) from the
            // persisted file-level rollups - the same seed precedent as the
            // budget window above, through the same tuple seam: a mid-day
            // restart continues the figures (the daily-budget incident's
            // drive + top-files detail) instead of resetting them, and seeded
            // chunks age out at their true time. Best-effort: a failing store
            // degrades the detail to today's copy and never breaks detection.
            try
            {
                engine.FeedAttributionChunks(
                    _sqliteStore.GetFileMinutes(sinceMinuteUtc)
                        .Select(r => (r.ProcessName,
                                     DateTimeOffset.FromUnixTimeSeconds(r.MinuteUtc * 60),
                                     r.FilePath,
                                     r.Drive,
                                     r.WriteBytes))
                        .ToList());
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[ssd-watchdog] attribution-window seed failed, starting fresh: {ex.Message}");
            }
        }

        // Deep scan (ticket #24): the app-side orchestrator - the pipe client
        // to the elevated collector, feeding #23's aggregation seam through
        // the same store. The Self-footprint meter above measures THIS
        // process's writes, so the deep-scan ingestion overhead is included in
        // the footprint (dogfooding, Design A). The Advanced-view control
        // (ticket #26) reads this controller's state per projection and raises
        // its enable/disable clicks here. Start() reconnects when the config
        // says enabled - the collector may still be running from before the
        // restart (it outlives app restarts within its grace window).
        if (_sqliteStore is not null)
        {
            _deepScanController = new DeepScanController(
                persistenceConfig, _sqliteStore, appConfig.DeepScan.Enabled);
            _deepScanController.StateChanged += OnDeepScanStateChanged;

            // Ticket #25: the collector's committed attribution rows feed the
            // engine's attribution window through this wiring - the engine
            // stays Persistence-free (the rows arrive as plain tuples), and
            // the window never disagrees with the persisted history because
            // both see the same committed rows. The feed rides the commit
            // cadence (best-effort attribution, like the figures themselves).
            _deepScanController.RowsCommitted += rows =>
                engine.FeedAttributionChunks(
                    rows.Select(r => (r.ProcessName,
                                     DateTimeOffset.FromUnixTimeSeconds(r.MinuteUtc * 60),
                                     r.FilePath,
                                     r.Drive,
                                     r.WriteBytes))
                        .ToList());

            _deepScanController.Start();
        }

        _monitorLoop = new MonitorLoop(
            _sampler,
            _idleDetector,
            engine,
            monitoringConfig,
            toastSink,
            PublishResult,
            versionScanner,
            artifactWatcher,
            writeRateEnricher,
            _rollupRecorder,
            _selfFootprintMeter);
        _monitorLoop.Start();

        // SMART wear sampling (ticket #5): hourly, on its own background loop,
        // feeding the engine's wear seam and (ticket #10) the smart_hourly
        // rollup via OnSmartSampled. SMART failure degrades the wear line
        // only - the detection loop above is independent and never waits on it.
        _smartLoop = new SmartSamplingLoop(
            new SmartctlReader(),
            new VolumeDiskMap(),
            observations => OnSmartSampled(engine, observations),
            monitoringConfig.SmartSamplingInterval,
            monitoringConfig.SmartInitialSampleDelay);
        _smartLoop.Start();

        // The Enable action's in-progress state (ticket #12's refinement, the
        // spinner round): the user's hand-check saw the round trip go
        // "static" between the UAC approval and the refreshed line - "if
        // something was happening it should do like a loading spinner". The
        // click marks the device in progress SYNCHRONOUSLY (the spinner
        // takes the button's place straight away), the elevated launch runs
        // off-thread, and the state resolves with the launch result, the
        // single post-enable re-read, or the absolute timeout - never
        // forever. Both views read the state through the resolvers below.
        SmartSamplingLoop smartLoop = _smartLoop; // just constructed; the flow's seam reads it per click.
        _smartEnableCoordinator = new SmartEnableCoordinator(
            scheduleRefresh: (device, typeHint) => smartLoop.SchedulePostEnableRefresh(device, typeHint));
        _smartEnableCoordinator.InProgressChanged += _ => ReprojectSmartEnableState();
        mainWindow.SmartEnableInProgress = device => _smartEnableCoordinator?.IsInProgress(device) ?? false;
    }

    /// <summary>
    /// The Enable in-progress state changed (ticket #12's refinement, the
    /// spinner round): re-project the last snapshot so the spinner - or its
    /// revert to the notice + button - shows straight away. The change may
    /// come from any thread (the click, the flow, the publish); the
    /// projection is UI-thread-owned, like every other update here.
    /// </summary>
    private void ReprojectSmartEnableState()
    {
        var window = _mainWindow;
        if (window is null)
        {
            return;
        }

        try
        {
            window.Dispatcher.BeginInvoke(() => window.ReprojectLastSnapshot());
        }
        catch (Exception ex)
        {
            // Shutdown noise: the dispatcher is gone with the app (the user
            // can exit while an enable flow is still pending); the
            // in-progress state dies with it - nothing left to re-project.
            Debug.WriteLine($"[ssd-watchdog] smart enable re-project skipped: {ex.Message}");
        }
    }

    /// <summary>
    /// One hourly SMART cycle (ticket #5's loop output): feed the engine's
    /// wear seam, then record the fleet's samples into smart_hourly
    /// (ticket #10). Persistence is best-effort - when the store is not
    /// available the samples are skipped silently, and a failing store never
    /// throws into the sampling loop (the degradation contract). Unknown
    /// values stay null, never zero; unmapped devices get no row (no
    /// drive-letter key - see <see cref="SmartHourlySample.FromObservation"/>).
    /// </summary>
    private void OnSmartSampled(DetectionEngine engine, IReadOnlyList<SmartWearObservation> observations)
    {
        engine.FeedSmartWear(observations);

        // Ticket #12's refinement, the spinner round: every published fleet
        // settles the Enable in-progress state - a device that was Enabling
        // and now reads readable has its notice->data transition under way
        // (the spinner's job is done). The settle is SILENT: the line
        // refreshes with this fleet's next projection, and re-projecting at
        // the settle would flash the stale fleet's notice + button back.
        _smartEnableCoordinator?.ObservePublish(observations);

        var recorder = _rollupRecorder;
        if (recorder is null)
        {
            return;
        }

        var sampledAtUtc = DateTimeOffset.UtcNow;
        foreach (var observation in observations)
        {
            try
            {
                if (SmartHourlySample.FromObservation(observation, sampledAtUtc) is { } sample)
                {
                    recorder.RecordSmartHourly(sample);
                }
            }
            catch (Exception ex)
            {
                // Persistence degrades; the watchdog keeps watching.
                Debug.WriteLine($"[ssd-watchdog] smart_hourly record failure: {ex.Message}");
            }
        }
    }

    /// <summary>
    /// One Enable click (ticket #12's refinement): the ONLY path in the app
    /// that elevates or runs smartctl -s. The coordinator owns the
    /// in-progress state + the flow (ticket #12's refinement, the spinner
    /// round): the click marks the device in progress SYNCHRONOUSLY (the
    /// spinner takes the button's place straight away), the elevated launch
    /// runs off the UI thread (the UAC prompt is modal and the dispatcher
    /// must stay responsive), and the single post-enable re-read is
    /// scheduled ONLY when the launch actually happened. A cancelled prompt
    /// (Win32 ERROR_CANCELLED), or any failed launch, changes nothing: the
    /// state reverts straight away, no re-read is scheduled, and the
    /// elevation is never retried automatically.
    /// </summary>
    private void HandleSmartEnableRequested(SmartEnableRequest request)
    {
        if (_smartEnableCoordinator is { } coordinator)
        {
            _ = coordinator.HandleEnableRequested(request);
        }
        else
        {
            // Unreachable in practice (the coordinator is wired with the
            // monitoring stack, before any click can land); a click that
            // arrives before it exists simply does nothing.
            Debug.WriteLine("[ssd-watchdog] Enable requested before the coordinator was wired; click ignored.");
        }
    }

    /// <summary>
    /// The Deep-scan state changed (ticket #24): connected/enabled/degraded
    /// transitions from the controller's connection loop (any thread).
    /// </summary>
    private void OnDeepScanStateChanged()
    {
        DeepScanController? controller = _deepScanController;
        if (controller is null)
        {
            return;
        }

        Debug.WriteLine(
            $"[ssd-watchdog] deep-scan state: enabled={controller.IsEnabled}, " +
            $"connected={controller.IsCollectorConnected}, degraded={controller.IsDegraded}.");

        // Ticket #26: the Advanced view's control reads this state per
        // projection; re-project when the observed tuple ACTUALLY changed -
        // the reconnect loop re-fires the event every few seconds while the
        // collector is absent, and only a real transition moves the UI.
        (bool enabled, bool connected, bool degraded) observed =
            (controller.IsEnabled, controller.IsCollectorConnected, controller.IsDegraded);
        if (_deepScanFlow.ObserveChanged(observed))
        {
            ReprojectDeepScanState();
        }
    }

    /// <summary>
    /// One click on the Deep-scan control (ticket #26): the App owns the
    /// flows. Enable drives the disclosed lifecycle (one admin prompt + the
    /// per-user sign-in task); Disable stops the collector and removes the
    /// task. The elevated launch blocks on the UAC prompt, so the flow runs
    /// OFF the UI thread (the SmartEnableCoordinator precedent); the click
    /// marks the control busy synchronously and the line carries the wait
    /// state until the flow resolves.
    /// </summary>
    private void HandleDeepScanToggleRequested(object? sender, EventArgs e)
    {
        DeepScanController? controller = _deepScanController;
        if (controller is null || _deepScanFlow.IsBusy)
        {
            return;
        }

        _ = controller.IsEnabled
            ? RunDeepScanDisableAsync(controller)
            : RunDeepScanEnableAsync(controller);
    }

    private async Task RunDeepScanEnableAsync(DeepScanController controller)
    {
        _deepScanFlow.BeginFlow(AdvancedViewCopy.DeepScanAwaitingPromptStatus);
        ReprojectDeepScanState();

        // The defensive default: the failed outcome, whatever happens (the
        // flow classifies its own failures; the line stays honest - never a
        // stranded busy state).
        string? outcome = AdvancedViewCopy.DeepScanFailedStatus;
        try
        {
            DeepScanEnableResult result = await Task.Run(() => controller.EnableAsync());
            outcome = result.Outcome switch
            {
                // Enabled: the state speaks for itself (the on-status line);
                // cancelled/failed: the honest, plain-language outcome - the
                // elevation is NEVER retried automatically.
                DeepScanEnableOutcome.Enabled => null,
                DeepScanEnableOutcome.Cancelled => AdvancedViewCopy.DeepScanCancelledStatus,
                _ => AdvancedViewCopy.DeepScanFailedStatus,
            };
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[ssd-watchdog] deep-scan enable flow failed: {ex.Message}");
        }
        finally
        {
            _deepScanFlow.EndFlow(outcome);
            ReprojectDeepScanState();
        }
    }

    private async Task RunDeepScanDisableAsync(DeepScanController controller)
    {
        _deepScanFlow.BeginFlow(AdvancedViewCopy.DeepScanTurningOffStatus);
        ReprojectDeepScanState();

        // The defensive default: the disable-failed outcome, whatever happens.
        string? outcome = AdvancedViewCopy.DeepScanDisableFailedStatus;
        try
        {
            DeepScanDisableResult result = await Task.Run(() => controller.DisableAsync());
            outcome = result.Outcome == DeepScanDisableOutcome.Disabled
                ? null // the off-state disclosure speaks for itself
                : AdvancedViewCopy.DeepScanDisableFailedStatus;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[ssd-watchdog] deep-scan disable flow failed: {ex.Message}");
        }
        finally
        {
            _deepScanFlow.EndFlow(outcome);
            ReprojectDeepScanState();
        }
    }

    /// <summary>
    /// Re-projects the last snapshot so the Deep-scan control shows its new
    /// state straight away (the user just clicked, or the controller's state
    /// transitioned). The change may come from any thread; the projection is
    /// UI-thread-owned, like every other update here.
    /// </summary>
    private void ReprojectDeepScanState()
    {
        var window = _mainWindow;
        if (window is null)
        {
            return;
        }

        try
        {
            window.Dispatcher.BeginInvoke(() => window.ReprojectLastSnapshot());
        }
        catch (Exception ex)
        {
            // Shutdown noise: the dispatcher is gone with the app - nothing
            // left to re-project.
            Debug.WriteLine($"[ssd-watchdog] deep-scan re-project skipped: {ex.Message}");
        }
    }

    /// <summary>
    /// Detection results arrive on the monitor loop's background thread; the
    /// views update on the UI thread. The snapshot carries everything both
    /// tiers need (ticket #8): the result, the tick's live write rates, the
    /// leaderboard projection, the incident timeline, the per-drive day
    /// history, and the Self-footprint figures. The Self-footprint total is
    /// null while the meter is not measuring yet (the footer then hides
    /// itself rather than show a fake zero).
    /// </summary>
    private void PublishResult(DetectionResult result, LiveWritesSnapshot live)
    {
        var window = _mainWindow;
        var sampler = _sampler;
        var engine = _engine;
        if (window is null || sampler is null || engine is null)
        {
            return;
        }

        // Built on the monitor thread: every surface read here is locked or
        // monitor-thread-owned (engine lifecycle gate, store gate, budget
        // accumulation). The immutable snapshot crosses to the UI thread.
        var snapshot = new UiSnapshot(
            result,
            sampler.DriveSignalHealthy,
            _selfFootprintMeter?.TodayBytes,
            live,
            engine.ProcessWriteTotals(),
            engine.IncidentTimeline(),
            engine.ProcessAttributions(),
            _sqliteStore?.GetDriveDayHistory(DriveDayHistoryDays) ?? [],
            _sqliteStore?.GetSelfFootprintHistory() ?? [],
            engine.DeviceWearReports);

        window.Dispatcher.BeginInvoke(() =>
        {
            window.UpdateFromResult(snapshot);
            UpdateTrayQuickStatus(result);
        });
    }

    /// <summary>
    /// The tray's quick status (code-review finding 6): tooltip + icon follow
    /// the live verdict - red disc for a signature-confirmed problem, amber
    /// disc for excessive writing or an early warning, green check when all is
    /// clear. The words come from the tested copy seam (SimpleViewCopy); the
    /// all-clear tooltip set in OnStartup is replaced by the first tick.
    /// </summary>
    private void UpdateTrayQuickStatus(DetectionResult result)
    {
        var tray = _trayIcon;
        if (tray is null)
        {
            return;
        }

        var status = SimpleViewCopy.ClassifyTrayStatus(
            result.DriveStatuses.Select(s => s.State).ToList(),
            result.Exposures.Count);

        var iconKey = status switch
        {
            SimpleViewCopy.TrayStatus.KnownProblem => "TrayIconKnownProblemImage",
            SimpleViewCopy.TrayStatus.WritingTooMuch => "TrayIconWarningImage",
            SimpleViewCopy.TrayStatus.EarlyWarning => "TrayIconWarningImage",
            _ => "TrayIconImage",
        };

        var affectedDrives = result.DriveStatuses
            .Where(s => s.State != DriveState.Healthy)
            .Select(s => s.Drive)
            .ToList();

        tray.ToolTipText = SimpleViewPlaceholder.BrandName + " - " + SimpleViewCopy.TrayTooltip(status, affectedDrives);
        tray.IconSource = (DrawingImage)FindResource(iconKey);
    }

    private ContextMenu BuildTrayMenu()
    {
        var openItem = new MenuItem { Header = "Open SSD Watchdog" };
        openItem.Click += (_, _) => ShowMainWindow();

        _startWithWindowsMenuItem = new MenuItem
        {
            Header = "Start with Windows",
            IsCheckable = true,
            IsChecked = _startWithWindows.IsEnabled,
        };
        // Checkable items flip IsChecked before Click fires, so the handler
        // simply persists whatever the item now shows.
        _startWithWindowsMenuItem.Click += (_, _) =>
            _startWithWindows.SetEnabled(_startWithWindowsMenuItem.IsChecked);

        var checkForUpdatesItem = new MenuItem { Header = "Check for updates" };
        checkForUpdatesItem.Click += (_, _) =>
        {
            // Bring the window up so the result of an explicit check is visible.
            ShowMainWindow();
            _ = CheckForUpdatesAsync(manual: true);
        };

        var exitItem = new MenuItem { Header = "Exit" };
        exitItem.Click += (_, _) => ExitApp();

        var menu = new ContextMenu();
        menu.Items.Add(openItem);
        menu.Items.Add(_startWithWindowsMenuItem);
        menu.Items.Add(checkForUpdatesItem);
        menu.Items.Add(new Separator());
        menu.Items.Add(exitItem);
        return menu;
    }

    private void SyncStartWithWindowsMenuItem()
    {
        if (_startWithWindowsMenuItem is not null)
        {
            _startWithWindowsMenuItem.IsChecked = _startWithWindows.IsEnabled;
        }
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

    /// <summary>
    /// One release-check cycle: fetch the latest release, compare, and show the
    /// notice only when there is something to say. Everything else - rate
    /// limits, offline, no releases yet, already up to date on a startup check -
    /// stays silent (spec: a notice, never a nag, never an error, never a patch).
    /// Ticket #28: when there IS an update, a read-only winget probe decides
    /// which action the notice offers (pure <see cref="UpdateActionSelector"/>).
    /// </summary>
    private async Task CheckForUpdatesAsync(bool manual, TimeSpan? startupDelay = null)
    {
        if (_updateCheckInFlight || _releaseFeed is null)
        {
            return;
        }

        _updateCheckInFlight = true;
        try
        {
            if (startupDelay is { } delay)
            {
                await Task.Delay(delay, _shutdownCts.Token);
            }

            var check = await ReleaseChecker.CheckAsync(_releaseFeed, AppVersion, _shutdownCts.Token);
            if (_shutdownCts.IsCancellationRequested)
            {
                return;
            }

            // Ticket #28: the action probe runs only when there IS an update
            // to offer - an offline or up-to-date check never touches winget.
            UpdateActionKind? action = null;
            if (check.Outcome == UpdateCheckOutcome.UpdateAvailable)
            {
                var presence = await WingetUpdater.DetectPresenceAsync(_shutdownCts.Token);
                if (_shutdownCts.IsCancellationRequested)
                {
                    return;
                }

                action = UpdateActionSelector.Select(check.Outcome, presence);
            }

            var window = _mainWindow;
            if (window is not null && !window.Dispatcher.HasShutdownFinished)
            {
                _ = window.Dispatcher.BeginInvoke(() => ShowUpdateCheckResult(check, manual, action));
            }
        }
        catch (OperationCanceledException)
        {
            // App shutting down mid-check: silence, like every other non-answer.
        }
        finally
        {
            _updateCheckInFlight = false;
        }
    }

    private void ShowUpdateCheckResult(UpdateCheck check, bool manual, UpdateActionKind? action)
    {
        switch (check.Outcome)
        {
            case UpdateCheckOutcome.UpdateAvailable:
                _pendingUpdateCheck = check;
                _mainWindow?.ShowUpdateNotice(check.LatestVersion, check.ReleaseUrl, action);
                break;

            case UpdateCheckOutcome.UpToDate when manual:
                _pendingUpdateCheck = null;
                _mainWindow?.ShowUpToDateNotice();
                break;

            // UpToDate on a startup check, and every Unavailable: stay silent.
        }
    }

    /// <summary>
    /// Ticket #28: the notice's [Update] button raised the pure selector's
    /// action. The winget handoff runs in a visible console window - the user
    /// watches it; anything but a clean launch degrades to the download path
    /// (winget may have vanished since the probe). The download path verifies
    /// against the published sums before it launches; the app never patches
    /// itself and never retries a cancelled or failed handoff automatically.
    /// </summary>
    private void HandleUpdateActionRequested(UpdateActionKind action)
    {
        if (_pendingUpdateCheck is not { } check || check.TagName is null || check.LatestVersion is null)
        {
            // No notice on the table: nothing to hand off.
            return;
        }

        if (action == UpdateActionKind.WingetUpgrade &&
            WingetUpdater.LaunchUpgrade() == HandoffLaunchOutcome.Launched)
        {
            return;
        }

        _ = RunDownloadHandoffAsync(check);
    }

    /// <summary>
    /// Ticket #28's download handoff: say "downloading", download + verify
    /// (adapters, manual-verified only), then launch the verified installer -
    /// or fall back to the release page with honest copy. Any non-verified
    /// outcome is the fallback; never a blind launch.
    /// </summary>
    private async Task RunDownloadHandoffAsync(UpdateCheck check)
    {
        if (_updateHandoffHttp is null || check.TagName is null || check.LatestVersion is null)
        {
            return;
        }

        _mainWindow?.ShowUpdateDownloading(check.LatestVersion);
        try
        {
            var result = await UpdateHandoff.DownloadAndVerifyAsync(
                check.TagName, check.LatestVersion, _updateHandoffHttp, _shutdownCts.Token);

            if (_shutdownCts.IsCancellationRequested)
            {
                return; // app shutting down: silence, like every other non-answer
            }

            if (result.Outcome == InstallerHandoffOutcome.Verified && result.InstallerPath is not null)
            {
                // Launched: the user-confirmed installer takes over (SmartScreen/
                // UAC are theirs). Cancelled or failed: nothing changed. Either
                // way the notice returns to the plain "available" state - the
                // user may retry by clicking; the app never retries itself.
                UpdateHandoff.LaunchInstaller(result.InstallerPath);
                _mainWindow?.RestoreUpdateNotice();
                return;
            }

            // Not verified (or not downloadable): the v1 fallback - open the
            // release page and say so.
            _mainWindow?.ShowUpdateVerificationFailed();
            OpenReleasePage(check.ReleaseUrl);
        }
        catch (OperationCanceledException)
        {
            // App shutting down mid-handoff: silence.
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[ssd-watchdog] update handoff failed: {ex.Message}");
            _mainWindow?.ShowUpdateVerificationFailed();
            OpenReleasePage(check.ReleaseUrl);
        }
    }

    private static void OpenReleasePage(string? releaseUrl)
    {
        if (!string.IsNullOrEmpty(releaseUrl))
        {
            Process.Start(new ProcessStartInfo(releaseUrl) { UseShellExecute = true });
        }
    }

    private void ExitApp()
    {
        DisposeMonitoring();

        if (_mainWindow is not null)
        {
            _mainWindow.RequestExit();
        }

        _trayIcon?.Dispose();
        _trayIcon = null;
        Shutdown();
    }

    private void DisposeMonitoring()
    {
        // Stop sampling before tearing the adapters down.
        _monitorLoop?.Dispose();
        _monitorLoop = null;
        _smartLoop?.Dispose();
        _smartLoop = null;
        _idleDetector?.Dispose();
        _idleDetector = null;
        _sampler?.Dispose();
        _sampler = null;

        // Ticket #6: flush pending rollup rows and the Self-footprint total
        // before closing the database (history survives the restart). The
        // incident store rides along (same object as the rollup store).
        _rollupRecorder?.FlushPending(DateTimeOffset.UtcNow);
        _rollupRecorder = null;

        // Deep scan (ticket #24): flush the pending attribution rows and stop
        // the connection loop BEFORE the store closes. Exiting the app is NOT
        // turning Deep scan off: the collector outlives the app within its
        // grace window (the app reconnects on the next start).
        _deepScanController?.Stop();
        _deepScanController = null;

        _selfFootprintMeter?.Dispose();
        _selfFootprintMeter = null;
        _sqliteStore?.Dispose();
        _sqliteStore = null;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        DisposeMonitoring();
        _shutdownCts.Cancel();
        _shutdownCts.Dispose();
        _trayIcon?.Dispose();
        _trayIcon = null;
        base.OnExit(e);
    }

    /// <summary>
    /// The Deep-scan control's flow state (code-review finding - the data
    /// clump): the busy flag + the last flow's plain-language message (the
    /// control's status line; set by the flows, read by the projection on the
    /// UI thread) + the last observed controller tuple (the reconnect loop
    /// re-fires StateChanged every few seconds while the collector is absent,
    /// and only a REAL transition re-projects the UI) - they travel together
    /// through the flows and the resolver, so they live in ONE small state
    /// object (the DeepScanControlState precedent for the projection's input;
    /// this is the App's mutable companion).
    ///
    /// One gate, because the writers span threads: the flows resolve on the
    /// UI thread's continuations, while the observed tuple updates on the
    /// controller's threads (the connection loop, the Enable/Disable flows) -
    /// the SmartEnableCoordinator's gated-state precedent. The three pieces
    /// are only ever read/written as a whole through these methods.
    /// </summary>
    private sealed class DeepScanFlowState
    {
        private readonly object _gate = new();
        private bool _busy;
        private string? _message;
        private (bool Enabled, bool Connected, bool Degraded)? _lastObserved;

        /// <summary>The click's guard: is a flow in flight.</summary>
        public bool IsBusy
        {
            get { lock (_gate) { return _busy; } }
        }

        /// <summary>The resolver's read: the busy flag + the last flow's
        /// message, as one consistent snapshot.</summary>
        public (bool Busy, string? Message) Snapshot()
        {
            lock (_gate)
            {
                return (_busy, _message);
            }
        }

        /// <summary>A flow starts: busy + the wait-state message.</summary>
        public void BeginFlow(string waitMessage)
        {
            lock (_gate)
            {
                _busy = true;
                _message = waitMessage;
            }
        }

        /// <summary>A flow resolves: not busy + the outcome message (null =
        /// the state speaks for itself).</summary>
        public void EndFlow(string? outcomeMessage)
        {
            lock (_gate)
            {
                _busy = false;
                _message = outcomeMessage;
            }
        }

        /// <summary>The controller's state changed: true when the observed
        /// tuple ACTUALLY changed (the caller re-projects then; an unchanged
        /// tuple is the reconnect loop's idle re-fire and moves nothing).</summary>
        public bool ObserveChanged((bool Enabled, bool Connected, bool Degraded) observed)
        {
            lock (_gate)
            {
                if (_lastObserved == observed)
                {
                    return false;
                }

                _lastObserved = observed;
                return true;
            }
        }
    }
}