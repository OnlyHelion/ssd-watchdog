using SsdWatchdog.DeepScan;

namespace SsdWatchdog.Tests.DeepScan;

/// <summary>
/// The correlation LRU's PURE seams (ticket #24: "FileObject-pointer bounded
/// LRU correlation", "the LRU's eviction logic gets pure-function tests").
/// Cases ported from the spike's selftest (ticket #22, all 25 assertions green
/// on real runs) plus the product's new Remove path: the path-churn events
/// (DeletePath/NameDelete) evict entries explicitly - the FILEIO-free keyword
/// set's only targeted eviction signal. No test ever starts a real trace.
/// </summary>
public class FileObjectLruTests
{
    // ---------- capacity eviction ----------

    [Fact]
    public void OverCapacityEvictsTheLeastRecentlyUsedEntry()
    {
        var lru = new FileObjectLru(capacity: 3, ttl: TimeSpan.FromMinutes(10));
        long t = 1_000_000;
        lru.Set(1, @"C:\a.txt", t);
        lru.Set(2, @"C:\b.txt", t + 1);
        lru.Set(3, @"C:\c.txt", t + 2);

        // Key 1 was read (recency refreshed), so the LRU victim is key 2.
        Assert.True(lru.TryGet(1, out string? name1, t + 3));
        Assert.Equal(@"C:\a.txt", name1);

        lru.Set(4, @"C:\d.txt", t + 4); // over capacity -> evict LRU = key 2

        Assert.False(lru.TryGet(2, out _, t + 5));
        Assert.True(lru.TryGet(1, out _, t + 5));
        Assert.True(lru.TryGet(3, out _, t + 5));
        Assert.True(lru.TryGet(4, out _, t + 5));
        Assert.Equal(1, lru.CapacityEvictions);
        Assert.Equal(3, lru.Count);
    }

    [Fact]
    public void CapacityIsBounded()
    {
        var lru = new FileObjectLru(capacity: 2, ttl: TimeSpan.FromMinutes(10));
        lru.Set(1, @"C:\a", 0);
        lru.Set(2, @"C:\b", 1);
        lru.Set(3, @"C:\c", 2);
        lru.Set(4, @"C:\d", 3);
        Assert.Equal(2, lru.Count);
        Assert.Equal(2, lru.Capacity);
    }

    // ---------- TTL ----------

    [Fact]
    public void EntriesExpireFromLastUseNotFromSet()
    {
        var lru = new FileObjectLru(capacity: 10, ttl: TimeSpan.FromSeconds(60));
        long t0 = DateTime.UtcNow.Ticks;
        lru.Set(42, @"D:\x.bin", t0);

        // A hit within TTL refreshes recency...
        Assert.True(lru.TryGet(42, out _, t0 + TimeSpan.FromSeconds(30).Ticks));
        // ...and the TTL is measured from the LAST USE: still a hit 59 s after
        // the refresh (a hot file keeps its name).
        Assert.True(lru.TryGet(42, out _, t0 + TimeSpan.FromSeconds(89).Ticks));
        // 61 s after the last use: expired (a cold file's name goes stale).
        Assert.False(lru.TryGet(42, out _, t0 + TimeSpan.FromSeconds(150).Ticks));
        Assert.Equal(1, lru.TtlEvictions);
        Assert.Equal(0, lru.Count);
    }

    // ---------- set/update ----------

    [Fact]
    public void ReSettingAPointerUpdatesTheNameWithoutDuplicating()
    {
        var lru = new FileObjectLru(capacity: 10, ttl: TimeSpan.FromSeconds(60));
        long t0 = 5_000_000;
        lru.Set(7, @"old.txt", t0);
        lru.Set(7, @"new.txt", t0 + 10); // same pointer re-observed (reopen)

        Assert.True(lru.TryGet(7, out string? name, t0 + 20));
        Assert.Equal("new.txt", name);
        Assert.Equal(1, lru.Count);
        Assert.Equal(2, lru.Sets);
    }

    [Fact]
    public void AnUnknownPointerMisses()
    {
        var lru = new FileObjectLru(capacity: 10, ttl: TimeSpan.FromMinutes(10));
        Assert.False(lru.TryGet(999, out string? name, 0));
        Assert.Equal(string.Empty, name);
        Assert.Equal(1, lru.Misses);
    }

    // ---------- Remove (the product's path-churn eviction) ----------

    [Fact]
    public void RemoveEvictsAnEntryExplicitly()
    {
        // The DeletePath/NameDelete churn signal: the entry is gone at once -
        // a later write through that pointer cannot be attributed to the
        // removed name (the stale-name misattribution the spike measured).
        var lru = new FileObjectLru(capacity: 10, ttl: TimeSpan.FromMinutes(10));
        lru.Set(5, @"C:\gone.txt", 0);
        lru.Set(6, @"C:\kept.txt", 1);

        lru.Remove(5);

        Assert.False(lru.TryGet(5, out _, 2));
        Assert.True(lru.TryGet(6, out _, 2));
        Assert.Equal(1, lru.Count);
    }

    [Fact]
    public void RemovingAnUnknownKeyIsSilent()
    {
        var lru = new FileObjectLru(capacity: 10, ttl: TimeSpan.FromMinutes(10));
        lru.Remove(123); // no entry: nothing happens, nothing throws
        Assert.Equal(0, lru.Count);
    }

    [Fact]
    public void RemovedFreesRoomWithoutACapacityEviction()
    {
        var lru = new FileObjectLru(capacity: 2, ttl: TimeSpan.FromMinutes(10));
        lru.Set(1, @"C:\a", 0);
        lru.Set(2, @"C:\b", 1);
        lru.Remove(1); // explicit eviction, not a capacity pressure eviction
        lru.Set(3, @"C:\c", 2);

        Assert.Equal(2, lru.Count);
        Assert.Equal(0, lru.CapacityEvictions);
        Assert.True(lru.TryGet(2, out _, 3));
        Assert.True(lru.TryGet(3, out _, 3));
    }
}