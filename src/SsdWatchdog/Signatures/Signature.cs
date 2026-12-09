namespace SsdWatchdog.Signatures;

/// <summary>
/// Whether the vendor confirmed the bug. The Simple view's wording differs
/// for report-based Signatures (spec: curated Signatures carry a
/// confidence/vendor-confirmation flag).
/// </summary>
public enum SignatureConfidence
{
    /// <summary>The vendor acknowledged the bug and shipped a fix (NVIDIA, AMD).</summary>
    VendorConfirmed,

    /// <summary>Report-based: user measurements only, no vendor confirmation (Razer, Adobe).</summary>
    ReportBased,
}

/// <summary>
/// One affected-version range from the Signature feed. Comparison uses
/// <c>NuGetVersion</c> semantics (missing segments count as zero, so
/// "621.14" == "621.14.0"); strict SemanticVersion is NOT used because it
/// rejects two-part versions like "621.14".
///
/// Two forms (exactly one applies; FloatPrefix wins when set):
///   - min/max bounds, each optionally exclusive (MinInclusive/MaxInclusive,
///     both default true - the affected bug versions themselves are affected);
///   - FloatPrefix, a dotted version prefix like "26.10." matching every
///     version in that line (the "26.10.x" wildcard form).
/// </summary>
public sealed class VersionRangeSpec
{
    /// <summary>Lower bound (inclusive unless MinInclusive is false). Null = no lower bound.</summary>
    public string? Min { get; init; }

    /// <summary>Upper bound (inclusive unless MaxInclusive is false). Null = no upper bound.</summary>
    public string? Max { get; init; }

    public bool MinInclusive { get; init; } = true;

    public bool MaxInclusive { get; init; } = true;

    /// <summary>
    /// Dotted prefix (e.g. "26.10.") matched segment-wise against the
    /// installed version: "26.10.1" and "26.10.2" match, "26.11.1" and
    /// "26.100.1" do not. Null = bounds form.
    /// </summary>
    public string? FloatPrefix { get; init; }

    /// <summary>
    /// The range as plain text for the Advanced view's Exposure table (ticket
    /// #8's "Affected range (Signature)" column): the wildcard line as
    /// "26.10.x", bounds as "621.14 - 621.24" (a min == max range names the
    /// single version), open ends as "621.14 and later" / "up to 621.24".
    /// Display only - matching semantics live in <see cref="VersionMatcher"/>.
    /// </summary>
    public string Describe()
    {
        if (!string.IsNullOrWhiteSpace(FloatPrefix))
        {
            return $"{FloatPrefix.TrimEnd('.')}.x";
        }

        if (Min is { } min && Max is { } max)
        {
            return min == max ? min : $"{min} - {max}";
        }

        if (Min is { } onlyMin)
        {
            return $"{onlyMin} and later";
        }

        if (Max is { } onlyMax)
        {
            return $"up to {onlyMax}";
        }

        return "any version";
    }
}

/// <summary>The fix pointer: one clear fix action (version numbers allowed inside it).</summary>
public sealed class SignatureFix
{
    /// <summary>The fixed version, when the feed knows one (e.g. "621.40").</summary>
    public string? Version { get; init; }

    /// <summary>The single clear fix action, in plain language.</summary>
    public string Action { get; init; } = "";
}

/// <summary>
/// A curated Signature: one known Runaway writer - affected software and
/// version ranges, write-behaviour pattern, artifact paths, observed rate
/// bands, and fix pointers (spec: Signature system; GLOSSARY). Static,
/// PR-able JSON in the repo's signatures/ folder, embedded into the app.
/// </summary>
public sealed class Signature
{
    /// <summary>Stable slug, unique across the feed (e.g. "nvidia-nvlog-rewrite").</summary>
    public string Id { get; init; } = "";

    /// <summary>Plain-language name of the affected software (e.g. "NVIDIA graphics driver").</summary>
    public string Software { get; init; } = "";

    /// <summary>What goes wrong, in plain language (write-behaviour pattern).</summary>
    public string Problem { get; init; } = "";

    public SignatureConfidence Confidence { get; init; }

    /// <summary>Process names to watch for (matched case-insensitively; ".exe" and "#N" suffixes are ignored).</summary>
    public IReadOnlyList<string> Processes { get; init; } = [];

    /// <summary>
    /// True when the process name alone is not enough (shared-host writers
    /// like a browser): the match also needs an artifact hit from
    /// <see cref="Artifacts"/> in the same observation batch.
    /// </summary>
    public bool RequireArtifactEvidence { get; init; }

    /// <summary>
    /// Artifact locations (path templates; "*" matches one path segment;
    /// environment variables like %LOCALAPPDATA% are expanded).
    /// </summary>
    public IReadOnlyList<string> Artifacts { get; init; } = [];

    /// <summary>Observed write-rate band, in plain language (from the research report).</summary>
    public string ObservedRates { get; init; } = "";

    /// <summary>
    /// Affected version ranges (any-of). Empty for report-based Signatures
    /// with no confirmed range - those match on process/artifact evidence.
    /// </summary>
    public IReadOnlyList<VersionRangeSpec> AffectedVersions { get; init; } = [];

    /// <summary>
    /// Installed-software display names (case-insensitive "contains") that
    /// <see cref="AffectedVersions"/> applies to - e.g. "NVIDIA Graphics Driver".
    /// </summary>
    public IReadOnlyList<string> VersionNames { get; init; } = [];

    public SignatureFix Fix { get; init; } = new();

    /// <summary>Primary sources (bug reports, advisories) - for reviewers, never shown in the Simple view.</summary>
    public IReadOnlyList<string> Sources { get; init; } = [];
}