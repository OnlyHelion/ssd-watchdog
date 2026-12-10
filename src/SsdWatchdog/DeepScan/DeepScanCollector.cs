using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Parsers;
using Microsoft.Diagnostics.Tracing.Session;

namespace SsdWatchdog.DeepScan;

/// <summary>
/// The Deep-scan collector (ticket #24): the app's own binary relaunched
/// ELEVATED with the collector helper argument. It owns the named Kernel-File
/// ETW session, decodes + correlates write events, and streams semantic write
/// events to the (non-elevated) app over a named pipe - it NEVER touches the
/// store (Design A: minimal elevated surface; the app aggregates via #23's seam
/// and persists). The app itself never elevates; this collector does attribution
/// only.
///
/// This is adapter code (the ETW session, TDH decoding, the correlation LRU
/// wiring, the pipe I/O, the logon task, the lifecycle): no unit-test surface,
/// verified by the documented hardware runs (the SQLite-adapter / UAC
/// precedent). The PURE logic it composes - the correlation LRU, the bounded
/// restart-gap buffer, the path normaliser, the keyword mask, the pipe wire
/// format, the launch/task shaping - is unit-tested separately.
///
/// Lifecycle (ticket #24): a single-instance mutex (a second collector exits -
/// "single consumer per session"); the named ETW session reclaims a stale one
/// (TraceEvent default options - crash recovery); the collector outlives app
/// restarts within the session (the app reconnects within a grace window; a
/// bounded buffer bridges the gap so attribution continuity is real) and exits
/// when the app is gone - a grace expiry after a client, or the bounded
/// first-client wait when the app never launched that session (no orphaned
/// elevated process; the logon task stays either way - it resumes at the next
/// sign-in); a Disable-directed shutdown removes the logon task (the elevated
/// path - probe P1: a non-elevated app is denied schtasks registration).
/// </summary>
public sealed class DeepScanCollector
{
    // Lifecycle + buffer constants (the design's locked numbers). The client
    // wait windows live on DeepScanAcceptLoop (the code-review fix's pure
    // seam): the grace window + the first-client bound.
    private static readonly TimeSpan BufferMaxAge = TimeSpan.FromSeconds(60);
    private const int BufferMaxCount = 50_000;
    private static readonly TimeSpan PumpTick = TimeSpan.FromMilliseconds(250);
    private const int MaxBatchEvents = 2_000;
    private static readonly TimeSpan StatsInterval = TimeSpan.FromSeconds(30);

    // Spike-proven decoding constants (ticket #22 measured these under load).
    private const int LruCapacity = 65_536;
    private static readonly TimeSpan LruTtl = TimeSpan.FromMinutes(10);
    private const int EtwBufferMB = 128;
    private static readonly TimeSpan VolumeMapRefreshInterval = TimeSpan.FromSeconds(30);

    private const string MutexName = "SSDWatchdog-DeepScan-Collector";

    private readonly string _exePath;
    private readonly bool _registerLogonTask;
    private readonly CancellationTokenSource _shutdownCts = new();

    private Mutex? _instanceMutex;
    private bool _mutexAcquired;
    private TraceEventSession? _session;
    private Thread? _consumerThread;
    private NamedPipeServerStream? _pipeServer;

    // Consumer-thread-produced semantic events; drained by the pump loop.
    private readonly ConcurrentQueue<SemanticWriteEvent> _pending = new();
    private readonly Dictionary<int, long> _eventsByEid = new();
    private readonly object _eidGate = new();
    private long _totalEvents;

    // Correlation: FileObject -> name (the only joinable key without FILEIO;
    // NameCreate/NameDelete carry FileKey but the spike measured the join
    // unverified, so they are counted, not joined - conservative). Consumer-
    // thread only (the single-thread invariant the LRU documents).
    private readonly FileObjectLru _fileObjectLru = new(LruCapacity, LruTtl);

    private readonly ProcessNameCache _processNames = new();
    private readonly SemanticEventBuffer _buffer = new(BufferMaxAge, BufferMaxCount);

    // Volume map: built on the main thread, then read/refreshed on the consumer
    // thread only (no cross-thread writes after start).
    private Dictionary<int, string> _volumeMap;
    private DateTime _lastVolumeMapRefreshUtc = DateTime.MinValue;

