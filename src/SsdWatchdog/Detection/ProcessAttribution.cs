namespace SsdWatchdog.Detection;

/// <summary>
/// One process's writes to one volume over the rolling 24 h attribution
/// window (ticket #25): the drive figure behind a daily-budget incident's
/// Advanced-timeline detail ("which SSD is taking the wear", user story 15).
/// A null <see cref="Drive"/> means the writes landed on a path with no
/// drive-letter root (UNC, rootless): attribution degrades to unknown, never
/// to a wrong drive (the rollup row's contract, single-sourced upstream at
/// <c>FileMinuteRollup.DriveFromPathRoot</c>).
/// </summary>
/// <param name="Drive">The drive letter ("C:", canonical upper case), or null when unknown.</param>
/// <param name="WriteBytes">Bytes written to that volume within the rolling window.</param>
public sealed record VolumeTotal(string? Drive, long WriteBytes);

/// <summary>
/// One process's writes to one file over the rolling 24 h attribution window
/// (ticket #25): the file figure behind a daily-budget incident's detail -
/// "the log a driver rewrites every second" (user story 16).
/// </summary>
/// <param name="FilePath">The file's path, in drive-letter shape, as first seen.</param>
/// <param name="WriteBytes">Bytes written to that file within the rolling window.</param>
public sealed record FileTotal(string FilePath, long WriteBytes);

/// <summary>
/// One process's attribution over the rolling 24 h window (ticket #25): its
/// writes grouped by volume and by file, biggest first - the figures a
/// daily-budget incident's Advanced-timeline detail carries. A read-only
/// projection at the engine seam, like <see cref="ProcessWriteTotal"/>; the
/// views cut the detail lines (the copy seam decides how many to show).
/// </summary>
public sealed record ProcessAttribution(
    /// <summary>The process the figures belong to (the attribution window's key).</summary>
    string ProcessName,

    /// <summary>The process's writes by volume, biggest first (ties by drive ordinal).</summary>
    IReadOnlyList<VolumeTotal> Volumes,

    /// <summary>The process's writes by file, biggest first (ties by path ordinal).</summary>
    IReadOnlyList<FileTotal> Files);