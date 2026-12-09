using SsdWatchdog.Detection;
using SsdWatchdog.Signatures;

namespace SsdWatchdog.Tests.Detection;

/// <summary>
/// Test harness for the Detection Engine seam (spec: Testing Decisions).
///
/// Convention: fake clock + scripted observations in, emitted decisions out.
/// Tests never reach into engine internals - they feed ObservationBatches and
/// assert on DetectionResult / ActiveIncidents only. Signatures are data:
/// tests pass fixtures (or none); the engine fakes nothing but the clock.
/// </summary>
internal sealed class FakeClock : IClock
{
    public DateTimeOffset Start { get; } = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);

    public DateTimeOffset Now { get; set; }

    public FakeClock() => Now = Start;

    /// <summary>Advance the scripted clock by <paramref name="delta"/>.</summary>
    public void Advance(TimeSpan delta) => Now = Now.Add(delta);
}

/// <summary>
/// Drives the engine over scripted ticks at a fixed interval, collecting every
/// emitted decision so tests can assert on the full stream. An optional
/// <see cref="IIncidentStore"/> (ticket #7) and clock let tests simulate
/// restarts: a second engine over the SAME store and clock sees exactly what
/// the next app launch would see.
/// </summary>
internal sealed class EngineHarness
{
    public FakeClock Clock { get; }

    public DetectionEngine Engine { get; }

    public DetectionConfig Config { get; }

    public IIncidentStore? IncidentStore { get; }

    public List<DetectionResult> Results { get; } = [];

    public EngineHarness(
        DetectionConfig? config = null,
        IReadOnlyList<Signature>? signatures = null,
        IIncidentStore? incidentStore = null,
        FakeClock? clock = null)
    {
        Config = config ?? DetectionConfig.Defaults;
        Clock = clock ?? new FakeClock();
        IncidentStore = incidentStore;
        Engine = new DetectionEngine(Config, Clock, signatures ?? [], incidentStore: incidentStore);
    }

    /// <summary>One tick: clock advances by <paramref name="step"/>, then a batch is fed.</summary>
    public DetectionResult Tick(
        IReadOnlyList<ProcessWriteRate>? processes = null,
        IReadOnlyList<DriveWriteRate>? drives = null,
        bool isIdle = true,
        TimeSpan? step = null,
        IReadOnlyList<InstalledVersion>? installedVersions = null,
        IReadOnlyList<ArtifactHit>? artifactHits = null)
    {
        Clock.Advance(step ?? TimeSpan.FromSeconds(10));
        var result = Engine.Advance(new ObservationBatch(
            Processes: processes ?? [],
            Drives: drives ?? [],
            IsIdle: isIdle,
            InstalledVersions: installedVersions,
            ArtifactHits: artifactHits));
        Results.Add(result);
        return result;
    }

    /// <summary>Run <paramref name="ticks"/> ticks with the same scripted inputs.</summary>
    public void RunTicks(
        int ticks,
        IReadOnlyList<ProcessWriteRate>? processes = null,
        IReadOnlyList<DriveWriteRate>? drives = null,
        bool isIdle = true,
        TimeSpan? step = null,
        IReadOnlyList<InstalledVersion>? installedVersions = null,
        IReadOnlyList<ArtifactHit>? artifactHits = null)
    {
        for (var i = 0; i < ticks; i++)
        {
            Tick(processes, drives, isIdle, step, installedVersions, artifactHits);
        }
    }

    public IReadOnlyList<Incident> AllIncidents => Results.SelectMany(r => r.NewIncidents).ToList();

    public IReadOnlyList<AnomalyAlert> AllAlerts => Results.SelectMany(r => r.Alerts).ToList();
}