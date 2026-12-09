using SsdWatchdog.Detection;

namespace SsdWatchdog.Tests.Detection;

/// <summary>
/// Detection Engine tests at the single confirmed seam (spec: Testing Decisions).
///
/// Everything is driven through the engine's public boundary: scripted
/// observations + a fake clock in, emitted Incidents/Alerts/DriveStatuses out.
/// Values are decimal SI (1 MB = 1,000,000 B) per the engine's documented
/// convention.
/// </summary>
public class DetectionEngineTests
{
    private const double OneMBps = 1_000_000; // spec default: ~1 MB/s idle write threshold

    // ---------- Slice 1: baseline ----------

    [Fact]
    public void QuietDriveStaysHealthyWithNoIncidentsOrAlerts()
    {
        var h = new EngineHarness();

        var result = h.Tick(
            processes: [new ProcessWriteRate("svchost.exe", 2_048)],
            drives: [new DriveWriteRate("C:", 2_048)],
            isIdle: true);

        Assert.Empty(result.NewIncidents);
        Assert.Empty(result.Alerts);
        var status = Assert.Single(result.DriveStatuses);
        Assert.Equal("C:", status.Drive);
        Assert.Equal(DriveState.Healthy, status.State);
        Assert.Empty(h.Engine.ActiveIncidents);
    }

    [Fact]
    public void ConfigDefaultsMatchTheSpecNumbers()
    {
        // Spec Detection model: ~1 MB/s sustained for ~10 min, ~100 GB/day budget.
        var d = DetectionConfig.Defaults;
        Assert.Equal(1_000_000, d.IdleWriteRateThresholdBytesPerSecond);
        Assert.Equal(TimeSpan.FromMinutes(10), d.SustainedIdleWriteDuration);
        Assert.Equal(100_000_000_000, d.DailyBudgetBytes);
    }

    // ---------- Slice 2: sustained idle write rule (threshold + duration) ----------

    [Fact]
    public void SustainedWriteAtThresholdForExactlyTheDurationRaisesOneIncident()
    {
        var h = new EngineHarness();
        var processes = new[] { new ProcessWriteRate("chrome.exe", 500_000) };
        var drives = new[] { new DriveWriteRate("C:", OneMBps) };

        // 10 min = 60 ticks of 10 s; the sustained window starts on the first
        // eligible tick, so the earliest fire is the 61st tick (exactly 10:00).
        h.RunTicks(60, processes, drives);
        Assert.Empty(h.AllIncidents);
        Assert.Empty(h.AllAlerts);

        h.Tick(processes, drives);

        var incident = Assert.Single(h.AllIncidents);
        Assert.Equal(IncidentKind.SustainedIdleWrite, incident.Kind);
        Assert.Equal("C:", incident.Subject);
        Assert.Equal("C:", incident.Drive);
        Assert.Equal("chrome.exe", incident.TopWriterProcess);

        // Exactly one notification per incident (spec user story 17).
        var alert = Assert.Single(h.AllAlerts);
        Assert.Same(incident, alert.Incident);
    }

    [Fact]
    public void WriteWellAboveThresholdStillNeedsTheFullDuration()
    {
        var h = new EngineHarness();
        var processes = new[] { new ProcessWriteRate("huge.exe", 6_000_000) };
        var drives = new[] { new DriveWriteRate("C:", 5 * OneMBps) };

        h.RunTicks(60, processes, drives);
        Assert.Empty(h.AllIncidents);

        h.Tick(processes, drives);
        var incident = Assert.Single(h.AllIncidents);
        Assert.Equal("huge.exe", incident.TopWriterProcess);
    }

    [Fact]
    public void WriteJustBelowThresholdNeverRaisesAnIncident()
    {
        var h = new EngineHarness();
        var drives = new[] { new DriveWriteRate("C:", OneMBps - 1) };

        // Over half an hour of idle writing, one byte per second under.
        h.RunTicks(200, drives: drives);

        Assert.Empty(h.AllIncidents);
        Assert.Empty(h.AllAlerts);
    }

