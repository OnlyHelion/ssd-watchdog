using SsdWatchdog.Detection;

namespace SsdWatchdog.Tests.Detection;

/// <summary>
/// Allowlist identity matching (ticket #7, Area 2 of the exploration notes):
/// PDH instance names are EXE base names with perfmon-style "#N" dedup suffixes
/// and are NOT unique, so both sides of the comparison are normalised (trim,
/// strip "#N", strip ".exe") and matched OrdinalIgnoreCase. A path-bearing
/// entry suppresses only when the candidate's resolved image path matches -
/// an unresolvable path never suppresses (conservative: a real problem
/// surfaces rather than hiding behind an unverifiable name).
/// </summary>
public class AllowlistTests
{
    // ---------- name normalisation ----------

    [Fact]
    public void EntryMatchesAnInstanceNameCarryingADedupSuffix()
    {
        // PDH reports duplicates as "chrome", "chrome#1", "chrome#2"...
        var allowlist = new[] { new AllowlistEntry("chrome") };

        Assert.NotNull(Allowlist.Match(allowlist, "chrome", imagePath: null));
        Assert.NotNull(Allowlist.Match(allowlist, "chrome#1", imagePath: null));
        Assert.NotNull(Allowlist.Match(allowlist, "chrome#42", imagePath: null));
    }

    [Fact]
    public void EntryMatchesCaseInsensitively()
    {
        // Instance names preserve the image's original casing, and Windows
        // process names are case-insensitive - both sides normalise.
        var allowlist = new[] { new AllowlistEntry("NVDisplay.Container") };

        Assert.NotNull(Allowlist.Match(allowlist, "nvdisplay.container#2", imagePath: null));
        Assert.NotNull(Allowlist.Match(allowlist, "NVDISPLAY.CONTAINER", imagePath: null));
    }

    [Fact]
    public void EntryAcceptsAnExeSuffixTheAdminTyped()
    {
        // Humans type "atieclxx.exe"; instances report "atieclxx".
        var allowlist = new[] { new AllowlistEntry("atieclxx.exe") };

        Assert.NotNull(Allowlist.Match(allowlist, "atieclxx", imagePath: null));
        Assert.NotNull(Allowlist.Match(allowlist, "atieclxx.exe#1", imagePath: null));
    }

    [Fact]
    public void UnrelatedNamesDoNotMatch()
    {
        var allowlist = new[] { new AllowlistEntry("chrome") };

        Assert.Null(Allowlist.Match(allowlist, "chrominum", imagePath: null));
        Assert.Null(Allowlist.Match(allowlist, "agent.exe", imagePath: null));
        Assert.Null(Allowlist.Match(allowlist, "chromeworker#2", imagePath: null));
    }

    [Fact]
    public void EntriesWithoutANameNeverMatch()
    {
        var allowlist = new[] { new AllowlistEntry(""), new AllowlistEntry("   ") };

        Assert.Null(Allowlist.Match(allowlist, "chrome", imagePath: null));
        Assert.Null(Allowlist.Match(allowlist, "chrome#1", imagePath: null));
    }

    // ---------- optional path verification ----------

    [Fact]
    public void EntryWithoutAPathSuppressesOnTheNameMatchAlone()
    {
        var allowlist = new[] { new AllowlistEntry("System", Note: "pagefile / hibernation file") };

        Assert.NotNull(Allowlist.Match(allowlist, "System#3", imagePath: null));
    }

    [Fact]
    public void EntryWithAPathSuppressesOnlyWhenTheResolvedPathMatches()
    {
        var allowlist = new[]
        {
            new AllowlistEntry("chrome", Path: @"C:\Program Files\Google\Chrome\Application\chrome.exe"),
        };

        // Same path, different casing (Windows paths are case-insensitive).
        Assert.NotNull(Allowlist.Match(
            allowlist,
            "chrome#2",
            @"c:\program files\google\chrome\application\CHROME.exe"));

        // A different executable wearing the same name is NOT suppressed.
        Assert.Null(Allowlist.Match(
            allowlist,
            "chrome#2",
            @"C:\Users\someone\Downloads\chrome.exe"));
    }

    [Fact]
    public void UnresolvablePathNeverSuppressesAPathBearingEntry()
    {
        // The name matches, but the image path could not be resolved: the
        // entry's path cannot be verified, so the writer is not suppressed.
        var allowlist = new[]
        {
            new AllowlistEntry("chrome", Path: @"C:\Program Files\Google\Chrome\Application\chrome.exe"),
        };

        Assert.Null(Allowlist.Match(allowlist, "chrome#2", imagePath: null));
    }

    [Fact]
    public void ANameOnlyEntryStillMatchesWhenThePathBearingEntryIsUnverifiable()
    {
        // Any entry that fully matches suppresses; an unverifiable path entry
        // does not block a name-only entry for the same name.
        AllowlistEntry[] allowlist =
        [
            new AllowlistEntry("chrome", Path: @"C:\Program Files\Google\Chrome\Application\chrome.exe"),
            new AllowlistEntry("chrome"),
        ];

        Assert.NotNull(Allowlist.Match(allowlist, "chrome#2", imagePath: null));
    }

    [Fact]
    public void NeedsPathVerificationIsTrueOnlyForNameMatchesWithAPath()
    {
        AllowlistEntry[] allowlist =
        [
            new AllowlistEntry("chrome", Path: @"C:\Program Files\Google\Chrome\Application\chrome.exe"),
            new AllowlistEntry("System"),
        ];

        Assert.True(Allowlist.NeedsPathVerification(allowlist, "chrome#2"));
        Assert.False(Allowlist.NeedsPathVerification(allowlist, "System#1"));
        Assert.False(Allowlist.NeedsPathVerification(allowlist, "agent.exe"));
    }
}