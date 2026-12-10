using SsdWatchdog;
using SsdWatchdog.Detection;
using SsdWatchdog.Monitoring;
using SsdWatchdog.Persistence;
using SsdWatchdog.Smart;
using Xunit;

namespace SsdWatchdog.Tests;

/// <summary>
/// Tests for the Advanced view's projection seam (ticket #8): the pure
/// shaping of one <see cref="UiSnapshot"/> into the dashboard's view-models.
/// The XAML is verified by hand/UI automation (the engine-seam-only testing
/// decision); everything here is plain logic over the same immutable payload
/// the monitor thread publishes.
/// </summary>
public class AdvancedViewDataTests
{
    private static UiSnapshot Snapshot(
        LiveWritesSnapshot live,
        IReadOnlyList<ProcessWriteTotal> totals,
        IReadOnlyList<DeviceWearReport>? deviceWearReports = null,
        IReadOnlyList<string>? idleWritersNow = null,
        IReadOnlyList<DriveDayRollup>? driveDays = null,
        IReadOnlyList<DriveStatus>? driveStatuses = null) =>
        new(
            new DetectionResult(DateTimeOffset.UtcNow, [], [], driveStatuses ?? [])
            {
                // The engine's idle-writer truth (ticket #3 hand-check fix):
                // the amber presentation rides on this set, never on "any
                // write during idle".
                IdleWritersNow = idleWritersNow ?? [],
            },
            true,
            null,
            live,
            totals,
            [],
            driveDays ?? [],
            [],
            deviceWearReports ?? []);

    [Fact]
    public void WriterRowPairsWithItsOwnInstanceLiveRate()
    {
        // The sampler reports one entry per PDH instance: "msedge#23" writes
        // while a sibling instance "msedge" is idle. The row for #23 must show
        // #23's rate - a normalised (family) key would let the idle sibling
        // win the lookup and render a false 0.0 against a writing row.
        var live = new LiveWritesSnapshot(
            [
                new ProcessWriteRate("msedge#23", 300_000),
                new ProcessWriteRate("msedge", 0),
            ],
            false,
            DateTimeOffset.UtcNow);

        var data = AdvancedViewData.Build(
            Snapshot(live, [new ProcessWriteTotal("msedge#23", 2_500_000)]),
            _ => null);

        var row = Assert.Single(data.Writers);
        Assert.Equal("msedge#23", row.Name);
        Assert.Equal("0.3", row.MbPerSecText);
    }

    [Fact]
    public void WriterRowShowsZeroWhenItsOwnInstanceIsNotWritingNow()
    {
        // The row exists (rolling-window total) but this tick's live list has
        // no entry for that exact instance: the honest figure is 0.0, never
        // a sibling's rate.
        var live = new LiveWritesSnapshot(
            [new ProcessWriteRate("chrome", 9_000_000)],
            false,
            DateTimeOffset.UtcNow);

        var data = AdvancedViewData.Build(
            Snapshot(live, [new ProcessWriteTotal("msedge#23", 2_500_000)]),
            _ => null);

        var row = Assert.Single(data.Writers);
        Assert.Equal("0.0", row.MbPerSecText);
    }

    [Fact]
    public void SubThresholdIdleWriterRowIsNotPaintedAsIdleWriter()
    {
        // Hand-check round 1: the amber chip rode on "any write while the PC
        // is idle", so every background writer - 0.1-0.3 MB/s rows and rows
        // whose rate rounds to 0.0 included - went amber. The presentation
        // now follows the engine's IdleWritersNow set: a writer below the
        // configured idle-rate threshold is NOT an idle writer, idle or no.
        var live = new LiveWritesSnapshot(
            [new ProcessWriteRate("msedge#3", 300_000)],
            true,
            DateTimeOffset.UtcNow);

        var data = AdvancedViewData.Build(
            Snapshot(live, [new ProcessWriteTotal("msedge#3", 2_500_000)], idleWritersNow: []),
            _ => null);

        var row = Assert.Single(data.Writers);
        Assert.False(row.IsWritingWhileIdle);
        Assert.False(row.BarIsIdle);
    }

    [Fact]
    public void RowInTheEngineIdleWriterSetIsPaintedEvenWhenItsLiveRateIsZero()
    {
        // Engine truth outlives the writing: an open idle-write episode names
        // this writer (the engine puts it in the set), so the amber rides on
        // the set even when this tick's rate is 0.
        var live = new LiveWritesSnapshot(
            [new ProcessWriteRate("chrome", 0)],
            true,
            DateTimeOffset.UtcNow);

        var data = AdvancedViewData.Build(
            Snapshot(live, [new ProcessWriteTotal("chrome", 2_500_000)], idleWritersNow: ["chrome"]),
            _ => null);

        var row = Assert.Single(data.Writers);
        Assert.True(row.IsWritingWhileIdle);
        Assert.True(row.BarIsIdle);
    }

