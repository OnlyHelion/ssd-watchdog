namespace SsdWatchdog.Updates;

/// <summary>
/// Plain-language copy for the release-check notice (ticket 9, extended by
/// ticket #28's update handoff): the only in-app signal about updates. The
/// notice now offers the ACTION - winget upgrade or the verified installer
/// download - plus its states: downloading, and the release-page fallback
/// when the handoff could not verify (or obtain) the installer. The app
/// never patches itself: the user confirms SmartScreen/UAC on whatever the
/// handoff launches.
/// </summary>
public static class UpdateCopy
{
    /// <summary>Format placeholder: {0} is the new version, e.g. "0.2.0".</summary>
    public const string AvailableFormat = "A new version of SSD Watchdog is available - {0}.";

    public const string UpToDate = "You're on the latest version.";

    /// <summary>
    /// The notice's action button (ticket #28): it offers the action the pure
    /// selector picked - winget upgrade or verified installer download - under
    /// one plain label. (Replaces v1's "View release" button: the release page
    /// is now the automatic fallback, not the button's job.)
    /// </summary>
    public const string UpdateButton = "Update";

    /// <summary>
    /// Format placeholder: {0} is the new version, e.g. "0.2.0". Shown while
    /// the installer downloads and verifies - the button waits with it.
    /// </summary>
    public const string DownloadingFormat = "Downloading {0}...";

    /// <summary>
    /// Shown when the handoff could not verify (or obtain) the installer:
    /// the release page opens instead - the v1 fallback, never a blind launch.
    /// </summary>
    public const string VerificationFailed = "The download couldn't be verified - opening the release page instead.";
}