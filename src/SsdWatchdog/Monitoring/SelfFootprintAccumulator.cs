namespace SsdWatchdog.Monitoring;

/// <summary>One completed local day of this app's own writes (ticket #6).</summary>
/// <param name="DayStartUtcEpochSeconds">Epoch seconds at local midnight of the completed day - the persistence key.</param>
/// <param name="WriteBytes">Bytes this app wrote during that local day.</param>
public readonly record struct CompletedSelfFootprintDay(long DayStartUtcEpochSeconds, long WriteBytes);

/// <summary>
/// The Self-footprint accumulator's pure logic (ticket #6): integrates
/// write-rate chunks into per-local-day totals, splits a chunk that straddles
/// local midnight, and hands completed days to the meter for persistence.
///
/// The footer's "today" is the user's local day (the copy says "today"), so
/// day boundaries are LOCAL midnights. Day keys are epoch seconds at local
/// midnight - stable across restarts, which is what lets the footer survive
/// an app restart mid-day.
///
/// DST note: day boundaries are computed as calendar days at the sampled
/// instant's offset; a chunk straddling a DST shift can be off by the shift
/// (telemetry figure - accepted).
///
/// Pure module: no PDH, no I/O - unit-tested at this seam (repo convention:
/// pure modules are tested, thin adapters are not - spec: Testing Decisions).
/// </summary>
public sealed class SelfFootprintAccumulator
{
    private DateTimeOffset? _currentDayStart;
    private long _todayBytes;

    /// <summary>Bytes written since local midnight (the seeded total included).</summary>
    public long TodayBytes => _todayBytes;

    /// <summary>Sets today's total from a persisted value. Call before the first <see cref="Add"/>.</summary>
    public void SeedToday(long writeBytes) => _todayBytes = writeBytes;

    /// <summary>
    /// Integrates one chunk: a constant non-negative rate over
    /// [nowLocal - elapsed, nowLocal]. Returns the completed day when this
    /// chunk crossed local midnight (at most one per chunk - chunks are far
    /// shorter than a day). Never throws.
    /// </summary>
    public CompletedSelfFootprintDay? Add(DateTimeOffset nowLocal, double bytesPerSecond, TimeSpan elapsed)
    {
        CompletedSelfFootprintDay? completed = null;
        var cursor = nowLocal - elapsed;

        while (cursor < nowLocal)
        {
            var dayStart = LocalDayStart(cursor);
            var dayEnd = NextLocalDayStart(dayStart);
            var segmentEnd = dayEnd < nowLocal ? dayEnd : nowLocal;
            var seconds = (segmentEnd - cursor).TotalSeconds;

            if (_currentDayStart is null)
            {
                _currentDayStart = dayStart;
            }
            else if (_currentDayStart.Value != dayStart)
            {
                completed = new CompletedSelfFootprintDay(
                    _currentDayStart.Value.ToUnixTimeSeconds(), _todayBytes);
                _todayBytes = 0;
                _currentDayStart = dayStart;
            }

            _todayBytes += (long)(bytesPerSecond * seconds);
            cursor = segmentEnd;
        }

        return completed;
    }

    /// <summary>The local midnight that starts <paramref name="value"/>'s day - the day's persistence key basis.</summary>
    public static DateTimeOffset LocalDayStart(DateTimeOffset value)
    {
        var date = value.Date;
        return new DateTimeOffset(date.Year, date.Month, date.Day, 0, 0, 0, value.Offset);
    }

    private static DateTimeOffset NextLocalDayStart(DateTimeOffset dayStart)
    {
        var next = dayStart.Date.AddDays(1);
        return new DateTimeOffset(next.Year, next.Month, next.Day, 0, 0, 0, dayStart.Offset);
    }
}