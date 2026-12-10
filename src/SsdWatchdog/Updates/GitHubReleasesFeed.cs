using System.Net;
using System.Net.Http;
using System.Text.Json;

namespace SsdWatchdog.Updates;

/// <summary>
/// The real <see cref="IReleaseFeed"/>: the public GitHub Releases API for
/// OnlyHelion/ssd-watchdog, unauthenticated (the repo is public).
///
/// Design rules from the spec and the rate-limit docs:
///   - the check is rare (startup + on demand), so the anonymous 60 req/hr/IP
///     limit is ample; anything that says "no" (403/429 rate limits, 404 before
///     the first release, offline, malformed body) resolves to null and the
///     caller stays silent;
///   - a distinct User-Agent identifies this client to GitHub;
///   - repeat checks reuse the last ETag via If-None-Match, so an unchanged
///     release costs a cheap 304.
/// </summary>
public sealed class GitHubReleasesFeed : IReleaseFeed
{
    /// <summary>
    /// The only API endpoint the app contacts (spec): the latest-release query.
    /// Ticket #28's update handoff also downloads release assets - from this
    /// same repo's release pages (<see cref="UpdateHandoff.AssetDownloadUrl"/>),
    /// never from anywhere else.
    /// </summary>
    public const string LatestReleaseApiUrl =
        "https://api.github.com/repos/OnlyHelion/ssd-watchdog/releases/latest";

    private readonly HttpClient _http;
    private readonly string _userAgent;

    private string? _eTag;
    private LatestRelease? _cached;

    public GitHubReleasesFeed(HttpClient http, string appVersion)
    {
        _http = http;
        _userAgent = UserAgentFor(appVersion);
    }

    /// <summary>The distinct User-Agent this client sends to GitHub.</summary>
    public static string UserAgentFor(string appVersion) => $"SSD-Watchdog/{appVersion}";

    public async Task<LatestRelease?> FetchLatestAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, LatestReleaseApiUrl);
            request.Headers.UserAgent.ParseAdd(_userAgent);
            if (_eTag is not null)
            {
                request.Headers.TryAddWithoutValidation("If-None-Match", _eTag);
            }

            using var response = await _http.SendAsync(request, cancellationToken);

            if (response.StatusCode == HttpStatusCode.NotModified)
            {
                // Cached release is still the latest; the ETag said so.
                return _cached;
            }

            if (!response.IsSuccessStatusCode)
            {
                // 403/429 (rate limit), 404 (no releases yet), 5xx: fail silently.
                return null;
            }

            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            var parsed = TryParseRelease(body);
            if (parsed is null)
            {
                return null;
            }

            _cached = parsed;
            if (response.Headers.ETag is { } eTag)
            {
                _eTag = eTag.Tag;
            }

            return _cached;
        }
        catch
        {
            // Offline, timeout, cancellation, malformed response: fail silently.
            return null;
        }
    }

    private static LatestRelease? TryParseRelease(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            if (!root.TryGetProperty("tag_name", out var tagElement) || tagElement.ValueKind != JsonValueKind.String)
            {
                return null;
            }

            if (!root.TryGetProperty("html_url", out var urlElement) || urlElement.ValueKind != JsonValueKind.String)
            {
                return null;
            }

            var tagName = tagElement.GetString();
            var htmlUrl = urlElement.GetString();
            if (string.IsNullOrEmpty(tagName) || string.IsNullOrEmpty(htmlUrl))
            {
                return null;
            }

            return new LatestRelease(tagName, htmlUrl);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}