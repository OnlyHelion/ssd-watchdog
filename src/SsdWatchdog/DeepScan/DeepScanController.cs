using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Text;
using SsdWatchdog.Config;
using SsdWatchdog.Persistence;

namespace SsdWatchdog.DeepScan;

/// <summary>The outcome of one Enable click's flow (ticket #24).</summary>
public enum DeepScanEnableOutcome
{
    /// <summary>The collector is running and the logon task is registered;
    /// Deep scan is enabled (the state persisted to the config file).</summary>
    Enabled,

    /// <summary>The user cancelled the UAC prompt. Nothing changed: Deep scan
    /// stays plainly unavailable, the rate tier is unaffected, and the
    /// elevation is NEVER retried automatically (SmartEnableLauncher
    /// precedent).</summary>
    Cancelled,

    /// <summary>The launch or the logon-task registration failed. Nothing
    /// changed (the collector is stopped); handled like a cancel (no automatic
    /// retry), but classified honestly.</summary>
    Failed,
}

/// <summary>One Enable flow's result: the outcome plus a plain-language detail
/// (the headless verification runs record it).</summary>
public readonly record struct DeepScanEnableResult(DeepScanEnableOutcome Outcome, string Detail);

/// <summary>The outcome of one Disable flow (ticket #24).</summary>
public enum DeepScanDisableOutcome
{
    /// <summary>The collector is stopped and the logon task removed; Deep scan
    /// is off.</summary>
    Disabled,

    /// <summary>The collector could not be stopped or the task could not be
    /// removed (a rare edge: the collector is already gone AND the non-
    /// elevated schtasks /delete is denied). Reported honestly - the task may
    /// need manual removal in Task Scheduler.</summary>
    Failed,
}

/// <summary>One Disable flow's result: the outcome plus a plain-language detail.</summary>
public readonly record struct DeepScanDisableResult(DeepScanDisableOutcome Outcome, string Detail);

/// <summary>
/// The app-side Deep-scan orchestrator (ticket #24): the non-elevated half of
/// the feature. It owns the pipe CLIENT to the elevated collector, feeds the
/// collector's semantic write events into #23's aggregation seam
/// (<see cref="FileWriteAggregator"/>), and persists the opt-in state. It runs
/// the Enable/Disable flows and exposes the state the (future) Advanced-view
/// control reads.
///
/// Design A: the collector NEVER touches the store - this controller (in the
/// non-elevated app) does the aggregating and persisting. The app itself never
/// elevates; only the Enable click launches the elevated collector (once), and
/// the elevation is never retried automatically (SmartEnableLauncher
/// precedent).
///
/// Adapter code (pipe I/O, process launch, schtasks): no unit-test surface,
/// verified by the documented hardware runs (the UAC precedent). The pure
/// pieces it composes - the launch shaping/classification, the task command
/// shaping, the pipe wire format - are unit-tested; the aggregation it feeds
/// is #23's tested seam.
/// </summary>
public sealed class DeepScanController : IDisposable
{
    // Connection timings (best-effort; the collector's grace is its own).
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan ReconnectDelay = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan EnableWaitTimeout = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan ShutdownResultTimeout = TimeSpan.FromSeconds(8);

    private readonly FileWriteAggregator _aggregator;
    private readonly CancellationTokenSource _lifetimeCts = new();
    private Task? _clientLoopTask;

    private bool _enabled;
    private volatile bool _enabling;
    private volatile bool _connected;
    private TaskCompletionSource<DeepScanTaskResultMessage>? _taskResultTcs;
    private TaskCompletionSource<DeepScanShutdownResultMessage>? _shutdownResultTcs;
    private DeepScanStatsMessage? _lastStats;
    private DateTime _lastRevivalUtc = DateTime.MinValue;

    public DeepScanController(PersistenceConfig persistenceConfig, IRollupStore store, bool initialEnabled)
    {
        ArgumentNullException.ThrowIfNull(persistenceConfig);
        ArgumentNullException.ThrowIfNull(store);
        _enabled = initialEnabled;
        _aggregator = new FileWriteAggregator(persistenceConfig, store);
    }

    /// <summary>Whether Deep scan is enabled (the persisted opt-in state).</summary>
    public bool IsEnabled => _enabled;

    /// <summary>Whether the elevated collector is connected right now.</summary>
    public bool IsCollectorConnected => _connected;

