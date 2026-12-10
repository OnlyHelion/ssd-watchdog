namespace SsdWatchdog.Smart;

using System.Diagnostics;

/// <summary>
/// The Enable action's in-progress state + flow (ticket #12's refinement,
/// the spinner round). The user's hand-check saw the round trip go
/// "static" between the UAC approval and the refreshed line - "if something
/// was happening it should do like a loading spinner". This class owns that
/// promise:
///
/// - the click marks the device IN PROGRESS SYNCHRONOUSLY (the view swaps
///   the [Enable] button for the spinner straight away - <see
///   cref="HandleEnableRequested"/>), and the elevated launch runs
///   OFF-THREAD (the UAC prompt is modal; the UI thread must stay free);
/// - a Cancelled or Failed launch reverts straight away (nothing changed -
///   no spin, no re-read, exactly the prior behaviour);
/// - a Launched launch keeps the spinner until the single post-enable
///   re-read resolves: Readable settles the state SILENTLY (the publish
///   that carries the readable data settles it through
///   <see cref="ObservePublish"/> - the notice-&gt;data transition is the
///   existing one), while still-unreadable / nothing-readable / failed /
///   superseded reverts to the notice + button;
/// - an ABSOLUTE TIMEOUT (<see cref="DefaultAbsoluteTimeout"/> from the
///   click) reverts no matter what - the line never spins forever.
///
/// One flow per device at a time, and every flow carries an id: a stale
/// flow's late revert can never clear the spinner a newer click raised (the
/// timeout-then-reclick race). The flow never elevates and never re-elevates
/// - <see cref="SmartEnableLauncher"/> owns the one elevated path, and this
/// class decides only what the line shows while it and the re-read run.
///
/// The state itself is pure and seam-testable; the launch and the re-read
/// are injected (the real ones: the launcher + the SMART loop's scheduled
/// post-enable refresh), so every transition is unit-tested without a UAC
/// prompt or a real drive.
/// </summary>
public sealed class SmartEnableCoordinator
{
    /// <summary>The absolute timeout's length, in seconds: the spinner
    /// never outspins this window from the click, whatever the launch and
    /// the re-read do (the ticket asks for ~60-90 s).</summary>
    public const int DefaultAbsoluteTimeoutSeconds = 75;

    /// <summary>The absolute timeout: from the click, whatever resolves
    /// first - the launch verdict, the re-read's verdict, or this - decides
    /// the spinner's fate.</summary>
    public static readonly TimeSpan DefaultAbsoluteTimeout =
        TimeSpan.FromSeconds(DefaultAbsoluteTimeoutSeconds);

    private readonly object _gate = new();

    /// <summary>The devices whose Enable action is in progress, mapped to
    /// the id of the flow that raised them (a stale flow must never clear a
    /// newer click's spinner).</summary>
    private readonly Dictionary<string, int> _inProgress = new(StringComparer.Ordinal);

    private int _nextFlowId;

    private readonly Func<string, string?, Task<SmartPostEnableRefreshOutcome>> _scheduleRefresh;
    private readonly Func<string, string?, SmartEnableLaunchOutcome> _launch;
    private readonly TimeSpan _absoluteTimeout;

    /// <summary>
    /// Raised (on the thread that changed the state) whenever a device's
    /// in-progress state changes, so the views can re-project straight away
    /// - the user just clicked, and the next monitor tick is up to ten
    /// seconds away. The publish-side settle (Readable) is SILENT on
    /// purpose: the line refreshes with the publish's next projection, and
    /// re-projecting at the settle would flash the stale fleet's notice +
    /// button back for the seconds until the data lands.
    /// </summary>
    public event Action<string>? InProgressChanged;

    /// <param name="scheduleRefresh">Schedules the single post-enable
    /// re-read of the device (the SMART loop's
    /// <c>SchedulePostEnableRefresh</c>) and returns the task that resolves
    /// with its verdict.</param>
    /// <param name="launch">The elevated launch (defaults to
    /// <see cref="SmartEnableLauncher.LaunchEnable"/>; injected in tests -
    /// no test ever raises a UAC prompt).</param>
    /// <param name="absoluteTimeout">The never-spin-forever window
    /// (defaults to <see cref="DefaultAbsoluteTimeout"/>; tests inject a
    /// short one).</param>
    public SmartEnableCoordinator(
        Func<string, string?, Task<SmartPostEnableRefreshOutcome>> scheduleRefresh,
        Func<string, string?, SmartEnableLaunchOutcome>? launch = null,
        TimeSpan? absoluteTimeout = null)
    {
        _scheduleRefresh = scheduleRefresh;
        _launch = launch ?? SmartEnableLauncher.LaunchEnable;
        _absoluteTimeout = absoluteTimeout ?? DefaultAbsoluteTimeout;
    }

    /// <summary>Whether one device's Enable action is in progress right
    /// now (the views' projection swaps the button for the spinner on
    /// true).</summary>
    public bool IsInProgress(string device)
    {
        lock (_gate)
        {
            return _inProgress.ContainsKey(device);
        }
    }

