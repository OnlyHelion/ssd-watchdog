using SsdWatchdog.Persistence;

namespace SsdWatchdog.Tests.Persistence;

/// <summary>
/// In-memory <see cref="IRollupStore"/> fake for the recorder seam: captures
/// what the recorder would hand the database, so tests assert on rows
/// (content), not on call counts. The real SQLite adapter has no dedicated
/// unit surface in v1 (spec: Testing Decisions) and is verified by a
/// documented manual run instead.
/// </summary>
internal sealed class FakeRollupStore : IRollupStore
{
    /// <summary>Process-minute rows that reached the store (batched per commit).</summary>
    public List<ProcessMinuteRollup> ProcessMinuteRows { get; } = [];

    /// <summary>Drive-day rows that reached the store (upserts, in commit order).</summary>
    public List<DriveDayRollup> DriveDayRows { get; } = [];

    /// <summary>SMART samples that reached the store (ticket #5's seam).</summary>
    public List<SmartHourlySample> SmartSamples { get; } = [];

    /// <summary>Incident rows that reached the store.</summary>
    public List<IncidentRollup> Incidents { get; } = [];

    /// <summary>Incident ids passed to DismissIncident.</summary>
    public List<string> DismissedIncidentIds { get; } = [];

    /// <summary>How many times retention ran (the recorder triggers it; the store does the deletes).</summary>
    public int RetentionRuns { get; private set; }

    /// <summary>Seeded per-day drive totals returned by GetDriveDayTotals (simulates a previous run's flushed rows).</summary>
    public Dictionary<long, Dictionary<string, long>> DriveDaySeed { get; } = [];

    /// <summary>Seeded self-footprint total returned by GetSelfFootprintDay (null = nothing stored).</summary>
    public long? SelfFootprintSeed { get; set; }

    /// <summary>Self-footprint totals written via SetSelfFootprintDay, in call order.</summary>
    public List<(long DayStart, long Bytes)> SelfFootprintWrites { get; } = [];

    public void CommitRollups(IReadOnlyList<ProcessMinuteRollup> processRows, IReadOnlyList<DriveDayRollup> driveRows)
    {
        ProcessMinuteRows.AddRange(processRows);
        DriveDayRows.AddRange(driveRows);
    }

    public void RecordSmartHourly(SmartHourlySample sample) => SmartSamples.Add(sample);

    public void RecordIncident(IncidentRollup incident) => Incidents.Add(incident);

    public void DismissIncident(string incidentId, DateTimeOffset dismissedUtc) => DismissedIncidentIds.Add(incidentId);

    public IReadOnlyDictionary<string, long> GetDriveDayTotals(long dayUtc) =>
        DriveDaySeed.TryGetValue(dayUtc, out var totals) ? totals : new Dictionary<string, long>();

    public long? GetSelfFootprintDay(long dayStartUtcEpochSeconds) => SelfFootprintSeed;

    public void SetSelfFootprintDay(long dayStartUtcEpochSeconds, long writeBytes) =>
        SelfFootprintWrites.Add((dayStartUtcEpochSeconds, writeBytes));

    public void RunRetention(DateTimeOffset nowUtc) => RetentionRuns++;
}