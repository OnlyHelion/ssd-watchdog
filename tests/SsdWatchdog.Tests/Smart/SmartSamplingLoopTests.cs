using SsdWatchdog.Smart;

namespace SsdWatchdog.Tests.Smart;

/// <summary>
/// The SMART sampling cycle's robustness (ticket #11): one fleet read per
/// cycle, and when a device's snapshot comes back unreadable, ONE in-cycle
/// retry a few seconds later - still inside the same hourly cycle, never a
/// second cadence - then re-map and publish the better of the two attempts.
/// A failed cycle stays skipped-never-fatal. Ticket #33: a drive-level
/// "switched off" report (ticket #12) earns the same in-cycle retry as a
/// CONFIRMING re-read - smartmontools decides "enabled" through one SMART
/// RETURN STATUS probe whose failure reads exactly like a disabled drive, so
/// two agreeing reads are what confirms the state (a genuinely switched-off
/// drive agrees and keeps its notice). Ticket #12's
/// refinement adds the separate post-enable tests: ONE targeted device
/// re-read after the user's Enable click, merged into the last published
/// fleet - never an hourly retry, never an elevation. Tested at the
/// loop seam with a scripted fake reader + fake letter map (the spec's
/// engine-seam convention): the live smartctl adapter is verified on real
/// hardware.
/// </summary>
public class SmartSamplingLoopTests
{
    /// <summary>Scripted fleet reader: each read returns the next scripted fleet
    /// (the last one repeats once the script runs out - a test that should NOT
    /// retry fails on the read count, never on a queue exception). ReadCount
    /// is the assertion surface: how many attempts the cycle made.</summary>
    private sealed class FakeSmartReader : ISmartReader
    {
        private readonly Queue<IReadOnlyList<SmartDeviceSnapshot>> _fleets = new();
        private readonly Queue<SmartDeviceSnapshot?> _targeted = new();

        public int ReadCount { get; private set; }

        /// <summary>When set, the Nth read (1-based) throws instead of reading
        /// (0 = never) - the retry-blew-up shape.</summary>
        public int ThrowOnReadNumber { get; set; }

        public Exception? ThrowOn { get; set; }

        /// <summary>When set, the TARGETED read (the post-enable re-read)
        /// throws instead of reading - the re-read-blew-up shape (ticket
        /// #12's refinement, the spinner round: the Enable flow reverts its
        /// spinner on the Failed verdict).</summary>
        public Exception? ThrowOnTargeted { get; set; }

        /// <summary>The targeted reads the post-enable path made (ticket #12's
        /// refinement): how many, and which device/hint they addressed.</summary>
        public int TargetedReadCount { get; private set; }
        public List<(string Device, string? TypeHint)> TargetedReads { get; } = [];

        public void Script(params IReadOnlyList<SmartDeviceSnapshot>[] fleets)
        {
            foreach (var fleet in fleets)
            {
                _fleets.Enqueue(fleet);
            }
        }

        /// <summary>Script the targeted reads (the post-enable re-read): each
        /// call returns the next scripted snapshot (the last one repeats once
        /// the script runs out - same sticky shape as the fleets). Null is a
        /// scripted "nothing readable at all" (bundled smartctl missing).</summary>
        public void ScriptTargeted(params SmartDeviceSnapshot?[] snapshots)
        {
            foreach (var snapshot in snapshots)
            {
                _targeted.Enqueue(snapshot);
            }
        }

        public Task<IReadOnlyList<SmartDeviceSnapshot>> ReadFleetAsync(CancellationToken cancellationToken)
        {
            ReadCount++;
            if (ThrowOnReadNumber == ReadCount && ThrowOn is not null)
            {
                throw ThrowOn;
            }

            if (_fleets.Count > 1)
            {
                return Task.FromResult(_fleets.Dequeue());
            }

            return Task.FromResult(_fleets.Peek());
        }

        public Task<SmartDeviceSnapshot?> ReadDeviceAsync(string device, string? typeHint, CancellationToken cancellationToken)
        {
            TargetedReadCount++;
            TargetedReads.Add((device, typeHint));

            if (ThrowOnTargeted is not null)
            {
                throw ThrowOnTargeted;
            }

            if (_targeted.Count > 1)
            {
                return Task.FromResult(_targeted.Dequeue());
            }

            return Task.FromResult(_targeted.Peek());
        }
    }

