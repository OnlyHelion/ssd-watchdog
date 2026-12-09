using SsdWatchdog.Detection;

namespace SsdWatchdog.Monitoring;

/// <summary>
/// Where anomaly alerts go (the toast sink in production). Exactly one alert
/// is delivered per incident - the engine guarantees that at the seam; the
/// sink adds defense-in-depth dedup via the toast tag.
/// </summary>
public interface IAlertSink
{
    void Deliver(AnomalyAlert alert);
}

/// <summary>
/// The monitoring cadence: samples write rates and the idle signal off the UI
/// thread, feeds the Detection Engine, publishes each result, and delivers
/// alerts. A failing tick is skipped, never fatal - the loop keeps watching.
/// </summary>
public sealed class MonitorLoop : IDisposable
{
    private readonly IWriteRateSampler _sampler;
    private readonly IIdleDetector _idleDetector;
    private readonly DetectionEngine _engine;
    private readonly MonitoringConfig _config;
    private readonly IAlertSink _alertSink;
    private readonly Action<DetectionResult> _onResult;
    private readonly IInstalledVersionScanner? _versionScanner;
    private readonly IArtifactWatcher? _artifactWatcher;
    private readonly IWriteRateEnricher? _writeRateEnricher;

    private CancellationTokenSource? _cts;
    private Task? _loopTask;

    public MonitorLoop(
        IWriteRateSampler sampler,
        IIdleDetector idleDetector,
        DetectionEngine engine,
        MonitoringConfig config,
        IAlertSink alertSink,
        Action<DetectionResult> onResult,
        IInstalledVersionScanner? versionScanner = null,
        IArtifactWatcher? artifactWatcher = null,
        IWriteRateEnricher? writeRateEnricher = null)
    {
        _sampler = sampler;
        _idleDetector = idleDetector;
        _engine = engine;
        _config = config;
        _alertSink = alertSink;
        _onResult = onResult;
        _versionScanner = versionScanner;
        _artifactWatcher = artifactWatcher;
        _writeRateEnricher = writeRateEnricher;
    }

    /// <summary>Starts the background sampling loop. Safe to call once.</summary>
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
        using var timer = new PeriodicTimer(_config.SampleInterval);
        try
        {
            // Prime immediately rather than waiting a full interval.
            Tick();
            while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false))
            {
                Tick();
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown.
        }
        catch (Exception)
        {
            // The loop must never take the app down; a dead loop is visible as
            // stale data, which is better than a crash.
        }
    }

    private void Tick()
    {
        try
        {
            var sample = _sampler.SampleOnce();
            bool isIdle = _idleDetector.IsIdle();

            // Ticket #4: the exposure scanner kicks off (background, cached)
            // and the artifact watcher reports this tick's file-level
            // evidence; both feed the same observation batch.
            if (_versionScanner is not null)
            {
                _versionScanner.ScanWhenDue(DateTimeOffset.UtcNow);
            }

            var installedVersions = _versionScanner?.LatestScan;
            var artifactHits = _artifactWatcher?.Sample();

            // Ticket #7: allowlist path verification enriches the process
            // rates before the engine sees them (no-op without path entries).
            var processes = _writeRateEnricher?.Enrich(sample.Processes) ?? sample.Processes;

            var result = _engine.Advance(new ObservationBatch(
                processes,
                sample.Drives,
                isIdle,
                installedVersions,
                artifactHits));

            foreach (var alert in result.Alerts)
            {
                try
                {
                    _alertSink.Deliver(alert);
                }
                catch (Exception)
                {
                    // A failed toast must not stop the watchdog.
                }
            }

            _onResult(result);
        }
        catch (Exception)
        {
            // Skip this tick; keep watching.
        }
    }
}