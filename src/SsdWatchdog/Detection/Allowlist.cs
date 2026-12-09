using SsdWatchdog.Signatures;

namespace SsdWatchdog.Detection;

/// <summary>
/// Allowlist identity matching (ticket #7). PDH reports process instance names
/// as EXE base names with perfmon-style "#N" dedup suffixes, and they are
/// neither unique nor stable, so both sides of every comparison are normalised
/// (trim, strip "#N", strip ".exe" - the same normalisation the Signature
/// matcher uses) and compared OrdinalIgnoreCase: an entry "chrome" matches the
/// instances "chrome", "chrome#1" and "Chrome.exe" alike.
///
/// An entry with a <see cref="AllowlistEntry.Path"/> suppresses only when the
/// candidate's resolved image path matches too (OrdinalIgnoreCase - Windows
/// paths); an unresolvable path never suppresses, so a real problem surfaces
/// rather than hiding behind an unverifiable name. Name-only entries match on
/// the name alone - the allowlist is user-curated, trusted input, and the
/// spoofing caveat (any exe can be named after an allowlisted writer) is
/// documented rather than engineered around in v1.
/// </summary>
public static class Allowlist
{
    /// <summary>
    /// The entry that suppresses <paramref name="processName"/> (a PDH instance
    /// name), or null when no entry fully matches. A path-bearing entry
    /// requires <paramref name="imagePath"/> to match; null means "could not
    /// resolve" and does not suppress. Any fully-matching entry wins, so a
    /// name-only entry still suppresses when a path-bearing entry for the same
    /// name cannot be verified.
    /// </summary>
    public static AllowlistEntry? Match(
        IReadOnlyList<AllowlistEntry> allowlist,
        string processName,
        string? imagePath)
    {
        var normalised = Normalise(processName);
        if (normalised.Length == 0)
        {
            return null;
        }

        foreach (var entry in allowlist)
        {
            var entryName = Normalise(entry.Name);
            if (entryName.Length == 0)
            {
                continue; // entries without a name are inert
            }

            if (!string.Equals(entryName, normalised, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!string.IsNullOrWhiteSpace(entry.Path))
            {
                if (imagePath is null
                    || !string.Equals(entry.Path.Trim(), imagePath.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    continue; // path unverified or mismatched: this entry does not suppress
                }
            }

            return entry;
        }

        return null;
    }

    /// <summary>
    /// True when <paramref name="processName"/> matches an entry that carries a
    /// path - i.e. when its image path must be resolved before the entry can
    /// suppress it (the enricher's work list).
    /// </summary>
    public static bool NeedsPathVerification(IReadOnlyList<AllowlistEntry> allowlist, string processName)
    {
        var normalised = Normalise(processName);
        if (normalised.Length == 0)
        {
            return false;
        }

        return allowlist.Any(entry =>
        {
            var entryName = Normalise(entry.Name);
            return entryName.Length > 0
                && string.Equals(entryName, normalised, StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrWhiteSpace(entry.Path);
        });
    }

    private static string Normalise(string name) => SignatureMatcher.NormalizeProcessName(name);
}