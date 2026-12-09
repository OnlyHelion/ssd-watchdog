using System.Diagnostics;
using System.IO;
using SsdWatchdog.Persistence;

namespace SsdWatchdog.Monitoring;

/// <summary>
/// The app's Self-footprint (ticket #6): how much THIS app has written,
/// measured with the same counter family it watches (dogfooding - the spec's
/// verifiability requirement). <see cref="TodayBytes"/> is null until the
/// meter has produced a real sample or the counter is unavailable, so the
/// Simple-view footer can hide itself honestly rather than show a fake zero.
/// </summary>
public interface ISelfFootprintMeter : IDisposable
{
    /// <summary>Bytes written since local midnight; null while not yet measuring.</summary>
    long? TodayBytes { get; }

    /// <summary>
    /// Feed one monitor tick (UTC time). Integrates the own-process write
    /// rate since the previous sample; the first call primes (a two-read rate
    /// counter's first value is meaningless). Never throws.
    /// </summary>
    void Sample(DateTimeOffset nowUtc);

    /// <summary>Persists today's total now (the shutdown path; also happens automatically on the persist cadence).</summary>
    void PersistNow();
}

/// <summary>
/// <see cref="ISelfFootprintMeter"/> on the Process performance counters.
///
/// Counter choices (ticket-6 exploration notes, Area 3):
///   - Process\IO Write Bytes/sec for the app's OWN instance - the exact
///     counter family ticket #3 watches. Caveat (accepted, matches the spec's
///     "same counters" requirement): the counter covers all I/O the process
///     generates (file, network, device), not only verified NAND writes.
///   - Finding the own instance: the instance name from the executable path
///     first (PDH process instances are image basenames), validated against
///     the authoritative Process\ID Process counter (a same-named instance
///     can belong to another process), with a one-time full PID scan as the
///     fallback.
///
/// Pitfalls handled (ticket-3 exploration notes, Area 1): first read of a
/// two-read rate counter is 0.0 and is discarded (prime); a missing/corrupt
/// counter library degrades the meter to "not measuring" (the footer hides)
/// and never affects detection; all reads happen on the monitor loop's
/// background thread, never the UI thread.
///
/// The daily total is persisted (self_footprint_days, keyed by local-midnight
/// epoch seconds) on the flush cadence, at day change, and on shutdown, so a
/// mid-day restart continues the day instead of resetting the footer to zero.
/// The PDH accumulator is authoritative for the displayed figure (the rollup's
/// own-process rows are floor-filtered and may exclude small writes).
///
/// Thin adapter: no dedicated unit surface in v1 (spec: Testing Decisions);
/// the pure day-accumulation logic lives in <see cref="SelfFootprintAccumulator"/>
/// (tested), and this wiring is verified by the manual run + UI check.
/// </summary>
public sealed class SelfFootprintMeter : ISelfFootprintMeter
{
    private const string ProcessCategoryName = "Process";
    private const string WriteCounterName = "IO Write Bytes/sec";
    private const string PidCounterName = "ID Process";

    private readonly PersistenceConfig _config;
    private readonly IRollupStore _store;
    private readonly SelfFootprintAccumulator _accumulator = new();
    private readonly object _gate = new();

    private PerformanceCounter? _writeCounter;
    private bool _primed;
    private bool _seeded;
    private bool _healthy = true;
    private DateTimeOffset? _lastSampleUtc;
    private DateTimeOffset _lastPersistUtc;

