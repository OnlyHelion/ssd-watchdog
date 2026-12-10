using SsdWatchdog.Detection;
using SsdWatchdog.Monitoring;
using SsdWatchdog.Persistence;

namespace SsdWatchdog.Config;

/// <summary>
/// The full app configuration merged from the config file (ticket #7):
/// detection thresholds, budget and allowlist, the monitoring cadences, the
/// persistence settings (ticket #6: recording floor, flush cadence,
/// retention windows), and the view mode (ticket #8: the Simple/Advanced
/// choice). The built-in defaults are the spec's numbers; the plain-JSON file
/// at %LOCALAPPDATA%\SSD Watchdog\config.json externalises them (spec user
/// story 23: IT admins deploy and audit settings across machines).
/// </summary>
public sealed record AppConfig(
    DetectionConfig Detection,
    MonitoringConfig Monitoring,
    PersistenceConfig Persistence,
    ViewConfig View,
    DeepScanConfig DeepScan)
{
    /// <summary>The built-in baseline (the spec's Detection-model numbers).</summary>
    public static AppConfig Defaults { get; } =
        new(DetectionConfig.Defaults, MonitoringConfig.Defaults, PersistenceConfig.Defaults, ViewConfig.Defaults, DeepScanConfig.Defaults);
}