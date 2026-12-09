using SsdWatchdog.Detection;

namespace SsdWatchdog.Monitoring;

/// <summary>
/// Who is writing right now (ticket #8): one monitor tick's per-process write
/// rates plus the composite idle signal. Published to the UI alongside the
/// DetectionResult - the Advanced view's "Writing now" strip and the
/// leaderboard's "MB/s right now" figure ride on it. The idle flag is what
/// makes a writer's row amber ("writing while idle").
/// </summary>
/// <param name="Processes">The tick's per-process write rates (allowlist-enriched).</param>
/// <param name="IsIdle">The composite idle signal at sample time.</param>
/// <param name="TimestampUtc">When the tick was sampled.</param>
public sealed record LiveWritesSnapshot(
    IReadOnlyList<ProcessWriteRate> Processes,
    bool IsIdle,
    DateTimeOffset TimestampUtc);