    /// <summary>Deterministic letter map: device -> letter per script; devices
    /// the script does not mention stay unmapped (the real map's graceful
    /// shape - wear still reported per device).</summary>
    private sealed class FakeDriveMap : IPhysicalDriveMap
    {
        private readonly Dictionary<string, string> _letters = new(StringComparer.Ordinal);

        public FakeDriveMap WithLetter(string device, string letter)
        {
            _letters[device] = letter;
            return this;
        }

        public IReadOnlyList<SmartWearObservation> MapToDrives(IReadOnlyList<SmartDeviceSnapshot> snapshots) =>
            snapshots
                .Select(s => new SmartWearObservation(_letters.GetValueOrDefault(s.DeviceName), s))
                .ToList();
    }

    private static SmartDeviceSnapshot Snap(
        string device,
        string model = "Test Drive",
        bool readable = true,
        SmartSupportState support = SmartSupportState.Unknown) => new(
        DeviceName: device,
        ModelName: model,
        Protocol: SmartDeviceProtocol.Ata,
        IsReadable: readable,
        ErrorMessage: readable ? null : "Read SMART data failed: device busy.",
        ExitStatus: readable ? 4 : 2,
        SmartStatusPassed: readable,
        SmartSupport: support);

    /// <summary>Run exactly one cycle through the loop's seam (the internal
    /// SampleAndPublishAsync - Start()/timer timing is not under test), with
    /// the retry delay injected (zero in tests: no real waiting).</summary>
    private static async Task RunOneCycleAsync(
        ISmartReader reader,
        IPhysicalDriveMap map,
        List<IReadOnlyList<SmartWearObservation>> published,
        TimeSpan retryDelay = default)
    {
        var loop = NewLoop(reader, map, published, retryDelay);
        await loop.SampleAndPublishAsync(CancellationToken.None);
    }

    /// <summary>The loop under test with every delay injected at zero: the
    /// timings around the seams (retry, post-enable wait) are timing, not
    /// behaviour - the tests drive the internal seam methods directly.</summary>
    private static SmartSamplingLoop NewLoop(
        ISmartReader reader,
        IPhysicalDriveMap map,
        List<IReadOnlyList<SmartWearObservation>> published,
        TimeSpan retryDelay = default,
        TimeSpan postEnableRefreshDelay = default) => new(
        reader, map, published.Add,
        interval: TimeSpan.FromHours(1),
        initialDelay: TimeSpan.Zero,
        retryDelay: retryDelay,
        postEnableRefreshDelay: postEnableRefreshDelay);

    [Fact]
    public async Task FirstAttemptFailureRetrySuccessPublishesReadableData()
    {
        // Ticket #11's core shape: the first fleet read comes back with one
        // device unreadable; the in-cycle retry reads it fine. The cycle
        // publishes ONCE, with the readable data - the user never sees the
        // transient miss.
        var reader = new FakeSmartReader();
        reader.Script(
            [Snap("/dev/sda", "Drive A"), Snap("/dev/sdb", "Drive B", readable: false)],
            [Snap("/dev/sda", "Drive A"), Snap("/dev/sdb", "Drive B")]);
        var map = new FakeDriveMap()
            .WithLetter("/dev/sda", "C:")
            .WithLetter("/dev/sdb", "E:");
        var published = new List<IReadOnlyList<SmartWearObservation>>();

        await RunOneCycleAsync(reader, map, published, retryDelay: TimeSpan.Zero);

        Assert.Equal(2, reader.ReadCount); // one attempt + one in-cycle retry
        var observations = Assert.Single(published); // published exactly once
        Assert.Equal(2, observations.Count);
        Assert.All(observations, o => Assert.True(o.Snapshot.IsReadable));
        Assert.Equal("E:", observations.Single(o => o.Snapshot.DeviceName == "/dev/sdb").Drive);
    }

