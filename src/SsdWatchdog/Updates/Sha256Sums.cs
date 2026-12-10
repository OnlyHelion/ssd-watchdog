namespace SsdWatchdog.Updates;

/// <summary>
/// The release's published SHA256 sums (SHA256SUMS.txt, staged by the release
/// workflow): lines of "<64 hex sha256><whitespace><file name>". Parsed here -
/// pure and fail-closed: any line the app cannot trust rejects the WHOLE file,
/// so a malformed or tampered sums file can never verify a download (ticket
/// #28). The unparseable case reaches <see cref="UpdateHandoff.Verify"/> as a
/// null sums, which fails closed the same way.
/// </summary>
public sealed class Sha256Sums
{
    private readonly Dictionary<string, string> _hashByName;

    private Sha256Sums(Dictionary<string, string> hashByName) => _hashByName = hashByName;

    /// <summary>
    /// Pure: parse one SHA256SUMS.txt. Blank lines are skipped (a trailing
    /// newline is normal); every other line must be a 64-hex-digit hash, a
    /// run of spaces/tabs, then a file name. Anything else - a short or
    /// non-hex hash, a missing name, an empty file - fails the whole parse.
    /// Hashes are normalized to lowercase; name lookups are case-insensitive
    /// (Windows file names are).
    /// </summary>
    public static bool TryParse(string? text, out Sha256Sums? sums)
    {
        sums = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            // No content: nothing to verify against. Fail closed.
            return false;
        }

        var byName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rawLine in text.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0)
            {
                continue; // blank line: tolerated, not trusted
            }

            var separator = line.IndexOfAny([' ', '\t']);
            if (separator < 0)
            {
                return false; // no hash/name split at all
            }

            // Skip the whole whitespace run between hash and name.
            var nameStart = separator;
            while (nameStart < line.Length && (line[nameStart] == ' ' || line[nameStart] == '\t'))
            {
                nameStart++;
            }

            if (nameStart >= line.Length)
            {
                return false; // a hash with no file name
            }

            var hash = line[..separator];
            if (hash.Length != 64 || !IsHexDigits(hash))
            {
                return false; // not a SHA-256 hex digest
            }

            byName[line[nameStart..]] = hash.ToLowerInvariant();
        }

        sums = new Sha256Sums(byName);
        return true;
    }

    /// <summary>
    /// Pure: the published (lowercase) hash for one asset name, or false when
    /// the sums do not list it - the caller fails closed on that.
    /// </summary>
    public bool TryGetHash(string assetName, out string hash)
    {
        if (_hashByName.TryGetValue(assetName, out var found))
        {
            hash = found;
            return true;
        }

        hash = string.Empty;
        return false;
    }

    private static bool IsHexDigits(string text)
    {
        foreach (var c in text)
        {
            var isHex = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
            if (!isHex)
            {
                return false;
            }
        }

        return true;
    }
}