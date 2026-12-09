using SsdWatchdog;
using Xunit;

namespace SsdWatchdog.Tests;

/// <summary>
/// Tests for the Simple view's placeholder copy (ticket 2 seam).
///
/// Convention from the spec's Testing Decisions: assert external, user-visible
/// behaviour - the words a user would read - never internal structure. The
/// no-jargon rule is a product rule from the spec's two-tier design, so it is
/// asserted here as data.
/// </summary>
public class SimpleViewPlaceholderTests
{
    private static readonly string[] AllCopy =
    [
        SimpleViewPlaceholder.BrandName,
        SimpleViewPlaceholder.BrandTagline,
        SimpleViewPlaceholder.Verdict,
        SimpleViewPlaceholder.Detail,
        SimpleViewPlaceholder.PerDriveNote,
        SimpleViewPlaceholder.AdvancedNote,
        SimpleViewPlaceholder.FooterLine,
        // Ticket 9 copy: first-run offer + release-check notice.
        SsdWatchdog.Startup.FirstRunCopy.Heading,
        SsdWatchdog.Startup.FirstRunCopy.Question,
        SsdWatchdog.Startup.FirstRunCopy.ToggleLabel,
        SsdWatchdog.Startup.FirstRunCopy.DoneButton,
        SsdWatchdog.Startup.FirstRunCopy.LaterHint,
        SsdWatchdog.Updates.UpdateCopy.AvailableFormat,
        SsdWatchdog.Updates.UpdateCopy.UpToDate,
        SsdWatchdog.Updates.UpdateCopy.ViewReleaseButton,
    ];

    [Fact]
    public void VerdictIsACalmAllClearThatSaysTheAppIsWatching()
    {
        Assert.StartsWith("All clear", SimpleViewPlaceholder.Verdict);
        Assert.Contains("watching your drives", SimpleViewPlaceholder.Verdict, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void VerdictIsNotAFalseAlarm()
    {
        // Calm state: the verdict must not introduce problems that do not exist.
        string[] alarmWords = ["wrong", "warning", "danger", "error", "problem", "alert", "urgent"];
        foreach (var word in alarmWords)
        {
            Assert.DoesNotContain(word, SimpleViewPlaceholder.Verdict, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void CopyIsFreeOfJargon()
    {
        // Spec's Simple-view plain-language rule: no jargon in user-visible copy.
        string[] jargon =
        [
            "TBW", "Signature", "idle write rate", "idle rate", "SMART", "smartctl",
            "PDH", "ETW", "anomaly", "threshold", "telemetry", "rollup", "incident",
            "allowlist", "Exposure scan",
        ];
        foreach (var line in AllCopy)
        {
            foreach (var term in jargon)
            {
                Assert.DoesNotContain(term, line, StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    [Fact]
    public void BrandAndTaglineMatchTheProductVoice()
    {
        Assert.Equal("SSD Watchdog", SimpleViewPlaceholder.BrandName);
        Assert.Contains("writes to your drives", SimpleViewPlaceholder.BrandTagline, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void DetailExplainsWhatHappensWithoutAlarming()
    {
        Assert.Contains("Nothing unusual", SimpleViewPlaceholder.Detail, StringComparison.OrdinalIgnoreCase);
        string[] alarmWords = ["wrong", "warning", "danger", "error", "damage"];
        foreach (var word in alarmWords)
        {
            Assert.DoesNotContain(word, SimpleViewPlaceholder.Detail, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void PerDriveNoteIsHonestAboutBeingAPlaceholder()
    {
        // Placeholder state must not pretend to show real per-drive data.
        Assert.Contains("soon", SimpleViewPlaceholder.PerDriveNote, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void FooterStatesThePrivacyStanceInPlainLanguage()
    {
        Assert.Contains("leaves your PC", SimpleViewPlaceholder.FooterLine, StringComparison.OrdinalIgnoreCase);
    }
}