using SsdWatchdog.Smart;

namespace SsdWatchdog.Tests.Smart;

/// <summary>
/// The Enable action's in-progress state machine (ticket #12's refinement,
/// the spinner round): the user's hand-check saw the round trip go "static"
/// between the UAC approval and the refreshed line - "if something was
/// happening it should do like a loading spinner". Every transition is
/// pinned here with the launch and the post-enable re-read injected (the
/// real ones: the launcher + the SMART loop's scheduled refresh): the
/// click marks the state SYNCHRONOUSLY, a cancelled/failed launch reverts
/// straight away, a still-unreadable/failed/superseded re-read reverts, a
/// readable re-read settles SILENTLY (the publish's ObservePublish does it),
/// and the absolute timeout reverts no matter what - the line never spins
/// forever. No test ever raises a UAC prompt or touches a real drive.
/// </summary>
public class SmartEnableCoordinatorTests
{
    /// <summary>A generous test timeout: the timeout test injects its own
    /// short one; every other test resolves long before this.</summary>
    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(30);

    // ---------- the click's synchronous mark ----------

    [Fact]
    public async Task TheClickMarksTheDeviceInProgressBeforeTheLaunchReturns()
    {
        // The spinner is up ON THE CLICK - not after the UAC prompt is
        // answered: the launch blocks on a gate the test holds, and the
        // state (and the re-project event) must already be set.
        var launchStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var launchGate = new TaskCompletionSource<SmartEnableLaunchOutcome>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var refreshVerdict = new TaskCompletionSource<SmartPostEnableRefreshOutcome>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        int launchCalls = 0;
        var coordinator = NewCoordinator(
            launch: (_, __) =>
            {
                launchCalls++;
                launchStarted.TrySetResult();
                return launchGate.Task.Result;
            },
            scheduleRefresh: (_, __) => refreshVerdict.Task,
            timeout: TestTimeout);

        var changed = Record(coordinator);
        Task flow = coordinator.HandleEnableRequested(new SmartEnableRequest("/dev/sdb", "sat"));

        Assert.True(coordinator.IsInProgress("/dev/sdb")); // synchronous on the click
        Assert.Equal(["/dev/sdb"], changed.Snapshot);      // the re-project fired on the click

        await launchStarted.Task; // the flow's launch is now blocked on the test's gate
        Assert.Equal(1, launchCalls);

        // The launch returns (approved) and the re-read says nothing
        // changed: the state reverts, and the revert is announced.
        launchGate.SetResult(SmartEnableLaunchOutcome.Launched);
        Assert.True(coordinator.IsInProgress("/dev/sdb")); // still spinning: the re-read is pending
        Assert.Equal(1, changed.Count);                    // no second event while it waits

        refreshVerdict.SetResult(SmartPostEnableRefreshOutcome.StillUnreadable);
        await flow;

        Assert.False(coordinator.IsInProgress("/dev/sdb"));
        Assert.Equal(["/dev/sdb", "/dev/sdb"], changed.Snapshot); // click + revert
    }

    [Fact]
    public async Task AnUnknownDeviceIsNeverInProgress()
    {
        var coordinator = NewCoordinator();
        Assert.False(coordinator.IsInProgress("/dev/sdz"));
    }

    // ---------- the launch verdicts: cancel/fail revert straight away ----------

    [Theory]
    [InlineData(SmartEnableLaunchOutcome.Cancelled)]
    [InlineData(SmartEnableLaunchOutcome.Failed)]
    public async Task ACancelledOrFailedLaunchRevertsStraightAway(SmartEnableLaunchOutcome outcome)
    {
        // The ticket's explicit requirement: a cancelled UAC prompt (or any
        // failed launch) changes nothing - no spin, no re-read, straight
        // back to the notice + button (the prior behaviour).
        int scheduledCalls = 0;
        var coordinator = NewCoordinator(
            launch: (_, __) => outcome,
            scheduleRefresh: (_, __) => { scheduledCalls++; return Task.FromResult(SmartPostEnableRefreshOutcome.Readable); },
            timeout: TestTimeout);

        var changed = Record(coordinator);
        await coordinator.HandleEnableRequested(new SmartEnableRequest("/dev/sdb", "sat"));

        Assert.False(coordinator.IsInProgress("/dev/sdb"));
        Assert.Equal(0, scheduledCalls); // no re-read was ever scheduled
        Assert.Equal(["/dev/sdb", "/dev/sdb"], changed.Snapshot); // click + revert
    }

    // ---------- the re-read's verdicts ----------

