using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using SsdWatchdog.Detection;
using SsdWatchdog.Monitoring;
using SsdWatchdog.Persistence;
using SsdWatchdog.Signatures;
using SsdWatchdog.Smart;

namespace SsdWatchdog;

/// <summary>
/// The Advanced view's data (ticket #8): presentation-only view-models and
/// the pure factory that projects one <see cref="UiSnapshot"/> onto them.
/// All detection logic stays in the Detection Engine; all words and figures
/// come from the tested copy seam (<see cref="AdvancedViewCopy"/>). The A1
/// dashboard's geometry constants (ring size/stroke, sparkline box) mirror
/// the prototype/ui-variations design source.
/// </summary>
public sealed class AdvancedViewData
{
    // ---------- A1 ring geometry (prototype va1Ring: size 58, stroke 7) ----------

    /// <summary>Ellipse layout size: the stroke is centred on the path, so 58 - 7 = 51.</summary>
    public const double RingEllipseSize = 58 - 7;

    /// <summary>Ring stroke thickness (px).</summary>
    public const double RingStroke = 7;

    /// <summary>The path radius: (58 - 7) / 2.</summary>
    private const double RingPathRadius = (58 - RingStroke) / 2;

    /// <summary>
    /// The full circumference in WPF StrokeDashArray units. GOTCHA: WPF dash
    /// values are multiples of the pen thickness, not user units - the SVG's
    /// 160.2 user units / 7 = ~22.89 dash-units. Getting this wrong is the
    /// classic "ring shows the wrong fraction" bug.
    /// </summary>
    private const double RingDashCircumference = 2 * Math.PI * RingPathRadius / RingStroke;

    /// <summary>Decimal terabyte (10^12 bytes) - the drive figures' unit.</summary>
    private const double TbBytes = 1_000_000_000_000;

    /// <summary>Decimal gigabyte (10^9 bytes) - the leaderboard's unit.</summary>
    private const double GbBytes = 1_000_000_000;

    /// <summary>How many leaderboard rows the dashboard shows.</summary>
    private const int MaxWriterRows = 8;

    /// <summary>How many days of drive history feed the sparkline (today included).</summary>
    private const int SparklineDays = 7;

    /// <summary>This app's process name (PDH instance form), for the Self-footprint chip.</summary>
    private static readonly string SelfProcessName = Normalize(Process.GetCurrentProcess().ProcessName);

    // ---------- the aggregate ----------

    public IReadOnlyList<LiveWriterViewModel> LiveWriters { get; init; } = [];

    public string LiveTotalText { get; init; } = string.Empty;

    public IReadOnlyList<DriveCardViewModel> DriveCards { get; init; } = [];

    /// <summary>
    /// The named-devices cards (code-review finding 7): per-device wear for
    /// devices NO drive letter maps to - the devices the drive cards above
    /// cannot cover (recovery-only disks, unresolved mappings). Empty on a
    /// fully mapped PC: the section then simply does not show.
    /// </summary>
    public IReadOnlyList<NamedDeviceCardViewModel> NamedDevices { get; init; } = [];

    public IReadOnlyList<WriterRowViewModel> Writers { get; init; } = [];

    /// <summary>
    /// The documented leaderboard bar scale (GB/day): the top writer's figure
    /// with a 1 GB/day floor, so a row whose label rounds to 0.0 never paints
    /// a full-width bar (hand-check round 1). The card's scale note states it.
    /// </summary>
    public double LeaderboardScaleGbPerDay { get; init; } =
        AdvancedViewCopy.LeaderboardScaleFloorGbPerDay;

    public IReadOnlyList<IncidentRowViewModel> Incidents { get; init; } = [];

    public IReadOnlyList<AdvancedExposureRowViewModel> Exposures { get; init; } = [];

    public SelfFootprintViewModel SelfFootprint { get; init; } = new();

    /// <summary>
    /// Projects one snapshot onto the dashboard. <paramref name="softwareNoteFor"/>
    /// resolves a Signature id to its plain-language note (e.g. "known NVIDIA
    /// graphics driver bug") for the timeline's Signature titles; null when the
    /// feed no longer carries the Signature (graceful degradation, ticket #7).
    /// <paramref name="smartEnableInProgress"/> resolves whether one device's
    /// Enable action is in progress (ticket #12's refinement, the spinner
    /// round): the switched-off cards swap the [Enable] button for the
    /// spinner while it is true; null = never in progress.
    /// <paramref name="attributionDegraded"/> (ticket #26): whether the loss
    /// signal is dropping events right now - the timeline rows' standing
    /// best-effort note switches to its degraded variant.
    /// </summary>
    public static AdvancedViewData Build(
        UiSnapshot snapshot,
        Func<string?, string?> softwareNoteFor,
        Func<string, bool>? smartEnableInProgress = null,
        bool attributionDegraded = false)
    {
        double leaderboardScale = ComputeLeaderboardScale(snapshot);

        return new()
        {
            LiveWriters = BuildLiveWriters(snapshot),
            LiveTotalText = BuildLiveTotalText(snapshot.Live),
            DriveCards = BuildDriveCards(snapshot, smartEnableInProgress),
            NamedDevices = BuildNamedDevices(snapshot, smartEnableInProgress),
            Writers = BuildWriters(snapshot, leaderboardScale),
            LeaderboardScaleGbPerDay = leaderboardScale,
            Incidents = BuildTimeline(snapshot.Timeline, softwareNoteFor, snapshot.Attribution, attributionDegraded),
            Exposures = BuildExposures(snapshot.Result.Exposures),
            SelfFootprint = BuildSelfFootprint(snapshot),
        };
    }

    /// <summary>
    /// The leaderboard's documented bar scale for this snapshot: the top
    /// writer's GB/day (over the shown rows), floored at
    /// <see cref="AdvancedViewCopy.LeaderboardScaleFloorGbPerDay"/>.
    /// </summary>
    private static double ComputeLeaderboardScale(UiSnapshot snapshot)
    {
        var totals = snapshot.ProcessTotals.Take(MaxWriterRows).ToList();
        return AdvancedViewCopy.LeaderboardScaleGbPerDay(
            totals.Count > 0 ? totals.Max(t => t.WriteBytes) / GbBytes : 0);
    }

