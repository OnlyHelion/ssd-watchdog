using System.Globalization;
using SsdWatchdog.Detection;
using SsdWatchdog.Smart;

namespace SsdWatchdog;

/// <summary>
/// Which wear-ring colour band a drive's wear percentage falls in (the
/// prototype's wearClass: >= 40% red "hi", >= 20% amber "mid", below that
/// blue "lo"). The wear rings use their OWN thresholds - they are not the
/// Simple view's status colours (green is healthy there; low wear is BLUE).
/// </summary>
public enum WearRingClass
{
    /// <summary>Below 20% of rated endurance used: blue accent.</summary>
    Low,

    /// <summary>20% to below 40%: amber, attention.</summary>
    Mid,

    /// <summary>40% and above: red, alarm.</summary>
    High,
}

/// <summary>
/// The A1 drive-card trend mark: the latest COMPLETE day's TB/day against the
/// average of the days before it. "Accelerating" (> 1.25x) is red; everything
/// else steady (muted); None when there is not yet enough history to say
/// anything honest.
/// </summary>
public enum TrendMark
{
    /// <summary>Not enough history for an honest trend (fewer than two complete days).</summary>
    None,

    /// <summary>Writing is within normal range of the recent past.</summary>
    Steady,

    /// <summary>The latest complete day is clearly above the recent average.</summary>
    Accelerating,
}

/// <summary>
/// Copy and figure formatting for the Advanced view (ticket #8): the A1
/// dashboard's technical numerals and vocabulary.
///
/// Pure module: no WPF, no I/O, no state - unit-tested at the copy seam (the
/// ticket 2/3/5 convention). The Advanced view serves power users, so
/// technical figures live here (TBW, GB/day, MB/s); the Simple view keeps its
/// jargon-free copy (SimpleViewCopy/WearCopy) untouched. Exact display strings
/// follow the prototype/ui-variations A1 design (design source of truth -
/// never merged): the ring numeral shows one decimal (p.toFixed(1)), chips
/// carry their prototype vocabulary.
/// </summary>
public static class AdvancedViewCopy
{
    // ---------- wear rings ----------

    /// <summary>
    /// The ring colour band for a wear percentage, at the prototype's
    /// thresholds: >= 40% high (red), >= 20% mid (amber), below that low
    /// (blue). Out-of-range values classify by the same rule after clamping
    /// the fill (an NVMe percentage above 100 is still "high").
    /// </summary>
    public static WearRingClass ClassifyWearRing(double percentOfRatedEndurance) =>
        percentOfRatedEndurance >= 40
            ? WearRingClass.High
            : percentOfRatedEndurance >= 20
                ? WearRingClass.Mid
                : WearRingClass.Low;

    /// <summary>
    /// The ring's filled fraction (0..1) for the stroke-dash geometry,
    /// clamped: a negative or above-100 percentage never overflows the ring.
    /// </summary>
    public static double RingFillFraction(double percentOfRatedEndurance) =>
        Math.Clamp(percentOfRatedEndurance, 0, 100) / 100.0;

    /// <summary>
    /// The ring numeral: one decimal, always (the prototype's p.toFixed(1)).
    /// </summary>
    public static string FormatWearPercent(double percentOfRatedEndurance) =>
        percentOfRatedEndurance.ToString("0.0", CultureInfo.InvariantCulture);

    // ---------- TB/day trend ----------

    /// <summary>The multiplier over the prior-day average that counts as "accelerating".</summary>
    private const double AcceleratingFactor = 1.25;

    /// <summary>
    /// The trend for a series of COMPLETE days' TB/day totals (the partial
    /// current day is NOT in the series - it is the "now" figure). The latest
    /// day is compared against the average of all the days before it: above
    /// 1.25x the average is accelerating; anything else steady. Fewer than
    /// two days: no honest trend yet.
    /// </summary>
    public static TrendMark EvaluateTrend(IReadOnlyList<double> completeDaysTbPerDay)
    {
        if (completeDaysTbPerDay.Count < 2)
        {
            return TrendMark.None;
        }

        double latest = completeDaysTbPerDay[^1];
        double baseline = completeDaysTbPerDay.Take(completeDaysTbPerDay.Count - 1).Average();
        return latest > baseline * AcceleratingFactor
            ? TrendMark.Accelerating
            : TrendMark.Steady;
    }

