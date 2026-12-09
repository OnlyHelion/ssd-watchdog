using SsdWatchdog.Detection;
using SsdWatchdog.Signatures;

namespace SsdWatchdog.Tests.Detection;

/// <summary>
/// Incident lifecycle at the Detection Engine seam (ticket #7; spec user
/// stories 17-19): exactly one notification per incident (across restarts),
/// incidents persist until dismissed, re-fire while open updates last-seen
/// without re-notifying, re-fire after dismissal is a NEW episode, and the
/// timeline is queryable newest-first for the Advanced view. Driven with the
/// scripted-observation convention plus the in-process incident store; a
/// "restart" is a second engine over the SAME store and clock.
/// </summary>
public class IncidentLifecycleTests
{
    private const double OneMBps = 1_000_000;

    private static ProcessWriteRate[] ChromeWriting() => [new ProcessWriteRate("chrome.exe", 500_000)];

    private static DriveWriteRate[] DriveC() => [new DriveWriteRate("C:", OneMBps)];

    private static Signature NvidiaSignature() => new()
    {
        Id = "nvidia-nvlog-rewrite",
        Software = "NVIDIA graphics driver",
        Confidence = SignatureConfidence.VendorConfirmed,
        Processes = ["NVDisplay.Container"],
        Fix = new SignatureFix { Version = "621.40", Action = "Update your NVIDIA driver to 621.40 or newer." },
    };

    // ---------- opened + notified ----------

    [Fact]
    public void FiringAnIncidentRecordsAnOpenNotifiedEpisode()
    {
        var store = new InMemoryIncidentStore();
        var h = new EngineHarness(incidentStore: store);

        h.RunTicks(61, ChromeWriting(), DriveC());

        var episode = Assert.Single(store.LoadEpisodes());
        Assert.Equal("sustained-idle-write:C:", episode.IncidentId);
        Assert.Equal(IncidentRule.SustainedIdleWrite, episode.Rule);
        Assert.Equal("C:", episode.Subject);
        Assert.Equal("C:", episode.Drive);
        Assert.Equal("chrome.exe", episode.TopWriterProcess);
        Assert.True(episode.IsOpen);
        Assert.Null(episode.LastSeenUtc);
        Assert.Null(episode.DismissedUtc);

        // Mark-then-notify: the episode is recorded as notified at opening -
        // a crash before the toast displays loses the toast, never duplicates it.
        // The sustained window starts on tick 1 (+10 s); the 61st tick (+610 s)
        // is exactly 10 minutes later.
        Assert.Equal(h.Clock.Start.AddSeconds(610), episode.OpenedUtc);
        Assert.Equal(episode.OpenedUtc, episode.NotifiedUtc);
    }

    // ---------- re-fire while open ----------

    [Fact]
    public void RefireWhileOpenUpdatesLastSeenWithoutANewNotification()
    {
        var store = new InMemoryIncidentStore();
        var h = new EngineHarness(incidentStore: store);

        h.RunTicks(61, ChromeWriting(), DriveC()); // fires
        h.RunTicks(61, ChromeWriting(), DriveC()); // a fresh 10-min episode completes

        Assert.Single(h.AllIncidents);  // no duplicate incident
        Assert.Single(h.AllAlerts);     // exactly one notification per incident

        var episode = Assert.Single(store.LoadEpisodes());
        Assert.True(episode.IsOpen);
        Assert.NotNull(episode.LastSeenUtc);
        Assert.True(episode.LastSeenUtc > episode.OpenedUtc);
        Assert.Equal(h.Clock.Now, episode.LastSeenUtc);
        Assert.Single(h.Engine.ActiveIncidents); // persists until dismissed
    }

    // ---------- dismissal ----------

    [Fact]
    public void DismissMarksTheEpisodeDismissedAndKeepsItAsHistory()
    {
        var store = new InMemoryIncidentStore();
        var h = new EngineHarness(incidentStore: store);

        h.RunTicks(61, ChromeWriting(), DriveC());
        var incident = Assert.Single(h.AllIncidents);

        Assert.True(h.Engine.Dismiss(incident.Id));
        Assert.Empty(h.Engine.ActiveIncidents);

        var episode = Assert.Single(store.LoadEpisodes()); // history remains
        Assert.Equal(h.Clock.Now, episode.DismissedUtc);
        Assert.False(episode.IsOpen);
    }

    [Fact]
    public void RefireAfterDismissOpensANewEpisodeAndNotifiesAgain()
    {
        var store = new InMemoryIncidentStore();
        var h = new EngineHarness(incidentStore: store);

        h.RunTicks(61, ChromeWriting(), DriveC());
        h.Engine.Dismiss(Assert.Single(h.AllIncidents).Id);
        h.RunTicks(61, ChromeWriting(), DriveC()); // fresh episode

        Assert.Equal(2, h.AllIncidents.Count);
        Assert.Equal(2, h.AllAlerts.Count); // dismissal closed the episode; a new one notifies

        var episodes = store.LoadEpisodes();
        Assert.Equal(2, episodes.Count);
        Assert.All(episodes, e => Assert.Equal("sustained-idle-write:C:", e.IncidentId));
        Assert.Contains(episodes, e => e.DismissedUtc is not null); // old episode: history
        Assert.Contains(episodes, e => e.IsOpen && e.NotifiedUtc is not null); // new episode
    }

    // ---------- restarts: exactly one notification ACROSS restarts ----------

