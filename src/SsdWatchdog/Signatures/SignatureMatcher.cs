namespace SsdWatchdog.Signatures;

/// <summary>
/// Runaway-writer and artifact matching against Signatures (ticket #4).
///
/// Process names are normalised before matching: PDH reports instance names
/// with a "#N" suffix for duplicates, and the ".exe" suffix may or may not
/// be present, so "NVDisplay.Container#1", "nvdisplay.container.exe" and the
/// feed's "NVDisplay.Container" are all the same process.
///
/// Artifact paths are matched segment-wise against the feed's templates:
/// "*" matches exactly one path segment, environment variables in templates
/// are expanded, and comparison is case-insensitive (Windows paths).
/// </summary>
public static class SignatureMatcher
{
    /// <summary>
    /// Normalises an observed process name for matching: trims, strips a
    /// trailing PDH "#N" instance suffix and a trailing ".exe".
    /// </summary>
    public static string NormalizeProcessName(string observed)
    {
        var name = observed.Trim();

        var hash = name.LastIndexOf('#');
        if (hash >= 0 && int.TryParse(name[(hash + 1)..], out _))
        {
            name = name[..hash];
        }

        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            name = name[..^4];
        }

        return name;
    }

    /// <summary>True when the observed process matches one of the Signature's watched process names.</summary>
    public static bool MatchesProcess(Signature signature, string observedProcessName)
    {
        var normalized = NormalizeProcessName(observedProcessName);
        return signature.Processes.Any(p =>
            string.Equals(NormalizeProcessName(p), normalized, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>True when the artifact path matches one of the Signature's artifact templates.</summary>
    public static bool MatchesArtifact(Signature signature, string artifactPath)
    {
        return signature.Artifacts.Any(template => TemplateMatches(template, artifactPath));
    }

    /// <summary>
    /// True when the observed runaway writer matches the Signature: process
    /// name match, plus - for shared-host writers (<see cref="Signature.RequireArtifactEvidence"/>)
    /// - at least one artifact hit from the Signature's locations.
    /// </summary>
    public static bool MatchesRunawayWriter(
        Signature signature,
        string observedProcessName,
        IEnumerable<string> artifactPaths)
    {
        if (!MatchesProcess(signature, observedProcessName))
        {
            return false;
        }

        if (!signature.RequireArtifactEvidence)
        {
            return true;
        }

        return artifactPaths.Any(path => MatchesArtifact(signature, path));
    }

    private static bool TemplateMatches(string template, string path)
    {
        var expanded = Environment.ExpandEnvironmentVariables(template).Replace('/', '\\');
        var templateSegments = expanded.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        var pathSegments = path.Replace('/', '\\').Split('\\', StringSplitOptions.RemoveEmptyEntries);

        if (templateSegments.Length != pathSegments.Length)
        {
            return false; // "*" matches exactly one segment, so lengths must agree
        }

        for (var i = 0; i < templateSegments.Length; i++)
        {
            if (templateSegments[i] == "*")
            {
                continue;
            }

            if (!string.Equals(templateSegments[i], pathSegments[i], StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }
}