using System.Globalization;
using SsdWatchdog.Detection;
using SsdWatchdog.Smart;

namespace SsdWatchdog.Tests;

/// <summary>
/// Copy/formatting tests for the Advanced view (ticket #8), at the copy seam -
/// the same convention as SimpleViewCopyTests/WearCopyTests: pure module, no
/// WPF, no I/O. The Advanced view serves power users, so technical figures
/// (TBW, GB/day) are allowed here - the no-jargon rules stay on the Simple
/// view's copy only.
/// </summary>
public class AdvancedViewCopyTests
{
    // ---------- wear ring classification (prototype wearClass: >=40 red, >=20 amber, else blue) ----------

    [Theory]
    [InlineData(0.0, WearRingClass.Low)]
    [InlineData(6.0, WearRingClass.Low)]
    [InlineData(19.9, WearRingClass.Low)]
    [InlineData(20.0, WearRingClass.Mid)]
    [InlineData(39.9, WearRingClass.Mid)]
    [InlineData(40.0, WearRingClass.High)]
    [InlineData(100.0, WearRingClass.High)]
    public void WearRingClassUsesThePrototypesThresholds(double percent, WearRingClass expected) =>
        Assert.Equal(expected, AdvancedViewCopy.ClassifyWearRing(percent));

    [Theory]
    [InlineData(-5.0, 0.0)]    // below zero clamps to an empty ring
    [InlineData(250.0, 1.0)]   // NVMe percentage_used can exceed 100: ring fills, never overflows
    [InlineData(37.5, 0.375)]
    public void RingFillFractionClampsToZeroOne(double percent, double expected) =>
        Assert.Equal(expected, AdvancedViewCopy.RingFillFraction(percent), precision: 10);

    // ---------- wear percent figure (the prototype's ring numeral: one decimal) ----------

    [Theory]
    [InlineData(6.0, "6.0")]
    [InlineData(12.34, "12.3")]
    [InlineData(99.94, "99.9")]
    [InlineData(0.0, "0.0")]
    public void WearPercentShowsOneDecimal(double percent, string expected) =>
        Assert.Equal(expected, AdvancedViewCopy.FormatWearPercent(percent));

    // ---------- TB/day trend (A1 drive-card trend mark) ----------

    [Fact]
    public void TrendNeedsAtLeastTwoCompleteDays()
    {
        Assert.Equal(TrendMark.None, AdvancedViewCopy.EvaluateTrend([]));
        Assert.Equal(TrendMark.None, AdvancedViewCopy.EvaluateTrend([1.5]));
    }

    [Theory]
    [InlineData(1.0, 2.0, TrendMark.Accelerating)]  // latest > 1.25x the prior average
    [InlineData(1.0, 1.24, TrendMark.Steady)]       // just below the bar
    [InlineData(1.0, 1.25, TrendMark.Steady)]       // exactly 1.25x is NOT accelerating (strictly greater)
    [InlineData(2.0, 1.0, TrendMark.Steady)]        // cooling off is steady, not a second mark
    [InlineData(0.0, 0.0, TrendMark.Steady)]        // no writing at all: steady
    [InlineData(0.0, 0.5, TrendMark.Accelerating)]  // from nothing to something: accelerating
    public void TrendComparesTheLatestCompleteDayAgainstThePriorAverage(double priorDay, double latestDay, TrendMark expected)
    {
        // Two days: [prior, latest] - the latest is the most recent complete day.
        Assert.Equal(expected, AdvancedViewCopy.EvaluateTrend([priorDay, latestDay]));
    }

    [Fact]
    public void TrendUsesEveryPriorDayAsTheBaseline()
    {
        // Baseline = average of ALL days before the latest: [1,1,1] -> baseline 1.
        Assert.Equal(TrendMark.Steady, AdvancedViewCopy.EvaluateTrend([1.0, 1.0, 1.0, 1.2]));
        // [1,1,1] -> baseline 1, latest 1.3 -> accelerating (> 1.25x).
        Assert.Equal(TrendMark.Accelerating, AdvancedViewCopy.EvaluateTrend([1.0, 1.0, 1.0, 1.3]));
    }

