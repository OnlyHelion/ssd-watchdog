using SsdWatchdog.Persistence;

namespace SsdWatchdog.Tests.Persistence;

/// <summary>
/// In-memory <see cref="IRollupStore"/> fake for the persistence seams
/// (recorder + Deep-scan aggregator): captures what would reach the database,
/// so tests assert on rows (content), not on call counts. The real SQLite
/// adapter has no dedicated unit surface in v1 (spec: Testing Decisions) and
/// is verified by a documented manual run instead.
/// </summary>
internal sealed class FakeRollupStore : IRollupStore
{
    /// <summary>Process-minute rows that reached the store (batched per commit).</summary>
    public List<ProcessMinuteRollup> ProcessMinuteRows { get; } = [];

    /// <summary>Drive-day rows that reached the store (upserts, in commit order).</summary>
    public List<DriveDayRollup> DriveDayRows { get; } = [];

    /// <summary>File-level (Deep-scan) rows that reached the store (batched per commit, in commit order).</summary>
    public List<FileMinuteRollup> FileMinuteRows { get; } = [];

    /// <summary>Seeded file-level rows returned by GetFileMinutes (simulates a previous run's flushed rows).</summary>
    public List<FileMinuteRollup> FileMinutesSeed { get; } = [];

    /// <summary>SMART samples that reached the store (ticket #5's seam).</summary>
    public List<SmartHourlySample> SmartSamples { get; } = [];

    /// <summary>How many times retention ran (the recorder triggers it; the store does the deletes).</summary>
    public int RetentionRuns { get; private set; }

    /// <summary>Seeded per-day drive totals returned by GetDriveDayTotals (simulates a previous run's flushed rows).</summary>
    public Dictionary<long, Dictionary<string, long>> DriveDaySeed { get; } = [];

    /// <summary>Seeded process-minute rows returned by GetProcessMinutes (simulates a previous run's flushed rows).</summary>
    public List<ProcessMinuteRollup> ProcessMinutesSeed { get; } = [];

    /// <summary>Seeded self-footprint total returned by GetSelfFootprintDay (null = nothing stored).</summary>
    public long? SelfFootprintSeed { get; set; }

    /// <summary>Self-footprint totals written via SetSelfFootprintDay, in call order.</summary>
    public List<(long DayStart, long Bytes)> SelfFootprintWrites { get; } = [];

    public void CommitRollups(IReadOnlyList<ProcessMinuteRollup> processRows, IReadOnlyList<DriveDayRollup> driveRows)
    {
        ProcessMinuteRows.AddRange(processRows);
        DriveDayRows.AddRange(driveRows);
    }

    public void CommitFileRollups(IReadOnlyList<FileMinuteRollup> fileRows) => FileMinuteRows.AddRange(fileRows);

    public IReadOnlyList<FileMinuteRollup> GetFileMinutes(long sinceMinuteUtc) =>
        FileMinutesSeed.Where(r => r.MinuteUtc >= sinceMinuteUtc).ToList();

    public void RecordSmartHourly(SmartHourlySample sample) => SmartSamples.Add(sample);

    public IReadOnlyDictionary<string, long> GetDriveDayTotals(long dayUtc) =>
        DriveDaySeed.TryGetValue(dayUtc, out var totals) ? totals : new Dictionary<string, long>();

    public IReadOnlyList<ProcessMinuteRollup> GetProcessMinutes(long sinceMinuteUtc) =>
        ProcessMinutesSeed.Where(r => r.MinuteUtc >= sinceMinuteUtc).ToList();

    public long? GetSelfFootprintDay(long dayStartUtcEpochSeconds) => SelfFootprintSeed;

    public void SetSelfFootprintDay(long dayStartUtcEpochSeconds, long writeBytes) =>
        SelfFootprintWrites.Add((dayStartUtcEpochSeconds, writeBytes));

    public void RunRetention(DateTimeOffset nowUtc) => RetentionRuns++;
}