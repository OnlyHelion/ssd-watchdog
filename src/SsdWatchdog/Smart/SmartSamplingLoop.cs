namespace SsdWatchdog.Smart;

using System.Diagnostics;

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
///
/// Ticket #12's refinement adds ONE separate, explicit path: after the
/// user's Enable click launches the bundled smartctl elevated,
/// <see cref="SchedulePostEnableRefresh"/> re-reads THAT device once a few
/// seconds later (same reader/mapping path) and refreshes the wear line(s).
/// It never elevates, never retries a cancelled elevation, and the hourly
/// cycle's mechanisms never touch it - the in-cycle retry (ticket #11, plus
/// ticket #33's confirming re-read of a switched-off report) is a fleet-level
/// cadence mechanism of its own, and a switched-off device gets its
/// confirmation there, never here.
/// </summary>
public sealed class SmartSamplingLoop : IDisposable
{
    /// <summary>How long the loop waits before its one in-cycle retry
    /// (ticket #11): a few seconds - inside the same hourly cycle.</summary>
    private static readonly TimeSpan DefaultRetryDelay = TimeSpan.FromSeconds(5);

    /// <summary>How long the loop waits before the post-enable targeted re-read
    /// (ticket #12's refinement): a few seconds - long enough for the elevated
    /// smartctl to apply the setting after the UAC prompt, short enough that
    /// the wear line refreshes promptly on the monitor's next publish.</summary>
    internal static readonly TimeSpan DefaultPostEnableRefreshDelay = TimeSpan.FromSeconds(5);

    private readonly ISmartReader _reader;
    private readonly IPhysicalDriveMap _map;
    private readonly Action<IReadOnlyList<SmartWearObservation>> _onWear;
    private readonly TimeSpan _interval;
    private readonly TimeSpan _initialDelay;
    private readonly TimeSpan _retryDelay;
    private readonly TimeSpan _postEnableRefreshDelay;

    /// <summary>Gate around the publish-side state (_lastPublished and the
    /// post-enable schedule): the hourly cycle runs on the loop task, the
    /// post-enable refresh runs on a thread-pool task, and the schedule is
    /// triggered from the UI thread.</summary>
    private readonly object _publishGate = new();

    /// <summary>The fleet the loop last published - the post-enable refresh
    /// replaces ONE device's entry in it and publishes the merged set (the
    /// engine's wear feed is wholesale, so the full fleet must ride). Null
    /// until the first cycle publishes.</summary>
    private IReadOnlyList<SmartWearObservation>? _lastPublished;

    /// <summary>The pending post-enable refresh's cancellation source (one
    /// pending at a time: a newer Enable click replaces the pending one).</summary>
    private CancellationTokenSource? _postEnableCts;
    private Task? _postEnableTask;

    private CancellationTokenSource? _cts;
    private Task? _loopTask;

