using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;

namespace SsdWatchdog.Smart;

/// <summary>
/// Reads SMART data for every SMART-capable device on the PC. Thin adapter
/// behind an interface (spec: Testing Decisions - no dedicated test surface
/// in v1; its output is verified through the engine's scripted observations
/// and on real hardware). Implementations must never throw: a failed read
/// degrades to an unreadable snapshot per device (or an empty fleet).
/// </summary>
public interface ISmartReader
{
    /// <summary>
    /// One full fleet read: enumerate devices, then read each one. Never
    /// throws; per-device failures surface as IsReadable=false snapshots.
    /// </summary>
    Task<IReadOnlyList<SmartDeviceSnapshot>> ReadFleetAsync(CancellationToken cancellationToken);

    /// <summary>
    /// One targeted read of a single device (ticket #12's refinement: the
    /// post-enable re-read after the user's explicit Enable click). Same
    /// graceful contract as the fleet read: never throws; a failed read is an
    /// unreadable snapshot. Null only when the device cannot be addressed at
    /// all (the bundled smartctl is missing).
    /// </summary>
    Task<SmartDeviceSnapshot?> ReadDeviceAsync(string device, string? typeHint, CancellationToken cancellationToken);
}

/// <summary>
/// <see cref="ISmartReader"/> over the bundled smartmontools smartctl
/// (ticket #5). Invocation shape, verified against smartctl 7.5 on a live
/// 6-drive machine (see ticket-5 exploration notes):
///   - enumerate with <c>--scan-open</c> (lines like "/dev/sda -d ata # ...");
///   - read each device with <c>--json=c -a &lt;device&gt;</c> (plus the
///     <c>-d</c> type hint scan-open reported, e.g. nvme behind stornvme);
///   - parse the JSON envelope; a report with no health block at all
///     (messages-only) is "unreadable" - the graceful-degradation signal;
///   - the envelope's smart_support block (available + enabled) becomes the
///     snapshot's SmartSupport state (ticket #12): a drive-level "switched
///     off" is a distinct state from a genuine read failure.
/// Read-only options only on every read path: never -t (self-tests) or -s
/// (settings) - those change device state and need admin (spec: core detection
/// never requires admin). Ticket #12's refinement adds ONE exception outside
/// this class: the switched-off notice's [Enable] button
/// (<see cref="SmartEnableLauncher"/>) runs the bundled smartctl's "-s on"
/// for one device, elevated, on the user's explicit click - and nothing else
/// in the app ever elevates or runs -s.
///
/// smartctl-nc.exe is the GUI-subsystem variant: spawning it hourly from a
/// tray app never flashes a console window. drivedb.h sits beside it (bundled
/// next to the exe) and supplies the attribute names the wear maths relies on.
/// </summary>
public sealed class SmartctlReader : ISmartReader
{
    /// <summary>Per-invocation timeout: a failing/unresponsive device must not stall the cycle.</summary>
    private static readonly TimeSpan InvocationTimeout = TimeSpan.FromSeconds(60);

    /// <summary>Pause between device reads so a row of HDDs does not all spin up at once.</summary>
    private static readonly TimeSpan StaggerBetweenDevices = TimeSpan.FromMilliseconds(250);

