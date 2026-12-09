using System.Diagnostics;
using System.IO;
using System.Management;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using NuGet.Versioning;
using SsdWatchdog.Detection;

namespace SsdWatchdog.Monitoring;

/// <summary>
/// Reports installed software versions for the Exposure scan (ticket #4).
/// </summary>
public interface IInstalledVersionScanner
{
    /// <summary>The latest completed scan; empty until the first scan finishes.</summary>
    IReadOnlyList<InstalledVersion> LatestScan { get; }

    /// <summary>
    /// Starts a background scan when one is due (first run, then every
    /// interval). Never blocks the caller and never throws.
    /// </summary>
    void ScanWhenDue(DateTimeOffset now);
}

/// <summary>
/// Non-admin installed-version detection (ticket #4 exploration notes, Area 1).
/// Thin adapter: no test surface in v1 (spec: Testing Decisions) - its output
/// is verified through the engine's scripted observations and by hand.
///
/// Sources, all read-only and non-admin:
///   1. Uninstall registry keys (HKLM 64/32-bit + HKCU): DisplayName +
///      DisplayVersion - the authoritative marketing versions (e.g. NVIDIA
///      "621.14", AMD "AMD Software" package version).
///   2. Display-adapter class registry key: DriverDesc + DriverVersion (WDM).
///   3. WMI Win32_VideoController: GPU name + WDM driver version (supplements
///      and cross-checks source 2; slow, so it runs in the background).
///   4. Chrome/Edge extension manifests under %LOCALAPPDATA%: extensions do
///      not appear in Add/Remove Programs, so their versions come from the
///      installed manifest.json (latest of several version folders).
///
/// NVIDIA WDM -> marketing conversion: WMI/class-key/file versions carry the
/// WDM string (e.g. "32.0.16.2114"); the marketing version follows the
/// community-standard rule - strip dots, take the last five digits, put a
/// decimal after the third ("62114" -> "621.14"). Applied to NVIDIA devices
/// only, and only to four-segment numeric strings; anything else passes
/// through unchanged. Every source degrades gracefully: a missing key or an
/// unavailable WMI service yields no entries, never an exception.
/// </summary>
public sealed class InstalledVersionScanner : IInstalledVersionScanner
{
    private const string DisplayClassKeyPath =
        @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}";

    private static readonly string[] BrowserUserDataRoots =
    [
        @"Google\Chrome\User Data",
        @"Microsoft\Edge\User Data",
    ];

    private readonly TimeSpan _scanInterval;
    private readonly object _gate = new();
    private IReadOnlyList<InstalledVersion> _latest = [];
    private bool _scanAttempted;
    private DateTimeOffset _lastScanStartedAt = DateTimeOffset.MinValue;
    private int _scanInFlight;

    public InstalledVersionScanner(MonitoringConfig config)
    {
        _scanInterval = config.ExposureScanInterval;
    }

    public IReadOnlyList<InstalledVersion> LatestScan
    {
        get { lock (_gate) { return _latest; } }
    }

    public void ScanWhenDue(DateTimeOffset now)
    {
        // One scan at a time; skip ticks while one is running.
        if (Interlocked.CompareExchange(ref _scanInFlight, 1, 0) != 0)
        {
            return;
        }

        bool due;
        lock (_gate)
        {
            // One attempt per interval - even an empty or failed attempt
            // counts, so a machine with nothing to report is not re-scanned
            // every tick.
            due = !(_scanAttempted && now - _lastScanStartedAt < _scanInterval);
            if (due)
            {
                _scanAttempted = true;
                _lastScanStartedAt = now;
            }
        }

        if (!due)
        {
            Interlocked.Exchange(ref _scanInFlight, 0);
            return;
        }

        Task.Run(() =>
        {
            try
            {
                var scan = Scan();
                lock (_gate) { _latest = scan; }
                Debug.WriteLine($"[ssd-watchdog] exposure scan completed: {scan.Count} installed versions.");
            }
            catch (Exception ex)
            {
                // A failed scan is invisible to the user (no exposure data
                // until the next one); the watchdog keeps working.
                Debug.WriteLine($"[ssd-watchdog] exposure scan failed: {ex.Message}");
            }
            finally
            {
                Interlocked.Exchange(ref _scanInFlight, 0);
            }
        });
    }

    private static IReadOnlyList<InstalledVersion> Scan()
    {
        var results = new List<InstalledVersion>();
        results.AddRange(ScanUninstallKeys());
        results.AddRange(ScanDisplayClassDrivers());
        results.AddRange(ScanVideoControllers());
        results.AddRange(ScanBrowserExtensions());
        return Dedupe(results);
    }

    // ---------- source 1: uninstall registry keys ----------

    private static IReadOnlyList<InstalledVersion> ScanUninstallKeys()
    {
        var results = new List<InstalledVersion>();
        AddUninstallRoot(results, RegistryHive.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");
        AddUninstallRoot(results, RegistryHive.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall");
        AddUninstallRoot(results, RegistryHive.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");
        return results;
    }

    private static void AddUninstallRoot(List<InstalledVersion> results, RegistryHive hive, string rootPath)
    {
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(hive, RegistryView.Default);
            using var root = baseKey.OpenSubKey(rootPath);
            if (root is null)
            {
                return;
            }

            foreach (var subKeyName in root.GetSubKeyNames())
            {
                try
                {
                    using var subKey = root.OpenSubKey(subKeyName);
                    var displayName = subKey?.GetValue("DisplayName") as string;
                    var displayVersion = subKey?.GetValue("DisplayVersion") as string;
                    if (!string.IsNullOrWhiteSpace(displayName) && !string.IsNullOrWhiteSpace(displayVersion))
                    {
                        results.Add(new InstalledVersion(displayName.Trim(), displayVersion.Trim()));
                    }
                }
                catch (Exception)
                {
                    // Unreadable subkey: skip it, keep the rest.
                }
            }
        }
        catch (Exception)
        {
            // Hive/path unavailable: this source contributes nothing.
        }
    }

    // ---------- source 2: display-adapter class registry key ----------

    private static IReadOnlyList<InstalledVersion> ScanDisplayClassDrivers()
    {
        var results = new List<InstalledVersion>();
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Default);
            using var classKey = baseKey.OpenSubKey(DisplayClassKeyPath);
            if (classKey is null)
            {
                return results;
            }

            foreach (var subKeyName in classKey.GetSubKeyNames())
            {
                if (!subKeyName.StartsWith('0'))
                {
                    continue; // device subkeys are 0000, 0001, ...
                }

                try
                {
                    using var subKey = classKey.OpenSubKey(subKeyName);
                    var description = subKey?.GetValue("DriverDesc") as string;
                    var driverVersion = subKey?.GetValue("DriverVersion") as string;
                    if (!string.IsNullOrWhiteSpace(description) && !string.IsNullOrWhiteSpace(driverVersion))
                    {
                        results.Add(new InstalledVersion(
                            description.Trim(),
                            NormalizeDriverVersion(description, driverVersion.Trim())));
                    }
                }
                catch (Exception)
                {
                    // Unreadable device key: skip it.
                }
            }
        }
        catch (Exception)
        {
            // No display class key: this source contributes nothing.
        }

        return results;
    }

    // ---------- source 3: WMI Win32_VideoController ----------

    private static IReadOnlyList<InstalledVersion> ScanVideoControllers()
    {
        var results = new List<InstalledVersion>();
        try
        {
            using var searcher = new ManagementObjectSearcher("SELECT Name, DriverVersion FROM Win32_VideoController");
            using var collection = searcher.Get();
            foreach (ManagementObject item in collection)
            {
                using (item)
                {
                    var name = item["Name"] as string;
                    var driverVersion = item["DriverVersion"] as string;
                    if (!string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(driverVersion))
                    {
                        results.Add(new InstalledVersion(
                            name.Trim(),
                            NormalizeDriverVersion(name, driverVersion.Trim())));
                    }
                }
            }
        }
        catch (Exception)
        {
            // WMI unavailable: the registry sources already cover GPUs.
        }

        return results;
    }

    // ---------- source 4: Chrome/Edge extension manifests ----------

    private static IReadOnlyList<InstalledVersion> ScanBrowserExtensions()
    {
        var results = new List<InstalledVersion>();

        foreach (var relativeRoot in BrowserUserDataRoots)
        {
            var userData = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                relativeRoot);

            string[] profileDirs;
            try
            {
                if (!Directory.Exists(userData))
                {
                    continue; // browser not installed: graceful, no error.
                }

                profileDirs = Directory.GetDirectories(userData);
            }
            catch (Exception)
            {
                continue;
            }

            foreach (var profileDir in profileDirs)
            {
                var extensionsDir = Path.Combine(profileDir, "Extensions");
                string[] extensionDirs;
                try
                {
                    if (!Directory.Exists(extensionsDir))
                    {
                        continue;
                    }

                    extensionDirs = Directory.GetDirectories(extensionsDir);
                }
                catch (Exception)
                {
                    continue;
                }

                foreach (var extensionDir in extensionDirs)
                {
                    var version = ReadExtensionVersion(extensionDir);
                    if (version.HasValue)
                    {
                        results.Add(version.Value);
                    }
                }
            }
        }

        return results;
    }

    private static InstalledVersion? ReadExtensionVersion(string extensionDir)
    {
        try
        {
            // Several version folders can coexist after an update: pick the
            // latest. The manifest "version" field is authoritative; the
            // folder name (e.g. "4.3.0_0") is the fallback and the sort key.
            var candidates = new List<(NuGetVersion SortKey, string Version, string? ManifestName)>();

            foreach (var versionDir in Directory.GetDirectories(extensionDir))
            {
                var manifestPath = Path.Combine(versionDir, "manifest.json");
                if (!File.Exists(manifestPath))
                {
                    continue;
                }

                var folderName = Path.GetFileName(versionDir);
                var folderVersion = ParseVersionFolderName(folderName);
                var (manifestVersion, manifestName) = ReadManifest(manifestPath);

                NuGetVersion? sortKey = null;
                string version;
                if (!string.IsNullOrWhiteSpace(manifestVersion) && NuGetVersion.TryParse(manifestVersion, out var parsedManifest))
                {
                    sortKey = parsedManifest;
                    version = manifestVersion.Trim();
                }
                else if (folderVersion is not null)
                {
                    sortKey = folderVersion;
                    version = folderVersion.ToNormalizedString();
                }
                else
                {
                    continue; // neither source gives a usable version
                }

                candidates.Add((sortKey, version, manifestName));
            }

            if (candidates.Count == 0)
            {
                return null;
            }

            var latest = candidates.OrderByDescending(c => c.SortKey).First();

            // Manifest names can be message-template placeholders
            // ("__MSG_appName__"); the extension id is the honest fallback.
            var software = !string.IsNullOrWhiteSpace(latest.ManifestName) && !latest.ManifestName.StartsWith("__MSG_", StringComparison.Ordinal)
                ? latest.ManifestName.Trim()
                : Path.GetFileName(extensionDir);

            return new InstalledVersion(software, latest.Version);
        }
        catch (Exception)
        {
            return null; // unreadable extension: skip it
        }
    }

    private static NuGetVersion? ParseVersionFolderName(string folderName)
    {
        var cleaned = Regex.Replace(folderName, @"_\d+$", ""); // "4.3.0_0" -> "4.3.0"
        return NuGetVersion.TryParse(cleaned, out var version) ? version : null;
    }

    private static (string? Version, string? Name) ReadManifest(string manifestPath)
    {
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(manifestPath));
            string? version = null;
            string? name = null;
            if (document.RootElement.TryGetProperty("version", out var versionElement) && versionElement.ValueKind == JsonValueKind.String)
            {
                version = versionElement.GetString();
            }

            if (document.RootElement.TryGetProperty("name", out var nameElement) && nameElement.ValueKind == JsonValueKind.String)
            {
                name = nameElement.GetString();
            }

            return (version, name);
        }
        catch (Exception)
        {
            return (null, null);
        }
    }

    // ---------- shared ----------

    /// <summary>
    /// NVIDIA WDM -> marketing version conversion (exploration notes, Area 1):
    /// strip dots, take the last five digits, decimal after the third.
    /// "32.0.16.2114" -> "62114" -> "621.14". Only applied to NVIDIA/GeForce
    /// device names and only to four-segment numeric strings; everything else
    /// passes through unchanged (the rule is NVIDIA's convention).
    /// </summary>
    private static string NormalizeDriverVersion(string deviceName, string driverVersion)
    {
        if (!deviceName.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase)
            && !deviceName.Contains("GeForce", StringComparison.OrdinalIgnoreCase))
        {
            return driverVersion;
        }

        var segments = driverVersion.Split('.');
        if (segments.Length != 4 || segments.Any(s => s.Length == 0 || !s.All(char.IsDigit)))
        {
            return driverVersion;
        }

        var digits = string.Concat(segments);
        if (digits.Length < 5)
        {
            return driverVersion;
        }

        var tail = digits[^5..];
        return $"{tail[..3]}.{tail[3..]}";
    }

    private static IReadOnlyList<InstalledVersion> Dedupe(IEnumerable<InstalledVersion> items)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<InstalledVersion>();
        foreach (var item in items)
        {
            if (seen.Add($"{item.Software}|{item.Version}"))
            {
                result.Add(item);
            }
        }

        return result;
    }
}