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
    /// <see cref="Allowlist"/>.
    ///
    /// The default seeds ONE conservative entry - System: pagefile,
    /// hibernation-file and crash-dump writes are System-owned and are the
    /// classic false-positive source on an idle PC. Name-only on purpose:
    /// System has no single image path, so a path requirement would never
    /// match. Browsers are deliberately NOT seeded - the curated feed watches
    /// a browser extension (Adobe Acrobat) as a real known bug, and a blanket
    /// browser entry would mask it. The masking trade-off and how to add
    /// entries live in the README's Configuration section. An admin's file
    /// REPLACES this list: an explicit (even empty) "allowlist" section in
    /// config.json is the user's truth; the seed applies only when the
    /// section is absent (first run).
    /// </summary>
    public IReadOnlyList<AllowlistEntry> Allowlist { get; init; } =
    [
        new("System", Note: "pagefile / hibernation file / crash dumps"),
    ];

    /// <summary>The spec's default numbers.</summary>
    public static DetectionConfig Defaults { get; } = new();
}