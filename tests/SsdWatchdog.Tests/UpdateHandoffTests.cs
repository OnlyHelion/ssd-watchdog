using System.ComponentModel;
using SsdWatchdog.Updates;
using Xunit;

namespace SsdWatchdog.Tests;

/// <summary>
/// Tests for the update handoff (ticket #28, spec #21 "Update handoff").
///
/// The pure seams only - the SmartEnableLauncher precedent: which action the
/// notice offers, the download/verify shaping, the sums parsing and the
/// verification decision. The adapters (running winget, downloading, hashing
/// a file, launching an installer) have NO unit surface: no test ever runs
/// winget, downloads a release, or starts an installer (the UAC precedent).
/// </summary>
public class UpdateHandoffTests
{
    // ---------- which action to offer (the pure selection) ----------

    [Fact]
    public void WingetInstalledOffersTheWingetUpgrade()
    {
        // Ticket #28's first branch: a winget-managed app hands off to
        // `winget upgrade` - one click, no download.
        Assert.Equal(
            UpdateActionKind.WingetUpgrade,
            UpdateActionSelector.Select(UpdateCheckOutcome.UpdateAvailable, WingetPresence.Installed));
    }

    [Fact]
    public void NotWingetInstalledOffersTheVerifiedDownload()
    {
        // The second branch: installed from the release page - download the
        // release installer, verify it against the published SHA256 sums,
        // then launch it (the user confirms SmartScreen/UAC).
        Assert.Equal(
            UpdateActionKind.DownloadAndLaunchInstaller,
            UpdateActionSelector.Select(UpdateCheckOutcome.UpdateAvailable, WingetPresence.NotInstalled));
    }

    [Fact]
    public void MissingWingetStillOffersTheVerifiedDownload()
    {
        // winget CLI absent (or the probe could not run): a handoff is not
        // possible - the download path is the honest fallback, never an error.
        Assert.Equal(
            UpdateActionKind.DownloadAndLaunchInstaller,
            UpdateActionSelector.Select(UpdateCheckOutcome.UpdateAvailable, WingetPresence.Unavailable));
    }

    [Fact]
    public void NoUsableAnswerOrNoUpdateOffersNoAction()
    {
        // Offline / rate-limited / unparseable (Unavailable) offers nothing
        // - the notice stays silent, never a button. UpToDate offers nothing
        // either: "You're on the latest version." has no action.
        Assert.Null(UpdateActionSelector.Select(UpdateCheckOutcome.Unavailable, WingetPresence.Installed));
        Assert.Null(UpdateActionSelector.Select(UpdateCheckOutcome.Unavailable, WingetPresence.NotInstalled));
        Assert.Null(UpdateActionSelector.Select(UpdateCheckOutcome.UpToDate, WingetPresence.Installed));
        Assert.Null(UpdateActionSelector.Select(UpdateCheckOutcome.UpToDate, WingetPresence.Unavailable));
    }

    // ---------- download shaping (pure) ----------

    [Fact]
    public void TheInstallerAssetNameFollowsTheReleaseNaming()
    {
        // release.yml stages "SSDWatchdog-<version>-setup.exe" - the
        // recommended per-user installer. The handoff downloads exactly that.
        Assert.Equal("SSDWatchdog-0.2.0-setup.exe", UpdateHandoff.InstallerAssetName("0.2.0"));
        Assert.Equal("SSDWatchdog-0.1.0-setup.exe", UpdateHandoff.InstallerAssetName("0.1.0"));
    }

    [Fact]
    public void AssetUrlsHangOffTheReleaseTag()
    {
        // GitHub release download URLs: .../releases/download/<tag>/<asset>.
        // The tag comes from the feed's LatestRelease (UpdateCheck.TagName).
        Assert.Equal(
            "https://github.com/OnlyHelion/ssd-watchdog/releases/download/v0.2.0/SSDWatchdog-0.2.0-setup.exe",
            UpdateHandoff.AssetDownloadUrl("v0.2.0", "SSDWatchdog-0.2.0-setup.exe"));
        Assert.Equal(
            "https://github.com/OnlyHelion/ssd-watchdog/releases/download/v0.2.0/SHA256SUMS.txt",
            UpdateHandoff.SumsDownloadUrl("v0.2.0"));
    }

