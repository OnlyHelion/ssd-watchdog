using SsdWatchdog.Signatures;

namespace SsdWatchdog.Detection;

using SsdWatchdog.Smart;

/// <summary>
/// The Detection Engine - the single confirmed test seam (spec: Testing seam).
///
/// Public boundary: observations + clock in, Incidents/Alerts/DriveStatuses out.
/// Platform adapters (write-rate sampler, idle detector, toast sink, exposure
/// scanner, artifact watcher) sit behind their own interfaces in the app layer
/// and feed this engine plain observations; engine tests fake nothing but the
/// clock (Signatures are data/fixtures, fed in as a list).
///
/// v1 rules (ticket #3):
///   - Sustained idle write: a drive's write rate at or above the configured
///     threshold, while the PC is idle, for at least the configured duration,
///     raises an incident naming the top writer process. Any non-idle sample,
///     a rate below the threshold, or a missing drive resets the sustained
///     window - no false positives during genuine use.
///   - Daily budget: a process accumulating more than the per-process budget
///     over a rolling 24 hours raises an incident for that process.
///
/// Ticket #4 (Signatures/Exposure scan) extends the same seam without
/// reworking it:
///   - A runaway writer (the top writer of a sustained-idle episode, or a
///     budget-exceeded process) matched to a Signature raises a named,
///     Signature-confirmed incident ("signature-match:&lt;process&gt;") IN
///     PLACE OF the generic one for that episode - one notification per
///     incident, red in the Simple view, naming the bug and its one fix
///     action. Writers with no Signature keep the generic amber rules.
///   - The Exposure scan matches installed versions (from the observation
///     batch) against Signature affected ranges and reports findings in every
///     result - the early warning, before any runaway write is observed.
///
/// Ticket #7 (config/allowlist/lifecycle) extends it again:
///   - The allowlist suppresses known-normal writers (identity matching
///     normalises PDH instance names; optional image-path verification) -
///     see <see cref="Allowlist"/>.
///   - The incident lifecycle is persisted through an optional
///     <see cref="IIncidentStore"/>: episodes are recorded opened+notified
///     (exactly one notification per incident, across restarts), re-fires
///     while open update last-seen without re-notifying, dismissal is
///     terminal, and <see cref="IncidentTimeline"/> exposes the history.
///   - Hand-check round 1 (ticket #3): the views' amber "writing while idle"
///     presentation comes from <see cref="DetectionResult.IdleWritersNow"/>
///     - writers at or above the idle-rate threshold while idle, union the
///     top writers of open idle-write episodes - never from "any write
///     during idle" (that painted every background writer amber).
///
/// Code-review fixes (branch fix/code-review):
///   - Budget integration guards on previous-batch membership: a process
///     reappearing after absence is primed, not integrated at a stale
///     baseline (PDH instance churn loses the interval at the sampler level
///     anyway - the contract lives in <see cref="ProcessWriteRate"/>).
///   - A per-process sustained rule names each above-threshold idle writer
///     itself when no drive-level episode covers it, and a drive episode's
///     Signature search considers every candidate writer - a Signature'd
///     writer below the top writer is still named.
/// </summary>
public sealed class DetectionEngine
{
    /// <summary>Top-writer value used when no process data was available during the episode.</summary>
    public const string UnknownWriter = "Unknown";

    private readonly DetectionConfig _config;
    private readonly IClock _clock;
    private readonly IReadOnlyList<Signature> _signatures;
    private readonly TbwRatingTable _tbwRatings;

    /// <summary>
    /// Incident persistence (ticket #7), optional: when present, episodes are
    /// recorded opened+notified, re-fires touch last-seen, dismissals are
    /// marked, and open episodes reload on startup - exactly one
    /// notification per incident ACROSS RESTARTS. Null keeps the pure
    /// in-process behaviour (tests without persistence).
    /// </summary>
    private readonly IIncidentStore? _incidentStore;

    /// <summary>Guards the SMART wear state: fed by the hourly sampling loop,
    /// read by the monitoring thread on every tick.</summary>
    private readonly object _wearGate = new();

