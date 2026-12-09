using System.Diagnostics;
using System.Runtime.InteropServices;

namespace SsdWatchdog.Monitoring;

/// <summary>
/// Composite idle signal: input-idle OR a CPU+disk lull (spec: Detection
/// model). Composed here in the adapter and fed to the engine as a plain
/// observation, so engine tests script it regardless of how it is produced.
///
/// Composition decision (recorded in the ticket-3 work log):
///   - input-idle: GetLastInputInfo idle time >= InputIdleThreshold;
///   - lull side requires BOTH a CPU lull (% Idle Time >= threshold) AND a
///     disk lull (PhysicalDisk % Idle Time >= threshold), held for
///     LullEnterSamples consecutive samples to turn on and released only
///     after LullExitSamples consecutive violating samples (hysteresis);
///   - composite = input-idle OR lull, per the spec's literal wording. The
///     conservative lull side (both signals + sustained window) is what keeps
///     genuine use free of false positives: while the PC is demonstrably busy
///     (CPU or disk active) the lull side cannot fire, and input keeps the
///     input side off.
///
/// Thin adapter: no test surface in v1 (spec: Testing Decisions).
/// </summary>
public interface IIdleDetector : IDisposable
{
    /// <summary>True when the PC counts as idle this tick. Never throws.</summary>
    bool IsIdle();
}

/// <summary>
/// <see cref="IIdleDetector"/> implementation. Sampling is driven by
/// <see cref="MonitorLoop"/> on a background thread; a lock keeps the lull
/// state machine safe if that ever changes.
/// </summary>
public sealed class IdleSignalDetector : IIdleDetector
{
    private const string CpuCategoryName = "Processor";
    private const string CpuCounterName = "% Idle Time";
    private const string DiskCategoryName = "PhysicalDisk";
    private const string DiskCounterName = "% Idle Time";
    private const string TotalInstance = "_Total";

    private readonly MonitoringConfig _config;
    private readonly object _gate = new();

    private PerformanceCounter? _cpuIdleCounter;
    private PerformanceCounter? _diskIdleCounter;
    private bool _lullCountersHealthy = true;
    private bool _primed;

    private bool _lullActive;
    private int _qualifyingRun;
    private int _violatingRun;

    public IdleSignalDetector(MonitoringConfig config)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
    }

    public bool IsIdle()
    {
        lock (_gate)
        {
            EnsureLullCounters();

            if (!_primed)
            {
                // Prime the percentage counters (first reads are not meaningful);
                // this tick has no lull data yet, so only input-idle can count.
                TryRead(_cpuIdleCounter);
                TryRead(_diskIdleCounter);
                _primed = true;
                return IsInputIdle();
            }

            return IsInputIdle() || UpdateLull();
        }
    }

    public void Dispose()
    {
        _cpuIdleCounter?.Dispose();
        _diskIdleCounter?.Dispose();
        _cpuIdleCounter = null;
        _diskIdleCounter = null;
        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// Input-idle via GetLastInputInfo. Session-local (correct for a tray app
    /// in the user session), no admin rights needed. Tick arithmetic is done
    /// in 32-bit space so a wrapped GetTickCount cannot fake a long idle.
    /// </summary>
    private bool IsInputIdle()
    {
        var info = new NativeMethods.LASTINPUTINFO
        {
            cbSize = (uint)Marshal.SizeOf<NativeMethods.LASTINPUTINFO>(),
        };

        if (!NativeMethods.GetLastInputInfo(ref info))
        {
            return false; // cannot tell -> assume the user is active (conservative)
        }

        // (TickCount64 mod 2^32) - dwTime, wrapping: equals the true idle in
        // ms for any idle shorter than ~49.7 days, which the threshold always is.
        uint idleMs = unchecked((uint)Environment.TickCount64 - info.dwTime);
        return TimeSpan.FromMilliseconds(idleMs) >= _config.InputIdleThreshold;
    }

    private void EnsureLullCounters()
    {
        if (!_lullCountersHealthy)
        {
            return;
        }

        if (_cpuIdleCounter is not null && _diskIdleCounter is not null)
        {
            return;
        }

        try
        {
            _cpuIdleCounter ??= new PerformanceCounter(CpuCategoryName, CpuCounterName, TotalInstance);
            _diskIdleCounter ??= new PerformanceCounter(DiskCategoryName, DiskCounterName, TotalInstance);
        }
        catch (InvalidOperationException)
        {
            // Counter library missing/corrupt: the lull side degrades to
            // "unavailable" and the composite falls back to input-idle only.
            _lullCountersHealthy = false;
        }
    }

    /// <summary>
    /// Lull state machine with hysteresis: turn on after
    /// <see cref="MonitoringConfig.LullEnterSamples"/> consecutive qualifying
    /// samples, turn off after <see cref="MonitoringConfig.LullExitSamples"/>
    /// consecutive violating samples. A read failure counts as violating.
    /// </summary>
    private bool UpdateLull()
    {
        if (!_lullCountersHealthy)
        {
            return false;
        }

        double cpuIdle = TryRead(_cpuIdleCounter) ?? double.NaN;
        double diskIdle = TryRead(_diskIdleCounter) ?? double.NaN;

        bool qualifies = cpuIdle >= _config.LullCpuIdlePercent
            && diskIdle >= _config.LullDiskIdlePercent
            && !double.IsNaN(cpuIdle)
            && !double.IsNaN(diskIdle);

        if (qualifies)
        {
            _violatingRun = 0;
            _qualifyingRun++;
        }
        else
        {
            _qualifyingRun = 0;
            _violatingRun++;
        }

        if (!_lullActive && _qualifyingRun >= _config.LullEnterSamples)
        {
            _lullActive = true;
        }
        else if (_lullActive && _violatingRun >= _config.LullExitSamples)
        {
            _lullActive = false;
        }

        return _lullActive;
    }

    private static double? TryRead(PerformanceCounter? counter)
    {
        if (counter is null)
        {
            return null;
        }

        try
        {
            return counter.NextValue();
        }
        catch (Exception)
        {
            return null;
        }
    }
}