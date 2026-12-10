using System.ComponentModel;

namespace SsdWatchdog.Updates;

/// <summary>
/// The outcome of verifying one downloaded release asset against the
/// release's published SHA256 sums (ticket #28). Only
/// <see cref="Verified"/> earns the launch - every other outcome falls back
/// to opening the release page, never to a blind launch.
/// </summary>
public enum InstallerVerification
{
    /// <summary>The computed SHA-256 matches the published sum - launch allowed.</summary>
    Verified,

    /// <summary>The sums list the asset under a different hash - do NOT launch.</summary>
    HashMismatch,

    /// <summary>
    /// The sums do not list the asset, or could not be obtained/parsed at all
    /// (fail-closed) - do NOT launch.
    /// </summary>
    SumsUnavailable,
}

/// <summary>
/// The outcome of launching one handoff process - the winget upgrade handoff
/// or the verified installer (ticket #28). The SmartEnableLauncher
/// classification precedent, UAC-cancel branch included.
/// </summary>
public enum HandoffLaunchOutcome
{
    /// <summary>The process started. The handoff is the user's from here:
    /// they watch the winget window, or confirm SmartScreen/UAC on the
    /// installer. The app never patches itself and never waits on it.</summary>
    Launched,

    /// <summary>The user cancelled the UAC prompt (Win32 ERROR_CANCELLED).
    /// Nothing changed - and the handoff is never retried automatically.</summary>
    Cancelled,

    /// <summary>The launch failed for any other reason (winget missing, ...).
    /// Nothing changed - the caller degrades (the winget handoff falls back
    /// to the download path) or stays silent.</summary>
    Failed,
}

/// <summary>
/// The update handoff's download side (ticket #28, spec #21 "Update handoff"):
/// which release asset to download, where it lives, and how the download is
/// verified against the release's published SHA256 sums before launch.
///
/// This file carries the PURE shaping and the verification decision; the
/// adapters (HTTP download, file hashing, installer launch) are manual-
/// verified only - no test ever downloads a release or starts an installer
/// (the UAC precedent). The app NEVER patches itself: "launch" means the
/// user-confirmed installer takes over from here.
/// </summary>
public static class UpdateHandoff
{
    /// <summary>
    /// The repo every release URL points at - the same repo the release feed
    /// reads (see <see cref="GitHubReleasesFeed.LatestReleaseApiUrl"/>).
    /// </summary>
    public const string RepoSlug = "OnlyHelion/ssd-watchdog";

    /// <summary>
    /// Pure: the installer asset name for one version - release.yml stages
    /// "SSDWatchdog-&lt;version&gt;-setup.exe" (the recommended per-user
    /// installer). The handoff downloads exactly that asset.
    /// </summary>
    public static string InstallerAssetName(string version) => $"SSDWatchdog-{version}-setup.exe";

    /// <summary>Pure: the GitHub download URL for one release asset.</summary>
    public static string AssetDownloadUrl(string tag, string assetName) =>
        $"https://github.com/{RepoSlug}/releases/download/{tag}/{assetName}";

    /// <summary>
    /// Pure: the download URL of the release's published SHA256 sums file
    /// (the same SHA256SUMS.txt the release notes tell users to verify by hand).
    /// </summary>
    public static string SumsDownloadUrl(string tag) => AssetDownloadUrl(tag, "SHA256SUMS.txt");

    /// <summary>
    /// Pure: the verification decision for one downloaded asset. The sums are
    /// looked up by asset name and compared with the computed SHA-256
    /// (case-insensitively). Missing sums, an unparseable sums file (passed
    /// as <c>null</c>) and a missing entry all fail closed.
    /// </summary>
    public static InstallerVerification Verify(string assetName, string computedHash, Sha256Sums? sums)
    {
        if (sums is null || !sums.TryGetHash(assetName, out var published))
        {
            return InstallerVerification.SumsUnavailable;
        }

        return string.Equals(published, computedHash, StringComparison.OrdinalIgnoreCase)
            ? InstallerVerification.Verified
            : InstallerVerification.HashMismatch;
    }

    /// <summary>Win32 ERROR_CANCELLED: the user clicked No/Cancel on the UAC
    /// prompt. Nothing changed - the handoff is never retried automatically
    /// (the SmartEnableLauncher constant).</summary>
    private const int Win32ErrorCancelled = 1223;

    /// <summary>
    /// Pure: classifies one handoff launch attempt's outcome from its
    /// exception (null = launched without error) - the SmartEnableLauncher
    /// precedent, UAC-cancel branch included.
    /// </summary>
    public static HandoffLaunchOutcome ClassifyLaunchOutcome(Exception? error) => error switch
    {
        null => HandoffLaunchOutcome.Launched,
        Win32Exception { NativeErrorCode: Win32ErrorCancelled } => HandoffLaunchOutcome.Cancelled,
        _ => HandoffLaunchOutcome.Failed,
    };
}