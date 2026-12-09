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
/// </summary>
public sealed class SmartSamplingLoop : IDisposable
{
    private readonly ISmartReader _reader;
    private readonly IPhysicalDriveMap _map;
    private readonly Action<IReadOnlyList<SmartWearObservation>> _onWear;
    private readonly TimeSpan _interval;
    private readonly TimeSpan _initialDelay;

    private CancellationTokenSource? _cts;
    private Task? _loopTask;

    public SmartSamplingLoop(
        ISmartReader reader,
        IPhysicalDriveMap map,
        Action<IReadOnlyList<SmartWearObservation>> onWear,
        TimeSpan interval,
        TimeSpan initialDelay)
    {
        _reader = reader;
        _map = map;
        _onWear = onWear;
        _interval = interval;
        _initialDelay = initialDelay;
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

    private async Task SampleAndPublishAsync(CancellationToken token)
    {
        try
        {
            var snapshots = await _reader.ReadFleetAsync(token);
            var observations = _map.MapToDrives(snapshots);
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
}