    [Fact]
    public void RateDroppingBelowThresholdBeforeTheDurationResetsTheWindow()
    {
        var h = new EngineHarness();
        var hot = new[] { new DriveWriteRate("C:", OneMBps) };
        var cool = new[] { new DriveWriteRate("C:", 1_000) };

        h.RunTicks(55, drives: hot);  // 9 min 10 s sustained
        h.RunTicks(10, drives: cool); // drops below threshold -> window resets
        h.RunTicks(55, drives: hot);  // another 9 min 10 s - never continuous

        Assert.Empty(h.AllIncidents);
    }

    // ---------- Slice 3: idle signal / no false positives during genuine use ----------

    [Fact]
    public void HeavyWritingWhileThePcIsInUseNeverRaisesAnIncident()
    {
        var h = new EngineHarness();
        var processes = new[] { new ProcessWriteRate("game.exe", 20_000_000) };
        var drives = new[] { new DriveWriteRate("C:", 20 * OneMBps) };

        // Half an hour of heavy writing with the user actively using the PC.
        h.RunTicks(200, processes, drives, isIdle: false);

        Assert.Empty(h.AllIncidents);
        Assert.Empty(h.AllAlerts);
        Assert.Equal(DriveState.Healthy, Assert.Single(h.Results[^1].DriveStatuses).State);
    }

    [Fact]
    public void UserReturningMidWindowResetsTheSustainedEpisode()
    {
        var h = new EngineHarness();
        var processes = new[] { new ProcessWriteRate("chrome.exe", 500_000) };
        var hot = new[] { new DriveWriteRate("C:", OneMBps) };
        var cool = new[] { new DriveWriteRate("C:", 1_000) };

        // 5 min idle-heavy, user comes back for 1 min, 5 min idle-heavy again:
        // the sustained window never runs continuously long enough.
        h.RunTicks(30, processes, hot, isIdle: true);
        h.RunTicks(6, processes, hot, isIdle: false);
        h.RunTicks(6, processes, cool, isIdle: true);
        h.RunTicks(30, processes, hot, isIdle: true);

        Assert.Empty(h.AllIncidents);
    }

    [Fact]
    public void EachDriveGetsItsOwnIncident()
    {
        var h = new EngineHarness();
        var drives = new[] { new DriveWriteRate("C:", OneMBps), new DriveWriteRate("D:", 2 * OneMBps) };

        h.RunTicks(61, drives: drives);

        var incidents = h.AllIncidents;
        Assert.Equal(2, incidents.Count);
        Assert.Equal(2, h.AllAlerts.Count);
        Assert.Contains(incidents, i => i.Subject == "C:" && i.Drive == "C:");
        Assert.Contains(incidents, i => i.Subject == "D:" && i.Drive == "D:");
    }

    [Fact]
    public void TopWriterIsUnknownWhenNoProcessDataIsAvailable()
    {
        var h = new EngineHarness();
        var drives = new[] { new DriveWriteRate("C:", OneMBps) };

        h.RunTicks(61, drives: drives);

        Assert.Equal("Unknown", Assert.Single(h.AllIncidents).TopWriterProcess);
    }

    // ---------- Slice 4: per-process daily budget ----------

