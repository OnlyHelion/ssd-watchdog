using System.Runtime.InteropServices;
using System.Text;

namespace SsdWatchdog.DeepScan;

/// <summary>
/// Builds the volume-number -> drive-letter map the path normaliser needs
/// (ticket #24; ADR-0002 measured caveat: names arrive as
/// \Device\HarddiskVolumeN\...). The map is built the way probe P4 verified:
/// QueryDosDevice("X:") returns \Device\HarddiskVolumeN for every ready drive,
/// so enumerating A-Z and parsing the target inverts it to N -> letter.
///
/// Adapter code (P/Invoke, no unit surface - verified on hardware): the pure
/// normalisation that CONSUMES the map lives in <see cref="VolumePathNormalizer"/>
/// (tested). Read-only, per-user, works without elevation (probe P4 ran
/// non-elevated). Volumes that change (hot-plug) are picked up by the
/// collector's rate-limited lazy refresh.
/// </summary>
internal static class VolumeMapBuilder
{
    /// <summary>
    /// Builds the current volume-number -> drive-letter map (e.g. 4 -> "C").
    /// Drives that are not ready, or whose DOS device target is not a
    /// \Device\HarddiskVolumeN path, are skipped (their writes - if any - pass
    /// through unmapped: null drive, row still recorded). Never throws.
    /// </summary>
    public static Dictionary<int, string> Build()
    {
        var map = new Dictionary<int, string>();
        try
        {
            foreach (char letter in "ABCDEFGHIJKLMNOPQRSTUVWXYZ")
            {
                // QueryDosDevice("C:") returns "\Device\HarddiskVolume4" (probe
                // P4); parse the volume number straight off the target.
                string target = QueryDosDeviceTarget(letter + ":");
                if (target.Length > 0
                    && VolumePathNormalizer.TryParseHarddiskVolume(target, out int volumeNumber, out _)
                    && !map.ContainsKey(volumeNumber))
                {
                    map[volumeNumber] = letter.ToString();
                }
            }
        }
        catch (Exception ex)
        {
            // A failed enumeration degrades to whatever was built (or empty -
            // every \Device\ path passes through, null drive, rows still
            // recorded). Never fatal.
            System.Diagnostics.Debug.WriteLine($"[ssd-watchdog] volume-map build failed: {ex.Message}");
        }
        return map;
    }

    /// <summary>QueryDosDeviceW for one DOS device name; empty on failure.</summary>
    private static string QueryDosDeviceTarget(string dosDevice)
    {
        // A generous buffer: a \Device\ target is short, but QueryDosDevice
        // wants room for the full path.
        var buffer = new StringBuilder(1024);
        uint returned = QueryDosDevice(dosDevice, buffer, buffer.Capacity);
        if (returned == 0)
        {
            return string.Empty;
        }
        // Do NOT trust the native return value as the string length. Hardware
        // (ticket #24) measured QueryDosDeviceW returning 25 for the
        // 23-character "\Device\HarddiskVolume4": the P/Invoke marshaller
        // sets the StringBuilder's Length from its own NUL scan (23 here), so
        // ToString(0, returned) threw ArgumentOutOfRangeException, Build()'s
        // catch swallowed it, and the map came back EMPTY (the \Device\ paths
        // then leaked unmapped into the store). buffer.ToString() returns the
        // reliable marshalled content regardless of the native return value.
        return buffer.ToString();
    }

    // EntryPoint is EXPLICIT on purpose (hardware-verified, ticket #24): the
    // shipped attribute had ExactSpelling=true, which made the runtime bind
    // the literal method name "QueryDosDevice" - kernel32 only exports
    // QueryDosDeviceA/W, so every call threw EntryPointNotFoundException, the
    // catch above swallowed it, the map came back EMPTY, and \Device\ paths
    // leaked unmapped into the store (probe-confirmed). An explicit W entry
    // point + CharSet.Unicode is the only unambiguous form; do not "simplify"
    // it back to suffix guessing.
    [DllImport("kernel32.dll", EntryPoint = "QueryDosDeviceW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint QueryDosDevice(string lpDeviceName, StringBuilder lpTargetPath, int ucchMax);
}