    // Pipe handoff: the serve loop sets _currentPipe + _flushRequested; the pump
    // loop reads them (volatile) and owns all pipe WRITES + all buffer access.
    private volatile NamedPipeServerStream? _currentPipe;
    private volatile bool _flushRequested;
    private long _lastLostSent;

    private readonly DateTimeOffset _startedAtUtc = DateTimeOffset.UtcNow;
    private DeepScanTaskResultMessage? _pendingTaskResult;

    public DeepScanCollector(string exePath, bool registerLogonTask)
    {
        _exePath = exePath;
        _registerLogonTask = registerLogonTask;
        _volumeMap = VolumeMapBuilder.Build();
    }

    /// <summary>
    /// Runs the collector until it exits (shutdown, app-gone grace expiry,
    /// the first-client window expiring, or a fatal start failure). Blocks the
    /// calling thread's task; the App's collector-mode branch runs this off the
    /// UI thread and shuts the app down when it returns. Never throws (a fatal
    /// start degrades to a clean exit).
    /// </summary>
    public async Task RunAsync()
    {
        if (!TryClaimInstance())
        {
            Log("another collector is already running; this one exits (single consumer per session).");
            return;
        }

        try
        {
            if (!TryStartEtw())
            {
                // Not elevated (or the provider is unavailable): attribution
                // needs elevation; exit cleanly. The Enable flow's pipe wait
                // times out and reports the failure (never auto-retried).
                Log("ETW session could not start (elevation required?); collector exiting.");
                return;
            }

            StartConsumerThread();

            // Enable launch: register the logon task NOW (elevated - probe P1:
            // only the elevated collector can). The result rides the first
            // hello to the app.
            if (_registerLogonTask)
            {
                (bool ok, string detail) = DeepScanTask.Run(DeepScanTask.BuildCreateArguments(_exePath));
                _pendingTaskResult = new DeepScanTaskResultMessage { Ok = ok, Detail = detail };
                Log($"logon-task registration: {(ok ? "ok" : "FAILED")} - {detail}");
            }

            // NamedPipeServerStreamAcl.Create is the PUBLIC pipe-with-security
            // factory (the NamedPipeServerStream constructor that takes a
            // PipeSecurity is internal). See BuildPipeSecurity for why the
            // security is explicit (cross-integrity connect).
            _pipeServer = NamedPipeServerStreamAcl.Create(
                DeepScanPipeProtocol.PipeName,
                PipeDirection.InOut,
                1,
                PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous,
                4096,
                4096,
                BuildPipeSecurity());

            // The pump loop runs for the collector's whole life (buffer when no
            // client, stream when connected); the accept loop manages the client.
            Task pump = Task.Run(() => PumpLoopAsync(_shutdownCts.Token));
            try
            {
                await AcceptLoopAsync();
            }
            finally
            {
                _shutdownCts.Cancel();
                try { await pump; } catch (OperationCanceledException) { /* normal */ }
                Cleanup();
            }
        }
        catch (Exception ex)
        {
            Log($"collector fatal: {ex.Message}");
            Cleanup();
        }
        finally
        {
            ReleaseMutex();
            _shutdownCts.Dispose();
        }
    }

    // ---------- start / instance ----------

    private bool TryClaimInstance()
    {
        try
        {
            _instanceMutex = new Mutex(false, MutexName, out bool createdNew);
            if (createdNew)
            {
                _mutexAcquired = true;
                return true;
            }
            // The mutex exists: another live collector, or a crashed one's
            // abandoned mutex (which we may take over - stale reclaim).
            try
            {
                _mutexAcquired = _instanceMutex.WaitOne(TimeSpan.Zero);
                return _mutexAcquired;
            }
            catch (AbandonedMutexException)
            {
                _mutexAcquired = true; // the previous collector crashed; take over.
                return true;
            }
        }
        catch (Exception ex)
        {
            Log($"instance-mutex claim failed: {ex.Message}");
            return false;
        }
    }

    private void ReleaseMutex()
    {
        try
        {
            if (_mutexAcquired)
            {
                _instanceMutex?.ReleaseMutex();
            }
        }
        catch (Exception ex)
        {
            Log($"instance-mutex release failed: {ex.Message}");
        }
        _mutexAcquired = false;
        _instanceMutex?.Dispose();
        _instanceMutex = null;
    }

