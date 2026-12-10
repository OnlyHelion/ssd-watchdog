using SsdWatchdog.Detection;
using SsdWatchdog.Smart;
using SsdWatchdog.Tests.Detection;

namespace SsdWatchdog.Tests.Smart;

/// <summary>
/// Wear/TBW maths at the Detection Engine seam (ticket #5): SMART snapshots in
/// via FeedSmartWear, wear out on the emitted DriveStatuses. Convention matches
/// the engine tests: fake clock + scripted inputs, assert on emitted decisions -
/// never on engine internals. The smartctl adapter itself has no test surface
/// in v1 (spec: Testing Decisions - adapters are verified through the seam).
/// </summary>
public class WearSeamTests
{
    /// <summary>
    /// Feed one SMART reading, advance one tick with the drive present, and
    /// return the wear the engine emitted for that drive's row.
    /// </summary>
    private static WearInfo? WearFor(
        SmartDeviceSnapshot snapshot,
        string drive = "C:",
        TbwRatingTable? ratings = null)
    {
        var clock = new FakeClock();
        var engine = new DetectionEngine(DetectionConfig.Defaults, clock, null, ratings);
        engine.FeedSmartWear([new SmartWearObservation(drive, snapshot)]);
        var result = engine.Advance(new ObservationBatch(
            Processes: [],
            Drives: [new DriveWriteRate(drive, 0)],
            IsIdle: false));
        return result.DriveStatuses.FirstOrDefault(s => s.Drive == drive)?.Wear;
    }

    [Fact]
    public void WearCarriesTheDeviceProtocolForTheAdvancedView()
    {
        // Ticket #8: the Advanced view's drive cards show the interface tag
        // (NVMe/ATA) - the protocol rides along on the wear info.
        var nvmeSnapshot = new SmartDeviceSnapshot(
            DeviceName: "/dev/sdf",
            ModelName: "Samsung SSD 980 PRO 1TB",
            Protocol: SmartDeviceProtocol.Nvme,
            EnduranceUsedPercent: 6);
        var ataSnapshot = new SmartDeviceSnapshot(
            DeviceName: "\\\\.\\PHYSICALDRIVE1",
            ModelName: "WDC WD10EZRZ",
            Protocol: SmartDeviceProtocol.Ata,
            DataUnitsWritten: 1000);

        Assert.Equal(SmartDeviceProtocol.Nvme, WearFor(nvmeSnapshot)?.Protocol);
        Assert.Equal(SmartDeviceProtocol.Ata, WearFor(ataSnapshot)?.Protocol);
    }

    [Fact]
    public void NvmeDriveShowsItsEnduranceUsedPercentage()
    {
        // Mirrors the real 980 PRO reading on the test machine: percentage_used 6.
        var snapshot = new SmartDeviceSnapshot(
            DeviceName: "/dev/sdf",
            ModelName: "Samsung SSD 980 PRO 1TB",
            Protocol: SmartDeviceProtocol.Nvme,
            ExitStatus: 0,
            SmartStatusPassed: true,
            EnduranceUsedPercent: 6,
            PercentageUsed: 6,
            DataUnitsWritten: 81_305_114,
            PowerOnHours: 12_080,
            TemperatureC: 57);

        var wear = WearFor(snapshot);

        Assert.NotNull(wear);
        Assert.True(wear.SmartAvailable);
        Assert.Equal(6, wear.PercentOfRatedEndurance);
        Assert.Equal(WearSource.CuratedEndurance, wear.Source);
        Assert.True(wear.HealthPassed);
        Assert.Equal(12_080, wear.PowerOnHours);
        Assert.Equal(57, wear.TemperatureC);
    }

    [Fact]
    public void NvmeWithoutEnduranceUsedFallsBackToPercentageUsed()
    {
        // Older smartctl/drivedb combinations may not emit endurance_used; the
        // raw NVMe log field is the next source.
        var snapshot = new SmartDeviceSnapshot(
            DeviceName: "/dev/sde",
            ModelName: "Samsung SSD 990 EVO Plus 2TB",
            Protocol: SmartDeviceProtocol.Nvme,
            SmartStatusPassed: true,
            PercentageUsed: 0,
            DataUnitsWritten: 16_699_271);

        var wear = WearFor(snapshot);

        Assert.NotNull(wear);
        Assert.Equal(0, wear.PercentOfRatedEndurance);
        Assert.Equal(WearSource.NvmePercentageUsed, wear.Source);
    }

