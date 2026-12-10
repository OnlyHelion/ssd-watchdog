namespace SsdWatchdog.Smart;

/// <summary>
/// The SMART sampling cadence (ticket #5): one fleet read per hour on a
/// background thread - sibling to <see cref="Monitoring.MonitorLoop"/> (which
/// owns the fast write-rate cadence), consistent with its structure. Each
/// cycle: read the fleet through <see cref="ISmartReader"/>, bind readings to
/// drive letters through <see cref="IPhysicalDriveMap"/>, hand the result to
/// the Detection Engine's wear feed. A failed cycle is skipped, never fatal -
/// the watchdog keeps watching (spec: SMART failure must not block or degrade
/// core detection, which runs on its own loop).
///
/// Ticket #11's robustness: when a device's snapshot comes back unreadable,
/// the cycle retries once a few seconds later - still inside the same hourly
/// cycle, never a second cadence - then re-maps and publishes the better of
/// the two attempts. The first cycle after start-up is when transient read
/// failures cluster (the system settling, start-up IO, a concurrent
/// instance's smartctl); the retry recovers them in-cycle instead of leaving
/// the wear line unreadable for an hour.
/// </summary>
public sealed class SmartSamplingLoop : IDisposable
{
    /// <summary>How long the loop waits before its one in-cycle retry
    /// (ticket #11): a few seconds - inside the same hourly cycle.</summary>
    private static readonly TimeSpan DefaultRetryDelay = TimeSpan.FromSeconds(5);

    private readonly ISmartReader _reader;
    private readonly IPhysicalDriveMap _map;
    private readonly Action<IReadOnlyList<SmartWearObservation>> _onWear;
    private readonly TimeSpan _interval;
    private readonly TimeSpan _initialDelay;
    private readonly TimeSpan _retryDelay;

    private CancellationTokenSource? _cts;
    private Task? _loopTask;

    public SmartSamplingLoop(
        ISmartReader reader,
        IPhysicalDriveMap map,
        Action<IReadOnlyList<SmartWearObservation>> onWear,
        TimeSpan interval,
        TimeSpan initialDelay,
        TimeSpan? retryDelay = null)
    {
        _reader = reader;
        _map = map;
        _onWear = onWear;
        _interval = interval;
        _initialDelay = initialDelay;
        _retryDelay = retryDelay ?? DefaultRetryDelay;
    }

    /// <summary>Starts the hourly sampling loop. Safe to call once.</summary>
    public void Start()
    {
        if (_cts is not null)
        {
            return;
        }

        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        _loopTask = Task.Run(() => RunAsync(token));
    }

    public void Dispose()
    {
        _cts?.Cancel();
        try
        {
            _loopTask?.Wait(TimeSpan.FromSeconds(5));
        }
        catch (AggregateException)
        {
            // The loop swallows its own exceptions; anything escaping here is
            // shutdown noise and must not block app exit.
        }

        _cts?.Dispose();
        _cts = null;
        _loopTask = null;
    }

    private async Task RunAsync(CancellationToken token)
    {
        try
        {
            // First sample shortly after start-up (the system settles, the
            // write-rate sampler primes), then hourly.
            await Task.Delay(_initialDelay, token);

            using var timer = new PeriodicTimer(_interval);
            do
            {
                await SampleAndPublishAsync(token);
            }
            while (await timer.WaitForNextTickAsync(token));
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown.
        }
        catch (Exception)
        {
            // The loop must never take the app down; a dead loop is visible as
            // a stale wear line, which is better than a crash.
        }
    }

