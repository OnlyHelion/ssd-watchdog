using SsdWatchdog.Detection;

namespace SsdWatchdog.Tests.Detection;

/// <summary>
/// Ticket #25: the engine's attribution window at the SAME seam - scripted
/// attribution chunks in (the tuple-shaped input the composition root feeds
/// from the deep-scan collector and seeds from persisted file-level rows),
/// the top volumes/files projection out. Fake clock + scripted observations
/// convention unchanged; the engine stays Persistence-free - the tuple
/// carries everything the window needs, drive derivation single-sourced
/// upstream at the rollup row.
/// </summary>
public class BudgetAttributionTests
{
    [Fact]
    public void FedAttributionProjectsTopVolumesAndTopFiles()
    {
        var h = new EngineHarness();
        var now = h.Clock.Now;

        h.Engine.FeedAttributionChunks(
        [
            ("chrome", now.AddMinutes(-60), @"C:\Users\tonyc\AppData\log.txt", "C:", 5_000_000_000),
            ("chrome", now.AddMinutes(-120), @"E:\games\pak.dat", "E:", 8_000_000_000),
            ("chrome", now.AddMinutes(-180), @"C:\Users\tonyc\AppData\other.txt", "C:", 1_000_000_000),
            ("backup", now.AddMinutes(-30), @"D:\backup.bak", "D:", 2_000_000_000),
        ]);

        var attributions = h.Engine.ProcessAttributions();

        // Biggest writer first (the leaderboard's convention).
        Assert.Equal(2, attributions.Count);

        var chrome = attributions[0];
        Assert.Equal("chrome", chrome.ProcessName);
        Assert.Equal(
            [new VolumeTotal("E:", 8_000_000_000), new VolumeTotal("C:", 6_000_000_000)],
            chrome.Volumes);
        Assert.Equal(
            [
                new FileTotal(@"E:\games\pak.dat", 8_000_000_000),
                new FileTotal(@"C:\Users\tonyc\AppData\log.txt", 5_000_000_000),
                new FileTotal(@"C:\Users\tonyc\AppData\other.txt", 1_000_000_000),
            ],
            chrome.Files);

        var backup = attributions[1];
        Assert.Equal("backup", backup.ProcessName);
        Assert.Equal([new VolumeTotal("D:", 2_000_000_000)], backup.Volumes);
        Assert.Equal([new FileTotal(@"D:\backup.bak", 2_000_000_000)], backup.Files);
    }

    [Fact]
    public void AgedAttributionChunksLeaveTheWindow()
    {
        // The window is rolling 24 h: chunks at or beyond the edge age out at
        // the budget window's exclusive edge - both at feed time and on read.
        var h = new EngineHarness();
        var now = h.Clock.Now;

        h.Engine.FeedAttributionChunks(
        [
            ("chrome", now.AddHours(-23), @"C:\log.txt", "C:", 5_000_000_000),
            ("chrome", now.AddHours(-25), @"E:\old.log", "E:", 9_000_000_000), // already aged out
        ]);

        var attribution = Assert.Single(h.Engine.ProcessAttributions());
        Assert.Equal([new VolumeTotal("C:", 5_000_000_000)], attribution.Volumes);
        Assert.Equal([new FileTotal(@"C:\log.txt", 5_000_000_000)], attribution.Files);
    }

    [Fact]
    public void SeededAttributionContinuesTheWindowAfterARestart()
    {
        // The restart seed (the budget-window precedent, ticket #25): the
        // persisted file-level rows seed the window through the SAME tuple
        // seam - a mid-day restart continues the figures instead of resetting
        // them, and the seeded writers keep their place like the budget
        // window's seeded chunks do.
        var h = new EngineHarness();

        h.Engine.FeedAttributionChunks(
        [
            ("chrome", h.Clock.Now.AddMinutes(-30), @"C:\Users\tonyc\AppData\log.txt", "C:", 500_000_000),
            ("backup", h.Clock.Now.AddMinutes(-90), @"D:\backup.bak", "D:", 200_000_000),
        ]);

        var attributions = h.Engine.ProcessAttributions();
        Assert.Equal(2, attributions.Count);
        Assert.Equal("chrome", attributions[0].ProcessName);
        Assert.Equal(500_000_000, Assert.Single(attributions[0].Files).WriteBytes);
        Assert.Equal("backup", attributions[1].ProcessName);
        Assert.Equal(200_000_000, Assert.Single(attributions[1].Files).WriteBytes);
    }

    [Fact]
    public void SeededChunksAgeOutAtTheirTrueTime()
    {
        // Seed rows carry their true minute stamps: 25 h later the seeded
        // chunk is gone - it aged out at its real time, not at feed time.
        var h = new EngineHarness();

        h.Engine.FeedAttributionChunks(
            [("chrome", h.Clock.Now.AddMinutes(-30), @"C:\log.txt", "C:", 500_000_000)]);

        h.Clock.Advance(TimeSpan.FromHours(25));

        Assert.Empty(h.Engine.ProcessAttributions());
    }