    [Fact]
    public void LiveStripIdleFlagFollowsTheEngineIdleWriterSet()
    {
        // The "Writing now" strip paints with the same contract as the
        // leaderboard: the engine's set, never the bare composite signal.
        var live = new LiveWritesSnapshot(
            [new ProcessWriteRate("chrome", 9_000_000)],
            true,
            DateTimeOffset.UtcNow);

        var unpainted = AdvancedViewData.Build(
            Snapshot(live, [new ProcessWriteTotal("chrome", 2_500_000)], idleWritersNow: []),
            _ => null);
        Assert.False(Assert.Single(unpainted.LiveWriters).IsWritingWhileIdle);

        var painted = AdvancedViewData.Build(
            Snapshot(live, [new ProcessWriteTotal("chrome", 2_500_000)], idleWritersNow: ["chrome"]),
            _ => null);
        Assert.True(Assert.Single(painted.LiveWriters).IsWritingWhileIdle);
    }

    // ---------- named devices (code-review finding 7) ----------

    private static DeviceWearReport Report(
        string? drive,
        string deviceName,
        double? percent,
        double? writtenTb = null,
        double? ratedTbwTb = null,
        long? powerOnHours = null,
        bool smartAvailable = true) => new(
        deviceName,
        "Samsung SSD 990 EVO Plus 2TB",
        SmartDeviceProtocol.Nvme,
        drive,
        new WearInfo(
            SmartAvailable: smartAvailable,
            Source: percent is null ? WearSource.None : WearSource.NvmePercentageUsed,
            PercentOfRatedEndurance: percent,
            WrittenTb: writtenTb,
            RatedTbwTb: ratedTbwTb,
            HealthPassed: true,
            PowerOnHours: powerOnHours,
            TemperatureC: null,
            ReallocatedSectors: 0,
            PendingSectors: 0,
            UncorrectableSectors: 0,
            SpareAvailablePercent: null,
            ModelName: "Samsung SSD 990 EVO Plus 2TB",
            Protocol: SmartDeviceProtocol.Nvme),
        DateTimeOffset.UtcNow);

    private static LiveWritesSnapshot NoLive => new([], false, DateTimeOffset.UtcNow);

    [Fact]
    public void NamedDevicesCoverOnlyDevicesWithoutADriveLetter()
    {
        // Mapped devices already have drive cards; the section exists for the
        // devices no drive-letter card covers (recovery-only disks, letters
        // the mapping could not resolve).
        var data = AdvancedViewData.Build(Snapshot(
            NoLive,
            [],
            [
                Report("C:", "/dev/sda", 12),
                Report(null, "/dev/sde", 3),
                Report(null, @"\\.\PHYSICALDRIVE4", null),
            ]),
            _ => null);

        Assert.Equal(["/dev/sde", @"\\.\PHYSICALDRIVE4"], data.NamedDevices.Select(d => d.DeviceName));
    }

    [Fact]
    public void ANamedDeviceWithAnEndurancePercentageGetsTheRingPath()
    {
        var data = AdvancedViewData.Build(Snapshot(
            NoLive,
            [],
            [Report(null, "/dev/sde", 12, writtenTb: 450, ratedTbwTb: 1200, powerOnHours: 8000)]),
            _ => null);

        var card = Assert.Single(data.NamedDevices);
        Assert.Equal("/dev/sde", card.DeviceName);
        Assert.Equal("Samsung SSD 990 EVO Plus 2TB", card.ModelName);
        Assert.Equal("NVMe", card.InterfaceTag);
        Assert.True(card.HasRing);
        Assert.Equal("12.0", card.WearPercentText);
        Assert.Equal(WearRingClass.Low, card.RingClass);
        Assert.Equal("of 1200 TB TBW", card.TbwSubLabel);
        Assert.Contains("450 / 1200 TB written", card.FactsLine);
        Assert.Contains("health Passed", card.FactsLine);
        Assert.Equal("/dev/sde - 12.0% of TBW rating used", card.AutomationName);

        // No trend/sparkline/today-rate on NamedDeviceCardViewModel AT ALL:
        // unmapped devices have no drive-day rows - the honest omission is the
        // type's shape, never a fabricated series.
    }

    [Fact]
    public void ANamedDeviceWithoutARatingShowsTheWrittenTotal()
    {
        var data = AdvancedViewData.Build(Snapshot(
            NoLive,
            [],
            [Report(null, "/dev/sdd", null, writtenTb: 0.5)]),
            _ => null);

        var card = Assert.Single(data.NamedDevices);
        Assert.False(card.HasRing);
        Assert.True(card.HasWrittenTotal);
        Assert.Equal("500 GB", card.WrittenTotalText);
    }