    /// <summary>
    /// One cycle: read, map, publish - with ticket #11's one in-cycle retry
    /// when a device came back unreadable. Internal for the loop-seam tests
    /// (the timer/delay shape around it is timing, not behaviour).
    /// </summary>
    internal async Task SampleAndPublishAsync(CancellationToken token)
    {
        try
        {
            var snapshots = await _reader.ReadFleetAsync(token);
            var observations = _map.MapToDrives(snapshots);

            if (NeedsSmartRetry(snapshots))
            {
                try
                {
                    await Task.Delay(_retryDelay, token);
                    var retrySnapshots = await _reader.ReadFleetAsync(token);
                    observations = MergeAttempts(observations, _map.MapToDrives(retrySnapshots));
                }
                catch (OperationCanceledException)
                {
                    throw; // shutdown: let RunAsync unwind
                }
                catch (Exception)
                {
                    // The retry failed too: publish the first attempt as-is -
                    // its graceful state, never worse than no publish.
                }
            }

            _onWear(observations);
        }
        catch (OperationCanceledException)
        {
            throw; // shutdown: let RunAsync unwind
        }
        catch (Exception)
        {
            // Skip this cycle; try again next hour.
        }
    }

    /// <summary>
    /// Whether the cycle earned its one in-cycle retry (ticket #11): any
    /// device whose snapshot came back unreadable - unless the report says
    /// the drive itself has SMART switched off or unsupported (ticket #12):
    /// those states are stable, and retrying them every hour would be
    /// pointless. Unknown and enabled failures are transient more often than
    /// not (device busy, start-up contention, a flaky first read) and the
    /// retry recovers them in-cycle.
    /// </summary>
    private static bool NeedsSmartRetry(IReadOnlyList<SmartDeviceSnapshot> snapshots) =>
        snapshots.Any(s => !s.IsReadable && s.SmartSupport is SmartSupportState.Unknown or SmartSupportState.Enabled);

    /// <summary>
    /// Merge the retry attempt into the first attempt's observations, per
    /// device: the better reading of the two attempts is what gets published
    /// - readable beats unreadable, mapped beats unmapped, and a tie takes
    /// the retry (the later reading of the cycle). Devices only one attempt
    /// saw survive too (the retry's fleet is the fresher truth; the first
    /// attempt's devices that vanished are kept, never silently dropped).
    /// </summary>
    private static IReadOnlyList<SmartWearObservation> MergeAttempts(
        IReadOnlyList<SmartWearObservation> first,
        IReadOnlyList<SmartWearObservation> retry)
    {
        var retryByDevice = new Dictionary<string, SmartWearObservation>(StringComparer.Ordinal);
        foreach (var observation in retry)
        {
            retryByDevice[observation.Snapshot.DeviceName] = observation;
        }

        var merged = new List<SmartWearObservation>(first.Count + retry.Count);
        foreach (var observation in first)
        {
            if (retryByDevice.TryGetValue(observation.Snapshot.DeviceName, out var retried))
            {
                retryByDevice.Remove(observation.Snapshot.DeviceName);
                merged.Add(RetryWins(retried, observation) ? retried : observation);
            }
            else
            {
                merged.Add(observation);
            }
        }

        merged.AddRange(retryByDevice.Values); // devices only the retry saw
        return merged;
    }

    /// <summary>
    /// Whether the retry's reading of one device replaces the first attempt's:
    /// readable beats unreadable, mapped beats unmapped, ties go to the retry
    /// (the later reading). The mapped tie-break only ever fires when the
    /// mapping itself flaked between the two attempts (defensive, not a
    /// tested ticket behaviour).
    /// </summary>
    private static bool RetryWins(SmartWearObservation retry, SmartWearObservation first)
    {
        bool retryReadable = retry.Snapshot.IsReadable;
        bool firstReadable = first.Snapshot.IsReadable;
        if (retryReadable != firstReadable)
        {
            return retryReadable; // readable beats unreadable
        }

        bool retryMapped = retry.Drive is not null;
        bool firstMapped = first.Drive is not null;
        if (retryMapped != firstMapped)
        {
            return retryMapped; // mapped beats unmapped
        }

        return true; // tie: the retry is the later reading of the cycle
    }
}