    [Fact]
    public void PercentageUsedAbove100IsReportedAsIs()
    {
        // The NVMe spec allows percentage_used to exceed 100 - the drive has
        // written more than its rated endurance; the figure is honest, not clamped.
        var snapshot = new SmartDeviceSnapshot(
            DeviceName: "/dev/sde",
            ModelName: "Some SSD 1TB",
            Protocol: SmartDeviceProtocol.Nvme,
            SmartStatusPassed: true,
            PercentageUsed: 137);

        var wear = WearFor(snapshot);

        Assert.NotNull(wear);
        Assert.Equal(137, wear.PercentOfRatedEndurance);
    }

    [Fact]
    public void PercentageUsedSaturationValue255IsReportedAsIs()
    {
        // Devices represent percentages greater than 254 as 255 (NVMe spec);
        // the seam passes the saturated value through without inventing more.
        var snapshot = new SmartDeviceSnapshot(
            DeviceName: "/dev/sde",
            ModelName: "Some SSD 1TB",
            Protocol: SmartDeviceProtocol.Nvme,
            SmartStatusPassed: true,
            PercentageUsed: 255);

        var wear = WearFor(snapshot);

        Assert.NotNull(wear);
        Assert.Equal(255, wear.PercentOfRatedEndurance);
    }

    [Fact]
    public void AtaLifeLeftAttributeCountsDownFrom100()
    {
        // Kingston/Phison/Silicon Motion style: 231 "SSD Life Left" normalised
        // value declines 100 -> 0 as the drive is written.
        var snapshot = new SmartDeviceSnapshot(
            DeviceName: "/dev/sda",
            ModelName: "Kingston SSDNow A400 480GB",
            Protocol: SmartDeviceProtocol.Ata,
            SmartStatusPassed: true,
            Attributes: [new SmartAttribute(231, "SSD_Life_Left", 60, 0)]);

        var wear = WearFor(snapshot);

        Assert.NotNull(wear);
        Assert.Equal(40, wear.PercentOfRatedEndurance);
        Assert.Equal(WearSource.AtaLifeAttribute, wear.Source);
    }

    [Fact]
    public void AtaWearoutAttributeCountsDownFrom100()
    {
        // Intel/Seagate/WD style: 233 "Media Wearout Indicator" declines 100 -> 1.
        var snapshot = new SmartDeviceSnapshot(
            DeviceName: "/dev/sda",
            ModelName: "Intel SSD 545s 512GB",
            Protocol: SmartDeviceProtocol.Ata,
            SmartStatusPassed: true,
            Attributes: [new SmartAttribute(233, "Media_Wearout_Indicator", 1, 0)]);

        var wear = WearFor(snapshot);

        Assert.NotNull(wear);
        Assert.Equal(99, wear.PercentOfRatedEndurance);
        Assert.Equal(WearSource.AtaLifeAttribute, wear.Source);
    }

    [Fact]
    public void AtaLifetimeRemainAttributeCountsDownFrom100()
    {
        // Crucial/Micron style: 202 "Percent Lifetime Remain" declines 100 -> 0.
        var snapshot = new SmartDeviceSnapshot(
            DeviceName: "/dev/sda",
            ModelName: "Crucial MX500 1TB",
            Protocol: SmartDeviceProtocol.Ata,
            SmartStatusPassed: true,
            Attributes: [new SmartAttribute(202, "Percent_Lifetime_Remain", 80, 0)]);

        var wear = WearFor(snapshot);

        Assert.NotNull(wear);
        Assert.Equal(20, wear.PercentOfRatedEndurance);
        Assert.Equal(WearSource.AtaLifeAttribute, wear.Source);
    }

