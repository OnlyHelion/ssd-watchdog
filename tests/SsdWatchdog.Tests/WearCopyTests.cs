using SsdWatchdog.Smart;

namespace SsdWatchdog.Tests;

/// <summary>
/// Tests for the wear line on Simple view drive rows (ticket 2's copy-seam
/// convention, extended by ticket 5): assert the words a user would read -
/// plain language about rated write life, no jargon ("TBW", "SMART",
/// "endurance", ...), no false alarm when nothing is wrong.
/// </summary>
public class WearCopyTests
{
    private static WearInfo Wear(
        bool smartAvailable = true,
        double? percent = null,
        WearSource source = WearSource.None,
        double? writtenTb = null,
        bool? healthPassed = null,
        SmartSupportState smartSupport = SmartSupportState.Unknown) => new(
            SmartAvailable: smartAvailable,
            Source: source,
            PercentOfRatedEndurance: percent,
            WrittenTb: writtenTb,
            RatedTbwTb: null,
            HealthPassed: healthPassed,
            PowerOnHours: null,
            TemperatureC: null,
            ReallocatedSectors: null,
            PendingSectors: null,
            UncorrectableSectors: null,
            SpareAvailablePercent: null,
            ModelName: "Test Drive",
            SmartSupport: smartSupport);

    [Fact]
    public void UnreadableDriveSaysHealthCannotBeRead()
    {
        string line = Assert.IsType<string>(WearCopy.WearSentence(Wear(smartAvailable: false)));
        Assert.Contains("can't be read", line, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void SmartSwitchedOffSaysSoAndPointsTheWayBack()
    {
        // Ticket #12: when the report says SMART is switched off on the drive
        // itself, the row says so in plain language and points at the two
        // ways back on - an elevated prompt (the one command) or the vendor
        // tool. The generic "can't be read" line stays for genuine failures.
        string line = Assert.IsType<string>(WearCopy.WearSentence(
            Wear(smartAvailable: false, smartSupport: SmartSupportState.Disabled)));
        Assert.Contains("SMART is switched off on this drive", line, StringComparison.Ordinal);
        Assert.Contains("smartctl -s on", line, StringComparison.Ordinal);
        Assert.DoesNotContain("can't be read", line, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void KnownPercentageIsStatedAsRatedWriteLifeUsed()
    {
        string line = Assert.IsType<string>(WearCopy.WearSentence(
            Wear(percent: 6, source: WearSource.CuratedEndurance)));
        Assert.Contains("6%", line, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("rated write life", line, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void TinyPercentageIsPhrasedAsBarelyUsedRatherThanZero()
    {
        string line = Assert.IsType<string>(WearCopy.WearSentence(Wear(percent: 0.4)));
        Assert.Contains("barely", line, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("0%", line, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void PercentageAboveAHundredIsReportedHonestly()
    {
        // NVMe percentage_used may exceed 100 - the sentence stays plain and
        // truthful rather than clamping or hiding it.
        string line = Assert.IsType<string>(WearCopy.WearSentence(
            Wear(percent: 137, source: WearSource.NvmePercentageUsed)));
        Assert.Contains("137%", line, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void RatingUnknownFallsBackToTheWrittenTotal()
    {
        string line = Assert.IsType<string>(WearCopy.WearSentence(Wear(writtenTb: 60.07)));
        Assert.Contains("60.1 TB", line, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("rated write-life figure", line, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void HealthFailIsStatedPlainly()
    {
        string line = Assert.IsType<string>(WearCopy.WearSentence(Wear(healthPassed: false)));
        Assert.Contains("failing", line, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void HealthPassIsStatedPlainly()
    {
        string line = Assert.IsType<string>(WearCopy.WearSentence(Wear(healthPassed: true)));
        Assert.Contains("passed", line, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void NoHonestSentenceMeansNoLine()
    {
        // Health unknown and no totals and no percentage: say nothing rather
        // than invent a fact.
        Assert.Null(WearCopy.WearSentence(Wear()));
    }

    [Fact]
    public void AllWearCopyIsFreeOfJargon()
    {
        // Spec's Simple-view plain-language rule: no "TBW", no "SMART", no
        // jargon - the row must read as plain English to a non-technical user.
        // Ticket #12's one exception: the switched-off line is the user's own
        // wording ("SMART is switched off on this drive") and must name the
        // one command that turns it back on - no jargon beyond the command.
        string[] jargon =
        [
            "TBW", "SMART", "smartctl", "endurance", "Signature", "idle write rate",
            "idle rate", "PDH", "ETW", "anomaly", "anomalies", "threshold", "telemetry",
            "rollup", "incident", "allowlist", "Exposure scan", "budget",
        ];

        string smartDisabledLine = WearCopy.WearSentence(
            Wear(smartAvailable: false, smartSupport: SmartSupportState.Disabled))!;

        string[] allLines =
        [
            WearCopy.WearSentence(Wear(smartAvailable: false))!,
            WearCopy.WearSentence(Wear(percent: 6))!,
            WearCopy.WearSentence(Wear(percent: 0.4))!,
            WearCopy.WearSentence(Wear(percent: 137))!,
            WearCopy.WearSentence(Wear(writtenTb: 60.07))!,
            WearCopy.WearSentence(Wear(healthPassed: false))!,
            WearCopy.WearSentence(Wear(healthPassed: true))!,
            smartDisabledLine,
        ];

        foreach (var line in allLines)
        {
            foreach (var term in jargon)
            {
                if (line == smartDisabledLine && term is "SMART" or "smartctl")
                {
                    continue; // ticket #12: the drive's state and the one command are the words required
                }

                Assert.DoesNotContain(term, line, StringComparison.OrdinalIgnoreCase);
            }
        }
    }
}