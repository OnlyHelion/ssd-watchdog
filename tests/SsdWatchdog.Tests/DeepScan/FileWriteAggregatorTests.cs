using SsdWatchdog.DeepScan;
using SsdWatchdog.Detection;
using SsdWatchdog.Persistence;
using SsdWatchdog.Tests.Persistence;

namespace SsdWatchdog.Tests.DeepScan;

/// <summary>
/// Tests for the Deep-scan aggregation seam (ticket #23; spec #21's ONE new
/// seam): scripted semantic write events in, per-process-per-file rollup rows
/// reaching the fake store out. The aggregator owns the spec's aggregation
/// decisions - the per-file floor, the per-process top-N cap (smallest
/// evicted), the 24-hour window aging, degraded marking on the loss signal,
/// and allowlisted writers recorded like any other writer.
///
/// Convention (EngineHarness precedent): scripted input in, asserted output
/// out - never aggregator internals. The SQLite adapter behind IRollupStore
/// has no dedicated unit surface (spec: Testing Decisions) and is verified by
/// a documented manual run. Tests never start a real ETW trace.
///
/// Time literals (independent source, computed externally):
///   2026-12-09T12:00:00Z -> minute key 29946960
///   2026-12-10T12:00:00Z -> minute key 29948400 (= 29946960 + 1440)
/// </summary>
public class FileWriteAggregatorTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);

    private const long MinuteKey1200 = 29_946_960; // 2026-12-09T12:00:00Z
    private const long MinuteKey1201 = MinuteKey1200 + 1;

    private static SemanticWriteEvent Write(string process, string path, long bytes, DateTimeOffset at) =>
        new(process, path, bytes, at);

    private static DeepScanBatch Batch(DateTimeOffset observedAt, params SemanticWriteEvent[] events) =>
        new(observedAt, events, DroppedEvents: 0);

    private static DeepScanBatch BatchWithLoss(DateTimeOffset observedAt, long dropped, params SemanticWriteEvent[] events) =>
        new(observedAt, events, dropped);

    [Fact]
    public void WriterAboveTheFloorGetsAFileMinuteRow()
    {
        var store = new FakeRollupStore();
        var aggregator = new FileWriteAggregator(PersistenceConfig.Defaults, store);

        // 2 MB to one file at 12:00:05, observed seconds later (delivery lag).
        aggregator.Report(Batch(T0.AddSeconds(10),
            Write("chrome", @"C:\Users\tonyc\Downloads\setup.exe", 2_000_000, T0.AddSeconds(5))));

        // Minute 12:00 closes when input reaches 12:01; rows batch until the
        // flush (or FlushPending).
        aggregator.Report(Batch(T0.AddSeconds(70)));
        aggregator.FlushPending(T0.AddSeconds(70));

        var row = Assert.Single(store.FileMinuteRows);
        Assert.Equal(MinuteKey1200, row.MinuteUtc);
        Assert.Equal("chrome", row.ProcessName);
        Assert.Equal(@"C:\Users\tonyc\Downloads\setup.exe", row.FilePath);
        Assert.Equal(2_000_000, row.WriteBytes);
        Assert.Equal("C:", row.Drive); // drive attribution derives from the path root
    }

    [Fact]
    public void WriterBelowTheFloorGetsNoRow()
    {
        var store = new FakeRollupStore();
        var aggregator = new FileWriteAggregator(PersistenceConfig.Defaults, store);

        // 600 kB to one file - below the 1 MB floor: the file-tier analogue
        // of v1's process-minute floor ("the rollup exists for trends, not
        // detection"; sub-floor activity never reaches the database).
        aggregator.Report(Batch(T0.AddSeconds(10),
            Write("backup", @"C:\Users\tonyc\Documents\notes.txt", 600_000, T0.AddSeconds(5))));
        aggregator.Report(Batch(T0.AddSeconds(70)));
        aggregator.FlushPending(T0.AddSeconds(70));

        Assert.Empty(store.FileMinuteRows);
    }

    [Fact]
    public void CommittedRowsRideTheRowsCommittedEvent()
    {
        // Ticket #25's composition-root feed: the rows a commit persists are
        // ALSO handed to subscribers in one go - the App wires them into the
        // engine's attribution window (the engine stays Persistence-free),
        // and the window never disagrees with the persisted history because
        // both see the same rows. Nothing is raised when a commit has no
        // rows (the empty-commit path stays silent).
        var store = new FakeRollupStore();
        var aggregator = new FileWriteAggregator(PersistenceConfig.Defaults, store);
        var committed = new List<IReadOnlyList<FileMinuteRollup>>();
        aggregator.RowsCommitted += rows => committed.Add(rows);

        aggregator.Report(Batch(T0.AddSeconds(10),
            Write("chrome", @"C:\Users\tonyc\Downloads\setup.exe", 2_000_000, T0.AddSeconds(5))));

        // The open minute stays open until the frontier steps past it; no
        // rows, no commit, no event yet.
        Assert.Empty(committed);

        aggregator.Report(Batch(T0.AddSeconds(70)));
        aggregator.FlushPending(T0.AddSeconds(70));

        var rows = Assert.Single(committed);
        Assert.Equal(store.FileMinuteRows, rows); // the same rows the store holds
    }

    [Fact]
    public void FloorBoundaryIsInclusive()
    {
        var store = new FakeRollupStore();
        var aggregator = new FileWriteAggregator(PersistenceConfig.Defaults, store);

        // Exactly the floor (1 MB): recorded (v1's boundary semantics).
        aggregator.Report(Batch(T0.AddSeconds(10),
            Write("chrome", @"C:\Users\tonyc\cache\db.dat", 1_000_000, T0.AddSeconds(5))));
        aggregator.Report(Batch(T0.AddSeconds(70)));
        aggregator.FlushPending(T0.AddSeconds(70));

        var row = Assert.Single(store.FileMinuteRows);
        Assert.Equal(1_000_000, row.WriteBytes);
    }

    // ---------- per-process top-N file cap ----------

    [Fact]
    public void TopNCapEvictsSmallestFiles()
    {
        var store = new FakeRollupStore();
        var config = new PersistenceConfig { FileRollupTopFilesPerProcess = 3 };
        var aggregator = new FileWriteAggregator(config, store);

        // Five files for one process in one minute, all above the floor: the
        // cap keeps the three largest by bytes, evicts the smallest (spec:
        // "~200 by bytes, smallest evicted" - here a small cap for clarity).
        aggregator.Report(Batch(T0.AddSeconds(30),
            Write("chrome", @"C:\data\a.log", 5_000_000, T0.AddSeconds(5)),
            Write("chrome", @"C:\data\b.log", 4_000_000, T0.AddSeconds(10)),
            Write("chrome", @"C:\data\c.log", 3_000_000, T0.AddSeconds(15)),
            Write("chrome", @"C:\data\d.log", 2_500_000, T0.AddSeconds(20)),
            Write("chrome", @"C:\data\e.log", 2_000_000, T0.AddSeconds(25))));
        aggregator.Report(Batch(T0.AddSeconds(70)));
        aggregator.FlushPending(T0.AddSeconds(70));

        Assert.Equal(3, store.FileMinuteRows.Count);
        Assert.Contains(store.FileMinuteRows, r => r.FilePath == @"C:\data\a.log" && r.WriteBytes == 5_000_000);
        Assert.Contains(store.FileMinuteRows, r => r.FilePath == @"C:\data\b.log" && r.WriteBytes == 4_000_000);
        Assert.Contains(store.FileMinuteRows, r => r.FilePath == @"C:\data\c.log" && r.WriteBytes == 3_000_000);
        Assert.DoesNotContain(store.FileMinuteRows, r => r.FilePath == @"C:\data\d.log");
        Assert.DoesNotContain(store.FileMinuteRows, r => r.FilePath == @"C:\data\e.log");
    }

    [Fact]
    public void CapIsPerProcess()
    {
        var store = new FakeRollupStore();
        var config = new PersistenceConfig { FileRollupTopFilesPerProcess = 2 };
        var aggregator = new FileWriteAggregator(config, store);

        // Three files per process, cap 2: each process keeps its own two
        // largest - the cap never trades one process's files for another's.
        aggregator.Report(Batch(T0.AddSeconds(30),
            Write("chrome", @"C:\data\a.log", 5_000_000, T0.AddSeconds(5)),
            Write("chrome", @"C:\data\b.log", 4_000_000, T0.AddSeconds(10)),
            Write("chrome", @"C:\data\c.log", 3_000_000, T0.AddSeconds(15)),
            Write("firefox", @"D:\data\x.log", 9_000_000, T0.AddSeconds(5)),
            Write("firefox", @"D:\data\y.log", 8_000_000, T0.AddSeconds(10)),
            Write("firefox", @"D:\data\z.log", 7_000_000, T0.AddSeconds(15))));
        aggregator.Report(Batch(T0.AddSeconds(70)));
        aggregator.FlushPending(T0.AddSeconds(70));

        Assert.Equal(4, store.FileMinuteRows.Count); // two per process
        Assert.Contains(store.FileMinuteRows, r => r.ProcessName == "chrome" && r.FilePath == @"C:\data\a.log");
        Assert.Contains(store.FileMinuteRows, r => r.ProcessName == "chrome" && r.FilePath == @"C:\data\b.log");
        Assert.DoesNotContain(store.FileMinuteRows, r => r.FilePath == @"C:\data\c.log");
        Assert.Contains(store.FileMinuteRows, r => r.ProcessName == "firefox" && r.FilePath == @"D:\data\x.log");
        Assert.Contains(store.FileMinuteRows, r => r.ProcessName == "firefox" && r.FilePath == @"D:\data\y.log");
        Assert.DoesNotContain(store.FileMinuteRows, r => r.FilePath == @"D:\data\z.log");
    }

    [Fact]
    public void CapEvictionIsDeterministicOnTies()
    {
        var store = new FakeRollupStore();
        var config = new PersistenceConfig { FileRollupTopFilesPerProcess = 2 };
        var aggregator = new FileWriteAggregator(config, store);

        // Equal bytes: the cap still evicts a well-chosen pair (ties broken
        // by path ordinal) - never a coin flip, so the database shape is
        // reproducible.
        aggregator.Report(Batch(T0.AddSeconds(30),
            Write("chrome", @"C:\data\c.log", 3_000_000, T0.AddSeconds(5)),
            Write("chrome", @"C:\data\a.log", 3_000_000, T0.AddSeconds(10)),
            Write("chrome", @"C:\data\b.log", 3_000_000, T0.AddSeconds(15))));
        aggregator.Report(Batch(T0.AddSeconds(70)));
        aggregator.FlushPending(T0.AddSeconds(70));

        Assert.Equal(2, store.FileMinuteRows.Count);
        Assert.Contains(store.FileMinuteRows, r => r.FilePath == @"C:\data\a.log");
        Assert.Contains(store.FileMinuteRows, r => r.FilePath == @"C:\data\b.log");
        Assert.DoesNotContain(store.FileMinuteRows, r => r.FilePath == @"C:\data\c.log");
    }

    // ---------- rolling-window aging (the daily-budget rule's 24 h) ----------

    [Fact]
    public void EventsOlderThanTheWindowAreAgedOut()
    {
        var store = new FakeRollupStore();
        var aggregator = new FileWriteAggregator(PersistenceConfig.Defaults, store);

        // Observed 25 h after the write: the event is a day old - outside the
        // 24 h window the aggregation ages against (consistent with the
        // daily-budget rule). Aged out, never bucketed, never persisted.
        var observedAt = T0.AddHours(25); // 2026-12-10T13:00:00Z
        aggregator.Report(Batch(observedAt,
            Write("chrome", @"C:\Users\tonyc\old.log", 2_000_000, T0.AddSeconds(5))));
        aggregator.FlushPending(observedAt);

        Assert.Empty(store.FileMinuteRows);
    }

    [Fact]
    public void WindowEdgeMatchesTheBudgetRule()
    {
        var store = new FakeRollupStore();
        var aggregator = new FileWriteAggregator(PersistenceConfig.Defaults, store);

        // Observed 2026-12-10T13:00:00Z -> window edge 2026-12-09T13:00:00Z.
        // DetectionEngine's budget window deletes chunks with Time <= windowStart:
        // the same exclusive edge here. Exactly at the edge -> aged out; one
        // second inside -> kept.
        var observedAt = T0.AddHours(25);
        var edge = observedAt.AddHours(-24); // 2026-12-09T13:00:00Z
        aggregator.Report(Batch(observedAt,
            Write("chrome", @"C:\Users\tonyc\edge.log", 2_000_000, edge),
            Write("chrome", @"C:\Users\tonyc\inside.log", 3_000_000, edge.AddSeconds(1))));
        aggregator.FlushPending(observedAt);

        var row = Assert.Single(store.FileMinuteRows);
        Assert.Equal(@"C:\Users\tonyc\inside.log", row.FilePath);
        Assert.Equal(3_000_000, row.WriteBytes);
        Assert.Equal(29_947_020, row.MinuteUtc); // 2026-12-09T13:00Z minute (= 29946960 + 60)
    }

    [Fact]
    public void LateEventForAClosedMinuteIsDropped()
    {
        var store = new FakeRollupStore();
        var aggregator = new FileWriteAggregator(PersistenceConfig.Defaults, store);

        // Minute 12:00's bucket closes when input steps into 12:01.
        aggregator.Report(Batch(T0.AddSeconds(59),
            Write("chrome", @"C:\data\a.log", 2_000_000, T0.AddSeconds(58))));
        aggregator.Report(Batch(T0.AddSeconds(62),
            Write("chrome", @"C:\data\b.log", 2_000_000, T0.AddSeconds(61))));

        // A minute-12:00 event delivered after the frontier stepped past 12:00
        // (cross-buffer reorder): the closed minute is never re-opened - the
        // bounded sliver is dropped rather than colliding with the row the
        // closed minute already emitted.
        aggregator.Report(Batch(T0.AddSeconds(65),
            Write("chrome", @"C:\data\a.log", 1_000_000, T0.AddSeconds(59))));

        aggregator.FlushPending(T0.AddSeconds(65));

        // Minute 12:00 emitted a.log's 2 MB; the late 1 MB is dropped. (Minute
        // 12:01's bucket is still open - the open minute is not emitted, v1
        // precedent - so exactly one row reaches the store.)
        var row = Assert.Single(store.FileMinuteRows);
        Assert.Equal(MinuteKey1200, row.MinuteUtc);
        Assert.Equal(@"C:\data\a.log", row.FilePath);
        Assert.Equal(2_000_000, row.WriteBytes);
    }

    // ---------- degraded marking (the loss signal) ----------

    [Fact]
    public void LossSignalMarksDegradedAndCleanSignalClears()
    {
        var store = new FakeRollupStore();
        var aggregator = new FileWriteAggregator(PersistenceConfig.Defaults, store);

        Assert.False(aggregator.IsDegraded); // starts honest: no loss reported

        // The loss signal shows dropped events: attribution is degraded NOW.
        aggregator.Report(BatchWithLoss(T0.AddSeconds(10), dropped: 5));
        Assert.True(aggregator.IsDegraded);

        // The next clean poll clears the live mark (the signal is current
        // state, not history - the standing best-effort note covers the
        // approximation that remains).
        aggregator.Report(BatchWithLoss(T0.AddSeconds(20), dropped: 0));
        Assert.False(aggregator.IsDegraded);
    }

    [Fact]
    public void LossOnlyReportStillMarksDegraded()
    {
        var store = new FakeRollupStore();
        var aggregator = new FileWriteAggregator(PersistenceConfig.Defaults, store);

        // A loss-only report (no events - the EventsLost poll rides its own
        // cadence) still marks degraded; no rows are invented by the loss.
        aggregator.Report(BatchWithLoss(T0.AddSeconds(10), dropped: 1));
        Assert.True(aggregator.IsDegraded);
        Assert.Empty(store.FileMinuteRows);
    }

    // ---------- allowlisted writers: recorded like any other writer ----------

    [Fact]
    public void AllowlistedWritersAreRecordedLikeAnyOtherWriter()
    {
        var store = new FakeRollupStore();
        var aggregator = new FileWriteAggregator(PersistenceConfig.Defaults, store);

        // "System" is the seeded allowlist entry (DetectionConfig.Defaults).
        // Suppression is an alerting rule (incidents/toasts), never a data
        // rule: the aggregator knows nothing of the allowlist and records
        // System's files like any other writer ("suppressed, not hidden").
        Assert.Contains(DetectionConfig.Defaults.Allowlist, entry => entry.Name == "System");

        aggregator.Report(Batch(T0.AddSeconds(30),
            Write("System", @"C:\Windows\System32\LogFiles\HMCFG.log", 2_000_000, T0.AddSeconds(5))));
        aggregator.Report(Batch(T0.AddSeconds(70)));
        aggregator.FlushPending(T0.AddSeconds(70));

        var row = Assert.Single(store.FileMinuteRows);
        Assert.Equal("system", row.ProcessName); // lowercased, like every writer
        Assert.Equal(2_000_000, row.WriteBytes);
    }

    [Fact]
    public void ProcessNameIsLowercasedAndPathsBucketCaseInsensitively()
    {
        var store = new FakeRollupStore();
        var aggregator = new FileWriteAggregator(PersistenceConfig.Defaults, store);

        // "Chrome" and "CHROME" are the same writer (v1 convention:
        // lowercased). "C:\Data\a.log" and "c:\data\a.log" are the same file
        // (Windows paths are case-insensitive): one bucket, first-seen casing
        // kept - the database shape stays reproducible.
        aggregator.Report(Batch(T0.AddSeconds(30),
            Write("Chrome", @"C:\Data\a.log", 1_500_000, T0.AddSeconds(5)),
            Write("CHROME", @"c:\data\a.log", 1_500_000, T0.AddSeconds(10))));
        aggregator.Report(Batch(T0.AddSeconds(70)));
        aggregator.FlushPending(T0.AddSeconds(70));

        var row = Assert.Single(store.FileMinuteRows);
        Assert.Equal("chrome", row.ProcessName);
        Assert.Equal(@"C:\Data\a.log", row.FilePath);
        Assert.Equal(3_000_000, row.WriteBytes); // both writes landed in one bucket
    }

    // ---------- drive attribution derives from the path root ----------

    [Theory]
    [InlineData(@"C:\Users\tonyc\doc.log", "C:")]
    [InlineData(@"D:\games\save.dat", "D:")]
    [InlineData(@"c:\lower\drive.log", "C:")]        // canonical upper case
    [InlineData(@"E:", "E:")]                         // drive-relative shape
    [InlineData(@"\\server\share\file.txt", null)]    // UNC: no drive letter
    [InlineData(@"file.txt", null)]                   // rootless
    [InlineData(@"\Device\HarddiskVolume4\file", null)] // pre-normalisation shape: null, never wrong
    [InlineData("", null)]
    public void DriveDerivesFromPathRoot(string path, string? expectedDrive)
    {
        Assert.Equal(expectedDrive, FileMinuteRollup.DriveFromPathRoot(path));
    }

    [Fact]
    public void RowWithoutADriveLetterIsStillRecorded()
    {
        var store = new FakeRollupStore();
        var aggregator = new FileWriteAggregator(PersistenceConfig.Defaults, store);

        // A path with no drive-letter root (UNC) still yields a row - drive
        // attribution degrades to unknown, never to a wrong drive, and the
        // write data is never lost.
        aggregator.Report(Batch(T0.AddSeconds(30),
            Write("chrome", @"\\nas\share\backup.vhd", 2_000_000, T0.AddSeconds(5))));
        aggregator.Report(Batch(T0.AddSeconds(70)));
        aggregator.FlushPending(T0.AddSeconds(70));

        var row = Assert.Single(store.FileMinuteRows);
        Assert.Null(row.Drive);
        Assert.Equal(2_000_000, row.WriteBytes);
    }

    // ---------- minute bucketing + flush cadence (v1 precedents) ----------

    [Fact]
    public void WritesInAdjacentMinutesLandInTheirOwnBuckets()
    {
        var store = new FakeRollupStore();
        var aggregator = new FileWriteAggregator(PersistenceConfig.Defaults, store);

        // 12:00:50 and 12:01:10 - two minutes, two rows: the frontier steps
        // into 12:01 and closes 12:00; 12:01 closes on the next batch.
        aggregator.Report(Batch(T0.AddSeconds(55),
            Write("chrome", @"C:\data\a.log", 2_000_000, T0.AddSeconds(50))));
        aggregator.Report(Batch(T0.AddSeconds(75),
            Write("chrome", @"C:\data\b.log", 3_000_000, T0.AddSeconds(70))));
        aggregator.Report(Batch(T0.AddSeconds(130)));
        aggregator.FlushPending(T0.AddSeconds(130));

        Assert.Equal(2, store.FileMinuteRows.Count);
        Assert.Contains(store.FileMinuteRows, r => r.MinuteUtc == MinuteKey1200 && r.FilePath == @"C:\data\a.log" && r.WriteBytes == 2_000_000);
        Assert.Contains(store.FileMinuteRows, r => r.MinuteUtc == MinuteKey1201 && r.FilePath == @"C:\data\b.log" && r.WriteBytes == 3_000_000);
    }

    [Fact]
    public void OpenMinuteIsNotEmittedAtShutdownButClosedMinutesAre()
    {
        var store = new FakeRollupStore();
        var aggregator = new FileWriteAggregator(PersistenceConfig.Defaults, store);

        // A write at 12:00:05; shutdown at 12:00:30 - minute 12:00 is still
        // open (no input stepped into 12:01). The open minute is NOT emitted:
        // v1's accepted loss (at most one minute of rows per run).
        aggregator.Report(Batch(T0.AddSeconds(10),
            Write("chrome", @"C:\data\a.log", 2_000_000, T0.AddSeconds(5))));
        aggregator.FlushPending(T0.AddSeconds(30));
        Assert.Empty(store.FileMinuteRows);

        // A closed minute's rows DO reach the store at shutdown: input at
        // 12:01 closes minute 12:00, and FlushPending commits the queued row.
        aggregator.Report(Batch(T0.AddSeconds(65),
            Write("chrome", @"C:\data\b.log", 2_000_000, T0.AddSeconds(62))));
        aggregator.FlushPending(T0.AddSeconds(65));

        var row = Assert.Single(store.FileMinuteRows);
        Assert.Equal(MinuteKey1200, row.MinuteUtc);
        Assert.Equal(@"C:\data\a.log", row.FilePath);
        Assert.Equal(2_000_000, row.WriteBytes);
    }

    [Fact]
    public void FlushFiresOnItsOwnWhenTheIntervalElapses()
    {
        var store = new FakeRollupStore();
        var aggregator = new FileWriteAggregator(PersistenceConfig.Defaults, store);

        aggregator.Report(Batch(T0.AddSeconds(10),
            Write("chrome", @"C:\data\a.log", 2_000_000, T0.AddSeconds(5))));
        aggregator.Report(Batch(T0.AddSeconds(70))); // closes minute 12:00; row queued, flush not due

        Assert.Empty(store.FileMinuteRows);

        // A batch 10 minutes after the first crosses the flush interval: the
        // queued row reaches the store without an explicit FlushPending (v1's
        // cadence: per-transaction overhead dominates SQLite insert cost).
        aggregator.Report(Batch(T0.AddMinutes(10).AddSeconds(20)));

        var row = Assert.Single(store.FileMinuteRows);
        Assert.Equal(MinuteKey1200, row.MinuteUtc);
        Assert.Equal(2_000_000, row.WriteBytes);
    }

    // ---------- defensive skips ----------

    [Fact]
    public void UnattributableEventsAreSkipped()
    {
        var store = new FakeRollupStore();
        var aggregator = new FileWriteAggregator(PersistenceConfig.Defaults, store);

        // Events without a process name, a path, or a positive byte count
        // cannot be attributed: skipped, never crash, never bucketed.
        aggregator.Report(Batch(T0.AddSeconds(30),
            Write("", @"C:\data\a.log", 2_000_000, T0.AddSeconds(5)),
            Write("   ", @"C:\data\b.log", 2_000_000, T0.AddSeconds(6)),
            Write("chrome", "", 2_000_000, T0.AddSeconds(7)),
            Write("chrome", @"C:\data\c.log", 0, T0.AddSeconds(8)),
            Write("chrome", @"C:\data\d.log", -1, T0.AddSeconds(9)),
            Write("chrome", @"C:\data\e.log", 2_000_000, T0.AddSeconds(10))));
        aggregator.Report(Batch(T0.AddSeconds(70)));
        aggregator.FlushPending(T0.AddSeconds(70));

        var row = Assert.Single(store.FileMinuteRows);
        Assert.Equal(@"C:\data\e.log", row.FilePath);
        Assert.Equal(2_000_000, row.WriteBytes);
    }
}