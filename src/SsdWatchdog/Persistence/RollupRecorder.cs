using System.Diagnostics;
using System.Text.Json;
using SsdWatchdog.Detection;
using SsdWatchdog.Monitoring;

namespace SsdWatchdog.Persistence;

/// <summary>
/// What the monitor loop hands to persistence each tick. Implementations
/// aggregate samples into rollup rows and batch them to an
/// <see cref="IRollupStore"/>. Recording is best-effort: a failing store
/// never breaks detection (the loop keeps watching).
/// </summary>
public interface IRollupRecorder
{
    /// <summary>
    /// Feed one sampling tick. <paramref name="nowUtc"/> must be UTC; the
    /// first call primes (rate counters need two reads, so the first tick
    /// carries no integratable data).
    /// </summary>
    void RecordRates(WriteRateSample sample, DateTimeOffset nowUtc);

    /// <summary>Records incidents the engine raised this tick (history for the timeline, ticket #8).</summary>
    void RecordIncidents(IReadOnlyList<Incident> newIncidents, IReadOnlyList<AnomalyAlert> alerts);

    /// <summary>Stores one hourly SMART sample - ticket #5's ingestion seam.</summary>
    void RecordSmartHourly(SmartHourlySample sample);

    /// <summary>
    /// Commit everything pending now (shutdown path, and whenever the flush
    /// interval elapses). Idempotent: a second call with no new data commits
    /// nothing.
    /// </summary>
    void FlushPending(DateTimeOffset nowUtc);
}

/// <summary>
/// Aggregates write-rate ticks into the spec's rollups (ticket #6): one row
/// per process per minute - but only when that process wrote at least the
/// configured floor (~1 MB/min by default) in that minute - and one running
/// total per drive per day. Rows batch into one store commit per
/// <see cref="PersistenceConfig.RollupFlushInterval"/> so per-transaction
/// overhead stays small and the app's own writes remain single-digit MB/day.
///
/// Time handling: ticks are integrated as constant-rate chunks over
/// [previous tick, this tick]; a chunk is split at minute (and later day)
/// boundaries so every byte lands in the bucket it was written in, even when
/// a tick straddles a boundary. Buckets close lazily - minute M closes on
/// the first tick that starts inside minute M+1 - and the still-open minute
/// is NOT emitted (at shutdown the in-progress minute is lost; at most one
/// minute of rows per run, acceptable for telemetry).
///
/// The SQLite adapter behind IRollupStore has no dedicated unit-test surface
/// in v1 (spec: Testing Decisions); this recorder's pure bucketing logic is
/// unit-tested against a fake store.
/// </summary>
public sealed class RollupRecorder : IRollupRecorder
{
    private readonly PersistenceConfig _config;
    private readonly IRollupStore _store;

    // Production callers are the monitor loop's background thread; the lock
    // only matters for the shutdown path (FlushPending racing a still-running
    // final tick). Cheap insurance against a stuck tick outliving the loop's
    // dispose wait.
    private readonly object _gate = new();

    private DateTimeOffset? _lastTickUtc;
    private DateTimeOffset _lastFlushUtc;
    private DateTimeOffset? _lastRetentionUtc;

    private long? _openMinuteKey;
    private readonly Dictionary<string, double> _openMinuteBytes = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<ProcessMinuteRollup> _pendingProcessRows = [];

    private long? _openDayKey;
    private readonly Dictionary<string, double> _openDayBytes = new(StringComparer.OrdinalIgnoreCase);
    private bool _dayDirty;
    private readonly List<DriveDayRollup> _pendingDriveRows = [];