    public SmartSamplingLoop(
        ISmartReader reader,
        IPhysicalDriveMap map,
        Action<IReadOnlyList<SmartWearObservation>> onWear,
        TimeSpan interval,
        TimeSpan initialDelay,
        TimeSpan? retryDelay = null,
        TimeSpan? postEnableRefreshDelay = null)
    {
        _reader = reader;
        _map = map;
        _onWear = onWear;
        _interval = interval;
        _initialDelay = initialDelay;
        _retryDelay = retryDelay ?? DefaultRetryDelay;
        _postEnableRefreshDelay = postEnableRefreshDelay ?? DefaultPostEnableRefreshDelay;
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

        // A pending post-enable refresh dies with the app: it is a UI-triggered
        // nicety, never worth delaying shutdown for.
        lock (_publishGate)
        {
            _postEnableCts?.Cancel();
        }

        try
        {
            _postEnableTask?.Wait(TimeSpan.FromSeconds(5));
        }
        catch (AggregateException)
        {
            // Same reasoning as the loop task above.
        }

        _cts?.Dispose();
        _cts = null;
        _loopTask = null;

        lock (_publishGate)
        {
            _postEnableCts?.Dispose();
            _postEnableCts = null;
            _postEnableTask = null;
        }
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

            lock (_publishGate)
            {
                _lastPublished = observations;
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

    // ---------- ticket #12's refinement: the post-enable re-read ----------

    /// <summary>
    /// Schedule ONE targeted re-read of a device a few seconds after the
    /// user's explicit Enable click (ticket #12's refinement): the elevated
    /// smartctl was just launched, and this is the only follow-up it ever
    /// gets. The re-read goes through the SAME reader/mapping path as the
    /// hourly cycle, replaces the device's entry in the last published fleet,
    /// and publishes the merged set - the wear line refreshes on the
    /// monitor's next publish. If SMART now reads, real data shows; if it is
    /// still switched off or unreadable, the existing copy states apply.
    ///
    /// The returned task resolves with what the re-read concluded (ticket
    /// #12's refinement, the spinner round): the Enable flow waits on it
    /// under its absolute timeout, and a superseded refresh resolves
    /// <see cref="SmartPostEnableRefreshOutcome.Superseded"/> - the waiting
    /// flow always hears a verdict.
    ///
    /// Nothing here ever elevates or re-elevates: the click already happened
    /// (the launcher owns that), and this is a plain read. The hourly
    /// cycle's in-cycle retry (ticket #11, plus ticket #33's confirming
    /// re-read of a switched-off report) is a separate mechanism and never
    /// touches this path.
    ///
    /// One pending refresh at a time: a newer Enable click replaces the
    /// pending one (the fresher intent wins).
    /// </summary>
    public Task<SmartPostEnableRefreshOutcome> SchedulePostEnableRefresh(string device, string? typeHint)
    {
        var cts = new CancellationTokenSource();
        var completion = new TaskCompletionSource<SmartPostEnableRefreshOutcome>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_publishGate)
        {
            _postEnableCts?.Cancel();
            _postEnableCts?.Dispose();
            _postEnableCts = cts;
            _postEnableTask = Task.Run(() => RunPostEnableRefreshAsync(device, typeHint, cts, completion));
        }
        return completion.Task;
    }

    private async Task RunPostEnableRefreshAsync(
        string device,
        string? typeHint,
        CancellationTokenSource cts,
        TaskCompletionSource<SmartPostEnableRefreshOutcome> completion)
    {
        SmartPostEnableRefreshOutcome outcome = SmartPostEnableRefreshOutcome.Superseded;
        try
        {
            // A few seconds: long enough for the elevated smartctl to apply
            // the setting, short enough that the line refreshes promptly.
            await Task.Delay(_postEnableRefreshDelay, cts.Token);
            outcome = await PostEnableRefreshAsync(device, typeHint, cts.Token);
        }
        catch (OperationCanceledException)
        {
            // Superseded by a newer click, or shutdown: nothing changes.
        }
        catch (Exception)
        {
            // The re-read failed: the line stays as it is until the next
            // hourly cycle - the same graceful shape as every read here.
            Debug.WriteLine($"[ssd-watchdog] post-enable re-read of {device} failed; the wear line stays.");
            outcome = SmartPostEnableRefreshOutcome.Failed;
        }
        finally
        {
            lock (_publishGate)
            {
                // Clear the slot only when this task still owns it (a newer
                // click may already have replaced it).
                if (ReferenceEquals(_postEnableCts, cts))
                {
                    _postEnableCts?.Dispose();
                    _postEnableCts = null;
                    _postEnableTask = null;
                }
            }

            // The waiting Enable flow always hears the verdict - even a
            // superseded or failed refresh resolves its spinner's fate.
            completion.TrySetResult(outcome);
        }
    }

    /// <summary>
    /// The post-enable refresh's body, split from its delay for the loop-seam
    /// tests (the wait above is timing, not behaviour): ONE targeted read of
    /// the device through the reader, mapped through the map, replacing the
    /// device's entry in the last published fleet; the merged set is published
    /// once. The return value is what the re-read concluded (ticket #12's
    /// refinement, the spinner round): a null read answers
    /// <see cref="SmartPostEnableRefreshOutcome.NoSnapshot"/>, an
    /// unpublished fleet <see cref="SmartPostEnableRefreshOutcome.NotPublished"/>,
    /// a failed read <see cref="SmartPostEnableRefreshOutcome.Failed"/>, and a
    /// completed read <see cref="SmartPostEnableRefreshOutcome.Readable"/> or
    /// <see cref="SmartPostEnableRefreshOutcome.StillUnreadable"/> per the
    /// snapshot. Null/failed reads publish nothing (the line stays); an
    /// unpublished fleet publishes nothing either (the next cycle carries the
    /// device). Internal for the tests - the scheduling shape around it is
    /// not under test.
    /// </summary>
    internal async Task<SmartPostEnableRefreshOutcome> PostEnableRefreshAsync(string device, string? typeHint, CancellationToken token)
    {
        SmartDeviceSnapshot? snapshot;
        try
        {
            snapshot = await _reader.ReadDeviceAsync(device, typeHint, token);
        }
        catch (OperationCanceledException)
        {
            throw; // superseded or shutdown: the wrapper classifies it.
        }
        catch (Exception)
        {
            return SmartPostEnableRefreshOutcome.Failed;
        }

        if (snapshot is null)
        {
            return SmartPostEnableRefreshOutcome.NoSnapshot; // nothing readable at all (bundled smartctl missing): stay silent.
        }

        SmartWearObservation observation = _map.MapToDrives([snapshot]).Single();

        lock (_publishGate)
        {
            if (_lastPublished is not { } lastPublished)
            {
                return SmartPostEnableRefreshOutcome.NotPublished; // no fleet published yet: the next hourly cycle carries it.
            }

            var merged = new List<SmartWearObservation>(lastPublished.Count);
            bool replaced = false;
            foreach (SmartWearObservation existing in lastPublished)
            {
                if (string.Equals(existing.Snapshot.DeviceName, device, StringComparison.Ordinal))
                {
                    merged.Add(observation);
                    replaced = true;
                }
                else
                {
                    merged.Add(existing);
                }
            }

            if (!replaced)
            {
                merged.Add(observation); // the device appeared since the last fleet: keep it too.
            }

            _lastPublished = merged;
            _onWear(merged);
        }

        return snapshot.IsReadable
            ? SmartPostEnableRefreshOutcome.Readable
            : SmartPostEnableRefreshOutcome.StillUnreadable;
    }

    /// <summary>
    /// Whether the cycle earned its one in-cycle retry (ticket #11): any
    /// device whose snapshot came back unreadable - unless the report says
    /// the drive has no SMART support at all (unsupported: structural and
    /// stable, ticket #12). Unknown and enabled failures are transient more
    /// often than not (device busy, start-up contention, a flaky first read)
    /// and the retry recovers them in-cycle. Ticket #33: the switched-off
    /// report joins the retry set as a CONFIRMING re-read - smartmontools
    /// decides "enabled" through ONE SMART RETURN STATUS probe (non-elevated
    /// Windows: the IDENTIFY is OS-cached), and ANY failure of that command
    /// reads exactly like a disabled drive, so a single enabled=false is not
    /// yet confirmation; two agreeing reads are. A genuinely switched-off
    /// drive agrees on the re-read and keeps its notice; a transient one is
    /// corrected in-cycle by the better-attempt merge.
    /// </summary>
    private static bool NeedsSmartRetry(IReadOnlyList<SmartDeviceSnapshot> snapshots) =>
        snapshots.Any(s => !s.IsReadable && s.SmartSupport is SmartSupportState.Unknown or SmartSupportState.Enabled or SmartSupportState.Disabled);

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

/// <summary>
/// What the single post-enable re-read concluded (ticket #12's refinement,
/// the spinner round). The Enable flow (<see cref="SmartEnableCoordinator"/>)
/// waits on this verdict: only <see cref="Readable"/> keeps the in-progress
/// spinner alive (until the publish carries the readable data), and
/// everything else reverts it straight away - the line never spins on a
/// verdict that changed nothing.
/// </summary>
public enum SmartPostEnableRefreshOutcome
{
    /// <summary>The device reads now: the merged fleet published the
    /// readable reading - the notice-&gt;data transition is under way.</summary>
    Readable,

    /// <summary>The re-read came back but the device still could not be
    /// read (still switched off, or a transient failure): nothing changed
    /// as far as the line is concerned.</summary>
    StillUnreadable,

    /// <summary>Nothing readable at all (the bundled smartctl is missing):
    /// no data to publish - the line stays.</summary>
    NoSnapshot,

    /// <summary>No fleet published yet: the next hourly cycle carries the
    /// device.</summary>
    NotPublished,

    /// <summary>The targeted read failed: the line stays until the next
    /// cycle.</summary>
    Failed,

    /// <summary>A newer Enable click superseded this refresh (or the app
    /// shut down): it did not run to completion.</summary>
    Superseded,
}