    public SelfFootprintMeter(PersistenceConfig config, IRollupStore store)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _store = store ?? throw new ArgumentNullException(nameof(store));
    }

    public long? TodayBytes
    {
        get { lock (_gate) { return _seeded ? _accumulator.TodayBytes : null; } }
    }

    public void Sample(DateTimeOffset nowUtc)
    {
        lock (_gate)
        {
            if (!_healthy)
            {
                return;
            }

            try
            {
                if (_writeCounter is null && !TryCreateOwnWriteCounter())
                {
                    // Counter library missing/corrupt, or no instance for us:
                    // the meter degrades to "not measuring"; the footer hides.
                    _healthy = false;
                    return;
                }

                if (!_primed)
                {
                    // Prime: the first read of a two-read rate counter is 0.0.
                    TryReadRaw();
                    _primed = true;
                    _lastSampleUtc = nowUtc;
                    _lastPersistUtc = nowUtc;
                    return;
                }

                var rate = TryReadRaw();
                var last = _lastSampleUtc;
                _lastSampleUtc = nowUtc;
                if (rate is null || last is null)
                {
                    return;
                }

                var elapsed = nowUtc - last.Value;
                if (elapsed <= TimeSpan.Zero)
                {
                    return;
                }

                if (!_seeded)
                {
                    // First real sample: continue the day from the store
                    // (a previous run may have persisted part of it).
                    SeedFromStore(nowUtc.ToLocalTime());
                    _seeded = true;
                }

                var completed = _accumulator.Add(nowUtc.ToLocalTime(), rate.Value, elapsed);
                if (completed is { } day)
                {
                    PersistDay(day.DayStartUtcEpochSeconds, day.WriteBytes);
                }

                if (nowUtc - _lastPersistUtc >= _config.RollupFlushInterval)
                {
                    // Stamp the cadence BEFORE persisting: PersistNow is also
                    // the shutdown path and takes no timestamp - without this
                    // the condition stays true and the day total would be
                    // UPSERTed EVERY tick (a WAL write every 10 s, ~35 MB/day)
                    // - exactly the write amplification the floor exists to
                    // prevent).
                    _lastPersistUtc = nowUtc;
                    PersistNow();
                }
            }
            catch (Exception ex)
            {
                _healthy = false;
                Debug.WriteLine($"[ssd-watchdog] self-footprint meter failure: {ex.Message}");
            }
        }
    }

    public void PersistNow()
    {
        lock (_gate)
        {
            if (!_seeded)
            {
                return;
            }

            var dayStart = SelfFootprintAccumulator.LocalDayStart(DateTimeOffset.Now);
            PersistDay(dayStart.ToUnixTimeSeconds(), _accumulator.TodayBytes);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            PersistNow();
            _writeCounter?.Dispose();
            _writeCounter = null;
        }

        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// Creates the write-rate counter for this app's own PDH instance:
    /// executable-path basename first, validated against the authoritative
    /// <c>ID Process</c> counter, with a full PID scan as the fallback.
    ///
    /// Validation matters because PDH instance names are image basenames and
    /// duplicates get #N suffixes: with several same-named processes running
    /// (e.g. developers testing side by side) the plain name can belong to
    /// ANOTHER process, and measuring it would report its writes as ours.
    /// A name candidate is accepted only when its ID Process equals this
    /// process's PID; otherwise the scan finds the right suffixed instance.
    /// </summary>
    private bool TryCreateOwnWriteCounter()
    {
        var baseName = Path.GetFileNameWithoutExtension(Environment.ProcessPath ?? string.Empty);
        if (baseName.Length > 0)
        {
            foreach (var candidate in new[] { baseName, baseName.ToLowerInvariant() }.Distinct(StringComparer.Ordinal))
            {
                try
                {
                    _writeCounter = new PerformanceCounter(ProcessCategoryName, WriteCounterName, candidate);
                }
                catch (InvalidOperationException)
                {
                    // No such instance name; try the next candidate / the scan.
                    continue;
                }

                if (InstanceIsOwn(candidate))
                {
                    return true;
                }

                // The name belongs to another process: reject it and try on.
                _writeCounter.Dispose();
                _writeCounter = null;
            }
        }

        _writeCounter = FindOwnInstanceByPid();
        return _writeCounter is not null;
    }

    /// <summary>
    /// True when <paramref name="instanceName"/>'s PDH instance is THIS
    /// process (ID Process is a raw counter - one read is authoritative).
    /// </summary>
    private static bool InstanceIsOwn(string instanceName)
    {
        try
        {
            using var pidCounter = new PerformanceCounter(ProcessCategoryName, PidCounterName, instanceName);
            return (int)pidCounter.NextValue() == Environment.ProcessId;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>
    /// Authoritative own-instance discovery: the instance whose ID Process
    /// equals this process's PID. One-time cost (only when name-based
    /// discovery failed); runs on the background monitor thread.
    /// </summary>
    private static PerformanceCounter? FindOwnInstanceByPid()
    {
        try
        {
            var category = new PerformanceCounterCategory(ProcessCategoryName);
            int myPid = Environment.ProcessId;

            foreach (var instance in category.GetInstanceNames())
            {
                if (instance.StartsWith('_'))
                {
                    continue;
                }

                try
                {
                    using var pidCounter = new PerformanceCounter(ProcessCategoryName, PidCounterName, instance);
                    if ((int)pidCounter.NextValue() == myPid)
                    {
                        return new PerformanceCounter(ProcessCategoryName, WriteCounterName, instance);
                    }
                }
                catch (InvalidOperationException)
                {
                    // Instance vanished mid-scan.
                }
            }
        }
        catch (InvalidOperationException)
        {
            // Category missing/corrupt (repair needs admin - never required here).
        }

        return null;
    }

    private void SeedFromStore(DateTimeOffset localNow)
    {
        var dayKey = SelfFootprintAccumulator.LocalDayStart(localNow).ToUnixTimeSeconds();
        try
        {
            if (_store.GetSelfFootprintDay(dayKey) is long storedBytes)
            {
                _accumulator.SeedToday(storedBytes);
            }
        }
        catch (Exception ex)
        {
            // Seeding is best-effort: without it today restarts from zero in
            // memory, which undercounts the footer but breaks nothing.
            Debug.WriteLine($"[ssd-watchdog] self-footprint seed failure: {ex.Message}");
        }
    }

    private void PersistDay(long dayStartUtcEpochSeconds, long writeBytes)
    {
        try
        {
            _store.SetSelfFootprintDay(dayStartUtcEpochSeconds, writeBytes);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[ssd-watchdog] self-footprint persist failure: {ex.Message}");
        }
    }

    /// <summary>Reads the own-write rate, clamping negatives/NaN to zero. Null when the read failed.</summary>
    private double? TryReadRaw()
    {
        try
        {
            var value = _writeCounter!.NextValue();
            return float.IsNaN(value) || value < 0 ? 0 : value;
        }
        catch (Exception)
        {
            return null;
        }
    }
}