    [Fact]
    public async Task RetryAlsoFailingKeepsTheGracefulUnreadableLine()
    {
        // Both attempts fail for one device: the cycle still publishes (never
        // fatal), and the device keeps its graceful unreadable state - the
        // wear line degrades, nothing else changes.
        var reader = new FakeSmartReader();
        reader.Script(
            [Snap("/dev/sda", "Drive A"), Snap("/dev/sdb", "Drive B", readable: false)],
            [Snap("/dev/sda", "Drive A"), Snap("/dev/sdb", "Drive B", readable: false)]);
        var map = new FakeDriveMap().WithLetter("/dev/sda", "C:").WithLetter("/dev/sdb", "E:");
        var published = new List<IReadOnlyList<SmartWearObservation>>();

        await RunOneCycleAsync(reader, map, published, retryDelay: TimeSpan.Zero);

        Assert.Equal(2, reader.ReadCount);
        var observations = Assert.Single(published);
        Assert.Equal(2, observations.Count);
        Assert.True(observations.Single(o => o.Snapshot.DeviceName == "/dev/sda").Snapshot.IsReadable);
        Assert.False(observations.Single(o => o.Snapshot.DeviceName == "/dev/sdb").Snapshot.IsReadable);
    }

    [Fact]
    public async Task NoRetryWhenTheFirstAttemptIsFullyReadable()
    {
        // The common case: everything readable, one read, one publish - the
        // retry never fires and the hourly cadence stays untouched.
        var reader = new FakeSmartReader();
        reader.Script([Snap("/dev/sda", "Drive A"), Snap("/dev/sdb", "Drive B")]);
        var map = new FakeDriveMap().WithLetter("/dev/sda", "C:").WithLetter("/dev/sdb", "E:");
        var published = new List<IReadOnlyList<SmartWearObservation>>();

        await RunOneCycleAsync(reader, map, published, retryDelay: TimeSpan.Zero);

        Assert.Equal(1, reader.ReadCount);
        var observations = Assert.Single(published);
        Assert.All(observations, o => Assert.True(o.Snapshot.IsReadable));
    }

    [Fact]
    public async Task SwitchedOffDeviceEarnsOneConfirmingReReadAndTheNoticeStandsWhenItAgrees()
    {
        // Ticket #33: smartmontools' enabled=false is not yet confirmation -
        // on non-elevated Windows the verdict rides on ONE SMART RETURN
        // STATUS probe, and any failure of that command reads exactly like a
        // disabled drive. The cycle's in-cycle retry now CONFIRMS the
        // switched-off report: a genuinely switched-off drive agrees on the
        // re-read, the published fleet keeps the state, and the notice +
        // Enable button stay (ticket #12's feature, ~5 s later).
        var reader = new FakeSmartReader();
        reader.Script(
            [Snap("/dev/sda", "Drive A"),
             Snap("/dev/sdb", "Drive B", readable: false, support: SmartSupportState.Disabled)]);
        var map = new FakeDriveMap().WithLetter("/dev/sda", "C:").WithLetter("/dev/sdb", "E:");
        var published = new List<IReadOnlyList<SmartWearObservation>>();

        await RunOneCycleAsync(reader, map, published, retryDelay: TimeSpan.Zero);

        Assert.Equal(2, reader.ReadCount); // one attempt + the confirming re-read
        var observations = Assert.Single(published);
        var sdb = observations.Single(o => o.Snapshot.DeviceName == "/dev/sdb");
        Assert.False(sdb.Snapshot.IsReadable);
        Assert.Equal(SmartSupportState.Disabled, sdb.Snapshot.SmartSupport);
    }

    [Fact]
    public async Task SwitchedOffReportThatTheReReadCorrectsPublishesTheRealData()
    {
        // Ticket #33's false notice, pinned: one cycle read said switched-off
        // while the drive was in fact enabled (smartmontools' enabled=false
        // can come from a failed SMART RETURN STATUS probe - the user's
        // manual smartctl said Enabled while the demo showed the notice).
        // The confirming re-read reads the drive fine - the better-attempt
        // merge publishes the real data, so the false notice never reaches
        // the views (the cycle publishes once, corrected).
        var reader = new FakeSmartReader();
        reader.Script(
            [Snap("/dev/sda", "Drive A"),
             Snap("/dev/sdb", "Drive B", readable: false, support: SmartSupportState.Disabled)],
            [Snap("/dev/sda", "Drive A"),
             Snap("/dev/sdb", "Drive B", support: SmartSupportState.Enabled)]);
        var map = new FakeDriveMap().WithLetter("/dev/sda", "C:").WithLetter("/dev/sdb", "E:");
        var published = new List<IReadOnlyList<SmartWearObservation>>();

        await RunOneCycleAsync(reader, map, published, retryDelay: TimeSpan.Zero);

        Assert.Equal(2, reader.ReadCount);
        var observations = Assert.Single(published); // published once, with the corrected fleet
        var sdb = observations.Single(o => o.Snapshot.DeviceName == "/dev/sdb");
        Assert.True(sdb.Snapshot.IsReadable);
        Assert.Equal(SmartSupportState.Enabled, sdb.Snapshot.SmartSupport);
        Assert.Equal("E:", sdb.Drive);
    }

