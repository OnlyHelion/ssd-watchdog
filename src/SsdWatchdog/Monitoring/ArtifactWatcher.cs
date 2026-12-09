using System.Diagnostics;
using System.IO;
using SsdWatchdog.Detection;

namespace SsdWatchdog.Monitoring;

/// <summary>
/// Watches the artifact locations of the curated Signatures (spec: known-
/// artifact watching corroborates rate anomalies with file-level evidence).
/// </summary>
public interface IArtifactWatcher
{
    /// <summary>
    /// Artifact hits for this tick. Throttled internally (re-checks every
    /// interval, serves the cached result between checks); never throws.
    /// </summary>
    IReadOnlyList<ArtifactHit> Sample();
}

/// <summary>
/// Thin adapter (ticket #4): checks the Signature feed's artifact path
/// templates for recent activity. A file or directory counts as active when
/// it (or, for directories, a file beneath it within a small depth) was last
/// written within the activity window. Path templates support "*" (one path
/// segment) and environment variables, matching the feed's schema.
///
/// Enumeration is bounded (depth and file count) so watching a large folder
/// stays cheap; a bounding miss only means "no hit this tick". Nothing here
/// writes anything - the watchdog must not become the problem it watches.
/// </summary>
public sealed class ArtifactWatcher : IArtifactWatcher
{
    private const int MaxDirectoryDepth = 3;
    private const int MaxEnumeratedFiles = 2000;

    private readonly IReadOnlyList<string> _templates;
    private readonly TimeSpan _checkInterval;
    private readonly TimeSpan _activityWindow;
    private readonly object _gate = new();

    private DateTimeOffset _lastCheck = DateTimeOffset.MinValue;
    private IReadOnlyList<ArtifactHit> _lastHits = [];

    public ArtifactWatcher(IEnumerable<string> artifactTemplates, MonitoringConfig config)
    {
        _templates = artifactTemplates.ToList();
        _checkInterval = config.ArtifactCheckInterval;
        _activityWindow = config.ArtifactActivityWindow;
    }

    public IReadOnlyList<ArtifactHit> Sample()
    {
        var now = DateTimeOffset.UtcNow;

        lock (_gate)
        {
            if (now - _lastCheck < _checkInterval)
            {
                return _lastHits;
            }

            _lastCheck = now;
        }

        try
        {
            var hits = Scan(now);
            lock (_gate) { _lastHits = hits; }
            return hits;
        }
        catch (Exception ex)
        {
            // A failed check yields no hits this tick; the next one retries.
            Debug.WriteLine($"[ssd-watchdog] artifact check failed: {ex.Message}");
            return [];
        }
    }

    private IReadOnlyList<ArtifactHit> Scan(DateTimeOffset now)
    {
        var cutoffUtc = now.UtcDateTime - _activityWindow;
        var hits = new List<ArtifactHit>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var template in _templates)
        {
            foreach (var path in ExpandTemplate(template))
            {
                if (!seen.Add(path))
                {
                    continue;
                }

                try
                {
                    if (Directory.Exists(path))
                    {
                        if (HasRecentActivity(path, cutoffUtc))
                        {
                            hits.Add(new ArtifactHit(path));
                        }
                    }
                    else if (File.Exists(path))
                    {
                        if (File.GetLastWriteTimeUtc(path) >= cutoffUtc)
                        {
                            hits.Add(new ArtifactHit(path));
                        }
                    }
                }
                catch (Exception)
                {
                    // Unreadable path (permissions, vanished mid-scan): no hit.
                }
            }
        }

        return hits;
    }

    /// <summary>
    /// Expands one feed template: environment variables first, then walks the
    /// segments - literal segments descend, "*" enumerates the subdirectories
    /// at that position. Returns the concrete paths the template covers (they
    /// need not exist; the caller checks).
    /// </summary>
    private static IEnumerable<string> ExpandTemplate(string template)
    {
        var expanded = Environment.ExpandEnvironmentVariables(template).Replace('/', '\\');
        var segments = expanded.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        return segments.Length == 0 ? [] : ExpandSegments(segments, 1, segments[0]);
    }

    private static IEnumerable<string> ExpandSegments(string[] segments, int index, string currentPath)
    {
        if (index >= segments.Length)
        {
            yield return currentPath;
            yield break;
        }

        var segment = segments[index];
        if (segment == "*")
        {
            string[] subDirectories;
            try
            {
                subDirectories = Directory.GetDirectories(currentPath);
            }
            catch (Exception)
            {
                yield break; // the wildcard's parent is gone: nothing to expand
            }

            foreach (var subDirectory in subDirectories)
            {
                foreach (var rest in ExpandSegments(segments, index + 1, subDirectory))
                {
                    yield return rest;
                }
            }

            yield break;
        }

        foreach (var rest in ExpandSegments(segments, index + 1, Path.Combine(currentPath, segment)))
        {
            yield return rest;
        }
    }

    private static bool HasRecentActivity(string directory, DateTime cutoffUtc)
    {
        // The directory's own timestamp changes when entries are added or
        // removed (e.g. a new dump file appears).
        try
        {
            if (Directory.GetLastWriteTimeUtc(directory) >= cutoffUtc)
            {
                return true;
            }
        }
        catch (Exception)
        {
            // Fall through to the file scan.
        }

        var stack = new Stack<(string Path, int Depth)>();
        stack.Push((directory, 0));
        var enumerated = 0;

        while (stack.Count > 0 && enumerated < MaxEnumeratedFiles)
        {
            var (path, depth) = stack.Pop();

            string[] files;
            try
            {
                files = Directory.GetFiles(path);
            }
            catch (Exception)
            {
                continue;
            }

            foreach (var file in files)
            {
                enumerated++;
                try
                {
                    if (File.GetLastWriteTimeUtc(file) >= cutoffUtc)
                    {
                        return true;
                    }
                }
                catch (Exception)
                {
                    // Unreadable file: ignore it.
                }
            }

            if (depth >= MaxDirectoryDepth)
            {
                continue;
            }

            try
            {
                foreach (var subDirectory in Directory.GetDirectories(path))
                {
                    stack.Push((subDirectory, depth + 1));
                }
            }
            catch (Exception)
            {
                // Unreadable directory: ignore it.
            }
        }

        return false;
    }
}