    [Fact]
    public void AllowlistedWritersAreAttributedButNeverNamed()
    {
        // "Suppressed, not hidden" (ticket #7's rule, ticket #25's data
        // rule): an allowlisted writer raises no budget incident, but its
        // writes ride the attribution window like every other writer's.
        var config = new DetectionConfig
        {
            Allowlist = [new AllowlistEntry("svchost")],
            DailyBudgetBytes = 1_000_000_000,
        };
        var h = new EngineHarness(config: config);

        h.Engine.FeedAttributionChunks(
            [("svchost", h.Clock.Now.AddMinutes(-10), @"C:\Windows\Temp\x.log", "C:", 5_000_000_000)]);

        // The rate tier pushes svchost far over the tiny budget...
        h.RunTicks(3, processes: [new ProcessWriteRate("svchost", 1_000_000_000)], isIdle: false);

        Assert.DoesNotContain(h.AllIncidents, i => i.Kind == IncidentKind.DailyBudgetExceeded);

        // ...but its writes are still attributed in the window.
        var attribution = Assert.Single(h.Engine.ProcessAttributions());
        Assert.Equal("svchost", attribution.ProcessName);
        Assert.Equal([new VolumeTotal("C:", 5_000_000_000)], attribution.Volumes);
        Assert.Equal([new FileTotal(@"C:\Windows\Temp\x.log", 5_000_000_000)], attribution.Files);
    }

    [Fact]
    public void InvalidAttributionEntriesAreSkipped()
    {
        // The seam's defensive contract (the seed precedent's shape): a
        // non-positive byte count, a blank process, or a blank path can
        // never poison the window - they are skipped, the valid chunk stands.
        var h = new EngineHarness();
        var now = h.Clock.Now;

        h.Engine.FeedAttributionChunks(
        [
            ("chrome", now.AddMinutes(-10), @"C:\log.txt", "C:", 0),
            ("chrome", now.AddMinutes(-10), string.Empty, "C:", 5_000_000_000),
            (string.Empty, now.AddMinutes(-10), @"C:\log.txt", "C:", 5_000_000_000),
            ("chrome", now.AddMinutes(-10), @"C:\log.txt", "C:", 5_000_000_000),
        ]);

        var attribution = Assert.Single(h.Engine.ProcessAttributions());
        Assert.Equal([new FileTotal(@"C:\log.txt", 5_000_000_000)], attribution.Files);
    }

    [Fact]
    public void AttributionKeysAndPathsMergeCaseInsensitively()
    {
        // Windows semantics: the process key and the file path merge across
        // case variants (the aggregator's convention); the display keeps the
        // earliest chunk's casing (first seen in time).
        var h = new EngineHarness();
        var now = h.Clock.Now;

        h.Engine.FeedAttributionChunks(
        [
            ("Chrome", now.AddMinutes(-20), @"C:\Log.txt", "C:", 3_000_000_000),
            ("chrome", now.AddMinutes(-10), @"c:\log.txt", "C:", 2_000_000_000),
        ]);

        var attribution = Assert.Single(h.Engine.ProcessAttributions());
        Assert.Equal("Chrome", attribution.ProcessName); // first-seen process casing
        var file = Assert.Single(attribution.Files);
        Assert.Equal(@"C:\Log.txt", file.FilePath);      // earliest chunk's casing
        Assert.Equal(5_000_000_000, file.WriteBytes);
    }

    [Fact]
    public void APathWithoutADriveLetterAttributesToUnknownNotToAWrongDrive()
    {
        // The rollup row's contract, upheld at the window: a UNC or rootless
        // path (no drive-letter root) is attributed to UNKNOWN - never to a
        // wrong drive. The row itself still rides the figures.
        var h = new EngineHarness();
        var now = h.Clock.Now;

        h.Engine.FeedAttributionChunks(
        [
            ("chrome", now.AddMinutes(-10), @"\\server\share\x.dat", null, 4_000_000_000),
            ("chrome", now.AddMinutes(-20), @"E:\games\pak.dat", "E:", 6_000_000_000),
        ]);

        var attribution = Assert.Single(h.Engine.ProcessAttributions());
        Assert.Equal(
            [new VolumeTotal("E:", 6_000_000_000), new VolumeTotal(null, 4_000_000_000)],
            attribution.Volumes);
    }

    [Fact]
    public void BudgetIncidentCarriesItsProcessAttribution()
    {
        // The full scripted scenario (ticket #25): attribution fed through
        // the tuple seam, the rate tier pushes the writer over budget, the
        // incident raises - and the projection carries that writer's top
        // volumes/files, looked up by the episode's subject (the join the
        // Advanced timeline's detail performs).
        var config = new DetectionConfig { DailyBudgetBytes = 1_000_000_000 };
        var h = new EngineHarness(config: config);
        var now = h.Clock.Now;

        h.Engine.FeedAttributionChunks(
        [
            ("chrome", now.AddMinutes(-60), @"C:\Users\tonyc\AppData\log.txt", "C:", 5_000_000_000),
            ("chrome", now.AddMinutes(-90), @"E:\games\pak.dat", "E:", 8_000_000_000),
        ]);

        h.RunTicks(3, processes: [new ProcessWriteRate("chrome", 500_000_000)], isIdle: false);

        var incident = Assert.Single(h.AllIncidents, i => i.Kind == IncidentKind.DailyBudgetExceeded);
        Assert.Equal("chrome", incident.Subject);

        var attribution = h.Engine.ProcessAttributions()
            .FirstOrDefault(a => string.Equals(a.ProcessName, incident.Subject, StringComparison.OrdinalIgnoreCase));
        Assert.NotNull(attribution);
        Assert.Equal(
            [new VolumeTotal("E:", 8_000_000_000), new VolumeTotal("C:", 5_000_000_000)],
            attribution.Volumes);
        Assert.Equal(
            [
                new FileTotal(@"E:\games\pak.dat", 8_000_000_000),
                new FileTotal(@"C:\Users\tonyc\AppData\log.txt", 5_000_000_000),
            ],
            attribution.Files);
    }
}