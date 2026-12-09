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
/// One stored Self-footprint daily total (ticket #6's self_footprint_days row,
/// read back for the Advanced view's cumulative figure - ticket #8).
/// </summary>
/// <param name="DayStartUtcEpochSeconds">The local day's start, as epoch seconds (the table's key).</param>
/// <param name="WriteBytes">Bytes this app wrote on that local day.</param>
public readonly record struct SelfFootprintDay(long DayStartUtcEpochSeconds, long WriteBytes);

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
/// The persistence boundary (ticket #6): append-only rollups, the SMART
/// ingestion seam, and retention. Incidents are NOT part of this interface -
/// the engine owns their lifecycle through <see cref="Detection.IIncidentStore"/>
/// (ticket #7), and the SQLite adapter implements that interface too (single
/// incident writer). The adapter is a thin implementation with NO dedicated
/// unit-test surface in v1 (spec: Testing Decisions - engine-seam-only);
/// engine-side tests fake the interfaces. All methods are best-effort: the
/// production adapter may fail (disk, locks) and callers treat persistence as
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