    [Fact]
    public void ProcessExceedingItsDailyBudgetRaisesAnIncident()
    {
        var h = new EngineHarness();
        // 100 MB/s for 60 s windows: 6 GB per window; 100 GB budget crossed on
        // the 18th window (the first window only primes the rate).
        var processes = new[] { new ProcessWriteRate("backup.exe", 100_000_000) };
        var drives = new[] { new DriveWriteRate("C:", 1_000) }; // drive stays quiet
        var step = TimeSpan.FromSeconds(60);

        h.RunTicks(17, processes, drives, step: step);

        // DELIBERATE UPDATE (code-review finding 2): the idle writer is also
        // above the idle threshold, so the per-process sustained rule names it
        // on the 11th tick (10 min at 100 MB/s) - the drive stays quiet, so no
        // drive episode exists. The budget incident joins when it crosses.
        var sustained = Assert.Single(h.AllIncidents.Where(i => i.Kind == IncidentKind.SustainedIdleWrite));
        Assert.Equal("sustained-idle-write:backup.exe", sustained.Id);
        Assert.Empty(h.AllIncidents.Where(i => i.Kind == IncidentKind.DailyBudgetExceeded));

        h.Tick(processes, drives, step: step);

        var incident = Assert.Single(h.AllIncidents.Where(i => i.Kind == IncidentKind.DailyBudgetExceeded));
        Assert.Equal("backup.exe", incident.Subject);
        Assert.Equal("backup.exe", incident.TopWriterProcess);
        Assert.Null(incident.Drive);
        Assert.Equal(2, h.AllIncidents.Count);
        Assert.Equal(2, h.AllAlerts.Count); // one notification per incident
    }

    [Fact]
    public void BudgetRuleFiresEvenWhileThePcIsInUse()
    {
        var h = new EngineHarness();
        var processes = new[] { new ProcessWriteRate("backup.exe", 100_000_000) };
        var drives = new[] { new DriveWriteRate("C:", 1_000) };
        var step = TimeSpan.FromSeconds(60);

        h.RunTicks(18, processes, drives, isIdle: false, step: step);

        var incident = Assert.Single(h.AllIncidents);
        Assert.Equal(IncidentKind.DailyBudgetExceeded, incident.Kind);
    }

    [Fact]
    public void SteadyWriterUnderBudgetNeverRaisesAnIncident()
    {
        var h = new EngineHarness();
        // DELIBERATE UPDATE (code-review finding 2): 0.9 MB/s around the clock
        // for 25 h is ~81 GB, under the 100 GB budget - and below the 1 MB/s
        // idle threshold, so the per-process sustained rule stays out of this
        // test's budget-rule intent (at exactly 1 MB/s the writer would also
        // trip the sustained rule).
        var processes = new[] { new ProcessWriteRate("pagefile.sys", 900_000) };
        var drives = new[] { new DriveWriteRate("C:", 900_000) }; // below the idle threshold
        var step = TimeSpan.FromSeconds(600);

        h.RunTicks(150, processes, drives, step: step); // 25 hours

        Assert.Empty(h.AllIncidents);
    }

    [Fact]
    public void BudgetBoundaryExactlyAtBudgetIsNotExceeded()
    {
        // Budget is strictly "exceeded": landing exactly on it is not enough.
        var config = new DetectionConfig { DailyBudgetBytes = 6_000_000_000 };
        var h = new EngineHarness(config);
        var processes = new[] { new ProcessWriteRate("backup.exe", 100_000_000) }; // 6 GB per 60 s
        var step = TimeSpan.FromSeconds(60);

        h.Tick(processes);            // primes the rate, accumulates nothing
        h.Tick(processes, step: step); // 6 GB == budget -> not exceeded
        Assert.Empty(h.AllIncidents);

        h.Tick(processes, step: step); // 12 GB > budget -> exceeded
        Assert.Single(h.AllIncidents);
    }

