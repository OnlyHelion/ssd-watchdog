using SsdWatchdog.Detection;
using SsdWatchdog.Persistence;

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
    private readonly Action<DetectionResult, LiveWritesSnapshot> _onResult;
    private readonly IInstalledVersionScanner? _versionScanner;
    private readonly IArtifactWatcher? _artifactWatcher;
    private readonly IWriteRateEnricher? _writeRateEnricher;
    private readonly IRollupRecorder? _rollupRecorder;
    private readonly ISelfFootprintMeter? _selfFootprintMeter;

    private CancellationTokenSource? _cts;
    private Task? _loopTask;

    public MonitorLoop(
        IWriteRateSampler sampler,
        IIdleDetector idleDetector,
        DetectionEngine engine,
        MonitoringConfig config,
        IAlertSink alertSink,
        Action<DetectionResult, LiveWritesSnapshot> onResult,
        IInstalledVersionScanner? versionScanner = null,
        IArtifactWatcher? artifactWatcher = null,
        IWriteRateEnricher? writeRateEnricher = null,
        IRollupRecorder? rollupRecorder = null,
        ISelfFootprintMeter? selfFootprintMeter = null)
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
        _rollupRecorder = rollupRecorder;
        _selfFootprintMeter = selfFootprintMeter;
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
            var nowUtc = DateTimeOffset.UtcNow;

            // Ticket #6: record this tick's write rates and the app's own
            // Self-footprint into the rollups. Best-effort: a persistence
            // failure must never interfere with detection.
            try
            {
                _rollupRecorder?.RecordRates(sample, nowUtc);
                _selfFootprintMeter?.Sample(nowUtc);
            }
            catch (Exception)
            {
                // Persistence degrades; the watchdog keeps watching.
            }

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

            // Ticket #7: incidents are recorded by the engine itself through
            // its IIncidentStore seam (the single incident writer) - nothing
            // to do here.

            // Ticket #8: the Advanced view also wants WHO is writing right
            // now - the tick's rates and the idle signal ride along.
            _onResult(result, new LiveWritesSnapshot(processes, isIdle, nowUtc));
        }
        catch (Exception)
        {
            // Skip this tick; keep watching.
        }
    }
}