    [Fact]
    public void TemperatureAttribute231OnIntelIsNeverReadAsWear()
    {
        // The label trap: attribute id 231 is TEMPERATURE on Intel drives. Only
        // the drivedb name distinguishes it - a temperature reading must never
        // become a false "51% of write life used" alarm.
        var snapshot = new SmartDeviceSnapshot(
            DeviceName: "/dev/sda",
            ModelName: "Intel SSD 660p 1TB",
            Protocol: SmartDeviceProtocol.Ata,
            SmartStatusPassed: true,
            Attributes: [new SmartAttribute(231, "Temperature_Celsius", 51, 39)]);

        var wear = WearFor(snapshot);

        Assert.NotNull(wear);
        Assert.Null(wear.PercentOfRatedEndurance);
        Assert.Equal(WearSource.None, wear.Source);
    }

    [Fact]
    public void LifeAttributeWithUnknownNameIsSkippedRatherThanGuessed()
    {
        // drivedb does not know the model: an unlabelled 231 could be anything
        // (including Intel's temperature). No name -> no guess -> no false alarm.
        var snapshot = new SmartDeviceSnapshot(
            DeviceName: "/dev/sda",
            ModelName: "Unknown Drive",
            Protocol: SmartDeviceProtocol.Ata,
            SmartStatusPassed: true,
            Attributes: [new SmartAttribute(231, "", 51, 0)]);

        var wear = WearFor(snapshot);

        Assert.NotNull(wear);
        Assert.Null(wear.PercentOfRatedEndurance);
        Assert.Equal(WearSource.None, wear.Source);
    }

    // ---------- TBW rating path (TBW is NOT in SMART data: curated table) ----------

    private static TbwRatingTable SingleBandTable() => new([
        new TbwEntry(
            ModelPattern: "Samsung SSD 990 PRO",
            Bands: [new TbwBand(1000, 600)],
            WarrantyYears: 5,
            Source: "test fixture"),
    ]);

    [Fact]
    public void WrittenBytesAgainstTbwRatingGiveThePercentage()
    {
        // 117,187,500 data units x 512,000 bytes = 60 TB written; against a
        // 600 TB rating that is exactly 10% of rated endurance.
        var snapshot = new SmartDeviceSnapshot(
            DeviceName: "/dev/sde",
            ModelName: "Samsung SSD 990 PRO 1TB",
            Protocol: SmartDeviceProtocol.Nvme,
            SmartStatusPassed: true,
            DataUnitsWritten: 117_187_500,
            CapacityBytes: 1_000_204_886_016);

        var wear = WearFor(snapshot, ratings: SingleBandTable());

        Assert.NotNull(wear);
        Assert.Equal(10, wear.PercentOfRatedEndurance);
        Assert.Equal(WearSource.TbwRating, wear.Source);
        Assert.Equal(600, wear.RatedTbwTb);
        Assert.Equal(60, wear.WrittenTb);
    }

    [Fact]
    public void TbWRatingFollowsTheCapacityBand()
    {
        // The same model at 2 TB is rated 1200 TB (report section 3.2), so the
        // same 120 TB written is 10% - the band choice changes the rating.
        var table = new TbwRatingTable([
            new TbwEntry(
                ModelPattern: "Samsung SSD 990 PRO",
                Bands: [new TbwBand(1000, 600), new TbwBand(2000, 1200), new TbwBand(4000, 2400)]),
        ]);

        var snapshot = new SmartDeviceSnapshot(
            DeviceName: "/dev/sde",
            ModelName: "Samsung SSD 990 PRO 2TB",
            Protocol: SmartDeviceProtocol.Nvme,
            SmartStatusPassed: true,
            DataUnitsWritten: 234_375_000, // x 512,000 = 120 TB
            CapacityBytes: 2_000_398_934_016);

        var wear = WearFor(snapshot, ratings: table);

        Assert.NotNull(wear);
        Assert.Equal(1200, wear.RatedTbwTb);
        Assert.Equal(10, wear.PercentOfRatedEndurance);
    }

    [Fact]
    public void EmbeddedCuratedTableSeedsFromTheResearchReport()
    {
        // The shipped table (embedded tbw-ratings.json) must seed from research
        // report section 3.2: 990 PRO 1 TB = 600 TB. Verified through the seam
        // with the engine's default table (no fixture injected).
        var snapshot = new SmartDeviceSnapshot(
            DeviceName: "/dev/sde",
            ModelName: "Samsung SSD 990 PRO 1TB",
            Protocol: SmartDeviceProtocol.Nvme,
            SmartStatusPassed: true,
            DataUnitsWritten: 117_187_500, // 60 TB
            CapacityBytes: 1_000_204_886_016);

        var wear = WearFor(snapshot, ratings: null);

        Assert.NotNull(wear);
        Assert.Equal(600, wear.RatedTbwTb);
        Assert.Equal(10, wear.PercentOfRatedEndurance);
    }

