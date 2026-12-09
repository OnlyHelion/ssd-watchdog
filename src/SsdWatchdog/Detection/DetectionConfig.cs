namespace SsdWatchdog.Detection;

/// <summary>
/// Detection settings. Defaults are the spec's Detection-model numbers:
/// sustained idle write rate at or above ~1 MB/s for at least ~10 minutes,
/// and a ~100 GB/day per-process budget.
///
/// Units are decimal SI: 1 MB = 1,000,000 bytes, 1 GB = 1,000,000,000 bytes
/// (drive-endurance ratings such as TBW are decimal, and the spec says "~").
///
/// Plain POCO with public setters so ticket #7 can externalise it to JSON
/// without restructuring; <see cref="Defaults"/> is the built-in baseline.
/// </summary>
public sealed class DetectionConfig
{
    /// <summary>Write rate (bytes/second) at or above which an idle drive counts as writing excessively.</summary>
    public double IdleWriteRateThresholdBytesPerSecond { get; init; } = 1_000_000;

    /// <summary>How long the idle write rate must stay at or above the threshold before an incident is raised.</summary>
    public TimeSpan SustainedIdleWriteDuration { get; init; } = TimeSpan.FromMinutes(10);

    /// <summary>Per-process writes (bytes) allowed in a rolling 24-hour window before a budget incident is raised.</summary>
    public double DailyBudgetBytes { get; init; } = 100_000_000_000;

    /// <summary>Processes that are known-normal and never flagged (spec: allowlist). Empty in v1 defaults.</summary>
    public IReadOnlySet<string> AllowlistedProcesses { get; init; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>The spec's default numbers.</summary>
    public static DetectionConfig Defaults { get; } = new();
}