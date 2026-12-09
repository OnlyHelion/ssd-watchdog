using SsdWatchdog.Detection;

namespace SsdWatchdog.Tests.Detection;

/// <summary>
/// The leaderboard projection at the Detection Engine seam (ticket #8):
/// per-process accumulated writes over the rolling 24 h window - the same
/// accumulation the daily-budget rule uses, exposed read-only so the
/// Advanced view's top-writers leaderboard shows every writer's figure.
/// Convention matches the engine tests: scripted observations in, emitted
/// data out - never engine internals.
/// </summary>
public class ProcessWriteTotalsTests
{
    [Fact]
    public void TotalsIntegrateRateOverTimePerProcess()
    {
        var h = new EngineHarness();

        // 3 ticks at 10 s: the first tick primes the per-process sample time,
        // so two 10 s chunks of 10 MB/s accumulate (100 MB each).
        h.RunTicks(3, processes: [new ProcessWriteRate("chrome", 10_000_000)]);

        var totals = h.Engine.ProcessWriteTotals();
        var chrome = Assert.Single(totals);
        Assert.Equal("chrome", chrome.ProcessName);
        Assert.Equal(200_000_000, chrome.WriteBytes, precision: 6);
    }

    [Fact]
    public void TotalsSortDescendingAndCarryEveryWriter()
    {
        var h = new EngineHarness();

        h.RunTicks(3, processes:
        [
            new ProcessWriteRate("chrome", 10_000_000),
            new ProcessWriteRate("ssd-watchdog", 1_000_000),
        ]);

        var totals = h.Engine.ProcessWriteTotals();

        Assert.Equal(2, totals.Count);
        Assert.Equal("chrome", totals[0].ProcessName);      // biggest writer first
        Assert.Equal("ssd-watchdog", totals[1].ProcessName);
    }

    [Fact]
    public void AllowlistedWritersGetTotalsButNeverIncidents()
    {
        // Ticket #7's semantics hold: an allowlisted writer is never named in
        // an incident - but ticket #8's leaderboard still carries its figure
        // (the row wears the grey "Allowlisted" chip).
        var config = new DetectionConfig { Allowlist = [new AllowlistEntry("svchost")] };
        var h = new EngineHarness(config: config);

        h.RunTicks(120, processes: [new ProcessWriteRate("svchost", 50_000_000)], isIdle: true);

        Assert.Empty(h.AllIncidents);

        var totals = h.Engine.ProcessWriteTotals();
        var entry = Assert.Single(totals);
        Assert.Equal("svchost", entry.ProcessName);
        Assert.Equal(50_000_000.0 * 10 * 119, entry.WriteBytes, precision: 3);
    }

    [Fact]
    public void TotalsAreARolling24HourWindow()
    {
        var h = new EngineHarness();

        h.Tick(processes: [new ProcessWriteRate("chrome", 10_000_000)]); // primes (no chunk)
        h.Tick(processes: [new ProcessWriteRate("chrome", 10_000_000)]); // chunk: 10 MB/s x 10 s

        // More than 24 h later: the first chunk falls out of the rolling window.
        h.Clock.Advance(TimeSpan.FromHours(25));
        h.Tick(processes: [new ProcessWriteRate("chrome", 10_000_000)]);

        var totals = h.Engine.ProcessWriteTotals();
        var chrome = Assert.Single(totals);

        // The surviving chunk integrates the whole gap at the observed rate -
        // the engine's documented integration (rate x interval since the
        // process was last seen): 25 h + the last tick's 10 s step.
        double gapSeconds = TimeSpan.FromHours(25).TotalSeconds + 10;
        Assert.Equal(10_000_000 * gapSeconds, chrome.WriteBytes, precision: 6);
    }
}