    [Fact]
    public void RatingUnknownShowsWrittenTotalsWithoutAPercentage()
    {
        // A model the curated table does not know: no rating, no invented
        // percentage - just the honest written total ("rating unknown" path).
        var snapshot = new SmartDeviceSnapshot(
            DeviceName: "/dev/sda",
            ModelName: "Some Unlisted SSD 2TB",
            Protocol: SmartDeviceProtocol.Nvme,
            SmartStatusPassed: true,
            DataUnitsWritten: 234_375_000); // x 512,000 = 120 TB

        var wear = WearFor(snapshot); // default embedded table; model not in it

        Assert.NotNull(wear);
        Assert.Null(wear.PercentOfRatedEndurance);
        Assert.Equal(WearSource.None, wear.Source);
        Assert.Null(wear.RatedTbwTb);
        Assert.Equal(120, wear.WrittenTb);
    }

    [Fact]
    public void ZeroDataUnitsWrittenMeansNotReportedNotZeroWrites()
    {
        // NVMe data_units_written == 0 means "not reported" - never treat it as
        // a baseline of zero writes (exploration notes, Area 2).
        var snapshot = new SmartDeviceSnapshot(
            DeviceName: "/dev/sde",
            ModelName: "Samsung SSD 990 PRO 1TB",
            Protocol: SmartDeviceProtocol.Nvme,
            SmartStatusPassed: true,
            DataUnitsWritten: 0,
            CapacityBytes: 1_000_204_886_016);

        var wear = WearFor(snapshot);

        Assert.NotNull(wear);
        Assert.Null(wear.WrittenTb);
        Assert.Null(wear.PercentOfRatedEndurance); // rating known, writes unreported
        Assert.Equal(600, wear.RatedTbwTb);
    }

    // ---------- HDD fallback (no TBW rating: health + write totals) ----------

    [Fact]
    public void HardDriveWithoutTbwShowsHealthAndWrittenTotals()
    {
        // Mirrors the real ST2000DM006 on the test machine: no endurance signal,
        // health counters at zero, 241 Total_LBAs_Written in 512-byte sectors.
        var snapshot = new SmartDeviceSnapshot(
            DeviceName: "/dev/sda",
            ModelName: "ST2000DM006-2DM164",
            Protocol: SmartDeviceProtocol.Ata,
            SmartStatusPassed: true,
            ExitStatus: 4,
            PowerOnHours: 29_432,
            TemperatureC: 28,
            Attributes:
            [
                new SmartAttribute(5, "Reallocated_Sector_Ct", 100, 0),
                new SmartAttribute(197, "Current_Pending_Sector", 100, 0),
                new SmartAttribute(198, "Offline_Uncorrectable", 100, 0),
                new SmartAttribute(241, "Total_LBAs_Written", 100, 117_326_643_942),
            ]);

        var wear = WearFor(snapshot);

        Assert.NotNull(wear);
        Assert.True(wear.SmartAvailable);
        Assert.Null(wear.PercentOfRatedEndurance); // no rating, no life signal
        Assert.Equal(WearSource.None, wear.Source);
        Assert.True(wear.HealthPassed);
        Assert.Equal(0, wear.ReallocatedSectors);
        Assert.Equal(0, wear.PendingSectors);
        Assert.Equal(0, wear.UncorrectableSectors);
        Assert.Equal(29_432, wear.PowerOnHours);
        // 117,326,643,942 sectors x 512 bytes = 60.07 TB (decimal).
        Assert.Equal(60.07, wear.WrittenTb ?? double.NaN, 2);
    }

