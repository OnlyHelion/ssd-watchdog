using System.Diagnostics;
using SsdWatchdog.Persistence;

namespace SsdWatchdog.DeepScan;

/// <summary>
/// The Deep-scan aggregation seam (spec #21's ONE new test seam; ticket #23):
/// semantic write events in (<see cref="DeepScanBatch"/>), per-process-per-file
/// rollup rows out (<see cref="FileMinuteRollup"/> via
/// <see cref="IRollupStore.CommitFileRollups"/>). The spec's aggregation
/// decisions, all owned here:
///   - floor filtering in the spirit of v1's process-minute floor
///     (<see cref="PersistenceConfig.FileWriteFloorBytes"/>);
///   - a per-process top-N file cap (~200 by bytes, smallest evicted) so
///     file-count explosions cannot blow up the database
///     (<see cref="PersistenceConfig.FileRollupTopFilesPerProcess"/>);
///   - rolling-window aging consistent with the daily-budget rule's 24-hour
///     window (events at or beyond the window edge are aged out, the same
///     exclusive edge DetectionEngine's budget window uses);
///   - degraded marking when the loss signal shows dropped events
///     (<see cref="IsDegraded"/>);
///   - aggregate-and-discard: raw events never persist - only the aggregated
///     rows reach the store.
/// Allowlisted writers are recorded like any other writer: suppression is an
/// alerting rule (incidents/toasts), never a data rule ("suppressed, not
/// hidden") - this class knows nothing of the allowlist.
///
/// Time handling mirrors v1's <see cref="RollupRecorder"/>: minute buckets
/// close lazily, the open minute is NOT emitted at shutdown (at most one
/// minute of rows per run is lost - acceptable for best-effort attribution),
/// and rows batch into one store commit per
/// <see cref="PersistenceConfig.RollupFlushInterval"/>. Persistence is
/// best-effort: a failing store degrades history, never the watchdog.
///
/// Below the seam sit the adapter code (ticket #24): the ETW session, event
/// decoding, the FileObject-pointer correlation LRU, and the volume-to-drive
/// path normalisation. Tests drive this seam with scripted
/// <see cref="SemanticWriteEvent"/>s and NEVER start a real trace.
/// </summary>
public sealed class FileWriteAggregator
{
    /// <summary>
    /// The rolling window events age against - the same 24 hours as the daily
    /// budget rule (DetectionEngine's window), so attribution and detection
    /// share one time horizon. Not configurable: the engine's window is not
    /// either. The edge is exclusive in the engine's favour (it deletes chunks
    /// with Time &lt;= windowStart); this class matches that edge exactly.
    /// </summary>
    private static readonly TimeSpan AttributionWindow = TimeSpan.FromHours(24);

    private readonly PersistenceConfig _config;
    private readonly IRollupStore _store;

    // The collector's consumer thread feeds batches; the shutdown path
    // (FlushPending) races the last batch. Same cheap-insurance shape as
    // RollupRecorder's gate.
    private readonly object _gate = new();

    private DateTimeOffset? _lastFlushUtc;
    private readonly List<FileMinuteRollup> _pendingFileRows = [];

    // The frontier is the highest minute key seen in input (event timestamps
    // and batch observation times): an open minute bucket closes - once,
    // finally - when the frontier steps into the next minute. Buckets live
    // minute -> process -> file -> bytes; process keys are lowercased (the
    // v1 process-minute convention), file keys keep the first-seen casing
    // (Windows paths are case-insensitive; OrdinalIgnoreCase bucketing keeps
    // one casing per bucket).
    private long? _frontierMinute;
    private readonly Dictionary<long, Dictionary<string, Dictionary<string, long>>> _buckets = new();