    public async Task<IReadOnlyList<SmartDeviceSnapshot>> ReadFleetAsync(CancellationToken cancellationToken)
    {
        string? smartctl = LocateSmartctl();
        if (smartctl is null)
        {
            // Bundled smartctl missing (broken install): no SMART data this
            // cycle, every wear line simply absent. Never fatal.
            Debug.WriteLine("[ssd-watchdog] smartctl-nc.exe not found beside the app; SMART wear unavailable.");
            return [];
        }

        var devices = await ScanOpenAsync(smartctl, cancellationToken);
        var snapshots = new List<SmartDeviceSnapshot>(devices.Count);

        foreach (var (device, typeHint) in devices)
        {
            cancellationToken.ThrowIfCancellationRequested();
            snapshots.Add(await ReadDeviceAsync(smartctl, device, typeHint, cancellationToken));

            try
            {
                await Task.Delay(StaggerBetweenDevices, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
        }

        return snapshots;
    }

    /// <summary>
    /// One targeted read of a single device (ticket #12's refinement: the
    /// post-enable re-read). Same read shape and graceful contract as the
    /// fleet read's per-device step - the type hint addresses the device
    /// exactly as scan-open reported it. Null only when the bundled smartctl
    /// is missing (nothing can be read at all).
    /// </summary>
    public async Task<SmartDeviceSnapshot?> ReadDeviceAsync(string device, string? typeHint, CancellationToken cancellationToken)
    {
        string? smartctl = LocateSmartctl();
        if (smartctl is null)
        {
            Debug.WriteLine("[ssd-watchdog] smartctl-nc.exe not found beside the app; targeted read unavailable.");
            return null;
        }

        return await ReadDeviceAsync(smartctl, device, typeHint, cancellationToken);
    }

    /// <summary>
    /// The bundled smartctl lives in a smartmontools subfolder beside the exe
    /// (drivedb.h beside it, as smartmontools requires). Null when missing.
    /// Internal so the enable launcher addresses the SAME binary (and the
    /// same folder it must run from) as the read paths.
    /// </summary>
    internal static string? LocateSmartctl()
    {
        try
        {
            string candidate = Path.Combine(AppContext.BaseDirectory, "smartmontools", "smartctl-nc.exe");
            return File.Exists(candidate) ? candidate : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private async Task<List<(string Device, string? TypeHint)>> ScanOpenAsync(string smartctl, CancellationToken cancellationToken)
    {
        var (exitCode, stdout, _) = await RunAsync(smartctl, "--scan-open", InvocationTimeout, cancellationToken);
        var devices = new List<(string, string?)>();

        foreach (var rawLine in stdout.Split('\n'))
        {
            string line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('#'))
            {
                continue;
            }

            var tokens = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length == 0 || (tokens[0][0] != '/' && tokens[0][0] != '\\'))
            {
                continue; // not a device line (warnings, "no devices", ...)
            }

            string? typeHint = null;
            if (tokens.Length >= 3 && tokens[1] == "-d")
            {
                typeHint = tokens[2];
            }

            devices.Add((tokens[0], typeHint));
        }

        if (exitCode != 0 && devices.Count == 0)
        {
            Debug.WriteLine($"[ssd-watchdog] smartctl --scan-open exit {exitCode}: no devices enumerated this cycle.");
        }

        return devices;
    }

    private async Task<SmartDeviceSnapshot> ReadDeviceAsync(string smartctl, string device, string? typeHint, CancellationToken cancellationToken)
    {
        var arguments = $"--json=c -a {device}";
        if (!string.IsNullOrEmpty(typeHint))
        {
            arguments += $" -d {typeHint}";
        }

        var (exitCode, stdout, stderr) = await RunAsync(smartctl, arguments, InvocationTimeout, cancellationToken);

        SmartDeviceSnapshot snapshot = stdout.Trim().Length == 0
            ? Unreadable(device, exitCode, stderr.Trim().Length > 0 ? stderr.Trim() : $"smartctl produced no output (exit {exitCode})")
            : ParseOrUnreadable(device, stdout, exitCode);

        // The scan-open type hint rides the snapshot (ticket #12's refinement):
        // every surface that addresses the device again - the post-enable
        // re-read, the Enable action - addresses it exactly as the fleet read
        // did. Null when scan-open reported no hint.
        return string.IsNullOrEmpty(typeHint) ? snapshot : snapshot with { TypeHint = typeHint };
    }

    /// <summary>Parse one device report, degrading an unparseable envelope to
    /// the graceful unreadable snapshot (never an exception).</summary>
    private static SmartDeviceSnapshot ParseOrUnreadable(string device, string stdout, int exitCode)
    {
        try
        {
            return ParseReport(device, stdout, exitCode);
        }
        catch (JsonException)
        {
            return Unreadable(device, exitCode, "smartctl output could not be parsed as JSON");
        }
    }

    private static SmartDeviceSnapshot Unreadable(string device, int exitCode, string reason) => new(
        DeviceName: device,
        ModelName: string.Empty,
        IsReadable: false,
        ErrorMessage: reason,
        ExitStatus: exitCode);

    /// <summary>
    /// Parse one smartctl JSON report. "Readable" means the report carries any
    /// health block (smart_status / ATA attributes / NVMe log); a messages-only
    /// envelope (permission denied, undetectable device, ...) is unreadable -
    /// the graceful-degradation path, never an exception. The smart_support
    /// block (available + enabled) is parsed into the snapshot's SmartSupport
    /// state (ticket #12) - a drive-level "switched off" is a distinct state,
    /// not a read failure. Internal for the fixture tests: the envelope
    /// contract is locked here, the live adapter is verified on real hardware.
    /// </summary>
    internal static SmartDeviceSnapshot ParseReport(string device, string json, int processExitCode)
    {
        using var document = JsonDocument.Parse(json);
        JsonElement root = document.RootElement;

        string deviceName = GetStringNested(root, "device", "name") ?? device;
        string protocolText = (GetStringNested(root, "device", "type") ?? GetStringNested(root, "device", "protocol") ?? string.Empty)
            .ToLowerInvariant();
        var protocol = protocolText switch
        {
            "nvme" => SmartDeviceProtocol.Nvme,
            "ata" or "scsi" => SmartDeviceProtocol.Ata,
            _ => SmartDeviceProtocol.Unknown,
        };

        int? exitStatus = root.TryGetProperty("smartctl", out var smartctlElement) &&
            smartctlElement.TryGetProperty("exit_status", out var exitElement) &&
            exitElement.ValueKind == JsonValueKind.Number
                ? exitElement.GetInt32()
                : processExitCode;

        bool hasHealthBlock =
            root.TryGetProperty("smart_status", out _) ||
            root.TryGetProperty("ata_smart_attributes", out _) ||
            root.TryGetProperty("nvme_smart_health_information_log", out _);

        string? errorMessage = null;
        if (!hasHealthBlock && smartctlElement.ValueKind == JsonValueKind.Object &&
            smartctlElement.TryGetProperty("messages", out var messages) &&
            messages.ValueKind == JsonValueKind.Array)
        {
            var reasons = messages.EnumerateArray()
                .Select(m => GetString(m, "string"))
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .ToList();
            errorMessage = reasons.Count > 0 ? string.Join("; ", reasons) : "no SMART data in report";
        }

        var attributes = new List<SmartAttribute>();
        if (root.TryGetProperty("ata_smart_attributes", out var ataElement) &&
            ataElement.TryGetProperty("table", out var table) &&
            table.ValueKind == JsonValueKind.Array)
        {
            foreach (var row in table.EnumerateArray())
            {
                if (!row.TryGetProperty("id", out var idElement) || idElement.ValueKind != JsonValueKind.Number)
                {
                    continue;
                }

                attributes.Add(new SmartAttribute(
                    Id: idElement.GetInt32(),
                    Name: GetString(row, "name") ?? string.Empty,
                    NormalizedValue: row.TryGetProperty("value", out var valueElement) && valueElement.ValueKind == JsonValueKind.Number
                        ? valueElement.GetInt32()
                        : 0,
                    RawValue: GetRawValue(row)));
            }
        }

        JsonElement nvmeLog = default;
        bool hasNvmeLog = root.TryGetProperty("nvme_smart_health_information_log", out nvmeLog) &&
            nvmeLog.ValueKind == JsonValueKind.Object;

        long? powerOnHours = GetLong(root, "power_on_time", "hours");
        if (powerOnHours is null && hasNvmeLog)
        {
            powerOnHours = GetLong(nvmeLog, "power_on_hours");
        }

        // smart_support (ticket #12): what the report says about SMART support
        // on the drive itself. Only what the block stated is carried - a
        // missing block or field stays Unknown, never a guess.
        SmartSupportState smartSupport = SmartSupportState.Unknown;
        if (root.TryGetProperty("smart_support", out var supportElement) &&
            supportElement.ValueKind == JsonValueKind.Object)
        {
            bool? available = GetBoolProperty(supportElement, "available");
            bool? enabled = GetBoolProperty(supportElement, "enabled");
            smartSupport = (available, enabled) switch
            {
                (false, _) => SmartSupportState.Unsupported,
                (true, true) => SmartSupportState.Enabled,
                (true, false) => SmartSupportState.Disabled,
                _ => SmartSupportState.Unknown,
            };
        }

        double? temperature = GetDouble(root, "temperature", "current");
        if (temperature is null && hasNvmeLog)
        {
            temperature = GetDouble(nvmeLog, "temperature");
        }

        int? spareAvailable = GetInt(root, "spare_available", "current_percent");
        if (spareAvailable is null && hasNvmeLog)
        {
            spareAvailable = GetInt(nvmeLog, "available_spare");
        }

        return new SmartDeviceSnapshot(
            DeviceName: deviceName,
            ModelName: GetString(root, "model_name") ?? string.Empty,
            SerialNumber: string.IsNullOrWhiteSpace(GetString(root, "serial_number"))
                ? null
                : GetString(root, "serial_number"),
            Protocol: protocol,
            IsReadable: hasHealthBlock,
            ErrorMessage: errorMessage,
            ExitStatus: exitStatus,
            SmartStatusPassed: GetBool(root, "smart_status", "passed"),
            EnduranceUsedPercent: GetInt(root, "endurance_used", "current_percent"),
            PercentageUsed: hasNvmeLog ? GetInt(nvmeLog, "percentage_used") : null,
            DataUnitsWritten: hasNvmeLog ? GetLong(nvmeLog, "data_units_written") : null,
            CapacityBytes: GetLong(root, "user_capacity", "bytes"),
            TemperatureC: temperature,
            PowerOnHours: powerOnHours,
            PowerCycleCount: GetLong(root, "power_cycle_count"),
            SpareAvailablePercent: spareAvailable,
            CriticalWarning: hasNvmeLog ? GetInt(nvmeLog, "critical_warning") : null,
            MediaErrors: hasNvmeLog ? GetLong(nvmeLog, "media_errors") : null,
            Attributes: attributes.Count > 0 ? attributes : null,
            SmartSupport: smartSupport);
    }

    /// <summary>ATA raw column: smartctl emits it as a number, or as a string when
    /// the value exceeds what JSON numbers carry safely.</summary>
    private static long GetRawValue(JsonElement row)
    {
        if (!row.TryGetProperty("raw", out var raw))
        {
            return 0;
        }

        if (raw.ValueKind == JsonValueKind.Number && raw.TryGetInt64(out var number))
        {
            return number;
        }

        // raw.value (number or string) or raw as a bare value.
        JsonElement valueElement = raw;
        if (raw.ValueKind == JsonValueKind.Object && raw.TryGetProperty("value", out var nested))
        {
            valueElement = nested;
        }

        if (valueElement.ValueKind == JsonValueKind.Number && valueElement.TryGetInt64(out var nestedNumber))
        {
            return nestedNumber;
        }

        if (valueElement.ValueKind == JsonValueKind.String &&
            long.TryParse(valueElement.GetString(), out var parsed))
        {
            return parsed;
        }

        return 0;
    }

    private static string? GetString(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object &&
        element.TryGetProperty(name, out var property) &&
        property.ValueKind == JsonValueKind.String
            ? property.GetString()
            : null;

    private static string? GetStringNested(JsonElement element, string outer, string inner) =>
        element.ValueKind == JsonValueKind.Object &&
        element.TryGetProperty(outer, out var nested)
            ? GetString(nested, inner)
            : null;

    private static bool? GetBool(JsonElement element, string outer, string inner)
    {
        if (element.ValueKind == JsonValueKind.Object &&
            element.TryGetProperty(outer, out var nested) &&
            nested.ValueKind == JsonValueKind.Object &&
            nested.TryGetProperty(inner, out var property) &&
            (property.ValueKind is JsonValueKind.True or JsonValueKind.False))
        {
            return property.GetBoolean();
        }

        return null;
    }

    /// <summary>A direct boolean property of one JSON object (the smart_support
    /// block's available/enabled fields); null when absent or not a boolean.</summary>
    private static bool? GetBoolProperty(JsonElement element, string name)
    {
        if (element.ValueKind == JsonValueKind.Object &&
            element.TryGetProperty(name, out var property) &&
            (property.ValueKind is JsonValueKind.True or JsonValueKind.False))
        {
            return property.GetBoolean();
        }

        return null;
    }

    private static int? GetInt(JsonElement element, string outer, string inner)
    {
        if (element.ValueKind == JsonValueKind.Object &&
            element.TryGetProperty(outer, out var nested) &&
            nested.ValueKind == JsonValueKind.Object &&
            nested.TryGetProperty(inner, out var property) &&
            property.ValueKind == JsonValueKind.Number &&
            property.TryGetInt32(out var value))
        {
            return value;
        }

        return null;
    }

    private static int? GetInt(JsonElement element, string name)
    {
        return element.ValueKind == JsonValueKind.Object &&
            element.TryGetProperty(name, out var property) &&
            property.ValueKind == JsonValueKind.Number &&
            property.TryGetInt32(out var value)
                ? value
                : null;
    }

    private static long? GetLong(JsonElement element, string outer, string inner)
    {
        if (element.ValueKind == JsonValueKind.Object &&
            element.TryGetProperty(outer, out var nested) &&
            nested.ValueKind == JsonValueKind.Object &&
            nested.TryGetProperty(inner, out var property) &&
            property.ValueKind == JsonValueKind.Number &&
            property.TryGetInt64(out var value))
        {
            return value;
        }

        return null;
    }

    private static long? GetLong(JsonElement element, string name)
    {
        return element.ValueKind == JsonValueKind.Object &&
            element.TryGetProperty(name, out var property) &&
            property.ValueKind == JsonValueKind.Number &&
            property.TryGetInt64(out var value)
                ? value
                : null;
    }

    private static double? GetDouble(JsonElement element, string outer, string inner)
    {
        if (element.ValueKind == JsonValueKind.Object &&
            element.TryGetProperty(outer, out var nested) &&
            nested.ValueKind == JsonValueKind.Object &&
            nested.TryGetProperty(inner, out var property) &&
            property.ValueKind == JsonValueKind.Number &&
            property.TryGetDouble(out var value))
        {
            return value;
        }

        return null;
    }

    private static double? GetDouble(JsonElement element, string name)
    {
        return element.ValueKind == JsonValueKind.Object &&
            element.TryGetProperty(name, out var property) &&
            property.ValueKind == JsonValueKind.Number &&
            property.TryGetDouble(out var value)
                ? value
                : null;
    }

    /// <summary>
    /// Run one smartctl invocation off the UI thread. The GUI-subsystem
    /// smartctl-nc.exe never shows a console window; output is captured via
    /// redirected pipes. Never throws: failures surface as a failed result
    /// (the caller degrades that device for this cycle).
    /// </summary>
    private static async Task<(int ExitCode, string StdOut, string StdErr)> RunAsync(
        string filePath,
        string arguments,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = filePath,
            Arguments = arguments,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = Path.GetDirectoryName(filePath) ?? AppContext.BaseDirectory,
        };

        using var process = new Process { StartInfo = startInfo };
        using var timeoutCts = new CancellationTokenSource(timeout);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);

        try
        {
            process.Start();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[ssd-watchdog] smartctl could not start: {ex.Message}");
            return (-1, string.Empty, ex.Message);
        }

        Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync(linked.Token);
        Task<string> stderrTask = process.StandardError.ReadToEndAsync(linked.Token);

        try
        {
            await process.WaitForExitAsync(linked.Token);
            string stdout = await stdoutTask;
            string stderr = await stderrTask;
            return (process.ExitCode, stdout, stderr);
        }
        catch (OperationCanceledException)
        {
            // Timeout (or app shutdown): kill the invocation - a hanging smartctl
            // must never stall the hourly cycle - and treat it as no data.
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }
            }
            catch (Exception)
            {
                // Kill racing with exit: harmless.
            }

            if (timeoutCts.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
            {
                Debug.WriteLine($"[ssd-watchdog] smartctl {arguments} timed out after {timeout}.");
                return (-1, string.Empty, "smartctl timed out");
            }

            throw; // app shutdown: let the caller unwind
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[ssd-watchdog] smartctl {arguments} failed: {ex.Message}");
            return (-1, string.Empty, ex.Message);
        }
    }
}