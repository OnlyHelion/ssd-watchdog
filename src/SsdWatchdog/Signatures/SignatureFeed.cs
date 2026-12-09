using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SsdWatchdog.Signatures;

/// <summary>
/// The Signature feed: curated, static, PR-able JSON (spec: no auto-scraping).
/// The feed lives in the repo's signatures/ folder and is embedded into the
/// app at build time, so the single-file publish stays a single file and the
/// curated feed always loads. A malformed document is skipped (with a debug
/// log), never fatal - detection keeps working with what loaded.
///
/// On top of the embedded feed, an admin may keep their own signature files
/// in <see cref="DefaultOnDiskDirectory"/> (%LOCALAPPDATA%\SSD Watchdog\
/// signatures): <see cref="Load"/> merges them onto the embedded feed - an
/// entry with the same id REPLACES the embedded one (feed order kept), new
/// ids are APPENDED (file order), and bad files are skipped with the same
/// discipline as the embedded loader. The repo feed stays the PR-able source
/// of truth; the on-disk directory is the local override/extension point.
/// </summary>
public sealed class SignatureFeed
{
    /// <summary>The only feed version this loader understands.</summary>
    public const int SupportedFeedVersion = 1;

    /// <summary>
    /// The admin's on-disk signatures home: %LOCALAPPDATA%\SSD Watchdog\
    /// signatures (the same folder as config.json). *.json files in it are
    /// merged onto the embedded feed by <see cref="Load"/>.
    /// </summary>
    public static string DefaultOnDiskDirectory => System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "SSD Watchdog",
        "signatures");

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    private SignatureFeed(IReadOnlyList<Signature> signatures)
    {
        Signatures = signatures;
    }

    /// <summary>The curated Signatures, in feed order.</summary>
    public IReadOnlyList<Signature> Signatures { get; }

    /// <summary>Loads every embedded feed document (signatures/*.json).</summary>
    public static SignatureFeed LoadBundled() => Parse(LoadBundledDocuments());

    /// <summary>
    /// Loads the embedded feed merged with the admin's on-disk signatures
    /// directory (<paramref name="onDiskDirectory"/>/*.json). On-disk entries
    /// OVERRIDE embedded entries by id and ADD new ones (see
    /// <see cref="Merge"/>); a null/missing/unreadable directory degrades to
    /// the embedded feed alone, never to a failure.
    /// </summary>
    public static SignatureFeed Load(string? onDiskDirectory = null)
    {
        var bundled = LoadBundledDocuments();
        if (string.IsNullOrWhiteSpace(onDiskDirectory))
        {
            return Parse(bundled);
        }

        var onDisk = new List<string>();
        try
        {
            if (Directory.Exists(onDiskDirectory))
            {
                foreach (var file in Directory
                    .EnumerateFiles(onDiskDirectory, "*.json")
                    .OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
                {
                    try
                    {
                        onDisk.Add(File.ReadAllText(file));
                    }
                    catch (Exception ex)
                    {
                        // One unreadable file (locked, denied, ...): skipped,
                        // the rest of the directory still merges.
                        Debug.WriteLine($"[ssd-watchdog] on-disk signature file '{file}' could not be read: {ex.Message}");
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[ssd-watchdog] on-disk signatures directory '{onDiskDirectory}' could not be read: {ex.Message}");
        }

        return Merge(bundled, onDisk);
    }

    /// <summary>
    /// Merges <paramref name="overrideDocuments"/> (the admin's on-disk
    /// files) onto <paramref name="baseDocuments"/> (the embedded feed):
    /// an override with a base id REPLACES it in place (base feed order
    /// kept); an override-only id is APPENDED (override document order,
    /// which is the file-name order the loader reads in). Both sides follow
    /// the loader's discipline - malformed documents, newer feed versions,
    /// and id-less entries are skipped; duplicate ids within one side keep
    /// the first entry. Ids match case-insensitively.
    /// </summary>
    public static SignatureFeed Merge(IEnumerable<string> baseDocuments, IEnumerable<string> overrideDocuments)
    {
        var baseSignatures = ParseDocuments(baseDocuments);
        var overrideSignatures = ParseDocuments(overrideDocuments);

        var overridesById = new Dictionary<string, Signature>(StringComparer.OrdinalIgnoreCase);
        foreach (var sig in overrideSignatures)
        {
            overridesById[sig.Id] = sig; // ParseDocuments deduped: first wins
        }

        var merged = new List<Signature>(baseSignatures.Count + overrideSignatures.Count);
        var overridden = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var sig in baseSignatures)
        {
            if (overridesById.TryGetValue(sig.Id, out var replacement))
            {
                merged.Add(replacement);
                overridden.Add(sig.Id);
            }
            else
            {
                merged.Add(sig);
            }
        }

        foreach (var sig in overrideSignatures)
        {
            if (!overridden.Contains(sig.Id))
            {
                merged.Add(sig);
            }
        }

        return new SignatureFeed(merged);
    }

    /// <summary>Parses feed documents (one JSON object per string); bad documents are skipped.</summary>
    public static SignatureFeed Parse(IEnumerable<string> documents) => new(ParseDocuments(documents));

    private static List<Signature> ParseDocuments(IEnumerable<string> documents)
    {
        var signatures = new List<Signature>();
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var document in documents)
        {
            FeedDocument? parsed;
            try
            {
                parsed = JsonSerializer.Deserialize<FeedDocument>(document, JsonOptions);
            }
            catch (JsonException ex)
            {
                Debug.WriteLine($"[ssd-watchdog] signature feed document skipped (malformed JSON): {ex.Message}");
                continue;
            }

            if (parsed?.Signatures is null)
            {
                continue;
            }

            if (parsed.FeedVersion > SupportedFeedVersion)
            {
                // A newer feed format this build does not understand: skip it
                // rather than misread it.
                Debug.WriteLine($"[ssd-watchdog] signature feed document skipped (feed version {parsed.FeedVersion} > {SupportedFeedVersion}).");
                continue;
            }

            foreach (var sig in parsed.Signatures)
            {
                if (string.IsNullOrWhiteSpace(sig.Id))
                {
                    Debug.WriteLine("[ssd-watchdog] signature skipped (no id).");
                    continue;
                }

                if (!seenIds.Add(sig.Id))
                {
                    // Duplicate ids are a curation error: first entry wins,
                    // deterministically.
                    Debug.WriteLine($"[ssd-watchdog] signature '{sig.Id}' skipped (duplicate id).");
                    continue;
                }

                signatures.Add(sig);
            }
        }

        return signatures;
    }

    private static List<string> LoadBundledDocuments()
    {
        var assembly = Assembly.GetExecutingAssembly();
        var names = assembly.GetManifestResourceNames()
            .Where(n => n.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
                        && n.Contains("signatures", StringComparison.OrdinalIgnoreCase))
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase);

        var documents = new List<string>();
        foreach (var name in names)
        {
            try
            {
                using var stream = assembly.GetManifestResourceStream(name);
                if (stream is not null)
                {
                    using var reader = new StreamReader(stream);
                    documents.Add(reader.ReadToEnd());
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[ssd-watchdog] signature feed document '{name}' could not be read: {ex.Message}");
            }
        }

        return documents;
    }

    private sealed class FeedDocument
    {
        public int FeedVersion { get; init; }
        public List<Signature>? Signatures { get; init; }
    }
}