    [Fact]
    public void BudgetWindowExpiresAfterADay()
    {
        var config = new DetectionConfig { DailyBudgetBytes = 6_000_000_000 };
        var h = new EngineHarness(config);
        var processes = new[] { new ProcessWriteRate("backup.exe", 100_000_000) }; // 6 GB per 60 s
        var step = TimeSpan.FromSeconds(60);

        h.Tick(processes);             // prime
        h.Tick(processes, step: step); // 6 GB == budget -> not exceeded
        Assert.Empty(h.AllIncidents);

        // A day passes with no writing: the old chunk expires out of the window.
        h.Clock.Advance(TimeSpan.FromHours(25));
        h.Tick(new ProcessWriteRate[] { new("backup.exe", 0) }, step: step);
        Assert.Empty(h.AllIncidents);

        // Writing again starts a fresh accumulation - the expired chunk must
        // not count (otherwise this tick would already exceed the budget).
        h.Tick(processes, step: step);
        Assert.Empty(h.AllIncidents); // 6 GB == budget again, still not exceeded
        h.Tick(processes, step: step); // 12 GB > budget
        Assert.Single(h.AllIncidents);
    }

    // ---------- Slice 5: incident lifecycle - exactly once, persist until dismissed ----------

    [Fact]
    public void ContinuedWritingAfterTheIncidentFiresDoesNotNotifyAgain()
    {
        var h = new EngineHarness();
        var processes = new[] { new ProcessWriteRate("chrome.exe", 500_000) };
        var drives = new[] { new DriveWriteRate("C:", OneMBps) };

        h.RunTicks(61, processes, drives); // fires on the 61st tick
        Assert.Single(h.AllAlerts);

        h.RunTicks(180, processes, drives); // half an hour more of writing

        Assert.Single(h.AllIncidents);           // no duplicate incident
        Assert.Single(h.AllAlerts);              // exactly one notification per incident
        Assert.Single(h.Engine.ActiveIncidents); // persists until dismissed
    }

    [Fact]
    public void DismissedIncidentStaysGoneAndRefiresOnlyAfterAFreshEpisode()
    {
        var h = new EngineHarness();
        var processes = new[] { new ProcessWriteRate("chrome.exe", 500_000) };
        var drives = new[] { new DriveWriteRate("C:", OneMBps) };

        h.RunTicks(61, processes, drives);
        var incident = Assert.Single(h.AllIncidents);
        Assert.True(h.Engine.Dismiss(incident.Id));
        Assert.Empty(h.Engine.ActiveIncidents);

        // Still writing, but only ~9 min into a fresh episode: no re-fire.
        h.RunTicks(55, processes, drives);
        Assert.Single(h.AllIncidents);

        // The fresh 10-minute episode completes: one new incident, one new alert.
        h.RunTicks(6, processes, drives);
        Assert.Equal(2, h.AllIncidents.Count);
        Assert.Equal(2, h.AllAlerts.Count);
    }

    [Fact]
    public void DismissReturnsFalseForUnknownIncident()
    {
        var h = new EngineHarness();
        Assert.False(h.Engine.Dismiss("no-such-incident"));
    }

    // ---------- Slice 6: top writer naming + allowlist ----------

    [Fact]
    public void TopWriterIsTheBiggestWriterDuringTheEpisode()
    {
        var h = new EngineHarness();
        var drives = new[] { new DriveWriteRate("C:", OneMBps) };
        var small = new[] { new ProcessWriteRate("small.exe", 100_000) };
        var big = new[] { new ProcessWriteRate("big.exe", 2_000_000) };

        // A small writer leads for the first 5 minutes...
        h.RunTicks(30, small, drives);
        // ...then a big writer takes over; it is the episode's top writer.
        h.RunTicks(31, big, drives); // fires on the 61st tick

        Assert.Equal("big.exe", Assert.Single(h.AllIncidents).TopWriterProcess);
    }

    [Fact]
    public void AllowlistedProcessesAreNotNamedAsTopWriter()
    {
        var config = new DetectionConfig
        {
            Allowlist = [new AllowlistEntry("chrome.exe")],
        };
        var h = new EngineHarness(config);
        var processes = new[]
        {
            new ProcessWriteRate("chrome.exe", 5_000_000), // allowlisted - ignored
            new ProcessWriteRate("agent.exe", 100_000),
        };
        var drives = new[] { new DriveWriteRate("C:", OneMBps) };

        h.RunTicks(61, processes, drives);

        Assert.Equal("agent.exe", Assert.Single(h.AllIncidents).TopWriterProcess);
    }

