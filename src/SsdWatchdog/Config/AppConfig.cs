using SsdWatchdog.Detection;
using SsdWatchdog.Monitoring;

namespace SsdWatchdog.Config;

/// <summary>
/// The full app configuration merged from the config file (ticket #7):
/// detection thresholds, budget and allowlist, plus the monitoring cadences.
/// The built-in defaults are the spec's numbers; the plain-JSON file at
/// %LOCALAPPDATA%\SSD Watchdog\config.json externalises them (spec user
/// story 23: IT admins deploy and audit settings across machines).
/// </summary>
public sealed record AppConfig(DetectionConfig Detection, MonitoringConfig Monitoring)
{
    /// <summary>The built-in baseline (the spec's Detection-model numbers).</summary>
    public static AppConfig Defaults { get; } = new(DetectionConfig.Defaults, MonitoringConfig.Defaults);
}