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
/// </summary>
public sealed class SignatureFeed
{
    /// <summary>The only feed version this loader understands.</summary>
    public const int SupportedFeedVersion = 1;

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
    public static SignatureFeed LoadBundled()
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

        return Parse(documents);
    }

    /// <summary>Parses feed documents (one JSON object per string); bad documents are skipped.</summary>
    public static SignatureFeed Parse(IEnumerable<string> documents)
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

        return new SignatureFeed(signatures);
    }

    private sealed class FeedDocument
    {
        public int FeedVersion { get; init; }
        public List<Signature>? Signatures { get; init; }
    }
}