    [Fact]
    public async Task AStillDisabledReReadRevertsToTheNoticeAndButton()
    {
        // The enable did not take (or the drive ignores it): the re-read
        // comes back still switched off - the spinner's wait is over and
        // the line is back to the notice + button.
        var verdict = new TaskCompletionSource<SmartPostEnableRefreshOutcome>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var coordinator = NewCoordinator(
            launch: (_, __) => SmartEnableLaunchOutcome.Launched,
            scheduleRefresh: (_, __) => verdict.Task,
            timeout: TestTimeout);

        var changed = Record(coordinator);
        Task flow = coordinator.HandleEnableRequested(new SmartEnableRequest("/dev/sdb", "sat"));
        verdict.SetResult(SmartPostEnableRefreshOutcome.StillUnreadable);
        await flow;

        Assert.False(coordinator.IsInProgress("/dev/sdb"));
        Assert.Equal(["/dev/sdb", "/dev/sdb"], changed.Snapshot); // click + revert
    }

    [Theory]
    [InlineData(SmartPostEnableRefreshOutcome.NoSnapshot)]
    [InlineData(SmartPostEnableRefreshOutcome.NotPublished)]
    [InlineData(SmartPostEnableRefreshOutcome.Failed)]
    [InlineData(SmartPostEnableRefreshOutcome.Superseded)]
    public async Task AnyReReadVerdictThatChangedNothingReverts(SmartPostEnableRefreshOutcome outcome)
    {
        // Nothing readable, nothing published, the read failed, or a newer
        // click superseded this one: as far as the spinner is concerned
        // nothing changed - back to the notice + button.
        var coordinator = NewCoordinator(
            launch: (_, __) => SmartEnableLaunchOutcome.Launched,
            scheduleRefresh: (_, __) => Task.FromResult(outcome),
            timeout: TestTimeout);

        await coordinator.HandleEnableRequested(new SmartEnableRequest("/dev/sdb", null));

        Assert.False(coordinator.IsInProgress("/dev/sdb"));
    }

    [Fact]
    public async Task TheReReadIsAddressedExactlyAsTheFleetReadDid()
    {
        // The scheduled re-read carries the device + the scan-open type hint
        // (the same identity the notice's button carries).
        var scheduled = new List<(string Device, string? Hint)>();
        var coordinator = NewCoordinator(
            launch: (_, __) => SmartEnableLaunchOutcome.Launched,
            scheduleRefresh: (device, hint) =>
            {
                scheduled.Add((device, hint));
                return Task.FromResult(SmartPostEnableRefreshOutcome.StillUnreadable);
            },
            timeout: TestTimeout);

        await coordinator.HandleEnableRequested(new SmartEnableRequest("/dev/sdb", "sat"));

        Assert.Equal([("/dev/sdb", "sat")], scheduled);
    }

    // ---------- the readable settle: silent, publish-side ----------

    [Fact]
    public async Task AReadablePublishSettlesTheStateSilently()
    {
        // The re-read comes back readable and the merged fleet publishes it:
        // the publish settles the state (ObservePublish) WITHOUT a re-project
        // event - the line refreshes with the fleet's next projection, and
        // re-projecting at the settle would flash the stale fleet's notice +
        // button back for the seconds until the data lands.
        var verdict = new TaskCompletionSource<SmartPostEnableRefreshOutcome>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var coordinator = NewCoordinator(
            launch: (_, __) => SmartEnableLaunchOutcome.Launched,
            scheduleRefresh: (_, __) => verdict.Task,
            timeout: TestTimeout);

        var changed = Record(coordinator);
        Task flow = coordinator.HandleEnableRequested(new SmartEnableRequest("/dev/sdb", "sat"));

        // The publish carrying the readable reading arrives (the loop's
        // OnSmartSampled feeds every publish through ObservePublish).
        coordinator.ObservePublish(
        [
            new SmartWearObservation("E:", new SmartDeviceSnapshot("/dev/sdb", "ST4000DM004")),
        ]);

        Assert.False(coordinator.IsInProgress("/dev/sdb")); // settled...
        Assert.Equal(["/dev/sdb"], changed.Snapshot);       // ...silently: only the click's event

        verdict.SetResult(SmartPostEnableRefreshOutcome.Readable);
        await flow;

        Assert.False(coordinator.IsInProgress("/dev/sdb")); // the flow's own exit changes nothing
        Assert.Equal(["/dev/sdb"], changed.Snapshot);       // still no second event
    }

