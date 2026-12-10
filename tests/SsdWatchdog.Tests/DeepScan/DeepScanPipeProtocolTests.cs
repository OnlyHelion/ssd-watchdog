using SsdWatchdog.DeepScan;

namespace SsdWatchdog.Tests.DeepScan;

/// <summary>
/// The collector-to-app pipe wire contract (ticket #24: the collector streams
/// semantic write events over a named pipe; the app feeds them into #23's
/// aggregation seam). The data-critical property pinned here: a batch of
/// semantic write events survives serialize -> deserialize LOSSLESSLY - the
/// attribution figures must not drift across the process boundary (path
/// escaping, byte counts, timestamp precision, the loss signal). The pipe I/O
/// itself is an adapter verified on hardware; this is the wire format's seam.
/// </summary>
public class DeepScanPipeProtocolTests
{
    [Fact]
    public void ABatchRoundTripsLosslessly()
    {
        DateTimeOffset observed = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);
        var batch = new DeepScanBatchPipeMessage
        {
            ObservedAtUtc = observed,
            DroppedEvents = 3,
            Events =
            [
                new("chrome", @"C:\Users\tonyc\Downloads\big.bin", 1048576, new(2026, 12, 10, 11, 59, 57, TimeSpan.Zero)),
                new("System", @"D:\pagefile.sys", 4096, observed.AddSeconds(-1)),
                // A path with quotes/backslashes/unicode - the escaping edge.
                new("app", @"E:\weird\name ""q"" \ é.dat", 512, observed.AddSeconds(-2)),
            ],
        };

        string line = DeepScanPipeProtocol.Serialize(batch);
        DeepScanPipeMessage? parsed = DeepScanPipeProtocol.Deserialize(line);

        var roundTripped = Assert.IsType<DeepScanBatchPipeMessage>(parsed);
        Assert.Equal(observed, roundTripped.ObservedAtUtc);
        Assert.Equal(3, roundTripped.DroppedEvents);
        Assert.Equal(batch.Events, roundTripped.Events);
    }

    [Fact]
    public void ALossOnlyBatchRoundTrips()
    {
        // A loss-only report is valid (spec: the loss signal is current-state):
        // no events, a positive dropped count.
        var batch = new DeepScanBatchPipeMessage
        {
            ObservedAtUtc = DateTimeOffset.UtcNow,
            DroppedEvents = 42,
            Events = [],
        };

        var roundTripped = Assert.IsType<DeepScanBatchPipeMessage>(
            DeepScanPipeProtocol.Deserialize(DeepScanPipeProtocol.Serialize(batch)));

        Assert.Empty(roundTripped.Events);
        Assert.Equal(42, roundTripped.DroppedEvents);
    }

    [Fact]
    public void TheControlMessagesRoundTrip()
    {
        DeepScanPipeMessage[] messages =
        [
            new DeepScanHelloMessage
            {
                CollectorVersion = "0.2.0",
                Pid = 4242,
                SessionName = KernelFileSpec.SessionName,
                KeywordsHex = "0x1E90",
                StartedAtUtc = DateTimeOffset.UtcNow,
            },
            new DeepScanTaskResultMessage { Ok = true, Detail = "registered" },
            new DeepScanTaskResultMessage { Ok = false, Detail = "access denied" },
            new DeepScanShutdownMessage { RemoveTask = true },
            new DeepScanShutdownResultMessage { Ok = true, Detail = "stopped" },
        ];

        foreach (DeepScanPipeMessage message in messages)
        {
            DeepScanPipeMessage? parsed = DeepScanPipeProtocol.Deserialize(
                DeepScanPipeProtocol.Serialize(message));
            Assert.Equal(message, parsed);
        }
    }

    [Fact]
    public void TheShutdownMessageCarriesTheRemoveTaskFlag()
    {
        // Disable's collector-directed task removal (the elevated path): the
        // flag is the whole message, and it round-trips both ways.
        DeepScanShutdownMessage sent = new() { RemoveTask = true };
        var received = Assert.IsType<DeepScanShutdownMessage>(
            DeepScanPipeProtocol.Deserialize(DeepScanPipeProtocol.Serialize(sent)));
        Assert.True(received.RemoveTask);

        sent = new() { RemoveTask = false };
        received = Assert.IsType<DeepScanShutdownMessage>(
            DeepScanPipeProtocol.Deserialize(DeepScanPipeProtocol.Serialize(sent)));
        Assert.False(received.RemoveTask);
    }

    [Fact]
    public void AnUnknownOrMalformedLineDeserializesToNull()
    {
        // The app's read loop must survive a stray/unparseable line (never
        // crash the watchdog): unknown type or malformed JSON -> null.
        Assert.Null(DeepScanPipeProtocol.Deserialize("""{"t":"nonsense"}"""));
        Assert.Null(DeepScanPipeProtocol.Deserialize("{ not json"));
        Assert.Null(DeepScanPipeProtocol.Deserialize(""));
    }

    [Fact]
    public void TheBatchMessageIsTaggedAsABatch()
    {
        // The wire discriminator the read loop switches on.
        Assert.Equal("batch", new DeepScanBatchPipeMessage().T);
        Assert.Equal("hello", new DeepScanHelloMessage().T);
        Assert.Equal("shutdown", new DeepScanShutdownMessage().T);
        Assert.Equal("taskResult", new DeepScanTaskResultMessage().T);
        Assert.Equal("stats", new DeepScanStatsMessage().T);
        Assert.Equal("shutdownResult", new DeepScanShutdownResultMessage().T);
    }

    [Fact]
    public void TheStatsMessageCarriesTheVerificationCounters()
    {
        // The hardware runs read per-EID volume + loss + buffer depth from the
        // periodic stats message; the shape is pinned.
        var stats = new DeepScanStatsMessage
        {
            EventsByEid = new() { ["12"] = 100, ["16"] = 250 },
            DroppedTotal = 7,
            BufferedEvents = 12,
            UptimeSec = 60,
            ConnectedSinceUtc = DateTimeOffset.UtcNow,
        };

        var roundTripped = Assert.IsType<DeepScanStatsMessage>(
            DeepScanPipeProtocol.Deserialize(DeepScanPipeProtocol.Serialize(stats)));

        Assert.Equal(stats.EventsByEid, roundTripped.EventsByEid);
        Assert.Equal(7, roundTripped.DroppedTotal);
        Assert.Equal(12, roundTripped.BufferedEvents);
        Assert.Equal(60, roundTripped.UptimeSec);
    }
}