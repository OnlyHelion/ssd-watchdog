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
        SimpleViewPlaceholder.FooterLine,
        // Ticket 9 copy: first-run offer + release-check notice.
        SsdWatchdog.Startup.FirstRunCopy.Heading,
        SsdWatchdog.Startup.FirstRunCopy.Question,
        SsdWatchdog.Startup.FirstRunCopy.ToggleLabel,
        SsdWatchdog.Startup.FirstRunCopy.DoneButton,
        SsdWatchdog.Startup.FirstRunCopy.LaterHint,
        SsdWatchdog.Updates.UpdateCopy.AvailableFormat,
        SsdWatchdog.Updates.UpdateCopy.UpToDate,
        // Ticket #28 copy: the notice's action button + the handoff states.
        SsdWatchdog.Updates.UpdateCopy.UpdateButton,
        SsdWatchdog.Updates.UpdateCopy.DownloadingFormat,
        SsdWatchdog.Updates.UpdateCopy.VerificationFailed,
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

    [Fact]
    public void UpdateNoticeCopyCarriesTheActionAndItsStates()
    {
        // Ticket #28: the notice's button offers the action (winget upgrade
        // or the verified installer download) under one plain label; while
        // the download runs the notice says so (version placeholder); a
        // verification failure says where the user lands instead.
        Assert.Equal("Update", SsdWatchdog.Updates.UpdateCopy.UpdateButton);
        Assert.Contains("{0}", SsdWatchdog.Updates.UpdateCopy.DownloadingFormat);
        Assert.Contains("release page", SsdWatchdog.Updates.UpdateCopy.VerificationFailed, StringComparison.OrdinalIgnoreCase);
    }
}