    [Fact]
    public async Task UnsupportedDriveIsNotRetriedEither()
    {
        // available=false: the drive reports no SMART support at all - the
        // same stable-state reasoning as switched-off.
        var reader = new FakeSmartReader();
        reader.Script(
            [Snap("/dev/sda", "Drive A"),
             Snap("/dev/sdb", "Drive B", readable: false, support: SmartSupportState.Unsupported)]);
        var map = new FakeDriveMap().WithLetter("/dev/sda", "C:").WithLetter("/dev/sdb", "E:");
        var published = new List<IReadOnlyList<SmartWearObservation>>();

        await RunOneCycleAsync(reader, map, published, retryDelay: TimeSpan.Zero);

        Assert.Equal(1, reader.ReadCount);
    }

    [Fact]
    public async Task AFailedRetryStillPublishesTheFirstAttempt()
    {
        // The retry itself blew up (reader threw): the cycle degrades to the
        // first attempt's state - never fatal, never worse than no publish.
        var reader = new FakeSmartReader();
        reader.Script([Snap("/dev/sda", "Drive A"), Snap("/dev/sdb", "Drive B", readable: false)]);
        reader.ThrowOnReadNumber = 2;
        reader.ThrowOn = new InvalidOperationException("retry fleet read failed");
        var map = new FakeDriveMap().WithLetter("/dev/sda", "C:").WithLetter("/dev/sdb", "E:");
        var published = new List<IReadOnlyList<SmartWearObservation>>();

        await RunOneCycleAsync(reader, map, published, retryDelay: TimeSpan.Zero);

        Assert.Equal(2, reader.ReadCount);
        var observations = Assert.Single(published);
        Assert.True(observations.Single(o => o.Snapshot.DeviceName == "/dev/sda").Snapshot.IsReadable);
        Assert.False(observations.Single(o => o.Snapshot.DeviceName == "/dev/sdb").Snapshot.IsReadable);
    }

    [Fact]
    public async Task TheRetryNeverLosesReadableDataTheFirstAttemptHad()
    {
        // Merge semantics: per device, the better of the two attempts wins.
        // sdc was unreadable first and reads fine on the retry (retry wins);
        // sdb was readable first and flaked on the retry (first attempt kept
        // - a retry must never degrade the cycle).
        var reader = new FakeSmartReader();
        reader.Script(
            [Snap("/dev/sda", "Drive A"), Snap("/dev/sdb", "Drive B"),
             Snap("/dev/sdc", "Drive C", readable: false)],
            [Snap("/dev/sda", "Drive A"), Snap("/dev/sdb", "Drive B", readable: false),
             Snap("/dev/sdc", "Drive C")]);
        var map = new FakeDriveMap()
            .WithLetter("/dev/sda", "C:")
            .WithLetter("/dev/sdb", "D:")
            .WithLetter("/dev/sdc", "E:");
        var published = new List<IReadOnlyList<SmartWearObservation>>();

        await RunOneCycleAsync(reader, map, published, retryDelay: TimeSpan.Zero);

        Assert.Equal(2, reader.ReadCount);
        var observations = Assert.Single(published);
        Assert.Equal(3, observations.Count);
        Assert.True(observations.Single(o => o.Snapshot.DeviceName == "/dev/sdb").Snapshot.IsReadable);
        Assert.True(observations.Single(o => o.Snapshot.DeviceName == "/dev/sdc").Snapshot.IsReadable);
    }

    // ---------- ticket #12's refinement: the post-enable re-read ----------