    // ---------- the published SHA256 sums (pure, fail-closed) ----------

    // The REAL v0.1.0 SHA256SUMS.txt, downloaded from the live GitHub Release
    // (gh release download v0.1.0 --pattern SHA256SUMS.txt) - an independent
    // source of truth for the parse and verify tests.
    private const string RealSums = """
        c52f1bf38ebe8ba4f44337b5b07b49f8e13ed7cf68f6a1f327e8846ba23ef823  ssd-watchdog-0.1.0-win-x64.exe
        dbe621bc6fdb084af6dbc6f7aeec696495e828551f501095d7d84fd25ba71455  SSDWatchdog-0.1.0-setup.exe
        f17e4173c12c40ca6a11f56f67069fdff3a0f6f62a0abd8573778919ca7984e1  SSDWatchdog-0.1.0-win-x64-portable.zip
        """;

    private const string RealInstallerHash = "dbe621bc6fdb084af6dbc6f7aeec696495e828551f501095d7d84fd25ba71455";

    [Fact]
    public void TheRealSumsFileParsesAndYieldsTheInstallerHash()
    {
        Assert.True(Sha256Sums.TryParse(RealSums, out var sums));
        Assert.NotNull(sums);
        Assert.True(sums!.TryGetHash("SSDWatchdog-0.1.0-setup.exe", out var hash));
        Assert.Equal(RealInstallerHash, hash);

        // Name lookup is case-insensitive (Windows file names are); the hash
        // itself comes back normalized (release.yml writes lowercase).
        Assert.True(sums.TryGetHash("ssdwatchdog-0.1.0-SETUP.EXE", out var upper));
        Assert.Equal(RealInstallerHash, upper);

        // Blank lines are tolerated (a trailing newline is normal).
        Assert.True(Sha256Sums.TryParse(RealSums + "\n\n", out _));
    }

    [Theory]
    [InlineData("")]                                                        // empty file
    [InlineData("   ")]                                                     // whitespace only
    [InlineData("c52f1bf38ebe8ba4f44337b5b07b49f8e13ed7cf68f6a1f327e8846ba23ef82  short.exe")]  // 63-char hash
    [InlineData("c52f1bf38ebe8ba4f44337b5b07b49f8e13ed7cf68f6a1f327e8846ba23ef82z  bad.exe")]   // non-hex 'z'
    [InlineData("c52f1bf38ebe8ba4f44337b5b07b49f8e13ed7cf68f6a1f327e8846ba23ef823")]              // hash, no name
    [InlineData("just some words here.exe")]                                // not a sums line at all
    public void AMalformedSumsFileFailsClosed(string text)
    {
        // A sums file the app cannot trust must never verify anything: the
        // handoff falls back to the release page, never to a blind launch.
        Assert.False(Sha256Sums.TryParse(text, out _));
    }

    // ---------- the verification decision (pure, fail-closed) ----------

    [Fact]
    public void TheComputedHashMatchingThePublishedSumVerifies()
    {
        Sha256Sums.TryParse(RealSums, out var sums);

        // The real installer hash from the live v0.1.0 SHA256SUMS.txt.
        Assert.Equal(InstallerVerification.Verified, UpdateHandoff.Verify("SSDWatchdog-0.1.0-setup.exe", RealInstallerHash, sums));

        // Hash casing does not matter (computed hashes are compared case-insensitively).
        Assert.Equal(
            InstallerVerification.Verified,
            UpdateHandoff.Verify("SSDWatchdog-0.1.0-setup.exe", RealInstallerHash.ToUpperInvariant(), sums));
    }

    [Fact]
    public void AMismatchingHashIsNeverVerified()
    {
        Sha256Sums.TryParse(RealSums, out var sums);

        Assert.Equal(
            InstallerVerification.HashMismatch,
            UpdateHandoff.Verify("SSDWatchdog-0.1.0-setup.exe", new string('0', 64), sums));
    }

