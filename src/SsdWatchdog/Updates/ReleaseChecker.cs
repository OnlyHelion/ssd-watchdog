namespace SsdWatchdog.Updates;

/// <summary>
/// The lightweight "new version available" check (spec: Distribution and updates).
///
/// Pure decision logic on top of an injected <see cref="IReleaseFeed"/>: it compares
/// the newest release tag against the installed version and decides whether to show
/// a notice. Any uncertainty - rate limit, offline, no releases yet, unparseable tag -
/// resolves to <see cref="UpdateCheckOutcome.Unavailable"/> so the app never nags
/// and never shows an error. The check itself still decides notice-vs-silence only:
/// what the notice's button DOES (ticket #28's winget upgrade or verified installer
/// download) is selected by <see cref="UpdateActionSelector"/> - and the app never
/// patches itself on any path.
/// </summary>
public static class ReleaseChecker
{
    /// <summary>
    /// Compare the feed's latest release against <paramref name="installedVersion"/>
    /// (e.g. "0.1.0"). A tag like "v0.2.0" is read as version 0.2.0.
    /// </summary>
    public static async Task<UpdateCheck> CheckAsync(
        IReleaseFeed feed,
        string installedVersion,
        CancellationToken cancellationToken)
    {
        LatestRelease? latest;
        try
        {
            latest = await feed.FetchLatestAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            // App shutting down mid-check: silent, like every other non-answer.
            return UpdateCheck.Unavailable;
        }
        catch
        {
            // The feed must fail silently (403/429 rate limits, offline, ...).
            return UpdateCheck.Unavailable;
        }

        if (latest is null || !TryParseVersion(latest.TagName, out var latestParts))
        {
            return UpdateCheck.Unavailable;
        }

        if (!TryParseVersion(installedVersion, out var installedParts))
        {
            // The app's own version is malformed: nothing sensible to compare.
            return UpdateCheck.Unavailable;
        }

        if (IsNewer(latestParts, installedParts))
        {
            // Ticket #28: the tag rides along for the update handoff's asset
            // URLs (the check itself still decides notice-vs-silence only).
            return new UpdateCheck(UpdateCheckOutcome.UpdateAvailable, FormatVersion(latestParts), latest.HtmlUrl, latest.TagName);
        }

        return new UpdateCheck(UpdateCheckOutcome.UpToDate, FormatVersion(latestParts), latest.HtmlUrl);
    }

    /// <summary>
    /// Parse a version string such as "v0.2.0" (optional leading v/V) or "0.2" into
    /// its numeric parts. Fails for anything that is not dot-separated integers.
    /// </summary>
    internal static bool TryParseVersion(string version, out int[] parts)
    {
        parts = [];
        if (string.IsNullOrWhiteSpace(version))
        {
            return false;
        }

        var text = version.Trim();
        if (text.Length > 0 && (text[0] == 'v' || text[0] == 'V'))
        {
            text = text[1..];
        }

        if (text.Length == 0)
        {
            return false;
        }

        var segments = text.Split('.');
        var parsed = new int[segments.Length];
        for (var i = 0; i < segments.Length; i++)
        {
            if (!int.TryParse(segments[i], out parsed[i]) || parsed[i] < 0)
            {
                parts = [];
                return false;
            }
        }

        parts = parsed;
        return true;
    }

    /// <summary>
    /// Component-wise "is a newer than b", padding missing components with zero
    /// (so "0.2" equals "0.2.0" and "0.2.0.0").
    /// </summary>
    internal static bool IsNewer(int[] a, int[] b)
    {
        var length = Math.Max(a.Length, b.Length);
        for (var i = 0; i < length; i++)
        {
            var av = i < a.Length ? a[i] : 0;
            var bv = i < b.Length ? b[i] : 0;
            if (av != bv)
            {
                return av > bv;
            }
        }

        return false;
    }

    private static string FormatVersion(int[] parts) => string.Join('.', parts.Select(p => p.ToString()));
}