    [Fact]
    public async Task PostEnableRefreshReReadsTheDeviceAndPublishesTheMergedFleet()
    {
        // The Enable click's follow-up: ONE targeted re-read of the device a
        // few seconds later (driven here through the internal seam - the wait
        // is timing), replacing that device's entry in the LAST published
        // fleet. The rest of the fleet rides untouched (the engine's wear
        // feed is wholesale), and the targeted read addresses the device
        // exactly as the fleet read did (device + scan-open type hint).
        var reader = new FakeSmartReader();
        reader.Script(
            [Snap("/dev/sda", "Drive A"),
             Snap("/dev/sdb", "Drive B", readable: false, support: SmartSupportState.Disabled)]);
        reader.ScriptTargeted(Snap("/dev/sdb", "Drive B")); // SMART now reads
        var map = new FakeDriveMap().WithLetter("/dev/sda", "C:").WithLetter("/dev/sdb", "E:");
        var published = new List<IReadOnlyList<SmartWearObservation>>();
        var loop = NewLoop(reader, map, published);

        await loop.SampleAndPublishAsync(CancellationToken.None);
        SmartPostEnableRefreshOutcome outcome =
            await loop.PostEnableRefreshAsync("/dev/sdb", "sat", CancellationToken.None);

        // Ticket #12's refinement, the spinner round: the verdict the Enable
        // flow waits on - the device reads now (the spinner's settle rides
        // the publish this call made).
        Assert.Equal(SmartPostEnableRefreshOutcome.Readable, outcome);
        Assert.Equal(2, reader.ReadCount); // the cycle's fleet reads (attempt + ticket #33's confirming re-read for the disabled device): untouched by this path
        Assert.Equal(1, reader.TargetedReadCount);
        Assert.Equal(("/dev/sdb", "sat"), reader.TargetedReads.Single());

        Assert.Equal(2, published.Count); // the cycle published, then the refresh
        var observations = published[1];
        Assert.Equal(2, observations.Count); // the whole fleet rides
        Assert.Equal("/dev/sda", observations[0].Snapshot.DeviceName); // position kept
        Assert.Equal("/dev/sdb", observations[1].Snapshot.DeviceName);
        Assert.True(observations.Single(o => o.Snapshot.DeviceName == "/dev/sdb").Snapshot.IsReadable);
        Assert.Equal("E:", observations.Single(o => o.Snapshot.DeviceName == "/dev/sdb").Drive);
        Assert.True(observations.Single(o => o.Snapshot.DeviceName == "/dev/sda").Snapshot.IsReadable);
    }

    [Fact]
    public async Task PostEnableRefreshThatStillReadsDisabledKeepsTheNotice()
    {
        // The enable did not take (or the drive ignores it): the targeted
        // re-read still comes back switched-off - the merged publish keeps
        // that state, so the existing copy applies and the notice stays.
        var reader = new FakeSmartReader();
        reader.Script(
            [Snap("/dev/sda", "Drive A"),
             Snap("/dev/sdb", "Drive B", readable: false, support: SmartSupportState.Disabled)]);
        reader.ScriptTargeted(
            Snap("/dev/sdb", "Drive B", readable: false, support: SmartSupportState.Disabled));
        var map = new FakeDriveMap().WithLetter("/dev/sda", "C:").WithLetter("/dev/sdb", "E:");
        var published = new List<IReadOnlyList<SmartWearObservation>>();
        var loop = NewLoop(reader, map, published);

        await loop.SampleAndPublishAsync(CancellationToken.None);
        SmartPostEnableRefreshOutcome outcome =
            await loop.PostEnableRefreshAsync("/dev/sdb", null, CancellationToken.None);

        var observations = published[1];
        var sdb = observations.Single(o => o.Snapshot.DeviceName == "/dev/sdb");
        Assert.False(sdb.Snapshot.IsReadable);
        Assert.Equal(SmartSupportState.Disabled, sdb.Snapshot.SmartSupport);

        // Ticket #12's refinement, the spinner round: the verdict says
        // nothing changed - the Enable flow reverts its spinner on it (the
        // notice + button come back).
        Assert.Equal(SmartPostEnableRefreshOutcome.StillUnreadable, outcome);
    }

