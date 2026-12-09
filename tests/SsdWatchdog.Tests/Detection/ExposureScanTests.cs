using SsdWatchdog.Detection;
using SsdWatchdog.Signatures;

namespace SsdWatchdog.Tests.Detection;

/// <summary>
/// Exposure-scan tests at the Detection Engine seam (ticket #4): installed
/// versions in, ExposureResults out - the early warning that runs BEFORE any
/// runaway write is observed. Version-range boundaries follow the
/// NuGetVersion semantics the feed documents (missing segments count as zero).
/// </summary>
public class ExposureScanTests
{
    private static Signature NvidiaRange() => new()
    {
        Id = "nvidia-nvlog-rewrite",
        Software = "NVIDIA graphics driver",
        Confidence = SignatureConfidence.VendorConfirmed,
        Processes = ["NVDisplay.Container"],
        AffectedVersions = [new VersionRangeSpec { Min = "621.14", Max = "621.24" }],
        VersionNames = ["NVIDIA Graphics Driver", "NVIDIA GeForce"],
        Fix = new SignatureFix { Version = "621.40", Action = "Update your NVIDIA driver to 621.40 or newer." },
    };

    private static DetectionResult ScanWith(EngineHarness h, params InstalledVersion[] installed) =>
        h.Tick(installedVersions: installed);

    [Fact]
    public void InstalledVersionInsideTheRangeWarnsBeforeAnyRunawayWrite()
    {
        var h = new EngineHarness(signatures: [NvidiaRange()]);

        var result = ScanWith(h, new InstalledVersion("NVIDIA Graphics Driver 621.14", "621.14"));

        // No runaway write observed - the warning stands on its own.
        Assert.Empty(result.NewIncidents);
        Assert.Empty(result.Alerts);

        var exposure = Assert.Single(result.Exposures);
        Assert.Equal("nvidia-nvlog-rewrite", exposure.SignatureId);
        Assert.Equal("NVIDIA graphics driver", exposure.Software);
        Assert.Equal("NVIDIA Graphics Driver 621.14", exposure.InstalledAs);
        Assert.Equal("621.14", exposure.Version);
        Assert.Equal("Update your NVIDIA driver to 621.40 or newer.", exposure.FixAction);
    }

    [Fact]
    public void ExposureCarriesTheAffectedRangeAsPlainText()
    {
        // The Advanced view's Exposure table shows the affected range (the
        // prototype's "Affected range (Signature)" column) - the feed's
        // bounds spec rendered as plain text.
        var h = new EngineHarness(signatures: [NvidiaRange()]);

        var result = ScanWith(h, new InstalledVersion("NVIDIA Graphics Driver 621.14", "621.14"));

        Assert.Equal("621.14 - 621.24", Assert.Single(result.Exposures).AffectedRange);
    }

    [Theory]
    [InlineData("621.13")] // just below the range
    [InlineData("621.25")] // just above the range
    [InlineData("621.40")] // the fixed version
    [InlineData("615.00")] // an older branch
    public void InstalledVersionOutsideTheRangeDoesNotWarn(string version)
    {
        var h = new EngineHarness(signatures: [NvidiaRange()]);

        var result = ScanWith(h, new InstalledVersion("NVIDIA Graphics Driver", version));

        Assert.Empty(result.Exposures);
    }

    [Theory]
    [InlineData("621.14")] // lower edge, inclusive
    [InlineData("621.24")] // upper edge, inclusive
    [InlineData("621.14.0")] // padded-equal to the lower edge
    [InlineData("621.20")] // inside
    public void EdgeAndInsideVersionsAreInsideTheRange(string version)
    {
        var h = new EngineHarness(signatures: [NvidiaRange()]);

        var result = ScanWith(h, new InstalledVersion("NVIDIA Graphics Driver", version));

        Assert.Single(result.Exposures);
    }

