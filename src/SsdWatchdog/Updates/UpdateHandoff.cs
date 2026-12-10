using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;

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
/// or the verified installer (ticket #28). The shared launch classification
/// (<see cref="LaunchClassifier"/>, code-review finding), UAC-cancel branch
/// included, mapped onto this domain's outcome.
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

    /// <summary>
    /// Pure: classifies one handoff launch attempt's outcome from its
    /// exception (null = launched without error) - the ONE shared
    /// classification (<see cref="LaunchClassifier"/>, code-review finding:
    /// the Win32 ERROR_CANCELLED const + switch lived 3x) mapped onto this
    /// domain's outcome, UAC-cancel branch included.
    /// </summary>
    public static HandoffLaunchOutcome ClassifyLaunchOutcome(Exception? error) =>
        LaunchClassifier.Classify(error) switch
        {
            LaunchClassifier.Outcome.Launched => HandoffLaunchOutcome.Launched,
            LaunchClassifier.Outcome.Cancelled => HandoffLaunchOutcome.Cancelled,
            _ => HandoffLaunchOutcome.Failed,
        };

    // ---------- adapters (manual-verified only - no test ever downloads,
    // hashes a release, or launches an installer; the UAC precedent) ----------

    /// <summary>
    /// Where a handoff download lands: the app's temp folder, not the app's
    /// data folder - a downloaded installer is transient work, and the next
    /// handoff simply overwrites it.
    /// </summary>
    public static string DownloadFolder =>
        Path.Combine(Path.GetTempPath(), "SSD Watchdog", "updates");

    /// <summary>
    /// Adapter: fetches the release installer asset and the release's
    /// SHA256SUMS.txt into <see cref="DownloadFolder"/>, hashes the download,
    /// and decides with the PURE <see cref="Verify"/>. Only
    /// <see cref="InstallerHandoffOutcome.Verified"/> comes back launch-ready;
    /// every other outcome sends the caller to the release page (ticket
    /// #28's fallback). An app-shutdown cancellation propagates; anything
    /// else fails the attempt honestly.
    /// </summary>
    public static async Task<InstallerHandoffResult> DownloadAndVerifyAsync(
        string tag,
        string version,
        HttpClient http,
        CancellationToken cancellationToken)
    {
        var assetName = InstallerAssetName(version);
        var installerPath = Path.Combine(DownloadFolder, assetName);
        var sumsPath = Path.Combine(DownloadFolder, "SHA256SUMS.txt");

        try
        {
            Directory.CreateDirectory(DownloadFolder);

            // The installer first: a failed download never touches the sums.
            if (!await DownloadToFileAsync(http, AssetDownloadUrl(tag, assetName), installerPath, cancellationToken))
            {
                return new InstallerHandoffResult(InstallerHandoffOutcome.DownloadFailed, null);
            }

            // The sums: unobtainable fails closed (SumsUnavailable), never a
            // blind launch.
            if (!await DownloadToFileAsync(http, SumsDownloadUrl(tag), sumsPath, cancellationToken))
            {
                return new InstallerHandoffResult(InstallerHandoffOutcome.SumsUnavailable, installerPath);
            }

            Sha256Sums? sums;
            using (var reader = new StreamReader(sumsPath))
            {
                var sumsText = await reader.ReadToEndAsync(cancellationToken);
                sums = Sha256Sums.TryParse(sumsText, out var parsed) ? parsed : null;
            }

            var computedHash = await ComputeSha256Async(installerPath, cancellationToken);
            var verification = Verify(assetName, computedHash, sums);
            return new InstallerHandoffResult(
                verification switch
                {
                    InstallerVerification.Verified => InstallerHandoffOutcome.Verified,
                    InstallerVerification.HashMismatch => InstallerHandoffOutcome.HashMismatch,
                    _ => InstallerHandoffOutcome.SumsUnavailable,
                },
                installerPath);
        }
        catch (OperationCanceledException)
        {
            // App shutting down mid-download: propagate - the caller stays silent.
            throw;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[ssd-watchdog] update handoff download/verify failed: {ex.Message}");
            return new InstallerHandoffResult(InstallerHandoffOutcome.DownloadFailed, null);
        }
    }

    /// <summary>
    /// Adapter: launches the VERIFIED installer. No runas verb - the
    /// installer is per-user; SmartScreen and any UAC prompt are the user's
    /// to confirm (ticket #28: the app never patches itself). Never throws:
    /// the outcome is classified, the UAC-cancel branch included, and the
    /// caller treats anything but <see cref="HandoffLaunchOutcome.Launched"/>
    /// as "nothing changed" (the user may retry by clicking; the app never
    /// retries automatically).
    /// </summary>
    public static HandoffLaunchOutcome LaunchInstaller(string installerPath)
    {
        try
        {
            using Process? process = Process.Start(new ProcessStartInfo
            {
                FileName = installerPath,
                UseShellExecute = true,
            });
            return HandoffLaunchOutcome.Launched;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[ssd-watchdog] verified installer launch failed: {ex.Message}");
            return ClassifyLaunchOutcome(ex);
        }
    }

    private static async Task<bool> DownloadToFileAsync(
        HttpClient http,
        string url,
        string destinationPath,
        CancellationToken cancellationToken)
    {
        try
        {
            using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                // 404 (asset missing), 403/429 (rate limit), 5xx: fail this attempt.
                return false;
            }

            await using var source = await response.Content.ReadAsStreamAsync(cancellationToken);
            await using var target = File.Create(destinationPath);
            await source.CopyToAsync(target, cancellationToken);
            return true;
        }
        catch (HttpRequestException)
        {
            // Offline at click time, DNS, reset: the caller falls back to the release page.
            return false;
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // The HttpClient's timeout, not an app shutdown: fail the attempt.
            return false;
        }
    }

    private static async Task<string> ComputeSha256Async(string filePath, CancellationToken cancellationToken)
    {
        await using var stream = File.OpenRead(filePath);
        return Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, cancellationToken));
    }
}

/// <summary>
/// The outcome of one download-and-verify attempt for the release installer
/// (ticket #28). Only <see cref="Verified"/> earns the launch; every other
/// outcome falls back to opening the release page - never a blind launch.
/// </summary>
public enum InstallerHandoffOutcome
{
    /// <summary>Downloaded and verified against the published sums - launch-ready.</summary>
    Verified,

    /// <summary>The download itself failed (offline at click time, 404, ...).</summary>
    DownloadFailed,

    /// <summary>Downloaded, but the hash does not match the published sum: do NOT launch.</summary>
    HashMismatch,

    /// <summary>The published sums could not be obtained or parsed, or do not
    /// list the asset (fail-closed): do NOT launch.</summary>
    SumsUnavailable,
}

/// <summary>
/// One download-and-verify attempt's result (ticket #28): the outcome plus,
/// when the installer was downloaded, the file it landed in.
/// </summary>
public sealed record InstallerHandoffResult(InstallerHandoffOutcome Outcome, string? InstallerPath);