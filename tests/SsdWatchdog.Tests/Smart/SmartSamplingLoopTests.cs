using SsdWatchdog.Smart;

namespace SsdWatchdog.Tests.Smart;

/// <summary>
/// The SMART sampling cycle's robustness (ticket #11): one fleet read per
/// cycle, and when a device's snapshot comes back unreadable, ONE in-cycle
/// retry a few seconds later - still inside the same hourly cycle, never a
/// second cadence - then re-map and publish the better of the two attempts.
/// A failed cycle stays skipped-never-fatal, and a drive-level "SMART
/// switched off" (ticket #12) is never pointlessly retried. Tested at the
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

        public int ReadCount { get; private set; }

        /// <summary>When set, the Nth read (1-based) throws instead of reading
        /// (0 = never) - the retry-blew-up shape.</summary>
        public int ThrowOnReadNumber { get; set; }

        public Exception? ThrowOn { get; set; }

        public void Script(params IReadOnlyList<SmartDeviceSnapshot>[] fleets)
        {
            foreach (var fleet in fleets)
            {
                _fleets.Enqueue(fleet);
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
        var loop = new SmartSamplingLoop(
            reader, map, published.Add,
            interval: TimeSpan.FromHours(1),
            initialDelay: TimeSpan.Zero,
            retryDelay: retryDelay);
        await loop.SampleAndPublishAsync(CancellationToken.None);
    }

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
    public async Task SmartSwitchedOffDriveIsNotPointlesslyRetried()
    {
        // Ticket #12 meets ticket #11: a device whose report says SMART is
        // switched off at the drive level is unreadable BY DESIGN - the state
        // is stable, so the cycle must not burn a retry on it every hour.
        var reader = new FakeSmartReader();
        reader.Script(
            [Snap("/dev/sda", "Drive A"),
             Snap("/dev/sdb", "Drive B", readable: false, support: SmartSupportState.Disabled)]);
        var map = new FakeDriveMap().WithLetter("/dev/sda", "C:").WithLetter("/dev/sdb", "E:");
        var published = new List<IReadOnlyList<SmartWearObservation>>();

        await RunOneCycleAsync(reader, map, published, retryDelay: TimeSpan.Zero);

        Assert.Equal(1, reader.ReadCount); // no retry: the state will not heal
        var observations = Assert.Single(published);
        Assert.False(observations.Single(o => o.Snapshot.DeviceName == "/dev/sdb").Snapshot.IsReadable);
        Assert.Equal(SmartSupportState.Disabled,
            observations.Single(o => o.Snapshot.DeviceName == "/dev/sdb").Snapshot.SmartSupport);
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
}