    /// <summary>Drive letter -> latest computed wear (Simple view rows).</summary>
    private readonly Dictionary<string, WearInfo> _wearByDrive = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Device name -> latest per-device wear report (Advanced view surface).</summary>
    private readonly Dictionary<string, DeviceWearReport> _deviceWearReports = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Drive -> when its sustained idle-write window started.</summary>
    private readonly Dictionary<string, DateTimeOffset> _sustaining = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Process -> when its PER-PROCESS sustained idle-write window started
    /// (code-review finding 2): the drive-level rule names the top writer of a
    /// drive episode and drives the drive's status; this rule names each
    /// above-threshold writer itself when no drive episode covers it.
    /// </summary>
    private readonly Dictionary<string, DateTimeOffset> _sustainingProcesses = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Process -> highest write rate seen during the current sustained episode.</summary>
    private readonly Dictionary<string, double> _writerCandidates = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Open idle-write episode id -> the writer it names (ticket #3 hand-check
    /// fix): the top writers the engine keeps presenting as idle writers until
    /// their episode is dismissed. Only idle-write episodes are recorded -
    /// the sustained-idle-write generic or a Signature-confirmed raised IN
    /// PLACE OF one; a daily-budget episode is not an idle-write episode and
    /// a persisted SignatureMatch's origin is not knowable after a restart,
    /// so neither is recorded (the named incident still surfaces on its own
    /// chip/line). Guarded by <see cref="_lifecycleGate"/>.
    /// </summary>
    private readonly Dictionary<string, string> _idleEpisodeWriters = new(StringComparer.OrdinalIgnoreCase);



    /// <summary>Process -> when it was last observed (for budget interval integration).</summary>
    private readonly Dictionary<string, DateTimeOffset> _lastProcessSample = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Process names observed in the PREVIOUS batch - the budget integration
    /// guard (code-review finding 1): a process reappearing after absence is
    /// primed, not integrated at a stale baseline (see <see cref="RaiseDailyBudgets"/>).
    /// </summary>
    private readonly HashSet<string> _previousBatchProcesses = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Process -> accumulated write chunks (time, bytes) inside the rolling 24 h window.</summary>
    private readonly Dictionary<string, List<(DateTimeOffset Time, double Bytes)>> _budgetChunks = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Guards the attribution window (ticket #25): fed from the deep-scan
    /// collector's commit path (any thread, via the composition root) and
    /// seeded at startup, read by the monitor thread's projection. Same
    /// cheap-insurance shape as the wear gate.
    /// </summary>
    private readonly object _attributionGate = new();

    /// <summary>
    /// Process -> attribution chunks (time, file path, drive, bytes) inside
    /// the rolling 24 h window (ticket #25): the file-level figures behind a
    /// daily-budget incident's Advanced-timeline detail. Fed through the
    /// tuple seam <see cref="FeedAttributionChunks"/> - the composition root
    /// wires the collector's committed rows in live and seeds the window from
    /// persisted file-level rows at startup. The engine stays Persistence-
    /// free: the tuple carries the drive (derived upstream, single-sourced at
    /// the rollup row), and the window never touches a store.
    /// </summary>
    private readonly Dictionary<string, List<(DateTimeOffset Time, string FilePath, string? Drive, long Bytes)>> _attributionChunks = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Guards the incident lifecycle state (_activeIncidents/_activeMatches/
    /// _activeMatchList): the monitor thread raises and re-fires incidents
    /// through <see cref="Advance"/>, while the UI thread dismisses and reads
    /// the timeline. Single-threaded behaviour is unchanged - the lock only
    /// makes the cross-thread surface safe (ticket #8's dismiss action).
    /// </summary>
    private readonly object _lifecycleGate = new();

    private readonly Dictionary<string, Incident> _activeIncidents = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Incident id -> its Signature match, for Signature-confirmed incidents (persist until dismissed).</summary>
    private readonly Dictionary<string, SignatureMatch> _activeMatches = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Signature matches in activation order (what the Simple view lists).</summary>
    private readonly List<SignatureMatch> _activeMatchList = [];

    public DetectionEngine(
        DetectionConfig config,
        IClock clock,
        IReadOnlyList<Signature>? signatures = null,
        TbwRatingTable? tbwRatings = null,
        IIncidentStore? incidentStore = null)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _signatures = signatures ?? [];
        _tbwRatings = tbwRatings ?? TbwRatingTable.FromEmbedded();
        _incidentStore = incidentStore;
        LoadPersistedIncidents();
    }

    /// <summary>
    /// Incidents persist until dismissed (spec: user story 18): open episodes
    /// from the store rejoin the active set on startup - they keep showing in
    /// the view and block re-notification (exactly one notification per
    /// incident, across restarts). Dismissed episodes stay as history only.
    /// </summary>
    private void LoadPersistedIncidents()
    {
        if (_incidentStore is null)
        {
            return;
        }

        // Construction-time reload (the engine has not escaped this thread
        // yet); the gate keeps the lifecycle state uniformly guarded.
        lock (_lifecycleGate)
        {
            foreach (var episode in _incidentStore.LoadEpisodes())
            {
                if (!episode.IsOpen || _activeIncidents.ContainsKey(episode.IncidentId))
                {
                    continue;
                }

                _activeIncidents[episode.IncidentId] = new Incident(
                    episode.IncidentId,
                    episode.Kind,
                    episode.Subject,
                    episode.Drive,
                    episode.TopWriterProcess,
                    episode.OpenedUtc);

                if (episode.Kind == IncidentKind.SignatureMatch)
                {
                    RestoreSignatureMatch(episode);
                }
                else if (episode.Kind == IncidentKind.SustainedIdleWrite)
                {
                    // A persisted open idle-write episode keeps naming its
                    // writer across restarts (a persisted SignatureMatch's
                    // origin - idle-write vs budget - is not stored, so it is
                    // not recorded: its named incident surfaces on its own).
                    _idleEpisodeWriters[episode.IncidentId] = episode.TopWriterProcess;
                }
            }
        }
    }

    /// <summary>
    /// Rebuilds a persisted Signature match from the feed (the episode
    /// stores the Signature id; the plain-language strings come from the
    /// curated feed). A Signature missing from the feed degrades gracefully:
    /// the incident stays active, only the named-problem card is lost.
    /// </summary>
    private void RestoreSignatureMatch(IncidentEpisode episode)
    {
        if (episode.SignatureId is not { } signatureId)
        {
            return;
        }

        var signature = _signatures.FirstOrDefault(s =>
            string.Equals(s.Id, signatureId, StringComparison.OrdinalIgnoreCase));
        if (signature is null)
        {
            return;
        }

        var match = new SignatureMatch(
            signature.Id,
            episode.IncidentId,
            signature.Software,
            signature.Confidence == SignatureConfidence.VendorConfirmed,
            signature.Fix.Action,
            episode.Subject, // the canonical process name the match was raised for
            episode.Drive);

        _activeMatches[episode.IncidentId] = match;
        _activeMatchList.Add(match);
    }

    /// <summary>Incidents currently active (persist until dismissed).</summary>
    public IReadOnlyList<Incident> ActiveIncidents
    {
        get { lock (_lifecycleGate) { return _activeIncidents.Values.ToList(); } }
    }

    /// <summary>Signature-confirmed matches currently active (persist until dismissed).</summary>
    public IReadOnlyList<SignatureMatch> ActiveSignatureMatches
    {
        get { lock (_lifecycleGate) { return _activeMatchList.ToList(); } }
    }

    /// <summary>
    /// Per-process accumulated writes over the rolling 24 h window - the
    /// read-only projection behind the Advanced view's top-writers leaderboard
    /// (ticket #8), biggest first (ties alphabetical, for determinism).
    /// Allowlisted writers ARE included: ticket #7's suppression keeps them
    /// out of incidents and naming, but the leaderboard shows their figure
    /// with the grey "Allowlisted" chip. Processes with no writes inside the
    /// window are absent. Read from the monitor thread (the loop publishes
    /// with it); the accumulation is monitor-thread state.
    /// </summary>
    public IReadOnlyList<ProcessWriteTotal> ProcessWriteTotals() =>
        _budgetChunks
            .Select(kv => new ProcessWriteTotal(kv.Key, kv.Value.Sum(c => c.Bytes)))
            .Where(t => t.WriteBytes > 0)
            .OrderByDescending(t => t.WriteBytes)
            .ThenBy(t => t.ProcessName, StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <summary>
    /// Per-process attribution over the rolling 24 h window (ticket #25):
    /// each process's writes grouped by volume (drive) and by file, biggest
    /// first - the figures behind a daily-budget incident's Advanced-
    /// timeline detail. Processes with no in-window data are absent.
    /// Allowlisted writers are included like every other writer (ticket #7's
    /// suppression is an alerting rule: "suppressed, not hidden"). Ordering:
    /// processes biggest-total first (ties alphabetical, like
    /// <see cref="ProcessWriteTotals"/>); within a process, volumes biggest
    /// first (ties by drive ordinal) and files biggest first (ties by path
    /// ordinal, the aggregator's convention). Read from the monitor thread
    /// (the loop publishes with it); guarded against the feed thread.
    /// </summary>
    public IReadOnlyList<ProcessAttribution> ProcessAttributions()
    {
        lock (_attributionGate)
        {
            PruneAgedAttributionChunks(_clock.Now.AddHours(-24));

            var result = new List<ProcessAttribution>();
            foreach (var (processName, chunks) in _attributionChunks)
            {
                if (chunks.Count == 0)
                {
                    continue;
                }

                result.Add(new ProcessAttribution(processName, GroupVolumes(chunks), GroupFiles(chunks)));
            }

            return result
                .OrderByDescending(a => a.Files.Sum(f => f.WriteBytes))
                .ThenBy(a => a.ProcessName, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
    }

    /// <summary>
    /// The ONE keyed grouping of the window's chunks (code-review finding:
    /// GroupVolumes/GroupFiles were the same shape twice - group by key
    /// OrdinalIgnoreCase, the display key keeps the group's EARLIEST chunk's
    /// casing (first seen; later case variants merge into one figure), bytes
    /// summed per group, biggest group first with ties by the display key's
    /// ordinal). The key selector is the only difference between the two
    /// projections - the drive (a null drive, a path with no drive-letter
    /// root, is one group like any other: attribution degrades to unknown,
    /// never to a wrong drive) or the file path (Windows case-insensitive
    /// semantics) - so the grouping is shared and the ordering + projection
    /// ride the selectors the caller passes; the shape stays identical for
    /// both (the aggregator's convention - reproducible). Keys are the
    /// drive/file-path strings (file paths are never null - the seam skips
    /// blank paths - so the file projection's null-forgiving is the whole
    /// story).
    /// </summary>
    private static IReadOnlyList<T> GroupWindowChunks<T>(
        IReadOnlyList<(DateTimeOffset Time, string FilePath, string? Drive, long Bytes)> chunks,
        Func<(DateTimeOffset Time, string FilePath, string? Drive, long Bytes), string?> keySelector,
        Func<string?, long, T> create,
        Func<T, long> bytesSelector,
        Func<T, string?> displayKeySelector)
    {
        return chunks
            .GroupBy(keySelector, StringComparer.OrdinalIgnoreCase)
            .Select(group =>
            {
                var earliest = group.Min(c => c.Time);
                return create(keySelector(group.First(c => c.Time == earliest)), group.Sum(c => c.Bytes));
            })
            .OrderByDescending(bytesSelector)
            .ThenBy(displayKeySelector, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>
    /// The window's chunks grouped by drive: biggest volume first, ties by
    /// drive ordinal - the shared keyed grouping (<see
    /// cref="GroupWindowChunks"/>).
    /// </summary>
    private static IReadOnlyList<VolumeTotal> GroupVolumes(
        IReadOnlyList<(DateTimeOffset Time, string FilePath, string? Drive, long Bytes)> chunks) =>
        GroupWindowChunks(
            chunks,
            c => c.Drive,
            (drive, bytes) => new VolumeTotal(drive, bytes),
            v => v.WriteBytes,
            v => v.Drive);

    /// <summary>
    /// The window's chunks grouped by file path: biggest file first, ties by
    /// path ordinal - the shared keyed grouping (<see
    /// cref="GroupWindowChunks"/>).
    /// </summary>
    private static IReadOnlyList<FileTotal> GroupFiles(
        IReadOnlyList<(DateTimeOffset Time, string FilePath, string? Drive, long Bytes)> chunks) =>
        GroupWindowChunks(
            chunks,
            c => c.FilePath,
            // File paths are never null (the seam skips blank paths): the
            // string? key type is the shared helper's shape, not the file's.
            (path, bytes) => new FileTotal(path!, bytes),
            f => f.WriteBytes,
            f => f.FilePath);

    /// <summary>
    /// Seeds the rolling 24 h budget window at startup from persisted rollup
    /// rows, so a mid-day restart continues the day's figures (the leaderboard
    /// 's copy says "last 24 hours"; the daily budget is an absolute allowance
    /// over the window) instead of resetting them to zero. Each row becomes a
    /// chunk at its true minute stamp, so seeded writes age out at their real
    /// time. Called on the startup thread before the monitor loop starts, so
    /// it never races the monitor thread's accumulation. Seeds nothing by
    /// itself: the first tick's budget check sees the seeded totals like any
    /// accumulation - a writer already over budget before the restart trips.
    /// </summary>
    public void SeedBudgetChunks(IReadOnlyList<(string ProcessName, DateTimeOffset Time, double Bytes)> chunks)
    {
        foreach (var (processName, time, bytes) in chunks)
        {
            if (bytes <= 0)
            {
                continue;
            }

            var list = _budgetChunks.TryGetValue(processName, out var existing) ? existing : [];
            list.Add((time, bytes));
            _budgetChunks[processName] = list;
        }
    }

    /// <summary>
    /// Feeds the attribution window (ticket #25): per-process per-file write
    /// chunks (time, file path, drive, bytes) in, the rolling 24 h window out.
    /// The ONE tuple-shaped input - the budget-window seed pattern, and the
    /// engine stays Persistence-free: the composition root calls it at
    /// startup to seed the window from persisted file-level rows (a mid-day
    /// restart continues the figures like the budget window does; seeded
    /// chunks carry their true minute stamps and age out at their real time),
    /// and wires the deep-scan collector's committed rows through it live.
    /// Chunks at or beyond the window edge age out at the same exclusive edge
    /// the budget window uses; invalid entries (non-positive bytes, blank
    /// process name or path) are skipped. Safe from any thread (gated).
    /// </summary>
    public void FeedAttributionChunks(
        IReadOnlyList<(string ProcessName, DateTimeOffset Time, string FilePath, string? Drive, long Bytes)> chunks)
    {
        lock (_attributionGate)
        {
            var windowStart = _clock.Now.AddHours(-24);

            foreach (var (processName, time, filePath, drive, bytes) in chunks)
            {
                if (bytes <= 0 || string.IsNullOrWhiteSpace(processName) || string.IsNullOrWhiteSpace(filePath))
                {
                    continue;
                }

                if (time <= windowStart)
                {
                    continue; // aged out: the budget window's exclusive edge
                }

                var list = _attributionChunks.TryGetValue(processName, out var existing) ? existing : [];
                list.Add((time, filePath, drive, bytes));
                _attributionChunks[processName] = list;
            }

            PruneAgedAttributionChunks(windowStart);
        }
    }

    /// <summary>
    /// Drops every window chunk at or beyond the exclusive 24 h edge (the
    /// same edge <see cref="RaiseDailyBudgets"/> applies to the budget
    /// chunks). Called under <see cref="_attributionGate"/>.
    /// </summary>
    private void PruneAgedAttributionChunks(DateTimeOffset windowStart)
    {
        foreach (var list in _attributionChunks.Values)
        {
            list.RemoveAll(c => c.Time <= windowStart);
        }
    }

    /// <summary>
    /// Per-device wear reports from the latest SMART feed - the Advanced view's
    /// exposure surface (ticket #8). Devices without a Simple-view drive letter
    /// still appear here.
    /// </summary>
    public IReadOnlyList<DeviceWearReport> DeviceWearReports
    {
        get { lock (_wearGate) { return _deviceWearReports.Values.ToList(); } }
    }

    /// <summary>
    /// Feed the latest SMART readings (hourly, from the sampling loop). Each
    /// reading's wear is computed here at the seam - the only place wear maths
    /// lives - and replaces the previous state wholesale: a device that stops
    /// being reported simply stops having wear data. Never raises incidents and
    /// never affects detection rules: SMART failure degrades the wear line
    /// only, core detection is untouched (spec: SMART degrades gracefully).
    /// </summary>
    public void FeedSmartWear(IReadOnlyList<SmartWearObservation> observations)
    {
        var now = _clock.Now;
        var driveWear = new Dictionary<string, WearInfo>(StringComparer.OrdinalIgnoreCase);
        var reports = new Dictionary<string, DeviceWearReport>(StringComparer.OrdinalIgnoreCase);

        foreach (var observation in observations)
        {
            var snapshot = observation.Snapshot;
            var wear = WearMath.Compute(snapshot, _tbwRatings);
            reports[snapshot.DeviceName] = new DeviceWearReport(
                snapshot.DeviceName, snapshot.ModelName, snapshot.Protocol, observation.Drive, wear, now);

            if (observation.Drive is { } drive)
            {
                driveWear[drive] = wear;
            }
        }

        lock (_wearGate)
        {
            _wearByDrive.Clear();
            foreach (var pair in driveWear)
            {
                _wearByDrive[pair.Key] = pair.Value;
            }

            _deviceWearReports.Clear();
            foreach (var pair in reports)
            {
                _deviceWearReports[pair.Key] = pair.Value;
            }
        }
    }

    /// <summary>
    /// Feed one observation tick. Time comes from the injected clock, so tests
    /// script time by moving the fake clock between calls.
    /// </summary>
    public DetectionResult Advance(ObservationBatch batch)
    {
        var now = _clock.Now;
        var threshold = _config.IdleWriteRateThresholdBytesPerSecond;

        UpdateWriterCandidates(batch, threshold);

        var raised = new List<Incident>();
        var alerts = new List<AnomalyAlert>();
        RaiseSustainedIdleWrites(batch, now, threshold, raised, alerts);
        RaiseSustainedIdleWritesPerProcess(batch, now, threshold, raised, alerts);
        RaiseDailyBudgets(batch, now, raised, alerts);

        var statuses = BuildDriveStatuses(batch);

        IReadOnlyList<SignatureMatch> activeMatches;
        lock (_lifecycleGate)
        {
            activeMatches = _activeMatchList.ToList();
        }

        return new DetectionResult(now, raised, alerts, statuses)
        {
            // Active matches persist until dismissed (spec: user story 18).
            SignatureMatches = activeMatches,
            Exposures = EvaluateExposures(batch),
            AllowlistedWritersActive = ActiveAllowlistedWriters(batch),
            IdleWritersNow = ComputeIdleWritersNow(batch, threshold),
        };
    }

    /// <summary>
    /// The writers the engine presents as idle writers THIS TICK (ticket #3
    /// hand-check fix): writers observed this tick at or above the configured
    /// idle-rate threshold while the PC is idle (allowlist-excluded), UNION the
    /// top writers of idle-write episodes still open, as raw observed instance
    /// names - the views' amber "writing while idle" presentation must come
    /// from this set, never from "any write during idle" (that painted every
    /// background writer in hand-check round 1).
    /// </summary>
    private List<string> ComputeIdleWritersNow(ObservationBatch batch, double threshold)
    {
        var names = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);

        if (batch.IsIdle)
        {
            foreach (var p in batch.Processes)
            {
                if (p.BytesPerSecond >= threshold && !IsAllowlisted(p))
                {
                    names.Add(p.ProcessName);
                }
            }
        }

        // Open idle-write episodes keep naming their writer until dismissed:
        // incidents persist until dismissed (spec user story 18), so the
        // engine's truth outlives the writing itself.
        lock (_lifecycleGate)
        {
            foreach (var writer in _idleEpisodeWriters.Values)
            {
                names.Add(writer);
            }
        }

        return names.ToList();
    }

    /// <summary>
    /// Allowlisted writers observed writing this tick (ticket #7): the
    /// deduped, normalised names of the suppressed writers that are active -
    /// "visible without alarm" (the Simple view's muted line; #8's
    /// leaderboard carries the full chip).
    /// </summary>
    private IReadOnlyList<string> ActiveAllowlistedWriters(ObservationBatch batch)
    {
        var names = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in batch.Processes)
        {
            if (p.BytesPerSecond > 0 && IsAllowlisted(p))
            {
                names.Add(SignatureMatcher.NormalizeProcessName(p.ProcessName));
            }
        }

        return names.ToList();
    }

    /// <summary>
    /// Dismiss an incident (spec: incidents persist until dismissed - this is
    /// the only way one ends). The store marks the open episode dismissed
    /// (terminal, kept as history); a later re-fire opens a NEW episode and
    /// notifies again. Returns false if no active incident has the id.
    /// </summary>
    public bool Dismiss(string incidentId)
    {
        // UI thread (the Advanced view's timeline action): safe against the
        // monitor thread's raises through the lifecycle gate.
        lock (_lifecycleGate)
        {
            if (!_activeIncidents.Remove(incidentId))
            {
                return false;
            }

            _incidentStore?.MarkDismissed(incidentId, _clock.Now);
            _idleEpisodeWriters.Remove(incidentId);

            if (_activeMatches.TryGetValue(incidentId, out var match))
            {
                _activeMatches.Remove(incidentId);
                _activeMatchList.Remove(match);
            }

            return true;
        }
    }

    /// <summary>
    /// The incident timeline (ticket #8's Advanced view): every persisted
    /// episode - open and dismissed - newest first, carrying kind, severity,
    /// process, drive, and the notified/last-seen/dismissed marks. Without a
    /// store, the in-memory active incidents only (no history survives a
    /// restart).
    /// </summary>
    public IReadOnlyList<IncidentEpisode> IncidentTimeline()
    {
        lock (_lifecycleGate)
        {
            if (_incidentStore is not null)
            {
                return _incidentStore.LoadEpisodes()
                    .OrderByDescending(e => e.OpenedUtc)
                    .ThenByDescending(e => e.IncidentId, StringComparer.Ordinal)
                    .ToList();
            }

            return _activeIncidents.Values
                .OrderByDescending(i => i.StartedAt)
                .ThenByDescending(i => i.Id, StringComparer.Ordinal)
                .Select(i => new IncidentEpisode(
                    i.Id,
                    i.Kind,
                    i.Subject,
                    i.Drive,
                    i.TopWriterProcess,
                    _activeMatches.TryGetValue(i.Id, out var match) ? match.SignatureId : null,
                    OpenedUtc: i.StartedAt,
                    NotifiedUtc: i.StartedAt, // notified at opening
                    LastSeenUtc: null,
                    DismissedUtc: null))
                .ToList();
        }
    }

    private void UpdateWriterCandidates(ObservationBatch batch, double threshold)
    {
        // Track the biggest writers while any drive is above the threshold and
        // the PC is idle; otherwise the episode is over and candidates reset.
        var anyDriveAboveThreshold = batch.Drives.Any(d => d.BytesPerSecond >= threshold);
        if (!batch.IsIdle || !anyDriveAboveThreshold)
        {
            _writerCandidates.Clear();
            return;
        }

        foreach (var p in batch.Processes)
        {
            if (IsAllowlisted(p))
            {
                continue;
            }

            _writerCandidates[p.ProcessName] = Math.Max(_writerCandidates.GetValueOrDefault(p.ProcessName), p.BytesPerSecond);
        }
    }

    /// <summary>
    /// True when the writer is on the allowlist (ticket #7): identity matching
    /// normalises the instance name ("#N" suffixes, ".exe", casing); a
    /// path-bearing entry additionally requires the resolved image path to
    /// match (an unresolvable path never suppresses).
    /// </summary>
    private bool IsAllowlisted(ProcessWriteRate process) =>
        Allowlist.Match(_config.Allowlist, process.ProcessName, process.ImagePath) is not null;

    private void RaiseSustainedIdleWrites(
        ObservationBatch batch,
        DateTimeOffset now,
        double threshold,
        List<Incident> raised,
        List<AnomalyAlert> alerts)
    {
        var observed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var d in batch.Drives)
        {
            observed.Add(d.Drive);

            if (!batch.IsIdle || d.BytesPerSecond < threshold)
            {
                // Not idle, or writing normally: the sustained window resets.
                _sustaining.Remove(d.Drive);
                continue;
            }

            if (!_sustaining.TryGetValue(d.Drive, out var since))
            {
                _sustaining[d.Drive] = now;
                continue;
            }

            if (now - since < _config.SustainedIdleWriteDuration)
            {
                continue;
            }

            // Sustained long enough: fire, then reset - a re-fire needs a fresh
            // sustained episode, and an active incident blocks duplicates.
            _sustaining.Remove(d.Drive);
            var topWriter = PickTopWriter();
            RaiseIncidentForEpisode(
                topWriter,
                d.Drive,
                batch,
                now,
                raised,
                alerts,
                genericId: $"sustained-idle-write:{d.Drive}",
                genericKind: IncidentKind.SustainedIdleWrite,
                genericSubject: d.Drive,
                episodeWriters: CandidateWritersByRate());
        }

        // Drives that stopped appearing in observations lose their window.
        foreach (var drive in _sustaining.Keys.ToList())
        {
            if (!observed.Contains(drive))
            {
                _sustaining.Remove(drive);
            }
        }
    }

    /// <summary>
    /// Per-process daily budget: accumulate writes over a rolling 24 h window
    /// (rate at sample time x interval since the process was last seen) and
    /// raise an incident when the total strictly exceeds the budget. Runs
    /// regardless of idle state - the budget is an absolute allowance.
    ///
    /// Previous-batch membership guard (code-review finding 1): only a process
    /// present in the PREVIOUS batch integrates. A process reappearing after
    /// absence gets prime-only treatment - the per-process PDH counters are
    /// instance-scoped, a churned instance's first read is 0 (the churn
    /// interval is already lost at the sampler level), and multiplying the
    /// stale pre-gap baseline by the current rate would mis-attribute the
    /// whole gap to the reappearing instance. The interval contract lives in
    /// <see cref="ProcessWriteRate"/>.
    /// </summary>
    private void RaiseDailyBudgets(
        ObservationBatch batch,
        DateTimeOffset now,
        List<Incident> raised,
        List<AnomalyAlert> alerts)
    {
        var windowStart = now.AddHours(-24);

        foreach (var p in batch.Processes)
        {
            var chunks = _budgetChunks.TryGetValue(p.ProcessName, out var existing) ? existing : [];

            if (_previousBatchProcesses.Contains(p.ProcessName)
                && _lastProcessSample.TryGetValue(p.ProcessName, out var lastTime))
            {
                var interval = now - lastTime;
                if (interval > TimeSpan.Zero && p.BytesPerSecond > 0)
                {
                    chunks.Add((now, p.BytesPerSecond * interval.TotalSeconds));
                }
            }

            _lastProcessSample[p.ProcessName] = now;
            chunks.RemoveAll(c => c.Time <= windowStart);
            _budgetChunks[p.ProcessName] = chunks;

            // Allowlisted writers accumulate too (ticket #8's leaderboard
            // shows their figure with the grey chip) but never get a budget
            // incident (ticket #7's suppression is untouched).
            if (IsAllowlisted(p))
            {
                continue;
            }

            if (chunks.Sum(c => c.Bytes) > _config.DailyBudgetBytes)
            {
                RaiseIncidentForEpisode(
                    p.ProcessName,
                    drive: null,
                    batch,
                    now,
                    raised,
                    alerts,
                    genericId: $"daily-budget:{p.ProcessName}",
                    genericKind: IncidentKind.DailyBudgetExceeded,
                    genericSubject: p.ProcessName);
            }
        }

        // Snapshot the batch membership for the next tick's guard.
        _previousBatchProcesses.Clear();
        foreach (var p in batch.Processes)
        {
            _previousBatchProcesses.Add(p.ProcessName);
        }
    }

    /// <summary>
    /// Per-process sustained idle write (code-review finding 2): the drive-level
    /// rule names the TOP writer of a drive episode and drives the drive's
    /// status; this rule names each writer that is itself above the threshold
    /// while the PC is idle - so a culprit is named even when no drive episode
    /// fires for it (writes landing on an unmapped device, or the process and
    /// drive counters disagreeing). v1 has no per-process drive attribution:
    /// the episode's drive stays null. A writer an active drive-level episode
    /// already names is skipped - exactly one notification per condition.
    /// </summary>
    private void RaiseSustainedIdleWritesPerProcess(
        ObservationBatch batch,
        DateTimeOffset now,
        double threshold,
        List<Incident> raised,
        List<AnomalyAlert> alerts)
    {
        var observed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var p in batch.Processes)
        {
            observed.Add(p.ProcessName);

            if (IsAllowlisted(p))
            {
                // Ticket #7's suppression covers this rule too: never named,
                // never notified.
                _sustainingProcesses.Remove(p.ProcessName);
                continue;
            }

            if (!batch.IsIdle || p.BytesPerSecond < threshold)
            {
                // Not idle, or writing normally: the window resets.
                _sustainingProcesses.Remove(p.ProcessName);
                continue;
            }

            if (!_sustainingProcesses.TryGetValue(p.ProcessName, out var since))
            {
                _sustainingProcesses[p.ProcessName] = now;
                continue;
            }

            if (now - since < _config.SustainedIdleWriteDuration)
            {
                continue;
            }

            // Sustained long enough: fire, then reset - a re-fire needs a fresh
            // sustained episode, and an active incident blocks duplicates.
            _sustainingProcesses.Remove(p.ProcessName);

            if (NamedByActiveDriveEpisode(p.ProcessName))
            {
                // The drive-level episode already named this writer and
                // notified it (the drive rule runs first in the same tick); a
                // second, process-scoped episode for the same condition would
                // double-notify.
                continue;
            }

            RaiseIncidentForEpisode(
                p.ProcessName,
                drive: null,
                batch,
                now,
                raised,
                alerts,
                genericId: $"sustained-idle-write:{p.ProcessName}",
                genericKind: IncidentKind.SustainedIdleWrite,
                genericSubject: p.ProcessName);
        }

        // Processes that stopped appearing in observations lose their window.
        foreach (var process in _sustainingProcesses.Keys.ToList())
        {
            if (!observed.Contains(process))
            {
                _sustainingProcesses.Remove(process);
            }
        }
    }

    /// <summary>
    /// True when an ACTIVE drive-level sustained episode already names this
    /// writer as its top writer (the drive rule raises first within the same
    /// tick, so a same-tick fire is visible here).
    /// </summary>
    private bool NamedByActiveDriveEpisode(string processName)
    {
        lock (_lifecycleGate)
        {
            return _activeIncidents.Values.Any(i =>
                i.Kind == IncidentKind.SustainedIdleWrite
                && i.Drive is not null
                && string.Equals(i.TopWriterProcess, processName, StringComparison.OrdinalIgnoreCase));
        }
    }

    /// <summary>
    /// Raise the incident for one runaway episode: named (Signature-confirmed)
    /// when a writer of the episode matches a Signature, generic otherwise.
    /// The named incident replaces the generic one for the episode - exactly
    /// one notification per incident, no duplicate alerts.
    ///
    /// <paramref name="episodeWriters"/> (code-review finding 2): the writers
    /// the Signature search considers, in preference order. Drive episodes
    /// pass every candidate writer (biggest first) - a Signature'd writer
    /// BELOW the top writer is still named. Per-process episodes (budget,
    /// sustained process) pass null: the episode is about the one writer it
    /// names, and an unrelated candidate must not hijack it.
    /// </summary>
    private void RaiseIncidentForEpisode(
        string topWriter,
        string? drive,
        ObservationBatch batch,
        DateTimeOffset now,
        List<Incident> raised,
        List<AnomalyAlert> alerts,
        string genericId,
        IncidentKind genericKind,
        string genericSubject,
        IReadOnlyList<string>? episodeWriters = null)
    {
        // One atomic lifecycle section: raising the incident and registering
        // its Signature match cannot interleave with a UI-thread dismissal
        // (a dismissed incident must never leave its named match behind).
        lock (_lifecycleGate)
        {
            var match = FindSignatureMatchForEpisode(topWriter, drive, batch, episodeWriters);
            if (match is not null)
            {
                var incident = RaiseIncident(
                    $"signature-match:{match.Process}",
                    IncidentKind.SignatureMatch,
                    match.Process,
                    drive,
                    topWriter,
                    now,
                    signatureId: match.SignatureId);
                if (incident is not null)
                {
                    // The named incident REPLACES the generic one for the same
                    // episode: keep the idle-write naming across the swap.
                    RecordIdleEpisodeWriter(incident.Id, topWriter, genericKind);
                    _activeMatches[incident.Id] = match;
                    _activeMatchList.Add(match);
                    raised.Add(incident);
                    alerts.Add(new AnomalyAlert(incident, match));
                }

                return;
            }

            var generic = RaiseIncident(genericId, genericKind, genericSubject, drive, topWriter, now);
            if (generic is not null)
            {
                RecordIdleEpisodeWriter(generic.Id, topWriter, genericKind);
                raised.Add(generic);
                alerts.Add(new AnomalyAlert(generic));
            }
        }
    }

    /// <summary>
    /// The episode's Signature match: each writer of the episode in turn
    /// (preference order), the first Signature that matches it wins (feed
    /// order within a writer, plus artifact evidence when the Signature
    /// requires it - shared-host writers like a browser). Null
    /// <paramref name="episodeWriters"/> means the episode is about
    /// <paramref name="topWriter"/> alone.
    /// </summary>
    private SignatureMatch? FindSignatureMatchForEpisode(
        string topWriter,
        string? drive,
        ObservationBatch batch,
        IReadOnlyList<string>? episodeWriters)
    {
        if (episodeWriters is null)
        {
            return FindSignatureMatch(topWriter, drive, batch);
        }

        foreach (var candidate in episodeWriters)
        {
            var match = FindSignatureMatch(candidate, drive, batch);
            if (match is not null)
            {
                return match;
            }
        }

        return null;
    }

    /// <summary>
    /// The first Signature (in feed order) whose watched process matches
    /// <paramref name="observedProcess"/> - plus artifact evidence when the
    /// Signature requires it (shared-host writers like a browser).
    /// </summary>
    private SignatureMatch? FindSignatureMatch(string observedProcess, string? drive, ObservationBatch batch)
    {
        if (observedProcess == UnknownWriter)
        {
            return null;
        }

        var artifactPaths = (batch.ArtifactHits ?? []).Select(h => h.Path);

        foreach (var signature in _signatures)
        {
            if (!SignatureMatcher.MatchesRunawayWriter(signature, observedProcess, artifactPaths))
            {
                continue;
            }

            var canonicalProcess = signature.Processes
                .First(p => string.Equals(
                    SignatureMatcher.NormalizeProcessName(p),
                    SignatureMatcher.NormalizeProcessName(observedProcess),
                    StringComparison.OrdinalIgnoreCase));

            return new SignatureMatch(
                signature.Id,
                $"signature-match:{canonicalProcess}",
                signature.Software,
                signature.Confidence == SignatureConfidence.VendorConfirmed,
                signature.Fix.Action,
                canonicalProcess,
                drive);
        }

        return null;
    }

    /// <summary>
    /// Remember the writer of an OPEN idle-write episode (ticket #3 hand-check
    /// fix) so <see cref="ComputeIdleWritersNow"/> keeps presenting it until
    /// the episode is dismissed. Budget episodes are not idle-write episodes;
    /// "Unknown" names nobody, so it is never recorded.
    /// </summary>
    private void RecordIdleEpisodeWriter(string incidentId, string topWriter, IncidentKind genericKind)
    {
        if (genericKind == IncidentKind.SustainedIdleWrite && topWriter != UnknownWriter)
        {
            _idleEpisodeWriters[incidentId] = topWriter;
        }
    }

    private Incident? RaiseIncident(
        string id,
        IncidentKind kind,
        string subject,
        string? drive,
        string topWriter,
        DateTimeOffset startedAt,
        string? signatureId = null)
    {
        // Called under the lifecycle gate (RaiseIncidentForEpisode); the lock
        // is reentrant, and the gate also covers direct callers' races.
        lock (_lifecycleGate)
        {
            if (_activeIncidents.ContainsKey(id))
            {
                // Re-fire while open: update last-seen, do NOT re-notify -
                // exactly one notification per incident (spec user story 17).
                _incidentStore?.TouchLastSeen(id, startedAt);
                return null;
            }

            var incident = new Incident(id, kind, subject, drive, topWriter, startedAt);
            _activeIncidents[id] = incident;

            // Mark-then-notify: the opened+notified episode is recorded (the
            // store persists the notified marker with the row, in the same
            // transaction) BEFORE the caller emits the alert, so a crash between
            // the two loses the toast rather than duplicating it.
            _incidentStore?.RecordOpened(new IncidentEpisode(
                id,
                kind,
                subject,
                drive,
                topWriter,
                signatureId,
                OpenedUtc: startedAt,
                NotifiedUtc: startedAt,
                LastSeenUtc: null,
                DismissedUtc: null));

            return incident;
        }
    }

    private string PickTopWriter()
    {
        if (_writerCandidates.Count == 0)
        {
            return UnknownWriter;
        }

        // Highest observed rate wins; ties break alphabetically for determinism.
        var maxRate = _writerCandidates.Values.Max();
        return _writerCandidates
            .Where(kv => kv.Value == maxRate)
            .Select(kv => kv.Key)
            .OrderBy(k => k, StringComparer.OrdinalIgnoreCase)
            .First();
    }

    /// <summary>
    /// The episode's writer candidates, biggest observed rate first (ties
    /// alphabetical, like <see cref="PickTopWriter"/>) - the preference order
    /// the drive episode's Signature search considers them in (code-review
    /// finding 2: a Signature'd writer below the top writer is still named).
    /// </summary>
    private List<string> CandidateWritersByRate()
    {
        if (_writerCandidates.Count == 0)
        {
            return [];
        }

        return _writerCandidates
            .OrderByDescending(kv => kv.Value)
            .ThenBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
            .Select(kv => kv.Key)
            .ToList();
    }

    private List<DriveStatus> BuildDriveStatuses(ObservationBatch batch)
    {
        var statuses = new List<DriveStatus>(batch.Drives.Count);
        foreach (var d in batch.Drives)
        {
            List<Incident> affecting;
            lock (_lifecycleGate)
            {
                affecting = _activeIncidents.Values
                    .Where(i => string.Equals(i.Drive, d.Drive, StringComparison.OrdinalIgnoreCase))
                    .ToList();
            }

            // Red (KnownProblem) when a Signature-confirmed incident affects
            // the drive; amber (WritingTooMuch) for generic anomalies
            // (ticket #4: red is reserved for signature-confirmed problems).
            var state = affecting.Any(i => i.Kind == IncidentKind.SignatureMatch)
                ? DriveState.KnownProblem
                : affecting.Count > 0
                    ? DriveState.WritingTooMuch
                    : DriveState.Healthy;

            statuses.Add(new DriveStatus(
                d.Drive,
                state,
                d.BytesPerSecond,
                affecting.Select(i => i.Id).ToList(),
                WearFor(d.Drive)));
        }

        return statuses;
    }

    private WearInfo? WearFor(string drive)
    {
        lock (_wearGate)
        {
            return _wearByDrive.GetValueOrDefault(drive);
        }
    }

    /// <summary>
    /// Exposure scan (ticket #4): match installed versions from the batch
    /// against Signature affected ranges. Findings are reported on every tick
    /// (the latest scan data is cached by the scanner adapter) - the early
    /// warning exists independently of any runaway write.
    /// </summary>
    private List<ExposureResult> EvaluateExposures(ObservationBatch batch)
    {
        var installed = batch.InstalledVersions;
        if (installed is null || installed.Count == 0)
        {
            return [];
        }

        var results = new List<ExposureResult>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var signature in _signatures)
        {
            if (signature.AffectedVersions.Count == 0 || signature.VersionNames.Count == 0)
            {
                continue; // report-based Signature without a confirmed range
            }

            foreach (var iv in installed)
            {
                if (!MatchesAnyVersionName(signature.VersionNames, iv.Software))
                {
                    continue;
                }

                if (!VersionMatcher.IsAffected(signature.AffectedVersions, iv.Version))
                {
                    continue;
                }

                // The same bug at the same version can arrive from several
                // scanner sources (uninstall entry + device driver entry):
                // report it once.
                if (!seen.Add($"{signature.Id}|{iv.Version.Trim()}"))
                {
                    continue;
                }

                results.Add(new ExposureResult(
                    signature.Id,
                    signature.Software,
                    signature.Confidence == SignatureConfidence.VendorConfirmed,
                    iv.Software,
                    iv.Version,
                    signature.Fix.Action,
                    AffectedRange: string.Join(" or ", signature.AffectedVersions.Select(r => r.Describe()))));
            }
        }

        return results;
    }

    private static bool MatchesAnyVersionName(IReadOnlyList<string> versionNames, string software)
    {
        return versionNames.Any(name => software.Contains(name, StringComparison.OrdinalIgnoreCase));
    }
}