    [Theory]
    [InlineData(TrendMark.Accelerating, "▲ accelerating")]
    [InlineData(TrendMark.Steady, "— steady")]
    [InlineData(TrendMark.None, "")]
    public void TrendTextFollowsThePrototypeVocabulary(TrendMark mark, string expected) =>
        Assert.Equal(expected, AdvancedViewCopy.TrendText(mark));

    [Theory]
    [InlineData(1.8, "1.8", "TB/day now")]
    [InlineData(0.018, "18", "GB/day now")]    // below 0.1 TB: the honest unit is GB
    [InlineData(0.0, "0", "GB/day now")]
    public void TbPerDayNowSwitchesToTheHonestUnit(double tbPerDay, string value, string unit)
    {
        var (actualValue, actualUnit) = AdvancedViewCopy.TbPerDayNow(tbPerDay);
        Assert.Equal(value, actualValue);
        Assert.Equal(unit, actualUnit);
    }

    // ---------- sparkline geometry (A1 drive-card 7-day spark; prototype spark()) ----------

    [Fact]
    public void SparklineNeedsAtLeastTwoPoints()
    {
        Assert.Empty(AdvancedViewCopy.SparklinePoints([], 70, 20));
        Assert.Empty(AdvancedViewCopy.SparklinePoints([3.0], 70, 20));
    }

    [Fact]
    public void SparklineMapsValuesIntoTheBoxMinMaxNormalised()
    {
        // Prototype mapping: x = i/(n-1)*w, y = h-2 - ((v-min)/(max-min))*(h-4).
        var points = AdvancedViewCopy.SparklinePoints([0.0, 0.5, 1.0], 70, 20);

        Assert.Equal(3, points.Count);
        Assert.Equal((0.0, 18.0), points[0]);   // min -> bottom (y = h-2)
        Assert.Equal((35.0, 10.0), points[1]);  // mid -> middle
        Assert.Equal((70.0, 2.0), points[2]);   // max -> top (y = h-2-(h-4) = 2)
    }

    [Fact]
    public void SparklineFlatSeriesSitsAtTheBottom()
    {
        // The prototype's (max-min)||1 guard: a flat series does not divide by zero.
        var points = AdvancedViewCopy.SparklinePoints([2.0, 2.0, 2.0], 64, 18);

        Assert.All(points, p => Assert.Equal(16.0, p.Y)); // h-2 = 16
        Assert.Equal(64.0, points[^1].X);
    }

    [Fact]
    public void SparklinePendingNoteIsTheHonestEmptyState() =>
        // Hand-check round 1: a drive without two complete days of history must
        // not draw a fragment - it says so instead.
        Assert.Equal(
            "No sparkline yet - it needs two full days of history.",
            AdvancedViewCopy.SparklinePendingNote);

    // ---------- drive-card figures (TBW path, HDD fallback, facts) ----------

    [Theory]
    [InlineData(352.7, "352.7 TB")]
    [InlineData(1.0, "1.0 TB")]
    [InlineData(0.35, "350 GB")]
    public void WrittenTotalSwitchesToGbBelowOneTb(double tb, string expected) =>
        Assert.Equal(expected, AdvancedViewCopy.FormatTbTotal(tb));

    [Theory]
    [InlineData(600.0, "of 600 TB TBW")]
    [InlineData(1.5, "of 1.5 TB TBW")]
    public void TbwSubLabelNamesTheRating(double tbw, string expected) =>
        Assert.Equal(expected, AdvancedViewCopy.TbwSubLabel(tbw));

    [Fact]
    public void TbwFactsLineJoinsWrittenPowerOnAndHealth()
    {
        var wear = SmartFixtures.Wear(percent: 6.0, writtenTb: 35.2, ratedTbwTb: 600, powerOnHours: 12345, healthPassed: true);

        Assert.Equal("35.2 / 600 TB written · 12,345 h power-on · health Passed", AdvancedViewCopy.TbwFactsLine(wear));
    }

    [Fact]
    public void TbwFactsLineFallsBackToThePercentageAndHonestHealth()
    {
        // No written total, no rating: the percentage carries the figure; unknown health says so.
        var wear = SmartFixtures.Wear(percent: 12.3, writtenTb: null, ratedTbwTb: null, powerOnHours: null, healthPassed: null);

        Assert.Equal("12.3% of rated endurance used · health unknown", AdvancedViewCopy.TbwFactsLine(wear));
    }

