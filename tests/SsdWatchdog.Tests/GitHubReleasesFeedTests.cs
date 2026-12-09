using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using SsdWatchdog.Updates;
using Xunit;

namespace SsdWatchdog.Tests;

/// <summary>
/// Tests for the real feed adapter behind <see cref="IReleaseFeed"/>.
///
/// Behaviour at the seam: what HTTP response comes back, what the adapter
/// reports (or silently declines to). Scripted through a fake handler so no
/// network is touched. Covers the brief's explicit requirements: a distinct
/// User-Agent, ETag reuse (304 -> cached release), and silence on 403/429.
/// </summary>
public class GitHubReleasesFeedTests
{
    private const string TagUrl = "https://github.com/OnlyHelion/ssd-watchdog/releases/tag/v0.2.0";

    private const string ReleaseJson = """
        {"tag_name":"v0.2.0","name":"v0.2.0","html_url":"https://github.com/OnlyHelion/ssd-watchdog/releases/tag/v0.2.0","draft":false,"prerelease":false}
        """;

    private sealed class FakeHandler : HttpMessageHandler
    {
        private readonly Queue<Func<HttpRequestMessage, HttpResponseMessage>> _respond = new();

        public List<HttpRequestMessage> Requests { get; } = [];

        public void Enqueue(Func<HttpRequestMessage, HttpResponseMessage> respond) => _respond.Enqueue(respond);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            // Snapshot the headers now: the adapter disposes the request afterwards.
            var snapshot = new HttpRequestMessage(request.Method, request.RequestUri);
            foreach (var header in request.Headers)
            {
                snapshot.Headers.TryAddWithoutValidation(header.Key, header.Value);
            }

            Requests.Add(snapshot);
            return Task.FromResult(_respond.Dequeue()(request));
        }
    }

    private static (GitHubReleasesFeed feed, FakeHandler handler) CreateFeed()
    {
        var handler = new FakeHandler();
        var http = new HttpClient(handler);
        return (new GitHubReleasesFeed(http, "9.9.9-test"), handler);
    }

    private static HttpResponseMessage Json(string body, string? eTag = null)
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json"),
        };
        if (eTag is not null)
        {
            response.Headers.ETag = new EntityTagHeaderValue(eTag);
        }

        return response;
    }

    [Fact]
    public async Task ParsesTagNameAndHtmlUrl()
    {
        var (feed, handler) = CreateFeed();
        handler.Enqueue(_ => Json(ReleaseJson));

        var latest = await feed.FetchLatestAsync(CancellationToken.None);

        Assert.NotNull(latest);
        Assert.Equal("v0.2.0", latest!.TagName);
        Assert.Equal(TagUrl, latest.HtmlUrl);
    }

    [Fact]
    public async Task TargetsTheLatestReleaseEndpointWithADistinctUserAgent()
    {
        var (feed, handler) = CreateFeed();
        handler.Enqueue(_ => Json(ReleaseJson));

        await feed.FetchLatestAsync(CancellationToken.None);

        var request = Assert.Single(handler.Requests);
        Assert.Equal("https://api.github.com/repos/OnlyHelion/ssd-watchdog/releases/latest", request.RequestUri!.ToString());
        var userAgent = Assert.Single(request.Headers.GetValues("User-Agent"));
        Assert.StartsWith("SSD-Watchdog/", userAgent);
        Assert.DoesNotContain("GitHub/", userAgent); // not impersonating another client
    }

    [Fact]
    public async Task ReusesEtagAndReturnsCachedReleaseOn304()
    {
        var (feed, handler) = CreateFeed();
        handler.Enqueue(_ => Json(ReleaseJson, eTag: "\"abc123\""));
        handler.Enqueue(request =>
        {
            // Second call must carry the cached ETag as If-None-Match.
            var ifNoneMatch = Assert.Single(request.Headers.GetValues("If-None-Match"));
            Assert.Equal("\"abc123\"", ifNoneMatch);
            return new HttpResponseMessage(HttpStatusCode.NotModified);
        });

        var first = await feed.FetchLatestAsync(CancellationToken.None);
        var second = await feed.FetchLatestAsync(CancellationToken.None);

        Assert.NotNull(first);
        Assert.Equal(first, second);
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task NoEtagSentOnFirstCall()
    {
        var (feed, handler) = CreateFeed();
        handler.Enqueue(_ => Json(ReleaseJson));

        await feed.FetchLatestAsync(CancellationToken.None);

        Assert.False(handler.Requests[0].Headers.Contains("If-None-Match"));
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)] // 403: rate limit (anonymous: 60 req/hr/IP)
    [InlineData((HttpStatusCode)429)]     // 429: rate limit
    [InlineData(HttpStatusCode.NotFound)] // 404: repository has no releases yet
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task UnusableResponsesFailSilentlyWithNull(HttpStatusCode status)
    {
        var (feed, handler) = CreateFeed();
        handler.Enqueue(_ => new HttpResponseMessage(status));

        var latest = await feed.FetchLatestAsync(CancellationToken.None);

        Assert.Null(latest);
    }

    [Fact]
    public async Task MalformedJsonFailsSilentlyWithNull()
    {
        var (feed, handler) = CreateFeed();
        handler.Enqueue(_ => Json("not json at all"));

        var latest = await feed.FetchLatestAsync(CancellationToken.None);

        Assert.Null(latest);
    }
}