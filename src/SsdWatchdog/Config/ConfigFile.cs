using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SsdWatchdog.Config;

/// <summary>
/// The config file's home (ticket #7): %LOCALAPPDATA%\SSD Watchdog\config.json
/// - per-user, no elevation, the same folder as the first-run marker. The
/// file is written with the built-in defaults on first run; after that the
/// admin's file is the single source of truth (spec user story 23: plain
/// JSON, deployable and auditable across machines).
///
/// Loading never throws: a missing file is written, and a malformed or
/// unreadable one degrades to the built-in defaults with a debug log - the
/// tray app keeps watching either way. A broken file is never overwritten
/// silently; it stays the admin's to fix.
/// </summary>
public static class ConfigFile
{
    /// <summary>The default config path (%LOCALAPPDATA%\SSD Watchdog\config.json,
    /// or the SSD_WATCHDOG_DATA_DIR override's home - ticket #24's scratch
    /// isolation for verification runs).</summary>
    public static string DefaultPath => System.IO.Path.Combine(
        AppDataDirectory.Get(),
        "config.json");

    /// <summary>
    /// Loads the config from <paramref name="path"/> (default:
    /// <see cref="DefaultPath"/>), writing the defaults on first run.
    /// Never throws - any failure degrades to <see cref="AppConfig.Defaults"/>.
    /// </summary>
    public static AppConfig Load(string? path = null)
    {
        path ??= DefaultPath;

        try
        {
            if (!File.Exists(path))
            {
                TryWriteDefaults(path);
                return AppConfig.Defaults;
            }

            return ConfigDocument.Parse(File.ReadAllText(path));
        }
        catch (Exception ex)
        {
            // Unreadable, locked, denied - whatever it is, defaults keep the
            // app watching.
            Debug.WriteLine($"[ssd-watchdog] config could not be loaded from '{path}'; using defaults: {ex.Message}");
            return AppConfig.Defaults;
        }
    }

    private static void TryWriteDefaults(string path)
    {
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
            File.WriteAllText(path, ConfigDocument.SerializeDefaults());
            Debug.WriteLine($"[ssd-watchdog] first run: wrote the default config to '{path}'.");
        }
        catch (Exception ex)
        {
            // Best effort: without a writable file the app simply runs on the
            // built-in defaults.
            Debug.WriteLine($"[ssd-watchdog] the default config could not be written to '{path}': {ex.Message}");
        }
    }

    /// <summary>
    /// Persists the view mode (ticket #8) so the Simple/Advanced choice
    /// survives restarts. ADDITIVE: the file's JSON tree is patched in place -
    /// only the view section is touched, every other section and any unknown
    /// (future) key survives. A malformed or locked file is NEVER overwritten
    /// (the file's standing rule): the save degrades to false and the choice
    /// simply does not persist this time. Returns whether the file now holds
    /// the mode.
    /// </summary>
    public static bool SaveViewMode(ViewMode mode, string? path = null)
    {
        path ??= DefaultPath;

        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);

            if (!File.Exists(path))
            {
                // First run: write the defaults with the chosen mode made explicit.
                File.WriteAllText(path, ConfigDocument.SerializeDefaults(mode));
                return true;
            }

            var root = JsonNode.Parse(
                File.ReadAllText(path),
                documentOptions: new JsonDocumentOptions
                {
                    CommentHandling = JsonCommentHandling.Skip, // hand-edited files
                    AllowTrailingCommas = true,
                });

            if (root is not JsonObject document)
            {
                // Not a JSON object document: leave it alone for the admin.
                Debug.WriteLine($"[ssd-watchdog] config '{path}' is not a JSON object; the view mode was not persisted.");
                return false;
            }

            var view = document["view"] as JsonObject ?? new JsonObject();
            document["view"] = view;
            view["mode"] = ViewConfig.ToFileString(mode);

            File.WriteAllText(path, document.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            return true;
        }
        catch (Exception ex)
        {
            // Unreadable, locked, denied, malformed - the choice does not
            // persist this time; the file (and the app) are untouched.
            Debug.WriteLine($"[ssd-watchdog] the view mode could not be persisted to '{path}': {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// Persists the Deep-scan enable state (ticket #24) so the opt-in choice
    /// survives restarts. ADDITIVE like <see cref="SaveViewMode"/>: the file's
    /// JSON tree is patched in place - only the deepScan section is touched,
    /// every other section and any unknown (future) key survives. A malformed
    /// or locked file is NEVER overwritten (the file's standing rule): the save
    /// degrades to false and the choice simply does not persist this time.
    /// Returns whether the file now holds the state.
    /// </summary>
    public static bool SaveDeepScanEnabled(bool enabled, string? path = null)
    {
        path ??= DefaultPath;

        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);

            if (!File.Exists(path))
            {
                // First run: write the defaults with the chosen state made explicit.
                File.WriteAllText(path, ConfigDocument.SerializeDefaults(deepScanEnabled: enabled));
                return true;
            }

            var root = JsonNode.Parse(
                File.ReadAllText(path),
                documentOptions: new JsonDocumentOptions
                {
                    CommentHandling = JsonCommentHandling.Skip, // hand-edited files
                    AllowTrailingCommas = true,
                });

            if (root is not JsonObject document)
            {
                // Not a JSON object document: leave it alone for the admin.
                Debug.WriteLine($"[ssd-watchdog] config '{path}' is not a JSON object; the deep-scan state was not persisted.");
                return false;
            }

            var deepScan = document["deepScan"] as JsonObject ?? new JsonObject();
            document["deepScan"] = deepScan;
            deepScan["enabled"] = enabled;

            File.WriteAllText(path, document.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            return true;
        }
        catch (Exception ex)
        {
            // Unreadable, locked, denied, malformed - the choice does not
            // persist this time; the file (and the app) are untouched.
            Debug.WriteLine($"[ssd-watchdog] the deep-scan state could not be persisted to '{path}': {ex.Message}");
            return false;
        }
    }
}