    private bool TryStartEtw()
    {
        try
        {
            // Default options: a stale session of this name is reclaimed
            // (RestartIfExist) - the crash/restart stale-session reclaim.
            _session = new TraceEventSession(KernelFileSpec.SessionName);
            _session.BufferSizeMB = EtwBufferMB;

            // The bool RETURN of EnableProvider is the restart state, NOT a
            // success signal (spike trap): a new session returns false even on
            // success. Real failures THROW (non-elevated -> UnauthorizedAccessException).
            _session.EnableProvider(
                KernelFileSpec.ProviderGuid,
                TraceEventLevel.Informational,
                KernelFileSpec.DeepScanKeywords);
            return true;
        }
        catch (Exception ex)
        {
            Log($"ETW start failed: {ex.GetType().Name}: {ex.Message}");
            _session = null;
            return false;
        }
    }

    private void StartConsumerThread()
    {
        TraceEventSession session = _session!; // non-null: TryStartEtw succeeded.
        var parser = new RegisteredTraceEventParser(session.Source);
        parser.All += OnTraceEvent;

        _consumerThread = new Thread(() =>
        {
            try
            {
                // Blocks on the real-time session until the session is disposed.
                session.Source.Process();
            }
            catch (Exception ex)
            {
                Log($"consumer threw: {ex.Message}");
            }
        })
        {
            IsBackground = true,
            Priority = ThreadPriority.Lowest, // mitigation: lowest-priority consumer.
            Name = "DeepScan-Consumer",
        };
        _consumerThread.Start();
    }

    // ---------- decode (consumer thread only) ----------

    private void OnTraceEvent(TraceEvent e)
    {
        if (e.ProviderName != KernelFileSpec.ProviderName)
        {
            return;
        }

        int eid = (int)e.ID;
        int pid = e.ProcessID;
        DateTime tsUtc = e.TimeStamp.ToUniversalTime();
        long nowTicks = tsUtc.Ticks;

        lock (_eidGate)
        {
            _eventsByEid[eid] = _eventsByEid.GetValueOrDefault(eid) + 1;
        }
        Interlocked.Increment(ref _totalEvents);

        switch (eid)
        {
            case KernelFileSpec.EidCreate:
            case KernelFileSpec.EidCreateNewFile:
                {
                    // Create-family: FileObject + FileName -> the name map.
                    if (e.PayloadByName("FileName") is string fileName && fileName.Length > 0)
                    {
                        ulong fileObject = ToU64(e.PayloadByName("FileObject"));
                        if (fileObject != 0)
                        {
                            _fileObjectLru.Set(fileObject, NormalizePath(fileName), nowTicks);
                        }
                    }
                    break;
                }

            case KernelFileSpec.EidWrite:
                {
                    // Write: IOSize + FileObject + header PID; the name comes
                    // from the correlation map (the event carries no name).
                    ulong ioSize = ToU64(e.PayloadByName("IOSize"));
                    ulong fileObject = ToU64(e.PayloadByName("FileObject"));
                    if (ioSize == 0 || fileObject == 0)
                    {
                        break;
                    }

                    string? processName = _processNames.GetName(pid, nowTicks);
                    if (processName is null)
                    {
                        break; // cannot name the writer: skip (honest, never a wrong name).
                    }

                    if (_fileObjectLru.TryGet(fileObject, out string path, nowTicks) && path.Length > 0)
                    {
                        _pending.Enqueue(new SemanticWriteEvent(
                            processName, path, (long)ioSize, new DateTimeOffset(tsUtc)));
                    }
                    // A miss (no in-window Create for this pointer): the write
                    // is unattributed - counted by absence, never guessed.
                    break;
                }

            case KernelFileSpec.EidNameCreate:
            case KernelFileSpec.EidNameDelete:
                // Counted only (above): FileKey joins are unverified (spike),
                // and these carry no FileObject. The FILENAME keyword is still
                // enabled (ticket set + volume visibility in stats).
                break;

            case KernelFileSpec.EidDeletePath:
                // Path churn: the file at this pointer is gone - evict its name
                // so a reused pointer cannot be attributed to the dead name.
                EvictFileObject(e);
                break;

            case KernelFileSpec.EidRenamePath:
                // Path churn (provisional - hardware run P3 pins whether the
                // event's FilePath is the old or new path): evict is the safe
                // default (stops stale-name attribution; a rename's later
                // writes go unattributed until the next Create rather than to
                // the wrong name). If P3 shows FilePath = the NEW path, this
                // becomes a Set instead.
                EvictFileObject(e);
                break;

            case KernelFileSpec.EidSetLinkPath:
                // A link path is an alternative true name for the same file;
                // leaving the original name avoids churn (marginal, documented).
                break;
        }
    }

