using NuGet.Versioning;

namespace SsdWatchdog.Signatures;

/// <summary>
/// Version-range matching for the Signature feed (ticket #4). Uses
/// <see cref="NuGetVersion"/> semantics deliberately: missing segments count
/// as zero ("621.14" == "621.14.0"), which is exactly the padding behaviour
/// the feed needs. Strict SemanticVersion is NOT used - it rejects two-part
/// versions like "621.14".
/// </summary>
public static class VersionMatcher
{
    /// <summary>
    /// True when <paramref name="version"/> falls inside any of
    /// <paramref name="ranges"/>. An unparseable version (or an empty range
    /// list) is never a match - the exposure scan degrades gracefully.
    /// </summary>
    public static bool IsAffected(IReadOnlyList<VersionRangeSpec> ranges, string version)
    {
        if (ranges.Count == 0 || !NuGetVersion.TryParse(version, out var parsed))
        {
            return false;
        }

        return ranges.Any(range => Contains(range, parsed));
    }

    private static bool Contains(VersionRangeSpec spec, NuGetVersion version)
    {
        if (!string.IsNullOrWhiteSpace(spec.FloatPrefix))
        {
            return FloatPrefixContains(spec.FloatPrefix, version);
        }

        var hasBounds = false;

        if (!string.IsNullOrWhiteSpace(spec.Min))
        {
            if (!NuGetVersion.TryParse(spec.Min, out var min))
            {
                return false; // malformed bound: the range is unusable, not a match
            }

            hasBounds = true;
            var cmp = version.CompareTo(min);
            if (spec.MinInclusive ? cmp < 0 : cmp <= 0)
            {
                return false;
            }
        }

        if (!string.IsNullOrWhiteSpace(spec.Max))
        {
            if (!NuGetVersion.TryParse(spec.Max, out var max))
            {
                return false;
            }

            hasBounds = true;
            var cmp = version.CompareTo(max);
            if (spec.MaxInclusive ? cmp > 0 : cmp >= 0)
            {
                return false;
            }
        }

        return hasBounds; // a range with neither bounds nor a prefix matches nothing
    }

    /// <summary>
    /// Segment-wise prefix match: "26.10." matches 26.10.1, 26.10.2 and
    /// (padded) 26.10.0, but not 26.11.1 or 26.100.1 - segments compare as
    /// numbers, never as text prefixes.
    /// </summary>
    private static bool FloatPrefixContains(string prefix, NuGetVersion version)
    {
        var prefixSegments = prefix.Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (prefixSegments.Length == 0)
        {
            return false;
        }

        // NuGetVersion pads missing segments with zero, so the version
        // always has at least Major/Minor/Patch.
        var versionSegments = new[] { version.Major, version.Minor, version.Patch, version.Revision };
        if (prefixSegments.Length > versionSegments.Length)
        {
            return false;
        }

        for (var i = 0; i < prefixSegments.Length; i++)
        {
            if (!int.TryParse(prefixSegments[i], out var prefixSegment))
            {
                return false; // a wildcard segment inside the prefix: not supported
            }

            if (versionSegments[i] != prefixSegment)
            {
                return false;
            }
        }

        return true;
    }
}