    [Fact]
    public void HardDriveHealthCountersAreSurfaced()
    {
        var snapshot = new SmartDeviceSnapshot(
            DeviceName: "/dev/sdb",
            ModelName: "ST4000DM004-2CV104",
            Protocol: SmartDeviceProtocol.Ata,
            SmartStatusPassed: false,
            Attributes:
            [
                new SmartAttribute(5, "Reallocated_Sector_Ct", 1, 3),
                new SmartAttribute(197, "Current_Pending_Sector", 1, 2),
                new SmartAttribute(198, "Offline_Uncorrectable", 1, 1),
            ]);

        var wear = WearFor(snapshot, drive: "D:");

        Assert.NotNull(wear);
        Assert.Equal(3, wear.ReallocatedSectors);
        Assert.Equal(2, wear.PendingSectors);
        Assert.Equal(1, wear.UncorrectableSectors);
        Assert.False(wear.HealthPassed);
        Assert.Null(wear.WrittenTb); // no write-total attribute reported
    }

    [Fact]
    public void AtaWriteTotalsUseTheUnitsTheAttributeNameStates()
    {
        // 241/246 raw units are vendor-specific; only interpret them when the
        // drivedb name says which units (LBA/sector -> 512 bytes, MiB, GB).
        var sectorName = new SmartDeviceSnapshot(
            DeviceName: "/dev/sdc", ModelName: "Crucial MX500 1TB", Protocol: SmartDeviceProtocol.Ata,
            Attributes: [new SmartAttribute(246, "Cumulative_host_sectors_written", 100, 1_000_000)]);
        var mibName = new SmartDeviceSnapshot(
            DeviceName: "/dev/sdc", ModelName: "Some SSD", Protocol: SmartDeviceProtocol.Ata,
            Attributes: [new SmartAttribute(241, "Host_Writes_32MiB", 100, 1_000)]);
        var gbName = new SmartDeviceSnapshot(
            DeviceName: "/dev/sdc", ModelName: "Some SSD", Protocol: SmartDeviceProtocol.Ata,
            Attributes: [new SmartAttribute(241, "Host_Writes_GB", 100, 2_500)]);
        var unknownName = new SmartDeviceSnapshot(
            DeviceName: "/dev/sdc", ModelName: "Some SSD", Protocol: SmartDeviceProtocol.Ata,
            Attributes: [new SmartAttribute(241, "Host_Writes", 100, 999)]);

        Assert.Equal(0.000512, WearFor(sectorName)!.WrittenTb ?? double.NaN, 6);  // 1,000,000 x 512 B
        Assert.Equal(0.0336, WearFor(mibName)!.WrittenTb ?? double.NaN, 4);       // 1,000 x 32 MiB
        Assert.Equal(2.5, WearFor(gbName)!.WrittenTb ?? double.NaN, 3);           // 2,500 x 1 GB
        Assert.Null(WearFor(unknownName)!.WrittenTb);                             // units unknown: no guess
    }

    // ---------- graceful degradation (spec: SMART never blocks core detection) ----------

    [Fact]
    public void UnreadableSmartDegradesTheWearLineOnly()
    {
        // The adapter's failure shape (messages-only JSON, access denied,
        // timeout): the drive keeps its row, the wear line degrades to
        // "can't read health" - nothing else changes.
        var snapshot = new SmartDeviceSnapshot(
            DeviceName: "/dev/sda",
            ModelName: "ST4000DM004-2CV104",
            Protocol: SmartDeviceProtocol.Ata,
            IsReadable: false,
            ErrorMessage: "Permission denied",
            ExitStatus: 1);

        var wear = WearFor(snapshot);

        Assert.NotNull(wear);
        Assert.False(wear.SmartAvailable);
        Assert.Null(wear.PercentOfRatedEndurance);
        Assert.Null(wear.HealthPassed);
        Assert.Null(wear.WrittenTb);
    }

