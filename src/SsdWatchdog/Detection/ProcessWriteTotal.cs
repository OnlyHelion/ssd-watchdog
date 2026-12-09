namespace SsdWatchdog.Detection;

/// <summary>
/// One process's accumulated writes over the rolling 24 h window - the
/// read-only projection behind the Advanced view's top-writers leaderboard
/// (ticket #8). The same accumulation the daily-budget rule uses; the
/// leaderboard formats it (GB/day) and decorates it (status chips, the
/// idle-write highlight).
/// </summary>
/// <param name="ProcessName">The process instance name as reported by the counter.</param>
/// <param name="WriteBytes">Bytes accumulated within the rolling window.</param>
public sealed record ProcessWriteTotal(string ProcessName, double WriteBytes);