    [Theory]
    [InlineData(true, "Health: Passed")]
    [InlineData(false, "Health: Failed")]
    [InlineData(null, "Health: unknown")]
    public void HddFallbackFactsLineShowsTheHealthVerdict(bool? healthPassed, string expected)
    {
        var wear = SmartFixtures.Wear(percent: null, writtenTb: 12.0, ratedTbwTb: null, powerOnHours: null, healthPassed: healthPassed);

        Assert.Equal(expected, AdvancedViewCopy.HddFactsLine(wear));
    }

    // ---------- leaderboard figures ----------

    [Theory]
    [InlineData(12_345_678_901.0, "12.3")]
    [InlineData(500_000_000.0, "0.5")]
    [InlineData(0.0, "0.0")]
    public void GbPerDayValueIsOneDecimal(double bytes, string expected) =>
        Assert.Equal(expected, AdvancedViewCopy.FormatGbPerDayValue(bytes));

    [Theory]
    [InlineData(4_100_000.0, "4.1")]
    [InlineData(800_000.0, "0.8")]
    [InlineData(0.0, "0.0")]
    public void MbPerSecondValueIsOneDecimal(double bytesPerSecond, string expected) =>
        Assert.Equal(expected, AdvancedViewCopy.FormatMbPerSecondValue(bytesPerSecond));

    [Theory]
    [InlineData(12.0, 24.0, 0.5)]
    [InlineData(30.0, 10.0, 1.0)]  // clamped: the bar never overflows its track
    [InlineData(5.0, 0.0, 0.0)]    // no writers yet: empty bar, no divide by zero
    public void BarFractionScalesAgainstTheTopWriter(double gbPerDay, double maxGbPerDay, double expected) =>
        Assert.Equal(expected, AdvancedViewCopy.BarFraction(gbPerDay, maxGbPerDay), precision: 10);

    [Theory]
    [InlineData(0.0, 1.0)]     // no writers: the documented floor carries the scale
    [InlineData(0.04, 1.0)]    // top writer rounds to 0.0 GB/day: the floor keeps the bar honest
    [InlineData(1.0, 1.0)]
    [InlineData(12.34, 12.34)] // a meaningful top writer IS the scale
    public void LeaderboardScaleFloorsAtOneGbPerDay(double maxGbPerDay, double expected) =>
        Assert.Equal(expected, AdvancedViewCopy.LeaderboardScaleGbPerDay(maxGbPerDay), precision: 10);

    [Theory]
    [InlineData(1.0, "Each bar is that writer's share of 1 GB/day.")]
    [InlineData(12.34, "Each bar is that writer's share of 12.3 GB/day.")]
    public void LeaderboardBarScaleNoteDocumentsTheMaximum(double scaleGbPerDay, string expected) =>
        Assert.Equal(expected, AdvancedViewCopy.LeaderboardBarScaleNote(scaleGbPerDay));

    // ---------- incident timeline vocabulary ----------

    [Theory]
    [InlineData(IncidentKind.SignatureMatch, "Signature")]
    [InlineData(IncidentKind.SustainedIdleWrite, "Anomaly")]
    [InlineData(IncidentKind.DailyBudgetExceeded, "Anomaly")]
    public void IncidentKindChipUsesThePrototypeVocabulary(IncidentKind kind, string expected) =>
        Assert.Equal(expected, AdvancedViewCopy.IncidentKindText(kind));

    [Theory]
    [InlineData(IncidentSeverity.KnownProblem, true, "Active")]    // open + red: Active
    [InlineData(IncidentSeverity.Attention, true, "Watch")]        // open + amber: Watch
    [InlineData(IncidentSeverity.KnownProblem, false, "Resolved")] // dismissed: Resolved (green)
    [InlineData(IncidentSeverity.Attention, false, "Resolved")]
    public void IncidentSeverityWordTracksTheLifecycle(IncidentSeverity severity, bool isOpen, string expected) =>
        Assert.Equal(expected, AdvancedViewCopy.IncidentSeverityWord(severity, isOpen));

