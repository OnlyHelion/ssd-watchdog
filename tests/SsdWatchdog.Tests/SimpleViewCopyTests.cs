using SsdWatchdog.Detection;

namespace SsdWatchdog.Tests;

/// <summary>
/// Tests for the Simple view + toast copy (ticket 2's copy-seam convention,
/// extended by ticket 3): assert the words a user would read - plain language,
/// no jargon, no false alarm when nothing is wrong.
/// </summary>
public class SimpleViewCopyTests
{
    private static Incident DriveIncident(string topWriter = "chrome.exe") => new(
        Id: "sustained-idle-write:C:",
        Kind: IncidentKind.SustainedIdleWrite,
        Subject: "C:",
        Drive: "C:",
        TopWriterProcess: topWriter,
        StartedAt: DateTimeOffset.UnixEpoch);

    private static Incident BudgetIncident(string process = "backup.exe") => new(
        Id: "daily-budget:backup.exe",
        Kind: IncidentKind.DailyBudgetExceeded,
        Subject: process,
        Drive: null,
        TopWriterProcess: process,
        StartedAt: DateTimeOffset.UnixEpoch);

    // ---------- allowlisted writers (ticket #7): visible without alarm ----------

    [Fact]
    public void AllowlistedNoteIsCalmAndCountsCorrectly()
    {
        Assert.Equal(
            "1 allowlisted writer is writing - no action taken.",
            SimpleViewCopy.AllowlistedWritersNote(1));
        Assert.Equal(
            "3 allowlisted writers are writing - no action taken.",
            SimpleViewCopy.AllowlistedWritersNote(3));
    }

    // ---------- verdicts ----------

