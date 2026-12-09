using SsdWatchdog.Monitoring;

namespace SsdWatchdog.Tests.Monitoring;

/// <summary>
/// Tests for the Self-footprint accumulator (ticket #6): the pure logic that
/// turns integrated write-rate chunks into "bytes this app wrote today", with
/// the day reset at LOCAL midnight (the footer says "today", in the user's day).
///
/// Seam: scripted (local time, rate, elapsed) chunks in, day totals out.
/// The PDH reading and the persistence wiring are thin adapters around this
/// (no dedicated test surface in v1 - spec: Testing Decisions).
///
/// Timezone note: all tests script a fixed +02:00 offset so "local midnight"
/// is deterministic. Day keys are epoch seconds of local midnight - expected
/// values are hardcoded literals (independent source:
/// 2026-12-09T00:00+02:00 = 2026-12-08T22:00:00Z = 1796767200;
/// 2026-12-10T00:00+02:00 = 2026-12-09T22:00:00Z = 1796853600).
/// </summary>
public class SelfFootprintAccumulatorTests
{
    private static readonly TimeSpan Offset = TimeSpan.FromHours(2);

    private static DateTimeOffset Local(int day, int hour, int minute, int second) =>
        new(2026, 12, day, hour, minute, second, Offset);

    [Fact]
    public void AccumulatesWritesIntoTodaysTotal()
    {
        var accumulator = new SelfFootprintAccumulator();

        // First chunk: 100,000 B/s for 10 s = 1,000,000 bytes.
        accumulator.Add(Local(9, 12, 0, 0), 100_000, TimeSpan.FromSeconds(10));

        // A second chunk later the same local day adds on top.
        accumulator.Add(Local(9, 12, 0, 10), 50_000, TimeSpan.FromSeconds(20));

        Assert.Equal(2_000_000, accumulator.TodayBytes);
    }

    [Fact]
    public void FirstChunkNeverCompletesADay()
    {
        var accumulator = new SelfFootprintAccumulator();

        var completed = accumulator.Add(Local(9, 12, 0, 0), 100_000, TimeSpan.FromSeconds(10));

        Assert.Null(completed);
        Assert.Equal(1_000_000, accumulator.TodayBytes);
    }

    [Fact]
    public void LocalMidnightCompletesThePreviousDayAndResetsTodaysTotal()
    {
        var accumulator = new SelfFootprintAccumulator();

        // 60 s of writing ending at 23:59:30 - all within Dec 9.
        accumulator.Add(Local(9, 23, 59, 30), 100_000, TimeSpan.FromSeconds(60));
        Assert.Equal(6_000_000, accumulator.TodayBytes);

        // Next chunk spans midnight: 30 s of Dec 9, then 30 s of Dec 10.
        var completed = accumulator.Add(Local(10, 0, 0, 30), 100_000, TimeSpan.FromSeconds(60));

        Assert.NotNull(completed);
        Assert.Equal(1_796_767_200, completed!.Value.DayStartUtcEpochSeconds); // Dec 9 00:00 +02:00
        Assert.Equal(9_000_000, completed.Value.WriteBytes); // 60 s + 30 s at 100 kB/s
        Assert.Equal(3_000_000, accumulator.TodayBytes); // the 30 s after midnight
    }

    [Fact]
    public void SeededTodaysTotalSurvivesAsTheStartingPoint()
    {
        // Restart mid-day: the meter seeds today's total from the store
        // (persisted before the previous run ended).
        var accumulator = new SelfFootprintAccumulator();
        accumulator.SeedToday(42_000_000);

        accumulator.Add(Local(9, 12, 0, 0), 100_000, TimeSpan.FromSeconds(10));

        Assert.Equal(43_000_000, accumulator.TodayBytes);
    }
}