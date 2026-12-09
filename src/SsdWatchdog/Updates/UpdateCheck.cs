namespace SsdWatchdog.Updates;

/// <summary>What the release check concluded.</summary>
public enum UpdateCheckOutcome
{
    /// <summary>The feed reported a version newer than the installed one.</summary>
    UpdateAvailable,

    /// <summary>The installed version is the newest known one.</summary>
    UpToDate,

    /// <summary>
    /// No usable answer (offline, rate-limited, no releases yet, unparseable tag).
    /// The caller must stay silent - this is never shown as an error.
    /// </summary>
    Unavailable,
}

/// <summary>
/// The result of one release check: the decision plus, when a newer version
/// exists, its plain version string and the release page URL to link to.
/// </summary>
public sealed record UpdateCheck(UpdateCheckOutcome Outcome, string? LatestVersion = null, string? ReleaseUrl = null)
{
    /// <summary>The shared "no usable answer" result.</summary>
    public static UpdateCheck Unavailable { get; } = new(UpdateCheckOutcome.Unavailable);
}