namespace SsdWatchdog.Updates;

/// <summary>
/// The action the release-check notice offers (ticket #28, spec #21 "Update
/// handoff"). The app NEVER patches itself - both actions hand the update to
/// the user's own tooling or to a verified, user-confirmed installer.
/// </summary>
public enum UpdateActionKind
{
    /// <summary>
    /// The app is winget-managed: hand off to <c>winget upgrade</c>
    /// (see <see cref="WingetUpdater"/>). One click, no download.
    /// </summary>
    WingetUpgrade,

    /// <summary>
    /// Not winget-managed: download the release installer asset, verify it
    /// against the release's published SHA256 sums, then launch it - the user
    /// confirms SmartScreen/UAC. A verification failure falls back to opening
    /// the release page.
    /// </summary>
    DownloadAndLaunchInstaller,
}

/// <summary>
/// The outcome of the read-only winget detection probe (an adapter, manual-
/// verified only - no test ever runs winget; the UAC precedent).
/// </summary>
public enum WingetPresence
{
    /// <summary>winget reports SSD Watchdog as installed - the upgrade handoff is available.</summary>
    Installed,

    /// <summary>winget ran and the app is not winget-managed - the download handoff is the path.</summary>
    NotInstalled,

    /// <summary>
    /// The winget CLI is missing or the probe could not run - the app cannot
    /// know. The download handoff covers every "cannot know" case; this is
    /// never an error shown to the user.
    /// </summary>
    Unavailable,
}

/// <summary>
/// Pure: which action the notice offers for one check result plus the winget
/// detection outcome (the SmartEnableLauncher precedent - the decision is a
/// pure function, the adapters stay manual-verified). <c>null</c> means no
/// action is offered: an offline/rate-limited/unparseable check stays silent,
/// and "already latest" has nothing to act on.
/// </summary>
public static class UpdateActionSelector
{
    public static UpdateActionKind? Select(UpdateCheckOutcome outcome, WingetPresence winget) => outcome switch
    {
        UpdateCheckOutcome.UpdateAvailable => winget == WingetPresence.Installed
            ? UpdateActionKind.WingetUpgrade
            : UpdateActionKind.DownloadAndLaunchInstaller,

        // UpToDate and Unavailable (offline, rate-limited, no releases,
        // unparseable tag): no action - the v1 silence rules stand.
        _ => null,
    };
}