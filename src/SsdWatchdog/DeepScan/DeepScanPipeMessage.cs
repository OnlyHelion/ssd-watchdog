namespace SsdWatchdog.DeepScan;

/// <summary>
/// One message on the collector-to-app named pipe (ticket #24). The pipe is
/// the collector's ONLY output and the app's ONLY input for Deep scan: the
/// collector (elevated, attribution only) streams semantic write events here;
/// the app (non-elevated) feeds them into #23's aggregation seam and persists
/// them. The collector never touches the store (Design A - minimal elevated
/// surface). Messages are JSON lines (one object per line, newline-delimited),
/// discriminated by <see cref="T"/>; the wire format is pinned by
/// SsdWatchdog.Tests (batch data integrity is the contract that matters).
/// </summary>
public interface DeepScanPipeMessage
{
    /// <summary>The wire discriminator ("hello", "batch", ...).</summary>
    string T { get; }
}

/// <summary>Collector -> app, on connect: who the collector is (for the app's
/// logs and the hardware runs' verification).</summary>
public sealed record DeepScanHelloMessage : DeepScanPipeMessage
{
    public string T => "hello";
    public string CollectorVersion { get; init; } = "";
    public int Pid { get; init; }
    public string SessionName { get; init; } = "";
    public string KeywordsHex { get; init; } = "";
    public DateTimeOffset StartedAtUtc { get; init; }
}

/// <summary>
/// Collector -> app: one batch of semantic write events plus the loss signal -
/// the wire form of #23's <see cref="DeepScanBatch"/>. The data-critical
/// message: the attribution figures must not drift across the process boundary.
/// </summary>
public sealed record DeepScanBatchPipeMessage : DeepScanPipeMessage
{
    public string T => "batch";
    public DateTimeOffset ObservedAtUtc { get; init; }
    public long DroppedEvents { get; init; }
    public List<SemanticWriteEvent> Events { get; init; } = [];
}

/// <summary>Collector -> app, periodic: the verification counters (per-EID
/// volume, loss, buffer depth, uptime) the hardware runs read.</summary>
public sealed record DeepScanStatsMessage : DeepScanPipeMessage
{
    public string T => "stats";
    public Dictionary<string, long> EventsByEid { get; init; } = [];
    public long DroppedTotal { get; init; }
    public int BufferedEvents { get; init; }
    public double UptimeSec { get; init; }
    public DateTimeOffset ConnectedSinceUtc { get; init; }
}

/// <summary>Collector -> app, once on an Enable launch: the result of the
/// logon-task registration the elevated collector performed (probe P1: only
/// the elevated collector can register it).</summary>
public sealed record DeepScanTaskResultMessage : DeepScanPipeMessage
{
    public string T => "taskResult";
    public bool Ok { get; init; }
    public string Detail { get; init; } = "";
}

/// <summary>App -> collector: stop. <see cref="RemoveTask"/> is Disable's
/// collector-directed task removal (the elevated path - the app's own non-
/// elevated schtasks /delete may be denied).</summary>
public sealed record DeepScanShutdownMessage : DeepScanPipeMessage
{
    public string T => "shutdown";
    public bool RemoveTask { get; init; }
}

/// <summary>Collector -> app: the result of a shutdown (task removal + ETW
/// stop), sent before the collector exits.</summary>
public sealed record DeepScanShutdownResultMessage : DeepScanPipeMessage
{
    public string T => "shutdownResult";
    public bool Ok { get; init; }
    public string Detail { get; init; } = "";
}