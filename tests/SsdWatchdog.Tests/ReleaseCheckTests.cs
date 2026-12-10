using SsdWatchdog.Updates;
using Xunit;

namespace SsdWatchdog.Tests;

/// <summary>
/// Tests for the lightweight release-check notice (ticket 9 seam).
///
/// The seam is <see cref="ReleaseChecker"/> against a fake <see cref="IReleaseFeed"/>:
/// given the installed version and what the feed reports, the checker must decide
/// whether to show a "new version available" notice - and must fail silently on
/// anything other than a clear newer version (rate limits, offline, no releases).
/// The spec forbids auto-update/patching: the only output is a notice decision.
/// </summary>
public class ReleaseCheckTests
{
    private sealed class FakeReleaseFeed : IReleaseFeed
    {
        private readonly Func<CancellationToken, Task<LatestRelease?>> _fetch;

        public FakeReleaseFeed(LatestRelease? result)
        {
            _fetch = _ => Task.FromResult(result);
        }

        public FakeReleaseFeed(Func<CancellationToken, Task<LatestRelease?>> fetch)
        {
            _fetch = fetch;
        }

        public Task<LatestRelease?> FetchLatestAsync(CancellationToken cancellationToken) => _fetch(cancellationToken);
    }

    [Fact]
    public async Task NewerTagYieldsUpdateAvailableWithVersionAndUrl()
    {
        var feed = new FakeReleaseFeed(new LatestRelease(
            "v0.2.0",
            "https://github.com/OnlyHelion/ssd-watchdog/releases/tag/v0.2.0"));

        var check = await ReleaseChecker.CheckAsync(feed, "0.1.0", CancellationToken.None);

        Assert.Equal(UpdateCheckOutcome.UpdateAvailable, check.Outcome);
        Assert.Equal("0.2.0", check.LatestVersion);
        Assert.Equal("https://github.com/OnlyHelion/ssd-watchdog/releases/tag/v0.2.0", check.ReleaseUrl);
        // Ticket #28: the handoff downloads from the release tag - the
        // checker carries it through (the feed interface itself is unchanged).
        Assert.Equal("v0.2.0", check.TagName);
    }

    [Fact]
    public async Task SameVersionIsUpToDateNotAnUpdate()
    {
        // The installed version is "0.1.0" (assembly version 0.1.0.0-style);
        // the tag "v0.1.0" must not read as older or newer.
        var feed = new FakeReleaseFeed(new LatestRelease("v0.1.0", "https://example.test/r/v0.1.0"));

        var check = await ReleaseChecker.CheckAsync(feed, "0.1.0", CancellationToken.None);

        Assert.Equal(UpdateCheckOutcome.UpToDate, check.Outcome);
    }

    [Fact]
    public async Task OlderTagIsUpToDate()
    {
        var feed = new FakeReleaseFeed(new LatestRelease("v0.0.9", "https://example.test/r/v0.0.9"));

        var check = await ReleaseChecker.CheckAsync(feed, "0.1.0", CancellationToken.None);

        Assert.Equal(UpdateCheckOutcome.UpToDate, check.Outcome);
    }

    [Fact]
    public async Task MissingVersionPartsCompareAsZero()
    {
        // "0.2" must beat "0.1.9" (0.2.0 > 0.1.9) and equal "0.2.0".
        var newerFeed = new FakeReleaseFeed(new LatestRelease("0.2", "https://example.test/r/0.2"));
        var newer = await ReleaseChecker.CheckAsync(newerFeed, "0.1.9", CancellationToken.None);
        Assert.Equal(UpdateCheckOutcome.UpdateAvailable, newer.Outcome);

        var equalFeed = new FakeReleaseFeed(new LatestRelease("0.2", "https://example.test/r/0.2"));
        var equal = await ReleaseChecker.CheckAsync(equalFeed, "0.2.0", CancellationToken.None);
        Assert.Equal(UpdateCheckOutcome.UpToDate, equal.Outcome);
    }

    [Theory]
    [InlineData("nightly")]
    [InlineData("")]
    [InlineData("v")]
    [InlineData("release-2026")]
    public async Task UnparseableTagFailsSilently(string tag)
    {
        var feed = new FakeReleaseFeed(new LatestRelease(tag, "https://example.test/r"));

        var check = await ReleaseChecker.CheckAsync(feed, "0.1.0", CancellationToken.None);

        Assert.Equal(UpdateCheckOutcome.Unavailable, check.Outcome);
        Assert.Null(check.LatestVersion);
    }

    [Fact]
    public async Task FeedWithoutAnswerFailsSilently()
    {
        // null = rate-limited / offline / no releases yet: never an error, never a notice.
        var feed = new FakeReleaseFeed((LatestRelease?)null);

        var check = await ReleaseChecker.CheckAsync(feed, "0.1.0", CancellationToken.None);

        Assert.Equal(UpdateCheckOutcome.Unavailable, check.Outcome);
    }

    [Fact]
    public async Task FeedThatThrowsFailsSilently()
    {
        var feed = new FakeReleaseFeed(_ => throw new HttpRequestException("offline"));

        var check = await ReleaseChecker.CheckAsync(feed, "0.1.0", CancellationToken.None);

        Assert.Equal(UpdateCheckOutcome.Unavailable, check.Outcome);
    }

    [Fact]
    public async Task CancellationFailsSilently()
    {
        var feed = new FakeReleaseFeed(_ => throw new OperationCanceledException());

        var check = await ReleaseChecker.CheckAsync(feed, "0.1.0", CancellationToken.None);

        Assert.Equal(UpdateCheckOutcome.Unavailable, check.Outcome);
    }
}