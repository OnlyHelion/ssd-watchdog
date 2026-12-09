namespace SsdWatchdog.Detection;

/// <summary>One process's observed write rate at the current sample time.</summary>
/// <param name="ProcessName">Process instance name as reported by the counter (e.g. "chrome").</param>
/// <param name="BytesPerSecond">Observed write bytes per second.</param>
public readonly record struct ProcessWriteRate(string ProcessName, double BytesPerSecond);

/// <summary>One drive's observed write rate at the current sample time.</summary>
/// <param name="Drive">Drive instance name as reported by the counter (e.g. "C:").</param>
/// <param name="BytesPerSecond">Observed write bytes per second.</param>
public readonly record struct DriveWriteRate(string Drive, double BytesPerSecond);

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
public sealed record ObservationBatch(
    IReadOnlyList<ProcessWriteRate> Processes,
    IReadOnlyList<DriveWriteRate> Drives,
    bool IsIdle);