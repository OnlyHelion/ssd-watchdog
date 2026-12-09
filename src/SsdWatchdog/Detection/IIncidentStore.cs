namespace SsdWatchdog.Detection;

/// <summary>
/// Severity vocabulary for the incident timeline (ticket #7; the Advanced
/// view's colours, ticket #8): red for a Signature-confirmed known problem,
/// amber for a generic anomaly.
/// </summary>
public enum IncidentSeverity
{
    /// <summary>Generic anomaly: amber, "attention".</summary>
    Attention,

    /// <summary>Signature-confirmed known problem: red.</summary>
    KnownProblem,
}

/// <summary>
/// One incident EPISODE as the store sees it (ticket #7). An incident id is a
/// deterministic key ("sustained-idle-write:C:", "daily-budget:&lt;process&gt;",
/// "signature-match:&lt;process&gt;"); every episode of that condition is its
/// own record, so the timeline keeps full history after dismissal.
///
/// Lifecycle (spec user stories 17-18): Opened -> Notified (the notified
/// marker is persisted WITH the row - mark-then-notify) -> optionally
/// Resolved -> Dismissed (terminal, no TTL: incidents persist until the user
/// dismisses them). Re-fire while open updates <see cref="LastSeenUtc"/>
/// without re-notifying; re-fire after dismissal opens a new episode.
/// </summary>
public sealed record IncidentEpisode(
    /// <summary>The deterministic incident key (see class remarks).</summary>
    string IncidentId,

    /// <summary>What kind of incident this is (the timeline's "kind").</summary>
    IncidentRule Rule,

    /// <summary>What the incident is about: a drive (e.g. "C:") or a process name.</summary>
    string Subject,

    /// <summary>The drive affected, when known.</summary>
    string? Drive,

    /// <summary>The process named in the notification: the biggest writer behind the episode.</summary>
    string TopWriterProcess,

    /// <summary>The Signature behind a named incident, when Signature-confirmed.</summary>
    string? SignatureId,

    DateTimeOffset OpenedUtc,

    /// <summary>Set WITH the row (same transaction): exactly one notification per incident, across restarts.</summary>
    DateTimeOffset? NotifiedUtc,

    /// <summary>Updated while the episode is open (re-fire without re-notify).</summary>
    DateTimeOffset? LastSeenUtc,

    /// <summary>Set when the user dismisses; terminal (no TTL, never pruned here).</summary>
    DateTimeOffset? DismissedUtc)
{
    /// <summary>Timeline severity: red for Signature-confirmed, amber otherwise.</summary>
    public IncidentSeverity Severity => Rule == IncidentRule.SignatureMatch
        ? IncidentSeverity.KnownProblem
        : IncidentSeverity.Attention;

    /// <summary>True until the user dismisses the episode.</summary>
    public bool IsOpen => DismissedUtc is null;
}

/// <summary>
/// Incident persistence for the lifecycle (ticket #7): incidents survive
/// restarts, notify exactly once each, and persist until dismissed.
///
/// Implementations MUST NOT throw - degrade internally (a failing store must
/// never take the watchdog down); the engine assumes the contract.
/// <see cref="RecordOpened"/> must persist the notified marker atomically
/// with the row (mark-then-notify: a crash between commit and toast display
/// loses the toast, never duplicates it - duplicates are the worse failure).
///
/// v1 wiring: <see cref="InMemoryIncidentStore"/> (in-process, no restart
/// persistence) until ticket #6's SQLite-backed store lands; the incidents
/// table there is the one legitimately non-append-only table (it UPDATEs on
/// dismissal), extended with the lifecycle columns this interface needs.
/// </summary>
public interface IIncidentStore
{
    /// <summary>
    /// Every persisted episode - open and dismissed - in no particular order
    /// (consumers order: the timeline sorts by opened, newest first). Used
    /// for the startup reload and the timeline/history query.
    /// </summary>
    IReadOnlyList<IncidentEpisode> LoadEpisodes();

    /// <summary>
    /// Persists a newly opened episode. The notified marker
    /// (<see cref="IncidentEpisode.NotifiedUtc"/>) is persisted WITH the row,
    /// in the same transaction.
    /// </summary>
    void RecordOpened(IncidentEpisode episode);

    /// <summary>
    /// Updates the open episode for <paramref name="incidentId"/> with
    /// <paramref name="at"/> as last-seen (condition re-fired while open: no
    /// re-notification). No-op when the id has no open episode.
    /// </summary>
    void TouchLastSeen(string incidentId, DateTimeOffset at);

    /// <summary>
    /// Marks the open episode for <paramref name="incidentId"/> dismissed at
    /// <paramref name="at"/> (terminal; the row stays as history). No-op when
    /// the id has no open episode.
    /// </summary>
    void MarkDismissed(string incidentId, DateTimeOffset at);
}