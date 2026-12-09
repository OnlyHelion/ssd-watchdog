using SsdWatchdog.Detection;
using SsdWatchdog.Monitoring;

namespace SsdWatchdog.Tests.Monitoring;

/// <summary>
/// Ticket #7: the allowlist path enricher resolves image paths ONLY for
/// candidates whose normalised name matches a path-bearing allowlist entry -
/// everything else passes through untouched (resolution is a Win32 call per
/// candidate and must not run for the whole process table every tick).
/// The resolver itself (PDH "ID Process" -> PID -> QueryFullProcessImageName)
/// is a thin platform adapter with no unit surface; these tests fake it.
/// </summary>
public class AllowlistPathEnricherTests
{
    private const string ChromePath = @"C:\Program Files\Google\Chrome\Application\chrome.exe";

    private static AllowlistEntry ChromeEntry() => new("chrome", Path: ChromePath);

    private sealed class FakeResolver : IProcessImagePathResolver
    {
        public Dictionary<string, string?> Resolutions { get; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>Instance names the enricher asked about (the work list).</summary>
        public List<string> Requested { get; } = [];

        public string? Resolve(string instanceName)
        {
            Requested.Add(instanceName);
            return Resolutions.GetValueOrDefault(instanceName);
        }
    }

    [Fact]
    public void ResolvesTheImagePathOfACandidateMatchingAPathBearingEntry()
    {
        var resolver = new FakeResolver();
        resolver.Resolutions["chrome#1"] = ChromePath;
        var enricher = new AllowlistPathEnricher([ChromeEntry()], resolver);

        var sampled = new[]
        {
            new ProcessWriteRate("chrome#1", 5_000_000),
            new ProcessWriteRate("agent.exe", 100_000),
        };

        var enriched = enricher.Enrich(sampled);

        Assert.Equal(ChromePath, enriched[0].ImagePath);
        Assert.Null(enriched[1].ImagePath);
        // The non-candidate was never asked about.
        Assert.Equal(["chrome#1"], resolver.Requested);
        // The input list is not mutated.
        Assert.Null(sampled[0].ImagePath);
    }

    [Fact]
    public void LeavesACandidateUnchangedWhenThePathCannotBeResolved()
    {
        var resolver = new FakeResolver(); // no resolution for chrome#1
        var enricher = new AllowlistPathEnricher([ChromeEntry()], resolver);

        var enriched = enricher.Enrich([new ProcessWriteRate("chrome#1", 5_000_000)]);

        Assert.Null(enriched[0].ImagePath);
    }

    [Fact]
    public void DoesNotResolveForNamesThatMatchNoPathBearingEntry()
    {
        var resolver = new FakeResolver();
        var enricher = new AllowlistPathEnricher(
            [new AllowlistEntry("System"), ChromeEntry()],
            resolver);

        var sampled = new[]
        {
            new ProcessWriteRate("System#1", 200_000),   // name-only entry: no path needed
            new ProcessWriteRate("agent.exe", 100_000),  // no entry at all
            new ProcessWriteRate("chrome#2", 5_000_000), // path-bearing entry: resolve
        };
        resolver.Resolutions["chrome#2"] = ChromePath;

        var enriched = enricher.Enrich(sampled);

        Assert.Equal(["chrome#2"], resolver.Requested);
        Assert.Null(enriched[0].ImagePath);
        Assert.Null(enriched[1].ImagePath);
        Assert.Equal(ChromePath, enriched[2].ImagePath);
    }

    [Fact]
    public void KeepsAnImagePathThatIsAlreadyResolved()
    {
        var resolver = new FakeResolver();
        var enricher = new AllowlistPathEnricher([ChromeEntry()], resolver);

        var enriched = enricher.Enrich(
            [new ProcessWriteRate("chrome#1", 5_000_000, @"D:\elsewhere\chrome.exe")]);

        Assert.Equal(@"D:\elsewhere\chrome.exe", enriched[0].ImagePath);
        Assert.Empty(resolver.Requested);
    }

    [Fact]
    public void AnAllowlistWithoutPathsMeansNoResolutionWork()
    {
        var resolver = new FakeResolver();
        var enricher = new AllowlistPathEnricher([new AllowlistEntry("chrome")], resolver);

        var sampled = new[] { new ProcessWriteRate("chrome#1", 5_000_000) };
        var enriched = enricher.Enrich(sampled);

        Assert.Same(sampled, enriched); // pass-through, nothing resolved
        Assert.Empty(resolver.Requested);
    }
}