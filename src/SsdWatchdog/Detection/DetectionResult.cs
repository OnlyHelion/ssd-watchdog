using SsdWatchdog.Smart;

namespace SsdWatchdog.Detection;

/// <summary>Per-drive status for the Simple view ("Healthy" / "Writing too much").</summary>
public enum DriveState
{
    /// <summary>Nothing unusual detected on this drive.</summary>
    Healthy,

    /// <summary>An active anomaly incident affects this drive (generic rules, amber).</summary>
    WritingTooMuch,

    /// <summary>An active Signature-confirmed incident affects this drive (red, ticket #4).</summary>
    KnownProblem,
}

/// <summary>
/// Snapshot of one drive's status, emitted with every engine result.
/// </summary>
/// <param name="Drive">Drive letter instance (e.g. "C:").</param>
/// <param name="State">Traffic-light state for the row.</param>
/// <param name="WriteBytesPerSecond">The drive's observed write rate this tick.</param>
/// <param name="ActiveIncidentIds">Ids of incidents affecting this drive.</param>
/// <param name="Wear">The drive's SMART wear data from the last hourly sample,
/// when available (ticket #5). Null until the first SMART sample or when the
/// drive's health cannot be read - the row then shows no wear line.</param>
public sealed record DriveStatus(
    string Drive,
    DriveState State,
    double WriteBytesPerSecond,
    IReadOnlyList<string> ActiveIncidentIds,
    WearInfo? Wear = null);

/// <summary>
/// Why an incident was raised - the incident's cause-kind. (Named "kind", not
/// "rule": a Signature is a curated record, and GLOSSARY reserves "rule" away
/// from that vocabulary - the incident's cause is a different concept.)
/// </summary>
public enum IncidentKind
{
    /// <summary>Idle write rate at or above the threshold, sustained for the configured duration.</summary>
    SustainedIdleWrite,

    /// <summary>A process exceeded its per-process daily budget (rolling 24 hours).</summary>
    DailyBudgetExceeded,

    /// <summary>
    /// A runaway writer was matched to a Signature (ticket #4): the problem is
    /// named, the fix is known, and the Simple view shows it in red.
    /// </summary>
    SignatureMatch,
}

/// <summary>
/// A detected problem. Incidents persist until dismissed (spec: user story 18);
/// each incident raises exactly one alert (spec: user story 17).
/// </summary>
public sealed record Incident(
    string Id,
    IncidentKind Kind,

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
///
/// For Signature-confirmed incidents (ticket #4) the alert carries the match
/// so the toast can name the bug and its one fix action.
/// </summary>
/// <param name="Incident">The incident being announced.</param>
/// <param name="Signature">The Signature match behind the incident, when it is Signature-confirmed.</param>
public sealed record AnomalyAlert(Incident Incident, SignatureMatch? Signature = null);

/// <summary>
/// A Runaway writer matched to a Signature (ticket #4): the problem is named
/// and comes with exactly one clear fix action. Plain-language strings are
/// curated in the Signature feed; the copy seam shapes them for toast and view.
/// </summary>
public sealed record SignatureMatch(
    /// <summary>Stable Signature id from the feed.</summary>
    string SignatureId,

    /// <summary>The id of the incident this match raised ("signature-match:&lt;process&gt;").</summary>
    string IncidentId,

    /// <summary>Plain-language name of the affected software (e.g. "NVIDIA graphics driver").</summary>
    string Software,

    /// <summary>Whether the vendor confirmed the bug (wording differs for report-based Signatures).</summary>
    bool VendorConfirmed,

    /// <summary>The one clear fix action, in plain language (version numbers allowed here).</summary>
    string FixAction,

    /// <summary>The runaway writer process that triggered the match.</summary>
    string Process,

    /// <summary>The drive affected, when known.</summary>
    string? Drive);

/// <summary>
/// One Exposure-scan finding (ticket #4): installed software whose version
/// falls inside a Signature's affected range. Emitted BEFORE any runaway write
/// is observed - the early warning.
/// </summary>
public sealed record ExposureResult(
    /// <summary>Stable Signature id from the feed.</summary>
    string SignatureId,

    /// <summary>Plain-language name of the affected software (from the Signature).</summary>
    string Software,

    /// <summary>Whether the vendor confirmed the bug (wording differs for report-based Signatures).</summary>
    bool VendorConfirmed,

    /// <summary>The installed software's display name as the scanner reported it.</summary>
    string InstalledAs,

    /// <summary>The installed version string that matched.</summary>
    string Version,

    /// <summary>The one clear fix action, in plain language (version numbers allowed here).</summary>
    string FixAction,

    /// <summary>
    /// The affected range as plain text (ticket #8: the Advanced view's
    /// Exposure table shows it - the feed's bounds spec rendered, e.g.
    /// "621.14 - 621.24"; several ranges join with " or "). Null when the
    /// feed entry carries no describable range.
    /// </summary>
    string? AffectedRange = null);

/// <summary>Everything the Detection Engine emits for one observation tick.</summary>
public sealed record DetectionResult(
    DateTimeOffset Timestamp,
    IReadOnlyList<Incident> NewIncidents,
    IReadOnlyList<AnomalyAlert> Alerts,
    IReadOnlyList<DriveStatus> DriveStatuses)
{
    /// <summary>Signature-confirmed matches raised this tick (ticket #4).</summary>
    public IReadOnlyList<SignatureMatch> SignatureMatches { get; init; } = [];

    /// <summary>Current Exposure-scan findings (ticket #4): installed versions inside affected ranges.</summary>
    public IReadOnlyList<ExposureResult> Exposures { get; init; } = [];

    /// <summary>
    /// Allowlisted writers observed writing this tick (ticket #7): deduped,
    /// normalised names. Suppressed from alerts and incidents, but kept
    /// visible - the Simple view shows a calm muted line ("visible without
    /// alarm"), and the Advanced view's leaderboard carries the full chip.
    /// </summary>
    public IReadOnlyList<string> AllowlistedWritersActive { get; init; } = [];

    /// <summary>
    /// The writers the engine presents as idle writers THIS TICK (ticket #3
    /// hand-check fix): raw observed process names (as the sampler reported
    /// them - instance identities, never normalised families) that are either
    ///   - writing at or above the configured idle-rate threshold while the PC
    ///     is idle, or
    ///   - named by an idle-write episode that is still open (incidents persist
    ///     until dismissed, so the engine's truth outlives the writing),
    /// allowlist-excluded in both cases.
    /// The views' amber "writing while idle" presentation must come from this
    /// set - never from "any write during idle" (that painted every background
    /// writer, 0.0 MB/s rows included, in the hand-check round 1).
    /// </summary>
    public IReadOnlyList<string> IdleWritersNow { get; init; } = [];
}