    [Fact]
    public void RestartLoadsOpenIncidentsWithoutRenotifying()
    {
        var store = new InMemoryIncidentStore();
        var h1 = new EngineHarness(incidentStore: store);
        h1.RunTicks(61, ChromeWriting(), DriveC());
        Assert.Single(h1.AllAlerts);

        // Restart: a new engine over the SAME store and clock.
        var h2 = new EngineHarness(incidentStore: store, clock: h1.Clock);

        // The incident persists until dismissed: it is back in the active set.
        var active = Assert.Single(h2.Engine.ActiveIncidents);
        Assert.Equal("sustained-idle-write:C:", active.Id);

        // The condition re-fires on the new engine: no second notification.
        h2.RunTicks(61, ChromeWriting(), DriveC());
        Assert.Empty(h2.AllAlerts);

        var episode = Assert.Single(store.LoadEpisodes());
        Assert.True(episode.IsOpen);
        Assert.NotNull(episode.LastSeenUtc); // re-fire touched last-seen, did not re-notify
    }

    [Fact]
    public void RestartAfterDismissNotifiesAgainForAFreshEpisode()
    {
        var store = new InMemoryIncidentStore();
        var h1 = new EngineHarness(incidentStore: store);
        h1.RunTicks(61, ChromeWriting(), DriveC());
        h1.Engine.Dismiss(Assert.Single(h1.AllIncidents).Id);

        var h2 = new EngineHarness(incidentStore: store, clock: h1.Clock);
        h2.RunTicks(61, ChromeWriting(), DriveC()); // fresh episode after restart

        Assert.Single(h2.AllAlerts); // the dismissed episode does not block a new one
        Assert.Equal(2, store.LoadEpisodes().Count);
    }

    [Fact]
    public void RestartRestoresNamedSignatureProblems()
    {
        var store = new InMemoryIncidentStore();
        var signatures = new[] { NvidiaSignature() };
        var processes = new[] { new ProcessWriteRate("NVDisplay.Container#1", 2 * OneMBps) };
        var h1 = new EngineHarness(signatures: signatures, incidentStore: store);
        h1.RunTicks(61, processes, DriveC());
        Assert.Single(h1.AllAlerts);

        var h2 = new EngineHarness(signatures: signatures, incidentStore: store, clock: h1.Clock);

        // The named problem is restored from the persisted episode + the feed.
        var match = Assert.Single(h2.Engine.ActiveSignatureMatches);
        Assert.Equal("nvidia-nvlog-rewrite", match.SignatureId);
        Assert.Equal("NVIDIA graphics driver", match.Software);
        Assert.Equal("Update your NVIDIA driver to 621.40 or newer.", match.FixAction);

        // The drive stays red, and the re-fire does not re-notify.
        h2.RunTicks(61, processes, DriveC());
        Assert.Empty(h2.AllAlerts);
        Assert.Equal(DriveState.KnownProblem, Assert.Single(h2.Results[^1].DriveStatuses).State);
        Assert.Single(store.LoadEpisodes());
    }

    // ---------- timeline (feeds the Advanced view, ticket #8) ----------

    [Fact]
    public void TimelineIsNewestFirstAndCarriesTheLifecycleFields()
    {
        var store = new InMemoryIncidentStore();
        var h = new EngineHarness(incidentStore: store);

        h.RunTicks(61, drives: DriveC()); // C: fires first
        var hotBoth = new[] { new DriveWriteRate("C:", OneMBps), new DriveWriteRate("D:", OneMBps) };
        h.RunTicks(61, drives: hotBoth);  // D: fires later; C: re-fires while open
        h.Engine.Dismiss("sustained-idle-write:C:");

        var timeline = h.Engine.IncidentTimeline();
        Assert.Equal(2, timeline.Count);

        var newest = timeline[0];
        Assert.Equal("sustained-idle-write:D:", newest.IncidentId);
        Assert.True(newest.IsOpen);
        Assert.Null(newest.LastSeenUtc); // fired once, never re-fired

        var older = timeline[1];
        Assert.Equal("sustained-idle-write:C:", older.IncidentId);
        Assert.NotNull(older.LastSeenUtc);  // re-fired while open
        Assert.NotNull(older.DismissedUtc); // dismissed: still history
        Assert.True(older.OpenedUtc < newest.OpenedUtc);

        // Kind/severity/process/drive/notified all carried for the view.
        Assert.Equal(IncidentRule.SustainedIdleWrite, newest.Rule);
        Assert.Equal(IncidentSeverity.Attention, newest.Severity);
        Assert.Equal("D:", newest.Drive);
        Assert.NotNull(newest.NotifiedUtc);
    }

    [Fact]
    public void TimelineWithoutAStoreReportsTheActiveIncidents()
    {
        var h = new EngineHarness(); // no store: in-memory only
        h.RunTicks(61, ChromeWriting(), DriveC());

        var entry = Assert.Single(h.Engine.IncidentTimeline());
        Assert.Equal("sustained-idle-write:C:", entry.IncidentId);
        Assert.True(entry.IsOpen);
        Assert.Equal(entry.OpenedUtc, entry.NotifiedUtc); // notified at opening
    }

    [Fact]
    public void SignatureIncidentsCarryKnownProblemSeverity()
    {
        // Red = signature-confirmed known problem; amber = generic anomaly.
        var episode = new IncidentEpisode(
            "signature-match:NVDisplay.Container",
            IncidentRule.SignatureMatch,
            "NVDisplay.Container",
            "C:",
            "NVDisplay.Container#1",
            "nvidia-nvlog-rewrite",
            DateTimeOffset.UnixEpoch,
            DateTimeOffset.UnixEpoch,
            null,
            null);

        Assert.Equal(IncidentSeverity.KnownProblem, episode.Severity);
    }
}