    /// <summary>Whether attribution is degraded right now (the loss signal
    /// showed dropped events; #26's degraded chip reads this).</summary>
    public bool IsDegraded => _aggregator.IsDegraded;

    /// <summary>The most recent collector stats message (verification +
    /// future diagnostics), or null before the first one.</summary>
    public DeepScanStatsMessage? LastStats => _lastStats;

    /// <summary>Raised when the connected/enabled state changes (any thread;
    /// the composition root marshals to the UI thread).</summary>
    public event Action? StateChanged;

    /// <summary>
    /// Raised with the aggregation rows that reached the store (ticket #25):
    /// the composition root (App) wires this to the engine's attribution
    /// window - the collector's figures reach detection through the App, and
    /// the engine stays Persistence-free. Raised on the aggregator's thread;
    /// subscribers must be fast and must not block.
    /// </summary>
    public event Action<IReadOnlyList<FileMinuteRollup>>? RowsCommitted
    {
        add => _aggregator.RowsCommitted += value;
        remove => _aggregator.RowsCommitted -= value;
    }

    private bool ConnectionDesired => _enabled || _enabling;

    /// <summary>
    /// Starts the connection loop if Deep scan is enabled (the app started and
    /// attribution was left on): the collector may already be running (it
    /// outlives app restarts), so the app reconnects. No-op when disabled.
    /// </summary>
    public void Start()
    {
        if (_clientLoopTask is not null || !_enabled)
        {
            return;
        }
        _clientLoopTask = Task.Run(() => ClientLoopAsync(_lifetimeCts.Token));
    }

    // ---------- Enable ----------

    /// <summary>
    /// The Enable flow (ticket #24): launch the collector elevated (one UAC),
    /// wait for the connection + the logon-task registration result, persist
    /// the opt-in on success. A cancelled UAC prompt changes nothing (no retry,
    /// ever); a failed launch or registration stops the collector and changes
    /// nothing. The app itself never elevates.
    /// </summary>
    public async Task<DeepScanEnableResult> EnableAsync()
    {
        if (_enabled && _connected)
        {
            return new DeepScanEnableResult(DeepScanEnableOutcome.Enabled, "Deep scan is already running.");
        }

        string exePath = Environment.ProcessPath ?? string.Empty;
        DeepScanLaunchOutcome launch = DeepScanLauncher.LaunchCollector(exePath, registerLogonTask: true);
        if (launch == DeepScanLaunchOutcome.Cancelled)
        {
            return new DeepScanEnableResult(
                DeepScanEnableOutcome.Cancelled,
                "The admin prompt was cancelled; Deep scan stays off and will not be retried automatically.");
        }
        if (launch == DeepScanLaunchOutcome.Failed)
        {
            return new DeepScanEnableResult(
                DeepScanEnableOutcome.Failed,
                "The collector could not be launched; Deep scan stays off.");
        }

        // Launched: the collector registers the logon task (elevated) and the
        // app connects; capture the registration result the collector reports.
        _enabling = true;
        _taskResultTcs = new TaskCompletionSource<DeepScanTaskResultMessage>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        EnsureClientLoopRunning();

        DeepScanTaskResultMessage? taskResult = await WithTimeoutAsync(_taskResultTcs.Task, EnableWaitTimeout);
        _enabling = false;
        _taskResultTcs = null;

        if (taskResult is null)
        {
            await RollbackCollectorAsync();
            return new DeepScanEnableResult(
                DeepScanEnableOutcome.Failed,
                "The collector did not report back in time; Deep scan stays off.");
        }

        if (!taskResult.Ok)
        {
            await RollbackCollectorAsync();
            return new DeepScanEnableResult(
                DeepScanEnableOutcome.Failed,
                $"The logon task could not be registered: {taskResult.Detail}");
        }

        _enabled = true;
        ConfigFile.SaveDeepScanEnabled(true);
        RaiseStateChanged();
        return new DeepScanEnableResult(
            DeepScanEnableOutcome.Enabled,
            "Deep scan is on: the collector is attributing writes and a logon task resumes it at sign-in.");
    }

    private async Task RollbackCollectorAsync()
    {
        // Enable failed after the launch: stop the collector (remove any task
        // it may have created) so a failed Enable leaves nothing behind.
        if (_connected)
        {
            await SendShutdownAsync(removeTask: true);
        }
        RaiseStateChanged();
    }

    // ---------- Disable ----------