    [Fact]
    public async Task PostEnableRefreshWithoutSmartctlPublishesNothing()
    {
        // The bundled smartctl is missing (broken install): the targeted read
        // answers null - nothing honest to publish, the line stays as it is
        // until the next hourly cycle.
        var reader = new FakeSmartReader();
        reader.Script([Snap("/dev/sda", "Drive A")]);
        reader.ScriptTargeted((SmartDeviceSnapshot?)null);
        var map = new FakeDriveMap().WithLetter("/dev/sda", "C:");
        var published = new List<IReadOnlyList<SmartWearObservation>>();
        var loop = NewLoop(reader, map, published);

        await loop.SampleAndPublishAsync(CancellationToken.None);
        SmartPostEnableRefreshOutcome outcome =
            await loop.PostEnableRefreshAsync("/dev/sdb", null, CancellationToken.None);

        Assert.Equal(1, reader.TargetedReadCount);
        Assert.Single(published); // only the cycle's publish: the refresh stayed silent

        // Ticket #12's refinement, the spinner round: nothing readable at
        // all - the verdict says so, and the Enable flow reverts on it.
        Assert.Equal(SmartPostEnableRefreshOutcome.NoSnapshot, outcome);
    }

    [Fact]
    public async Task PostEnableRefreshWithoutAPublishedFleetReportsNotPublished()
    {
        // No hourly cycle has published yet: the targeted read is honest
        // (the device reads) but there is no fleet to merge into - nothing
        // publishes, and the verdict says the next cycle carries it.
        var reader = new FakeSmartReader();
        reader.ScriptTargeted(Snap("/dev/sdb", "Drive B"));
        var map = new FakeDriveMap().WithLetter("/dev/sdb", "E:");
        var published = new List<IReadOnlyList<SmartWearObservation>>();
        var loop = NewLoop(reader, map, published);

        SmartPostEnableRefreshOutcome outcome =
            await loop.PostEnableRefreshAsync("/dev/sdb", null, CancellationToken.None);

        Assert.Equal(SmartPostEnableRefreshOutcome.NotPublished, outcome);
        Assert.Empty(published); // nothing published: the line stays until the cycle
    }

    [Fact]
    public async Task PostEnableRefreshWhoseReadFailsReportsFailed()
    {
        // The targeted read blew up (device busy, timeout...): the verdict
        // says Failed - nothing published (the line stays until the next
        // cycle), and the Enable flow reverts its spinner on it.
        var reader = new FakeSmartReader { ThrowOnTargeted = new InvalidOperationException("device busy") };
        reader.Script([Snap("/dev/sda", "Drive A")]);
        var map = new FakeDriveMap().WithLetter("/dev/sda", "C:");
        var published = new List<IReadOnlyList<SmartWearObservation>>();
        var loop = NewLoop(reader, map, published);
        await loop.SampleAndPublishAsync(CancellationToken.None);

        SmartPostEnableRefreshOutcome outcome =
            await loop.PostEnableRefreshAsync("/dev/sdb", null, CancellationToken.None);

        Assert.Equal(SmartPostEnableRefreshOutcome.Failed, outcome);
        Assert.Single(published); // only the cycle's publish: the failed read stayed silent
    }

    [Fact]
    public async Task SchedulePostEnableRefreshResolvesWithTheVerdict()
    {
        // The scheduling shape the Enable flow waits on (ticket #12's
        // refinement, the spinner round): the returned task resolves with
        // what the re-read concluded - the delay injected at zero (the wait
        // around the seam is timing, not behaviour).
        var reader = new FakeSmartReader();
        reader.Script([Snap("/dev/sda", "Drive A")]);
        reader.ScriptTargeted(Snap("/dev/sdb", "Drive B"));
        var map = new FakeDriveMap().WithLetter("/dev/sda", "C:").WithLetter("/dev/sdb", "E:");
        var published = new List<IReadOnlyList<SmartWearObservation>>();
        var loop = NewLoop(reader, map, published);
        await loop.SampleAndPublishAsync(CancellationToken.None);

        Task<SmartPostEnableRefreshOutcome> verdict = loop.SchedulePostEnableRefresh("/dev/sdb", "sat");
        SmartPostEnableRefreshOutcome outcome = await verdict;

        Assert.Equal(SmartPostEnableRefreshOutcome.Readable, outcome);
        Assert.Equal(("/dev/sdb", "sat"), reader.TargetedReads.Single());
    }

