namespace SsdWatchdog.Detection;

/// <summary>
/// Detection settings. Defaults are the spec's Detection-model numbers:
/// sustained idle write rate at or above ~1 MB/s for at least ~10 minutes,
/// and a ~100 GB/day per-process budget.
///
/// Units are decimal SI: 1 MB = 1,000,000 bytes, 1 GB = 1,000,000,000 bytes
/// (drive-endurance ratings such as TBW are decimal, and the spec says "~").
///
/// Ticket #7 externalises this POCO to the plain-JSON config file
/// (%LOCALAPPDATA%\SSD Watchdog\config.json - see the Config namespace);
/// <see cref="Defaults"/> is the built-in baseline the file starts from.
/// </summary>
public sealed class DetectionConfig
{
    /// <summary>Write rate (bytes/second) at or above which an idle drive counts as writing excessively.</summary>
    public double IdleWriteRateThresholdBytesPerSecond { get; init; } = 1_000_000;

    /// <summary>How long the idle write rate must stay at or above the threshold before an incident is raised.</summary>
    public TimeSpan SustainedIdleWriteDuration { get; init; } = TimeSpan.FromMinutes(10);

    /// <summary>Per-process writes (bytes) allowed in a rolling 24-hour window before a budget incident is raised.</summary>
    public double DailyBudgetBytes { get; init; } = 100_000_000_000;

    /// <summary>
    /// Known-normal writers that never raise alerts or incidents and are never
    /// named as a runaway writer (spec: allowlist; ticket #7). Identity matching
    /// normalises PDH instance names ("#N" suffixes, ".exe", casing) - see
    /// <see cref="Allowlist"/>. Empty in the v1 defaults.
    /// </summary>
    public IReadOnlyList<AllowlistEntry> Allowlist { get; init; } = [];

    /// <summary>The spec's default numbers.</summary>
    public static DetectionConfig Defaults { get; } = new();
}