using System.Text.Json;
using System.Text.Json.Nodes;

namespace SsdWatchdog.DeepScan;

/// <summary>
/// The collector-to-app pipe's wire protocol (ticket #24): the pipe name and
/// the JSON-line serialize/deserialize. One message per line, newline-delimited,
/// discriminated by "t". The wire format is camelCase JSON (the config file's
/// convention); timestamps are ISO 8601.
///
/// Deserialization NEVER throws: an unknown type, a malformed line, or an empty
/// line yields null - the app's read loop must survive a stray line and never
/// take the watchdog down (the best-effort contract every adapter here lives
/// by). The pipe I/O around this is an adapter verified on hardware; the
/// serialize/deserialize round-trip (batch data integrity in particular) is
/// pinned by SsdWatchdog.Tests.
/// </summary>
public static class DeepScanPipeProtocol
{
    /// <summary>The named pipe's name (\\.\pipe\SSDWatchdog-DeepScan). The
    /// collector is the server; the app is the client (single consumer: one
    /// client at a time, the next queued in the pipe's backlog).</summary>
    public const string PipeName = "SSDWatchdog-DeepScan";

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    /// <summary>Serialize one message to its JSON-line form (no trailing
    /// newline - the writer adds it).</summary>
    public static string Serialize(DeepScanPipeMessage message) =>
        JsonSerializer.Serialize(message, message.GetType(), Options);

    /// <summary>
    /// Parse one JSON line into its message, or null when the line is empty,
    /// malformed, or an unknown type. Never throws.
    /// </summary>
    public static DeepScanPipeMessage? Deserialize(string? line)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return null;
        }

        try
        {
            if (JsonNode.Parse(line) is not JsonObject root)
            {
                return null;
            }

            if (root["t"] is not JsonValue typeValue || !typeValue.TryGetValue(out string? type))
            {
                return null;
            }

            return type switch
            {
                "hello" => root.Deserialize<DeepScanHelloMessage>(Options),
                "batch" => root.Deserialize<DeepScanBatchPipeMessage>(Options),
                "stats" => root.Deserialize<DeepScanStatsMessage>(Options),
                "taskResult" => root.Deserialize<DeepScanTaskResultMessage>(Options),
                "shutdown" => root.Deserialize<DeepScanShutdownMessage>(Options),
                "shutdownResult" => root.Deserialize<DeepScanShutdownResultMessage>(Options),
                _ => null,
            };
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentNullException or FormatException)
        {
            // Malformed or unparseable: the read loop treats it as "no message"
            // and keeps going (never crash the watchdog over a stray line).
            return null;
        }
    }
}