    public RollupRecorder(PersistenceConfig config, IRollupStore store)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _store = store ?? throw new ArgumentNullException(nameof(store));
    }

    public void RecordRates(WriteRateSample sample, DateTimeOffset nowUtc)
    {
        lock (_gate)
        {
            RunRetentionIfDue(nowUtc);

            if (_lastTickUtc is null)
            {
                // Prime: the sampler's first tick reports no data (rate counters
                // need two reads); this call only anchors the time base.
                _lastTickUtc = nowUtc;
                _lastFlushUtc = nowUtc;
                return;
            }

            var elapsed = nowUtc - _lastTickUtc.Value;
            _lastTickUtc = nowUtc;
            if (elapsed <= TimeSpan.Zero)
            {
                return;
            }

            Integrate(nowUtc - elapsed, nowUtc, sample);

            if (nowUtc - _lastFlushUtc >= _config.RollupFlushInterval)
            {
                FlushPendingCore(nowUtc);
            }
        }
    }

    public void RecordIncidents(IReadOnlyList<Incident> newIncidents, IReadOnlyList<AnomalyAlert> alerts)
    {
        lock (_gate)
        {
            foreach (var incident in newIncidents)
            {
                // The engine's Incident does not carry the Signature id; the
                // matching alert does (one alert per incident).
                var signatureId = alerts
                    .FirstOrDefault(a => a.Incident.Id == incident.Id)?
                    .Signature?.SignatureId;

                var row = new IncidentRollup(
                    incident.Id,
                    signatureId,
                    incident.StartedAt,
                    SerializeIncident(incident));

                TryStore(() => _store.RecordIncident(row));
            }
        }
    }

    public void RecordSmartHourly(SmartHourlySample sample)
    {
        lock (_gate)
        {
            TryStore(() => _store.RecordSmartHourly(sample));
        }
    }

    public void FlushPending(DateTimeOffset nowUtc)
    {
        lock (_gate)
        {
            FlushPendingCore(nowUtc);
        }
    }

    private void FlushPendingCore(DateTimeOffset nowUtc)
    {
        _lastFlushUtc = nowUtc;
        QueueOpenDayUpsert();
        CommitPending();
    }

    /// <summary>
    /// Walks [windowStart, windowEnd] in minute segments, attributing each
    /// segment's bytes (rate x segment length) to the minute (processes) and
    /// the day (drives) it falls in, and closing the previously open minute
    /// and day when the walk steps into a new one. Minute segments never
    /// cross a day boundary, so the segment's day is the day of its start.
    /// </summary>
    private void Integrate(DateTimeOffset windowStart, DateTimeOffset windowEnd, WriteRateSample sample)
    {
        var cursor = windowStart;
        while (cursor < windowEnd)
        {
            var minuteStart = FloorToMinute(cursor);
            var minuteEnd = minuteStart.AddMinutes(1);
            var segmentEnd = minuteEnd < windowEnd ? minuteEnd : windowEnd;
            var seconds = (segmentEnd - cursor).TotalSeconds;

            var minuteKey = minuteStart.ToUnixTimeSeconds() / 60;
            if (_openMinuteKey != minuteKey)
            {
                CloseOpenMinute();
                _openMinuteKey = minuteKey;
            }

            var dayKey = minuteStart.ToUnixTimeSeconds() / 86400;
            if (_openDayKey != dayKey)
            {
                CloseOpenDay();
                OpenDay(dayKey);
            }

            foreach (var process in sample.Processes)
            {
                AddBytes(_openMinuteBytes, process.ProcessName.ToLowerInvariant(), process.BytesPerSecond * seconds);
            }

            foreach (var drive in sample.Drives)
            {
                AddBytes(_openDayBytes, drive.Drive, drive.BytesPerSecond * seconds);
                _dayDirty = true;
            }

            cursor = segmentEnd;
        }
    }

    /// <summary>Applies the recording floor to the open minute's bucket and queues the rows that pass.</summary>
    private void CloseOpenMinute()
    {
        if (_openMinuteKey is long minuteKey)
        {
            foreach (var (processName, bytes) in _openMinuteBytes)
            {
                if (bytes >= _config.ProcessMinuteWriteFloorBytes)
                {
                    _pendingProcessRows.Add(new ProcessMinuteRollup(minuteKey, processName, (long)bytes));
                }
            }
        }

        _openMinuteBytes.Clear();
    }

    /// <summary>Queues the completed day's final totals, then clears the day state.</summary>
    private void CloseOpenDay()
    {
        QueueOpenDayUpsert();
        _openDayBytes.Clear();
        _openDayKey = null;
    }

    /// <summary>
    /// Opens a day, seeding its running totals from the store so a mid-day
    /// restart continues the day's figure instead of losing it. Seeding alone
    /// does not mark the day dirty (re-writing an unchanged stored total is
    /// pointless).
    /// </summary>
    private void OpenDay(long dayKey)
    {
        _openDayKey = dayKey;
        foreach (var (drive, bytes) in TryGetDriveDayTotals(dayKey))
        {
            _openDayBytes[drive] = bytes;
        }
    }

    /// <summary>Queues the open day's running totals as upsert rows, when anything changed since the last queue.</summary>
    private void QueueOpenDayUpsert()
    {
        if (_openDayKey is not long dayKey || !_dayDirty)
        {
            return;
        }

        foreach (var (drive, bytes) in _openDayBytes)
        {
            _pendingDriveRows.Add(new DriveDayRollup(dayKey, drive, (long)bytes));
        }

        _dayDirty = false;
    }

    private void CommitPending()
    {
        if (_pendingProcessRows.Count == 0 && _pendingDriveRows.Count == 0)
        {
            return;
        }

        var processRows = _pendingProcessRows.ToArray();
        var driveRows = _pendingDriveRows.ToArray();
        _pendingProcessRows.Clear();
        _pendingDriveRows.Clear();

        TryStore(() => _store.CommitRollups(processRows, driveRows));
    }

    private IReadOnlyDictionary<string, long> TryGetDriveDayTotals(long dayKey)
    {
        try
        {
            return _store.GetDriveDayTotals(dayKey);
        }
        catch (Exception ex)
        {
            // Seeding is best-effort: without it the day restarts from zero
            // in memory, which undercounts but never breaks anything.
            Debug.WriteLine($"[ssd-watchdog] drive-day seed failure: {ex.Message}");
            return new Dictionary<string, long>();
        }
    }

    private static DateTimeOffset FloorToMinute(DateTimeOffset value) =>
        new(value.Year, value.Month, value.Day, value.Hour, value.Minute, 0, value.Offset);

    private static void AddBytes(Dictionary<string, double> totals, string key, double bytes)
    {
        totals.TryGetValue(key, out var existing);
        totals[key] = existing + bytes;
    }

    /// <summary>
    /// Retention cleanup at startup and then on the configured cadence (the
    /// check rides the monitor ticks; the deletes themselves are cheap
    /// PK-range scans in the store).
    /// </summary>
    private void RunRetentionIfDue(DateTimeOffset nowUtc)
    {
        if (_lastRetentionUtc is not null && nowUtc - _lastRetentionUtc < _config.RetentionCheckInterval)
        {
            return;
        }

        _lastRetentionUtc = nowUtc;
        TryStore(() => _store.RunRetention(nowUtc));
    }

    private static string? SerializeIncident(Incident incident)
    {
        try
        {
            return JsonSerializer.Serialize(incident);
        }
        catch (Exception ex)
        {
            // The payload is a convenience for the timeline; its absence
            // never blocks recording the incident row itself.
            Debug.WriteLine($"[ssd-watchdog] incident payload serialization failed: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// Persistence is best-effort: a failing store (disk full, locked file)
    /// degrades history, never detection.
    /// </summary>
    private static void TryStore(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[ssd-watchdog] rollup store failure: {ex.Message}");
        }
    }
}