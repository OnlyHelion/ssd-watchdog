namespace SsdWatchdog.Updates;

/// <summary>
/// Plain-language copy for the release-check notice (ticket 9): the only
/// in-app signal about updates. The spec allows a notice, never an update
/// action - so the copy invites a visit to the release page and stops there.
/// </summary>
public static class UpdateCopy
{
    /// <summary>Format placeholder: {0} is the new version, e.g. "0.2.0".</summary>
    public const string AvailableFormat = "A new version of SSD Watchdog is available - {0}.";

    public const string UpToDate = "You're on the latest version.";

    public const string ViewReleaseButton = "View release";
}