    [Fact]
    public void IncidentTitlesNameTheSubjectPerKind()
    {
        var sustained = SmartFixtures.Episode(IncidentKind.SustainedIdleWrite, subject: "C:", drive: "C:", topWriter: "NVDisplay.Container");
        Assert.Equal("Sustained idle writes on C:", AdvancedViewCopy.IncidentTitle(sustained, softwareNote: null));

        var noDrive = SmartFixtures.Episode(IncidentKind.SustainedIdleWrite, subject: "C:", drive: null, topWriter: "Unknown");
        Assert.Equal("Sustained idle writes on an unknown drive", AdvancedViewCopy.IncidentTitle(noDrive, softwareNote: null));

        var budget = SmartFixtures.Episode(IncidentKind.DailyBudgetExceeded, subject: "chrome", drive: null, topWriter: "chrome");
        Assert.Equal("chrome exceeded its daily write budget", AdvancedViewCopy.IncidentTitle(budget, softwareNote: null));

        var signature = SmartFixtures.Episode(IncidentKind.SignatureMatch, subject: "NVDisplay.Container", drive: "C:", topWriter: "NVDisplay.Container");
        Assert.Equal(
            "NVDisplay.Container - known NVIDIA graphics driver bug",
            AdvancedViewCopy.IncidentTitle(signature, softwareNote: "known NVIDIA graphics driver bug"));
        Assert.Equal(
            "NVDisplay.Container - signature match",
            AdvancedViewCopy.IncidentTitle(signature, softwareNote: null));
    }

    [Fact]
    public void IncidentBodyNamesTheBiggestWriterAndDrive()
    {
        var sustained = SmartFixtures.Episode(IncidentKind.SustainedIdleWrite, subject: "C:", drive: "C:", topWriter: "NVDisplay.Container");
        Assert.Equal("Biggest writer: NVDisplay.Container · on drive C:", AdvancedViewCopy.IncidentBody(sustained));

        var unknown = SmartFixtures.Episode(IncidentKind.SustainedIdleWrite, subject: "C:", drive: null, topWriter: DetectionEngine.UnknownWriter);
        Assert.Equal("Biggest writer: unknown", AdvancedViewCopy.IncidentBody(unknown));

        var budget = SmartFixtures.Episode(IncidentKind.DailyBudgetExceeded, subject: "chrome", drive: null, topWriter: "chrome");
        Assert.Equal("Rolling 24-hour total crossed the per-process budget.", AdvancedViewCopy.IncidentBody(budget));
    }

    [Fact]
    public void LifecycleLineShowsOpenedLastSeenAndDismissedMarks()
    {
        static string Fmt(DateTimeOffset t) => t.ToString("HH:mm", CultureInfo.InvariantCulture);

        var opened = new DateTimeOffset(2026, 12, 9, 14, 32, 0, TimeSpan.Zero);
        var seen = opened.AddMinutes(6);
        var dismissed = opened.AddMinutes(20);

        var openOnly = SmartFixtures.Episode(IncidentKind.SustainedIdleWrite, subject: "C:", drive: "C:", topWriter: "x",
            openedUtc: opened, notifiedUtc: opened, lastSeenUtc: null, dismissedUtc: null);
        Assert.Equal("Opened 14:32", AdvancedViewCopy.IncidentLifecycleLine(openOnly, Fmt));

        var reFired = openOnly with { LastSeenUtc = seen };
        Assert.Equal("Opened 14:32 · last seen 14:38", AdvancedViewCopy.IncidentLifecycleLine(reFired, Fmt));

        var dismissedEpisode = reFired with { DismissedUtc = dismissed };
        Assert.Equal("Opened 14:32 · last seen 14:38 · dismissed 14:52", AdvancedViewCopy.IncidentLifecycleLine(dismissedEpisode, Fmt));

        var dismissedWithoutReFire = openOnly with { DismissedUtc = dismissed };
        Assert.Equal("Opened 14:32 · dismissed 14:52", AdvancedViewCopy.IncidentLifecycleLine(dismissedWithoutReFire, Fmt));
    }

