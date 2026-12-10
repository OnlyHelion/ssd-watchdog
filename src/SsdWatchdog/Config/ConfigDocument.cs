using System.Diagnostics;
using System.Text.Json;
using SsdWatchdog.Detection;
using SsdWatchdog.Monitoring;
using SsdWatchdog.Persistence;

namespace SsdWatchdog.Config;

/// <summary>
/// The config file's JSON shape (ticket #7) and its mapping onto the engine's
/// POCOs. Hand-edited-file tolerance throughout: keys match case-insensitively,
/// comments and trailing commas are skipped, unknown keys are ignored
/// (forward compatibility), duplicate keys are rejected, and every value is
/// nullable - a missing or out-of-range key falls back to its built-in
/// default (with a debug log), never to a crash.
///
/// Units are human and explicit in the key names (MB/s, minutes, GB/day,
/// hours); the engine works in bytes and TimeSpans. Decimal SI everywhere:
/// 1 MB = 1,000,000 bytes, 1 GB = 1,000,000,000 bytes.
/// </summary>
internal static class ConfigDocument
{
    /// <summary>The only config version this writer produces.</summary>
    public const int CurrentVersion = 1;

    private const double Mb = 1_000_000;
    private const double Gb = 1_000_000_000;

    // ONE cached options instance per direction (options are immutable after
    // first use). Reading accepts hand-edited files; writing is indented so
    // the first-run file is human-auditable.
    private static readonly JsonSerializerOptions ReadOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        AllowDuplicateProperties = false, // duplicates in a hand-edited config are ambiguous: reject
    };

    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    /// <summary>
    /// Parses the file's JSON onto the defaults: malformed documents fall back
    /// whole (with a debug log); per-key gaps and invalid values fall back
    /// individually. Never throws.
    /// </summary>
    public static AppConfig Parse(string json)
    {
        Document? document;
        try
        {
            document = JsonSerializer.Deserialize<Document>(json, ReadOptions);
        }
        catch (JsonException ex)
        {
            Debug.WriteLine($"[ssd-watchdog] config file is malformed JSON; using defaults: {ex.Message}");
            return AppConfig.Defaults;
        }

        return document is null ? AppConfig.Defaults : Map(document);
    }

    /// <summary>
    /// The first-run file: the built-in defaults made explicit, indented, with
    /// the version marker - what an admin sees and edits.
    /// </summary>
    public static string SerializeDefaults(ViewMode viewMode = ViewMode.Simple, bool deepScanEnabled = false)
    {
        var detection = DetectionConfig.Defaults;
        var monitoring = MonitoringConfig.Defaults;
        var persistence = PersistenceConfig.Defaults;

        var document = new Document
        {
            ConfigVersion = CurrentVersion,
            Detection = new DetectionSection
            {
                IdleRateMBPerSecond = detection.IdleWriteRateThresholdBytesPerSecond / Mb,
                IdleDurationMinutes = detection.SustainedIdleWriteDuration.TotalMinutes,
                BudgetGBPerDay = detection.DailyBudgetBytes / Gb,
            },
            Monitoring = new MonitoringSection
            {
                SampleIntervalSeconds = monitoring.SampleInterval.TotalSeconds,
                InputIdleMinutes = monitoring.InputIdleThreshold.TotalMinutes,
                LullCpuIdlePercent = monitoring.LullCpuIdlePercent,
                LullDiskIdlePercent = monitoring.LullDiskIdlePercent,
                LullEnterSamples = monitoring.LullEnterSamples,
                LullExitSamples = monitoring.LullExitSamples,
                SmartSamplingMinutes = monitoring.SmartSamplingInterval.TotalMinutes,
                SmartInitialDelaySeconds = monitoring.SmartInitialSampleDelay.TotalSeconds,
                ExposureScanHours = monitoring.ExposureScanInterval.TotalHours,
                ArtifactCheckSeconds = monitoring.ArtifactCheckInterval.TotalSeconds,
                ArtifactActivityWindowSeconds = monitoring.ArtifactActivityWindow.TotalSeconds,
            },
            Persistence = new PersistenceSection
            {
                ProcessMinuteWriteFloorMB = persistence.ProcessMinuteWriteFloorBytes / Mb,
                FileWriteFloorMB = persistence.FileWriteFloorBytes / Mb,
                FileRollupTopFilesPerProcess = persistence.FileRollupTopFilesPerProcess,
                RollupFlushMinutes = persistence.RollupFlushInterval.TotalMinutes,
                RetentionCheckHours = persistence.RetentionCheckInterval.TotalHours,
                ProcessMinuteRetentionDays = persistence.ProcessMinuteRetentionDays,
                DriveDayRetentionDays = persistence.DriveDayRetentionDays,
                SmartHourlyRetentionDays = persistence.SmartHourlyRetentionDays,
                SelfFootprintRetentionDays = persistence.SelfFootprintRetentionDays,
                FileMinuteRetentionDays = persistence.FileMinuteRetentionDays,
            },
            Allowlist = detection.Allowlist
                .Select(e => new AllowlistEntryDto { Name = e.Name, Path = e.Path, Note = e.Note })
                .ToList(),
            View = new ViewSection
            {
                Mode = ViewConfig.ToFileString(viewMode),
            },
            DeepScan = new DeepScanSection
            {
                Enabled = deepScanEnabled,
            },
        };

        return JsonSerializer.Serialize(document, WriteOptions);
    }

    private static AppConfig Map(Document document)
    {
        if (document.ConfigVersion > CurrentVersion)
        {
            // A file from a newer build: unknown keys are already ignored, and
            // the known keys still apply - forward compatibility by design.
            Debug.WriteLine($"[ssd-watchdog] config version {document.ConfigVersion} is newer than this build understands ({CurrentVersion}); known keys are still applied.");
        }

        var detection = document.Detection;
        var monitoring = document.Monitoring;
        var detectionDefaults = DetectionConfig.Defaults;
        var monitoringDefaults = MonitoringConfig.Defaults;

        var detectionConfig = new DetectionConfig
        {
            IdleWriteRateThresholdBytesPerSecond = Out(
                detection?.IdleRateMBPerSecond,
                detectionDefaults.IdleWriteRateThresholdBytesPerSecond,
                v => v > 0,
                v => v * Mb,
                "detection.idleRateMBPerSecond"),

            SustainedIdleWriteDuration = Out(
                detection?.IdleDurationMinutes,
                detectionDefaults.SustainedIdleWriteDuration,
                v => v >= 1, // a sub-minute "sustained" window is noise, not signal
                TimeSpan.FromMinutes,
                "detection.idleDurationMinutes"),

            DailyBudgetBytes = Out(
                detection?.BudgetGBPerDay,
                detectionDefaults.DailyBudgetBytes,
                v => v > 0,
                v => v * Gb,
                "detection.budgetGBPerDay"),

            Allowlist = MapAllowlist(document.Allowlist),
        };

        var monitoringConfig = new MonitoringConfig
        {
            SampleInterval = Out(
                monitoring?.SampleIntervalSeconds,
                monitoringDefaults.SampleInterval,
                v => v > 0,
                TimeSpan.FromSeconds,
                "monitoring.sampleIntervalSeconds"),

            InputIdleThreshold = Out(
                monitoring?.InputIdleMinutes,
                monitoringDefaults.InputIdleThreshold,
                v => v > 0,
                TimeSpan.FromMinutes,
                "monitoring.inputIdleMinutes"),

            LullCpuIdlePercent = Out(
                monitoring?.LullCpuIdlePercent,
                monitoringDefaults.LullCpuIdlePercent,
                v => v is >= 0 and <= 100,
                v => v,
                "monitoring.lullCpuIdlePercent"),

            LullDiskIdlePercent = Out(
                monitoring?.LullDiskIdlePercent,
                monitoringDefaults.LullDiskIdlePercent,
                v => v is >= 0 and <= 100,
                v => v,
                "monitoring.lullDiskIdlePercent"),

            LullEnterSamples = Out(
                monitoring?.LullEnterSamples,
                monitoringDefaults.LullEnterSamples,
                v => v >= 1,
                v => (int)v,
                "monitoring.lullEnterSamples"),

            LullExitSamples = Out(
                monitoring?.LullExitSamples,
                monitoringDefaults.LullExitSamples,
                v => v >= 1,
                v => (int)v,
                "monitoring.lullExitSamples"),

            SmartSamplingInterval = Out(
                monitoring?.SmartSamplingMinutes,
                monitoringDefaults.SmartSamplingInterval,
                v => v > 0,
                TimeSpan.FromMinutes,
                "monitoring.smartSamplingMinutes"),

            SmartInitialSampleDelay = Out(
                monitoring?.SmartInitialDelaySeconds,
                monitoringDefaults.SmartInitialSampleDelay,
                v => v >= 0,
                TimeSpan.FromSeconds,
                "monitoring.smartInitialDelaySeconds"),

            ExposureScanInterval = Out(
                monitoring?.ExposureScanHours,
                monitoringDefaults.ExposureScanInterval,
                v => v > 0,
                TimeSpan.FromHours,
                "monitoring.exposureScanHours"),

            ArtifactCheckInterval = Out(
                monitoring?.ArtifactCheckSeconds,
                monitoringDefaults.ArtifactCheckInterval,
                v => v > 0,
                TimeSpan.FromSeconds,
                "monitoring.artifactCheckSeconds"),

            ArtifactActivityWindow = Out(
                monitoring?.ArtifactActivityWindowSeconds,
                monitoringDefaults.ArtifactActivityWindow,
                v => v > 0,
                TimeSpan.FromSeconds,
                "monitoring.artifactActivityWindowSeconds"),
        };

        var persistence = document.Persistence;
        var persistenceDefaults = PersistenceConfig.Defaults;

        var persistenceConfig = new PersistenceConfig
        {
            ProcessMinuteWriteFloorBytes = Out(
                persistence?.ProcessMinuteWriteFloorMB,
                persistenceDefaults.ProcessMinuteWriteFloorBytes,
                v => v > 0,
                v => v * Mb,
                "persistence.processMinuteWriteFloorMB"),

            FileWriteFloorBytes = Out(
                persistence?.FileWriteFloorMB,
                persistenceDefaults.FileWriteFloorBytes,
                v => v > 0,
                v => v * Mb,
                "persistence.fileWriteFloorMB"),

            FileRollupTopFilesPerProcess = Out(
                persistence?.FileRollupTopFilesPerProcess,
                persistenceDefaults.FileRollupTopFilesPerProcess,
                v => v > 0,
                v => (int)v,
                "persistence.fileRollupTopFilesPerProcess"),

            RollupFlushInterval = Out(
                persistence?.RollupFlushMinutes,
                persistenceDefaults.RollupFlushInterval,
                v => v > 0,
                TimeSpan.FromMinutes,
                "persistence.rollupFlushMinutes"),

            RetentionCheckInterval = Out(
                persistence?.RetentionCheckHours,
                persistenceDefaults.RetentionCheckInterval,
                v => v > 0,
                TimeSpan.FromHours,
                "persistence.retentionCheckHours"),

            ProcessMinuteRetentionDays = Out(
                persistence?.ProcessMinuteRetentionDays,
                persistenceDefaults.ProcessMinuteRetentionDays,
                v => v > 0,
                v => (int)v,
                "persistence.processMinuteRetentionDays"),

            DriveDayRetentionDays = Out(
                persistence?.DriveDayRetentionDays,
                persistenceDefaults.DriveDayRetentionDays,
                v => v > 0,
                v => (int)v,
                "persistence.driveDayRetentionDays"),

            SmartHourlyRetentionDays = Out(
                persistence?.SmartHourlyRetentionDays,
                persistenceDefaults.SmartHourlyRetentionDays,
                v => v > 0,
                v => (int)v,
                "persistence.smartHourlyRetentionDays"),

            SelfFootprintRetentionDays = Out(
                persistence?.SelfFootprintRetentionDays,
                persistenceDefaults.SelfFootprintRetentionDays,
                v => v > 0,
                v => (int)v,
                "persistence.selfFootprintRetentionDays"),

            FileMinuteRetentionDays = Out(
                persistence?.FileMinuteRetentionDays,
                persistenceDefaults.FileMinuteRetentionDays,
                v => v > 0,
                v => (int)v,
                "persistence.fileMinuteRetentionDays"),
        };

        return new AppConfig(detectionConfig, monitoringConfig, persistenceConfig, MapView(document.View), MapDeepScan(document.DeepScan));
    }

    /// <summary>
    /// The deep-scan section (ticket #24): additive like every other section -
    /// a missing section or key keeps the default (off; Deep scan is opt-in).
    /// A bool knob needs no range fallback: the value is the value.
    /// </summary>
    private static DeepScanConfig MapDeepScan(DeepScanSection? section) =>
        new(section?.Enabled ?? DeepScanConfig.Defaults.Enabled);

    /// <summary>
    /// The view section (ticket #8): additive like every other section -
    /// missing section or key keeps the default (Simple); an unknown mode
    /// value falls back with a debug log, never to a crash.
    /// </summary>
    private static ViewConfig MapView(ViewSection? section)
    {
        if (section?.Mode is not { } mode)
        {
            return ViewConfig.Defaults;
        }

        if (ViewConfig.ParseFileString(mode) is { } parsed)
        {
            return new ViewConfig(parsed);
        }

        Debug.WriteLine($"[ssd-watchdog] config 'view.mode' = '{mode}' is not a known view; using the default.");
        return ViewConfig.Defaults;
    }

    private static IReadOnlyList<AllowlistEntry> MapAllowlist(List<AllowlistEntryDto>? entries)
    {
        if (entries is null)
        {
            return DetectionConfig.Defaults.Allowlist;
        }

        var mapped = new List<AllowlistEntry>(entries.Count);
        foreach (var entry in entries)
        {
            if (string.IsNullOrWhiteSpace(entry.Name))
            {
                Debug.WriteLine("[ssd-watchdog] allowlist entry skipped (no name).");
                continue;
            }

            mapped.Add(new AllowlistEntry(
                entry.Name.Trim(),
                string.IsNullOrWhiteSpace(entry.Path) ? null : entry.Path.Trim(),
                string.IsNullOrWhiteSpace(entry.Note) ? null : entry.Note.Trim()));
        }

        return mapped;
    }

    /// <summary>
    /// Per-key fallback: a missing value keeps the default silently; an
    /// invalid one falls back WITH a debug log (the admin should know their
    /// value was rejected).
    /// </summary>
    private static T Out<T>(
        double? fileValue,
        T defaultValue,
        Func<double, bool> isValid,
        Func<double, T> convert,
        string key)
    {
        if (fileValue is null)
        {
            return defaultValue;
        }

        if (!isValid(fileValue.Value))
        {
            Debug.WriteLine($"[ssd-watchdog] config '{key}' = {fileValue.Value} is out of range; using the default.");
            return defaultValue;
        }

        return convert(fileValue.Value);
    }

    // ---------- the file's shape (all values nullable: missing == default) ----------

    private sealed class Document
    {
        public int ConfigVersion { get; init; } = CurrentVersion;

        public DetectionSection? Detection { get; init; }

        public MonitoringSection? Monitoring { get; init; }

        public PersistenceSection? Persistence { get; init; }

        public List<AllowlistEntryDto>? Allowlist { get; init; }

        public ViewSection? View { get; init; }

        public DeepScanSection? DeepScan { get; init; }
    }

    /// <summary>The view-mode knob (ticket #8): which tier the window reopens in.</summary>
    private sealed class ViewSection
    {
        public string? Mode { get; init; }
    }

    /// <summary>The deep-scan knob (ticket #24): the opt-in enable state.</summary>
    private sealed class DeepScanSection
    {
        public bool? Enabled { get; init; }
    }

    private sealed class DetectionSection
    {
        public double? IdleRateMBPerSecond { get; init; }

        public double? IdleDurationMinutes { get; init; }

        public double? BudgetGBPerDay { get; init; }
    }

    private sealed class MonitoringSection
    {
        public double? SampleIntervalSeconds { get; init; }

        public double? InputIdleMinutes { get; init; }

        public double? LullCpuIdlePercent { get; init; }

        public double? LullDiskIdlePercent { get; init; }

        public int? LullEnterSamples { get; init; }

        public int? LullExitSamples { get; init; }

        public double? SmartSamplingMinutes { get; init; }

        public double? SmartInitialDelaySeconds { get; init; }

        public double? ExposureScanHours { get; init; }

        public double? ArtifactCheckSeconds { get; init; }

        public double? ArtifactActivityWindowSeconds { get; init; }
    }

    private sealed class AllowlistEntryDto
    {
        public string? Name { get; init; }

        public string? Path { get; init; }

        public string? Note { get; init; }
    }

    /// <summary>The persistence settings (ticket #6, extended by ticket #23's
    /// Deep-scan knobs): recording floor, flush cadence, and the retention
    /// windows. Human units, like the rest of the file; missing keys keep the
    /// built-in defaults.</summary>
    private sealed class PersistenceSection
    {
        public double? ProcessMinuteWriteFloorMB { get; init; }

        public double? FileWriteFloorMB { get; init; }

        public int? FileRollupTopFilesPerProcess { get; init; }

        public double? RollupFlushMinutes { get; init; }

        public double? RetentionCheckHours { get; init; }

        public int? ProcessMinuteRetentionDays { get; init; }

        public int? DriveDayRetentionDays { get; init; }

        public int? SmartHourlyRetentionDays { get; init; }

        public int? SelfFootprintRetentionDays { get; init; }

        public int? FileMinuteRetentionDays { get; init; }
    }
}