using System.IO;

namespace SsdWatchdog;

/// <summary>
/// The app's per-user data home (ticket #7's location, ticket #24's scratch
/// isolation): %LOCALAPPDATA%\SSD Watchdog in production - per-user, no
/// elevation, non-roaming - shared by the config file, the SQLite database,
/// and the first-run marker.
///
/// The SSD_WATCHDOG_DATA_DIR environment override redirects the home so
/// hardware-verification runs (and any future portable/testing setup) point
/// the dev build's data at a scratch directory instead of the installed
/// app's live store. The installed app never sets the variable; production
/// behaviour is unchanged when it is absent or empty. KEPT deliberately
/// (v2 code-review decision): it is the safety mechanism every
/// hardware-verification round used - removing it risks future runs
/// touching the installed store - and it is recorded as a documented
/// dev/verification affordance in docs/release/v0.2.0.md.
/// </summary>
public static class AppDataDirectory
{
    /// <summary>The override's environment-variable name (the hardware runs'
    /// scratch-isolation knob).</summary>
    public const string EnvironmentVariableName = "SSD_WATCHDOG_DATA_DIR";

    private const string DefaultFolderName = "SSD Watchdog";

    /// <summary>
    /// The current data home: the environment override when set and
    /// non-blank, else the production per-user location. Never throws.
    /// </summary>
    public static string Get() =>
        Resolve(Environment.GetEnvironmentVariable(EnvironmentVariableName));

    /// <summary>
    /// Pure: the data home one override value resolves to - the override
    /// verbatim when set and non-blank, else the production location (the
    /// decision pinned by SsdWatchdog.Tests; the environment read above is
    /// the adapter one-liner around it).
    /// </summary>
    public static string Resolve(string? overrideDirectory) =>
        string.IsNullOrWhiteSpace(overrideDirectory)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                DefaultFolderName)
            : overrideDirectory;
}