namespace SsdWatchdog.Updates;

/// <summary>
/// The latest GitHub release, as far as the release check cares about it.
/// <paramref name="TagName"/> is the release tag (e.g. "v0.2.0");
/// <paramref name="HtmlUrl"/> is the release page users can visit.
/// </summary>
public sealed record LatestRelease(string TagName, string HtmlUrl);

/// <summary>
/// Source of "what is the newest release?". The app only ever asks for the
/// latest release via this interface, so the check is fakeable in tests and
/// the real GitHub adapter stays a thin, swappable piece.
/// </summary>
public interface IReleaseFeed
{
    /// <summary>
    /// Fetch the latest release, or <c>null</c> when the answer cannot be
    /// determined (offline, rate-limited, repository has no releases yet).
    /// A null answer must never surface as an error to the user: the check
    /// fails silently by design.
    /// </summary>
    Task<LatestRelease?> FetchLatestAsync(CancellationToken cancellationToken);
}