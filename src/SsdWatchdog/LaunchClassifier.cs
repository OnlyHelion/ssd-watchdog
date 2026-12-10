using System.ComponentModel;

namespace SsdWatchdog;

/// <summary>
/// The ONE launch classification of the app's launch paths (code-review
/// finding: the Win32 ERROR_CANCELLED const + the Launched/Cancelled/Failed
/// switch lived 3x - SmartEnableLauncher (ticket #12's refinement),
/// DeepScanLauncher (ticket #24), UpdateHandoff (ticket #28); each file
/// cited "the SmartEnableLauncher precedent"). The classification itself is
/// now ONE decision in ONE place; each domain keeps its own outcome enum
/// (its follow-through differs - the post-enable re-read, the enable flow's
/// pipe wait, the handoff's fallback) and maps this verdict onto it.
///
/// Pure over the exception shape - no test ever raises a UAC prompt (the
/// domains' UAC precedent holds).
/// </summary>
internal static class LaunchClassifier
{
    /// <summary>Win32 ERROR_CANCELLED: the user clicked No/Cancel on the UAC
    /// prompt. Nothing changed in any domain - and the elevation is never
    /// retried automatically.</summary>
    internal const int Win32ErrorCancelled = 1223;

    /// <summary>The shared launch verdict every domain maps onto its own
    /// outcome enum.</summary>
    internal enum Outcome
    {
        /// <summary>The launch started without error.</summary>
        Launched,

        /// <summary>The user cancelled the UAC prompt (Win32 ERROR_CANCELLED).</summary>
        Cancelled,

        /// <summary>The launch failed for any other reason.</summary>
        Failed,
    }

    /// <summary>
    /// Pure: classifies one launch attempt's outcome from its exception
    /// (null = launched without error). The cancel branch is the tickets'
    /// explicit requirement: a cancelled prompt changes nothing - each
    /// domain's copy says so in its own words - and nothing is ever retried
    /// automatically.
    /// </summary>
    internal static Outcome Classify(Exception? error) => error switch
    {
        null => Outcome.Launched,
        Win32Exception { NativeErrorCode: Win32ErrorCancelled } => Outcome.Cancelled,
        _ => Outcome.Failed,
    };
}