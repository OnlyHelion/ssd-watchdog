using SsdWatchdog;
using Xunit;

namespace SsdWatchdog.Tests;

/// <summary>
/// Tests for the main window's standing copy (ticket 2 seam, kept alive by
/// ticket 3 - state-dependent copy moved to <see cref="SimpleViewCopyTests"/>).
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
    public void BrandAndTaglineMatchTheProductVoice()
    {
        Assert.Equal("SSD Watchdog", SimpleViewPlaceholder.BrandName);
        Assert.Contains("writes to your drives", SimpleViewPlaceholder.BrandTagline, StringComparison.OrdinalIgnoreCase);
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
    public void FooterStatesThePrivacyStanceInPlainLanguage()
    {
        Assert.Contains("leaves your PC", SimpleViewPlaceholder.FooterLine, StringComparison.OrdinalIgnoreCase);
    }
}