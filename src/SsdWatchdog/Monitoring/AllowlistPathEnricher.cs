using SsdWatchdog.Detection;

namespace SsdWatchdog.Monitoring;

/// <summary>
/// Enriches one sampling tick's process rates before the Detection Engine
/// sees them (ticket #7). The engine stays a pure seam; platform work
/// (instance name -> PID -> image path) happens here, behind
/// <see cref="IProcessImagePathResolver"/>.
/// </summary>
public interface IWriteRateEnricher
{
    /// <summary>The enriched rates. Never throws; degrades to the input list.</summary>
    IReadOnlyList<ProcessWriteRate> Enrich(IReadOnlyList<ProcessWriteRate> sampled);
}

/// <summary>
/// Resolves image paths ONLY for candidates whose normalised name matches a
/// path-bearing allowlist entry (<see cref="Allowlist.NeedsPathVerification"/>);
/// everything else passes through untouched. The allowlist is usually empty
/// or name-only, so the common tick does no resolution work at all, and a
/// candidate whose path cannot be resolved stays unverified (the engine then
/// does not suppress it - the conservative direction).
/// </summary>
public sealed class AllowlistPathEnricher : IWriteRateEnricher
{
    private readonly IReadOnlyList<AllowlistEntry> _allowlist;
    private readonly IProcessImagePathResolver _resolver;
    private readonly bool _anyEntryHasPath;

    public AllowlistPathEnricher(IReadOnlyList<AllowlistEntry> allowlist, IProcessImagePathResolver resolver)
    {
        _allowlist = allowlist;
        _resolver = resolver;
        _anyEntryHasPath = allowlist.Any(e => !string.IsNullOrWhiteSpace(e.Path));
    }

    public IReadOnlyList<ProcessWriteRate> Enrich(IReadOnlyList<ProcessWriteRate> sampled)
    {
        if (!_anyEntryHasPath)
        {
            return sampled; // no path-bearing entry: nothing can need verification
        }

        List<ProcessWriteRate>? enriched = null;
        for (var i = 0; i < sampled.Count; i++)
        {
            var process = sampled[i];
            if (process.ImagePath is not null
                || !Allowlist.NeedsPathVerification(_allowlist, process.ProcessName))
            {
                continue;
            }

            // The resolver contract is "never throws"; null means unresolved.
            var resolved = _resolver.Resolve(process.ProcessName);
            if (resolved is null)
            {
                continue;
            }

            enriched ??= new List<ProcessWriteRate>(sampled);
            enriched[i] = process with { ImagePath = resolved };
        }

        return enriched ?? sampled;
    }
}