    /// <summary>
    /// The Disable flow (ticket #24): stop the collector and remove the logon
    /// task, so turning Deep scan off really turns it off. The task removal
    /// prefers the app's own non-elevated schtasks /delete; if that is denied
    /// (probe P1 family) and the collector is connected, the elevated collector
    /// removes it. The app never elevates for this.
    /// </summary>
    public async Task<DeepScanDisableResult> DisableAsync()
    {
        (bool deleteOk, string deleteDetail) = DeepScanTask.Run(DeepScanTask.BuildDeleteArguments());
        bool taskRemoved = deleteOk;
        string detail = deleteDetail;

        if (_connected)
        {
            // Stop the collector; if the app's own delete was denied, the
            // elevated collector removes the task on the way out.
            DeepScanShutdownResultMessage? shutdownResult =
                await SendShutdownAsync(removeTask: !deleteOk);
            if (!deleteOk)
            {
                taskRemoved = shutdownResult?.Ok ?? false;
                detail = shutdownResult?.Detail ?? deleteDetail;
            }
        }
        else if (!deleteOk)
        {
            // Collector already gone AND the non-elevated delete denied: the
            // task may need manual removal (rare edge; reported honestly).
            return new DeepScanDisableResult(
                DeepScanDisableOutcome.Failed,
                $"The collector is not running and the logon task could not be removed: {deleteDetail}");
        }

        _enabled = false;
        _enabling = false;
        ConfigFile.SaveDeepScanEnabled(false);
        RaiseStateChanged();

        return taskRemoved
            ? new DeepScanDisableResult(DeepScanDisableOutcome.Disabled, "Deep scan is off: the collector is stopped and the logon task is removed.")
            : new DeepScanDisableResult(DeepScanDisableOutcome.Failed, $"Deep scan is off, but the logon task may remain: {detail}");
    }

    // ---------- connection loop (pipe client) ----------

    private void EnsureClientLoopRunning()
    {
        if (_clientLoopTask is null)
        {
            _clientLoopTask = Task.Run(() => ClientLoopAsync(_lifetimeCts.Token));
        }
    }

    private async Task ClientLoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            if (!ConnectionDesired)
            {
                // Not wanted right now: idle until Enable/Start asks for it.
                await DelayOrCancelAsync(ReconnectDelay, token);
                continue;
            }