    [Fact]
    public void AllowlistEntryMatchesInstanceNamesWithDedupSuffixes()
    {
        // PDH reports duplicate instances as "chrome", "chrome#1", ...; an
        // allowlist entry for the base name must cover every instance.
        var config = new DetectionConfig
        {
            Allowlist = [new AllowlistEntry("chrome")],
        };
        var h = new EngineHarness(config);
        var processes = new[]
        {
            new ProcessWriteRate("chrome#1", 5_000_000), // allowlisted - ignored
            new ProcessWriteRate("chrome#2", 4_000_000), // allowlisted - ignored
            new ProcessWriteRate("agent.exe", 100_000),
        };
        var drives = new[] { new DriveWriteRate("C:", OneMBps) };

        h.RunTicks(61, processes, drives);

        Assert.Equal("agent.exe", Assert.Single(h.AllIncidents).TopWriterProcess);
    }

    [Fact]
    public void AllowlistedProcessesNeverExceedBudget()
    {
        var config = new DetectionConfig
        {
            Allowlist = [new AllowlistEntry("backup.exe")],
        };
        var h = new EngineHarness(config);
        var processes = new[] { new ProcessWriteRate("backup.exe", 100_000_000) };
        var step = TimeSpan.FromSeconds(60);

        h.RunTicks(30, processes, step: step); // ~174 GB of writes - allowlisted, ignored

        Assert.Empty(h.AllIncidents);
    }

    // ---------- Slice 6b: allowlist path verification at the seam (ticket #7) ----------

    [Fact]
    public void PathBearingEntrySuppressesWhenTheResolvedPathMatches()
    {
        var config = new DetectionConfig
        {
            Allowlist = [new AllowlistEntry("chrome", Path: @"C:\Program Files\Google\Chrome\Application\chrome.exe")],
        };
        var h = new EngineHarness(config);
        var processes = new[]
        {
            // Same executable (casing differs), reported under a dedup suffix.
            new ProcessWriteRate("chrome#1", 5_000_000, @"c:\program files\google\chrome\application\chrome.exe"),
            new ProcessWriteRate("agent.exe", 100_000),
        };
        var drives = new[] { new DriveWriteRate("C:", OneMBps) };

        h.RunTicks(61, processes, drives);

        Assert.Equal("agent.exe", Assert.Single(h.AllIncidents).TopWriterProcess);
    }

    [Fact]
    public void PathBearingEntryDoesNotSuppressADifferentExecutableWearingTheName()
    {
        // Name spoofing: the instance name matches, the image path does not.
        var config = new DetectionConfig
        {
            Allowlist = [new AllowlistEntry("chrome", Path: @"C:\Program Files\Google\Chrome\Application\chrome.exe")],
        };
        var h = new EngineHarness(config);
        var processes = new[]
        {
            new ProcessWriteRate("chrome#1", 5_000_000, @"C:\Users\someone\Downloads\chrome.exe"),
        };
        var drives = new[] { new DriveWriteRate("C:", OneMBps) };

        h.RunTicks(61, processes, drives);

        Assert.Equal("chrome#1", Assert.Single(h.AllIncidents).TopWriterProcess);
    }

    [Fact]
    public void PathBearingEntryDoesNotSuppressWhenThePathCannotBeResolved()
    {
        // Conservative: without a resolvable path the entry cannot be verified,
        // so a real problem surfaces rather than hiding behind the name.
        var config = new DetectionConfig
        {
            Allowlist = [new AllowlistEntry("chrome", Path: @"C:\Program Files\Google\Chrome\Application\chrome.exe")],
        };
        var h = new EngineHarness(config);
        var processes = new[]
        {
            new ProcessWriteRate("chrome#1", 5_000_000), // no image path reported
        };
        var drives = new[] { new DriveWriteRate("C:", OneMBps) };

        h.RunTicks(61, processes, drives);

        Assert.Equal("chrome#1", Assert.Single(h.AllIncidents).TopWriterProcess);
    }