    [Fact]
    public async Task ANewerClickSupersedesThePendingRefreshAndBothHearAVerdict()
    {
        // One pending refresh at a time (the fresher intent wins): the
        // superseded refresh resolves Superseded - the waiting Enable flow
        // always hears a verdict, so its spinner never waits on a dead task.
        var reader = new FakeSmartReader();
        reader.Script([Snap("/dev/sda", "Drive A")]);
        reader.ScriptTargeted(Snap("/dev/sdb", "Drive B"));
        var map = new FakeDriveMap().WithLetter("/dev/sda", "C:").WithLetter("/dev/sdb", "E:");
        var published = new List<IReadOnlyList<SmartWearObservation>>();
        var loop = NewLoop(reader, map, published, postEnableRefreshDelay: TimeSpan.FromMilliseconds(200));
        await loop.SampleAndPublishAsync(CancellationToken.None);

        Task<SmartPostEnableRefreshOutcome> first = loop.SchedulePostEnableRefresh("/dev/sda", null);
        await Task.Delay(20); // the first refresh is inside its delay when...
        Task<SmartPostEnableRefreshOutcome> second = loop.SchedulePostEnableRefresh("/dev/sdb", "sat");

        Assert.Equal(SmartPostEnableRefreshOutcome.Superseded, await first); // ...the newer click replaces it
        Assert.Equal(SmartPostEnableRefreshOutcome.Readable, await second);  // the fresher intent runs
        Assert.Single(reader.TargetedReads); // only the fresher intent ever read
    }

    [Fact]
    public async Task PostEnableRefreshAddsADeviceTheLastFleetDidNotHave()
    {
        // The device appeared since the last fleet read (a disk came online):
        // the merge keeps it - never silently dropped (the same honesty rule
        // as the in-cycle retry's merge).
        var reader = new FakeSmartReader();
        reader.Script([Snap("/dev/sda", "Drive A")]);
        reader.ScriptTargeted(Snap("/dev/sdb", "Drive B"));
        var map = new FakeDriveMap().WithLetter("/dev/sda", "C:").WithLetter("/dev/sdb", "E:");
        var published = new List<IReadOnlyList<SmartWearObservation>>();
        var loop = NewLoop(reader, map, published);

        await loop.SampleAndPublishAsync(CancellationToken.None);
        await loop.PostEnableRefreshAsync("/dev/sdb", null, CancellationToken.None);

        var observations = published[1];
        Assert.Equal(2, observations.Count);
        Assert.Contains(observations, o => o.Snapshot.DeviceName == "/dev/sdb");
        Assert.Contains(observations, o => o.Snapshot.DeviceName == "/dev/sda");
    }

    [Fact]
    public async Task ThePostEnableRefreshNeverBecomesAnHourlyRetry()
    {
        // Ticket #11 stays untouched: the hourly cycle's retry trigger is the
        // cycle's OWN snapshots (ticket #33 added the switched-off report to
        // that set as a confirming re-read - the cycle's business, not the
        // Enable flow's). The post-enable path is a separate, explicit
        // mechanism: one targeted DEVICE read per click, never a fleet
        // cadence, and nothing in it elevates (the launcher owns that).
        var reader = new FakeSmartReader();
        reader.Script(
            [Snap("/dev/sda", "Drive A"),
             Snap("/dev/sdb", "Drive B", readable: false, support: SmartSupportState.Disabled)]);
        reader.ScriptTargeted(Snap("/dev/sdb", "Drive B"));
        var map = new FakeDriveMap().WithLetter("/dev/sda", "C:").WithLetter("/dev/sdb", "E:");
        var published = new List<IReadOnlyList<SmartWearObservation>>();
        var loop = NewLoop(reader, map, published);

        await loop.SampleAndPublishAsync(CancellationToken.None);
        Assert.Equal(2, reader.ReadCount); // the cycle's own confirming re-read, nothing more

        await loop.PostEnableRefreshAsync("/dev/sdb", null, CancellationToken.None);

        Assert.Equal(2, reader.ReadCount); // the refresh reads the DEVICE, not the fleet
        Assert.Equal(1, reader.TargetedReadCount);
        Assert.Equal(2, published.Count);
    }
}