    [Fact]
    public void AMissingOrUnreadableSumsFailClosed()
    {
        Sha256Sums.TryParse(RealSums, out var sums);

        // The sums file does not list the asset: fail closed, never launch blind.
        Assert.Equal(
            InstallerVerification.SumsUnavailable,
            UpdateHandoff.Verify("SSDWatchdog-9.9.9-setup.exe", RealInstallerHash, sums));

        // No sums at all (download failed, unparseable): same fail-closed
        // outcome - the caller falls back to the release page.
        Assert.Equal(
            InstallerVerification.SumsUnavailable,
            UpdateHandoff.Verify("SSDWatchdog-0.1.0-setup.exe", RealInstallerHash, null));
    }

    // ---------- the winget handoff (pure shaping + classification) ----------

    [Fact]
    public void TheWingetHandoffTargetsTheExactPackageId()
    {
        // The package id from the README / microsoft/winget-pkgs#502675. Both
        // the read-only probe and the upgrade address it exactly (-e --id).
        Assert.Equal("OnlyHelion.SSDWatchdog", WingetUpdater.PackageId);
        Assert.Equal("-e --id OnlyHelion.SSDWatchdog", WingetUpdater.BuildListArguments());
        Assert.Equal("-e --id OnlyHelion.SSDWatchdog", WingetUpdater.BuildUpgradeArguments());
    }

    [Fact]
    public void WingetOutputCarryingThePackageIdMeansInstalled()
    {
        // The real `winget list -e --id <id>` table shape (observed on this
        // machine with an installed package): the Id column carries it.
        const string table = """
            Name           Id                      Version        Source
            ---------------------------------------------------------------
            SSD Watchdog   OnlyHelion.SSDWatchdog  0.2.0          winget
            """;
        Assert.Equal(WingetPresence.Installed, WingetUpdater.ClassifyList(table));
    }

    [Fact]
    public void AWingetCriteriaMissMeansNotInstalled()
    {
        // Observed on this machine for a package winget does not manage:
        // exit 0x8A150014 + this message -> the download handoff is the path.
        Assert.Equal(
            WingetPresence.NotInstalled,
            WingetUpdater.ClassifyList("No installed package found matching input criteria."));
    }

    [Fact]
    public void AWingetProbeWithoutAnAnswerIsUnavailable()
    {
        // No output at all (probe failed, winget hung): the app cannot know -
        // the download handoff covers every "cannot know" case.
        Assert.Equal(WingetPresence.Unavailable, WingetUpdater.ClassifyList(null));
        Assert.Equal(WingetPresence.Unavailable, WingetUpdater.ClassifyList(""));
        Assert.Equal(WingetPresence.Unavailable, WingetUpdater.ClassifyList("   "));
    }

    // ---------- the launch outcome classification (the UAC-cancel branch) ----------

    [Fact]
    public void ASuccessfulHandoffLaunchIsLaunched()
    {
        // No exception = the process started (the winget handoff window or
        // the verified installer - the user confirms SmartScreen/UAC there).
        Assert.Equal(HandoffLaunchOutcome.Launched, UpdateHandoff.ClassifyLaunchOutcome(null));
    }

    [Fact]
    public void ACancelledUacPromptIsCancelledNotFailed()
    {
        // The user clicked No/Cancel on a UAC prompt (Win32 ERROR_CANCELLED =
        // 1223): nothing changed - and the handoff is never retried
        // automatically (the SmartEnableLauncher precedent).
        Assert.Equal(
            HandoffLaunchOutcome.Cancelled,
            UpdateHandoff.ClassifyLaunchOutcome(new Win32Exception(1223)));
    }

    [Fact]
    public void AnyOtherHandoffLaunchProblemIsAFailedLaunch()
    {
        // A different Win32 error (e.g. access denied) and any non-Win32
        // exception are failures - classified honestly.
        Assert.Equal(
            HandoffLaunchOutcome.Failed,
            UpdateHandoff.ClassifyLaunchOutcome(new Win32Exception(5)));
        Assert.Equal(
            HandoffLaunchOutcome.Failed,
            UpdateHandoff.ClassifyLaunchOutcome(new InvalidOperationException("no")));
    }
}