    [Fact]
    public async Task AnUnreadablePublishNeverSettlesTheState()
    {
        // A publish that still says the device is unreadable leaves the
        // spinner alone: only a readable reading settles it.
        var verdict = new TaskCompletionSource<SmartPostEnableRefreshOutcome>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var coordinator = NewCoordinator(
            launch: (_, __) => SmartEnableLaunchOutcome.Launched,
            scheduleRefresh: (_, __) => verdict.Task,
            timeout: TestTimeout);

        Task flow = coordinator.HandleEnableRequested(new SmartEnableRequest("/dev/sdb", "sat"));

        coordinator.ObservePublish(
        [
            new SmartWearObservation("E:", new SmartDeviceSnapshot("/dev/sdb", "ST4000DM004", IsReadable: false, SmartSupport: SmartSupportState.Disabled)),
        ]);
        Assert.True(coordinator.IsInProgress("/dev/sdb"));

        verdict.SetResult(SmartPostEnableRefreshOutcome.StillUnreadable);
        await flow;
        Assert.False(coordinator.IsInProgress("/dev/sdb"));
    }

    [Fact]
    public async Task AReadablePublishNeverTouchesADeviceThatIsNotInProgress()
    {
        // The hook runs on EVERY publish: a device with no Enable action in
        // flight is untouched (no state, no event).
        var coordinator = NewCoordinator(timeout: TestTimeout);
        var changed = Record(coordinator);

        coordinator.ObservePublish(
        [
            new SmartWearObservation("E:", new SmartDeviceSnapshot("/dev/sdb", "ST4000DM004")),
        ]);

        Assert.False(coordinator.IsInProgress("/dev/sdb"));
        Assert.Empty(changed.Snapshot);
    }

    // ---------- the absolute timeout: never spin forever ----------

    [Fact]
    public async Task TheAbsoluteTimeoutRevertsTheSpinnerWhenNothingResolves()
    {
        // The launch happened but the re-read never answers: the absolute
        // timeout ends the spin - the line is back to the notice + button.
        var verdict = new TaskCompletionSource<SmartPostEnableRefreshOutcome>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        int scheduledCalls = 0;
        var coordinator = NewCoordinator(
            launch: (_, __) => SmartEnableLaunchOutcome.Launched,
            scheduleRefresh: (_, __) => { scheduledCalls++; return verdict.Task; },
            timeout: TimeSpan.FromMilliseconds(150));

        var changed = Record(coordinator);
        Task flow = coordinator.HandleEnableRequested(new SmartEnableRequest("/dev/sdb", "sat"));
        await flow; // completes when the timeout fires (the re-read stays pending)

        Assert.False(coordinator.IsInProgress("/dev/sdb"));
        Assert.Equal(1, scheduledCalls); // the re-read WAS scheduled (the launch happened)...
        Assert.Equal(["/dev/sdb", "/dev/sdb"], changed.Snapshot); // ...but the spinner did not outspin the window
        verdict.TrySetResult(SmartPostEnableRefreshOutcome.Readable); // cleanup: the pending task dies quietly
    }

    [Fact]
    public void TheAbsoluteTimeoutSitsInTheTicketsWindow()
    {
        // The brief's ~60-90 s: the spinner never outspins this window from
        // the click, whatever the launch and the re-read do.
        Assert.InRange(
            SmartEnableCoordinator.DefaultAbsoluteTimeout,
            TimeSpan.FromSeconds(60),
            TimeSpan.FromSeconds(90));
        Assert.Equal(
            TimeSpan.FromSeconds(SmartEnableCoordinator.DefaultAbsoluteTimeoutSeconds),
            SmartEnableCoordinator.DefaultAbsoluteTimeout);
    }

    // ---------- one flow per device; stale flows never clear newer ones ----------

    [Fact]
    public async Task ASecondClickOnAnInProgressDeviceStartsNoSecondFlow()
    {
        // The spinner replaced the button, so a real second click cannot
        // reach here - but the guard keeps one-flow-per-device true anyway:
        // the second click changes nothing (no second launch, no event).
        var launchStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var launchGate = new TaskCompletionSource<SmartEnableLaunchOutcome>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        int launchCalls = 0;
        var coordinator = NewCoordinator(
            launch: (_, __) =>
            {
                launchCalls++;
                launchStarted.TrySetResult();
                return launchGate.Task.Result;
            },
            scheduleRefresh: (_, __) => Task.FromResult(SmartPostEnableRefreshOutcome.Readable),
            timeout: TestTimeout);

        var changed = Record(coordinator);
        Task flow = coordinator.HandleEnableRequested(new SmartEnableRequest("/dev/sdb", null));
        await launchStarted.Task; // the first flow is in flight (blocked on the gate)...

        Task second = coordinator.HandleEnableRequested(new SmartEnableRequest("/dev/sdb", null)); // ...the second click lands on it

        Assert.Equal(1, launchCalls);  // no second launch...
        Assert.Equal(1, changed.Count); // ...and no second event.

        launchGate.SetResult(SmartEnableLaunchOutcome.Launched);
        await Task.WhenAll(flow, second);
        Assert.False(coordinator.IsInProgress("/dev/sdb"));
    }

