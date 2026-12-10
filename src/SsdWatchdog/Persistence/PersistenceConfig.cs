namespace SsdWatchdog.Persistence;

/// <summary>
/// Persistence settings (ticket #6): the recording floor, the flush cadence,
/// and the retention windows from the spec's Storage-and-retention decision.
///
/// Units are decimal SI, like the rest of the app: 1 MB = 1,000,000 bytes.
/// Plain POCO with init setters so ticket #7 can externalise it to JSON
/// without restructuring; <see cref="Defaults"/> is the built-in baseline.
/// </summary>
public sealed class PersistenceConfig
{
    /// <summary>
    /// A process-minute row is recorded only when that process wrote at least
    /// this many bytes in that minute (the spec's "~1 MB/min per process row"
    /// floor). Sub-floor activity is still seen live by the sampler; the
    /// rollup exists for trends, not detection. The floor is what keeps the
    /// app's own writes in the single-digit MB/day range: rows are ~50-80 B,
    /// so a busy box (~20-40 processes over the floor) stays around 1.5-4
    /// MB/day of row data, and the flush cadence below keeps commit overhead
    /// of the same order.
    /// </summary>
    public double ProcessMinuteWriteFloorBytes { get; init; } = 1_000_000;

    /// <summary>
    /// A file-level (Deep-scan, ticket #23) row is recorded only when that
    /// process wrote at least this many bytes to that file in that minute -
    /// the file-tier analogue of <see cref="ProcessMinuteWriteFloorBytes"/>
    /// (spec: "floor filtering in the spirit of v1's process-minute floor").
    /// Same default (1 MB/min), independently tunable: the file tier's row
    /// economics differ (per-file granularity, per-process top-N cap).
    /// </summary>
    public double FileWriteFloorBytes { get; init; } = 1_000_000;

    /// <summary>
    /// Per-process file cap for the file-tier rollups: at most this many
    /// files per process per minute reach the store, smallest-bytes evicted
    /// first (spec ticket #23: "~200 by bytes" so file-count explosions
    /// cannot blow up the database).
    /// </summary>
    public int FileRollupTopFilesPerProcess { get; init; } = 200;

    /// <summary>
    /// How often pending rollup rows reach the database in one batched
    /// transaction. Per-transaction overhead (WAL frames) dominates SQLite
    /// insert cost, so rows batch: 144 commits/day keeps the app's own write
    /// overhead low instead of one transaction per minute.
    /// </summary>
    public TimeSpan RollupFlushInterval { get; init; } = TimeSpan.FromMinutes(10);

    /// <summary>
    /// How often retention cleanup runs (checked on monitor ticks). The
    /// deletes are cheap PK-range scans; after them, a bounded
    /// incremental_vacuum reclaims pages without a heavy full VACUUM.
    /// </summary>
    public TimeSpan RetentionCheckInterval { get; init; } = TimeSpan.FromHours(1);

    /// <summary>Per-process/minute history: 90 days (spec: user story 44).</summary>
    public int ProcessMinuteRetentionDays { get; init; } = 90;

    /// <summary>Per-drive/day history: 2 years (spec: user story 44).</summary>
    public int DriveDayRetentionDays { get; init; } = 730;

    /// <summary>Hourly SMART history: 1 year (spec: user story 28).</summary>
    public int SmartHourlyRetentionDays { get; init; } = 365;

    /// <summary>
    /// Self-footprint daily totals: kept as long as per-drive/day rows so the
    /// cumulative figure ("Y GB over N days", ticket #8) has history to sum.
    /// </summary>
    public int SelfFootprintRetentionDays { get; init; } = 730;

    /// <summary>
    /// File-level (Deep-scan) history: 14 days (spec ticket #23 / user story
    /// 20: two weeks to investigate a Runaway writer - against 90 days for
    /// process-minute; the attribution window is 24 h, two weeks is generous).
    /// </summary>
    public int FileMinuteRetentionDays { get; init; } = 14;

    public static PersistenceConfig Defaults { get; } = new();
}