    [Fact]
    public void WearDataNeverRaisesIncidentsAlone()
    {
        // Wear is context, not an alarm: a healthy tick with wear data fed in
        // must emit no incidents (the ticket's wear thresholds are display
        // colours for the Advanced view, not detection rules).
        var clock = new FakeClock();
        var engine = new DetectionEngine(DetectionConfig.Defaults, clock);
        engine.FeedSmartWear([new SmartWearObservation("C:", new SmartDeviceSnapshot(
            DeviceName: "/dev/sde",
            ModelName: "Samsung SSD 980 PRO 1TB",
            Protocol: SmartDeviceProtocol.Nvme,
            SmartStatusPassed: true,
            EnduranceUsedPercent: 6))]);

        var result = engine.Advance(new ObservationBatch([], [new DriveWriteRate("C:", 1_000)], IsIdle: true));

        Assert.Empty(result.NewIncidents);
        Assert.Empty(result.Alerts);
        var status = Assert.Single(result.DriveStatuses);
        Assert.Equal(DriveState.Healthy, status.State);
        Assert.NotNull(status.Wear);
    }

    [Fact]
    public void CoreDetectionIsUnaffectedWhenSmartIsUnavailable()
    {
        // SMART unreadable (e.g. smartctl missing, drive behind a controller
        // that refuses non-elevated reads): the sustained-idle rule must still
        // fire exactly as if SMART did not exist.
        var clock = new FakeClock();
        var engine = new DetectionEngine(DetectionConfig.Defaults, clock);
        engine.FeedSmartWear([new SmartWearObservation("C:", new SmartDeviceSnapshot(
            DeviceName: "/dev/sda",
            ModelName: "ST2000DM006-2DM164",
            IsReadable: false,
            ErrorMessage: "smartctl not found"))]);

        var drives = new[] { new DriveWriteRate("C:", 2_000_000) }; // above the 1 MB/s threshold
        engine.Advance(new ObservationBatch([], drives, IsIdle: true)); // window starts
        clock.Advance(TimeSpan.FromMinutes(11));
        var result = engine.Advance(new ObservationBatch([], drives, IsIdle: true)); // window exceeded

        var incident = Assert.Single(result.NewIncidents);
        Assert.Equal(IncidentKind.SustainedIdleWrite, incident.Kind);
        var status = Assert.Single(result.DriveStatuses);
        Assert.Equal(DriveState.WritingTooMuch, status.State);
        Assert.NotNull(status.Wear);
        Assert.False(status.Wear.SmartAvailable); // wear line degrades, detection intact
    }

    // ---------- smart_support state rides the wear info (ticket #12) ----------

    [Fact]
    public void SmartSwitchedOffRidesTheWearInfoAsItsOwnState()
    {
        // Ticket #12: a drive with SMART switched off at the drive level is
        // unreadable AND says so in the report; both facts ride the wear info
        // so the copy seams can tell it apart from a genuine read failure.
        var snapshot = new SmartDeviceSnapshot(
            DeviceName: "/dev/sdb",
            ModelName: "ST4000DM004-2CV104",
            Protocol: SmartDeviceProtocol.Ata,
            IsReadable: false,
            ErrorMessage: "Smartctl is unable to read SMART data: SMART is disabled on this drive.",
            ExitStatus: 2,
            SmartSupport: SmartSupportState.Disabled);

        var wear = WearFor(snapshot);

        Assert.NotNull(wear);
        Assert.False(wear.SmartAvailable);
        Assert.Equal(SmartSupportState.Disabled, wear.SmartSupport);
    }

    [Fact]
    public void EnabledSupportCarriesThroughToTheWearInfo()
    {
        // The healthy shape: support enabled, report readable - the state
        // rides along untouched (the copy seams only branch on it when the
        // read failed).
        var snapshot = new SmartDeviceSnapshot(
            DeviceName: "/dev/sdc",
            ModelName: "Samsung SSD 860 EVO 500GB",
            Protocol: SmartDeviceProtocol.Ata,
            SmartStatusPassed: true,
            SmartSupport: SmartSupportState.Enabled);

        var wear = WearFor(snapshot);

        Assert.NotNull(wear);
        Assert.True(wear.SmartAvailable);
        Assert.Equal(SmartSupportState.Enabled, wear.SmartSupport);
    }