    // ---------- Slice 6c: allowlisted writers stay VISIBLE (ticket #7) ----------

    [Fact]
    public void ActiveAllowlistedWritersAreReportedForVisibility()
    {
        // Suppressed from alerts and incidents, but never hidden: the Simple
        // view can say that known-normal writers are writing.
        var config = new DetectionConfig
        {
            Allowlist = [new AllowlistEntry("chrome"), new AllowlistEntry("System")],
        };
        var h = new EngineHarness(config);
        var processes = new[]
        {
            new ProcessWriteRate("chrome#1", 5_000_000), // allowlisted, writing
            new ProcessWriteRate("System#2", 200_000),   // allowlisted, writing
            new ProcessWriteRate("agent.exe", 100_000),  // not allowlisted
            new ProcessWriteRate("chrome#3", 0),         // allowlisted, but not writing
        };
        var drives = new[] { new DriveWriteRate("C:", 1_000) };

        var result = h.Tick(processes, drives);

        // Deduped normalised names; zero-rate instances are not "writing".
        Assert.Equal(
            ["System", "chrome"],
            result.AllowlistedWritersActive.OrderBy(n => n, StringComparer.Ordinal));
    }

    [Fact]
    public void NoAllowlistedWritersActiveMeansNoMarker()
    {
        var config = new DetectionConfig
        {
            Allowlist = [new AllowlistEntry("chrome")],
        };
        var h = new EngineHarness(config);

        var result = h.Tick(
            [new ProcessWriteRate("agent.exe", 100_000)],
            [new DriveWriteRate("C:", 1_000)]);

        Assert.Empty(result.AllowlistedWritersActive);
    }

    [Fact]
    public void TheDefaultAllowlistSeedsSystemAsTheOnlySuppressedWriter()
    {
        // Code-review finding 3: the conservative default seed. System's
        // writes (pagefile / hibernation file / crash dumps) are known-normal
        // on an idle PC: suppressed from incidents and from writer candidacy,
        // but still visible. Browsers are deliberately NOT seeded - the
        // curated feed watches a browser extension as a real known bug.
        var h = new EngineHarness(); // DetectionConfig.Defaults
        var processes = new[]
        {
            new ProcessWriteRate("System#1", 5_000_000),  // seeded: suppressed, biggest writer
            new ProcessWriteRate("chrome#1", 2_000_000),  // not seeded: stays a candidate
        };
        var drives = new[] { new DriveWriteRate("C:", 7_000_000) };

        h.RunTicks(61, processes, drives);

        var incident = Assert.Single(h.AllIncidents);
        Assert.Equal("chrome#1", incident.TopWriterProcess); // System never becomes a candidate
        Assert.Contains("System", h.Results[^1].AllowlistedWritersActive);
    }

    // ---------- Slice 7: Simple-view drive status mapping ----------

    [Fact]
    public void DriveStatusFlipsToWritingTooMuchWhileTheIncidentIsActive()
    {
        var h = new EngineHarness();
        var processes = new[] { new ProcessWriteRate("chrome.exe", 500_000) };
        var drives = new[] { new DriveWriteRate("C:", OneMBps), new DriveWriteRate("D:", 1_000) };

        h.RunTicks(61, processes, drives);

        var statuses = h.Results[^1].DriveStatuses;
        var c = statuses.Single(s => s.Drive == "C:");
        Assert.Equal(DriveState.WritingTooMuch, c.State);
        Assert.Single(c.ActiveIncidentIds);
        Assert.Equal(DriveState.Healthy, statuses.Single(s => s.Drive == "D:").State);

        // Dismissing the incident returns the drive to healthy.
        h.Engine.Dismiss(c.ActiveIncidentIds[0]);
        h.Tick(processes, drives);
        Assert.Equal(DriveState.Healthy, h.Results[^1].DriveStatuses.Single(s => s.Drive == "C:").State);
    }