    private void EvictFileObject(TraceEvent e)
    {
        ulong fileObject = ToU64(e.PayloadByName("FileObject"));
        if (fileObject != 0)
        {
            _fileObjectLru.Remove(fileObject);
        }
    }

    private string NormalizePath(string rawPath)
    {
        string normalized = VolumePathNormalizer.Normalize(rawPath, _volumeMap);
        if (normalized == rawPath
            && rawPath.StartsWith(@"\Device\HarddiskVolume", StringComparison.OrdinalIgnoreCase)
            && TryRefreshVolumeMap())
        {
            // The volume appeared since the last refresh: re-normalise with the
            // fresh map (this event included).
            normalized = VolumePathNormalizer.Normalize(rawPath, _volumeMap);
        }
        return normalized;
    }

    private bool TryRefreshVolumeMap()
    {
        if ((DateTime.UtcNow - _lastVolumeMapRefreshUtc) < VolumeMapRefreshInterval)
        {
            return false;
        }
        _lastVolumeMapRefreshUtc = DateTime.UtcNow;
        _volumeMap = VolumeMapBuilder.Build();
        return true;
    }

    private static ulong ToU64(object? value) => value switch
    {
        null => 0,
        ulong u => u,
        long l => (ulong)l,
        uint u => u,
        int i => (uint)i,
        IntPtr p => (ulong)p.ToInt64(),
        _ => Convert.ToUInt64(value, System.Globalization.CultureInfo.InvariantCulture),
    };

    // ---------- accept loop (client lifecycle + the wait windows) ----------

    private async Task AcceptLoopAsync()
    {
        NamedPipeServerStream pipeServer = _pipeServer!;
        bool hadClient = false;

        while (!_shutdownCts.IsCancellationRequested)
        {
            using var waitCts = CancellationTokenSource.CreateLinkedTokenSource(_shutdownCts.Token);
            // Every client wait is bounded (the code-review fix - no orphaned
            // elevated process): the grace window once a client connected, the
            // first-client window before any (DeepScanAcceptLoop owns both).
            waitCts.CancelAfter(DeepScanAcceptLoop.WaitWindow(hadClient));

            try
            {
                await pipeServer.WaitForConnectionAsync(waitCts.Token);
            }
            catch (OperationCanceledException)
            {
                DeepScanAcceptWaitCancellation cancellation = DeepScanAcceptLoop.ClassifyCancelledWait(
                    _shutdownCts.IsCancellationRequested, hadClient);
                if (cancellation == DeepScanAcceptWaitCancellation.Shutdown)
                {
                    // The app is quitting: the loop's own condition exits.
                    continue;
                }

                // A window expired with no client: exit cleanly, task kept -
                // the logon task is the enable mechanism (it resumes at the
                // next sign-in; a later same-session app launch revives the
                // collector through the controller's task-triggered retry).
                Log(cancellation == DeepScanAcceptWaitCancellation.GraceExpired
                    ? "the app is gone (grace expired); collector exiting, logon task kept."
                    : $"no app connected within {DeepScanAcceptLoop.FirstClientWait.TotalHours:0.#} hours; collector exiting - the logon task stays (it resumes Deep scan at the next sign-in).");
                break;
            }

            hadClient = true;
            bool shutdown = await ServeClientAsync(pipeServer);
            _currentPipe = null;
            try { pipeServer.Disconnect(); } catch { /* reset for the next client */ }

            if (shutdown)
            {
                break;
            }
        }
    }