    [Fact]
    public void TimelineTimesAreRenderedInLocalTime()
    {
        var utc = new DateTimeOffset(2026, 12, 9, 14, 32, 0, TimeSpan.Zero);

        // The documented behaviour: UTC in, local time out, "MMM d, HH:mm".
        Assert.Equal(utc.ToLocalTime().ToString("MMM d, HH:mm", CultureInfo.InvariantCulture), AdvancedViewCopy.FormatTimelineTime(utc));
    }

    // ---------- budget-incident attribution detail (ticket #25) ----------

    [Theory]
    [InlineData(1_000_000_000, "1.0 GB")]   // the boundary belongs to GB
    [InlineData(11_800_000_000, "11.8 GB")]
    [InlineData(520_000_000, "520.0 MB")]
    [InlineData(500_000, "0.5 MB")]
    public void AttributionBytesSwitchUnitsHonestly(long bytes, string expected) =>
        Assert.Equal(expected, AdvancedViewCopy.FormatAttributionBytes(bytes));

    [Fact]
    public void BudgetVolumeDetailNamesTheTopVolumes()
    {
        var attribution = new ProcessAttribution(
            "chrome",
            [new VolumeTotal("E:", 11_800_000_000), new VolumeTotal("C:", 2_400_000_000)],
            []);

        Assert.Equal(
            "Top volumes: E: 11.8 GB, C: 2.4 GB",
            AdvancedViewCopy.BudgetVolumeDetail(attribution));
    }

    [Fact]
    public void BudgetVolumeDetailCutsToTheTopThree()
    {
        // The timeline row stays compact: the top three volumes; the engine's
        // projection carries the full lists (the per-writer drill-down is #26's).
        var attribution = new ProcessAttribution(
            "chrome",
            [
                new VolumeTotal("E:", 11_800_000_000),
                new VolumeTotal("C:", 2_400_000_000),
                new VolumeTotal("D:", 1_100_000_000),
                new VolumeTotal("F:", 500_000_000), // fourth: cut
            ],
            []);

        Assert.Equal(
            "Top volumes: E: 11.8 GB, C: 2.4 GB, D: 1.1 GB",
            AdvancedViewCopy.BudgetVolumeDetail(attribution));
    }

    [Fact]
    public void BudgetFileDetailNamesTheTopFiles()
    {
        var attribution = new ProcessAttribution(
            "chrome",
            [],
            [
                new FileTotal(@"C:\Users\tonyc\AppData\driver.log", 8_100_000_000),
                new FileTotal(@"D:\games\pak.dat", 4_100_000_000),
                new FileTotal(@"C:\small.log", 500_000), // MB below the GB boundary
            ]);

        Assert.Equal(
            @"Top files: C:\Users\tonyc\AppData\driver.log 8.1 GB, D:\games\pak.dat 4.1 GB, C:\small.log 0.5 MB",
            AdvancedViewCopy.BudgetFileDetail(attribution));
    }

    [Fact]
    public void AttributionDetailFallsBackToNullWithoutData()
    {
        // No data (deep scan off, or nothing in the window): the detail
        // functions return null and the row keeps today's copy - the
        // no-data case falls back cleanly.
        Assert.Null(AdvancedViewCopy.BudgetVolumeDetail(null));
        Assert.Null(AdvancedViewCopy.BudgetFileDetail(null));

        var empty = new ProcessAttribution("chrome", [], []);
        Assert.Null(AdvancedViewCopy.BudgetVolumeDetail(empty));
        Assert.Null(AdvancedViewCopy.BudgetFileDetail(empty));
    }

    [Fact]
    public void AttributionDetailRendersAnUnknownDriveHonestly()
    {
        // A path with no drive-letter root: attribution degrades to UNKNOWN,
        // never to a wrong drive (the rollup row's contract).
        var attribution = new ProcessAttribution(
            "chrome",
            [new VolumeTotal(null, 400_000_000)],
            []);

        Assert.Equal("Top volumes: unknown 400.0 MB", AdvancedViewCopy.BudgetVolumeDetail(attribution));
    }

    // ---------- exposure panel ----------