            try
            {
                using var pipe = new NamedPipeClientStream(
                    ".", DeepScanPipeProtocol.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
                await pipe.ConnectAsync((int)ConnectTimeout.TotalMilliseconds, token);

                // Publish the live pipe BEFORE the connected flag flips: a
                // shutdown racing the connect finds the pipe, not null.
                _activePipe = pipe;
                SetConnected(true);
                await ReadLoopAsync(pipe, token);
                SetConnected(false);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                break;
            }
            catch (TimeoutException)
            {
                // The collector is absent: best-effort revival (trigger the logon
                // task rather than re-prompt), then keep retrying (it may come
                // back - sign-in task, revival, or a manual launch).
                TryRevive();
                SetConnected(false);
                await DelayOrCancelAsync(ReconnectDelay, token);
            }
            catch (Exception ex)
            {
                // A broken pipe / connect failure: treat as a disconnect and retry.
                SetConnected(false);
                Debug.WriteLine($"[ssd-watchdog] deep-scan client: {ex.Message}");
                await DelayOrCancelAsync(ReconnectDelay, token);
            }
        }
    }

    private async Task ReadLoopAsync(Stream pipe, CancellationToken token)
    {
        using var reader = new StreamReader(pipe, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, bufferSize: 8192, leaveOpen: true);
        while (!token.IsCancellationRequested)
        {
            string? line = await reader.ReadLineAsync(token);
            if (line is null)
            {
                return; // the collector disconnected (app restart or gone).
            }

            switch (DeepScanPipeProtocol.Deserialize(line))
            {
                case DeepScanBatchPipeMessage batch:
                    // Feed #23's aggregation seam (the collector's job ends here).
                    _aggregator.Report(new DeepScanBatch(batch.ObservedAtUtc, batch.Events, batch.DroppedEvents));
                    break;
                case DeepScanHelloMessage hello:
                    Debug.WriteLine($"[ssd-watchdog] deep-scan collector connected: pid {hello.Pid}, session {hello.SessionName}, keywords {hello.KeywordsHex}.");
                    break;
                case DeepScanTaskResultMessage taskResult:
                    _taskResultTcs?.TrySetResult(taskResult);
                    break;
                case DeepScanShutdownResultMessage shutdownResult:
                    _shutdownResultTcs?.TrySetResult(shutdownResult);
                    break;
                case DeepScanStatsMessage stats:
                    _lastStats = stats;
                    Debug.WriteLine($"[ssd-watchdog] deep-scan stats: events {stats.UptimeSec:F0}s uptime, lost {stats.DroppedTotal}, buffered {stats.BufferedEvents}.");
                    break;
            }
        }
    }

    private void TryRevive()
    {
        // Rate-limited: one revival attempt per gap (the app must not hammer
        // schtasks). Best-effort - a denied /run just means the collector stays
        // absent until the sign-in task or a manual launch brings it back.
        if ((DateTime.UtcNow - _lastRevivalUtc) < TimeSpan.FromSeconds(30))
        {
            return;
        }
        _lastRevivalUtc = DateTime.UtcNow;
        (bool ok, string detail) = DeepScanTask.Run(DeepScanTask.BuildRunArguments());
        Debug.WriteLine($"[ssd-watchdog] deep-scan revival ({DeepScanTask.TaskName}): {(ok ? "triggered" : "denied")} - {detail}");
    }

    private async Task<DeepScanShutdownResultMessage?> SendShutdownAsync(bool removeTask)
    {
        if (!_connected)
        {
            return null;
        }
        // The shutdown message rides the CURRENT connection: the connection
        // loop publishes the live pipe in _activePipe, and the read loop's TCS
        // captures the collector's reply.
        _shutdownResultTcs = new TaskCompletionSource<DeepScanShutdownResultMessage>(
            TaskCreationOptions.RunContinuationsAsynchronously);

        Stream? pipe = _activePipe;
        if (pipe is null)
        {
            _shutdownResultTcs = null;
            return null;
        }

        try
        {
            byte[] bytes = Encoding.UTF8.GetBytes(
                DeepScanPipeProtocol.Serialize(new DeepScanShutdownMessage { RemoveTask = removeTask }) + "\n");
            await pipe.WriteAsync(bytes);
            await pipe.FlushAsync();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[ssd-watchdog] deep-scan shutdown send failed: {ex.Message}");
        }

        return await WithTimeoutAsync(_shutdownResultTcs.Task, ShutdownResultTimeout);
    }

    // The live pipe (for writing the shutdown message); set by the connection
    // loop (a client stream - the app is the pipe's CLIENT, Design A).
    private volatile Stream? _activePipe;

    private void SetConnected(bool connected)
    {
        _connected = connected;
        if (!connected)
        {
            _activePipe = null;
        }
        RaiseStateChanged();
    }

    private static async Task<T?> WithTimeoutAsync<T>(Task<T> task, TimeSpan timeout) where T : class
    {
        Task completed = await Task.WhenAny(task, Task.Delay(timeout));
        return completed == task ? await task : null;
    }

    private async Task DelayOrCancelAsync(TimeSpan delay, CancellationToken token)
    {
        try
        {
            await Task.Delay(delay, token);
        }
        catch (OperationCanceledException)
        {
            // Shutdown.
        }
    }

    private void RaiseStateChanged() => StateChanged?.Invoke();

    // ---------- shutdown ----------

    /// <summary>
    /// Commits the pending aggregation rows now. The real app flushes on its
    /// rollup cadence and at shutdown; the headless verification host
    /// accelerates the cadence so rows land inside the run (the commit path is
    /// identical). Does NOT stop the connection loop (that is <see
    /// cref="Stop"/>).
    /// </summary>
    public void Flush() => _aggregator.FlushPending(DateTimeOffset.UtcNow);

    /// <summary>
    /// Flushes pending aggregation rows and stops the connection loop. Does NOT
    /// disable Deep scan or stop the collector: the collector outlives app
    /// restarts (its grace window covers the gap) - exiting the app is not
    /// turning Deep scan off (that is Disable).
    /// </summary>
    public void Stop()
    {
        _aggregator.FlushPending(DateTimeOffset.UtcNow);
        try
        {
            _lifetimeCts.Cancel();
            _clientLoopTask?.Wait(TimeSpan.FromSeconds(3));
        }
        catch (AggregateException)
        {
            // The loop swallows its own exceptions; anything here is shutdown noise.
        }
    }

    public void Dispose()
    {
        Stop();
        GC.SuppressFinalize(this);
    }
}