    public FileWriteAggregator(PersistenceConfig config, IRollupStore store)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _store = store ?? throw new ArgumentNullException(nameof(store));
    }

    /// <summary>
    /// True when the most recent loss signal showed dropped events: attribution
    /// is degraded right now (the UI's degraded chip reads this; the standing
    /// best-effort note is separate and always shown).
    /// </summary>
    public bool IsDegraded { get; private set; }

    /// <summary>
    /// Raised with the rows a commit just persisted (ticket #25's composition-
    /// root feed: the App wires this to the engine's attribution window - the
    /// collector's figures reach detection without the engine ever touching a
    /// store). Raised on the aggregation gate's thread, right after the store
    /// commit (a failing store still feeds the window: the rows are real
    /// aggregation output, persistence is best-effort). Subscribers must be
    /// fast and must not block (the engine's feed takes its own gate). The
    /// rows are the same shape the store holds, so the window and the
    /// persisted history never disagree.
    /// </summary>
    public event Action<IReadOnlyList<FileMinuteRollup>>? RowsCommitted;

    public void Report(DeepScanBatch batch)
    {
        lock (_gate)
        {
            IsDegraded = batch.DroppedEvents > 0;
            _lastFlushUtc ??= batch.ObservedAtUtc;

            long? maxIngestedMinute = null;
            foreach (var write in batch.Events)
            {
                var minuteKey = Ingest(write, batch.ObservedAtUtc);
                if (minuteKey is long ingested && (maxIngestedMinute is null || ingested > maxIngestedMinute.Value))
                {
                    maxIngestedMinute = ingested;
                }
            }

            AdvanceFrontier(batch.ObservedAtUtc, maxIngestedMinute);
            CloseBucketsOlderThanFrontier();

            if (batch.ObservedAtUtc - _lastFlushUtc.Value >= _config.RollupFlushInterval)
            {
                FlushPendingCore(batch.ObservedAtUtc);
            }
        }
    }

    /// <summary>
    /// Commit everything pending now (shutdown path, and whenever the flush
    /// interval elapses). Idempotent: a second call with no new data commits
    /// nothing. The open minute bucket is NOT emitted (v1 precedent).
    /// </summary>
    public void FlushPending(DateTimeOffset nowUtc)
    {
        lock (_gate)
        {
            FlushPendingCore(nowUtc);
        }
    }

    /// <summary>
    /// Adds one write to its minute bucket (the v1 lazy-close shape: the
    /// bucket stays open until the frontier steps past its minute). Returns
    /// the ingested minute key, or null when the event was skipped:
    ///   - unattributable: no process name, no path, or a non-positive byte
    ///     count (a negative count could otherwise offset a file's bucket
    ///     total);
    ///   - aged out: at or beyond the 24 h window edge (never bucketed);
    ///   - late: the frontier already stepped past the minute - the bucket
    ///     closed and emitted; re-opening it would collide with the row the
    ///     closed minute emitted, so the bounded sliver is dropped instead
    ///     (cross-buffer delivery reorder; best-effort attribution, never a
    ///     crash).
    /// </summary>
    private long? Ingest(SemanticWriteEvent write, DateTimeOffset observedAtUtc)
    {
        if (string.IsNullOrWhiteSpace(write.ProcessName)
            || string.IsNullOrWhiteSpace(write.FilePath)
            || write.WriteBytes <= 0)
        {
            return null;
        }

        var minuteKey = write.TimestampUtc.ToUnixTimeSeconds() / 60;

        if (write.TimestampUtc <= observedAtUtc - AttributionWindow)
        {
            return null;
        }

        if (_frontierMinute is long frontier && minuteKey < frontier)
        {
            return null;
        }

        if (!_buckets.TryGetValue(minuteKey, out var processes))
        {
            processes = new Dictionary<string, Dictionary<string, long>>(StringComparer.Ordinal);
            _buckets[minuteKey] = processes;
        }

        var processName = write.ProcessName.ToLowerInvariant();
        if (!processes.TryGetValue(processName, out var files))
        {
            files = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            processes[processName] = files;
        }

        files.TryGetValue(write.FilePath, out var existing);
        files[write.FilePath] = existing + write.WriteBytes;
        return minuteKey;
    }

    /// <summary>
    /// Moves the frontier to the highest minute in ingested input and the
    /// observation time: delivery lag means events trail the observation, so
    /// the observation minute closes buckets too - an idle period must not
    /// keep a finished minute's rows hostage.
    /// </summary>
    private void AdvanceFrontier(DateTimeOffset observedAtUtc, long? maxIngestedMinute)
    {
        var frontier = observedAtUtc.ToUnixTimeSeconds() / 60;
        if (maxIngestedMinute is long ingested)
        {
            frontier = Math.Max(frontier, ingested);
        }

        _frontierMinute = _frontierMinute is long current ? Math.Max(current, frontier) : frontier;
    }

    /// <summary>Closes (and emits) every open bucket the frontier has stepped past.</summary>
    private void CloseBucketsOlderThanFrontier()
    {
        if (_frontierMinute is not long frontier)
        {
            return;
        }

        foreach (var minuteKey in _buckets.Keys.Where(key => key < frontier).ToList())
        {
            CloseBucket(minuteKey);
        }
    }

    /// <summary>
    /// Emits a closed bucket's rows and forgets it. A bucket closes once; it
    /// is never re-opened. Per process, the top-N files by bytes survive (the
    /// spec's explosion guard: "~200 by bytes, smallest evicted"); ties break
    /// by path ordinal so the database shape is reproducible. The cap runs
    /// before the floor without changing the outcome: every above-floor file
    /// outranks every below-floor one by bytes, so top-N always includes the
    /// above-floor files first (and the floor then drops the rest).
    /// </summary>
    private void CloseBucket(long minuteKey)
    {
        if (!_buckets.Remove(minuteKey, out var processes))
        {
            return;
        }

        foreach (var (processName, files) in processes)
        {
            var kept = files
                .OrderByDescending(entry => entry.Value)
                .ThenBy(entry => entry.Key, StringComparer.Ordinal)
                .Take(_config.FileRollupTopFilesPerProcess);

            foreach (var (filePath, bytes) in kept)
            {
                if (bytes >= _config.FileWriteFloorBytes)
                {
                    _pendingFileRows.Add(new FileMinuteRollup(minuteKey, processName, filePath, (long)bytes));
                }
            }
        }
    }

    private void FlushPendingCore(DateTimeOffset nowUtc)
    {
        _lastFlushUtc = nowUtc;
        CommitPending();
    }

    private void CommitPending()
    {
        if (_pendingFileRows.Count == 0)
        {
            return;
        }

        var rows = _pendingFileRows.ToArray();
        _pendingFileRows.Clear();
        TryStore(() => _store.CommitFileRollups(rows));

        // Ticket #25's feed: the committed rows also ride to the subscribers
        // (the engine's attribution window) - a failing store still feeds the
        // window (persistence is best-effort; the rows are real output).
        RowsCommitted?.Invoke(rows);
    }

    /// <summary>
    /// Persistence is best-effort: a failing store (disk full, locked file)
    /// degrades history, never detection.
    /// </summary>
    private static void TryStore(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[ssd-watchdog] file rollup store failure: {ex.Message}");
        }
    }
}