namespace SsdWatchdog.DeepScan;

/// <summary>
/// The collector's bounded restart-gap buffer (ticket #24 lifecycle). While no
/// pipe client is connected the collector keeps decoding and correlating; this
/// buffer holds the semantic events so a short app restart (the collector
/// outlives it; the app reconnects) loses no attribution - and a long outage
/// cannot grow the collector without bound. Two guards, both applied by
/// <see cref="Trim"/> on the dispatch loop's cadence (never per-event):
///   - an age bound: an event strictly older than the bound is dropped
///     (attribution is best-effort; the edge is inclusive-keep, matching the
///     aggregator's exclusive-edge convention);
///   - a count bound: over the bound, the oldest events are evicted first.
///
/// <see cref="Drain"/> hands the buffered events back in arrival order when a
/// client connects (the collector flushes them before streaming live). Pure
/// logic - no pipes, no ETW; the collector's single consumer thread is the
/// only caller (same invariant as <see cref="FileObjectLru"/>).
/// </summary>
public sealed class SemanticEventBuffer
{
    private readonly TimeSpan _maxAge;
    private readonly int _maxCount;
    private readonly Queue<SemanticWriteEvent> _events = new();

    public SemanticEventBuffer(TimeSpan maxAge, int maxCount)
    {
        if (maxAge <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(maxAge));
        if (maxCount <= 0) throw new ArgumentOutOfRangeException(nameof(maxCount));
        _maxAge = maxAge;
        _maxCount = maxCount;
    }

    public int Count => _events.Count;

    /// <summary>Append one semantic event (arrival order; no eviction here).</summary>
    public void Add(SemanticWriteEvent write) => _events.Enqueue(write);

    /// <summary>Append a drained batch (arrival order; no eviction here - the
    /// dispatch cadence calls <see cref="Trim"/>).</summary>
    public void AddMany(IEnumerable<SemanticWriteEvent> writes)
    {
        foreach (SemanticWriteEvent write in writes)
        {
            _events.Enqueue(write);
        }
    }

    /// <summary>
    /// Evict from the oldest end: everything strictly older than the age bound,
    /// then - while still over the count bound - the oldest until the bound is
    /// met. Call on the dispatch cadence, not per event.
    /// </summary>
    public void Trim(DateTimeOffset nowUtc)
    {
        while (_events.Count > 0 && nowUtc - _events.Peek().TimestampUtc > _maxAge)
        {
            _events.Dequeue();
        }

        while (_events.Count > _maxCount)
        {
            _events.Dequeue();
        }
    }

    /// <summary>Hand back every buffered event in arrival order; empties the buffer.</summary>
    public IReadOnlyList<SemanticWriteEvent> Drain()
    {
        if (_events.Count == 0)
        {
            return [];
        }

        var drained = _events.ToArray();
        _events.Clear();
        return drained;
    }
}