    [Fact]
    public void AnUnreadableNamedDeviceSaysSo()
    {
        var data = AdvancedViewData.Build(Snapshot(
            NoLive,
            [],
            [Report(null, "/dev/sde", null, smartAvailable: false)]),
            _ => null);

        var card = Assert.Single(data.NamedDevices);
        Assert.Equal("SMART could not be read for this drive.", card.NoteText);
        Assert.False(card.HasRing);
        Assert.False(card.HasWrittenTotal);
    }

    [Fact]
    public void ANamedDeviceWithNoFiguresShowsTheHealthLine()
    {
        var data = AdvancedViewData.Build(Snapshot(
            NoLive,
            [],
            [Report(null, "/dev/sde", null)]),
            _ => null);

        var card = Assert.Single(data.NamedDevices);
        Assert.Equal("No wear figures reported for this drive.", card.NoteText);
        Assert.Equal("Health: Passed", card.FactsLine);
    }

    // ---------- leaderboard bar scale (hand-check round 1) ----------

    [Fact]
    public void ATinyTopWriterDoesNotPaintAFullBar()
    {
        // Hand-check round 1: when every writer is under 0.05 GB/day the top
        // writer's figure rounds to 0.0 while its bar still filled the whole
        // track. The scale now floors at 1 GB/day (the card's scale note
        // documents it), so a 0.0 GB/day row can never show a full-width bar.
        var data = AdvancedViewData.Build(
            Snapshot(NoLive, [new ProcessWriteTotal("chrome", 40_000_000)]),
            _ => null);

        var row = Assert.Single(data.Writers);
        Assert.Equal("0.0", row.GbPerDayText);
        Assert.Equal(1.0, data.LeaderboardScaleGbPerDay, precision: 10);
        Assert.InRange(row.BarFraction, 0.0, 0.05); // 40 MB on a 1 GB scale
    }

    [Fact]
    public void TheBarScaleIsTheTopWriterOnceItIsMeaningful()
    {
        var data = AdvancedViewData.Build(
            Snapshot(NoLive,
                [
                    new ProcessWriteTotal("chrome", 2_500_000_000),
                    new ProcessWriteTotal("msedge#23", 1_250_000_000),
                ]),
            _ => null);

        Assert.Equal(2.5, data.LeaderboardScaleGbPerDay, precision: 10);
        Assert.Equal(1.0, data.Writers[0].BarFraction, precision: 10);
        Assert.Equal(0.5, data.Writers[1].BarFraction, precision: 10);
    }

    // ---------- drive-card sparkline (hand-check round 1: honest empty state) ----------

    /// <summary>The UTC epoch-day index the projection uses for "today".</summary>
    private static long TodayUtc =>
        (DateTimeOffset.UtcNow.UtcDateTime.Date - DateTime.UnixEpoch).Days;

    private static IReadOnlyList<DriveStatus> OneDrive(string drive) =>
        [new DriveStatus(drive, DriveState.Healthy, 0, [])];

    [Fact]
    public void OneCompleteDayIsNotASparklineYet()
    {
        // Hand-check round 1: the E: card showed a two-point fragment - a line
        // running down to a lone dot - on a drive without real history. One
        // complete day is not a series: the card says so honestly instead.
        var data = AdvancedViewData.Build(
            Snapshot(NoLive, [],
                driveStatuses: OneDrive("E:"),
                driveDays: [new DriveDayRollup(TodayUtc - 1, "E:", 500_000_000_000)]),
            _ => null);

        var card = Assert.Single(data.DriveCards);
        Assert.False(card.HasSparkline);
        Assert.Equal("No sparkline yet - it needs two full days of history.", card.SparklineEmptyNote);
        Assert.True(card.HasTodayRate); // today's honest figure still shows
    }

    [Fact]
    public void TwoCompleteDaysDrawTheSparkline()
    {
        var data = AdvancedViewData.Build(
            Snapshot(NoLive, [],
                driveStatuses: OneDrive("C:"),
                driveDays:
                [
                    new DriveDayRollup(TodayUtc - 2, "C:", 100_000_000_000),
                    new DriveDayRollup(TodayUtc - 1, "C:", 200_000_000_000),
                ]),
            _ => null);

        var card = Assert.Single(data.DriveCards);
        Assert.True(card.HasSparkline);
        Assert.Null(card.SparklineEmptyNote);
        Assert.Equal(3, card.SparklinePoints.Count); // two complete days + today
    }

    [Fact]
    public void ADriveWithoutAnyHistoryHasNoSparkRowAtAll()
    {
        // No drive-day rows at all: the sparkrow stays hidden entirely (the
        // existing honest omission), not even the pending note.
        var data = AdvancedViewData.Build(
            Snapshot(NoLive, [], driveStatuses: OneDrive("E:"), driveDays: []),
            _ => null);

        var card = Assert.Single(data.DriveCards);
        Assert.False(card.HasTodayRate);
        Assert.False(card.HasSparkline);
        Assert.Null(card.SparklineEmptyNote);
    }
}