using SsdWatchdog.Detection;

namespace SsdWatchdog.Tests.Detection;

/// <summary>
/// The incident-store contract (ticket #7), exercised on the in-process store
/// that ships as the interim wiring and doubles as the engine tests' fake:
/// episodes are recorded once opened (notified in the same step), re-fires
/// while open update last-seen, dismissal is terminal but keeps the episode
/// as history, and the same deterministic id can carry several episodes.
/// </summary>
public class InMemoryIncidentStoreTests
{
    private static IncidentEpisode Episode(
        string id = "sustained-idle-write:C:",
        DateTimeOffset? opened = null,
        DateTimeOffset? dismissed = null) => new(
            IncidentId: id,
            Rule: IncidentRule.SustainedIdleWrite,
            Subject: "C:",
            Drive: "C:",
            TopWriterProcess: "chrome.exe",
            SignatureId: null,
            OpenedUtc: opened ?? DateTimeOffset.UnixEpoch,
            NotifiedUtc: opened ?? DateTimeOffset.UnixEpoch,
            LastSeenUtc: null,
            DismissedUtc: dismissed);

    [Fact]
    public void RecordOpenedEpisodesAreLoadedBack()
    {
        var store = new InMemoryIncidentStore();

        store.RecordOpened(Episode());

        var episode = Assert.Single(store.LoadEpisodes());
        Assert.Equal("sustained-idle-write:C:", episode.IncidentId);
        Assert.True(episode.IsOpen);
    }

    [Fact]
    public void TouchLastSeenUpdatesTheOpenEpisode()
    {
        var store = new InMemoryIncidentStore();
        var opened = new DateTimeOffset(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);
        var later = opened.AddMinutes(20);
        store.RecordOpened(Episode(opened: opened));

        store.TouchLastSeen("sustained-idle-write:C:", later);

        var episode = Assert.Single(store.LoadEpisodes());
        Assert.Equal(later, episode.LastSeenUtc);
        Assert.Equal(opened, episode.OpenedUtc); // opening time is history, not overwritten
    }

    [Fact]
    public void TouchLastSeenNeverTouchesADismissedEpisode()
    {
        var store = new InMemoryIncidentStore();
        var opened = DateTimeOffset.UnixEpoch;
        store.RecordOpened(Episode(opened: opened, dismissed: opened.AddMinutes(30)));

        store.TouchLastSeen("sustained-idle-write:C:", opened.AddMinutes(40));

        var episode = Assert.Single(store.LoadEpisodes());
        Assert.Null(episode.LastSeenUtc); // dismissal is terminal: nothing updates it
    }

    [Fact]
    public void MarkDismissedKeepsTheEpisodeAsHistory()
    {
        var store = new InMemoryIncidentStore();
        var opened = DateTimeOffset.UnixEpoch;
        store.RecordOpened(Episode(opened: opened));

        store.MarkDismissed("sustained-idle-write:C:", opened.AddHours(2));

        var episode = Assert.Single(store.LoadEpisodes()); // history: never deleted here
        Assert.Equal(opened.AddHours(2), episode.DismissedUtc);
        Assert.False(episode.IsOpen);
    }

    [Fact]
    public void TheSameIdCanCarrySeveralEpisodes()
    {
        // A deterministic id ("sustained-idle-write:C:") re-fires after
        // dismissal as a NEW episode; both rows stay in history.
        var store = new InMemoryIncidentStore();
        var first = DateTimeOffset.UnixEpoch;
        store.RecordOpened(Episode(opened: first));
        store.MarkDismissed("sustained-idle-write:C:", first.AddHours(1));

        var second = first.AddHours(2);
        store.RecordOpened(Episode(opened: second));

        var episodes = store.LoadEpisodes();
        Assert.Equal(2, episodes.Count);
        Assert.Contains(episodes, e => e.DismissedUtc is not null);
        Assert.Contains(episodes, e => e.IsOpen && e.LastSeenUtc is null);
    }
}