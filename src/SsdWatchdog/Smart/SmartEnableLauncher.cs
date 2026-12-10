using System.Diagnostics;
using System.IO;

namespace SsdWatchdog.Smart;

/// <summary>
/// One Enable click's request: which device to turn SMART back on (ticket
/// #12's refinement). A view raises it (the row/card carries the device's
/// identity); the App's composition root launches the bundled smartctl
/// elevated and - only on a successful launch - schedules the SMART loop's
/// single post-enable re-read.
/// </summary>
/// <param name="DeviceName">The smartctl device name (e.g. "/dev/sde").</param>
/// <param name="TypeHint">The <c>-d</c> type hint scan-open reported for the
/// device (null when none) - the enable action addresses the device exactly
/// as the fleet read did.</param>
public sealed record SmartEnableRequest(string DeviceName, string? TypeHint);

/// <summary>The outcome of one Enable click's elevated launch (ticket #12's
/// refinement).</summary>
public enum SmartEnableLaunchOutcome
{
    /// <summary>The elevated smartctl was launched (UAC approved). The caller
    /// schedules ONE post-enable re-read of the device. The launch itself is
    /// never awaited or captured - runas cannot redirect output; the re-read
    /// decides the result.</summary>
    Launched,

    /// <summary>The user cancelled the UAC prompt (Win32 ERROR_CANCELLED).
    /// Nothing changed: the notice stays, no re-read is scheduled, and the
    /// elevation is never retried automatically.</summary>
    Cancelled,

    /// <summary>The launch failed for any other reason (missing bundle, ...).
    /// Nothing changed - handled exactly like a cancel.</summary>
    Failed,
}

/// <summary>
/// The ONE elevated path in the app (ticket #12's refinement): launches the
/// bundled smartctl elevated to turn SMART back on for one device, after the
/// user explicitly clicked the switched-off notice's [Enable] button.
///
/// Launch shape (the ticket's words): UseShellExecute=true + Verb="runas" (the
/// UAC prompt), arguments "-s on &lt;device&gt; [-d &lt;typeHint&gt;]",
/// WorkingDirectory = the smartmontools folder beside the exe (drivedb.h
/// resolution). runas cannot redirect output - that is fine: the launch is
/// never captured, and the SMART loop's single post-enable re-read decides
/// whether SMART now reads.
///
/// The unit-tested seams here are the PURE ones only (argument shaping,
/// outcome classification - the UAC-cancel branch included). The launch
/// itself is an adapter verified on real hardware; no test ever invokes it
/// (a test must never raise a UAC prompt, and never runs -s against a real
/// drive). The app never elevates or runs -s on any other path: not on
/// startup, not automatically, never as a retry of a cancelled prompt.
/// </summary>
public static class SmartEnableLauncher
{
    /// <summary>The elevation verb of the launch: the UAC "run as
    /// administrator" prompt.</summary>
    public const string ElevateVerb = "runas";

    /// <summary>
    /// Pure: the argument string of one enable action - "-s on &lt;device&gt;"
    /// plus the <c>-d</c> type hint when scan-open reported one. The ONE
    /// place in the app where the -s argument is shaped.
    /// </summary>
    public static string BuildArguments(string device, string? typeHint) =>
        string.IsNullOrEmpty(typeHint)
            ? $"-s on {device}"
            : $"-s on {device} -d {typeHint}";

    /// <summary>
    /// Pure: classifies one launch attempt's outcome from its exception
    /// (null = launched without error) - the ONE shared classification
    /// (<see cref="LaunchClassifier"/>, code-review finding: the const +
    /// switch lived 3x), mapped onto this domain's outcome. The cancel
    /// branch is the ticket's explicit requirement: a cancelled UAC prompt
    /// changes nothing - no re-read is scheduled, and the elevation is never
    /// retried automatically.
    /// </summary>
    public static SmartEnableLaunchOutcome ClassifyOutcome(Exception? error) =>
        LaunchClassifier.Classify(error) switch
        {
            LaunchClassifier.Outcome.Launched => SmartEnableLaunchOutcome.Launched,
            LaunchClassifier.Outcome.Cancelled => SmartEnableLaunchOutcome.Cancelled,
            _ => SmartEnableLaunchOutcome.Failed,
        };

    /// <summary>
    /// Pure: whether one launch outcome earns the post-enable re-read. Only
    /// an ACTUAL launch does - a cancelled UAC prompt (or any failed launch)
    /// changes nothing: no re-read is scheduled, and the elevation is never
    /// retried automatically. The App's handler consumes exactly this.
    /// </summary>
    public static bool EarnsPostEnableRefresh(SmartEnableLaunchOutcome outcome) =>
        outcome == SmartEnableLaunchOutcome.Launched;

    /// <summary>
    /// Pure: the ProcessStartInfo of one enable launch - the ticket's shape
    /// verbatim (UseShellExecute + the runas verb, the "-s on" arguments, the
    /// smartmontools folder beside the exe as the working directory for
    /// drivedb.h resolution). Split from <see cref="LaunchEnable"/> so the
    /// shape is verifiable without ever raising a UAC prompt. Internal for
    /// the tests (the launch itself stays an adapter).
    /// </summary>
    internal static ProcessStartInfo BuildStartInfo(string device, string? typeHint, string smartctlPath) => new()
    {
        FileName = smartctlPath,
        Arguments = BuildArguments(device, typeHint),
        UseShellExecute = true,
        Verb = ElevateVerb,
        // The smartmontools folder beside the exe: smartctl resolves
        // drivedb.h from its working directory (the same folder the read
        // paths run from).
        WorkingDirectory = Path.GetDirectoryName(smartctlPath) ?? AppContext.BaseDirectory,
    };

    /// <summary>
    /// Launches the bundled smartctl elevated for one device. Never throws: a
    /// failed launch - a cancelled UAC prompt included - surfaces as the
    /// outcome, and the caller degrades to "nothing changed". The process is
    /// neither waited on nor captured (runas cannot redirect output); the
    /// post-enable re-read carries the result.
    /// </summary>
    public static SmartEnableLaunchOutcome LaunchEnable(string device, string? typeHint)
    {
        string? smartctl = SmartctlReader.LocateSmartctl();
        if (smartctl is null)
        {
            // Bundled smartctl missing (broken install): nothing to elevate.
            Debug.WriteLine("[ssd-watchdog] smartctl-nc.exe not found beside the app; enable launch unavailable.");
            return SmartEnableLaunchOutcome.Failed;
        }

        var startInfo = BuildStartInfo(device, typeHint, smartctl);

        try
        {
            using Process? process = Process.Start(startInfo);
            // Fire-and-forget BY DESIGN: the elevated smartctl applies the
            // setting and exits on its own; the loop's single post-enable
            // re-read decides the result. Nothing here ever re-elevates.
            return SmartEnableLaunchOutcome.Launched;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[ssd-watchdog] smartctl enable launch failed for {device}: {ex.Message}");
            return ClassifyOutcome(ex);
        }
    }
}