    /// <summary>The trend mark's text (the prototype's vocabulary; None is silent).</summary>
    public static string TrendText(TrendMark mark) => mark switch
    {
        TrendMark.Accelerating => "▲ accelerating",
        TrendMark.Steady => "— steady",
        _ => string.Empty,
    };

    /// <summary>
    /// The sparkline row's "now" figure: today's TB/day, in TB above 0.1 and
    /// in GB below it (a 0.02 TB/day figure reads as noise; the honest unit
    /// carries the value). Value and unit come back as a pair for the view.
    /// </summary>
    public static (string Value, string Unit) TbPerDayNow(double tbPerDay) => tbPerDay >= 0.1
        ? (tbPerDay.ToString("0.0", CultureInfo.InvariantCulture), "TB/day now")
        : ((tbPerDay * 1000).ToString("0.#", CultureInfo.InvariantCulture), "GB/day now");

    /// <summary>
    /// Shown in place of a sparkline when the drive does not yet have two
    /// complete days of history (hand-check round 1: a one-complete-day series
    /// drew a two-point fragment - a line running down to a lone dot - which
    /// read as a stray mark, not as history).
    /// </summary>
    public const string SparklinePendingNote = "No sparkline yet - it needs two full days of history.";

    // ---------- sparkline geometry ----------

    /// <summary>
    /// Sparkline points for a series of daily values, min/max-normalised into
    /// a w x h box - the prototype's spark(): x spans the box, y leaves a 2px
    /// margin top and bottom, and a flat series (max == min) sits at the
    /// bottom instead of dividing by zero. Fewer than two values: no line.
    /// </summary>
    public static IReadOnlyList<(double X, double Y)> SparklinePoints(
        IReadOnlyList<double> values,
        double width,
        double height)
    {
        if (values.Count < 2)
        {
            return [];
        }

        double min = values.Min();
        double max = values.Max();
        double span = (max - min) == 0 ? 1 : (max - min);

        var points = new List<(double X, double Y)>(values.Count);
        for (int i = 0; i < values.Count; i++)
        {
            double x = i / (double)(values.Count - 1) * width;
            double y = height - 2 - ((values[i] - min) / span) * (height - 4);
            points.Add((x, y));
        }

        return points;
    }

    // ---------- drive-card figures ----------

    /// <summary>
    /// A written total in decimal TB, switching to whole GB below 1 TB (the
    /// HDD path's figure; WearCopy keeps the same switch for the Simple view).
    /// </summary>
    public static string FormatTbTotal(double tb) =>
        tb >= 1
            ? $"{tb.ToString("0.0", CultureInfo.InvariantCulture)} TB"
            : $"{(tb * 1000).ToString("0", CultureInfo.InvariantCulture)} GB";

    /// <summary>The ring's sub-label: the drive's rated endurance, in TB.</summary>
    public static string TbwSubLabel(double ratedTbwTb) =>
        $"of {ratedTbwTb.ToString("0.#", CultureInfo.InvariantCulture)} TB TBW";