    // ---------- Slice 4b: bursty writers cross the budget on the true integral ----------

    [Fact]
    public void BurstyWriterCrossesTheBudgetOnTheTrueIntegral()
    {
        // REGRESSION LOCK (code-review finding 1): a bursty writer's budget
        // total is the true integral of its bursts - each burst tick adds its
        // own rate x interval, idle ticks add nothing - and the budget fires
        // exactly when the true total crosses. Passes on the current formula
        // (PDH interval averages capture bursts; probe-verified), so it pins
        // the behaviour rather than driving a change.
        var config = new DetectionConfig { DailyBudgetBytes = 2_500_000_000 }; // 2.5 GB
        var h = new EngineHarness(config);
        var burst = new ProcessWriteRate[] { new("bursty.exe", 100_000_000) }; // 1 GB per 10 s tick
        var quiet = new ProcessWriteRate[] { new("bursty.exe", 0) };

        h.Tick(burst); // primes (no chunk)
        h.Tick(burst); // 1 GB
        h.Tick(quiet); //  +0
        h.Tick(burst); // 2 GB
        h.Tick(quiet); //  +0
        Assert.Empty(h.AllIncidents); // 2 GB < 2.5 GB

        h.Tick(burst); // 3 GB > 2.5 GB -> fires
        var incident = Assert.Single(h.AllIncidents);
        Assert.Equal(IncidentKind.DailyBudgetExceeded, incident.Kind);
        Assert.Equal("bursty.exe", incident.Subject);
    }

    // ---------- Slice 8: per-process sustained rule (code-review finding 2) ----------

    [Fact]
    public void ASustainedIdleWriterIsNamedPerProcessWhenNoDriveEpisodeFires()
    {
        // The drive-level rule needs a drive above the threshold in the batch.
        // A process writing above the threshold while the PC is idle gets its
        // own episode naming it even when no drive episode fires (writes
        // landing on an unmapped device, or the counters disagreeing). v1 has
        // no per-process drive attribution: the episode's drive stays null.
        var h = new EngineHarness();
        var processes = new[] { new ProcessWriteRate("backup.exe", 2 * OneMBps) };

        h.RunTicks(61, processes); // no drives scripted: the drive rule can never fire

        var incident = Assert.Single(h.AllIncidents);
        Assert.Equal(IncidentKind.SustainedIdleWrite, incident.Kind);
        Assert.Equal("sustained-idle-write:backup.exe", incident.Id);
        Assert.Equal("backup.exe", incident.Subject);
        Assert.Null(incident.Drive);
        Assert.Equal("backup.exe", incident.TopWriterProcess);
        Assert.Single(h.AllAlerts);
    }

    [Fact]
    public void AWriterAlreadyNamedByTheDriveEpisodeDoesNotGetASecondNotification()
    {
        // Both rules see the same writer here (drive C: above the threshold,
        // chrome above it too). The drive-level episode fires first and names
        // the top writer; the per-process rule must not double-notify the
        // same writer in the same tick - exactly one notification per
        // condition. REGRESSION LOCK for the dedup guard: trivially passes
        // before the per-process rule exists, fails without the guard.
        var h = new EngineHarness();
        var processes = new[] { new ProcessWriteRate("chrome.exe", 2 * OneMBps) };
        var drives = new[] { new DriveWriteRate("C:", OneMBps) };

        h.RunTicks(61, processes, drives);

        var incident = Assert.Single(h.AllIncidents);
        Assert.Equal("sustained-idle-write:C:", incident.Id);
        Assert.Equal("chrome.exe", incident.TopWriterProcess);
        Assert.Single(h.AllAlerts);
    }
}