    [Fact]
    public void TheDevicesIdentityRidesTheWearInfoForTheEnableAction()
    {
        // Ticket #12's refinement: the switched-off notice pairs with the
        // Enable action, and that action addresses the device - so the
        // device name AND scan-open's type hint ride the wear info to the
        // views (both views build their button's request from them).
        var snapshot = new SmartDeviceSnapshot(
            DeviceName: "/dev/sdb",
            ModelName: "ST4000DM004-2CV104",
            Protocol: SmartDeviceProtocol.Ata,
            IsReadable: false,
            ErrorMessage: "Smartctl is unable to read SMART data: SMART is disabled on this drive.",
            ExitStatus: 2,
            SmartSupport: SmartSupportState.Disabled,
            TypeHint: "sat");

        var wear = WearFor(snapshot);

        Assert.NotNull(wear);
        Assert.Equal("/dev/sdb", wear.DeviceName);
        Assert.Equal("sat", wear.TypeHint);
    }

    [Fact]
    public void TheTypeHintStaysNullWhenScanOpenReportedNone()
    {
        // The common shape: scan-open reported no -d hint for the device -
        // the enable action then runs without one (smartctl auto-detects).
        var snapshot = new SmartDeviceSnapshot(
            DeviceName: "/dev/sda",
            ModelName: "Samsung SSD 980 PRO 1TB",
            Protocol: SmartDeviceProtocol.Nvme,
            SmartStatusPassed: true);

        var wear = WearFor(snapshot);

        Assert.NotNull(wear);
        Assert.Equal("/dev/sda", wear.DeviceName);
        Assert.Null(wear.TypeHint);
    }

    // ---------- per-device exposure + feed semantics ----------

    [Fact]
    public void UnmappedDeviceWearIsExposedPerDeviceForTheAdvancedView()
    {
        // A device with no lettered volume (recovery-only disk, or a letter the
        // mapping could not resolve) still gets a per-device report - the
        // Advanced view's exposure surface - but no Simple-view row wear.
        var clock = new FakeClock();
        var engine = new DetectionEngine(DetectionConfig.Defaults, clock);
        engine.FeedSmartWear([new SmartWearObservation(null, new SmartDeviceSnapshot(
            DeviceName: "/dev/sde",
            ModelName: "Samsung SSD 990 EVO Plus 2TB",
            Protocol: SmartDeviceProtocol.Nvme,
            SmartStatusPassed: true,
            EnduranceUsedPercent: 0))]);

        var result = engine.Advance(new ObservationBatch([], [new DriveWriteRate("C:", 0)], IsIdle: false));

        Assert.DoesNotContain(result.DriveStatuses, s => s.Wear is not null);
        var report = Assert.Single(engine.DeviceWearReports);
        Assert.Equal("/dev/sde", report.DeviceName);
        Assert.Equal("Samsung SSD 990 EVO Plus 2TB", report.ModelName);
        Assert.Equal(SmartDeviceProtocol.Nvme, report.Protocol);
        Assert.Null(report.Drive); // unmapped: the named-devices section's subject
        Assert.Equal(0, report.Wear.PercentOfRatedEndurance);
        Assert.Equal(clock.Now, report.SampledAt);
    }

    [Fact]
    public void FeedingAgainReplacesTheWearState()
    {
        // Each hourly feed is the whole truth: a device that stops being
        // reported (unplugged, gone from the scan) loses its wear data.
        var clock = new FakeClock();
        var engine = new DetectionEngine(DetectionConfig.Defaults, clock);

        SmartDeviceSnapshot Snap(string device, string model, int used) => new(
            DeviceName: device, ModelName: model, Protocol: SmartDeviceProtocol.Nvme,
            SmartStatusPassed: true, EnduranceUsedPercent: used);

        engine.FeedSmartWear([
            new SmartWearObservation("C:", Snap("/dev/sde", "Drive A", 5)),
            new SmartWearObservation("D:", Snap("/dev/sdf", "Drive B", 10)),
        ]);
        engine.FeedSmartWear([new SmartWearObservation("C:", Snap("/dev/sde", "Drive A", 7))]);

        var result = engine.Advance(new ObservationBatch(
            [], [new DriveWriteRate("C:", 0), new DriveWriteRate("D:", 0)], IsIdle: false));

        Assert.Equal(7, result.DriveStatuses.Single(s => s.Drive == "C:").Wear!.PercentOfRatedEndurance);
        Assert.Null(result.DriveStatuses.Single(s => s.Drive == "D:").Wear);
        var report = Assert.Single(engine.DeviceWearReports);
        Assert.Equal("C:", report.Drive); // the surviving report keeps its mapping
    }
}
