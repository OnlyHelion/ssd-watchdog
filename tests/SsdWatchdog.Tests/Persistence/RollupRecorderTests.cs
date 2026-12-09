using SsdWatchdog.Detection;
using SsdWatchdog.Monitoring;
using SsdWatchdog.Persistence;
using SsdWatchdog.Smart;

namespace SsdWatchdog.Tests.Persistence;

/// <summary>
/// Tests for the rollup recorder (ticket #6): scripted write-rate ticks and
/// timestamps in, rollup rows reaching the fake store out. The recorder owns
/// the spec's recording decisions - the ~1 MB/min floor per process row,
/// minute/day bucketing (including ticks that straddle a boundary), the
/// batched flush cadence, and seeding running day totals from the store so
/// history survives a restart.
///
/// The SQLite adapter behind IRollupStore has no dedicated unit surface in v1
/// (spec: Testing Decisions); it is verified by a documented manual run.
///
/// Time literals (independent source, computed externally):
///   2026-12-09T12:00:00Z -> minute key 29946960, day key 20796, hour key 499116
///   2026-12-10T00:00:00Z -> day key 20797
/// </summary>
public class RollupRecorderTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);

    private const long MinuteKey1200 = 29_946_960; // 2026-12-09T12:00:00Z
    private const long DayKeyDec9 = 20_796;
    private const long DayKeyDec10 = 20_797;

    private static WriteRateSample Writing(params (string Process, double Bps)[] processes) =>
        new(processes.Select(p => new ProcessWriteRate(p.Process, p.Bps)).ToList(), []);

    private static WriteRateSample Drives(params (string Drive, double Bps)[] drives) =>
        new([], drives.Select(d => new DriveWriteRate(d.Drive, d.Bps)).ToList());

    [Fact]
    public void ProcessWritingAboveTheFloorGetsAMinuteRow()
    {
        var store = new FakeRollupStore();
        var recorder = new RollupRecorder(PersistenceConfig.Defaults, store);

        // The sampler's first tick primes (reports no data).
        recorder.RecordRates(new WriteRateSample([], []), T0);

        // 100 kB/s for six 10-second ticks = 6 MB in the 12:00 minute; the
        // minute closes when a tick starts inside 12:01.
        var writing = Writing(("chrome", 100_000));
        for (var i = 1; i <= 6; i++)
        {
            recorder.RecordRates(writing, T0.AddSeconds(10 * i));
        }

        recorder.RecordRates(new WriteRateSample([], []), T0.AddSeconds(70)); // closes minute 12:00
        recorder.FlushPending(T0.AddMinutes(10));

        var row = Assert.Single(store.ProcessMinuteRows);
        Assert.Equal(MinuteKey1200, row.MinuteUtc);
        Assert.Equal("chrome", row.ProcessName);
        Assert.Equal(6_000_000, row.WriteBytes);
    }

    [Fact]
    public void ProcessBelowTheFloorGetsNoRow()
    {
        var store = new FakeRollupStore();
        var recorder = new RollupRecorder(PersistenceConfig.Defaults, store);

        recorder.RecordRates(new WriteRateSample([], []), T0);

        // 10 kB/s for 60 s = 600 kB - below the 1 MB floor.
        var light = Writing(("backup", 10_000));
        for (var i = 1; i <= 6; i++)
        {
            recorder.RecordRates(light, T0.AddSeconds(10 * i));
        }

        recorder.RecordRates(new WriteRateSample([], []), T0.AddSeconds(70)); // closes minute 12:00
        recorder.FlushPending(T0.AddMinutes(10));

        Assert.Empty(store.ProcessMinuteRows);
    }

    [Fact]
    public void FloorBoundaryIsInclusive()
    {
        var store = new FakeRollupStore();
        var recorder = new RollupRecorder(PersistenceConfig.Defaults, store);

        // Exactly 1 MB in the minute: 100 kB/s over a 10-second window.
        recorder.RecordRates(new WriteRateSample([], []), T0.AddSeconds(50));
        recorder.RecordRates(Writing(("chrome", 100_000)), T0.AddSeconds(60));
        recorder.RecordRates(new WriteRateSample([], []), T0.AddSeconds(70)); // closes minute 12:00
        recorder.FlushPending(T0.AddMinutes(10));

        var row = Assert.Single(store.ProcessMinuteRows);
        Assert.Equal(MinuteKey1200, row.MinuteUtc);
        Assert.Equal(1_000_000, row.WriteBytes);
    }

    [Fact]
    public void TickStraddlingTheMinuteBoundarySplitsItsBytes()
    {
        var store = new FakeRollupStore();
        var recorder = new RollupRecorder(PersistenceConfig.Defaults, store);

        // One 20-second tick from 12:00:50 to 12:01:10 at 100 kB/s: 10 s
        // (1 MB) belong to minute 12:00, 10 s (1 MB) to minute 12:01.
        recorder.RecordRates(new WriteRateSample([], []), T0.AddSeconds(50));
        recorder.RecordRates(Writing(("chrome", 100_000)), T0.AddSeconds(70));
        recorder.RecordRates(new WriteRateSample([], []), T0.AddSeconds(130)); // closes minute 12:01
        recorder.FlushPending(T0.AddMinutes(10));

        Assert.Equal(2, store.ProcessMinuteRows.Count);
        Assert.Contains(store.ProcessMinuteRows, r => r.MinuteUtc == MinuteKey1200 && r.WriteBytes == 1_000_000);
        Assert.Contains(store.ProcessMinuteRows, r => r.MinuteUtc == MinuteKey1200 + 1 && r.WriteBytes == 1_000_000);
    }

    [Fact]
    public void ClosedMinuteRowsWaitForTheFlushBeforeReachingTheStore()
    {
        var store = new FakeRollupStore();
        var recorder = new RollupRecorder(PersistenceConfig.Defaults, store);

        recorder.RecordRates(new WriteRateSample([], []), T0);
        recorder.RecordRates(Writing(("chrome", 100_000)), T0.AddSeconds(70)); // closes minute 12:00
        recorder.RecordRates(new WriteRateSample([], []), T0.AddSeconds(300)); // 5 min in: flush not due

        // Minute 12:00 closed, but rows batch until the flush interval (or FlushPending).
        Assert.Empty(store.ProcessMinuteRows);

        recorder.FlushPending(T0.AddSeconds(300));
        Assert.Equal(2, store.ProcessMinuteRows.Count); // minute 12:00 (6 MB) + minute 12:01 (1 MB)
        Assert.Contains(store.ProcessMinuteRows, r => r.MinuteUtc == MinuteKey1200 && r.WriteBytes == 6_000_000);
        Assert.Contains(store.ProcessMinuteRows, r => r.MinuteUtc == MinuteKey1200 + 1 && r.WriteBytes == 1_000_000);
    }

    [Fact]
    public void FlushFiresOnItsOwnWhenTheIntervalElapses()
    {
        var store = new FakeRollupStore();
        var recorder = new RollupRecorder(PersistenceConfig.Defaults, store);

        recorder.RecordRates(new WriteRateSample([], []), T0);
        recorder.RecordRates(Writing(("chrome", 50_000)), T0.AddSeconds(70)); // minute 12:00 = 3 MB, closes

        // A tick 10 minutes later crosses the flush interval: the pending
        // row reaches the store without an explicit FlushPending.
        recorder.RecordRates(new WriteRateSample([], []), T0.AddMinutes(10));

        var row = Assert.Single(store.ProcessMinuteRows);
        Assert.Equal(MinuteKey1200, row.MinuteUtc);
        Assert.Equal(3_000_000, row.WriteBytes);
    }

    // ---------- drive-day totals ----------

    [Fact]
    public void DriveDayTotalsAccumulateAcrossTheDayAndReachTheStore()
    {
        var store = new FakeRollupStore();
        var recorder = new RollupRecorder(PersistenceConfig.Defaults, store);

        recorder.RecordRates(new WriteRateSample([], []), T0);

        // 100 kB/s on C: over two 5-minute windows = 600 s = 60 MB.
        recorder.RecordRates(Drives(("C:", 100_000)), T0.AddMinutes(5));
        recorder.RecordRates(Drives(("C:", 100_000)), T0.AddMinutes(10));
        recorder.FlushPending(T0.AddMinutes(10));

        var row = Assert.Single(store.DriveDayRows);
        Assert.Equal(DayKeyDec9, row.DayUtc);
        Assert.Equal("C:", row.Drive);
        Assert.Equal(60_000_000, row.WriteBytes);
    }

    [Fact]
    public void DayCloseEmitsTheCompletedDayAndStartsTheNextDay()
    {
        var store = new FakeRollupStore();
        var recorder = new RollupRecorder(PersistenceConfig.Defaults, store);

        var lateNight = new DateTimeOffset(2026, 12, 9, 23, 59, 0, TimeSpan.Zero);
        recorder.RecordRates(new WriteRateSample([], []), lateNight);

        // A tick 30 s past local-UTC midnight: 60 s belong to Dec 9, 30 s to Dec 10.
        recorder.RecordRates(Drives(("C:", 100_000)), lateNight.AddSeconds(90));
        recorder.FlushPending(lateNight.AddSeconds(90));

        Assert.Equal(2, store.DriveDayRows.Count);
        Assert.Contains(store.DriveDayRows, r => r.DayUtc == DayKeyDec9 && r.WriteBytes == 6_000_000);
        Assert.Contains(store.DriveDayRows, r => r.DayUtc == DayKeyDec10 && r.WriteBytes == 3_000_000);
    }

    [Fact]
    public void DriveDayTotalsResumeFromTheStoreAfterRestart()
    {
        var store = new FakeRollupStore();
        // A previous run flushed 50 MB for C: on Dec 9 before shutting down.
        store.DriveDaySeed[DayKeyDec9] = new Dictionary<string, long> { ["C:"] = 50_000_000 };

        var recorder = new RollupRecorder(PersistenceConfig.Defaults, store);
        recorder.RecordRates(new WriteRateSample([], []), T0);
        recorder.RecordRates(Drives(("C:", 100_000)), T0.AddSeconds(10)); // +1 MB
        recorder.FlushPending(T0.AddSeconds(10));

        // The day's figure continues from the stored total - a mid-day
        // restart does not lose the day (history/trends survive restart).
        var row = Assert.Single(store.DriveDayRows);
        Assert.Equal(DayKeyDec9, row.DayUtc);
        Assert.Equal(51_000_000, row.WriteBytes);
    }

    [Fact]
    public void SecondFlushWithNoNewDataCommitsNothing()
    {
        var store = new FakeRollupStore();
        var recorder = new RollupRecorder(PersistenceConfig.Defaults, store);

        recorder.RecordRates(new WriteRateSample([], []), T0);
        recorder.RecordRates(Writing(("chrome", 100_000)), T0.AddSeconds(70)); // closes minute 12:00
        recorder.FlushPending(T0.AddSeconds(70));

        int minuteRows = store.ProcessMinuteRows.Count;
        int driveRows = store.DriveDayRows.Count;
        Assert.Equal(1, minuteRows);

        recorder.FlushPending(T0.AddSeconds(70)); // shutdown path calls this; must be a no-op now

        Assert.Equal(minuteRows, store.ProcessMinuteRows.Count);
        Assert.Equal(driveRows, store.DriveDayRows.Count);
    }

    // ---------- SMART ingestion seam (ticket #5) ----------

    [Fact]
    public void SmartSamplesPassStraightThroughToTheStore()
    {
        var store = new FakeRollupStore();
        var recorder = new RollupRecorder(PersistenceConfig.Defaults, store);

        var sample = new SmartHourlySample(499_116, "C:", 2, 12_345, true, 35, 8_760);
        recorder.RecordSmartHourly(sample);

        // Ticket #5's SMART sampler feeds this seam through the observation
        // mapping (ticket #10); the recorder adds nothing between it and
        // the store.
        Assert.Same(sample, Assert.Single(store.SmartSamples));
    }

    [Fact]
    public void MappedObservationBecomesTheHourlySampleAndPassesThroughToTheStore()
    {
        // Ticket #10's glue, covered at the existing recorder seam (no new
        // test surface): the sampler's per-device observation maps onto the
        // sample row and rides the recorder's passthrough to the store.
        var store = new FakeRollupStore();
        var recorder = new RollupRecorder(PersistenceConfig.Defaults, store);

        // Mirrors the real 980 PRO reading in WearSeamTests: endurance_used
        // present, so it wins over the NVMe log field.
        var snapshot = new SmartDeviceSnapshot(
            DeviceName: "/dev/sdf",
            ModelName: "Samsung SSD 980 PRO 1TB",
            Protocol: SmartDeviceProtocol.Nvme,
            SmartStatusPassed: true,
            EnduranceUsedPercent: 6,
            PercentageUsed: 6,
            DataUnitsWritten: 81_305_114,
            PowerOnHours: 12_080,
            TemperatureC: 57.4);

        // 2026-12-09T13:45Z floors into the 13:00 hour bucket (hour key
        // 499117 = 499116 + 1, same independent computation as the file header).
        var sample = SmartHourlySample.FromObservation(
            new SmartWearObservation("C:", snapshot),
            new DateTimeOffset(2026, 12, 9, 13, 45, 0, TimeSpan.Zero));

        Assert.NotNull(sample);
        Assert.Equal(499_117, sample.HourUtc);
        Assert.Equal("C:", sample.DriveKey);
        Assert.Equal(6, sample.PercentageUsed);
        Assert.Equal(81_305_114, sample.DataUnitsWritten);
        Assert.True(sample.SmartPassed);
        Assert.Equal(57, sample.TemperatureC); // rounded from 57.4
        Assert.Equal(12_080, sample.PowerOnHours);

        recorder.RecordSmartHourly(sample);
        Assert.Same(sample, Assert.Single(store.SmartSamples));
    }

    [Fact]
    public void UnknownReaderValuesStayNullAndUnmappedDevicesGetNoSample()
    {
        // "SMART degrades gracefully": a field the reader could not obtain
        // stays null, never zero - including DataUnitsWritten, where 0 means
        // "not reported" per the snapshot's own contract.
        var snapshot = new SmartDeviceSnapshot(
            DeviceName: "/dev/sda",
            ModelName: "Some HDD",
            Protocol: SmartDeviceProtocol.Ata,
            DataUnitsWritten: 0);

        var sample = SmartHourlySample.FromObservation(new SmartWearObservation("D:", snapshot), T0);

        Assert.NotNull(sample);
        Assert.Equal(499_116, sample.HourUtc); // T0 = 2026-12-09T12:00:00Z
        Assert.Equal("D:", sample.DriveKey);
        Assert.Null(sample.PercentageUsed);
        Assert.Null(sample.DataUnitsWritten); // 0 = "not reported", never a baseline
        Assert.Null(sample.SmartPassed);
        Assert.Null(sample.TemperatureC);
        Assert.Null(sample.PowerOnHours);

        // Unmapped device: no drive letter -> no row (its wear still reaches
        // the engine's per-device reports).
        Assert.Null(SmartHourlySample.FromObservation(new SmartWearObservation(null, snapshot), T0));
    }

    // ---------- retention ----------

    [Fact]
    public void RetentionRunsAtStartupAndThenOnItsCadence()
    {
        var store = new FakeRollupStore();
        var recorder = new RollupRecorder(PersistenceConfig.Defaults, store);

        recorder.RecordRates(new WriteRateSample([], []), T0);
        Assert.Equal(1, store.RetentionRuns); // first record: cleanup at startup

        recorder.RecordRates(new WriteRateSample([], []), T0.AddMinutes(10));
        Assert.Equal(1, store.RetentionRuns); // 10 min < the hourly check interval

        recorder.RecordRates(new WriteRateSample([], []), T0.AddMinutes(61));
        Assert.Equal(2, store.RetentionRuns); // interval elapsed: cleanup runs again
    }
}