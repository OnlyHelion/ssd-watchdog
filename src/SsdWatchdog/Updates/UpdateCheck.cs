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
/// exists, its plain version string, the release page URL to link to, and the
/// release tag (ticket #28: the update handoff downloads assets from the
/// tag's release - the feed interface itself is unchanged).
/// </summary>
public sealed record UpdateCheck(UpdateCheckOutcome Outcome, string? LatestVersion = null, string? ReleaseUrl = null, string? TagName = null)
{
    /// <summary>The shared "no usable answer" result.</summary>
    public static UpdateCheck Unavailable { get; } = new(UpdateCheckOutcome.Unavailable);
}