    /// <summary>
    /// One Enable click: marks the device in progress SYNCHRONOUSLY (the
    /// spinner takes the button's place on the re-project the event
    /// triggers - no waiting for a tick), then runs the flow off-thread:
    /// the elevated launch (UAC must not block the UI thread), the single
    /// post-enable re-read, and the absolute timeout. Returns the flow's
    /// task (the App never needs to await it; the tests do). A second click
    /// on a device that is already in progress changes nothing - one flow
    /// per device at a time.
    /// </summary>
    public Task HandleEnableRequested(SmartEnableRequest request)
    {
        int flowId;
        lock (_gate)
        {
            if (_inProgress.ContainsKey(request.DeviceName))
            {
                // The spinner is already up for this device: the button is
                // gone from the line, so a real second click cannot reach
                // here - the guard keeps one-flow-per-device true anyway.
                return Task.CompletedTask;
            }

            flowId = ++_nextFlowId;
            _inProgress[request.DeviceName] = flowId;
        }

        InProgressChanged?.Invoke(request.DeviceName);

        Task flow = Task.Run(() => RunFlowAsync(request, flowId));
        return flow;
    }

    /// <summary>
    /// One published fleet (the App feeds every publish through here): a
    /// device that was in progress and now reads readable has its
    /// notice-&gt;data transition under way - the spinner's job is done.
    /// The settle is SILENT (no <see cref="InProgressChanged"/>): the
    /// visible line refreshes with this fleet's next projection (the
    /// monitor tick), and re-projecting at the settle would flash the stale
    /// fleet's notice + button back for the seconds until the data lands.
    /// </summary>
    public void ObservePublish(IReadOnlyList<SmartWearObservation> observations)
    {
        foreach (SmartWearObservation observation in observations)
        {
            if (!observation.Snapshot.IsReadable)
            {
                continue;
            }

            lock (_gate)
            {
                _inProgress.Remove(observation.Snapshot.DeviceName);
            }
        }
    }

    /// <summary>
    /// One click's flow, off the UI thread: launch (classifying when it
    /// returns), then - only on an actual launch - wait for the single
    /// post-enable re-read under the absolute timeout. Every exit resolves
    /// the state exactly once; anything unexpected reverts (the flow must
    /// never take the app down, and never leaves a spinner stranded).
    /// </summary>
    private async Task RunFlowAsync(SmartEnableRequest request, int flowId)
    {
        using var timeoutCts = new CancellationTokenSource();
        Task timeoutTask = Task.Delay(_absoluteTimeout, timeoutCts.Token);

        try
        {
            SmartEnableLaunchOutcome outcome = _launch(request.DeviceName, request.TypeHint);

            if (!SmartEnableLauncher.EarnsPostEnableRefresh(outcome))
            {
                // The UAC prompt was cancelled (or the launch failed):
                // nothing changed - straight back to the notice + button,
                // no spin and no re-read (the prior behaviour).
                EndFlow(request.DeviceName, flowId);
                return;
            }

            // Launched: wait for the ONE post-enable re-read to resolve,
            // under the absolute timeout. The re-read never elevates - the
            // click already happened; this is a plain read.
            Task<SmartPostEnableRefreshOutcome> refreshTask =
                _scheduleRefresh(request.DeviceName, request.TypeHint);

            Task winner = await Task.WhenAny(refreshTask, timeoutTask);
            if (ReferenceEquals(winner, timeoutTask))
            {
                // Nothing resolved in time: never spin forever.
                EndFlow(request.DeviceName, flowId);
                return;
            }

            SmartPostEnableRefreshOutcome refreshOutcome = await refreshTask;
            if (refreshOutcome == SmartPostEnableRefreshOutcome.Readable)
            {
                // The device reads now. The publish that carried the
                // readable reading settles the state SILENTLY - its
                // ObservePublish runs on the loop's thread BEFORE this
                // outcome returns - so this EndFlow is normally the
                // belt-and-braces no-op for wiring that misses the settle.
                EndFlow(request.DeviceName, flowId);
                return;
            }

            // Still switched off/unreadable, nothing readable, the read
            // failed, or a newer click superseded the refresh: nothing
            // changed as far as the spinner is concerned - back to the
            // notice + button.
            EndFlow(request.DeviceName, flowId);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[ssd-watchdog] smart enable flow failed for {request.DeviceName}: {ex.Message}");
            EndFlow(request.DeviceName, flowId);
        }
        finally
        {
            // The flow is over: stop the timeout's delay task (a finished
            // flow never needs it again).
            timeoutCts.Cancel();
            timeoutCts.Dispose();
        }
    }

    /// <summary>
    /// Ends ONE flow's in-progress state - only that flow's: the flow id
    /// guards the timeout-then-reclick race (a stale flow's late revert
    /// must never clear the spinner a newer click raised). True when it
    /// ended it (and the state change is announced).
    /// </summary>
    private bool EndFlow(string device, int flowId)
    {
        bool ended;
        lock (_gate)
        {
            ended = _inProgress.TryGetValue(device, out int current) && current == flowId;
            if (ended)
            {
                _inProgress.Remove(device);
            }
        }

        if (ended)
        {
            InProgressChanged?.Invoke(device);
        }

        return ended;
    }
}
