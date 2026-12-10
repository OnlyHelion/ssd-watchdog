using SsdWatchdog.DeepScan;

namespace SsdWatchdog.Tests.DeepScan;

/// <summary>
/// The collector's bounded restart-gap buffer (ticket #24 lifecycle: "the
/// collector outlives app restarts within a session (the app reconnects)").
/// While no client is connected the collector still decodes and correlates;
/// this buffer holds the semantic events (bounded by age AND count) so a short
/// app restart loses no attribution, and a long one cannot grow the collector
/// without bound. Pure logic - no pipes, no ETW.
/// </summary>
public class SemanticEventBufferTests
{
    private static SemanticWriteEvent Write(string path, long bytes, DateTimeOffset when) =>
        new("chrome", path, bytes, when);

    [Fact]
    public void EventsAccumulateWhileNobodyIsConnected()
    {
        var buffer = new SemanticEventBuffer(TimeSpan.FromMinutes(1), 1000);
        DateTimeOffset t = DateTimeOffset.UtcNow;
        buffer.Add(Write(@"C:\a", 10, t));
        buffer.Add(Write(@"C:\b", 20, t.AddSeconds(1)));
        Assert.Equal(2, buffer.Count);
    }

    [Fact]
    public void DrainHandsBackEverythingInOrderAndEmptiesTheBuffer()
    {
        var buffer = new SemanticEventBuffer(TimeSpan.FromMinutes(1), 1000);
        DateTimeOffset t = DateTimeOffset.UtcNow;
        buffer.Add(Write(@"C:\a", 10, t));
        buffer.Add(Write(@"C:\b", 20, t.AddSeconds(1)));

        IReadOnlyList<SemanticWriteEvent> drained = buffer.Drain();

        Assert.Equal(2, drained.Count);
        Assert.Equal(@"C:\a", drained[0].FilePath);
        Assert.Equal(@"C:\b", drained[1].FilePath);
        Assert.Equal(0, buffer.Count);
    }

    [Fact]
    public void DrainingAnEmptyBufferIsSilent()
    {
        var buffer = new SemanticEventBuffer(TimeSpan.FromMinutes(1), 1000);
        Assert.Empty(buffer.Drain());
        Assert.Equal(0, buffer.Count);
    }

    [Fact]
    public void EventsOlderThanTheAgeBoundAreEvicted()
    {
        // A long outage must not grow the collector: once an event is older
        // than the age bound it is dropped (attribution is best-effort).
        var buffer = new SemanticEventBuffer(TimeSpan.FromSeconds(30), 1000);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        buffer.Add(Write(@"C:\old", 10, now.AddSeconds(-60))); // stale
        buffer.Add(Write(@"C:\fresh", 20, now.AddSeconds(-5)));

        buffer.Trim(now);

        Assert.Equal(1, buffer.Count);
        IReadOnlyList<SemanticWriteEvent> drained = buffer.Drain();
        Assert.Equal(@"C:\fresh", drained[0].FilePath);
    }

    [Fact]
    public void OverTheCountBoundEvictsTheOldest()
    {
        // The count bound is the second guard: a flood within the age window
        // still stays bounded, oldest-first.
        var buffer = new SemanticEventBuffer(TimeSpan.FromMinutes(10), 3);
        DateTimeOffset t = DateTimeOffset.UtcNow;
        buffer.Add(Write(@"C:\1", 1, t.AddSeconds(-3)));
        buffer.Add(Write(@"C:\2", 2, t.AddSeconds(-2)));
        buffer.Add(Write(@"C:\3", 3, t.AddSeconds(-1)));
        buffer.Add(Write(@"C:\4", 4, t)); // 4 > bound 3 -> evict oldest (C:\1)

        buffer.Trim(t);

        Assert.Equal(3, buffer.Count);
        IReadOnlyList<SemanticWriteEvent> drained = buffer.Drain();
        Assert.Equal(["C:\\2", "C:\\3", "C:\\4"], drained.Select(e => e.FilePath));
    }

    [Fact]
    public void TrimWithNothingOverTheBoundsKeepsEverything()
    {
        var buffer = new SemanticEventBuffer(TimeSpan.FromMinutes(1), 1000);
        DateTimeOffset t = DateTimeOffset.UtcNow;
        buffer.Add(Write(@"C:\a", 10, t.AddSeconds(-10)));
        buffer.Add(Write(@"C:\b", 20, t));

        buffer.Trim(t);

        Assert.Equal(2, buffer.Count);
    }

    [Fact]
    public void TheAgeBoundIsInclusiveAtTheEdge()
    {
        // An event exactly at the age bound is still kept (eviction is strictly
        // older-than), matching the aggregator's exclusive-edge convention.
        var buffer = new SemanticEventBuffer(TimeSpan.FromSeconds(30), 1000);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        buffer.Add(Write(@"C:\edge", 10, now.AddSeconds(-30))); // exactly at the bound

        buffer.Trim(now);

        Assert.Equal(1, buffer.Count);
    }
}