    [Fact]
    public async Task AClickAfterARevertStartsAFreshFlow()
    {
        // The revert put the button back: the next click is a new flow (the
        // launch runs again, the state marks again).
        int launchCalls = 0;
        var coordinator = NewCoordinator(
            launch: (_, __) =>
            {
                launchCalls++;
                return launchCalls == 1
                    ? SmartEnableLaunchOutcome.Cancelled
                    : SmartEnableLaunchOutcome.Launched;
            },
            scheduleRefresh: (_, __) => Task.FromResult(SmartPostEnableRefreshOutcome.Readable),
            timeout: TestTimeout);

        await coordinator.HandleEnableRequested(new SmartEnableRequest("/dev/sdb", null));
        Assert.False(coordinator.IsInProgress("/dev/sdb"));

        await coordinator.HandleEnableRequested(new SmartEnableRequest("/dev/sdb", null));
        Assert.Equal(2, launchCalls);
        Assert.False(coordinator.IsInProgress("/dev/sdb")); // the readable settle ran with it
    }

    [Fact]
    public async Task AStaleFlowLateRevertNeverClearsANewerClicksSpinner()
    {
        // The timeout-then-reclick race the flow ids guard: a publish
        // settles flow 1's state silently, a newer click raises flow 2, and
        // flow 1's late verdict must never clear flow 2's spinner.
        var verdict1 = new TaskCompletionSource<SmartPostEnableRefreshOutcome>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var verdict2 = new TaskCompletionSource<SmartPostEnableRefreshOutcome>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var schedule1Started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int scheduledCalls = 0;
        var coordinator = NewCoordinator(
            launch: (_, __) => SmartEnableLaunchOutcome.Launched,
            scheduleRefresh: (_, __) =>
            {
                scheduledCalls++;
                if (scheduledCalls == 1)
                {
                    schedule1Started.TrySetResult(); // flow 1 is now waiting on verdict1...
                    return verdict1.Task;
                }
                return verdict2.Task; // ...so flow 2 (the newer click) gets verdict2, deterministically.
            },
            timeout: TestTimeout);

        Task flow1 = coordinator.HandleEnableRequested(new SmartEnableRequest("/dev/sdb", null));
        await schedule1Started.Task;

        // A readable publish settles flow 1's state silently...
        coordinator.ObservePublish(
        [
            new SmartWearObservation("E:", new SmartDeviceSnapshot("/dev/sdb", "ST4000DM004")),
        ]);
        Assert.False(coordinator.IsInProgress("/dev/sdb"));

        // ...and the user clicks again (the line still showed the spinner -
        // the settle is silent): flow 2 raises its own spinner.
        Task flow2 = coordinator.HandleEnableRequested(new SmartEnableRequest("/dev/sdb", null));
        Assert.True(coordinator.IsInProgress("/dev/sdb"));

        // Flow 1's late verdict arrives: it must NOT clear flow 2's state.
        verdict1.SetResult(SmartPostEnableRefreshOutcome.StillUnreadable);
        await flow1;
        Assert.True(coordinator.IsInProgress("/dev/sdb")); // flow 2 still spins

        verdict2.SetResult(SmartPostEnableRefreshOutcome.Readable);
        await flow2;
        Assert.False(coordinator.IsInProgress("/dev/sdb"));
    }

    // ---------- harness ----------

    private static SmartEnableCoordinator NewCoordinator(
        Func<string, string?, SmartEnableLaunchOutcome>? launch = null,
        Func<string, string?, Task<SmartPostEnableRefreshOutcome>>? scheduleRefresh = null,
        TimeSpan? timeout = null) => new(
        scheduleRefresh: scheduleRefresh ?? ((_, __) => Task.FromResult(SmartPostEnableRefreshOutcome.Readable)),
        launch: launch,
        absoluteTimeout: timeout ?? TestTimeout);

    /// <summary>Records every <see cref="SmartEnableCoordinator.InProgressChanged"/>
    /// device (thread-safe: the event fires from the flow's thread and the
    /// test's).</summary>
    private sealed class ChangeRecorder
    {
        private readonly List<string> _devices = [];
        private readonly object _gate = new();

        public void Add(string device)
        {
            lock (_gate)
            {
                _devices.Add(device);
            }
        }

        public IReadOnlyList<string> Snapshot
        {
            get
            {
                lock (_gate)
                {
                    return _devices.ToList();
                }
            }
        }

        public int Count
        {
            get
            {
                lock (_gate)
                {
                    return _devices.Count;
                }
            }
        }
    }

    private static ChangeRecorder Record(SmartEnableCoordinator coordinator)
    {
        var recorder = new ChangeRecorder();
        coordinator.InProgressChanged += recorder.Add;
        return recorder;
    }
}
