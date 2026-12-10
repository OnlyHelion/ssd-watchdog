namespace SsdWatchdog.Monitoring;

/// <summary>
/// Settings for the platform adapters (sampling cadence, idle composition).
/// Plain POCO so ticket #7 can externalise it to JSON alongside
/// <see cref="Detection.DetectionConfig"/>.
/// </summary>
public sealed class MonitoringConfig
{
    /// <summary>How often the sampler and idle detector run.</summary>
    public TimeSpan SampleInterval { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>Input counts as idle once no keyboard/mouse event for this long.</summary>
    public TimeSpan InputIdleThreshold { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>CPU lull: % Idle Time (_Total) at or above this percentage.</summary>
    public double LullCpuIdlePercent { get; init; } = 90;

    /// <summary>Disk lull: PhysicalDisk % Idle Time (_Total) at or above this percentage.</summary>
    public double LullDiskIdlePercent { get; init; } = 90;

    /// <summary>Consecutive qualifying samples before the lull side of the idle signal turns on (~2 min at 10 s sampling).</summary>
    public int LullEnterSamples { get; init; } = 12;

    /// <summary>Consecutive violating samples before the lull turns off (hysteresis - brief gaps must not flap).</summary>
    public int LullExitSamples { get; init; } = 3;

    /// <summary>How often SMART is sampled (spec: hourly).</summary>
    public TimeSpan SmartSamplingInterval { get; init; } = TimeSpan.FromHours(1);

    /// <summary>Delay before the first SMART sample after start-up, so it never
    /// competes with start-up (the write-rate sampler primes first). 30 s, not
    /// 10: the first cycle is when transient read failures cluster (ticket
    /// #11's evidence - both unreadable first cycles were the +10 s one); a
    /// longer settle gives the system room, and the loop's in-cycle retry
    /// covers what still slips through.</summary>
    public TimeSpan SmartInitialSampleDelay { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// How often the exposure scan re-runs (ticket #4). The first run happens
    /// at startup; version detection is slow-ish (WMI/registry), so this is a
    /// background cadence, never on the UI thread.
    /// </summary>
    public TimeSpan ExposureScanInterval { get; init; } = TimeSpan.FromHours(6);

    /// <summary>How often the artifact watcher re-checks known artifact locations (ticket #4).</summary>
    public TimeSpan ArtifactCheckInterval { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>An artifact counts as active when it was written within this window (ticket #4).</summary>
    public TimeSpan ArtifactActivityWindow { get; init; } = TimeSpan.FromSeconds(60);

    public static MonitoringConfig Defaults { get; } = new();
}