    /// <summary>
    /// The incident timeline rows (newest first - the engine's ordering), also
    /// used for the immediate refresh after a dismissal.
    /// <paramref name="attribution"/> (ticket #25): the engine's attribution
    /// projection - a daily-budget episode whose subject carries window data
    /// gains the top volumes + top files detail lines; no data (deep scan off,
    /// nothing in the window, or a non-budget episode) keeps today's
    /// rendering. <paramref name="degraded"/> (ticket #26): whether the loss
    /// signal is dropping events right now - a row carrying file figures
    /// rides the standing best-effort note, in its degraded variant when the
    /// signal shows loss.
    /// </summary>
    public static IReadOnlyList<IncidentRowViewModel> BuildTimeline(
        IReadOnlyList<IncidentEpisode> timeline,
        Func<string?, string?> softwareNoteFor,
        IReadOnlyList<ProcessAttribution>? attribution = null,
        bool degraded = false) =>
        timeline
            .Select(episode =>
            {
                // Ticket #25: the budget incident's detail looks its process's
                // attribution up by the episode's subject. Ticket #26's join
                // fix: the subject carries the PDH instance form ("OpenCode#3")
                // while the attribution window's keys are the collector's base
                // names ("opencode") - the known join limitation #25 handed
                // over - so the subject is normalised (instance suffix + .exe,
                // like FindAttributionForWriter) before the case-insensitive
                // compare. Other kinds never enrich.
                ProcessAttribution? budgetAttribution =
                    episode.Kind == IncidentKind.DailyBudgetExceeded && attribution is not null
                        ? FindAttributionForWriter(attribution, episode.Subject)
                        : null;

                // Ticket #25's detail lines (null = no data = the row keeps
                // today's rendering).
                string? volumeDetail = AdvancedViewCopy.BudgetVolumeDetail(budgetAttribution);
                string? fileDetail = AdvancedViewCopy.BudgetFileDetail(budgetAttribution);

                return new IncidentRowViewModel
                {
                    IncidentId = episode.IncidentId,
                    TimeText = AdvancedViewCopy.FormatTimelineTime(episode.OpenedUtc),
                    DriveText = episode.Drive,
                    MetaPrefix = episode.Drive is { } drive
                        ? $"{AdvancedViewCopy.FormatTimelineTime(episode.OpenedUtc)} · drive {drive}"
                        : AdvancedViewCopy.FormatTimelineTime(episode.OpenedUtc),
                    KindText = AdvancedViewCopy.IncidentKindText(episode.Kind),
                    KindIsSignature = episode.Kind == IncidentKind.SignatureMatch,
                    SeverityWord = AdvancedViewCopy.IncidentSeverityWord(episode.Severity, episode.IsOpen),
                    SeverityBrushKey = SeverityBrushKey(episode),
                    DotBrushKey = SeverityBrushKey(episode),
                    Title = AdvancedViewCopy.IncidentTitle(episode, softwareNoteFor(episode.SignatureId)),
                    Body = AdvancedViewCopy.IncidentBody(episode),
                    VolumeDetail = volumeDetail,
                    FileDetail = fileDetail,
                    // Ticket #26: the standing best-effort note rides wherever
                    // file figures show (user story 12); the loss signal
                    // switches its wording (user story 13).
                    BestEffortNote = volumeDetail is not null || fileDetail is not null
                        ? AdvancedViewCopy.BestEffortNoteFor(degraded)
                        : null,
                    LifecycleLine = AdvancedViewCopy.IncidentLifecycleLine(episode, AdvancedViewCopy.FormatTimelineTime),
                    IsOpen = episode.IsOpen,
                };
            })
            .ToList();

    // ---------- Deep-scan control (ticket #26) ----------

    /// <summary>
    /// Projects the control's state onto its view model: which button shows
    /// (Enable while off, Disable while on, neither while a flow is in
    /// flight), the status line (the flow's message, else the state's
    /// honest status), and the degraded chip (the loss signal's, only while
    /// enabled - the signal only exists while attribution runs).
    /// </summary>
    public static DeepScanControlViewModel BuildDeepScanControl(DeepScanControlState state)
    {
        string status = state.Message
            ?? (state.IsBusy
                ? AdvancedViewCopy.DeepScanBusyFallbackStatus
                : !state.IsEnabled
                    ? AdvancedViewCopy.DeepScanOffDisclosure
                    : state.IsConnected
                        ? AdvancedViewCopy.DeepScanOnStatus
                        : AdvancedViewCopy.DeepScanOnNotRunningStatus);

        return new DeepScanControlViewModel
        {
            HeadingText = AdvancedViewCopy.DeepScanHeading,
            StatusText = status,
            ShowEnableButton = !state.IsEnabled && !state.IsBusy,
            ShowDisableButton = state.IsEnabled && !state.IsBusy,
            ShowDegradedChip = state.IsDegraded && state.IsEnabled,
            DegradedChipText = AdvancedViewCopy.ChipAttributionDegraded,
            DegradedChipUiaName = AdvancedViewCopy.ChipAttributionDegradedUiaName,
            EnableButtonLabel = AdvancedViewCopy.DeepScanEnableButtonLabel,
            EnableButtonUiaName = AdvancedViewCopy.DeepScanEnableUiaName,
            DisableButtonLabel = AdvancedViewCopy.DeepScanDisableButtonLabel,
            DisableButtonUiaName = AdvancedViewCopy.DeepScanDisableUiaName,
        };
    }

    // ---------- writer drill-down (ticket #26) ----------

