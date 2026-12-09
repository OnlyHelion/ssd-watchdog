namespace SsdWatchdog.Config;

/// <summary>
/// Which tier of information the main window shows (ticket #8's two-tier
/// information design): the default <see cref="Simple"/> per-drive traffic
/// list, or the full <see cref="Advanced"/> dashboard. The choice persists
/// across restarts via the config file's view section.
/// </summary>
public enum ViewMode
{
    /// <summary>The default: plain-language per-drive rows.</summary>
    Simple,

    /// <summary>The power-user dashboard (wear figures, leaderboard, timeline, exposure, Self-footprint).</summary>
    Advanced,
}

/// <summary>
/// The view-mode section of the config (ticket #8): additive like every other
/// section - a missing file, section, or key keeps the built-in default
/// (Simple), so an admin's existing file upgrades cleanly.
/// </summary>
/// <param name="Mode">The view the window reopens in.</param>
public sealed record ViewConfig(ViewMode Mode)
{
    /// <summary>The built-in default: the Simple view (spec: Simple by default).</summary>
    public static ViewConfig Defaults { get; } = new(ViewMode.Simple);

    /// <summary>The file's string form of a mode ("simple"/"advanced").</summary>
    public static string ToFileString(ViewMode mode) =>
        mode == ViewMode.Advanced ? "advanced" : "simple";

    /// <summary>
    /// Parses the file's string form (case-insensitive, trimmed). Unknown or
    /// missing values are null - the caller falls back to the default, never
    /// to a crash.
    /// </summary>
    public static ViewMode? ParseFileString(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "simple" => ViewMode.Simple,
        "advanced" => ViewMode.Advanced,
        _ => null,
    };
}