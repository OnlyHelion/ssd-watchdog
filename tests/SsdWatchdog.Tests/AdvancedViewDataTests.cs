using SsdWatchdog;
using SsdWatchdog.Detection;
using SsdWatchdog.Monitoring;
using Xunit;

namespace SsdWatchdog.Tests;

/// <summary>
/// Tests for the Advanced view's projection seam (ticket #8): the pure
/// shaping of one <see cref="UiSnapshot"/> into the dashboard's view-models.
/// The XAML is verified by hand/UI automation (the engine-seam-only testing
/// decision); everything here is plain logic over the same immutable payload
/// the monitor thread publishes.
/// </summary>
public class AdvancedViewDataTests
{
    private static UiSnapshot Snapshot(
        LiveWritesSnapshot live,
        IReadOnlyList<ProcessWriteTotal> totals) =>
        new(
            new DetectionResult(DateTimeOffset.UtcNow, [], [], []),
            true,
            null,
            live,
            totals,
            [],
            [],
            []);

    [Fact]
    public void WriterRowPairsWithItsOwnInstanceLiveRate()
    {
        // The sampler reports one entry per PDH instance: "msedge#23" writes
        // while a sibling instance "msedge" is idle. The row for #23 must show
        // #23's rate - a normalised (family) key would let the idle sibling
        // win the lookup and render a false 0.0 against a writing row.
        var live = new LiveWritesSnapshot(
            [
                new ProcessWriteRate("msedge#23", 300_000),
                new ProcessWriteRate("msedge", 0),
            ],
            false,
            DateTimeOffset.UtcNow);

        var data = AdvancedViewData.Build(
            Snapshot(live, [new ProcessWriteTotal("msedge#23", 2_500_000)]),
            _ => null);

        var row = Assert.Single(data.Writers);
        Assert.Equal("msedge#23", row.Name);
        Assert.Equal("0.3", row.MbPerSecText);
    }

    [Fact]
    public void WriterRowShowsZeroWhenItsOwnInstanceIsNotWritingNow()
    {
        // The row exists (rolling-window total) but this tick's live list has
        // no entry for that exact instance: the honest figure is 0.0, never
        // a sibling's rate.
        var live = new LiveWritesSnapshot(
            [new ProcessWriteRate("chrome", 9_000_000)],
            false,
            DateTimeOffset.UtcNow);

        var data = AdvancedViewData.Build(
            Snapshot(live, [new ProcessWriteTotal("msedge#23", 2_500_000)]),
            _ => null);

        var row = Assert.Single(data.Writers);
        Assert.Equal("0.0", row.MbPerSecText);
    }

    [Fact]
    public void WriterRowCarriesIdleHighlightFromTheCompositeSignal()
    {
        // "Writing while idle" is amber: the row's flag rides the snapshot's
        // composite idle signal plus a non-zero rate for that instance.
        var live = new LiveWritesSnapshot(
            [new ProcessWriteRate("chrome", 9_000_000)],
            true,
            DateTimeOffset.UtcNow);

        var data = AdvancedViewData.Build(
            Snapshot(live, [new ProcessWriteTotal("chrome", 2_500_000)]),
            _ => null);

        var row = Assert.Single(data.Writers);
        Assert.True(row.IsWritingWhileIdle);
        Assert.True(row.BarIsIdle);
    }
}