    [Fact]
    public void AllClearVerdictIsCalmAndSaysTheAppIsWatching()
    {
        Assert.StartsWith("All clear", SimpleViewCopy.AllClearVerdict);
        Assert.Contains("watching your drives", SimpleViewCopy.AllClearVerdict, StringComparison.OrdinalIgnoreCase);

        string[] alarmWords = ["wrong", "warning", "danger", "error", "problem", "alert", "urgent"];
        foreach (var word in alarmWords)
        {
            Assert.DoesNotContain(word, SimpleViewCopy.AllClearVerdict, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void ProblemVerdictNamesTheAffectedDrive()
    {
        Assert.Equal(
            "Something is writing a lot to your C: drive.",
            SimpleViewCopy.ProblemVerdict(["C:"]));
    }

    [Fact]
    public void ProblemVerdictCountsMultipleDrives()
    {
        Assert.Equal(
            "Something is writing a lot to 2 of your drives.",
            SimpleViewCopy.ProblemVerdict(["C:", "D:"]));
    }

    // ---------- per-drive rows ----------

    [Fact]
    public void StatusWordsAreExactlyTheTicketWords()
    {
        Assert.Equal("Healthy", SimpleViewCopy.StatusHealthy);
        Assert.Equal("Writing too much", SimpleViewCopy.StatusWritingTooMuch);
    }

    [Fact]
    public void HealthyHeadlineIsReassuringWithoutBeingAFalseAlarm()
    {
        Assert.Contains("Nothing unusual", SimpleViewCopy.HealthyHeadline, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ProblemHeadlineIsPlainAndDirect()
    {
        Assert.Contains("writing", SimpleViewCopy.ProblemHeadline, StringComparison.OrdinalIgnoreCase);
    }

    // ---------- toast copy ----------

    [Fact]
    public void DriveToastNamesTheTopWriterProcess()
    {
        string body = SimpleViewCopy.ToastBody(DriveIncident(), DetectionConfig.Defaults.DailyBudgetBytes);
        Assert.Contains("chrome.exe", body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void DriveToastMentionsTheDrive()
    {
        string headline = SimpleViewCopy.ToastHeadline(DriveIncident());
        Assert.Contains("C:", headline, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void DriveToastWithoutKnownWriterStaysHonest()
    {
        string body = SimpleViewCopy.ToastBody(
            DriveIncident(DetectionEngine.UnknownWriter),
            DetectionConfig.Defaults.DailyBudgetBytes);
        Assert.DoesNotContain("Unknown", body, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("couldn't pin down", body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void BudgetToastNamesTheProcess()
    {
        string headline = SimpleViewCopy.ToastHeadline(BudgetIncident());
        Assert.Contains("backup.exe", headline, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ToastTagIsShortAndStable()
    {
        // Desktop toast tag limit is 16 characters; same incident -> same tag
        // (so a re-shown toast replaces instead of stacking).
        var tag = SimpleViewCopy.ToastTag(DriveIncident());
        Assert.InRange(tag.Length, 1, 16);
        Assert.Equal(tag, SimpleViewCopy.ToastTag(DriveIncident()));
        Assert.NotEqual(tag, SimpleViewCopy.ToastTag(BudgetIncident()));
    }

    // ---------- Self-footprint footer (ticket #6) ----------

    [Fact]
    public void SelfFootprintLineStatesMegabytesInPlainLanguage()
    {
        Assert.Equal(
            "This app has written about 3.4 MB today.",
            SimpleViewCopy.SelfFootprintLine(3_400_000));
    }

    [Fact]
    public void SelfFootprintLineScalesToGigabytesForHeavyDays()
    {
        Assert.Equal(
            "This app has written about 2.5 GB today.",
            SimpleViewCopy.SelfFootprintLine(2_500_000_000));
    }

    [Fact]
    public void SelfFootprintLineStaysHonestBelowOneMegabyte()
    {
        Assert.Equal(
            "This app has written less than 1 MB today.",
            SimpleViewCopy.SelfFootprintLine(500_000));
        Assert.Equal(
            "This app has written less than 1 MB today.",
            SimpleViewCopy.SelfFootprintLine(0));
    }

    // ---------- signature note (code-review finding 10) ----------

    [Fact]
    public void SignatureNoteDiffersByConfidence()
    {
        // The timeline's plain-language note per Signature: vendor-confirmed =
        // "known ... bug", report-based = "reported ... problem" - the same
        // wording distinction as the named-problem card, lowercase for the
        // timeline's "<subject> - <note>" title. The templates live in the
        // copy seam, not the composition root.
        Assert.Equal(
            "known NVIDIA graphics driver bug",
            SimpleViewCopy.SignatureNote(vendorConfirmed: true, "NVIDIA graphics driver"));
        Assert.Equal(
            "reported AMD graphics software problem",
            SimpleViewCopy.SignatureNote(vendorConfirmed: false, "AMD graphics software"));
    }

    // ---------- tray quick status (code-review finding 6) ----------

    [Theory]
    // Priority: known problem > writing too much > early warning > all clear.
    [InlineData(new[] { DriveState.Healthy }, 0, SimpleViewCopy.TrayStatus.AllClear)]
    [InlineData(new[] { DriveState.Healthy, DriveState.Healthy }, 0, SimpleViewCopy.TrayStatus.AllClear)]
    [InlineData(new[] { DriveState.Healthy }, 2, SimpleViewCopy.TrayStatus.EarlyWarning)]
    [InlineData(new[] { DriveState.WritingTooMuch }, 1, SimpleViewCopy.TrayStatus.WritingTooMuch)]
    [InlineData(new[] { DriveState.Healthy, DriveState.WritingTooMuch }, 0, SimpleViewCopy.TrayStatus.WritingTooMuch)]
    [InlineData(new[] { DriveState.KnownProblem }, 3, SimpleViewCopy.TrayStatus.KnownProblem)]
    [InlineData(new[] { DriveState.KnownProblem, DriveState.WritingTooMuch }, 0, SimpleViewCopy.TrayStatus.KnownProblem)]
    public void TrayStatusFollowsThePriority(
        DriveState[] driveStates,
        int exposureCount,
        SimpleViewCopy.TrayStatus expected) =>
        Assert.Equal(expected, SimpleViewCopy.ClassifyTrayStatus(driveStates, exposureCount));

    [Fact]
    public void TrayTooltipIsPlainForEveryStatus()
    {
        Assert.Equal(
            SimpleViewCopy.AllClearVerdict,
            SimpleViewCopy.TrayTooltip(SimpleViewCopy.TrayStatus.AllClear, []));
        Assert.Equal(
            "An early warning about software on your PC.",
            SimpleViewCopy.TrayTooltip(SimpleViewCopy.TrayStatus.EarlyWarning, []));
        // The excessive-writing verdict reuses the tested ProblemVerdict words.
        Assert.Equal(
            "Something is writing a lot to your C: drive.",
            SimpleViewCopy.TrayTooltip(SimpleViewCopy.TrayStatus.WritingTooMuch, ["C:"]));
        Assert.Equal(
            "A known problem is affecting your drives.",
            SimpleViewCopy.TrayTooltip(SimpleViewCopy.TrayStatus.KnownProblem, ["C:"]));
    }

    // ---------- budget problems (ticket #27): drive mention, today's copy, discovery hint ----------

    [Fact]
    public void BudgetProblemDriveLineNamesTheTopDriveInPlainLanguage()
    {
        // The ticket's phrasing precedent: "chrome wrote 14 GB, mostly to E:"
        // - the problem names the top drive, plain language, drive letters OK.
        // The figure is the process's attributed total (GB above 1 GB, MB
        // below, one decimal - the same units the attribution figures use).
        Assert.Equal(
            "chrome wrote 16.0 GB, mostly to E:",
            SimpleViewCopy.BudgetProblemDriveLine("chrome", 16_000_000_000, "E:"));
    }

    [Fact]
    public void BudgetProblemTodayLineFallsToMegabytesBelowAGigabyte()
    {
        Assert.Equal(
            "backup wrote 512.3 MB, mostly to C:",
            SimpleViewCopy.BudgetProblemDriveLine("backup", 512_300_000, "C:"));
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(999_999_999L)]      // just below the boundary: MB
    [InlineData(1_000_000_000L)]    // the boundary belongs to GB
    [InlineData(2_400_000_000L)]
    [InlineData(11_800_000_000L)]
    public void BudgetProblemFiguresNeverDriftFromTheAdvancedFigures(long bytes)
    {
        // The same figure on both surfaces (code-review finding): the Simple
        // view's drive mention and the Advanced view's attribution figures
        // are ONE figure - the shared formatter (the SignatureNote precedent:
        // keeping both surfaces' templates together is what stops them
        // drifting apart; the copies were character-identical by paste).
        Assert.Equal(
            $"chrome wrote {AdvancedViewCopy.FormatAttributionBytes(bytes)}, mostly to E:",
            SimpleViewCopy.BudgetProblemDriveLine("chrome", bytes, "E:"));
    }

    [Fact]
    public void BudgetProblemTodayLineIsThePlainLanguageProblemCopy()
    {
        // Without data: today's copy - the plain-language description of the
        // problem the app already uses (the toast's wording), reusable as the
        // Simple-view row's line. No jargon ("budget" stays out of the words).
        Assert.Equal(
            "chrome has written more than its usual amount today.",
            SimpleViewCopy.BudgetProblemTodayLine("chrome"));
    }

    [Fact]
    public void BudgetProblemTodayLineNeverDriftsFromTheToastWording()
    {
        // The same problem in the same words on both surfaces: one shared
        // template in the copy seam (the SignatureNote precedent - keeping
        // both surfaces' templates together is what stops them drifting).
        Assert.Equal(
            SimpleViewCopy.ToastHeadline(BudgetIncident("chrome")),
            SimpleViewCopy.BudgetProblemTodayLine("chrome"));
    }

    [Fact]
    public void DeepScanDiscoveryHintIsTheTicketOneLiner()
    {
        // The one-line discovery hint (ticket #27, user story 18): "Deep scan"
        // is the feature name (glossary); the hint points at where the files
        // live - the Advanced view. Plain language, no jargon.
        Assert.Equal(
            "Deep scan in the Advanced view shows which files.",
            SimpleViewCopy.DeepScanDiscoveryHint);
    }

    [Fact]
    public void BudgetProblemsPanelHeaderIsPlainLanguage()
    {
        // The residual panel's header (ticket #27): plain language, matching
        // the card's own words ("usual amount"); no jargon ("budget" stays
        // out of the words, like every Simple-view string).
        Assert.Equal("WRITING MORE THAN USUAL", SimpleViewCopy.WritingMoreThanUsualHeader);
    }

    // ---------- plain-language rules over all copy ----------

    [Fact]
    public void AllUserVisibleCopyIsFreeOfJargon()
    {
        // Spec's Simple-view plain-language rule, extended to toast copy.
        string[] jargon =
        [
            "TBW", "Signature", "idle write rate", "idle rate", "SMART", "smartctl",
            "PDH", "ETW", "anomaly", "anomalies", "threshold", "telemetry", "rollup",
            "incident", "allowlist", "Exposure scan", "budget",
        ];

        string[] allCopy =
        [
            SimpleViewPlaceholder.BrandName,
            SimpleViewPlaceholder.BrandTagline,
            SimpleViewPlaceholder.FooterLine,
            SimpleViewCopy.AllClearVerdict,
            SimpleViewCopy.ProblemVerdict(["C:", "D:"]),
            SimpleViewCopy.StatusHealthy,
            SimpleViewCopy.StatusWritingTooMuch,
            SimpleViewCopy.HealthyHeadline,
            SimpleViewCopy.ProblemHeadline,
            SimpleViewCopy.GatheringNote,
            SimpleViewCopy.UnavailableNote,
            SimpleViewCopy.ToastHeadline(DriveIncident()),
            SimpleViewCopy.ToastBody(DriveIncident(), DetectionConfig.Defaults.DailyBudgetBytes),
            SimpleViewCopy.ToastHeadline(BudgetIncident()),
            SimpleViewCopy.ToastBody(BudgetIncident(), DetectionConfig.Defaults.DailyBudgetBytes),
            SimpleViewCopy.SelfFootprintLine(500_000),
            SimpleViewCopy.SelfFootprintLine(3_400_000),
            SimpleViewCopy.SelfFootprintLine(2_500_000_000),
            // DELIBERATE UPDATE (code-review finding 6): the tray's tooltip
            // strings join the jargon sweep - same plain-language rules.
            SimpleViewCopy.TrayTooltip(SimpleViewCopy.TrayStatus.AllClear, []),
            SimpleViewCopy.TrayTooltip(SimpleViewCopy.TrayStatus.EarlyWarning, []),
            SimpleViewCopy.TrayTooltip(SimpleViewCopy.TrayStatus.WritingTooMuch, ["C:", "D:"]),
            SimpleViewCopy.TrayTooltip(SimpleViewCopy.TrayStatus.KnownProblem, ["C:"]),
            // DELIBERATE UPDATE (code-review finding 10): the signature note
            // templates join the sweep too.
            SimpleViewCopy.SignatureNote(vendorConfirmed: true, "NVIDIA graphics driver"),
            SimpleViewCopy.SignatureNote(vendorConfirmed: false, "AMD graphics software"),
            // DELIBERATE UPDATE (ticket #27): the budget-problem strings join
            // the sweep - the plain-language rule holds over the Simple view's
            // new surface too ("budget" itself stays out of the words).
            SimpleViewCopy.BudgetProblemDriveLine("chrome", 16_000_000_000, "E:"),
            SimpleViewCopy.BudgetProblemDriveLine("backup", 512_300_000, "C:"),
            SimpleViewCopy.BudgetProblemTodayLine("chrome"),
            SimpleViewCopy.DeepScanDiscoveryHint,
            SimpleViewCopy.WritingMoreThanUsualHeader,
        ];

        foreach (var line in allCopy)
        {
            foreach (var term in jargon)
            {
                Assert.DoesNotContain(term, line, StringComparison.OrdinalIgnoreCase);
            }
        }
    }
}