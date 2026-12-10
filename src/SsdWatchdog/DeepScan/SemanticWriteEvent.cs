namespace SsdWatchdog.DeepScan;

/// <summary>
/// One decoded, normalised semantic write event - the Deep-scan aggregation
/// seam's input unit (spec #21: "semantic write events (process, file path,
/// bytes, timestamp, plus a loss signal) in"). Produced by the collector's
/// decoding + correlation layer (ticket #24): the ETW session, event
/// templates, FileObject-pointer LRU, and volume-to-drive path normalisation
/// are adapter code BELOW the seam; this record is what crosses it.
/// </summary>
/// <param name="ProcessName">The writing process's instance name (any case; the aggregator lowercases it, the v1 process-minute convention).</param>
/// <param name="FilePath">The file's path in drive-letter shape ("C:\..."). The collector normalises the provider's \Device\HarddiskVolumeN paths before the seam (ADR-0002 measured caveat; research addendum A2).</param>
/// <param name="WriteBytes">Bytes written (the provider's IOSize).</param>
/// <param name="TimestampUtc">When the write happened (the event header time), UTC.</param>
public readonly record struct SemanticWriteEvent(
    string ProcessName,
    string FilePath,
    long WriteBytes,
    DateTimeOffset TimestampUtc);

/// <summary>
/// One batch of semantic write events plus the loss signal - what the
/// collector hands the aggregator per report. The spike's aggregate-and-
/// discard shape: events are drained, aggregated, and discarded; raw events
/// never persist.
/// </summary>
/// <param name="ObservedAtUtc">When the batch was observed/delivered (UTC) - the aggregator's "now" for window aging and flush cadence. Delivery lags the events by ~1-3 s (spike-measured).</param>
/// <param name="Events">The batch's semantic write events (may be empty - a loss-only report is valid).</param>
/// <param name="DroppedEvents">Loss signal: ETW events lost since the previous report (the EventsLost poll delta). A positive value marks attribution degraded; zero clears the mark (the signal is current-state, not history).</param>
public readonly record struct DeepScanBatch(
    DateTimeOffset ObservedAtUtc,
    IReadOnlyList<SemanticWriteEvent> Events,
    long DroppedEvents);