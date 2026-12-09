namespace SsdWatchdog.Detection;

/// <summary>One process's observed write rate at the current sample time.</summary>
/// <param name="ProcessName">Process instance name as reported by the counter (e.g. "chrome").</param>
/// <param name="BytesPerSecond">Observed write bytes per second.</param>
/// <param name="ImagePath">
/// Full image path of the process, when it could be resolved (ticket #7: the
/// allowlist path verification needs it; null otherwise - e.g. when no
/// allowlist entry requires a path). Filled in by the monitoring-side
/// enricher, never by the sampler itself.
/// </param>
public readonly record struct ProcessWriteRate(string ProcessName, double BytesPerSecond, string? ImagePath = null);

/// <summary>One drive's observed write rate at the current sample time.</summary>
/// <param name="Drive">Drive instance name as reported by the counter (e.g. "C:").</param>
/// <param name="BytesPerSecond">Observed write bytes per second.</param>
public readonly record struct DriveWriteRate(string Drive, double BytesPerSecond);

/// <summary>
/// One installed software version reported by the exposure scanner (ticket #4).
/// <paramref name="Software"/> is a source display name (e.g. an uninstall-key
/// DisplayName or a browser-extension name); Signatures match against it.
/// </summary>
/// <param name="Software">Display name of the installed software.</param>
/// <param name="Version">Version string as reported (e.g. "621.14", "26.10.2").</param>
public readonly record struct InstalledVersion(string Software, string Version);

/// <summary>
/// One artifact-location hit (ticket #4): a watched path belonging to a known
/// runaway writer showed recent activity. File-level evidence that corroborates
/// (or, for shared-host writers like browsers, establishes) a Signature match.
/// </summary>
/// <param name="Path">Full path of the artifact that showed activity.</param>
public readonly record struct ArtifactHit(string Path);

/// <summary>
/// One observation tick fed to the Detection Engine: per-process write rates,
/// per-drive write rates, and the composite idle signal (input-idle OR a
/// CPU+disk lull - composed by the idle adapter, fed here as a plain bool so
/// engine tests can script it regardless of how it is produced).
///
/// Ticket #4 (Signatures/Exposure) extends this batch with installed versions
/// and artifact hits rather than reworking the engine boundary.
/// </summary>
/// <param name="Processes">Write rates observed this tick.</param>
/// <param name="Drives">Write rates observed this tick.</param>
/// <param name="IsIdle">Composite idle signal: true when the PC is idle.</param>
/// <param name="InstalledVersions">Latest exposure-scan results (empty until the first scan completes).</param>
/// <param name="ArtifactHits">Artifact locations that showed activity this tick.</param>
public sealed record ObservationBatch(
    IReadOnlyList<ProcessWriteRate> Processes,
    IReadOnlyList<DriveWriteRate> Drives,
    bool IsIdle,
    IReadOnlyList<InstalledVersion>? InstalledVersions = null,
    IReadOnlyList<ArtifactHit>? ArtifactHits = null);