using SsdWatchdog.Config;
using SsdWatchdog.Detection;

namespace SsdWatchdog.Tests.Config;

/// <summary>
/// The plain-JSON config file (ticket #7, spec user story 23): an IT admin
/// can deploy and audit it. Written-if-missing on first run with the default
/// numbers made explicit; keys case-insensitive; comments and trailing commas
/// tolerated (hand-edited files); missing keys keep defaults; invalid values
/// fall back per field; a malformed file falls back to defaults whole and is
/// never overwritten - the tray app must not crash over config.
/// </summary>
public class ConfigFileTests : IDisposable
{
    private readonly string _dir =
        System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ssd-watchdog-config-tests-" + Guid.NewGuid().ToString("N"));

    private string ConfigPath => System.IO.Path.Combine(_dir, "config.json");

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (IOException)
        {
            // Best effort cleanup.
        }
    }

    private void WriteConfig(string json)
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(ConfigPath, json);
    }

    // ---------- first run ----------

    [Fact]
    public void FirstRunWritesTheDefaultFileAndLoadsTheDefaults()
    {
        Assert.False(File.Exists(ConfigPath));

        var config = ConfigFile.Load(ConfigPath);

        // The file now exists, with the spec's numbers made explicit.
        Assert.True(File.Exists(ConfigPath));
        string json = File.ReadAllText(ConfigPath);
        Assert.Contains("\"configVersion\": 1", json);
        Assert.Contains("\"idleRateMBPerSecond\": 1", json);
        Assert.Contains("\"idleDurationMinutes\": 10", json);
        Assert.Contains("\"budgetGBPerDay\": 100", json);
        // DELIBERATE UPDATE (code-review finding 3): the default now seeds one
        // conservative entry - System (pagefile / hibernation file / crash
        // dumps) - so the first-run file shows it instead of an empty list.
        Assert.Contains("\"name\": \"System\"", json);

        // And the loaded values are the built-in defaults.
        Assert.Equal(1_000_000, config.Detection.IdleWriteRateThresholdBytesPerSecond);
        Assert.Equal(TimeSpan.FromMinutes(10), config.Detection.SustainedIdleWriteDuration);
        Assert.Equal(100_000_000_000, config.Detection.DailyBudgetBytes);
        var seeded = Assert.Single(config.Detection.Allowlist);
        Assert.Equal("System", seeded.Name);
        Assert.Equal(TimeSpan.FromSeconds(10), config.Monitoring.SampleInterval);

        // Loading again reads the same file back (idempotent, no rewrite drift).
        var again = ConfigFile.Load(ConfigPath);
        Assert.Equal(config.Detection.IdleWriteRateThresholdBytesPerSecond, again.Detection.IdleWriteRateThresholdBytesPerSecond);
    }

    [Fact]
    public void TheWrittenFileIsIndentedAndHumanAuditable()
    {
        ConfigFile.Load(ConfigPath);

        string json = File.ReadAllText(ConfigPath);
        Assert.Contains(Environment.NewLine, json); // indented, not one line
        Assert.Contains("\n  ", json);               // two-space indent per level
    }

    // ---------- merging onto defaults ----------

    [Fact]
    public void MissingKeysKeepTheDefaults()
    {
        WriteConfig("""
        { "detection": { "idleRateMBPerSecond": 2 } }
        """);

        var config = ConfigFile.Load(ConfigPath);

        Assert.Equal(2_000_000, config.Detection.IdleWriteRateThresholdBytesPerSecond);
        Assert.Equal(TimeSpan.FromMinutes(10), config.Detection.SustainedIdleWriteDuration); // default
        Assert.Equal(100_000_000_000, config.Detection.DailyBudgetBytes);                    // default
        Assert.Equal(TimeSpan.FromSeconds(10), config.Monitoring.SampleInterval);            // default
    }

    [Fact]
    public void HumanUnitsConvertToTheEnginesBytesAndTimeSpans()
    {
        WriteConfig("""
        {
          "detection": { "idleRateMBPerSecond": 1.5, "idleDurationMinutes": 30, "budgetGBPerDay": 250 },
          "monitoring": { "smartSamplingMinutes": 30, "exposureScanHours": 12 }
        }
        """);

        var config = ConfigFile.Load(ConfigPath);

        Assert.Equal(1_500_000, config.Detection.IdleWriteRateThresholdBytesPerSecond);
        Assert.Equal(TimeSpan.FromMinutes(30), config.Detection.SustainedIdleWriteDuration);
        Assert.Equal(250_000_000_000, config.Detection.DailyBudgetBytes);
        Assert.Equal(TimeSpan.FromMinutes(30), config.Monitoring.SmartSamplingInterval);
        Assert.Equal(TimeSpan.FromHours(12), config.Monitoring.ExposureScanInterval);
    }

    [Fact]
    public void PropertyNamesAreCaseInsensitive()
    {
        WriteConfig("""
        {
          "Detection": { "IDLERATEMBPERSECOND": 3 },
          "AllowList": [ { "Name": "chrome", "Note": "browser" } ]
        }
        """);

        var config = ConfigFile.Load(ConfigPath);

        Assert.Equal(3_000_000, config.Detection.IdleWriteRateThresholdBytesPerSecond);
        var entry = Assert.Single(config.Detection.Allowlist);
        Assert.Equal("chrome", entry.Name);
        Assert.Equal("browser", entry.Note);
    }

    [Fact]
    public void CommentsAndTrailingCommasAreTolerated()
    {
        WriteConfig("""
        {
          // tuned for the backup server
          "detection": {
            "budgetGBPerDay": 50,
          },
        }
        """);

        var config = ConfigFile.Load(ConfigPath);

        Assert.Equal(50_000_000_000, config.Detection.DailyBudgetBytes);
    }

    [Fact]
    public void AllowlistEntriesParseAndNamelessOnesAreSkipped()
    {
        WriteConfig("""
        {
          "allowlist": [
            { "name": "System", "note": "pagefile / hibernation file" },
            { "name": "atieclxx", "path": "C:\\Windows\\System32\\atieclxx.exe" },
            { "name": "   ", "note": "no name: skipped" }
          ]
        }
        """);

        var config = ConfigFile.Load(ConfigPath);

        Assert.Equal(2, config.Detection.Allowlist.Count);
        Assert.Equal("System", config.Detection.Allowlist[0].Name);
        Assert.Equal("pagefile / hibernation file", config.Detection.Allowlist[0].Note);
        Assert.Equal(@"C:\Windows\System32\atieclxx.exe", config.Detection.Allowlist[1].Path);
    }

    // ---------- degradation ----------

    [Fact]
    public void MalformedFileFallsBackToDefaultsAndIsNotOverwritten()
    {
        WriteConfig("{ this is not json");

        var config = ConfigFile.Load(ConfigPath);

        Assert.Equal(1_000_000, config.Detection.IdleWriteRateThresholdBytesPerSecond);
        Assert.Equal("{ this is not json", File.ReadAllText(ConfigPath)); // the admin's file stays theirs
    }

    [Fact]
    public void OutOfRangeValuesFallBackPerField()
    {
        WriteConfig("""
        {
          "detection": { "idleRateMBPerSecond": 0, "budgetGBPerDay": -5, "idleDurationMinutes": 0 },
          "monitoring": { "lullCpuIdlePercent": 150, "sampleIntervalSeconds": -1 }
        }
        """);

        var config = ConfigFile.Load(ConfigPath);

        // Each bad key falls back to its own default; good keys still apply.
        Assert.Equal(1_000_000, config.Detection.IdleWriteRateThresholdBytesPerSecond);
        Assert.Equal(100_000_000_000, config.Detection.DailyBudgetBytes);
        Assert.Equal(TimeSpan.FromMinutes(10), config.Detection.SustainedIdleWriteDuration);
        Assert.Equal(90, config.Monitoring.LullCpuIdlePercent);
        Assert.Equal(TimeSpan.FromSeconds(10), config.Monitoring.SampleInterval);
    }

    [Fact]
    public void ABlockedConfigPathStillYieldsDefaults()
    {
        // config.json cannot be written (a directory stands in its place):
        // Load must degrade to defaults, never crash the tray app.
        Directory.CreateDirectory(ConfigPath);

        var config = ConfigFile.Load(ConfigPath);

        Assert.Equal(1_000_000, config.Detection.IdleWriteRateThresholdBytesPerSecond);
    }

    [Fact]
    public void AHigherConfigVersionStillMergesTheKnownKeys()
    {
        // Forward compatibility: a file from a newer build keeps its known
        // keys applied (unknown keys are ignored by the serializer).
        WriteConfig("""
        { "configVersion": 2, "detection": { "idleRateMBPerSecond": 4 }, "futureSection": { "x": 1 } }
        """);

        var config = ConfigFile.Load(ConfigPath);

        Assert.Equal(4_000_000, config.Detection.IdleWriteRateThresholdBytesPerSecond);
    }

    // ---------- persistence section (ticket #6) ----------

    [Fact]
    public void PersistenceDefaultsAreMadeExplicitOnFirstRun()
    {
        ConfigFile.Load(ConfigPath);

        // The admin sees the recording floor + retention windows explicitly.
        string json = File.ReadAllText(ConfigPath);
        Assert.Contains("\"processMinuteWriteFloorMB\": 1", json);
        Assert.Contains("\"rollupFlushMinutes\": 10", json);
        Assert.Contains("\"processMinuteRetentionDays\": 90", json);
        Assert.Contains("\"driveDayRetentionDays\": 730", json);
        Assert.Contains("\"smartHourlyRetentionDays\": 365", json);

        // Ticket #23's Deep-scan knobs are explicit too.
        Assert.Contains("\"fileWriteFloorMB\": 1", json);
        Assert.Contains("\"fileRollupTopFilesPerProcess\": 200", json);
        Assert.Contains("\"fileMinuteRetentionDays\": 14", json);

        var config = ConfigFile.Load(ConfigPath);
        Assert.Equal(1_000_000, config.Persistence.ProcessMinuteWriteFloorBytes);
        Assert.Equal(TimeSpan.FromMinutes(10), config.Persistence.RollupFlushInterval);
        Assert.Equal(TimeSpan.FromHours(1), config.Persistence.RetentionCheckInterval);
        Assert.Equal(90, config.Persistence.ProcessMinuteRetentionDays);
        Assert.Equal(730, config.Persistence.DriveDayRetentionDays);
        Assert.Equal(365, config.Persistence.SmartHourlyRetentionDays);
        Assert.Equal(730, config.Persistence.SelfFootprintRetentionDays);
        Assert.Equal(1_000_000, config.Persistence.FileWriteFloorBytes);
        Assert.Equal(200, config.Persistence.FileRollupTopFilesPerProcess);
        Assert.Equal(14, config.Persistence.FileMinuteRetentionDays);
    }

    [Fact]
    public void PersistenceKeysMergeOntoDefaultsAndConvertUnits()
    {
        WriteConfig("""
        {
          "persistence": {
            "processMinuteWriteFloorMB": 2.5,
            "rollupFlushMinutes": 5,
            "driveDayRetentionDays": 30,
            "fileWriteFloorMB": 2,
            "fileRollupTopFilesPerProcess": 50,
            "fileMinuteRetentionDays": 7
          }
        }
        """);

        var config = ConfigFile.Load(ConfigPath);

        Assert.Equal(2_500_000, config.Persistence.ProcessMinuteWriteFloorBytes);
        Assert.Equal(TimeSpan.FromMinutes(5), config.Persistence.RollupFlushInterval);
        Assert.Equal(30, config.Persistence.DriveDayRetentionDays);
        Assert.Equal(2_000_000, config.Persistence.FileWriteFloorBytes);
        Assert.Equal(50, config.Persistence.FileRollupTopFilesPerProcess);
        Assert.Equal(7, config.Persistence.FileMinuteRetentionDays);

        // Missing keys keep the built-in defaults.
        Assert.Equal(TimeSpan.FromHours(1), config.Persistence.RetentionCheckInterval);
        Assert.Equal(90, config.Persistence.ProcessMinuteRetentionDays);
        Assert.Equal(365, config.Persistence.SmartHourlyRetentionDays);
    }

    [Fact]
    public void PersistenceOutOfRangeValuesFallBackPerField()
    {
        WriteConfig("""
        {
          "persistence": { "processMinuteWriteFloorMB": 0, "rollupFlushMinutes": -1, "driveDayRetentionDays": 0, "fileWriteFloorMB": 0, "fileRollupTopFilesPerProcess": -5, "fileMinuteRetentionDays": 0 }
        }
        """);

        var config = ConfigFile.Load(ConfigPath);

        // Each bad key falls back to its own default; the section still loads.
        Assert.Equal(1_000_000, config.Persistence.ProcessMinuteWriteFloorBytes);
        Assert.Equal(TimeSpan.FromMinutes(10), config.Persistence.RollupFlushInterval);
        Assert.Equal(730, config.Persistence.DriveDayRetentionDays);
        Assert.Equal(1_000_000, config.Persistence.FileWriteFloorBytes);
        Assert.Equal(200, config.Persistence.FileRollupTopFilesPerProcess);
        Assert.Equal(14, config.Persistence.FileMinuteRetentionDays);
    }

    // ---------- view section (ticket #8: the Simple/Advanced choice survives restarts) ----------

    [Fact]
    public void ViewDefaultsAreMadeExplicitOnFirstRun()
    {
        ConfigFile.Load(ConfigPath);

        // The admin sees the view-mode knob explicitly, like every other default.
        string json = File.ReadAllText(ConfigPath);
        Assert.Contains("\"view\"", json);
        Assert.Contains("\"mode\": \"simple\"", json);

        Assert.Equal(ViewMode.Simple, ConfigFile.Load(ConfigPath).View.Mode);
    }

    [Fact]
    public void ViewModeLoadsFromTheFile()
    {
        WriteConfig("""
        {
          "view": { "mode": "advanced" }
        }
        """);

        Assert.Equal(ViewMode.Advanced, ConfigFile.Load(ConfigPath).View.Mode);
    }

    [Fact]
    public void MissingOrInvalidViewModeFallsBackToSimple()
    {
        // Missing section: the default wins.
        WriteConfig("""
        {
          "detection": { "idleRateMBPerSecond": 2 }
        }
        """);
        Assert.Equal(ViewMode.Simple, ConfigFile.Load(ConfigPath).View.Mode);

        // Invalid value: the default wins, the rest of the file still applies.
        WriteConfig("""
        {
          "view": { "mode": "banana" },
          "detection": { "idleRateMBPerSecond": 2 }
        }
        """);
        var config = ConfigFile.Load(ConfigPath);
        Assert.Equal(ViewMode.Simple, config.View.Mode);
        Assert.Equal(2_000_000, config.Detection.IdleWriteRateThresholdBytesPerSecond);
    }

    [Fact]
    public void ViewModeIsCaseInsensitive()
    {
        WriteConfig("""
        {
          "view": { "mode": "Advanced" }
        }
        """);

        Assert.Equal(ViewMode.Advanced, ConfigFile.Load(ConfigPath).View.Mode);
    }

    [Fact]
    public void SaveViewModePatchesTheFileAdditivelyAndSurvivesRestart()
    {
        // A hand-edited file: non-default values, an unknown (future) key, comments.
        WriteConfig("""
        {
          // the admin's tuned threshold
          "detection": { "idleRateMBPerSecond": 2 },
          "someFutureKey": { "enabled": true },
          "view": { "mode": "simple" }
        }
        """);

        Assert.True(ConfigFile.SaveViewMode(ViewMode.Advanced, ConfigPath));

        // The choice round-trips through the file...
        Assert.Equal(ViewMode.Advanced, ConfigFile.Load(ConfigPath).View.Mode);

        // ...and every other section/key survived the patch (additive only).
        string json = File.ReadAllText(ConfigPath);
        Assert.Contains("\"idleRateMBPerSecond\": 2", json);
        Assert.Contains("\"enabled\": true", json);
        Assert.Equal(2_000_000, ConfigFile.Load(ConfigPath).Detection.IdleWriteRateThresholdBytesPerSecond);

        // Switching back works too.
        Assert.True(ConfigFile.SaveViewMode(ViewMode.Simple, ConfigPath));
        Assert.Equal(ViewMode.Simple, ConfigFile.Load(ConfigPath).View.Mode);
    }

    [Fact]
    public void SaveViewModeOnFirstRunWritesTheFileWithTheMode()
    {
        Assert.False(File.Exists(ConfigPath));

        Assert.True(ConfigFile.SaveViewMode(ViewMode.Advanced, ConfigPath));

        Assert.Equal(ViewMode.Advanced, ConfigFile.Load(ConfigPath).View.Mode);
    }

    [Fact]
    public void SaveViewModeNeverOverwritesAMalformedFile()
    {
        // The broken file stays the admin's to fix (the file's standing rule);
        // the save degrades to "not persisted" instead.
        WriteConfig("{ this is not json");
        string before = File.ReadAllText(ConfigPath);

        Assert.False(ConfigFile.SaveViewMode(ViewMode.Advanced, ConfigPath));

        Assert.Equal(before, File.ReadAllText(ConfigPath));
        Assert.Equal(ViewMode.Simple, ConfigFile.Load(ConfigPath).View.Mode); // defaults still load
    }

    // ---------- deep scan section (ticket #24: the opt-in enable state) ----------

    [Fact]
    public void DeepScanDefaultsToOffAndIsMadeExplicitOnFirstRun()
    {
        // Deep scan is opt-in (spec: "off until enabled"): the default is off,
        // and the admin sees the knob explicitly like every other default.
        ConfigFile.Load(ConfigPath);

        string json = File.ReadAllText(ConfigPath);
        Assert.Contains("\"deepScan\"", json);
        Assert.Contains("\"enabled\": false", json);

        Assert.False(ConfigFile.Load(ConfigPath).DeepScan.Enabled);
    }

    [Fact]
    public void MissingDeepScanSectionKeepsTheDefault()
    {
        // Additive like every other section: no deepScan key -> off.
        WriteConfig("""
        { "detection": { "idleRateMBPerSecond": 2 } }
        """);

        Assert.False(ConfigFile.Load(ConfigPath).DeepScan.Enabled);
    }

    [Fact]
    public void DeepScanEnabledLoadsFromTheFile()
    {
        WriteConfig("""
        { "deepScan": { "enabled": true } }
        """);

        Assert.True(ConfigFile.Load(ConfigPath).DeepScan.Enabled);
    }

    [Fact]
    public void SaveDeepScanEnabledPatchesTheFileAdditivelyAndSurvivesRestart()
    {
        // A hand-edited file: non-default values, an unknown (future) key, comments.
        WriteConfig("""
        {
          // the admin's tuned threshold
          "detection": { "idleRateMBPerSecond": 2 },
          "someFutureKey": { "enabled": true },
          "view": { "mode": "simple" }
        }
        """);

        // Enable: the app writes the opt-in state (the Enable flow's persist).
        Assert.True(ConfigFile.SaveDeepScanEnabled(true, ConfigPath));

        // ...the choice round-trips through the file...
        Assert.True(ConfigFile.Load(ConfigPath).DeepScan.Enabled);

        // ...and every other section/key survived the patch (additive only).
        string json = File.ReadAllText(ConfigPath);
        Assert.Contains("\"idleRateMBPerSecond\": 2", json);
        Assert.Contains("\"mode\": \"simple\"", json);
        Assert.Equal(2_000_000, ConfigFile.Load(ConfigPath).Detection.IdleWriteRateThresholdBytesPerSecond);

        // Disable: switching back off works too.
        Assert.True(ConfigFile.SaveDeepScanEnabled(false, ConfigPath));
        Assert.False(ConfigFile.Load(ConfigPath).DeepScan.Enabled);
    }

    [Fact]
    public void SaveDeepScanEnabledOnFirstRunWritesTheFileWithTheState()
    {
        Assert.False(File.Exists(ConfigPath));

        Assert.True(ConfigFile.SaveDeepScanEnabled(true, ConfigPath));

        Assert.True(ConfigFile.Load(ConfigPath).DeepScan.Enabled);
    }

    [Fact]
    public void SaveDeepScanEnabledNeverOverwritesAMalformedFile()
    {
        // The broken file stays the admin's to fix (the file's standing rule);
        // the save degrades to "not persisted" instead.
        WriteConfig("{ this is not json");
        string before = File.ReadAllText(ConfigPath);

        Assert.False(ConfigFile.SaveDeepScanEnabled(true, ConfigPath));

        Assert.Equal(before, File.ReadAllText(ConfigPath));
        Assert.False(ConfigFile.Load(ConfigPath).DeepScan.Enabled); // defaults still load
    }
}