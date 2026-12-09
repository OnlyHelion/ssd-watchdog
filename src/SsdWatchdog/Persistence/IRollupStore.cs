namespace SsdWatchdog.Persistence;

/// <summary>One process's writes in one UTC minute - a rollup row.</summary>
/// <param name="MinuteUtc">Epoch minutes since the Unix epoch, UTC (the row's time bucket).</param>
/// <param name="ProcessName">Process instance name as reported by the counter, lowercased.</param>
/// <param name="WriteBytes">Bytes written in that minute (already floor-filtered by the recorder).</param>
public readonly record struct ProcessMinuteRollup(long MinuteUtc, string ProcessName, long WriteBytes);

/// <summary>One drive's writes on one UTC day - a rollup row.</summary>
/// <param name="DayUtc">Epoch days since the Unix epoch, UTC (the row's time bucket).</param>
/// <param name="Drive">Drive instance name as reported by the counter (e.g. "C:").</param>
/// <param name="WriteBytes">Bytes written on that day (running total upserted as the day progresses).</param>
public readonly record struct DriveDayRollup(long DayUtc, string Drive, long WriteBytes);

/// <summary>
/// One drive's hourly SMART sample. The ingestion seam ticket #5's SMART
/// sampler feeds (the sampler exists - Smart/SmartSamplingLoop - but is not
/// wired to this seam yet; that wiring is the documented follow-up).
/// Nullable fields mirror "SMART degrades gracefully": a field
/// the reader could not obtain is null, never zero.
/// </summary>
/// <param name="HourUtc">Epoch hours since the Unix epoch, UTC.</param>
/// <param name="DriveKey">Stable drive identity (same key space as <see cref="DriveDayRollup.Drive"/>).</param>
/// <param name="PercentageUsed">Wear as a percentage of rated endurance, when known.</param>
/// <param name="DataUnitsWritten">NVMe Data Units Written (512,000-byte units), when known.</param>
/// <param name="SmartPassed">SMART health assessment, when known.</param>
/// <param name="TemperatureC">Temperature in Celsius, when known.</param>
/// <param name="PowerOnHours">Power-on hours, when known.</param>
public sealed record SmartHourlySample(
    long HourUtc,
    string DriveKey,
    int? PercentageUsed,
    long? DataUnitsWritten,
    bool? SmartPassed,
    int? TemperatureC,
    long? PowerOnHours);

/// <summary>
/// One incident row. Incidents persist until dismissed (spec: user story 18);
/// unlike the rollup tables this one legitimately UPDATEs on dismiss - the
/// append-only rule covers the rollups, retention deletes being the only
/// other writes here. <paramref name="PayloadJson"/> is a snapshot of the
/// engine's Incident for the timeline (ticket #8).
/// </summary>
public sealed record IncidentRollup(
    string Id,
    string? SignatureId,
    DateTimeOffset OpenedUtc,
    string? PayloadJson);

/// <summary>
/// The persistence boundary (ticket #6): append-only rollups, the SMART
/// ingestion seam, incident history, and retention. The SQLite adapter is a
/// thin implementation behind this interface with NO dedicated unit-test
/// surface in v1 (spec: Testing Decisions - engine-seam-only); engine-side
/// tests fake this interface. All methods are best-effort: the production
/// adapter may fail (disk, locks) and callers treat persistence as
/// non-fatal - the watchdog keeps watching either way.
/// </summary>
public interface IRollupStore
{
    /// <summary>
    /// Commits one batch of rollup rows in a single transaction - the
    /// recorder's flush cycle. Process rows INSERT (append-only); drive rows
    /// UPSERT the running daily total. Either list may be empty.
    /// </summary>
    void CommitRollups(IReadOnlyList<ProcessMinuteRollup> processRows, IReadOnlyList<DriveDayRollup> driveRows);

    /// <summary>Stores one hourly SMART sample (ticket #5's ingestion seam).</summary>
    void RecordSmartHourly(SmartHourlySample sample);

    /// <summary>Records an incident as opened (history for the timeline, ticket #8).</summary>
    void RecordIncident(IncidentRollup incident);

    /// <summary>Marks an incident dismissed. Not wired in v1 (no dismiss UI yet); the timeline ticket uses it.</summary>
    void DismissIncident(string incidentId, DateTimeOffset dismissedUtc);

    /// <summary>
    /// Stored per-drive totals for one UTC day (empty when nothing is stored).
    /// The recorder seeds its running day totals from this so a mid-day
    /// restart does not lose the day's figure.
    /// </summary>
    IReadOnlyDictionary<string, long> GetDriveDayTotals(long dayUtc);

    /// <summary>Stored self-footprint total for one local day (null when not stored).</summary>
    long? GetSelfFootprintDay(long dayStartUtcEpochSeconds);

    /// <summary>Persists the self-footprint total for one local day (upsert).</summary>
    void SetSelfFootprintDay(long dayStartUtcEpochSeconds, long writeBytes);

    /// <summary>
    /// Retention cleanup: deletes rollup rows older than the configured
    /// windows (PK-range deletes; incidents are never deleted) and reclaims
    /// freed pages with a bounded incremental_vacuum - never a heavy full
    /// VACUUM (that would fight the self-footprint goal).
    /// </summary>
    void RunRetention(DateTimeOffset nowUtc);
}