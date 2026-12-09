using SsdWatchdog.Detection;
using SsdWatchdog.Monitoring;
using SsdWatchdog.Persistence;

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

    // ---------- incident history ----------

    [Fact]
    public void NewIncidentsReachTheStoreWithSignatureAndPayload()
    {
        var store = new FakeRollupStore();
        var recorder = new RollupRecorder(PersistenceConfig.Defaults, store);

        var incident = new Incident(
            Id: "signature-match:atieclxx",
            Rule: IncidentRule.SignatureMatch,
            Subject: "atieclxx",
            Drive: "C:",
            TopWriterProcess: "atieclxx",
            StartedAt: T0);
        var alert = new AnomalyAlert(incident, new SignatureMatch(
            SignatureId: "amd-atieclxx",
            IncidentId: incident.Id,
            Software: "AMD graphics driver",
            VendorConfirmed: true,
            FixAction: "Update the AMD driver.",
            Process: "atieclxx",
            Drive: "C:"));

        recorder.RecordIncidents([incident], [alert]);

        var row = Assert.Single(store.Incidents);
        Assert.Equal("signature-match:atieclxx", row.Id);
        Assert.Equal("amd-atieclxx", row.SignatureId);
        Assert.Equal(T0, row.OpenedUtc);
        Assert.Contains("atieclxx", row.PayloadJson); // snapshot for the timeline (ticket #8)
    }

    [Fact]
    public void IncidentWithoutASignatureMatchRecordsNoSignatureId()
    {
        var store = new FakeRollupStore();
        var recorder = new RollupRecorder(PersistenceConfig.Defaults, store);

        var incident = new Incident(
            Id: "sustained-idle-write:C:",
            Rule: IncidentRule.SustainedIdleWrite,
            Subject: "C:",
            Drive: "C:",
            TopWriterProcess: DetectionEngine.UnknownWriter,
            StartedAt: T0);

        recorder.RecordIncidents([incident], []);

        var row = Assert.Single(store.Incidents);
        Assert.Null(row.SignatureId);
        Assert.Contains("C:", row.PayloadJson);
    }

    // ---------- SMART ingestion seam (ticket #5) ----------

    [Fact]
    public void SmartSamplesPassStraightThroughToTheStore()
    {
        var store = new FakeRollupStore();
        var recorder = new RollupRecorder(PersistenceConfig.Defaults, store);

        var sample = new SmartHourlySample(499_116, "C:", 2, 12_345, true, 35, 8_760);
        recorder.RecordSmartHourly(sample);

        // Ticket #5's SMART sampler feeds this seam (its wiring to the store
        // is the documented follow-up); the recorder adds nothing between
        // it and the store.
        Assert.Same(sample, Assert.Single(store.SmartSamples));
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