    /// <summary>
    /// Finds the attribution projection for one leaderboard row (ticket
    /// #26's drill-down join). The rows carry the PDH instance name
    /// ("chrome#23"); the attribution window's keys are the collector's
    /// base process names ("chrome", lowercased). The join therefore
    /// normalises the row name first (the "#N" instance suffix and the
    /// ".exe" - SignatureMatcher.NormalizeProcessName) and compares
    /// case-insensitively, like every other process-name join in the app.
    ///
    /// KNOWN LIMITATION (handed over by #25, unfixable in this ticket's
    /// scope): several instances of one family ("chrome#1", "chrome#23")
    /// resolve to the SAME family-wide attribution figures - per-instance
    /// splitting would need the collector's pid-to-instance mapping, which
    /// is the collector's territory (#24/#25), not the view's. The coping
    /// is honest: every row of a family shows the family's file detail.
    /// </summary>
    public static ProcessAttribution? FindAttributionForWriter(
        IReadOnlyList<ProcessAttribution> attributions,
        string writerName)
    {
        string normalized = SignatureMatcher.NormalizeProcessName(writerName);
        return attributions.FirstOrDefault(a =>
            string.Equals(a.ProcessName, normalized, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Projects one clicked writer's drill-down (user stories 9-11): which
    /// files and volumes its writes land on, in the leaderboard's file
    /// units, with the standing best-effort note (the loss signal switching
    /// its wording). No in-window data: the honest empty state naming the
    /// writer - plus the enable hint while Deep scan is OFF (what the
    /// feature would show); allowlisted writers are attributed like any
    /// other writer, so their drill-down shows like any other's
    /// ("suppressed, not hidden").
    /// </summary>
    public static WriterDrillDownViewModel BuildDrillDown(
        string writerName,
        ProcessAttribution? attribution,
        bool deepScanEnabled,
        bool degraded)
    {
        bool hasData = attribution is not null
            && (attribution.Volumes.Count > 0 || attribution.Files.Count > 0);

        if (!hasData)
        {
            return new WriterDrillDownViewModel
            {
                WriterName = writerName,
                Title = AdvancedViewCopy.DrillDownTitle(writerName),
                HasData = false,
                NoDataNote = AdvancedViewCopy.DrillDownNoDataNote(writerName),
                EnableHint = deepScanEnabled ? null : AdvancedViewCopy.DrillDownEnableHint,
            };
        }

        // Unreachable with the guard above, but the compiler does not know it.
        ProcessAttribution data = attribution!;

        IReadOnlyList<DrillDownFileRowViewModel> files = data.Files
            .Take(AdvancedViewCopy.DrillDownMaxFiles)
            .Select(f => new DrillDownFileRowViewModel
            {
                FilePath = f.FilePath,
                BytesText = AdvancedViewCopy.FormatAttributionBytes(f.WriteBytes),
            })
            .ToList();

        return new WriterDrillDownViewModel
        {
            WriterName = writerName,
            Title = AdvancedViewCopy.DrillDownTitle(writerName),
            HasData = true,
            WindowNote = AdvancedViewCopy.DrillDownWindowNote,
            VolumesHeading = data.Volumes.Count > 0 ? AdvancedViewCopy.DrillDownVolumesHeading : null,
            VolumesText = AdvancedViewCopy.DrillDownVolumesText(data.Volumes),
            FilesHeading = files.Count > 0 ? AdvancedViewCopy.DrillDownFilesHeading : null,
            Files = files,
            FilesShownNote = data.Files.Count > files.Count
                ? AdvancedViewCopy.DrillDownFilesShownNote(files.Count, data.Files.Count)
                : null,
            IsDegraded = degraded,
            BestEffortNote = AdvancedViewCopy.BestEffortNoteFor(degraded),
        };
    }

    // ---------- live strip ("Writing now") ----------

    private static IReadOnlyList<LiveWriterViewModel> BuildLiveWriters(UiSnapshot snapshot)
    {
        var idleWriters = IdleWriterSet(snapshot);

        return snapshot.Live.Processes
            .Where(p => p.BytesPerSecond > 0)
            .OrderByDescending(p => p.BytesPerSecond)
            .ThenBy(p => p.ProcessName, StringComparer.OrdinalIgnoreCase)
            .Take(5)
            .Select(p => new LiveWriterViewModel
            {
                Name = p.ProcessName,
                MbPerSecText = AdvancedViewCopy.FormatMbPerSecondValue(p.BytesPerSecond),
                IsWritingWhileIdle = idleWriters.Contains(p.ProcessName),
            })
            .ToList();
    }

    /// <summary>
    /// The engine's idle-writer truth for this tick (ticket #3 hand-check fix):
    /// raw instance names the engine presents as idle writers (at or above the
    /// configured idle-rate threshold while idle, or named by an open
    /// idle-write episode). The amber "writing while idle" presentation -
    /// leaderboard chip, amber bar, live strip - rides on this set ONLY:
    /// deriving it from "any write during idle" painted every background
    /// writer in hand-check round 1, 0.0 MB/s rows included.
    /// </summary>
    private static HashSet<string> IdleWriterSet(UiSnapshot snapshot) =>
        new(snapshot.Result.IdleWritersNow, StringComparer.OrdinalIgnoreCase);

    private static string BuildLiveTotalText(LiveWritesSnapshot live)
    {
        double totalBytesPerSecond = live.Processes.Sum(p => p.BytesPerSecond);
        return $"{AdvancedViewCopy.FormatMbPerSecondValue(totalBytesPerSecond)} MB/s";
    }

    // ---------- drive cards ----------

    private static IReadOnlyList<DriveCardViewModel> BuildDriveCards(
        UiSnapshot snapshot,
        Func<string, bool>? smartEnableInProgress)
    {
        // Today's UTC day index (drive_days keys are epoch days).
        long todayUtc = (snapshot.Result.Timestamp.UtcDateTime.Date - DateTime.UnixEpoch).Days;

        return snapshot.Result.DriveStatuses
            .OrderBy(s => s.Drive, StringComparer.OrdinalIgnoreCase)
            .Select(status => BuildDriveCard(status, snapshot.DriveDays, todayUtc, smartEnableInProgress))
            .ToList();
    }

    private static DriveCardViewModel BuildDriveCard(
        DriveStatus status,
        IReadOnlyList<DriveDayRollup> driveDays,
        long todayUtc,
        Func<string, bool>? smartEnableInProgress)
    {
        var card = new DriveCardViewModel { Drive = status.Drive };
        WearInfo? wear = status.Wear;

        if (wear is not null)
        {
            card.ModelName = wear.ModelName;
            card.InterfaceTag = wear.Protocol switch
            {
                SmartDeviceProtocol.Nvme => "NVMe",
                SmartDeviceProtocol.Ata => "ATA",
                _ => null,
            };

            if (!wear.SmartAvailable)
            {
                card.NoteText = AdvancedViewCopy.WearUnavailableNoteFor(wear);
                if (WearCopy.IsSmartDisabledNotice(wear))
                {
                    // Ticket #12's refinement: the switched-off note pairs
                    // with its ONE action - the Enable button - and the
                    // button carries the device's identity. Ticket #12's
                    // refinement, the spinner round: while an Enable action
                    // is in progress for the device, the spinner takes the
                    // button's place instead (one shared state).
                    card.ShowSmartEnable = true;
                    card.SmartDeviceName = wear.DeviceName;
                    card.SmartTypeHint = wear.TypeHint;
                    bool inProgress = smartEnableInProgress?.Invoke(wear.DeviceName) ?? false;
                    card.ShowSmartEnableButton = !inProgress;
                    card.ShowSmartEnableSpinner = inProgress;
                }
            }
            else if (wear.PercentOfRatedEndurance is { } percent)
            {
                // The TBW path: ring + numeral at the prototype's thresholds.
                card.HasRing = true;
                card.WearPercentText = AdvancedViewCopy.FormatWearPercent(percent);
                card.RingClass = AdvancedViewCopy.ClassifyWearRing(percent);
                card.RingDash = RingDashFor(percent);
                card.TbwSubLabel = wear.RatedTbwTb is { } rated
                    ? AdvancedViewCopy.TbwSubLabel(rated)
                    : AdvancedViewCopy.RatedEnduranceSubLabel;
                card.RingAutomationName =
                    $"{card.WearPercentText} percent of TBW rating used";
                card.FactsLine = AdvancedViewCopy.TbwFactsLine(wear);
            }
            else if (wear.WrittenTb is { } writtenTb)
            {
                // The HDD path: written total, no ring (the prototype's fallback).
                card.HasWrittenTotal = true;
                card.WrittenTotalText = AdvancedViewCopy.FormatTbTotal(writtenTb);
                card.WrittenTotalSubLabel = "written total · no TBW rating";
                card.FactsLine = AdvancedViewCopy.HddFactsLine(wear);
            }
            else
            {
                card.NoteText = AdvancedViewCopy.NoWearFiguresNote;
                card.FactsLine = AdvancedViewCopy.HddFactsLine(wear);
            }
        }
        else
        {
            // Before the first hourly SMART sample: no honest figure yet.
            card.NoteText = AdvancedViewCopy.WearPendingNote;
        }

        // Trend + sparkline from the stored per-drive/day totals.
        var rows = driveDays
            .Where(r => string.Equals(r.Drive, status.Drive, StringComparison.OrdinalIgnoreCase))
            .OrderBy(r => r.DayUtc)
            .ToList();

        if (rows.Count > 0)
        {
            var completeDays = rows
                .Where(r => r.DayUtc < todayUtc)
                .Select(r => r.WriteBytes / TbBytes)
                .ToList();

            TrendMark trend = AdvancedViewCopy.EvaluateTrend(completeDays);
            card.Trend = trend;
            card.TrendText = AdvancedViewCopy.TrendText(trend);
            card.HasTrend = trend != TrendMark.None;

            // Today's row may not exist yet (nothing flushed today): an honest
            // zero, never a fabricated figure.
            double todayTb = rows
                .Where(r => r.DayUtc == todayUtc)
                .Select(r => r.WriteBytes / TbBytes)
                .DefaultIfEmpty(0)
                .First();

            var series = new List<double>(completeDays) { todayTb };
            series = series.TakeLast(SparklineDays).ToList();

            // Hand-check round 1: a sparkline needs two COMPLETE days - the
            // same honesty threshold as the trend mark. One complete day drew
            // a two-point fragment (a line running down to a lone dot) that
            // read as a stray mark; the card now says so instead.
            if (completeDays.Count >= 2)
            {
                var points = AdvancedViewCopy.SparklinePoints(series, 70, 20);
                card.HasSparkline = true;
                card.SparklinePoints = new PointCollection(points.Select(p => new Point(p.X, p.Y)));
            }
            else
            {
                card.SparklineEmptyNote = AdvancedViewCopy.SparklinePendingNote;
            }

            var (value, unit) = AdvancedViewCopy.TbPerDayNow(todayTb);
            card.TodayRateValue = value;
            card.TodayRateUnit = unit;
            card.HasTodayRate = true;
        }

        card.AutomationName = BuildDriveCardAutomationName(card);
        return card;
    }

    private static string BuildDriveCardAutomationName(DriveCardViewModel card)
    {
        string figure = card.HasRing
            ? $"{card.WearPercentText}% of TBW rating used"
            : card.HasWrittenTotal
                ? $"{card.WrittenTotalText} written total"
                : card.NoteText ?? "no wear data";
        return $"{card.Drive} drive - {figure}";
    }

    /// <summary>
    /// The ring's stroke-dash geometry for a wear percentage (WPF dash units -
    /// see <see cref="AdvancedViewData"/> remarks). Shared by the drive cards
    /// and the named-device cards (code-review finding 7).
    /// </summary>
    private static DoubleCollection RingDashFor(double percent) =>
        new()
        {
            AdvancedViewCopy.RingFillFraction(percent) * RingDashCircumference,
            RingDashCircumference, // one full circumference guarantees a single dash
        };

    // ---------- in-place refresh (hand-check round 2, ticket #8) ----------

    /// <summary>
    /// Refreshes the dashboard's PERSISTENT drive-card list in place: when the
    /// fresh cards carry the same drive sequence (count and order - both sides
    /// sort drives the same way), every value is copied onto the existing view
    /// models (their property setters raise <see cref="INotifyPropertyChanged"/>,
    /// so the bound figures update without touching the containers). The card
    /// containers must survive the tick: the hover-triggered name marquee
    /// lives inside them (round 2), and an ItemsSource rebuild every tick
    /// would destroy the hovered card out from under the mouse.
    /// </summary>
    /// <returns>
    /// true when the list was refreshed in place; false when the drive set (or
    /// its order) changed - the caller then replaces the whole list (the
    /// containers rebuild, which is fine when a drive itself came or went).
    /// </returns>
    public static bool RefreshDriveCards(
        IList<DriveCardViewModel> existing,
        IReadOnlyList<DriveCardViewModel> fresh)
    {
        if (existing.Count != fresh.Count)
        {
            return false;
        }

        for (int i = 0; i < fresh.Count; i++)
        {
            if (!string.Equals(existing[i].Drive, fresh[i].Drive, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        for (int i = 0; i < fresh.Count; i++)
        {
            CopyDriveCard(existing[i], fresh[i]);
        }

        return true;
    }

    /// <summary>Copies every presented value of one freshly built drive card onto an existing one.</summary>
    private static void CopyDriveCard(DriveCardViewModel target, DriveCardViewModel source)
    {
        target.Drive = source.Drive;
        target.ModelName = source.ModelName;
        target.InterfaceTag = source.InterfaceTag;
        target.HasRing = source.HasRing;
        target.WearPercentText = source.WearPercentText;
        target.RingClass = source.RingClass;
        target.RingDash = source.RingDash;
        target.TbwSubLabel = source.TbwSubLabel;
        target.RingAutomationName = source.RingAutomationName;
        target.HasWrittenTotal = source.HasWrittenTotal;
        target.WrittenTotalText = source.WrittenTotalText;
        target.WrittenTotalSubLabel = source.WrittenTotalSubLabel;
        target.FactsLine = source.FactsLine;
        target.NoteText = source.NoteText;
        target.ShowSmartEnable = source.ShowSmartEnable;
        target.SmartDeviceName = source.SmartDeviceName;
        target.SmartTypeHint = source.SmartTypeHint;
        target.ShowSmartEnableButton = source.ShowSmartEnableButton;
        target.ShowSmartEnableSpinner = source.ShowSmartEnableSpinner;
        target.HasTrend = source.HasTrend;
        target.Trend = source.Trend;
        target.TrendText = source.TrendText;
        target.HasSparkline = source.HasSparkline;
        target.SparklinePoints = source.SparklinePoints;
        target.SparklineEmptyNote = source.SparklineEmptyNote;
        target.HasTodayRate = source.HasTodayRate;
        target.TodayRateValue = source.TodayRateValue;
        target.TodayRateUnit = source.TodayRateUnit;
        target.AutomationName = source.AutomationName;
    }

    // ---------- named devices (code-review finding 7) ----------

    private static IReadOnlyList<NamedDeviceCardViewModel> BuildNamedDevices(
        UiSnapshot snapshot,
        Func<string, bool>? smartEnableInProgress) =>
        snapshot.DeviceWearReports
            .Where(r => r.Drive is null) // mapped devices already have drive cards
            .OrderBy(r => r.DeviceName, StringComparer.OrdinalIgnoreCase)
            .Select(r => BuildNamedDeviceCard(r, smartEnableInProgress))
            .ToList();

    /// <summary>
    /// One named-device card: the drive card's wear path (ring / written
    /// total / honest note + facts) under the device's own name. NO
    /// trend/sparkline/today-rate: unmapped devices have no drive-day rows -
    /// an honest omission, never a fabricated series.
    /// </summary>
    private static NamedDeviceCardViewModel BuildNamedDeviceCard(
        DeviceWearReport report,
        Func<string, bool>? smartEnableInProgress)
    {
        var card = new NamedDeviceCardViewModel { DeviceName = report.DeviceName };
        WearInfo wear = report.Wear;

        card.ModelName = wear.ModelName;
        card.InterfaceTag = wear.Protocol switch
        {
            SmartDeviceProtocol.Nvme => "NVMe",
            SmartDeviceProtocol.Ata => "ATA",
            _ => null,
        };

        if (!wear.SmartAvailable)
        {
            card.NoteText = AdvancedViewCopy.WearUnavailableNoteFor(wear);
            if (WearCopy.IsSmartDisabledNotice(wear))
            {
                // Ticket #12's refinement: the switched-off note pairs with
                // its ONE action - the Enable button - addressed to this
                // card's device. Ticket #12's refinement, the spinner round:
                // while an Enable action is in progress for the device, the
                // spinner takes the button's place instead.
                card.ShowSmartEnable = true;
                card.SmartDeviceName = report.DeviceName;
                card.SmartTypeHint = wear.TypeHint;
                bool inProgress = smartEnableInProgress?.Invoke(report.DeviceName) ?? false;
                card.ShowSmartEnableButton = !inProgress;
                card.ShowSmartEnableSpinner = inProgress;
            }
        }
        else if (wear.PercentOfRatedEndurance is { } percent)
        {
            card.HasRing = true;
            card.WearPercentText = AdvancedViewCopy.FormatWearPercent(percent);
            card.RingClass = AdvancedViewCopy.ClassifyWearRing(percent);
            card.RingDash = RingDashFor(percent);
            card.TbwSubLabel = wear.RatedTbwTb is { } rated
                ? AdvancedViewCopy.TbwSubLabel(rated)
                : AdvancedViewCopy.RatedEnduranceSubLabel;
            card.RingAutomationName =
                $"{card.WearPercentText} percent of TBW rating used";
            card.FactsLine = AdvancedViewCopy.TbwFactsLine(wear);
        }
        else if (wear.WrittenTb is { } writtenTb)
        {
            card.HasWrittenTotal = true;
            card.WrittenTotalText = AdvancedViewCopy.FormatTbTotal(writtenTb);
            card.WrittenTotalSubLabel = "written total · no TBW rating";
            card.FactsLine = AdvancedViewCopy.HddFactsLine(wear);
        }
        else
        {
            card.NoteText = AdvancedViewCopy.NoWearFiguresNote;
            card.FactsLine = AdvancedViewCopy.HddFactsLine(wear);
        }

        card.AutomationName = card.HasRing
            ? $"{card.DeviceName} - {card.WearPercentText}% of TBW rating used"
            : card.HasWrittenTotal
                ? $"{card.DeviceName} - {card.WrittenTotalText} written total"
                : $"{card.DeviceName} - {card.NoteText ?? "no wear data"}";
        return card;
    }

    /// <summary>
    /// The named-devices list's in-place refresh - same contract and same
    /// reason as <see cref="RefreshDriveCards"/> (the section's cards carry
    /// the same hover marquee; the containers must survive the tick). Keyed
    /// by the device name instead of the drive letter.
    /// </summary>
    public static bool RefreshNamedDeviceCards(
        IList<NamedDeviceCardViewModel> existing,
        IReadOnlyList<NamedDeviceCardViewModel> fresh)
    {
        if (existing.Count != fresh.Count)
        {
            return false;
        }

        for (int i = 0; i < fresh.Count; i++)
        {
            if (!string.Equals(existing[i].DeviceName, fresh[i].DeviceName, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        for (int i = 0; i < fresh.Count; i++)
        {
            NamedDeviceCardViewModel target = existing[i];
            NamedDeviceCardViewModel source = fresh[i];

            target.DeviceName = source.DeviceName;
            target.ModelName = source.ModelName;
            target.InterfaceTag = source.InterfaceTag;
            target.HasRing = source.HasRing;
            target.WearPercentText = source.WearPercentText;
            target.RingClass = source.RingClass;
            target.RingDash = source.RingDash;
            target.TbwSubLabel = source.TbwSubLabel;
            target.RingAutomationName = source.RingAutomationName;
            target.HasWrittenTotal = source.HasWrittenTotal;
            target.WrittenTotalText = source.WrittenTotalText;
            target.WrittenTotalSubLabel = source.WrittenTotalSubLabel;
            target.FactsLine = source.FactsLine;
            target.NoteText = source.NoteText;
            target.ShowSmartEnable = source.ShowSmartEnable;
            target.SmartDeviceName = source.SmartDeviceName;
            target.SmartTypeHint = source.SmartTypeHint;
            target.ShowSmartEnableButton = source.ShowSmartEnableButton;
            target.ShowSmartEnableSpinner = source.ShowSmartEnableSpinner;
            target.AutomationName = source.AutomationName;
        }

        return true;
    }

    // ---------- top-writers leaderboard ----------

    private static IReadOnlyList<WriterRowViewModel> BuildWriters(
        UiSnapshot snapshot,
        double scaleGbPerDay)
    {
        var totals = snapshot.ProcessTotals.Take(MaxWriterRows).ToList();

        var allowlisted = new HashSet<string>(
            snapshot.Result.AllowlistedWritersActive.Select(Normalize),
            StringComparer.OrdinalIgnoreCase);

        var matchesByProcess = new Dictionary<string, SignatureMatch>(StringComparer.OrdinalIgnoreCase);
        foreach (var match in snapshot.Result.SignatureMatches)
        {
            matchesByProcess[Normalize(match.Process)] = match;
        }

        var anomalyWriters = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var episode in snapshot.Timeline)
        {
            if (episode.IsOpen && episode.Kind != IncidentKind.SignatureMatch)
            {
                anomalyWriters.Add(Normalize(episode.TopWriterProcess));
            }
        }

        // Keyed by the RAW process name, not the normalised one: the sampler
        // reports one entry per PDH instance ("msedge#23"), and several
        // instances of one family collapse to the same normalised key - a
        // last-write-wins normalised key would show a sibling instance's rate
        // (often an idle one) against this row. The chunk keys are raw names
        // too (the engine accumulates per observed instance), so the raw key
        // is the only one that pairs a row with its own live rate. Signature /
        // anomaly / allowlist matching below still normalises, as it must.
        // The idle-writer set is raw names for the same reason.
        var liveRates = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in snapshot.Live.Processes)
        {
            liveRates[p.ProcessName] = p.BytesPerSecond;
        }

        var idleWriters = IdleWriterSet(snapshot);

        return totals
            .Select(t =>
            {
                string normalized = Normalize(t.ProcessName);
                double gbPerDay = t.WriteBytes / GbBytes;
                double mbPerSec = liveRates.GetValueOrDefault(t.ProcessName);
                bool writingWhileIdle = idleWriters.Contains(t.ProcessName);

                SignatureMatch? match = matchesByProcess.GetValueOrDefault(normalized);

                string chipText = allowlisted.Contains(normalized)
                    ? AdvancedViewCopy.ChipAllowlisted
                    : match is not null
                        ? AdvancedViewCopy.ChipSignatureMatch
                        : anomalyWriters.Contains(normalized)
                            ? AdvancedViewCopy.ChipAnomaly
                            : normalized == SelfProcessName
                                ? AdvancedViewCopy.ChipSelf
                                : AdvancedViewCopy.ChipContext;

                string chipKey = chipText switch
                {
                    AdvancedViewCopy.ChipSignatureMatch => "Sig",
                    AdvancedViewCopy.ChipAnomaly => "Anomaly",
                    AdvancedViewCopy.ChipSelf => "Self",
                    AdvancedViewCopy.ChipAllowlisted => "Allow",
                    _ => "Allow", // Context shares the grey chip
                };

                return new WriterRowViewModel
                {
                    Name = t.ProcessName,
                    ChipText = chipText,
                    ChipKey = chipKey,
                    IsWritingWhileIdle = writingWhileIdle,
                    GbPerDayText = AdvancedViewCopy.FormatGbPerDayValue(t.WriteBytes),
                    BarFraction = AdvancedViewCopy.BarFraction(gbPerDay, scaleGbPerDay),
                    BarIsIdle = writingWhileIdle,
                    MbPerSecText = AdvancedViewCopy.FormatMbPerSecondValue(mbPerSec),
                    SignatureLine = match is null
                        ? null
                        : $"{SimpleViewCopy.NamedProblemTitle(match)} - {match.FixAction}",
                };
            })
            .ToList();
    }

    // ---------- exposure table ----------

    private static IReadOnlyList<AdvancedExposureRowViewModel> BuildExposures(
        IReadOnlyList<ExposureResult> exposures) =>
        exposures
            .Select(e => new AdvancedExposureRowViewModel
            {
                InstalledAs = e.InstalledAs,
                Version = e.Version,
                AffectedRange = e.AffectedRange,
                StateWord = AdvancedViewCopy.ExposureStateWord(e.VendorConfirmed),
                StateIsAffected = e.VendorConfirmed,
                FixAction = e.FixAction,
            })
            .ToList();

    // ---------- Self-footprint ----------

    private static SelfFootprintViewModel BuildSelfFootprint(UiSnapshot snapshot)
    {
        int storedDays = snapshot.SelfFootprintDays.Count;
        long totalBytes = snapshot.SelfFootprintDays.Sum(d => d.WriteBytes);
        long? todayBytes = snapshot.SelfFootprintTodayBytes;

        // Issue #8 follow-up (day-1 dedupe): the cumulative panel shows only
        // when it carries new information beyond today's figure - a second or
        // later stored day, or a total that differs from today's own stored
        // bytes. The meter UPSERTs today's row on the flush cadence (see
        // SelfFootprintMeter.PersistNow), so on day 1 the history is (at
        // most) today's own row and the cumulative would echo today's figure
        // - the duplication the user reported. The comparison is against
        // today's STORED bytes (the row whose key is today's local midnight,
        // the meter's own day-key basis), not the running total: between
        // flushes the stored row lags the running figure, and a lagging echo
        // is still the same quantity, not new information. With no today
        // figure at all, the cumulative is the only figure there is.
        long todayKey = SelfFootprintAccumulator.LocalDayStart(DateTimeOffset.Now).ToUnixTimeSeconds();
        long storedTodayBytes = snapshot.SelfFootprintDays
            .Where(d => d.DayStartUtcEpochSeconds == todayKey)
            .Sum(d => d.WriteBytes);

        return new SelfFootprintViewModel
        {
            HasToday = todayBytes is { },
            TodayValue = todayBytes is { } todayValueBytes
                ? AdvancedViewCopy.FootprintTodayValue(todayValueBytes)
                : string.Empty,
            TodayUnit = todayBytes is { } todayUnitBytes
                ? AdvancedViewCopy.FootprintTodayUnit(todayUnitBytes)
                : string.Empty,
            HasTotal = storedDays > 0
                && (todayBytes is null || storedDays >= 2 || totalBytes != storedTodayBytes),
            TotalValue = AdvancedViewCopy.FootprintTotalValue(totalBytes),
            TotalUnit = AdvancedViewCopy.FootprintTotalUnit(totalBytes, storedDays),
            Note = AdvancedViewCopy.SelfFootprintNote,
        };
    }

    private static string SeverityBrushKey(IncidentEpisode episode)
    {
        if (!episode.IsOpen)
        {
            return "HealthyBrush"; // resolved: green
        }

        return episode.Severity == IncidentSeverity.KnownProblem
            ? "ProblemBrush" // active known problem: red
            : "AmberBrush";   // open anomaly: amber
    }

    private static string Normalize(string processName) => SignatureMatcher.NormalizeProcessName(processName);
}

/// <summary>
/// The Deep-scan control's resolved state (ticket #26): the App reads it
/// from the controller at projection time (the resolver pattern - the
/// state lives on the controller's connection loop, not the monitor
/// thread's snapshot). <paramref name="Message"/> is the last flow's
/// plain-language outcome (null while none): it overrides the state
/// status - the user just clicked.
/// </summary>
public sealed record DeepScanControlState(
    bool IsEnabled,
    bool IsConnected,
    bool IsDegraded,
    bool IsBusy,
    string? Message);

/// <summary>The Deep-scan control's presented state (the projection's
/// output; the XAML binds to it, the click raises the toggle event up -
/// the App owns the flows, the SmartEnable precedent).</summary>
public sealed class DeepScanControlViewModel
{
    public string HeadingText { get; init; } = string.Empty;

    public string StatusText { get; init; } = string.Empty;

    public bool ShowEnableButton { get; init; }

    public bool ShowDisableButton { get; init; }

    public bool ShowDegradedChip { get; init; }

    public string DegradedChipText { get; init; } = string.Empty;

    public string DegradedChipUiaName { get; init; } = string.Empty;

    public string EnableButtonLabel { get; init; } = string.Empty;

    public string EnableButtonUiaName { get; init; } = string.Empty;

    public string DisableButtonLabel { get; init; } = string.Empty;

    public string DisableButtonUiaName { get; init; } = string.Empty;
}

/// <summary>One file row of the writer drill-down (ticket #26).</summary>
public sealed class DrillDownFileRowViewModel
{
    public required string FilePath { get; init; }

    /// <summary>The figure in the leaderboard's file units (GB above 1 GB,
    /// MB below - <see cref="AdvancedViewCopy.FormatAttributionBytes"/>).</summary>
    public required string BytesText { get; init; }

    public string AutomationName => $"{FilePath} {BytesText}";

    public override string ToString() => AutomationName;
}

/// <summary>
/// One clicked writer's drill-down (ticket #26): the panel inside the
/// Top-writers card - the writer's volumes and files over the rolling
/// window, the standing best-effort note, and the honest empty state.
/// </summary>
public sealed class WriterDrillDownViewModel
{
    public required string WriterName { get; init; }

    public string Title { get; init; } = string.Empty;

    public bool HasData { get; init; }

    /// <summary>The figure basis ("Last 24 hours"), only with data.</summary>
    public string? WindowNote { get; init; }

    public string? VolumesHeading { get; init; }

    public string? VolumesText { get; init; }

    public string? FilesHeading { get; init; }

    public IReadOnlyList<DrillDownFileRowViewModel> Files { get; init; } = [];

    /// <summary>The honest cap note when the file list was cut (never a
    /// silent drop); null when the whole list fits.</summary>
    public string? FilesShownNote { get; init; }

    /// <summary>The loss signal's state (the panel's note wording
    /// follows it).</summary>
    public bool IsDegraded { get; init; }

    /// <summary>The standing best-effort note (empty without figures -
    /// the XAML hides it on null/empty).</summary>
    public string BestEffortNote { get; init; } = string.Empty;

    /// <summary>The honest empty state (only without data).</summary>
    public string? NoDataNote { get; init; }

    /// <summary>The enable hint (only without data AND Deep scan off).</summary>
    public string? EnableHint { get; init; }

    public string CloseButtonLabel { get; init; } = AdvancedViewCopy.DrillDownCloseButtonLabel;

    public string CloseButtonUiaName { get; init; } = AdvancedViewCopy.DrillDownCloseUiaName;

    public string AutomationName => Title;

    public override string ToString() => AutomationName;
}

/// <summary>One "Writing now" strip entry (ticket #8).</summary>
public sealed class LiveWriterViewModel
{
    public required string Name { get; init; }

    public required string MbPerSecText { get; init; }

    /// <summary>The strip's display text: "chrome 4.1 MB/s".</summary>
    public string RateText => $"{Name} {MbPerSecText} MB/s";

    /// <summary>
    /// True when the engine presents this writer as an idle writer this tick
    /// (amber): at or above the configured idle-rate threshold while the PC is
    /// idle, or named by an open idle-write episode - see
    /// <see cref="Detection.DetectionResult.IdleWritersNow"/>. Never "any
    /// write during idle".
    /// </summary>
    public required bool IsWritingWhileIdle { get; init; }

    public override string ToString() =>
        IsWritingWhileIdle ? $"{RateText} idle" : RateText;
}

/// <summary>
/// One drive card (ticket #8): the wear ring/numeral (or the HDD written
/// total), the facts line, and the TB/day trend + sparkline. All figures
/// come from the copy seam; the ring's dash geometry is precomputed here
/// (WPF StrokeDashArray units - see <see cref="AdvancedViewData"/> remarks).
///
/// The view model notifies property changes (hand-check round 2): the
/// dashboard keeps ONE set of card containers across ticks and refreshes them
/// in place (<see cref="AdvancedViewData.RefreshDriveCards"/>), so the hover
/// marquee inside a card survives the monitor's 10-second rebuild cycle.
/// </summary>
public sealed class DriveCardViewModel : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    private bool Set<T>(ref T slot, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(slot, value))
        {
            return false;
        }

        slot = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        return true;
    }

    public required string Drive { get => field; set => Set(ref field, value); }

    public string ModelName { get => field; set => Set(ref field, value); } = string.Empty;

    /// <summary>The interface tag ("NVMe"/"ATA"); null hides the tag.</summary>
    public string? InterfaceTag { get => field; set => Set(ref field, value); }

    // --- ring path (percentage of rated endurance known) ---

    public bool HasRing { get => field; set => Set(ref field, value); }

    public string WearPercentText { get => field; set => Set(ref field, value); } = string.Empty;

    public WearRingClass RingClass { get => field; set => Set(ref field, value); }

    /// <summary>StrokeDashArray: [filled dash-units, full circumference].</summary>
    public DoubleCollection RingDash { get => field; set => Set(ref field, value); } = new();

    public string? TbwSubLabel { get => field; set => Set(ref field, value); }

    /// <summary>The ring's automation name (port of the SVG aria-label): the value is always labelled.</summary>
    public string RingAutomationName { get => field; set => Set(ref field, value); } = string.Empty;

    // --- HDD fallback path (no TBW rating) ---

    public bool HasWrittenTotal { get => field; set => Set(ref field, value); }

    public string WrittenTotalText { get => field; set => Set(ref field, value); } = string.Empty;

    public string? WrittenTotalSubLabel { get => field; set => Set(ref field, value); }

    // --- shared ---

    public string? FactsLine { get => field; set => Set(ref field, value); }

    public string? NoteText { get => field; set => Set(ref field, value); }

    /// <summary>True when the note is ticket #12's switched-off sentence: the
    /// card pairs it with its ONE action - the [Enable] button (the decision
    /// lives at the copy seam, WearCopy.IsSmartDisabledNotice).</summary>
    public bool ShowSmartEnable { get => field; set => Set(ref field, value); }

    /// <summary>The smartctl device name the enable action addresses (empty
    /// unless <see cref="ShowSmartEnable"/>).</summary>
    public string SmartDeviceName { get => field; set => Set(ref field, value); } = string.Empty;

    /// <summary>The device's scan-open type hint (null when none), so the
    /// enable action addresses the device exactly as the fleet read did.</summary>
    public string? SmartTypeHint { get => field; set => Set(ref field, value); }

    /// <summary>True when the switched-off note shows AND no Enable action is
    /// in progress: the [Enable] button renders (ticket #12's refinement, the
    /// spinner round - while one IS in progress the spinner takes the
    /// button's place instead).</summary>
    public bool ShowSmartEnableButton { get => field; set => Set(ref field, value); }

    /// <summary>True when the switched-off note shows AND an Enable action IS
    /// in progress for the device: the small spinner renders IN PLACE OF the
    /// button until the post-enable refresh resolves, the launch reverts it,
    /// or the absolute timeout ends it (Smart.SmartEnableCoordinator owns
    /// the state).</summary>
    public bool ShowSmartEnableSpinner { get => field; set => Set(ref field, value); }

    public bool HasTrend { get => field; set => Set(ref field, value); }

    public TrendMark Trend { get => field; set => Set(ref field, value); }

    public string TrendText { get => field; set => Set(ref field, value); } = string.Empty;

    public bool HasSparkline { get => field; set => Set(ref field, value); }

    public PointCollection SparklinePoints { get => field; set => Set(ref field, value); } = new();

    /// <summary>
    /// The honest empty state shown in place of a sparkline fragment when the
    /// drive lacks two complete days of history; null when a sparkline draws
    /// (or when the whole sparkrow is hidden - no drive-day rows at all).
    /// </summary>
    public string? SparklineEmptyNote { get => field; set => Set(ref field, value); }

    public bool HasTodayRate { get => field; set => Set(ref field, value); }

    public string TodayRateValue { get => field; set => Set(ref field, value); } = string.Empty;

    public string TodayRateUnit { get => field; set => Set(ref field, value); } = string.Empty;

    public string AutomationName { get => field; set => Set(ref field, value); } = string.Empty;

    public override string ToString() => AutomationName;
}

/// <summary>
/// One named-device card (code-review finding 7): a device with NO drive-letter
/// mapping (recovery-only disk, unresolved letter) - the drive card's wear path
/// under the device's own name, minus trend/sparkline (no drive-day rows exist
/// for it: an honest omission). Same in-place refresh contract as
/// <see cref="DriveCardViewModel"/> (hand-check round 2).
/// </summary>
public sealed class NamedDeviceCardViewModel : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    private bool Set<T>(ref T slot, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(slot, value))
        {
            return false;
        }

        slot = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        return true;
    }

    /// <summary>The smartctl device name (e.g. "/dev/sde" or "\\.\PHYSICALDRIVE4").</summary>
    public required string DeviceName { get => field; set => Set(ref field, value); }

    public string ModelName { get => field; set => Set(ref field, value); } = string.Empty;

    /// <summary>The interface tag ("NVMe"/"ATA"); null hides the tag.</summary>
    public string? InterfaceTag { get => field; set => Set(ref field, value); }

    // --- ring path (percentage of rated endurance known) ---

    public bool HasRing { get => field; set => Set(ref field, value); }

    public string WearPercentText { get => field; set => Set(ref field, value); } = string.Empty;

    public WearRingClass RingClass { get => field; set => Set(ref field, value); }

    /// <summary>StrokeDashArray: [filled dash-units, full circumference].</summary>
    public DoubleCollection RingDash { get => field; set => Set(ref field, value); } = new();

    public string? TbwSubLabel { get => field; set => Set(ref field, value); }

    /// <summary>The ring's automation name: the value is always labelled.</summary>
    public string RingAutomationName { get => field; set => Set(ref field, value); } = string.Empty;

    // --- HDD fallback path (no TBW rating) ---

    public bool HasWrittenTotal { get => field; set => Set(ref field, value); }

    public string WrittenTotalText { get => field; set => Set(ref field, value); } = string.Empty;

    public string? WrittenTotalSubLabel { get => field; set => Set(ref field, value); }

    // --- shared ---

    public string? FactsLine { get => field; set => Set(ref field, value); }

    public string? NoteText { get => field; set => Set(ref field, value); }

    /// <summary>True when the note is ticket #12's switched-off sentence: the
    /// card pairs it with its ONE action - the [Enable] button (the decision
    /// lives at the copy seam, WearCopy.IsSmartDisabledNotice).</summary>
    public bool ShowSmartEnable { get => field; set => Set(ref field, value); }

    /// <summary>The smartctl device name the enable action addresses (the
    /// card's own device; empty unless <see cref="ShowSmartEnable"/>).</summary>
    public string SmartDeviceName { get => field; set => Set(ref field, value); } = string.Empty;

    /// <summary>The device's scan-open type hint (null when none), so the
    /// enable action addresses the device exactly as the fleet read did.</summary>
    public string? SmartTypeHint { get => field; set => Set(ref field, value); }

    /// <summary>True when the switched-off note shows AND no Enable action is
    /// in progress: the [Enable] button renders (ticket #12's refinement, the
    /// spinner round - while one IS in progress the spinner takes the
    /// button's place instead).</summary>
    public bool ShowSmartEnableButton { get => field; set => Set(ref field, value); }

    /// <summary>True when the switched-off note shows AND an Enable action IS
    /// in progress for the device: the small spinner renders IN PLACE OF the
    /// button until the post-enable refresh resolves, the launch reverts it,
    /// or the absolute timeout ends it (Smart.SmartEnableCoordinator owns
    /// the state).</summary>
    public bool ShowSmartEnableSpinner { get => field; set => Set(ref field, value); }

    public string AutomationName { get => field; set => Set(ref field, value); } = string.Empty;

    public override string ToString() => AutomationName;
}

/// <summary>One top-writers leaderboard row (ticket #8).</summary>
public sealed class WriterRowViewModel
{
    public required string Name { get; init; }

    /// <summary>The status chip text ("Signature match"/"Anomaly"/"Allowlisted"/"Self-footprint"/"Context").</summary>
    public required string ChipText { get; init; }

    /// <summary>Chip style key: Sig/Anomaly/Self/Allow.</summary>
    public required string ChipKey { get; init; }

    /// <summary>
    /// Writing while the PC is idle right now, per the engine's truth (amber
    /// bar + badge): the engine presents this writer as an idle writer - see
    /// <see cref="Detection.DetectionResult.IdleWritersNow"/>.
    /// </summary>
    public required bool IsWritingWhileIdle { get; init; }

    public required string GbPerDayText { get; init; }

    /// <summary>Bar fill as a fraction of the track (this writer over the
    /// documented scale - <see cref="AdvancedViewData.LeaderboardScaleGbPerDay"/>).</summary>
    public required double BarFraction { get; init; }

    /// <summary>Track column widths: the fill's share and the remainder (star units - no converters).</summary>
    public System.Windows.GridLength BarFilledColumn => new(Math.Max(BarFraction, 0), GridUnitType.Star);

    public System.Windows.GridLength BarRemainderColumn => new(Math.Max(1 - BarFraction, 0), GridUnitType.Star);

    /// <summary>True when the bar is amber (idle writer).</summary>
    public required bool BarIsIdle { get; init; }

    public required string MbPerSecText { get; init; }

    /// <summary>The blue Signature line (named bug + fix action), when the writer has an active match.</summary>
    public string? SignatureLine { get; init; }

    public string AutomationName => $"{Name} - {GbPerDayText} GB/day";

    public override string ToString() => AutomationName;
}

/// <summary>One incident-timeline row (ticket #8): lifecycle marks + dismiss.</summary>
public sealed class IncidentRowViewModel
{
    public required string IncidentId { get; init; }

    public required string TimeText { get; init; }

    public string? DriveText { get; init; }

    /// <summary>The meta line's leading text: "Dec 9, 14:32" or "Dec 9, 14:32 · drive C:".</summary>
    public required string MetaPrefix { get; init; }

    public required string KindText { get; init; }

    public required bool KindIsSignature { get; init; }

    public required string SeverityWord { get; init; }

    /// <summary>Resource key for the severity word + dot colour.</summary>
    public required string SeverityBrushKey { get; init; }

    public required string DotBrushKey { get; init; }

    public required string Title { get; init; }

    public required string Body { get; init; }

    /// <summary>
    /// The budget incident's volume line (ticket #25): the top volumes over
    /// the rolling 24 h window, when the attribution window carries data for
    /// the episode's subject; null otherwise (the row keeps today's
    /// rendering - the no-data case falls back cleanly).
    /// </summary>
    public string? VolumeDetail { get; init; }

    /// <summary>
    /// The budget incident's file line (ticket #25): the top files over the
    /// rolling 24 h window ("the log a driver rewrites every second"), when
    /// the window carries data; null otherwise (see <see cref="VolumeDetail"/>).
    /// </summary>
    public string? FileDetail { get; init; }

    /// <summary>
    /// The standing best-effort note (ticket #26, user story 12): renders
    /// wherever file figures show - on this row, when its attribution detail
    /// does; the loss signal switches its wording (user story 13). Null
    /// without figures (the row keeps today's rendering).
    /// </summary>
    public string? BestEffortNote { get; init; }

    public required string LifecycleLine { get; init; }

    /// <summary>Open episodes can be dismissed (wired to the engine's Dismiss).</summary>
    public required bool IsOpen { get; init; }

    public string AutomationName => $"{Title} - {SeverityWord}";

    public override string ToString() => AutomationName;
}

/// <summary>One Advanced-view exposure table row (ticket #8): the installed
/// software, its version, the affected range, the state word, and the fix.</summary>
public sealed class AdvancedExposureRowViewModel
{
    public required string InstalledAs { get; init; }

    public required string Version { get; init; }

    public string? AffectedRange { get; init; }

    public required string StateWord { get; init; }

    /// <summary>True = AFFECTED (red, vendor-confirmed); false = WATCH (amber, report-based).</summary>
    public required bool StateIsAffected { get; init; }

    public required string FixAction { get; init; }

    public string AutomationName => $"{InstalledAs} {Version} - {StateWord}";

    public override string ToString() => AutomationName;
}

/// <summary>One Self-footprint panel figure set (ticket #8, user story 32).</summary>
public sealed class SelfFootprintViewModel
{
    public bool HasToday { get; init; }

    public string TodayValue { get; init; } = string.Empty;

    public string TodayUnit { get; init; } = string.Empty;

    public bool HasTotal { get; init; }

    public string TotalValue { get; init; } = string.Empty;

    public string TotalUnit { get; init; } = string.Empty;

    /// <summary>The dogfooding claim: measured with the same counters it watches.</summary>
    public string Note { get; init; } = string.Empty;

    public override string ToString() => HasToday ? $"{TodayValue} {TodayUnit}" : "Self-footprint";
}