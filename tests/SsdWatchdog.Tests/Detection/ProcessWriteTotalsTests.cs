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
        // process was last seen): 25 h + the last tick's 10 s step. The
        // process was present in the PREVIOUS batch, so the integration is
        // legitimate (the previous-batch guard only fires on absence).
        double gapSeconds = TimeSpan.FromHours(25).TotalSeconds + 10;
        Assert.Equal(10_000_000 * gapSeconds, chrome.WriteBytes, precision: 6);
    }

    // ---------- bursty writers + instance churn (code-review finding 1) ----------

    [Fact]
    public void AlternatingBurstRateIntegratesTheTrueTotal()
    {
        // A bursty writer: 100 MB/s for one 10 s tick, idle for the next, and
        // so on. PDH's interval average captures each burst exactly (verified
        // against a throwaway PDH probe: rate x interval == actual bytes), so
        // the true total is the sum of the burst ticks. REGRESSION LOCK: this
        // passes on the current formula - it pins the burst behaviour the
        // review question was about (no burst may be lost or inflated).
        var h = new EngineHarness();
        var burst = new ProcessWriteRate[] { new("bursty.exe", 100_000_000) };
        var quiet = new ProcessWriteRate[] { new("bursty.exe", 0) };

        h.Tick(burst); // primes the sample time (no chunk)
        for (var i = 0; i < 5; i++)
        {
            h.Tick(burst); // +1 GB
            h.Tick(quiet); // +0
        }

        var totals = h.Engine.ProcessWriteTotals();
        var entry = Assert.Single(totals);
        Assert.Equal("bursty.exe", entry.ProcessName);
        Assert.Equal(5_000_000_000, entry.WriteBytes, precision: 3); // 5 bursts x 100 MB/s x 10 s
    }

    [Fact]
    public void AProcessReappearingAfterAGapIsPrimedNotIntegratedAtTheStaleBaseline()
    {
        // Instance churn (code-review finding 1): a process vanishes from the
        // batches for a while (a new "#N" instance, a restart, a sampler
        // hiccup) and reappears. The reappearing counter's first read is 0 -
        // the churn interval is already lost at the sampler level - so
        // multiplying the STALE baseline (last seen before the gap) by the
        // current rate would mis-attribute the whole gap to the reappearing
        // instance. The reappear tick must only prime the sample time.
        var h = new EngineHarness();
        var burst = new ProcessWriteRate[] { new("bursty.exe", 100_000_000) };

        h.Tick(burst); // primes
        h.Tick(burst); // chunk: 100 MB/s x 10 s = 1 GB

        h.RunTicks(3); // the process is absent from three batches
        h.Tick(burst); // reappears: primes only - the gap is NOT integrated

        var totals = h.Engine.ProcessWriteTotals();
        var entry = Assert.Single(totals);
        Assert.Equal(1_000_000_000, entry.WriteBytes, precision: 3); // only the pre-gap chunk
    }

    // ---------- mid-day restart: the seeded rolling window (0.1.1) ----------

    [Fact]
    public void SeededRollupRowsContinueTheWindowAfterARestart()
    {
        // The leaderboard's copy says "last 24 hours", but the window was
        // in-memory only: a mid-day restart reset it to zero. Seeded rows
        // (the previous run's flushed process-minute rollups) continue the
        // day's figure instead; chunks carry their true minute stamps, so
        // they age out at their real time.
        var h = new EngineHarness();

        h.Engine.SeedBudgetChunks(
        [
            ("chrome", h.Clock.Now.AddMinutes(-30), 500_000_000),
            ("backup.exe", h.Clock.Now.AddMinutes(-90), 200_000_000),
        ]);

        var totals = h.Engine.ProcessWriteTotals();

        Assert.Equal(2, totals.Count);
        Assert.Equal("chrome", totals[0].ProcessName);
        Assert.Equal(500_000_000, totals[0].WriteBytes, precision: 3);
        Assert.Equal("backup.exe", totals[1].ProcessName);
        Assert.Equal(200_000_000, totals[1].WriteBytes, precision: 3);
    }

    [Fact]
    public void SeededOverBudgetWriterTripsTheBudgetRuleOnTheFirstTick()
    {
        // The deeper half of the seed: the daily budget is an absolute
        // allowance over the rolling window, so a writer already over budget
        // BEFORE the restart must trip on the first tick, not start from zero.
        var config = new DetectionConfig { DailyBudgetBytes = 1_000_000_000 };
        var h = new EngineHarness(config: config);

        h.Engine.SeedBudgetChunks([("chrome", h.Clock.Now.AddMinutes(-10), 2_000_000_000)]);
        h.Tick(processes: [new ProcessWriteRate("chrome", 10_000_000)]);

        var incident = Assert.Single(h.AllIncidents, i => i.Kind == IncidentKind.DailyBudgetExceeded);
        Assert.Equal("daily-budget:chrome", incident.Id);
    }
}