    [Theory]
    [InlineData(true, "AFFECTED")]   // vendor-confirmed: red
    [InlineData(false, "WATCH")]     // report-based: amber
    public void ExposureStateWordSplitsConfirmedFromReported(bool vendorConfirmed, string expected) =>
        Assert.Equal(expected, AdvancedViewCopy.ExposureStateWord(vendorConfirmed));

    // ---------- Self-footprint panel ----------

    [Theory]
    [InlineData(5_200_000_000.0, "5.2", "GB today")]
    [InlineData(1_000_000_000.0, "1.0", "GB today")] // the boundary belongs to GB
    [InlineData(5_200_000.0, "5.2", "MB today")]
    [InlineData(500_000.0, "0.5", "MB today")]
    [InlineData(0.0, "0.0", "MB today")]
    public void FootprintTodaySwitchesUnitsHonestly(double bytes, string value, string unit)
    {
        // Issue #8 follow-up: the figure is a TODAY TOTAL, not a rate - the
        // unit says "today", never "/day" (the old "MB/day" read like a rate).
        Assert.Equal(value, AdvancedViewCopy.FootprintTodayValue(bytes));
        Assert.Equal(unit, AdvancedViewCopy.FootprintTodayUnit(bytes));
        Assert.DoesNotContain("/", unit, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(46_000_000_000.0, 38, "46.0", "GB / 38 days")]
    [InlineData(46_000_000_000.0, 1, "46.0", "GB / 1 day")]   // singular
    [InlineData(520_000_000.0, 3, "520.0", "MB / 3 days")]
    public void FootprintTotalCarriesTheDayCount(double totalBytes, int days, string value, string unit)
    {
        Assert.Equal(value, AdvancedViewCopy.FootprintTotalValue(totalBytes));
        Assert.Equal(unit, AdvancedViewCopy.FootprintTotalUnit(totalBytes, days));
    }

    [Fact]
    public void SelfFootprintNoteIsTheDogfoodingClaim() =>
        Assert.Equal("Measured with the same counters SSD Watchdog watches.", AdvancedViewCopy.SelfFootprintNote);

    // ---------- unreadable-drive note selection (ticket #12) ----------

    [Fact]
    public void ADriveWhoseSmartIsSwitchedOffGetsTheSwitchedOffNote()
    {
        // Ticket #12: enabled=false with no health data is a stable drive-level
        // state, not a read failure. Ticket #12's refinement: the note is the
        // user's own words and NOTHING else - the way back is the [Enable]
        // button beside it (WearCopy.EnableButtonLabel), not guidance text.
        string note = AdvancedViewCopy.WearUnavailableNoteFor(
            SmartFixtures.Wear(null, null, null, null, null, smartAvailable: false, smartSupport: SmartSupportState.Disabled));
        Assert.Equal("SMART is switched off on this drive", note);
        Assert.Equal(AdvancedViewCopy.SmartDisabledNote, note);
        Assert.DoesNotContain("smartctl", note, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("vendor", note, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("elevated", note, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void AGenuineReadFailureKeepsTheGenericNote()
    {
        // Unknown, enabled-but-failed and unsupported drives all keep the
        // existing generic read-failure copy - the switched-off note is only
        // for the drive-level state the report actually stated.
        foreach (SmartSupportState support in new[]
            { SmartSupportState.Unknown, SmartSupportState.Enabled, SmartSupportState.Unsupported })
        {
            string note = AdvancedViewCopy.WearUnavailableNoteFor(
                SmartFixtures.Wear(null, null, null, null, null, smartAvailable: false, smartSupport: support));
            Assert.Equal(AdvancedViewCopy.WearUnavailableNote, note);
        }
    }

    // ---------- Deep-scan control + writer drill-down (ticket #26) ----------

    [Fact]
    public void DeepScanControlStringsAreGlossarySafe()
    {
        // The ticket's jargon rule: the glossary's avoid-list (ETW mode, full
        // scan, trace mode) never appears in the UI, and the internal machinery
        // words (collector, session, provider, elevation) stay out of user copy -
        // the user's words are "admin rights" / "admin prompt".
        string[] strings =
        [
            AdvancedViewCopy.DeepScanHeading,
            AdvancedViewCopy.DeepScanOffDisclosure,
            AdvancedViewCopy.DeepScanOnStatus,
            AdvancedViewCopy.DeepScanOnNotRunningStatus,
            AdvancedViewCopy.DeepScanAwaitingPromptStatus,
            AdvancedViewCopy.DeepScanTurningOffStatus,
            AdvancedViewCopy.DeepScanBusyFallbackStatus,
            AdvancedViewCopy.DeepScanCancelledStatus,
            AdvancedViewCopy.DeepScanFailedStatus,
            AdvancedViewCopy.DeepScanDisableFailedStatus,
            AdvancedViewCopy.ChipAttributionDegraded,
            AdvancedViewCopy.ChipAttributionDegradedUiaName,
            AdvancedViewCopy.BestEffortNote,
            AdvancedViewCopy.BestEffortNoteDegraded,
            AdvancedViewCopy.DrillDownWindowNote,
            AdvancedViewCopy.DrillDownVolumesHeading,
            AdvancedViewCopy.DrillDownFilesHeading,
            AdvancedViewCopy.DrillDownEnableHint,
            AdvancedViewCopy.DrillDownRowHelpText,
            AdvancedViewCopy.DrillDownTitle("chrome"),
            AdvancedViewCopy.DrillDownNoDataNote("chrome"),
            AdvancedViewCopy.DrillDownFilesShownNote(10, 200),
        ];

        foreach (string text in strings)
        {
            Assert.DoesNotContain("ETW", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("kernel", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("trace", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("full scan", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("collector", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("session", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("provider", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("elevat", text, StringComparison.OrdinalIgnoreCase); // elevation jargon
            Assert.DoesNotContain("PID", text, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void DeepScanDisclosureNamesTheAdminPromptAndTheSignInTask()
    {
        // User stories 2 + 3: the Enable flow discloses what Windows will do -
        // one admin prompt, one per-user sign-in task - so the user consents
        // with full knowledge, and that it is reversible.
        Assert.Contains("admin rights", AdvancedViewCopy.DeepScanOffDisclosure, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("sign-in", AdvancedViewCopy.DeepScanOffDisclosure, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("turn it off", AdvancedViewCopy.DeepScanOffDisclosure, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("Deep scan", AdvancedViewCopy.DeepScanHeading);
    }

    [Fact]
    public void DeepScanCancelledFlowSaysPlainlyThatElevationIsRequired()
    {
        // User story 4: a declined prompt leaves Deep scan plainly unavailable
        // (the rate tier unaffected) and the UI says plainly that attribution
        // needs elevation - never a retry, never a weaker source.
        Assert.Contains("admin rights", AdvancedViewCopy.DeepScanCancelledStatus, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("cancelled", AdvancedViewCopy.DeepScanCancelledStatus, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("not be retried", AdvancedViewCopy.DeepScanCancelledStatus, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void BestEffortNoteSwitchesOnTheLossSignal()
    {
        // User stories 12 + 13: the standing note says the figures are
        // approximate by nature; the degraded variant says events are ACTUALLY
        // being lost right now (the loss signal drives it).
        Assert.Equal(AdvancedViewCopy.BestEffortNote, AdvancedViewCopy.BestEffortNoteFor(false));
        Assert.Equal(AdvancedViewCopy.BestEffortNoteDegraded, AdvancedViewCopy.BestEffortNoteFor(true));
        Assert.NotEqual(AdvancedViewCopy.BestEffortNote, AdvancedViewCopy.BestEffortNoteDegraded);
        Assert.Contains("best-effort", AdvancedViewCopy.BestEffortNote, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void DegradedChipHasItsOwnVocabulary()
    {
        // The degraded state is DISTINCT from the standing note (a chip, not
        // just a longer sentence) and says what is happening.
        Assert.Equal("Attribution degraded", AdvancedViewCopy.ChipAttributionDegraded);
        Assert.Contains("not being recorded", AdvancedViewCopy.ChipAttributionDegradedUiaName, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void DrillDownTitleNamesTheWriterItWasClickedOn()
    {
        // User story 9: the panel is the clicked writer's - the title carries
        // the row's own name (the PDH instance form, as shown in the list).
        Assert.Equal("Where chrome's writes land", AdvancedViewCopy.DrillDownTitle("chrome"));
        Assert.Equal("Where msedge#23's writes land", AdvancedViewCopy.DrillDownTitle("msedge#23"));
    }

    [Fact]
    public void DrillDownVolumesTextCarriesTheWholeListInLeaderboardUnits()
    {
        // User stories 10 + the ticket's drill-down: the SAME units as the
        // leaderboard's file figures (GB above 1 GB, MB below - the existing
        // attribution formatter), the whole volume list (the timeline's top-3
        // cut is the timeline's, not the drill-down's).
        var volumes = new List<VolumeTotal>
        {
            new("E:", 11_800_000_000),
            new("C:", 2_400_000_000),
            new("D:", 520_000_000),
        };

        Assert.Equal("E: 11.8 GB, C: 2.4 GB, D: 520.0 MB", AdvancedViewCopy.DrillDownVolumesText(volumes));
        Assert.Null(AdvancedViewCopy.DrillDownVolumesText([]));
    }

    [Fact]
    public void DrillDownVolumesTextRendersAnUnknownDriveHonestly()
    {
        // The rollup row's contract, same as the timeline detail: a path with
        // no drive-letter root degrades to "unknown", never to a wrong drive.
        Assert.Equal(
            "unknown 400.0 MB",
            AdvancedViewCopy.DrillDownVolumesText([new VolumeTotal(null, 400_000_000)]));
    }

    [Fact]
    public void DrillDownFilesShownNoteStatesTheCapHonestly()
    {
        // The per-process file list can run to the aggregator's cap (~200);
        // the panel shows a top cut and SAYS so - never a silent drop.
        Assert.Equal("Showing the top 10 of 200 files.", AdvancedViewCopy.DrillDownFilesShownNote(10, 200));
        Assert.Equal(10, AdvancedViewCopy.DrillDownMaxFiles);
    }

    [Fact]
    public void DrillDownNoDataNoteNamesTheWriterAndTheWindow()
    {
        // The honest empty state: no in-window detail for THIS writer. The
        // enable hint is a separate string (shown only while Deep scan is off).
        Assert.Equal("No file detail for chrome#23 in the last 24 hours.", AdvancedViewCopy.DrillDownNoDataNote("chrome#23"));
        Assert.Contains("Deep scan", AdvancedViewCopy.DrillDownEnableHint, StringComparison.Ordinal);
    }
}

/// <summary>
/// Fixtures for the Advanced-view copy tests: engine-seam records built the
/// same way the app builds them (plain data, no engine internals).
/// </summary>
internal static class SmartFixtures
{
    public static WearInfo Wear(
        double? percent,
        double? writtenTb,
        double? ratedTbwTb,
        long? powerOnHours,
        bool? healthPassed,
        bool smartAvailable = true,
        SmartSupportState smartSupport = SmartSupportState.Unknown) => new(
        SmartAvailable: smartAvailable,
        Source: percent is null ? WearSource.None : WearSource.CuratedEndurance,
        PercentOfRatedEndurance: percent,
        WrittenTb: writtenTb,
        RatedTbwTb: ratedTbwTb,
        HealthPassed: healthPassed,
        PowerOnHours: powerOnHours,
        TemperatureC: null,
        ReallocatedSectors: 0,
        PendingSectors: 0,
        UncorrectableSectors: 0,
        SpareAvailablePercent: null,
        ModelName: "TestModel",
        SmartSupport: smartSupport);

    public static IncidentEpisode Episode(
        IncidentKind kind,
        string subject,
        string? drive,
        string topWriter,
        DateTimeOffset? openedUtc = null,
        DateTimeOffset? notifiedUtc = null,
        DateTimeOffset? lastSeenUtc = null,
        DateTimeOffset? dismissedUtc = null)
    {
        var opened = openedUtc ?? new DateTimeOffset(2026, 12, 9, 14, 32, 0, TimeSpan.Zero);
        return new IncidentEpisode(
            $"test:{subject}",
            kind,
            subject,
            drive,
            topWriter,
            SignatureId: null,
            OpenedUtc: opened,
            NotifiedUtc: notifiedUtc ?? opened,
            LastSeenUtc: lastSeenUtc,
            DismissedUtc: dismissedUtc);
    }
}