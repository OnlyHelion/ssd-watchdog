using System.Diagnostics;
using SsdWatchdog.Detection;

namespace SsdWatchdog.Monitoring;

/// <summary>One sampling tick's write-rate observations.</summary>
/// <param name="Processes">Per-process write rates observed (empty when the signal degraded or while priming).</param>
/// <param name="Drives">Per-drive write rates observed (empty when the signal degraded or while priming).</param>
public sealed record WriteRateSample(
    IReadOnlyList<ProcessWriteRate> Processes,
    IReadOnlyList<DriveWriteRate> Drives);

/// <summary>
/// Per-process and per-drive write-rate sampling (PDH-family, no ETW - the deep
/// scan is v2). Thin adapter: no test surface in v1 (spec: Testing Decisions);
/// its output is verified through the engine's scripted observations.
///
/// Counter choices (verified on a real machine, see ticket-3 exploration notes):
///   - Process\IO Write Bytes/sec per instance - process writes (note: the
///     counter covers all I/O the process generates, not only disk writes;
///     true file attribution is the v2 deep scan).
///   - LogicalDisk\Disk Write Bytes/sec per drive-letter instance - per-drive
///     truth for the Simple view.
///
/// Pitfalls handled here (exploration notes, Area 1):
///   - first read of a two-read rate counter is 0.0 -> counters are primed on
///     the first tick, which therefore reports no data;
///   - process-instance churn -> instances re-enumerated every tick, stale
///     counters disposed and recreated;
///   - localized Windows -> English counter/category names resolve first in
///     the .NET PerformanceCounter implementation;
///   - corrupt/missing counter libraries -> the affected signal degrades to
///     "no data" and the rest keeps working (repair needs admin, which the
///     app must never require).
///
/// Sampling is heavy (hundreds of instances); it must run OFF the UI thread -
/// <see cref="MonitorLoop"/> owns the background cadence.
/// </summary>
public interface IWriteRateSampler : IDisposable
{
    /// <summary>One sample. Never throws: degrades to empty lists on failure.</summary>
    WriteRateSample SampleOnce();

    /// <summary>False when drive counters are unavailable (corrupt/missing counter library).</summary>
    bool DriveSignalHealthy { get; }
}

/// <summary>
/// <see cref="IWriteRateSampler"/> on the .NET <see cref="PerformanceCounter"/>
/// class (registry-based PDH-family reads; no pdh.dll P/Invoke needed).
/// </summary>
public sealed class WriteRateSampler : IWriteRateSampler
{
    private const string ProcessCategoryName = "Process";
    private const string ProcessWriteCounterName = "IO Write Bytes/sec";
    private const string LogicalDiskCategoryName = "LogicalDisk";
    private const string DiskWriteCounterName = "Disk Write Bytes/sec";

    private readonly object _gate = new();
    private readonly Dictionary<string, PerformanceCounter> _processCounters = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, PerformanceCounter> _driveCounters = new(StringComparer.OrdinalIgnoreCase);

    private PerformanceCounterCategory? _processCategory;
    private PerformanceCounterCategory? _logicalDiskCategory;
    private bool _primed;
    private bool _processSignalHealthy = true;
    private bool _driveSignalHealthy = true;

    public bool DriveSignalHealthy
    {
        get { lock (_gate) { return _driveSignalHealthy; } }
    }

    public WriteRateSample SampleOnce()
    {
        lock (_gate)
        {
            EnsureCategories();

            if (!_primed)
            {
                // Prime every rate counter: the first read of a two-read counter
                // is 0.0 and must be discarded. This tick reports no data; real
                // deltas start on the next tick.
                PrimeAll();
                _primed = true;
                return new WriteRateSample([], []);
            }

            return new WriteRateSample(SampleProcesses(), SampleDrives());
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            foreach (var counter in _processCounters.Values.Concat(_driveCounters.Values))
            {
                counter.Dispose();
            }

            _processCounters.Clear();
            _driveCounters.Clear();
            _processCategory = null;
            _logicalDiskCategory = null;
        }

        GC.SuppressFinalize(this);
    }

    private void EnsureCategories()
    {
        if (_processSignalHealthy && _processCategory is null)
        {
            try
            {
                _processCategory = new PerformanceCounterCategory(ProcessCategoryName);
            }
            catch (InvalidOperationException)
            {
                // Category missing/corrupt (repair via lodctr /R needs admin -
                // never required here). Degrade: no per-process data.
                _processSignalHealthy = false;
            }
        }

        if (_driveSignalHealthy && _logicalDiskCategory is null)
        {
            try
            {
                _logicalDiskCategory = new PerformanceCounterCategory(LogicalDiskCategoryName);
            }
            catch (InvalidOperationException)
            {
                _driveSignalHealthy = false;
            }
        }
    }

