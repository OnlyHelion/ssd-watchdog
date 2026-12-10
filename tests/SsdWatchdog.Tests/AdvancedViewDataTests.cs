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
        IReadOnlyList<DriveStatus>? driveStatuses = null,
        long? selfFootprintTodayBytes = null,
        IReadOnlyList<SelfFootprintDay>? selfFootprintDays = null,
        IReadOnlyList<ProcessAttribution>? attribution = null) =>
        new(
            new DetectionResult(DateTimeOffset.UtcNow, [], [], driveStatuses ?? [])
            {
                // The engine's idle-writer truth (ticket #3 hand-check fix):
                // the amber presentation rides on this set, never on "any
                // write during idle".
                IdleWritersNow = idleWritersNow ?? [],
            },
            true,
            selfFootprintTodayBytes,
            live,
            totals,
            [],
            attribution ?? [],
            driveDays ?? [],
            selfFootprintDays ?? [],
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
        bool smartAvailable = true,
        SmartSupportState smartSupport = SmartSupportState.Unknown,
        string? typeHint = null) => new(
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
            Protocol: SmartDeviceProtocol.Nvme,
            SmartSupport: smartSupport,
            DeviceName: deviceName,
            TypeHint: typeHint),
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

        // Ticket #12's refinement: a GENUINE read failure gets no button -
        // the switched-off notice's one action belongs to it only.
        Assert.False(card.ShowSmartEnable);
    }

    [Fact]
    public void ANamedDeviceCardWithSmartSwitchedOffSaysSo()
    {
        // Ticket #12: the report says SMART is switched off on this drive - a
        // stable drive-level state, not a read failure. Ticket #12's
        // refinement: the card's note is the user's own words and nothing
        // else, paired with its ONE action - the Enable button - which
        // carries the device's identity so the launch can address it.
        var data = AdvancedViewData.Build(Snapshot(
            NoLive,
            [],
            [Report(null, "/dev/sdb", null, smartAvailable: false,
                smartSupport: SmartSupportState.Disabled, typeHint: "sat")]),
            _ => null);

        var card = Assert.Single(data.NamedDevices);
        Assert.Equal("SMART is switched off on this drive", card.NoteText);
        Assert.Equal(AdvancedViewCopy.SmartDisabledNote, card.NoteText);
        Assert.True(card.ShowSmartEnable);
        Assert.Equal("/dev/sdb", card.SmartDeviceName);
        Assert.Equal("sat", card.SmartTypeHint);
        Assert.False(card.HasRing);
        Assert.False(card.HasWrittenTotal);
    }

    [Fact]
    public void ADriveCardWithSmartSwitchedOffSaysSo()
    {
        // The lettered drive-card path: a mapped snapshot that read unreadable
        // because the drive's SMART is switched off (the shape ticket #11's
        // evidence showed on a lettered row) gets the same switched-off note
        // - paired with the Enable button carrying the device's identity
        // (ticket #12's refinement).
        var data = AdvancedViewData.Build(Snapshot(
            NoLive, [],
            driveStatuses:
            [
                new DriveStatus(
                    "E:", DriveState.Healthy, 0, [],
                    new WearInfo(
                        SmartAvailable: false,
                        Source: WearSource.None,
                        PercentOfRatedEndurance: null,
                        WrittenTb: null,
                        RatedTbwTb: null,
                        HealthPassed: null,
                        PowerOnHours: null,
                        TemperatureC: null,
                        ReallocatedSectors: null,
                        PendingSectors: null,
                        UncorrectableSectors: null,
                        SpareAvailablePercent: null,
                        ModelName: "ST4000DM004-2CV104",
                        SmartSupport: SmartSupportState.Disabled,
                        DeviceName: "/dev/sdb",
                        TypeHint: "sat")),
            ]),
            _ => null);

        var card = Assert.Single(data.DriveCards);
        Assert.Equal("SMART is switched off on this drive", card.NoteText);
        Assert.Equal(AdvancedViewCopy.SmartDisabledNote, card.NoteText);
        Assert.True(card.ShowSmartEnable);
        Assert.Equal("/dev/sdb", card.SmartDeviceName);
        Assert.Equal("sat", card.SmartTypeHint);

        // Ticket #12's refinement, the spinner round: no Enable action in
        // progress -> the button is the card's action (the spinner stays
        // hidden).
        Assert.True(card.ShowSmartEnableButton);
        Assert.False(card.ShowSmartEnableSpinner);
    }

    [Fact]
    public void AnInProgressDriveCardSwapsTheButtonForTheSpinner()
    {
        // Ticket #12's refinement, the spinner round: the device's Enable
        // action is in progress - the card keeps the sentence but the
        // SPINNER takes the [Enable] button's place until the post-enable
        // refresh resolves, reverts, or the absolute timeout ends it.
        var data = AdvancedViewData.Build(
            Snapshot(
                NoLive, [],
                driveStatuses:
                [
                    new DriveStatus(
                        "E:", DriveState.Healthy, 0, [],
                        new WearInfo(
                            SmartAvailable: false,
                            Source: WearSource.None,
                            PercentOfRatedEndurance: null,
                            WrittenTb: null,
                            RatedTbwTb: null,
                            HealthPassed: null,
                            PowerOnHours: null,
                            TemperatureC: null,
                            ReallocatedSectors: null,
                            PendingSectors: null,
                            UncorrectableSectors: null,
                            SpareAvailablePercent: null,
                            ModelName: "ST4000DM004-2CV104",
                            SmartSupport: SmartSupportState.Disabled,
                            DeviceName: "/dev/sdb",
                            TypeHint: "sat")),
                ]),
            _ => null,
            device => device == "/dev/sdb");

        var card = Assert.Single(data.DriveCards);
        Assert.Equal("SMART is switched off on this drive", card.NoteText); // the sentence stays...
        Assert.True(card.ShowSmartEnable);
        Assert.False(card.ShowSmartEnableButton);  // ...the button is gone...
        Assert.True(card.ShowSmartEnableSpinner);  // ...the spinner takes its place.
    }

    [Fact]
    public void AnInProgressNamedDeviceCardSwapsTheButtonForTheSpinner()
    {
        // The named-device card kind shares the state (one coordinator, both
        // views' card kinds).
        var data = AdvancedViewData.Build(
            Snapshot(
                NoLive,
                [],
                [Report(null, "/dev/sdh", null, smartAvailable: false,
                    smartSupport: SmartSupportState.Disabled, typeHint: null)]),
            _ => null,
            device => device == "/dev/sdh");

        var card = Assert.Single(data.NamedDevices);
        Assert.Equal("SMART is switched off on this drive", card.NoteText);
        Assert.True(card.ShowSmartEnable);
        Assert.False(card.ShowSmartEnableButton);
        Assert.True(card.ShowSmartEnableSpinner);
    }

    [Fact]
    public void TheSpinnerOnlyEverSitsOnTheSwitchedOffNotice()
    {
        // Even with EVERY device's action "in progress", the spinner renders
        // with the switched-off notice only: a readable card or a genuine
        // read failure carries neither the button nor the spinner (the
        // existing "the button belongs to the notice only" contract,
        // spinner round included).
        var data = AdvancedViewData.Build(
            Snapshot(
                NoLive, [],
                driveStatuses: [new DriveStatus("C:", DriveState.Healthy, 0, [], Wear(12, 1200))],
                deviceWearReports: [Report(null, "/dev/sde", null, smartAvailable: false)]),
            _ => null,
            _ => true);

        var driveCard = Assert.Single(data.DriveCards);
        Assert.False(driveCard.ShowSmartEnableButton);
        Assert.False(driveCard.ShowSmartEnableSpinner);

        var namedCard = Assert.Single(data.NamedDevices);
        Assert.False(namedCard.ShowSmartEnableButton);
        Assert.False(namedCard.ShowSmartEnableSpinner);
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

    // ---------- in-place card refresh (hand-check round 2: container stability) ----------

    private static DriveCardViewModel Card(string drive) => new() { Drive = drive };

    private static WearInfo Wear(double? percent, double? ratedTbwTb = null) => new(
        SmartAvailable: true,
        Source: percent is null ? WearSource.None : WearSource.NvmePercentageUsed,
        PercentOfRatedEndurance: percent,
        WrittenTb: null,
        RatedTbwTb: ratedTbwTb,
        HealthPassed: true,
        PowerOnHours: null,
        TemperatureC: null,
        ReallocatedSectors: 0,
        PendingSectors: 0,
        UncorrectableSectors: 0,
        SpareAvailablePercent: null,
        ModelName: "Samsung SSD 990 EVO Plus 2TB",
        Protocol: SmartDeviceProtocol.Nvme);

    [Fact]
    public void TheSameDriveSetRefreshesTheCardsInPlace()
    {
        // Hand-check round 2: the dashboard keeps ONE set of card containers
        // across ticks (the hover marquee lives inside them), so with the
        // drive set unchanged the refresh must copy the fresh figures onto
        // the EXISTING view models - no new instances, no container churn.
        var first = AdvancedViewData.Build(
            Snapshot(NoLive, [],
                driveStatuses: OneDrive("C:"),
                driveDays: [new DriveDayRollup(TodayUtc, "C:", 300_000_000_000)]),
            _ => null);

        var existing = first.DriveCards.ToList();
        DriveCardViewModel existingCard = existing[0];
        Assert.Equal("0.3", existingCard.TodayRateValue);

        var second = AdvancedViewData.Build(
            Snapshot(NoLive, [],
                driveStatuses: OneDrive("C:"),
                driveDays: [new DriveDayRollup(TodayUtc, "C:", 500_000_000_000)]),
            _ => null);

        Assert.True(AdvancedViewData.RefreshDriveCards(existing, second.DriveCards));

        Assert.Same(existingCard, existing[0]); // same instance: in place
        Assert.Equal("0.5", existingCard.TodayRateValue); // fresh figure landed
        Assert.Equal(second.DriveCards[0].AutomationName, existingCard.AutomationName);
    }

    [Fact]
    public void TheInPlaceRefreshNotifiesTheBoundFigures()
    {
        // The containers stay put, so the bindings must pull the new figures
        // through PropertyChanged - the dashboard never reassigns ItemsSource.
        var first = AdvancedViewData.Build(
            Snapshot(NoLive, [],
                driveStatuses: OneDrive("C:"),
                driveDays: [new DriveDayRollup(TodayUtc, "C:", 300_000_000_000)]),
            _ => null);

        DriveCardViewModel card = first.DriveCards[0];
        var changed = new List<string?>();
        card.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        var second = AdvancedViewData.Build(
            Snapshot(NoLive, [],
                driveStatuses: OneDrive("C:"),
                driveDays: [new DriveDayRollup(TodayUtc, "C:", 500_000_000_000)]),
            _ => null);

        AdvancedViewData.RefreshDriveCards([card], second.DriveCards);

        Assert.Contains("TodayRateValue", changed);
    }

    [Fact]
    public void AChangedDriveSetAsksTheDashboardToRebuild()
    {
        var a = Card("C:");
        var b = Card("D:");

        // A drive came or went: count mismatch.
        Assert.False(AdvancedViewData.RefreshDriveCards([a], [Card("C:"), Card("D:")]));
        Assert.False(AdvancedViewData.RefreshDriveCards([a, b], [a]));

        // A different letter in the same slot.
        Assert.False(AdvancedViewData.RefreshDriveCards([a], [Card("E:")]));

        // Same set, different order (Build sorts both sides alike, so this
        // only happens if the seam is handed lists it did not sort itself).
        Assert.False(AdvancedViewData.RefreshDriveCards([a, b], [b, a]));
    }

    [Fact]
    public void TheInPlaceRefreshCopiesEveryPresentedValue()
    {
        // Two different wear figures for the same drive: every presented
        // value must land on the existing card (ring geometry, numeral,
        // facts, automation name) - the containers never rebuild.
        var first = AdvancedViewData.Build(
            Snapshot(NoLive, [],
                driveStatuses: [new DriveStatus("C:", DriveState.Healthy, 0, [], Wear(12, 1200))],
                driveDays: [new DriveDayRollup(TodayUtc, "C:", 300_000_000_000)]),
            _ => null);

        var second = AdvancedViewData.Build(
            Snapshot(NoLive, [],
                driveStatuses: [new DriveStatus("C:", DriveState.Healthy, 0, [], Wear(34, 1200))],
                driveDays: [new DriveDayRollup(TodayUtc, "C:", 500_000_000_000)]),
            _ => null);

        DriveCardViewModel target = first.DriveCards[0];
        DriveCardViewModel source = second.DriveCards[0];

        Assert.True(AdvancedViewData.RefreshDriveCards([target], [source]));

        Assert.Equal(source.Drive, target.Drive);
        Assert.Equal(source.ModelName, target.ModelName);
        Assert.Equal(source.InterfaceTag, target.InterfaceTag);
        Assert.Equal(source.HasRing, target.HasRing);
        Assert.Equal(source.WearPercentText, target.WearPercentText);
        Assert.Equal(source.RingClass, target.RingClass);
        Assert.Same(source.RingDash, target.RingDash);
        Assert.Equal(source.TbwSubLabel, target.TbwSubLabel);
        Assert.Equal(source.RingAutomationName, target.RingAutomationName);
        Assert.Equal(source.HasWrittenTotal, target.HasWrittenTotal);
        Assert.Equal(source.WrittenTotalText, target.WrittenTotalText);
        Assert.Equal(source.WrittenTotalSubLabel, target.WrittenTotalSubLabel);
        Assert.Equal(source.FactsLine, target.FactsLine);
        Assert.Equal(source.NoteText, target.NoteText);
        Assert.Equal(source.ShowSmartEnable, target.ShowSmartEnable);
        Assert.Equal(source.SmartDeviceName, target.SmartDeviceName);
        Assert.Equal(source.SmartTypeHint, target.SmartTypeHint);
        Assert.Equal(source.ShowSmartEnableButton, target.ShowSmartEnableButton);
        Assert.Equal(source.ShowSmartEnableSpinner, target.ShowSmartEnableSpinner);
        Assert.Equal(source.HasTrend, target.HasTrend);
        Assert.Equal(source.Trend, target.Trend);
        Assert.Equal(source.TrendText, target.TrendText);
        Assert.Equal(source.HasSparkline, target.HasSparkline);
        Assert.Same(source.SparklinePoints, target.SparklinePoints);
        Assert.Equal(source.SparklineEmptyNote, target.SparklineEmptyNote);
        Assert.Equal(source.HasTodayRate, target.HasTodayRate);
        Assert.Equal(source.TodayRateValue, target.TodayRateValue);
        Assert.Equal(source.TodayRateUnit, target.TodayRateUnit);
        Assert.Equal(source.AutomationName, target.AutomationName);
    }

    [Fact]
    public void TheSameNamedDeviceSetRefreshesInPlace()
    {
        // The named-devices section carries the same hover marquee, so its
        // cards get the same in-place contract (keyed by the device name).
        var first = AdvancedViewData.Build(
            Snapshot(NoLive, [], [Report(null, "/dev/sde", 12, ratedTbwTb: 1200)]),
            _ => null);

        var second = AdvancedViewData.Build(
            Snapshot(NoLive, [], [Report(null, "/dev/sde", 34, ratedTbwTb: 1200)]),
            _ => null);

        NamedDeviceCardViewModel target = first.NamedDevices[0];
        Assert.True(AdvancedViewData.RefreshNamedDeviceCards([target], second.NamedDevices));
        Assert.Equal("34.0", target.WearPercentText);
        Assert.Equal(WearRingClass.Mid, target.RingClass);

        // A device coming or going asks for the rebuild.
        var withExtra = AdvancedViewData.Build(
            Snapshot(NoLive, [], [Report(null, "/dev/sde", 12), Report(null, "/dev/sdf", 5)]),
            _ => null);
        Assert.False(AdvancedViewData.RefreshNamedDeviceCards([target], withExtra.NamedDevices));
    }

    [Fact]
    public void AfterTheEnableActionTheCardRefreshesInPlaceFromNoticeToData()
    {
        // Ticket #12's refinement, end to end at the projection seam: the
        // post-enable re-read lands readable data on the SAME drive set, and
        // the in-place refresh must carry the card from the switched-off
        // notice (+ button) to the real figures (+ no button) - the
        // containers never rebuild.
        var disabledWear = new WearInfo(
            SmartAvailable: false,
            Source: WearSource.None,
            PercentOfRatedEndurance: null,
            WrittenTb: null,
            RatedTbwTb: null,
            HealthPassed: null,
            PowerOnHours: null,
            TemperatureC: null,
            ReallocatedSectors: null,
            PendingSectors: null,
            UncorrectableSectors: null,
            SpareAvailablePercent: null,
            ModelName: "ST4000DM004-2CV104",
            SmartSupport: SmartSupportState.Disabled,
            DeviceName: "/dev/sdb",
            TypeHint: "sat");

        var first = AdvancedViewData.Build(
            Snapshot(NoLive, [],
                driveStatuses: [new DriveStatus("E:", DriveState.Healthy, 0, [], disabledWear)]),
            _ => null);

        DriveCardViewModel target = first.DriveCards[0];
        Assert.True(target.ShowSmartEnable);

        var second = AdvancedViewData.Build(
            Snapshot(NoLive, [],
                driveStatuses: [new DriveStatus("E:", DriveState.Healthy, 0, [], Wear(12, 1200))]),
            _ => null);

        Assert.True(AdvancedViewData.RefreshDriveCards([target], second.DriveCards));

        Assert.False(target.ShowSmartEnable); // the notice is gone...
        Assert.Null(target.NoteText);          // ...with its sentence...
        Assert.Equal("12.0", target.WearPercentText); // ...and real data shows.
    }

    [Fact]
    public void AnEnableActionInFlightRefreshesTheCardInPlaceToTheSpinner()
    {
        // Ticket #12's refinement, the spinner round, at the projection
        // seam: the same drive set, the clicked device's action now in
        // progress - the in-place refresh must carry the card from the
        // notice + button to the notice + SPINNER (the containers never
        // rebuild, and the sentence stays).
        var disabledWear = new WearInfo(
            SmartAvailable: false,
            Source: WearSource.None,
            PercentOfRatedEndurance: null,
            WrittenTb: null,
            RatedTbwTb: null,
            HealthPassed: null,
            PowerOnHours: null,
            TemperatureC: null,
            ReallocatedSectors: null,
            PendingSectors: null,
            UncorrectableSectors: null,
            SpareAvailablePercent: null,
            ModelName: "ST4000DM004-2CV104",
            SmartSupport: SmartSupportState.Disabled,
            DeviceName: "/dev/sdb",
            TypeHint: "sat");

        var first = AdvancedViewData.Build(
            Snapshot(NoLive, [],
                driveStatuses: [new DriveStatus("E:", DriveState.Healthy, 0, [], disabledWear)]),
            _ => null);

        DriveCardViewModel target = first.DriveCards[0];
        Assert.True(target.ShowSmartEnableButton); // the click's starting point...

        var second = AdvancedViewData.Build(
            Snapshot(NoLive, [],
                driveStatuses: [new DriveStatus("E:", DriveState.Healthy, 0, [], disabledWear)]),
            _ => null,
            device => device == "/dev/sdb"); // ...the click's result: in progress.

        Assert.True(AdvancedViewData.RefreshDriveCards([target], second.DriveCards));

        Assert.Equal("SMART is switched off on this drive", target.NoteText); // the sentence stays...
        Assert.False(target.ShowSmartEnableButton); // ...the button is gone...
        Assert.True(target.ShowSmartEnableSpinner); // ...the spinner takes its place.
    }

    // ---------- Self-footprint figures (ticket #8 follow-up: day-1 dedupe) ----------

    /// <summary>Today's stored-day key - the same basis the meter persists on
    /// (SelfFootprintMeter.PersistNow -> SelfFootprintAccumulator.LocalDayStart).</summary>
    private static long TodayDayKey() =>
        SelfFootprintAccumulator.LocalDayStart(DateTimeOffset.Now).ToUnixTimeSeconds();

    [Fact]
    public void DayOneShowsOnlyTodaysFigure()
    {
        // Issue #8 follow-up: on day 1 the stored history is (at most) today's
        // own row - the cumulative would repeat today's figure (the user saw
        // "0.7 MB/day" + "0.7 MB / 1 day"). The cumulative panel stays hidden;
        // the card carries exactly one figure.
        long todayKey = TodayDayKey();

        var data = AdvancedViewData.Build(
            Snapshot(NoLive, [],
                selfFootprintTodayBytes: 700_000,
                selfFootprintDays: [new SelfFootprintDay(todayKey, 700_000)]),
            _ => null);

        SelfFootprintViewModel footprint = data.SelfFootprint;
        Assert.True(footprint.HasToday);
        Assert.False(footprint.HasTotal); // the duplicate figure is gone
        Assert.Equal("0.7", footprint.TodayValue);
        Assert.Equal("MB today", footprint.TodayUnit);
    }

    [Fact]
    public void DayOneBeforeTheFirstFlushShowsOnlyTodaysFigure()
    {
        // Fresh install before the meter's first persist: no stored days yet -
        // today's figure alone (the cumulative has nothing to say).
        var data = AdvancedViewData.Build(
            Snapshot(NoLive, [],
                selfFootprintTodayBytes: 700_000,
                selfFootprintDays: []),
            _ => null);

        Assert.True(data.SelfFootprint.HasToday);
        Assert.False(data.SelfFootprint.HasTotal);
    }

    [Fact]
    public void SecondStoredDayShowsTheCumulativeBesideToday()
    {
        // Day 2+: the cumulative carries new information (a second stored day)
        // - it shows, with the day-count unit, beside today's figure.
        long todayKey = TodayDayKey();

        var data = AdvancedViewData.Build(
            Snapshot(NoLive, [],
                selfFootprintTodayBytes: 700_000,
                selfFootprintDays:
                [
                    new SelfFootprintDay(todayKey - 86_400, 1_200_000),
                    new SelfFootprintDay(todayKey, 700_000),
                ]),
            _ => null);

        SelfFootprintViewModel footprint = data.SelfFootprint;
        Assert.True(footprint.HasToday);
        Assert.True(footprint.HasTotal);
        Assert.Equal("1.9", footprint.TotalValue);
        Assert.Equal("MB / 2 days", footprint.TotalUnit);
        Assert.Equal("MB today", footprint.TodayUnit);
    }

    [Fact]
    public void EarlyNextDayShowsTheCumulativeEvenBeforeTodaysFirstFlush()
    {
        // After midnight but before today's first persist: the single stored
        // row is YESTERDAY's - the cumulative still carries new information
        // (a day today's figure does not cover), so it shows.
        long todayKey = TodayDayKey();

        var data = AdvancedViewData.Build(
            Snapshot(NoLive, [],
                selfFootprintTodayBytes: 300_000,
                selfFootprintDays: [new SelfFootprintDay(todayKey - 86_400, 1_200_000)]),
            _ => null);

        SelfFootprintViewModel footprint = data.SelfFootprint;
        Assert.True(footprint.HasToday);
        Assert.True(footprint.HasTotal);
        Assert.Equal("1.2", footprint.TotalValue);
        Assert.Equal("MB / 1 day", footprint.TotalUnit);
    }

    [Fact]
    public void StoredHistoryWithoutATodayFigureShowsTheCumulativeAlone()
    {
        // The meter is not measuring (no today figure): the cumulative is the
        // only figure there is - it shows, never the not-measured note.
        long todayKey = TodayDayKey();

        var data = AdvancedViewData.Build(
            Snapshot(NoLive, [],
                selfFootprintTodayBytes: null,
                selfFootprintDays: [new SelfFootprintDay(todayKey, 500_000)]),
            _ => null);

        SelfFootprintViewModel footprint = data.SelfFootprint;
        Assert.False(footprint.HasToday);
        Assert.True(footprint.HasTotal);
        Assert.Equal("0.5", footprint.TotalValue);
        Assert.Equal("MB / 1 day", footprint.TotalUnit);
    }

    [Fact]
    public void NeitherFigureAtAllKeepsTheNotMeasuredPath()
    {
        // No today bytes and no stored days: the card's "not measured yet"
        // note path stays (both figures hidden - the dashboard shows the note).
        var data = AdvancedViewData.Build(
            Snapshot(NoLive, [], selfFootprintTodayBytes: null, selfFootprintDays: []),
            _ => null);

        Assert.False(data.SelfFootprint.HasToday);
        Assert.False(data.SelfFootprint.HasTotal);
    }

    // ---------- budget-incident attribution detail (ticket #25) ----------

    [Fact]
    public void BudgetTimelineRowCarriesTheAttributionDetail()
    {
        // A budget episode whose process has attribution data: the row
        // carries the top volumes + top files (the copy seam shapes them).
        var episode = SmartFixtures.Episode(
            IncidentKind.DailyBudgetExceeded, subject: "chrome", drive: null, topWriter: "chrome");
        var attribution = new ProcessAttribution(
            "chrome",
            [new VolumeTotal("E:", 11_800_000_000), new VolumeTotal("C:", 2_400_000_000)],
            [new FileTotal(@"C:\Users\tonyc\AppData\driver.log", 8_100_000_000)]);

        var row = Assert.Single(AdvancedViewData.BuildTimeline([episode], _ => null, [attribution]));

        Assert.Equal("Top volumes: E: 11.8 GB, C: 2.4 GB", row.VolumeDetail);
        Assert.Equal(@"Top files: C:\Users\tonyc\AppData\driver.log 8.1 GB", row.FileDetail);
    }

    [Fact]
    public void BudgetTimelineRowWithoutAttributionKeepsTodaysDetail()
    {
        // No data for the process (no list, empty list, or another process's
        // list): the row keeps today's rendering - both detail strings null,
        // the body unchanged. The no-data case falls back cleanly.
        var episode = SmartFixtures.Episode(
            IncidentKind.DailyBudgetExceeded, subject: "chrome", drive: null, topWriter: "chrome");

        var rows = new[]
        {
            Assert.Single(AdvancedViewData.BuildTimeline([episode], _ => null)),
            Assert.Single(AdvancedViewData.BuildTimeline([episode], _ => null, [])),
            Assert.Single(AdvancedViewData.BuildTimeline(
                [episode],
                _ => null,
                [new ProcessAttribution(
                    "other",
                    [new VolumeTotal("E:", 1_000_000_000)],
                    [new FileTotal(@"E:\x.dat", 1_000_000_000)])])),
        };

        foreach (IncidentRowViewModel row in rows)
        {
            Assert.Null(row.VolumeDetail);
            Assert.Null(row.FileDetail);
            Assert.Equal("Rolling 24-hour total crossed the per-process budget.", row.Body);
        }
    }

    [Fact]
    public void OnlyBudgetEpisodesGetTheAttributionDetail()
    {
        // The detail is the daily-budget incident's (ticket #25's scope):
        // sustained-idle and signature episodes are never enriched, even
        // when the window carries data for their subject.
        var sustained = SmartFixtures.Episode(
            IncidentKind.SustainedIdleWrite, subject: "chrome", drive: null, topWriter: "chrome");
        var budget = SmartFixtures.Episode(
            IncidentKind.DailyBudgetExceeded, subject: "chrome", drive: null, topWriter: "chrome");
        var attribution = new ProcessAttribution(
            "chrome",
            [new VolumeTotal("E:", 11_800_000_000)],
            [new FileTotal(@"E:\pak.dat", 11_800_000_000)]);

        var rows = AdvancedViewData.BuildTimeline([sustained, budget], _ => null, [attribution]);

        Assert.Equal(2, rows.Count);
        Assert.Null(rows[0].VolumeDetail);
        Assert.Null(rows[0].FileDetail);
        Assert.NotNull(rows[1].VolumeDetail);
        Assert.NotNull(rows[1].FileDetail);
    }

    [Fact]
    public void PartialAttributionShowsWhatExists()
    {
        // Partial data (e.g. deep scan enabled mid-window, or a path with no
        // drive-letter root): the row shows what the window carries - never
        // a fake completeness, never a crash; the missing line simply is not
        // there.
        var episode = SmartFixtures.Episode(
            IncidentKind.DailyBudgetExceeded, subject: "chrome", drive: null, topWriter: "chrome");
        var attribution = new ProcessAttribution("chrome", [new VolumeTotal("E:", 2_000_000_000)], []);

        var row = Assert.Single(AdvancedViewData.BuildTimeline([episode], _ => null, [attribution]));

        Assert.Equal("Top volumes: E: 2.0 GB", row.VolumeDetail);
        Assert.Null(row.FileDetail);
    }

    [Fact]
    public void AttributionLookupMatchesTheEpisodesSubjectCaseInsensitively()
    {
        // The join between the episode's subject (the PDH instance name) and
        // the attribution window's key (the collector's process name):
        // case-insensitive, like every other process-name join in the app.
        var episode = SmartFixtures.Episode(
            IncidentKind.DailyBudgetExceeded, subject: "Chrome", drive: null, topWriter: "Chrome");
        var attribution = new ProcessAttribution(
            "chrome",
            [new VolumeTotal("E:", 11_800_000_000)],
            [new FileTotal(@"E:\pak.dat", 11_800_000_000)]);

        var row = Assert.Single(AdvancedViewData.BuildTimeline([episode], _ => null, [attribution]));

        Assert.NotNull(row.VolumeDetail);
        Assert.NotNull(row.FileDetail);
    }
}