    private async Task<bool> ServeClientAsync(NamedPipeServerStream pipe)
    {
        _currentPipe = pipe;
        _flushRequested = true; // the pump flushes the buffered gap on its next tick.

        try
        {
            await SendMessageAsync(pipe, new DeepScanHelloMessage
            {
                CollectorVersion = FileVersion,
                Pid = Environment.ProcessId,
                SessionName = KernelFileSpec.SessionName,
                KeywordsHex = "0x" + KernelFileSpec.DeepScanKeywords.ToString("X"),
                StartedAtUtc = _startedAtUtc,
            });

            DeepScanTaskResultMessage? taskResult = _pendingTaskResult;
            _pendingTaskResult = null;
            if (taskResult is not null)
            {
                await SendMessageAsync(pipe, taskResult);
            }

            // Read loop: the app sends at most a shutdown (Disable). A null read
            // is the client disconnecting (app restart or gone). leaveOpen keeps
            // the pipe alive for the next client (the pump writes to it too).
            using var reader = new StreamReader(pipe, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, bufferSize: 4096, leaveOpen: true);
            while (!_shutdownCts.IsCancellationRequested)
            {
                string? line = await reader.ReadLineAsync(_shutdownCts.Token);
                if (line is null)
                {
                    return false; // disconnect: back to accept (grace now active).
                }

                if (DeepScanPipeProtocol.Deserialize(line) is DeepScanShutdownMessage shutdown)
                {
                    await HandleShutdownAsync(shutdown, pipe);
                    return true; // exit.
                }
            }
            return false;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception ex)
        {
            Log($"client serve failed: {ex.Message}");
            return false;
        }
    }

    private async Task HandleShutdownAsync(DeepScanShutdownMessage shutdown, NamedPipeServerStream pipe)
    {
        bool ok = true;
        string detail = "stopped";
        if (shutdown.RemoveTask)
        {
            // Disable's collector-directed task removal (the elevated path).
            (ok, detail) = DeepScanTask.Run(DeepScanTask.BuildDeleteArguments());
            Log($"shutdown task removal: {(ok ? "ok" : "FAILED")} - {detail}");
        }

        try
        {
            await SendMessageAsync(pipe, new DeepScanShutdownResultMessage { Ok = ok, Detail = detail });
        }
        catch (Exception ex)
        {
            Log($"shutdown-result send failed: {ex.Message}");
        }

        _shutdownCts.Cancel(); // tear down (pump + accept observe it).
    }

    // ---------- pump loop (buffer when idle, stream when connected) ----------

