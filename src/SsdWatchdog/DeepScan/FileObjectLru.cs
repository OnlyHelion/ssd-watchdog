namespace SsdWatchdog.DeepScan;

/// <summary>
/// Bounded FileObject-pointer -> file-name LRU with TTL expiry (ticket #24's
/// correlation core; ported from ticket #22's spike, where the same logic ran
/// green on real 150 s traces under load). Pure logic - no ETW - so the
/// eviction behaviour is unit-tested; the trace harness around it is adapter
/// code verified by the documented manual runs.
///
/// Why LRU + TTL: the Deep-scan keyword set excludes FILEIO, so Close/Cleanup
/// events (the only per-handle map-eviction signal) are not captured. Entries
/// therefore age out by recency (LRU) and by time-to-live. TTL is from LAST
/// USE: a hot file keeps its name; a cold one expires. Residual risk (accepted
/// by the spec's fallback decision, ADR-0002): a freed FileObject pointer
/// reused by a file created before the window can misattribute writes - the
/// spike measured 14.5% of window bytes in one window; the mitigations are
/// this bounded LRU, the TTL, the path-churn evictions (<see cref="Remove"/>),
/// and the degraded-attribution copy. Rows are never presented as exact.
///
/// Threading: the collector's single consumer (decode) thread is the only
/// caller - the same invariant the spike ran under. No locking by design.
/// </summary>
public sealed class FileObjectLru
{
    private readonly int _capacity;
    private readonly long _ttlTicks;
    private readonly Dictionary<ulong, LinkedListNode<Entry>> _map = new();
    private readonly LinkedList<Entry> _recent = new(); // first = most recently used

    public long Hits { get; private set; }
    public long Misses { get; private set; }
    public long CapacityEvictions { get; private set; }
    public long TtlEvictions { get; private set; }
    public long Sets { get; private set; }
    public int Count => _map.Count;
    public int Capacity => _capacity;

    public FileObjectLru(int capacity, TimeSpan ttl)
    {
        if (capacity <= 0) throw new ArgumentOutOfRangeException(nameof(capacity));
        if (ttl <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(ttl));
        _capacity = capacity;
        _ttlTicks = ttl.Ticks;
    }

    private sealed class Entry
    {
        public required ulong Key { get; init; }
        public string Name { get; set; } = "";
        public long LastUse;
    }

    /// <summary>Record a pointer -> name observation (a Create-family event).</summary>
    public void Set(ulong key, string name, long nowUtcTicks)
    {
        Sets++;
        if (_map.TryGetValue(key, out var existing))
        {
            existing.Value.Name = name;
            existing.Value.LastUse = nowUtcTicks;
            _recent.Remove(existing);
            _recent.AddFirst(existing);
            return;
        }
        var entry = new Entry { Key = key, Name = name, LastUse = nowUtcTicks };
        var node = _recent.AddFirst(entry);
        _map[key] = node;
        if (_map.Count > _capacity)
            EvictLru();
    }

    /// <summary>
    /// Look up a pointer. Refreshes recency (real-time TTL) on hit; expired
    /// entries miss and are removed.
    /// </summary>
    public bool TryGet(ulong key, out string name, long nowUtcTicks)
    {
        if (_map.TryGetValue(key, out var node))
        {
            if (nowUtcTicks - node.Value.LastUse > _ttlTicks)
            {
                _map.Remove(key);
                _recent.Remove(node);
                TtlEvictions++;
                Misses++;
                name = string.Empty;
                return false;
            }
            node.Value.LastUse = nowUtcTicks;
            _recent.Remove(node);
            _recent.AddFirst(node);
            Hits++;
            name = node.Value.Name;
            return true;
        }
        Misses++;
        name = string.Empty;
        return false;
    }

    /// <summary>
    /// Evict one entry explicitly - the path-churn signal (a DeletePath or
    /// NameDelete event says this pointer's name is gone). Unlike TTL/capacity
    /// eviction this is targeted: the name cannot be attributed again.
    /// Removing an unknown key is silent.
    /// </summary>
    public void Remove(ulong key)
    {
        if (_map.Remove(key, out var node))
        {
            _recent.Remove(node);
        }
    }

    private void EvictLru()
    {
        var last = _recent.Last;
        if (last is null) return;
        _map.Remove(last.Value.Key);
        _recent.RemoveLast();
        CapacityEvictions++;
    }
}