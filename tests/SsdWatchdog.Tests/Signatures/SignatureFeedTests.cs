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

    // ---------- on-disk merge (code-review finding 4) ----------
    //
    // The pure Merge seam takes documents as strings - the same level the
    // embedded loader works at - so the precedence rules are testable without
    // touching the file system. The on-disk loading itself (directory read,
    // per-file error skipping) is adapter I/O around it.

    private const string BaseDoc = """
    {
      "feedVersion": 1,
      "signatures": [
        { "id": "aaa", "software": "Base A", "processes": ["a.exe"], "confidence": "reportBased", "fix": { "action": "Base A fix." } },
        { "id": "bbb", "software": "Base B", "processes": ["b.exe"], "confidence": "reportBased", "fix": { "action": "Base B fix." } }
      ]
    }
    """;

    [Fact]
    public void AnOnDiskEntryOverridesTheEmbeddedEntryByIdInPlace()
    {
        var onDisk = """
        {
          "feedVersion": 1,
          "signatures": [
            { "id": "aaa", "software": "Fixed A", "processes": ["a.exe"], "confidence": "vendorConfirmed", "fix": { "action": "Fixed A action." } }
          ]
        }
        """;

        var feed = SignatureFeed.Merge([BaseDoc], [onDisk]);

        // The on-disk entry REPLACES the embedded one in place: feed order kept.
        Assert.Equal(["aaa", "bbb"], feed.Signatures.Select(s => s.Id));
        var aaa = feed.Signatures[0];
        Assert.Equal("Fixed A", aaa.Software);
        Assert.Equal(SignatureConfidence.VendorConfirmed, aaa.Confidence);
        Assert.Equal("Fixed A action.", aaa.Fix.Action);
    }

    [Fact]
    public void AnOnDiskOnlyEntryIsAppendedAfterTheEmbeddedOnes()
    {
        var onDisk = """
        {
          "feedVersion": 1,
          "signatures": [
            { "id": "zzz", "software": "On-disk only", "processes": ["z.exe"], "confidence": "reportBased", "fix": { "action": "Z fix." } }
          ]
        }
        """;

        var feed = SignatureFeed.Merge([BaseDoc], [onDisk]);

        // New ids append after the embedded entries, in on-disk (file) order.
        Assert.Equal(["aaa", "bbb", "zzz"], feed.Signatures.Select(s => s.Id));
    }

    [Fact]
    public void MalformedOrTooNewOnDiskDocumentsAreSkippedAndTheBaseSurvives()
    {
        var tooNew = """
        {
          "feedVersion": 99,
          "signatures": [
            { "id": "future", "software": "Future", "processes": ["f.exe"], "confidence": "reportBased", "fix": { "action": "F fix." } }
          ]
        }
        """;

        var feed = SignatureFeed.Merge([BaseDoc], ["{ not json", tooNew]);

        // The embedded loader's discipline applies to the on-disk side too:
        // bad documents are skipped (with a debug log), never fatal.
        Assert.Equal(["aaa", "bbb"], feed.Signatures.Select(s => s.Id));
    }

    [Fact]
    public void DuplicateIdsInsideOneOnDiskDocumentKeepTheFirstEntry()
    {
        // Ids are case-insensitive throughout (the loader's seenIds rule);
        // a curation error inside one on-disk document resolves the same way.
        var onDisk = """
        {
          "feedVersion": 1,
          "signatures": [
            { "id": "aaa", "software": "First A", "processes": ["a.exe"], "confidence": "reportBased", "fix": { "action": "First." } },
            { "id": "AAA", "software": "Second A", "processes": ["a.exe"], "confidence": "reportBased", "fix": { "action": "Second." } }
          ]
        }
        """;

        var feed = SignatureFeed.Merge([BaseDoc], [onDisk]);

        var aaa = feed.Signatures.Single(s => s.Id.Equals("aaa", StringComparison.OrdinalIgnoreCase));
        Assert.Equal("First A", aaa.Software);
        Assert.Equal(["aaa", "bbb"], feed.Signatures.Select(s => s.Id));
    }

    [Fact]
    public void MergingWithoutOnDiskDocumentsIsTheBaseFeed()
    {
        var feed = SignatureFeed.Merge([BaseDoc], []);

        Assert.Equal(["aaa", "bbb"], feed.Signatures.Select(s => s.Id));
    }
}