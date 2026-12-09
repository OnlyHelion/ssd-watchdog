using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.Json;

namespace SsdWatchdog.Smart;

/// <summary>
/// One curated endurance rating: a model pattern plus its TBW per capacity band.
/// TBW is a warranty threshold, not a failure point - drives routinely survive
/// well past it (see docs/research/ssd-driver-write-wear.md section 3.2).
/// </summary>
/// <param name="ModelPattern">Case-insensitive substring matched against smartctl's
/// model_name after normalisation (underscores and runs of whitespace collapse to
/// single spaces - model strings use both separators).</param>
/// <param name="Bands">Capacity bands in any order; the first band (ascending) whose
/// AtOrBelowGb covers the drive's capacity in decimal GB wins.</param>
/// <param name="WarrantyYears">The rating's warranty period, when known.</param>
/// <param name="Source">Where the rating came from (datasheet / research report).</param>
public sealed record TbwEntry(
    string ModelPattern,
    IReadOnlyList<TbwBand> Bands,
    int? WarrantyYears = null,
    string? Source = null);

/// <summary>One capacity band of a TBW rating.</summary>
/// <param name="AtOrBelowGb">Band ceiling in decimal GB (drive capacity truncated to GB).</param>
/// <param name="Tbw">Rated terabytes written for capacities up to the ceiling.</param>
public readonly record struct TbwBand(int AtOrBelowGb, double Tbw);

/// <summary>
/// The curated model -> TBW rating table (ticket #5: TBW is NOT in SMART data, so
/// ratings are curated JSON, PR-able like Signatures, seeded from the research
/// report's section 3.2 and embedded in the app). Never invents a rating: an
/// unmatched model - or a model whose rating needs a capacity the report did not
/// provide - yields null and the drive takes the honest "rating unknown" path.
/// </summary>
public sealed class TbwRatingTable
{
    private const decimal BytesPerGb = 1_000_000_000m;

    private readonly IReadOnlyList<TbwEntry> _entries;

    public TbwRatingTable(IEnumerable<TbwEntry>? entries = null)
    {
        _entries = (entries ?? []).ToList();
    }

    /// <summary>
    /// Load the shipped table from the embedded tbw-ratings.json. A missing or
    /// corrupt resource degrades to an empty table (every drive takes the
    /// "rating unknown" path) - it never throws and never takes the app down.
    /// </summary>
    public static TbwRatingTable FromEmbedded()
    {
        try
        {
            var assembly = Assembly.GetExecutingAssembly();
            string? resourceName = assembly.GetManifestResourceNames()
                .FirstOrDefault(n => n.EndsWith("tbw-ratings.json", StringComparison.OrdinalIgnoreCase));
            if (resourceName is null)
            {
                Debug.WriteLine("[ssd-watchdog] tbw-ratings.json resource not found; TBW ratings unavailable.");
                return new TbwRatingTable();
            }

            using Stream stream = assembly.GetManifestResourceStream(resourceName)!;
            using var document = JsonDocument.Parse(stream);
            var entries = new List<TbwEntry>();

            if (document.RootElement.TryGetProperty("entries", out var entriesElement) &&
                entriesElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var element in entriesElement.EnumerateArray())
                {
                    var entry = ParseEntry(element);
                    if (entry is not null)
                    {
                        entries.Add(entry);
                    }
                }
            }

            return new TbwRatingTable(entries);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[ssd-watchdog] tbw-ratings.json could not be loaded: {ex.Message}");
            return new TbwRatingTable();
        }
    }

    /// <summary>
    /// Look up a model's TBW rating in decimal TB. Returns null when the model is
    /// unknown, when the entry's bands need a capacity the report did not provide
    /// (ATA reports carry no capacity), or when the capacity exceeds every band.
    /// Longest matching pattern wins (most specific model first).
    /// </summary>
    public double? LookUp(string modelName, long? capacityBytes)
    {
        if (_entries.Count == 0 || string.IsNullOrWhiteSpace(modelName))
        {
            return null;
        }

        string normalizedModel = Normalize(modelName);
        TbwEntry? best = null;
        int bestPatternLength = -1;

        foreach (var entry in _entries)
        {
            string pattern = Normalize(entry.ModelPattern);
            if (pattern.Length > 0 &&
                normalizedModel.Contains(pattern, StringComparison.OrdinalIgnoreCase) &&
                pattern.Length > bestPatternLength)
            {
                best = entry;
                bestPatternLength = pattern.Length;
            }
        }

        if (best is null || best.Bands.Count == 0)
        {
            return null;
        }

        if (capacityBytes is not { } bytes || bytes <= 0)
        {
            return null; // capacity unknown: the band cannot be chosen - no guessing
        }

        long capacityGb = (long)(bytes / BytesPerGb); // decimal GB, truncated

        foreach (var band in best.Bands.OrderBy(b => b.AtOrBelowGb))
        {
            if (capacityGb <= band.AtOrBelowGb)
            {
                return band.Tbw;
            }
        }

        return null; // capacity exceeds every band
    }

    private static TbwEntry? ParseEntry(JsonElement element)
    {
        try
        {
            if (!element.TryGetProperty("modelPattern", out var patternElement) ||
                patternElement.ValueKind != JsonValueKind.String)
            {
                return null;
            }

            string pattern = patternElement.GetString() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(pattern))
            {
                return null;
            }

            var bands = new List<TbwBand>();
            if (element.TryGetProperty("bands", out var bandsElement) &&
                bandsElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var bandElement in bandsElement.EnumerateArray())
                {
                    if (bandElement.TryGetProperty("atOrBelowGb", out var gbElement) &&
                        gbElement.TryGetInt32(out int atOrBelowGb) &&
                        bandElement.TryGetProperty("tbw", out var tbwElement) &&
                        tbwElement.TryGetDouble(out double tbw) &&
                        tbw > 0)
                    {
                        bands.Add(new TbwBand(atOrBelowGb, tbw));
                    }
                }
            }

            if (bands.Count == 0)
            {
                return null;
            }

            int? warrantyYears = element.TryGetProperty("warrantyYears", out var warrantyElement) &&
                warrantyElement.TryGetInt32(out int years)
                    ? years
                    : null;
            string? source = element.TryGetProperty("source", out var sourceElement) &&
                sourceElement.ValueKind == JsonValueKind.String
                    ? sourceElement.GetString()
                    : null;

            return new TbwEntry(pattern, bands, warrantyYears, source);
        }
        catch (Exception)
        {
            return null; // one malformed entry must not sink the table
        }
    }

    private static string Normalize(string value) =>
        string.Join(' ', value.Replace('_', ' ').Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}