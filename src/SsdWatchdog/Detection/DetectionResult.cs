namespace SsdWatchdog.Detection;

/// <summary>Per-drive status for the Simple view ("Healthy" / "Writing too much").</summary>
public enum DriveState
{
    /// <summary>Nothing unusual detected on this drive.</summary>
    Healthy,

    /// <summary>An active anomaly incident affects this drive.</summary>
    WritingTooMuch,
}

/// <summary>Snapshot of one drive's status, emitted with every engine result.</summary>
public sealed record DriveStatus(
    string Drive,
    DriveState State,
    double WriteBytesPerSecond,
    IReadOnlyList<string> ActiveIncidentIds);

/// <summary>Why an incident was raised.</summary>
public enum IncidentRule
{
    /// <summary>Idle write rate at or above the threshold, sustained for the configured duration.</summary>
    SustainedIdleWrite,

    /// <summary>A process exceeded its per-process daily budget (rolling 24 hours).</summary>
    DailyBudgetExceeded,
}

/// <summary>
/// A detected problem. Incidents persist until dismissed (spec: user story 18);
/// each incident raises exactly one alert (spec: user story 17).
/// </summary>
public sealed record Incident(
    string Id,
    IncidentRule Rule,

    /// <summary>What the incident is about: a drive (e.g. "C:") or a process name.</summary>
    string Subject,

    /// <summary>The drive affected, when known (budget incidents have no drive attribution in v1).</summary>
    string? Drive,

    /// <summary>The process named in the toast: the biggest writer behind this incident.</summary>
    string TopWriterProcess,

    DateTimeOffset StartedAt);

/// <summary>
/// "Notify once about this incident." Emitted exactly once per incident - at
/// incident creation. The toast layer is the only consumer; defense-in-depth
/// dedup at the toast layer uses <see cref="Incident.Id"/>.
/// </summary>
public sealed record AnomalyAlert(Incident Incident);

/// <summary>Everything the Detection Engine emits for one observation tick.</summary>
public sealed record DetectionResult(
    DateTimeOffset Timestamp,
    IReadOnlyList<Incident> NewIncidents,
    IReadOnlyList<AnomalyAlert> Alerts,
    IReadOnlyList<DriveStatus> DriveStatuses);