    /// <summary>
    /// The TBW-path facts line (the prototype's fact1): written total against
    /// the rating (or the endurance percentage when no totals are reported),
    /// power-on hours, and the drive's own health verdict. Missing figures
    /// are omitted honestly; health always says something (unknown included).
    /// </summary>
    public static string TbwFactsLine(WearInfo wear)
    {
        var parts = new List<string>();

        if (wear.WrittenTb is double writtenTb && wear.RatedTbwTb is double ratedTbwTb)
        {
            parts.Add($"{writtenTb.ToString("0.#", CultureInfo.InvariantCulture)} / {ratedTbwTb.ToString("0.#", CultureInfo.InvariantCulture)} TB written");
        }
        else if (wear.PercentOfRatedEndurance is double percent)
        {
            parts.Add($"{percent.ToString("0.0", CultureInfo.InvariantCulture)}% of rated endurance used");
        }

        if (wear.PowerOnHours is long powerOnHours)
        {
            parts.Add($"{powerOnHours.ToString("N0", CultureInfo.InvariantCulture)} h power-on");
        }

        parts.Add($"health {HealthWord(wear.HealthPassed)}");
        return string.Join(" · ", parts);
    }

    /// <summary>
    /// The HDD fallback's facts line (no TBW rating): the drive's own health
    /// verdict is the honest figure to show.
    /// </summary>
    public static string HddFactsLine(WearInfo wear) => $"Health: {HealthWord(wear.HealthPassed)}";

    private static string HealthWord(bool? healthPassed) => healthPassed switch
    {
        true => "Passed",
        false => "Failed",
        _ => "unknown",
    };

    /// <summary>Shown on a drive card before the first hourly SMART sample lands.</summary>
    public const string WearPendingNote = "No SMART data yet - the first hourly sample is pending.";

    /// <summary>Shown on a drive card when SMART could not be read this cycle.</summary>
    public const string WearUnavailableNote = "SMART could not be read for this drive.";

    /// <summary>Shown on a drive card when the report says SMART is switched
    /// off on the drive itself (ticket #12) - a stable drive-level state, not
    /// a read failure. The jargon rule's one exception: the user's own words
    /// for the state - and nothing else. Ticket #12's refinement: the guidance
    /// text (elevated prompt / vendor tool) is gone; the note pairs with an
    /// [Enable] button (WearCopy.EnableButtonLabel) that asks for admin rights
    /// and turns SMART back on. The app never runs -s on any other path.</summary>
    public const string SmartDisabledNote = "SMART is switched off on this drive";

    /// <summary>
    /// The note for a drive whose SMART could not be read this cycle: the
    /// switched-off note when the report said SMART is disabled on the drive
    /// itself (ticket #12), the generic read-failure note otherwise. The
    /// decision lives here at the copy seam so both card builders (drive
    /// cards and named-device cards) say the same thing.
    /// </summary>
    public static string WearUnavailableNoteFor(WearInfo wear) =>
        wear.SmartSupport == SmartSupportState.Disabled
            ? SmartDisabledNote
            : WearUnavailableNote;

    /// <summary>Shown on a drive card when SMART reports nothing numeric (no percentage, no totals).</summary>
    public const string NoWearFiguresNote = "No wear figures reported for this drive.";

    // ---------- empty states (honest notes while data is still gathering) ----------

    public const string NoWritersNote = "No writers recorded in the last 24 hours.";
    public const string NoIncidentsNote = "No incidents yet - your drives are quiet.";
    public const string NoExposuresNote = "No exposure findings so far.";
    public const string NoFootprintNote = "The watchdog has not measured its own footprint yet.";

    /// <summary>The ring sub-label when the drive has a percentage but no curated TBW rating.</summary>
    public const string RatedEnduranceSubLabel = "of rated endurance";

    // ---------- leaderboard figures ----------

    /// <summary>The GB/day figure's numeral (one decimal; the unit is its own label).</summary>
    public static string FormatGbPerDayValue(double bytes) =>
        (bytes / 1_000_000_000).ToString("0.0", CultureInfo.InvariantCulture);

    /// <summary>The "right now" MB/s figure's numeral (one decimal).</summary>
    public static string FormatMbPerSecondValue(double bytesPerSecond) =>
        (bytesPerSecond / 1_000_000).ToString("0.0", CultureInfo.InvariantCulture);

    /// <summary>
    /// The leaderboard bar's fraction of the track: this writer's GB/day over
    /// the top writer's. Clamped to the track; no writers yet means no bar.
    /// </summary>
    public static double BarFraction(double gbPerDay, double maxGbPerDay) =>
        maxGbPerDay <= 0 ? 0 : Math.Clamp(gbPerDay / maxGbPerDay, 0, 1);

    /// <summary>
    /// The bar scale's floor in GB/day. The scale is the top writer's figure,
    /// but never less than this: a 0.04 GB/day top writer would otherwise fill
    /// the whole track while its label rounds to 0.0 (hand-check round 1). The
    /// floor keeps every "0.0" row at a visibly partial bar.
    /// </summary>
    public const double LeaderboardScaleFloorGbPerDay = 1.0;

    /// <summary>The documented bar scale: the top writer's GB/day, floored.</summary>
    public static double LeaderboardScaleGbPerDay(double maxGbPerDay) =>
        Math.Max(maxGbPerDay, LeaderboardScaleFloorGbPerDay);

    /// <summary>
    /// The note under the leaderboard heading: it documents the bar maximum,
    /// so every bar's fraction reads against a stated figure (the value-label
    /// rule; hand-check round 1's homogeneity pass).
    /// </summary>
    public static string LeaderboardBarScaleNote(double scaleGbPerDay) =>
        $"Each bar is that writer's share of {scaleGbPerDay.ToString("0.#", CultureInfo.InvariantCulture)} GB/day.";

    // ---------- incident timeline vocabulary ----------

    /// <summary>The timeline's kind chip text (the prototype's KIND_CHIP vocabulary).</summary>
    public static string IncidentKindText(IncidentKind kind) => kind switch
    {
        IncidentKind.SignatureMatch => "Signature",
        _ => "Anomaly", // generic kinds: sustained idle write, daily budget
    };

    /// <summary>
    /// The timeline's severity word: an open Signature-confirmed problem is
    /// Active (red), an open generic anomaly is Watch (amber); a dismissed
    /// episode of either is Resolved (green).
    /// </summary>
    public static string IncidentSeverityWord(IncidentSeverity severity, bool isOpen)
    {
        if (!isOpen)
        {
            return "Resolved";
        }

        return severity == IncidentSeverity.KnownProblem ? "Active" : "Watch";
    }

    /// <summary>
    /// The timeline item's title: what happened, naming the subject. The
    /// Signature variant carries the feed's plain-language note (e.g. "known
    /// NVIDIA graphics driver bug") when the App can resolve it.
    /// </summary>
    public static string IncidentTitle(IncidentEpisode episode, string? softwareNote) => episode.Kind switch
    {
        IncidentKind.SustainedIdleWrite =>
            $"Sustained idle writes on {episode.Drive ?? "an unknown drive"}",
        IncidentKind.DailyBudgetExceeded =>
            $"{episode.Subject} exceeded its daily write budget",
        _ => softwareNote is not null
            ? $"{episode.Subject} - {softwareNote}"
            : $"{episode.Subject} - signature match",
    };

    /// <summary>
    /// The timeline item's body: who was behind the episode and where, in
    /// technical terms (the Advanced view serves power users).
    /// </summary>
    public static string IncidentBody(IncidentEpisode episode)
    {
        if (episode.Kind == IncidentKind.DailyBudgetExceeded)
        {
            var budget = "Rolling 24-hour total crossed the per-process budget.";
            return episode.TopWriterProcess != episode.Subject
                ? $"{budget} Biggest writer: {episode.TopWriterProcess}."
                : budget;
        }

        string writer = episode.TopWriterProcess == DetectionEngine.UnknownWriter
            ? "unknown"
            : episode.TopWriterProcess;
        return episode.Drive is { } drive
            ? $"Biggest writer: {writer} · on drive {drive}"
            : $"Biggest writer: {writer}";
    }

    /// <summary>
    /// The lifecycle marks (ticket #7's episode fields): when the episode
    /// opened, its last re-fire, and its dismissal. <paramref name="formatTime"/>
    /// renders an instant for the meta line (the App passes the local-time
    /// formatter); marks that did not happen are simply absent.
    /// </summary>
    public static string IncidentLifecycleLine(IncidentEpisode episode, Func<DateTimeOffset, string> formatTime)
    {
        var parts = new List<string> { $"Opened {formatTime(episode.OpenedUtc)}" };

        if (episode.LastSeenUtc is { } lastSeen && lastSeen != episode.OpenedUtc)
        {
            parts.Add($"last seen {formatTime(lastSeen)}");
        }

        if (episode.DismissedUtc is { } dismissed)
        {
            parts.Add($"dismissed {formatTime(dismissed)}");
        }

        return string.Join(" · ", parts);
    }

    /// <summary>
    /// A timeline instant rendered for humans: local time, "MMM d, HH:mm"
    /// (invariant - the UI is English-only by spec, and figures stay stable).
    /// </summary>
    public static string FormatTimelineTime(DateTimeOffset utc) =>
        utc.ToLocalTime().ToString("MMM d, HH:mm", CultureInfo.InvariantCulture);

    // ---------- budget-incident attribution detail (ticket #25) ----------

    /// <summary>
    /// How many top volumes / top files a budget incident's detail shows: the
    /// timeline row stays compact; the engine's projection carries the full
    /// lists (the per-writer drill-down is #26's surface).
    /// </summary>
    public const int AttributionDetailTopCount = 3;

    /// <summary>
    /// The attribution figure's wording: GB above 1 GB, MB below, one decimal
    /// (the honest units the footprint figures use), combined as "11.8 GB".
    /// ONE shared formatter for both surfaces (the SignatureNote precedent,
    /// code-review finding): the Simple view's drive mention renders the same
    /// figure through the same helper (<see cref="AttributionFigures"/>), so
    /// the two views can never drift.
    /// </summary>
    public static string FormatAttributionBytes(long bytes) => AttributionFigures.Format(bytes);

    /// <summary>
    /// The volume line of a daily-budget incident's detail (ticket #25): the
    /// top volumes over the rolling 24 h window, biggest first. Null when the
    /// window carries no volumes for the process - the row keeps today's copy
    /// (the no-data case falls back cleanly). A null drive (a path with no
    /// drive-letter root) renders as "unknown": attribution degrades to
    /// unknown, never to a wrong drive.
    /// </summary>
    public static string? BudgetVolumeDetail(ProcessAttribution? attribution) =>
        attribution is null || attribution.Volumes.Count == 0
            ? null
            : "Top volumes: " + string.Join(", ", attribution.Volumes
                .Take(AttributionDetailTopCount)
                .Select(v => $"{v.Drive ?? "unknown"} {FormatAttributionBytes(v.WriteBytes)}"));

    /// <summary>
    /// The file line of a daily-budget incident's detail (ticket #25): the
    /// top files over the rolling 24 h window, biggest first - "the log a
    /// driver rewrites every second" (user story 16). Null when the window
    /// carries no files for the process - the row keeps today's copy.
    /// </summary>
    public static string? BudgetFileDetail(ProcessAttribution? attribution) =>
        attribution is null || attribution.Files.Count == 0
            ? null
            : "Top files: " + string.Join(", ", attribution.Files
                .Take(AttributionDetailTopCount)
                .Select(f => $"{f.FilePath} {FormatAttributionBytes(f.WriteBytes)}"));

    // ---------- Deep-scan control + writer drill-down (ticket #26) ----------
    //
    // The Advanced view's power-user surface for Deep scan: the enable
    // control's vocabulary (leaderboard-adjacent placement), the standing
    // best-effort note + its degraded variant (user stories 12 + 13), and the
    // per-writer drill-down's strings (user stories 9-11). Glossary rule:
    // "Deep scan" is the feature name; the avoid-list (ETW mode, full scan,
    // trace mode) and the internal machinery words (collector, session,
    // provider, elevation) never appear - the user's words are "admin rights"
    // / "admin prompt". The glossary-safety test pins this.

    /// <summary>The control's heading (the feature's own name, per the glossary).</summary>
    public const string DeepScanHeading = "Deep scan";

    /// <summary>
    /// The off-state disclosure (user stories 2 + 3): what the feature does,
    /// and what Windows will do on Enable - ONE admin prompt, ONE per-user
    /// sign-in task - so the user consents with full knowledge. Reversible.
    /// </summary>
    public const string DeepScanOffDisclosure =
        "Shows which files and volumes writes land on. Enabling asks Windows for admin rights once and adds a per-user task that resumes Deep scan at sign-in. You can turn it off any time.";

    /// <summary>On + the attribution source connected: the feature works.</summary>
    public const string DeepScanOnStatus = "Deep scan is on - attributing writes to files and volumes.";

    /// <summary>
    /// On but the attribution source is not connected right now (it outlives
    /// app restarts; the app reconnects): an honest state, never a fake
    /// "working".
    /// </summary>
    public const string DeepScanOnNotRunningStatus =
        "Deep scan is on, but not attributing right now; the app is reconnecting.";

    /// <summary>The Enable flow's wait state: the admin prompt is the user's
    /// to answer (the click already happened; nothing is retried).</summary>
    public const string DeepScanAwaitingPromptStatus =
        "Waiting - the admin prompt is open. Approve it to turn Deep scan on.";

    /// <summary>The Disable flow's wait state (fast: no prompt, just the stop).</summary>
    public const string DeepScanTurningOffStatus = "Turning Deep scan off...";

    /// <summary>Defensive fallback: busy with no flow message (the flows always
    /// set one; this keeps the line honest if one ever does not).</summary>
    public const string DeepScanBusyFallbackStatus = "Deep scan is changing...";

    /// <summary>
    /// The cancelled-prompt outcome (user story 4): Deep scan needs elevation
    /// - said plainly - stays off, and the elevation is NEVER retried
    /// automatically (the SmartEnableLauncher precedent).
    /// </summary>
    public const string DeepScanCancelledStatus =
        "Deep scan needs admin rights. The prompt was cancelled - it stays off and will not be retried automatically.";

    /// <summary>
    /// The failed-setup outcome: nothing changed, and the always-on watching
    /// is unaffected (the rate tier's words: "regular write watching").
    /// </summary>
    public const string DeepScanFailedStatus =
        "Deep scan could not be set up - it stays off. Regular write watching is unaffected.";

    /// <summary>
    /// The Disable flow's rare edge: Deep scan is off, but the sign-in task
    /// could not be removed automatically (the collector is already gone AND
    /// the non-elevated removal is denied). Reported honestly - never a lie
    /// that everything is clean.
    /// </summary>
    public const string DeepScanDisableFailedStatus =
        "Deep scan is off, but the sign-in task could not be removed automatically - it may remain in Task Scheduler.";

    /// <summary>The control's action labels + their screen-reader names.</summary>
    public const string DeepScanEnableButtonLabel = "Enable";
    public const string DeepScanEnableUiaName = "Enable Deep scan";
    public const string DeepScanDisableButtonLabel = "Disable";
    public const string DeepScanDisableUiaName = "Turn Deep scan off";

    /// <summary>
    /// The standing best-effort note (user story 12): wherever file figures
    /// show, the figures are approximate BY NATURE - a standing sentence,
    /// amber, not a per-row warning.
    /// </summary>
    public const string BestEffortNote = "Best-effort figures - file attribution can miss some writes.";

    /// <summary>
    /// The DEGRADED variant (user story 13): events are ACTUALLY being lost
    /// right now (the loss signal drove it) - a distinct state, so the user
    /// knows when to distrust the detail instead of the app.
    /// </summary>
    public const string BestEffortNoteDegraded =
        "Some writes are not being recorded right now - file figures may be incomplete.";

    /// <summary>The standing note for the current state (loss-signal driven).</summary>
    public static string BestEffortNoteFor(bool degraded) =>
        degraded ? BestEffortNoteDegraded : BestEffortNote;

    /// <summary>
    /// The drill-down's title: the clicked writer's own name (the row's PDH
    /// instance form, as shown in the leaderboard) - user story 9.
    /// </summary>
    public static string DrillDownTitle(string writerName) => $"Where {writerName}'s writes land";

    /// <summary>The drill-down's figure basis: the rolling window's span.</summary>
    public const string DrillDownWindowNote = "Last 24 hours";

    public const string DrillDownVolumesHeading = "By volume";
    public const string DrillDownFilesHeading = "By file";

    /// <summary>
    /// The drill-down's volume line (user story 10): the WHOLE volume list -
    /// the timeline's top-3 cut is the timeline's (the projection carries the
    /// full lists for this surface) - in the leaderboard's file units (GB
    /// above 1 GB, MB below). A null drive renders "unknown" (never a wrong
    /// drive). Null when there are no volumes.
    /// </summary>
    public static string? DrillDownVolumesText(IReadOnlyList<VolumeTotal> volumes) =>
        volumes.Count == 0
            ? null
            : string.Join(", ", volumes
                .Select(v => $"{v.Drive ?? "unknown"} {FormatAttributionBytes(v.WriteBytes)}"));

    /// <summary>
    /// How many files the drill-down's list shows before the honest cap note
    /// (the aggregator's per-process cap is ~200; the panel stays readable -
    /// and SAYS what it cut, never a silent drop).
    /// </summary>
    public const int DrillDownMaxFiles = 10;

    /// <summary>The cap note: the top cut, stated.</summary>
    public static string DrillDownFilesShownNote(int shown, int total) =>
        $"Showing the top {shown} of {total} files.";

    /// <summary>The honest empty state: no in-window file detail for THIS
    /// writer (Deep scan off, or nothing above the floor in the window).</summary>
    public static string DrillDownNoDataNote(string writerName) =>
        $"No file detail for {writerName} in the last 24 hours.";

    /// <summary>
    /// The empty state's companion (shown only while Deep scan is off): what
    /// the feature would show - the discovery the control offers.
    /// </summary>
    public const string DrillDownEnableHint =
        "Deep scan attributes writes to files and volumes - enable it to see them.";

    /// <summary>
    /// The drill-down panel's close action + its screen-reader name.
    /// </summary>
    public const string DrillDownCloseButtonLabel = "Close";
    public const string DrillDownCloseUiaName = "Close file detail";

    /// <summary>
    /// The leaderboard row's screen-reader help text (ticket #26): the row
    /// is ONE click target opening the writer's drill-down.
    /// </summary>
    public const string DrillDownRowHelpText =
        "Show which files and volumes this writer's writes land on";

    // ---------- exposure panel ----------

    /// <summary>
    /// The exposure table's state word: vendor-confirmed bugs are AFFECTED
    /// (red); report-based complaints are WATCH (amber).
    /// </summary>
    public static string ExposureStateWord(bool vendorConfirmed) => vendorConfirmed ? "AFFECTED" : "WATCH";

    // ---------- Self-footprint panel ----------

    /// <summary>
    /// The dogfooding claim (user story 32): the panel's figures are produced
    /// by the same counters the app watches - verifiable, not a promise.
    /// </summary>
    public const string SelfFootprintNote = "Measured with the same counters SSD Watchdog watches.";

    /// <summary>Today's Self-footprint numeral, in the honest unit (GB above 1 GB, MB below).</summary>
    public static string FootprintTodayValue(double bytes) => bytes >= 1_000_000_000
        ? (bytes / 1_000_000_000).ToString("0.0", CultureInfo.InvariantCulture)
        : (bytes / 1_000_000).ToString("0.0", CultureInfo.InvariantCulture);

    /// <summary>
    /// Today's figure's unit label: a TODAY TOTAL, not a rate (issue #8
    /// follow-up - "MB/day" read like a rate; the Simple-view footer's
    /// "MB today" phrasing is the honest one).
    /// </summary>
    public static string FootprintTodayUnit(double bytes) =>
        bytes >= 1_000_000_000 ? "GB today" : "MB today";

    /// <summary>The cumulative Self-footprint numeral (the stored daily totals).</summary>
    public static string FootprintTotalValue(double bytes) => bytes >= 1_000_000_000
        ? (bytes / 1_000_000_000).ToString("0.0", CultureInfo.InvariantCulture)
        : (bytes / 1_000_000).ToString("0.0", CultureInfo.InvariantCulture);

    /// <summary>The cumulative figure's unit label, carrying the day count.</summary>
    public static string FootprintTotalUnit(double bytes, int days)
    {
        string unit = bytes >= 1_000_000_000 ? "GB" : "MB";
        return $"{unit} / {days} {(days == 1 ? "day" : "days")}";
    }

    // ---------- panel headings and chips (the prototype's exact strings) ----------

    public const string LiveStripLabel = "WRITING NOW";

    public const string TopWritersHeading = "Top writers today · Runaway writers watch";
    public const string TimelineHeading = "Incident timeline";
    public const string ExposureHeading = "Exposure scan";
    public const string SelfFootprintHeading = "Self-footprint";

    /// <summary>The named-devices section's heading (code-review finding 7):
    /// the devices no drive-letter card covers. The section hides when there
    /// are none - on a fully mapped PC it simply is not there.</summary>
    public const string OtherDevicesHeading = "Other devices · no drive letter mapped";

    /// <summary>Chip texts (the prototype's chip vocabulary; tints live in the skin).</summary>
    public const string ChipSignatureMatch = "Signature match";
    public const string ChipAnomaly = "Anomaly";
    public const string ChipAllowlisted = "Allowlisted";
    public const string ChipSelf = "Self-footprint";
    public const string ChipContext = "Context";
    public const string ChipIdle = "writing while idle";

    /// <summary>
    /// The Deep-scan degraded chip (ticket #26, user story 13): a DISTINCT
    /// state marker - events are ACTUALLY being lost right now (the loss
    /// signal drives it) - beside the Deep-scan control. The screen-reader
    /// name says what is happening; the chip text stays short like the rest
    /// of the vocabulary.
    /// </summary>
    public const string ChipAttributionDegraded = "Attribution degraded";
    public const string ChipAttributionDegradedUiaName = "Attribution degraded - some writes are not being recorded";
}