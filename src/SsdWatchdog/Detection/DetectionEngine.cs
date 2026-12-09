namespace SsdWatchdog.Detection;

using SsdWatchdog.Smart;

/// <summary>
/// The Detection Engine - the single confirmed test seam (spec: Testing seam).
///
/// Public boundary: observations + clock in, Incidents/Alerts/DriveStatuses out.
/// Platform adapters (write-rate sampler, idle detector, toast sink) sit behind
/// their own interfaces in the app layer and feed this engine plain
/// observations; engine tests fake nothing but the clock.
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
/// Ticket #4 (Signatures/Exposure scan) extends the same seam: the observation
/// batch and the result record are the extension points; this engine logic is
/// not reworked.
/// </summary>
public sealed class DetectionEngine
{
    /// <summary>Top-writer value used when no process data was available during the episode.</summary>
    public const string UnknownWriter = "Unknown";

    private readonly DetectionConfig _config;
    private readonly IClock _clock;
    private readonly TbwRatingTable _tbwRatings;

    /// <summary>Guards the SMART wear state: fed by the hourly sampling loop,
    /// read by the monitoring thread on every tick.</summary>
    private readonly object _wearGate = new();

    /// <summary>Drive letter -> latest computed wear (Simple view rows).</summary>
    private readonly Dictionary<string, WearInfo> _wearByDrive = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Device name -> latest per-device wear report (Advanced view surface).</summary>
    private readonly Dictionary<string, DeviceWearReport> _deviceWearReports = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Drive -> when its sustained idle-write window started.</summary>
    private readonly Dictionary<string, DateTimeOffset> _sustaining = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Process -> highest write rate seen during the current sustained episode.</summary>
    private readonly Dictionary<string, double> _writerCandidates = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Process -> when it was last observed (for budget interval integration).</summary>
    private readonly Dictionary<string, DateTimeOffset> _lastProcessSample = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Process -> accumulated write chunks (time, bytes) inside the rolling 24 h window.</summary>
    private readonly Dictionary<string, List<(DateTimeOffset Time, double Bytes)>> _budgetChunks = new(StringComparer.OrdinalIgnoreCase);

    private readonly Dictionary<string, Incident> _activeIncidents = new(StringComparer.OrdinalIgnoreCase);

    public DetectionEngine(DetectionConfig config, IClock clock, TbwRatingTable? tbwRatings = null)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _tbwRatings = tbwRatings ?? TbwRatingTable.FromEmbedded();
    }

    /// <summary>Incidents currently active (persist until dismissed).</summary>
    public IReadOnlyList<Incident> ActiveIncidents => _activeIncidents.Values.ToList();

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
                snapshot.DeviceName, snapshot.ModelName, snapshot.Protocol, wear, now);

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
        var newIncidents = EvaluateSustainedIdleWrites(batch, now, threshold);
        newIncidents.AddRange(EvaluateDailyBudgets(batch, now));
        var statuses = BuildDriveStatuses(batch);

        return new DetectionResult(now, newIncidents, newIncidents.Select(i => new AnomalyAlert(i)).ToList(), statuses);
    }

    /// <summary>
    /// Dismiss an incident (spec: incidents persist until dismissed - this is
    /// the only way one ends). Returns false if no active incident has the id.
    /// </summary>
    public bool Dismiss(string incidentId) => _activeIncidents.Remove(incidentId);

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
            if (_config.AllowlistedProcesses.Contains(p.ProcessName))
            {
                continue;
            }

            _writerCandidates[p.ProcessName] = Math.Max(_writerCandidates.GetValueOrDefault(p.ProcessName), p.BytesPerSecond);
        }
    }

    private List<Incident> EvaluateSustainedIdleWrites(ObservationBatch batch, DateTimeOffset now, double threshold)
    {
        var raised = new List<Incident>();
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
            var incident = RaiseIncident(
                $"sustained-idle-write:{d.Drive}",
                IncidentRule.SustainedIdleWrite,
                d.Drive,
                d.Drive,
                PickTopWriter(),
                now);
            if (incident is not null)
            {
                raised.Add(incident);
            }
        }

        // Drives that stopped appearing in observations lose their window.
        foreach (var drive in _sustaining.Keys.ToList())
        {
            if (!observed.Contains(drive))
            {
                _sustaining.Remove(drive);
            }
        }

        return raised;
    }

    /// <summary>
    /// Per-process daily budget: accumulate writes over a rolling 24 h window
    /// (rate at sample time x interval since the process was last seen) and
    /// raise an incident when the total strictly exceeds the budget. Runs
    /// regardless of idle state - the budget is an absolute allowance.
    /// </summary>
    private List<Incident> EvaluateDailyBudgets(ObservationBatch batch, DateTimeOffset now)
    {
        var raised = new List<Incident>();
        var windowStart = now.AddHours(-24);

        foreach (var p in batch.Processes)
        {
            if (_config.AllowlistedProcesses.Contains(p.ProcessName))
            {
                continue;
            }

            var chunks = _budgetChunks.TryGetValue(p.ProcessName, out var existing) ? existing : [];

            if (_lastProcessSample.TryGetValue(p.ProcessName, out var lastTime))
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

            if (chunks.Sum(c => c.Bytes) > _config.DailyBudgetBytes)
            {
                var incident = RaiseIncident(
                    $"daily-budget:{p.ProcessName}",
                    IncidentRule.DailyBudgetExceeded,
                    p.ProcessName,
                    drive: null,
                    topWriter: p.ProcessName,
                    startedAt: now);
                if (incident is not null)
                {
                    raised.Add(incident);
                }
            }
        }

        return raised;
    }

    private Incident? RaiseIncident(string id, IncidentRule rule, string subject, string? drive, string topWriter, DateTimeOffset startedAt)
    {
        if (_activeIncidents.ContainsKey(id))
        {
            return null; // already active: exactly one notification per incident
        }

        var incident = new Incident(id, rule, subject, drive, topWriter, startedAt);
        _activeIncidents[id] = incident;
        return incident;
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

    private List<DriveStatus> BuildDriveStatuses(ObservationBatch batch)
    {
        var statuses = new List<DriveStatus>(batch.Drives.Count);
        foreach (var d in batch.Drives)
        {
            var affecting = _activeIncidents.Values.Where(i => string.Equals(i.Drive, d.Drive, StringComparison.OrdinalIgnoreCase)).ToList();
            statuses.Add(new DriveStatus(
                d.Drive,
                affecting.Count > 0 ? DriveState.WritingTooMuch : DriveState.Healthy,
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
}