    [Fact]
    public void WildcardFloatPrefixMatchesTheWholeVersionLine()
    {
        var signature = new Signature
        {
            Id = "amd-atieclxx-eeudumps",
            Software = "AMD graphics software",
            AffectedVersions = [new VersionRangeSpec { FloatPrefix = "26.10." }],
            VersionNames = ["AMD Software"],
            Fix = new SignatureFix { Action = "Update AMD Software (Adrenalin) to the latest version." },
        };
        var h = new EngineHarness(signatures: [signature]);

        // Inside the 26.10.x line (26.10 pads to 26.10.0).
        foreach (var inside in new[] { "26.10.1", "26.10.2", "26.10" })
        {
            var result = ScanWith(h, new InstalledVersion("AMD Software", inside));
            Assert.Single(result.Exposures);
        }

        // Outside: the next line, a look-alike minor, and the previous line.
        foreach (var outside in new[] { "26.11.1", "26.100.1", "25.10.2" })
        {
            var result = ScanWith(h, new InstalledVersion("AMD Software", outside));
            Assert.Empty(result.Exposures);
        }
    }

    [Fact]
    public void WdmDriverStoreRangeMatchesDriverOnlyInstalls()
    {
        var signature = new Signature
        {
            Id = "amd-atieclxx-eeudumps",
            Software = "AMD graphics software",
            AffectedVersions =
            [
                new VersionRangeSpec { Min = "32.0.32015.7029", Max = "32.0.32015.12012" }, // 26.10.1 -> 26.10.2
            ],
            VersionNames = ["AMD Radeon"],
            Fix = new SignatureFix { Action = "Update AMD Software (Adrenalin) to the latest version." },
        };
        var h = new EngineHarness(signatures: [signature]);

        // 26.10.2 driver-store version: inside.
        Assert.Single(ScanWith(h, new InstalledVersion("AMD Radeon RX 6700 XT", "32.0.32015.12012")).Exposures);

        // 26.11.1 (fixed) and an unrelated older driver: outside.
        Assert.Empty(ScanWith(h, new InstalledVersion("AMD Radeon RX 6700 XT", "32.0.32015.16001")).Exposures);
        Assert.Empty(ScanWith(h, new InstalledVersion("AMD Radeon Graphics", "32.0.13018.6")).Exposures);
    }

    [Fact]
    public void VersionNamesMatchAsCaseInsensitiveSubstrings()
    {
        var h = new EngineHarness(signatures: [NvidiaRange()]);

        // The device-name form (WMI/class key) matches too, not just the
        // uninstall-entry form.
        Assert.Single(ScanWith(h, new InstalledVersion("nvidia geforce rtx 5090", "621.14")).Exposures);

        // An unrelated entry whose name does not contain a version name: no match.
        Assert.Empty(ScanWith(h, new InstalledVersion("Razer Synapse", "4.0.896")).Exposures);
    }

    [Fact]
    public void DuplicateFindingsForTheSameVersionAreDeduped()
    {
        var h = new EngineHarness(signatures: [NvidiaRange()]);

        // Uninstall entry + WDM-converted device entry: same bug, same version.
        var result = ScanWith(h,
            new InstalledVersion("NVIDIA Graphics Driver 621.14", "621.14"),
            new InstalledVersion("NVIDIA GeForce RTX 5090", "621.14"));

        Assert.Single(result.Exposures);
    }

    [Fact]
    public void UnparseableOrMissingVersionsAreSkippedGracefully()
    {
        var h = new EngineHarness(signatures: [NvidiaRange()]);

        var result = ScanWith(h,
            new InstalledVersion("Some App", "not-a-version"),
            new InstalledVersion("Another App", ""));

        Assert.Empty(result.Exposures);
    }

    [Fact]
    public void NoInstalledVersionsMeansNoExposures()
    {
        var h = new EngineHarness(signatures: [NvidiaRange()]);

        var result = h.Tick(); // quiet tick, no scan data yet

        Assert.Empty(result.Exposures);
        Assert.Empty(result.SignatureMatches);
    }
}