namespace SsdWatchdog.DeepScan;

/// <summary>
/// Volume-to-drive path normalisation (ticket #24; ADR-0002 measured caveat,
/// research addendum A2). The Kernel-File provider reports file names as
/// \Device\HarddiskVolumeN\... - never drive letters - so without this the
/// whole machine's writes would land in the null-drive bucket (spike-measured:
/// 744 MB of one window). The pure core here maps the measured \Device\ shape
/// to the seam's drive-letter shape ("C:\..."); everything else passes through
/// untouched.
///
/// The volume-number -> drive-letter map is built by the QueryDosDevice adapter
/// (probe P4: QueryDosDevice("X:") returns \Device\HarddiskVolumeN for every
/// ready drive; hardware-verified, no unit surface). An unmapped volume (no
/// drive letter - hidden/system/reserved) passes through as-is: #23's drive
/// derivation yields null for it and the row is still recorded - honest
/// degradation, never a wrong drive.
///
/// Pure logic - no P/Invoke, no I/O; the spike's path-volume code had ordering
/// bugs here, so the parsing edges are pinned by SsdWatchdog.Tests.
/// </summary>
public static class VolumePathNormalizer
{
    private const string DeviceVolumePrefix = @"\Device\HarddiskVolume";

    /// <summary>
    /// Normalise one provider path to the seam's drive-letter shape, given the
    /// current volume-number -> drive-letter map (e.g. 4 -> "C"). Returns the
    /// path unchanged when it is not a \Device\HarddiskVolumeN path or the
    /// volume has no mapped drive letter.
    /// </summary>
    public static string Normalize(string path, IReadOnlyDictionary<int, string> volumeToDriveLetter)
    {
        if (!TryParseHarddiskVolume(path, out int volumeNumber, out string remainder))
        {
            return path;
        }

        if (!volumeToDriveLetter.TryGetValue(volumeNumber, out string? letter))
        {
            return path; // unmapped volume: pass through (null drive, row still recorded)
        }

        return remainder.Length == 0
            ? letter + @":\"   // volume root -> drive root "C:\"
            : letter + ":" + remainder;
    }

    /// <summary>
    /// Pure parser for the measured \Device\HarddiskVolumeN shape. Splits the
    /// path into the volume number and the remainder (the part after the
    /// digits, starting with "\" or empty at the volume root). Rejects
    /// near-misses: no digits, a non-separator after the digits, other
    /// namespaces, short/empty input. The digit run is read greedily, so
    /// multi-digit numbers (HarddiskVolume14) parse as one number. The prefix
    /// match is case-tolerant (the provider's casing is fixed, but tolerant
    /// anyway).
    /// </summary>
    public static bool TryParseHarddiskVolume(string path, out int volumeNumber, out string remainder)
    {
        volumeNumber = 0;
        remainder = string.Empty;

        if (path.Length <= DeviceVolumePrefix.Length
            || !path.StartsWith(DeviceVolumePrefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        int i = DeviceVolumePrefix.Length;
        int digitsStart = i;
        while (i < path.Length && char.IsDigit(path[i]))
        {
            i++;
        }

        if (i == digitsStart || !int.TryParse(path.AsSpan(digitsStart, i - digitsStart), out volumeNumber))
        {
            return false; // no digits, or not an int
        }

        // After the digits: a path separator or the end of string (volume root).
        if (i < path.Length && path[i] != '\\')
        {
            return false;
        }

        remainder = path[i..];
        return true;
    }
}