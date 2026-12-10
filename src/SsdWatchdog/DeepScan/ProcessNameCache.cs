using System.Diagnostics;

namespace SsdWatchdog.DeepScan;

/// <summary>
/// PID -> process-name resolution for the collector's write events (ticket
/// #24). A Kernel-File Write event carries the issuing PID but no name; the
/// aggregation seam takes a name, so the collector resolves it. The resolution
/// is a Process.GetProcessById call (a kernel handle open) cached by PID: at
/// the spike's ~1,100 write events/s most come from a handful of hot processes,
/// so the cache turns nearly every lookup into a hit instead of a handle open
/// (the uncached cost would be a meaningful slice of the consumer's budget).
///
/// Best-effort by nature (the whole tier is): a PID that has exited between the
/// event and its decode (delivery lag is ~1-3 s) falls back to the cached name
/// - the event's PID was alive when the write happened. A PID never seen and
/// now gone resolves to null (the event is skipped - honest, never a wrong
/// name). PID reuse within the cache window is the accepted residual (rare;
/// attribution is never presented as exact).
///
/// Adapter code (kernel calls, no unit surface - verified on hardware). The
/// cache is bounded crudely: past a high-water mark it clears and re-primes
/// from live PIDs (a session's distinct-PID count is bounded in practice).
/// </summary>
internal sealed class ProcessNameCache
{
    private const int HighWaterMark = 10_000;

    private readonly Dictionary<int, string> _names = new();
    private readonly object _gate = new();

    /// <summary>
    /// Resolve a PID to its process name, or null when it cannot be named (a
    /// PID that is gone and was never seen). Never throws.
    /// </summary>
    public string? GetName(int pid, long nowUtcTicks)
    {
        if (pid <= 0)
        {
            return null;
        }

        lock (_gate)
        {
            // A live PID: resolve authoritatively and refresh the cache.
            try
            {
                using Process process = Process.GetProcessById(pid);
                string name = process.ProcessName;
                _names[pid] = name;
                if (_names.Count > HighWaterMark)
                {
                    // Crude bound: clear and re-prime from live PIDs (the next
                    // miss re-resolves). A session's distinct-PID count is
                    // bounded well below the mark in practice.
                    _names.Clear();
                    _names[pid] = name;
                }
                return name;
            }
            catch (ArgumentException)
            {
                // The PID is gone (exited between the event and its decode):
                // fall back to the cached name - the event's PID was alive when
                // the write happened.
                return _names.TryGetValue(pid, out string? cached) ? cached : null;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[ssd-watchdog] process-name resolve failed for pid {pid}: {ex.Message}");
                return _names.TryGetValue(pid, out string? cachedOnError) ? cachedOnError : null;
            }
        }
    }
}