    private async Task PumpLoopAsync(CancellationToken token)
    {
        using var timer = new PeriodicTimer(PumpTick);
        DateTimeOffset lastStatsUtc = DateTimeOffset.MinValue;

        try
        {
            while (await timer.WaitForNextTickAsync(token))
            {
                try
                {
                    DateTimeOffset now = DateTimeOffset.UtcNow;
                    List<SemanticWriteEvent> drained = DrainPending();
                    NamedPipeServerStream? pipe = _currentPipe;
                    int currentLost = _session?.EventsLost ?? 0;
                    long lossDelta = currentLost - Interlocked.Read(ref _lastLostSent);

                    if (pipe is not null)
                    {
                        if (_flushRequested)
                        {
                            // The app just (re)connected: hand back the buffered
                            // gap first (older), then the freshly drained events.
                            _flushRequested = false;
                            var flushList = _buffer.Drain().ToList();
                            flushList.AddRange(drained);
                            drained = flushList;
                        }

                        if (drained.Count > 0 || lossDelta > 0)
                        {
                            await SendBatchesAsync(pipe, drained, lossDelta, now);
                            Interlocked.Exchange(ref _lastLostSent, currentLost);
                        }

                        if (now - lastStatsUtc >= StatsInterval)
                        {
                            lastStatsUtc = now;
                            await SendStatsAsync(pipe, currentLost, now);
                        }
                    }
                    else
                    {
                        // No client: hold the events (bounded) so the gap is
                        // bridged; the loss delta accumulates for the next client.
                        if (drained.Count > 0)
                        {
                            _buffer.AddMany(drained);
                        }
                        _buffer.Trim(now);
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    Log($"pump tick failed: {ex.Message}");
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown.
        }
    }

    private List<SemanticWriteEvent> DrainPending()
    {
        if (_pending.IsEmpty)
        {
            return [];
        }
        var drained = new List<SemanticWriteEvent>();
        while (_pending.TryDequeue(out SemanticWriteEvent write))
        {
            drained.Add(write);
        }
        return drained;
    }

    private async Task SendBatchesAsync(
        NamedPipeServerStream pipe, List<SemanticWriteEvent> events, long droppedEvents, DateTimeOffset now)
    {
        if (events.Count == 0)
        {
            // Loss-only report (valid: the loss signal is current-state).
            await SendMessageAsync(pipe, new DeepScanBatchPipeMessage
            {
                ObservedAtUtc = now,
                DroppedEvents = droppedEvents,
                Events = [],
            });
            return;
        }

        for (int offset = 0; offset < events.Count; offset += MaxBatchEvents)
        {
            var chunk = events.GetRange(offset, Math.Min(MaxBatchEvents, events.Count - offset));
            await SendMessageAsync(pipe, new DeepScanBatchPipeMessage
            {
                ObservedAtUtc = now,
                DroppedEvents = droppedEvents,
                Events = chunk,
            });
        }
    }

    private async Task SendStatsAsync(NamedPipeServerStream pipe, int currentLost, DateTimeOffset now)
    {
        Dictionary<string, long> byEid;
        lock (_eidGate)
        {
            byEid = _eventsByEid.ToDictionary(kv => kv.Key.ToString(System.Globalization.CultureInfo.InvariantCulture), kv => kv.Value);
        }

        await SendMessageAsync(pipe, new DeepScanStatsMessage
        {
            EventsByEid = byEid,
            DroppedTotal = currentLost,
            BufferedEvents = _buffer.Count,
            UptimeSec = (now - _startedAtUtc).TotalSeconds,
            ConnectedSinceUtc = now,
        });
    }

    private static async Task SendMessageAsync(NamedPipeServerStream pipe, DeepScanPipeMessage message)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(DeepScanPipeProtocol.Serialize(message) + "\n");
        await pipe.WriteAsync(bytes);
        await pipe.FlushAsync();
    }

    /// <summary>
    /// The collector-to-app pipe's security (ticket #24, hardware-verified).
    /// The collector runs ELEVATED; the app that connects runs NON-elevated
    /// (medium integrity), same user. A pipe created with the DEFAULT
    /// (null) security inherits the elevated process's HIGH integrity label,
    /// and Windows' "no-write-up" rule then denies the medium-IL app's connect
    /// (hardware probe: "Access to the path is denied"). Creating the pipe with
    /// an EXPLICIT security descriptor fixes both halves:
    ///   - no integrity label is added, so the pipe carries none and the
    ///     no-write-up rule does not apply across integrity levels;
    ///   - the DACL grants the current user (the app's identity - the elevated
    ///     and non-elevated tokens share the user SID) plus SYSTEM and
    ///     Administrators, so the app - and only those - can connect.
    /// Adapter code (Windows security, no unit surface); the cross-integrity
    /// connect is verified by the hardware runs.
    /// </summary>
    private static PipeSecurity BuildPipeSecurity()
    {
        var security = new PipeSecurity();
        const PipeAccessRights rights = PipeAccessRights.FullControl;
        security.AddAccessRule(new PipeAccessRule(WindowsIdentity.GetCurrent().User!, rights, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), rights, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), rights, AccessControlType.Allow));
        return security;
    }

    // ---------- cleanup ----------

    private void Cleanup()
    {
        try
        {
            // EventsLost is read BEFORE dispose (after it the session is gone).
            int finalLost = _session?.EventsLost ?? 0;
            Log($"collector stopping; total events {Interlocked.Read(ref _totalEvents)}, events lost {finalLost}.");

            _session?.Dispose(); // forces Process() to return.
            _session = null;

            if (_consumerThread is { } thread)
            {
                thread.Join(TimeSpan.FromSeconds(5));
                _consumerThread = null;
            }

            _pipeServer?.Dispose();
            _pipeServer = null;
        }
        catch (Exception ex)
        {
            Log($"cleanup failed: {ex.Message}");
        }
    }

    private static string FileVersion =>
        System.Reflection.Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.0.0";

    private static void Log(string message) =>
        Debug.WriteLine($"[ssd-watchdog] deep-scan collector: {message}");
}