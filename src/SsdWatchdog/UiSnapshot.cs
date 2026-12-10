using SsdWatchdog.Detection;
using SsdWatchdog.Monitoring;
using SsdWatchdog.Persistence;
using SsdWatchdog.Smart;

namespace SsdWatchdog;

/// <summary>
/// Everything the main window needs for one publish (ticket #8): the engine's
/// DetectionResult plus the Advanced view's feeds - the tick's live write
/// rates, the leaderboard projection, the incident timeline, the per-drive
/// day history (trend + sparkline), the Self-footprint figures, and the
/// per-device wear reports (code-review finding 7: the named-devices section
/// for devices no drive letter maps to). Built on the monitor thread (locked
/// engine/store surfaces only) and marshalled to the UI thread as one
/// immutable object - the views stay thin projections.
/// </summary>
public sealed record UiSnapshot(
    DetectionResult Result,
    bool DriveSignalHealthy,
    /// <summary>Bytes this app has written since local midnight; null while the meter is not measuring.</summary>
    long? SelfFootprintTodayBytes,
    LiveWritesSnapshot Live,
    /// <summary>Per-process rolling-24h totals (the leaderboard's figures).</summary>
    IReadOnlyList<ProcessWriteTotal> ProcessTotals,
    /// <summary>Incident episodes, newest first (open + dismissed history).</summary>
    IReadOnlyList<IncidentEpisode> Timeline,
    /// <summary>
    /// The engine's attribution projection (ticket #25): per-process top
    /// volumes/files over the rolling 24 h window - the figures a daily-budget
    /// timeline row's detail carries. Empty without Deep-scan data; the rows
    /// then keep today's rendering.
    /// </summary>
    IReadOnlyList<ProcessAttribution> Attribution,
    /// <summary>Per-drive/day totals for the trend/sparkline (empty without persistence).</summary>
    IReadOnlyList<DriveDayRollup> DriveDays,
    /// <summary>Stored Self-footprint daily totals, oldest first (the cumulative figure).</summary>
    IReadOnlyList<SelfFootprintDay> SelfFootprintDays,
    /// <summary>Per-device wear reports from the latest SMART feed (the named-devices section).</summary>
    IReadOnlyList<DeviceWearReport> DeviceWearReports);