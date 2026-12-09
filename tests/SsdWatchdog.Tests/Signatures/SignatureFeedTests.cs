using SsdWatchdog.Signatures;

namespace SsdWatchdog.Tests.Signatures;

/// <summary>
/// The bundled Signature feed is curated data, so its contents are asserted
/// against the research report (docs/research/ssd-driver-write-wear.md) and
/// ticket #4 - a broken or edited feed must fail here, not silently empty the
/// app's Signature list at runtime.
/// </summary>
public class SignatureFeedTests
{
    [Fact]
    public void BundledFeedLoadsTheFourCuratedSignatures()
    {
        var feed = SignatureFeed.LoadBundled();

        Assert.Equal(4, feed.Signatures.Count);
        Assert.Equal(
            ["nvidia-nvlog-rewrite", "amd-atieclxx-eeudumps", "razer-rzappengine-logging", "adobe-acrobat-browser-extension"],
            feed.Signatures.Select(s => s.Id));
    }

    [Fact]
    public void EverySignatureCarriesTheFieldsTheEngineAndCopyNeed()
    {
        var feed = SignatureFeed.LoadBundled();

        foreach (var sig in feed.Signatures)
        {
            Assert.False(string.IsNullOrWhiteSpace(sig.Software), sig.Id);
            Assert.NotEmpty(sig.Processes);
            Assert.False(string.IsNullOrWhiteSpace(sig.Fix.Action), sig.Id);
            // The one clear fix action must not be empty padding.
            Assert.DoesNotContain("  ", sig.Fix.Action);
        }
    }

    [Fact]
    public void NvidiaSignatureHasTheReportedVersionRangeAndFix()
    {
        var sig = SignatureFeed.LoadBundled().Signatures.Single(s => s.Id == "nvidia-nvlog-rewrite");

        Assert.Equal(SignatureConfidence.VendorConfirmed, sig.Confidence);
        Assert.Contains("NVDisplay.Container", sig.Processes, StringComparer.OrdinalIgnoreCase);

        var range = Assert.Single(sig.AffectedVersions);
        Assert.Equal("621.14", range.Min);
        Assert.Equal("621.24", range.Max);
        Assert.True(range.MinInclusive);
        Assert.True(range.MaxInclusive);

        // Fix instruction: version numbers are allowed here (plain-language rule).
        Assert.Contains("621.40", sig.Fix.Action, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void AmdSignatureCarriesBothVersionForms()
    {
        var sig = SignatureFeed.LoadBundled().Signatures.Single(s => s.Id == "amd-atieclxx-eeudumps");

        Assert.Equal(SignatureConfidence.VendorConfirmed, sig.Confidence);
        Assert.Contains("atieclxx", sig.Processes, StringComparer.OrdinalIgnoreCase);

        // Form 1: the Adrenalin package version line ("26.10.x"), read from
        // the uninstall entry.
        Assert.Contains(sig.AffectedVersions, r => r.FloatPrefix == "26.10.");

        // Form 2: the WDM driver-store versions of the same line (for
        // driver-only installs): 26.10.1 = 32.0.32015.7029,
        // 26.10.2 = 32.0.32015.12012 (AMD release notes / community fix repo).
        Assert.Contains(sig.AffectedVersions, r =>
            r.Min == "32.0.32015.7029" && r.Max == "32.0.32015.12012" && r.MinInclusive && r.MaxInclusive);

        // The fix instruction names both fixed versions (RX 7000+ / older cards).
        Assert.Contains("26.11.1", sig.Fix.Action, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("26.12.1", sig.Fix.Action, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void RazerAndAdobeSignaturesAreReportBasedWithoutVersionRanges()
    {
        var feed = SignatureFeed.LoadBundled();

        var razer = feed.Signatures.Single(s => s.Id == "razer-rzappengine-logging");
        Assert.Equal(SignatureConfidence.ReportBased, razer.Confidence);
        Assert.Contains("rzappengine", razer.Processes, StringComparer.OrdinalIgnoreCase);
        Assert.Empty(razer.AffectedVersions); // report-based: no confirmed range

        var adobe = feed.Signatures.Single(s => s.Id == "adobe-acrobat-browser-extension");
        Assert.Equal(SignatureConfidence.ReportBased, adobe.Confidence);
        Assert.Contains("chrome", adobe.Processes, StringComparer.OrdinalIgnoreCase);
        Assert.Empty(adobe.AffectedVersions);
        // The writer is a shared host (the browser), so the match needs the
        // extension's artifact as evidence.
        Assert.True(adobe.RequireArtifactEvidence);
        Assert.Contains(adobe.Artifacts, a => a.Contains("efaidnbmnnibpcajpcglclefindmkaj", StringComparison.OrdinalIgnoreCase));
    }
}