    private void PrimeAll()
    {
        SyncCounters(_processCounters, SafeGetInstanceNames(_processCategory), ProcessCategoryName, ProcessWriteCounterName);
        SyncCounters(_driveCounters, SafeGetInstanceNames(_logicalDiskCategory).Where(IsDriveLetterInstance).ToList(), LogicalDiskCategoryName, DiskWriteCounterName);

        foreach (var counter in _processCounters.Values.Concat(_driveCounters.Values))
        {
            TryRead(counter); // discard the 0.0 first read
        }
    }

    private List<ProcessWriteRate> SampleProcesses()
    {
        if (!_processSignalHealthy)
        {
            return [];
        }

        var instances = SafeGetInstanceNames(_processCategory);
        if (instances.Count == 0)
        {
            return [];
        }

        SyncCounters(_processCounters, instances, ProcessCategoryName, ProcessWriteCounterName);

        var result = new List<ProcessWriteRate>(instances.Count);
        foreach (var instance in instances)
        {
            if (instance.StartsWith('_'))
            {
                continue; // defensive: Process has no _Total, but never feed one in
            }

            if (_processCounters.TryGetValue(instance, out var counter))
            {
                var value = TryRead(counter);
                if (value.HasValue)
                {
                    result.Add(new ProcessWriteRate(instance, value.Value));
                }
                else
                {
                    // Read failed (instance vanished mid-tick): drop the counter
                    // so the next tick recreates it if the instance persists.
                    counter.Dispose();
                    _processCounters.Remove(instance);
                }
            }
        }

        return result;
    }

    private List<DriveWriteRate> SampleDrives()
    {
        if (!_driveSignalHealthy)
        {
            return [];
        }

        var instances = SafeGetInstanceNames(_logicalDiskCategory)
            .Where(IsDriveLetterInstance) // drive letters only: no _Total, no HarddiskVolume* system partitions
            .ToList();
        if (instances.Count == 0)
        {
            return [];
        }

        SyncCounters(_driveCounters, instances, LogicalDiskCategoryName, DiskWriteCounterName);

        var result = new List<DriveWriteRate>(instances.Count);
        foreach (var instance in instances)
        {
            if (_driveCounters.TryGetValue(instance, out var counter))
            {
                var value = TryRead(counter);
                if (value.HasValue)
                {
                    result.Add(new DriveWriteRate(instance, value.Value));
                }
                else
                {
                    counter.Dispose();
                    _driveCounters.Remove(instance);
                }
            }
        }

        return result;
    }

    /// <summary>
    /// Adds counters for new instances and disposes counters whose instance is
    /// gone (process churn). Instance names carry perfmon-style #N suffixes for
    /// duplicates; they are used exactly as reported.
    /// </summary>
    private static void SyncCounters(
        Dictionary<string, PerformanceCounter> cache,
        IReadOnlyList<string> instances,
        string categoryName,
        string counterName)
    {
        var present = new HashSet<string>(instances, StringComparer.OrdinalIgnoreCase);

        foreach (var gone in cache.Keys.Where(k => !present.Contains(k)).ToList())
        {
            cache[gone].Dispose();
            cache.Remove(gone);
        }

        foreach (var instance in instances)
        {
            if (cache.ContainsKey(instance))
            {
                continue;
            }

            try
            {
                cache[instance] = new PerformanceCounter(categoryName, counterName, instance);
            }
            catch (InvalidOperationException)
            {
                // Instance vanished between enumeration and creation; it will
                // be picked up on a later tick if it persists.
            }
        }
    }

    private static IReadOnlyList<string> SafeGetInstanceNames(PerformanceCounterCategory? category)
    {
        if (category is null)
        {
            return [];
        }

        try
        {
            return category.GetInstanceNames();
        }
        catch (InvalidOperationException)
        {
            return [];
        }
    }

    private static bool IsDriveLetterInstance(string name) =>
        name.Length == 2 && char.IsLetter(name[0]) && name[1] == ':';

    /// <summary>
    /// Reads a counter, clamping negatives to zero. Returns null when the read
    /// failed (instance vanished mid-tick): the caller skips it and the next
    /// tick re-syncs. A stalled/broken read must never take the app down.
    /// </summary>
    private static double? TryRead(PerformanceCounter counter)
    {
        try
        {
            var value = counter.NextValue();
            return float.IsNaN(value) || value < 0 ? 0 : value;
        }
        catch (Exception)
        {
            // Instance gone or counter unreadable. Drop it so SyncCounters can
            // recreate it if the instance comes back.
            return null;
        }
    }
}