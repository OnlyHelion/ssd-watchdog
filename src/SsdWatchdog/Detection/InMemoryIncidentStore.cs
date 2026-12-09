namespace SsdWatchdog.Detection;

/// <summary>
/// In-process incident store (ticket #7): keeps the full episode lifecycle
/// (opened / notified / last-seen / dismissed) for the running app, and is
/// the fake store the engine tests drive. It does NOT survive an app
/// restart - persistence across restarts arrives with ticket #6's
/// SQLite-backed store behind the same <see cref="IIncidentStore"/>
/// interface (see the wiring point in App.StartMonitoring).
///
/// Episodes are append-only here except for the last-seen/dismissal updates;
/// dismissed episodes are kept as history (no pruning - the timeline's
/// "incidents until dismissed").
/// </summary>
public sealed class InMemoryIncidentStore : IIncidentStore
{
    private readonly List<IncidentEpisode> _episodes = [];

    public IReadOnlyList<IncidentEpisode> LoadEpisodes() => _episodes.ToList();

    public void RecordOpened(IncidentEpisode episode) => _episodes.Add(episode);

    public void TouchLastSeen(string incidentId, DateTimeOffset at)
    {
        for (var i = 0; i < _episodes.Count; i++)
        {
            var episode = _episodes[i];
            if (IsOpenEpisodeFor(episode, incidentId))
            {
                _episodes[i] = episode with { LastSeenUtc = at };
            }
        }
    }

    public void MarkDismissed(string incidentId, DateTimeOffset at)
    {
        for (var i = 0; i < _episodes.Count; i++)
        {
            var episode = _episodes[i];
            if (IsOpenEpisodeFor(episode, incidentId))
            {
                _episodes[i] = episode with { DismissedUtc = at };
            }
        }
    }

    private static bool IsOpenEpisodeFor(IncidentEpisode episode, string incidentId) =>
        episode.IsOpen && string.Equals(episode.IncidentId, incidentId, StringComparison.OrdinalIgnoreCase);
}