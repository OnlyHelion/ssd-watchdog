using System.Diagnostics;
using System.IO;

namespace SsdWatchdog.DeepScan;

/// <summary>The outcome of one Enable click's elevated collector launch
/// (ticket #24). Mirrors the SmartEnableLauncher precedent: the launch is never
/// awaited or captured (runas cannot redirect output) - the collector reports
/// back over the named pipe, and the Enable flow's outcome decides what happens
/// next.</summary>
public enum DeepScanLaunchOutcome
{
    /// <summary>The elevated collector was launched (UAC approved). The Enable
    /// flow waits for the pipe connection + the logon-task registration result;
    /// the launch itself is never captured.</summary>
    Launched,

    /// <summary>The user cancelled the UAC prompt (Win32 ERROR_CANCELLED).
    /// Nothing changed: Deep scan stays plainly unavailable, the rate tier is
    /// unaffected, and the elevation is NEVER retried automatically.</summary>
    Cancelled,

    /// <summary>The launch failed for any other reason (missing binary,
    /// elevation denied by policy, ...). Nothing changed - handled exactly like
    /// a cancel (no automatic retry), but classified honestly.</summary>
    Failed,
}

/// <summary>
/// The Deep-scan collector's elevated launch (ticket #24): the app's OWN binary
/// relaunched with the collector helper argument, after the user explicitly
/// clicked Enable. This is one of the app's two elevated paths (the other is
/// the SMART enable); the app itself NEVER elevates - the collector does
/// attribution only, least-privilege.
///
/// Launch shape (the SmartEnableLauncher precedent, ticket #24's words): the
/// established runas shape - UseShellExecute=true + Verb="runas" (the UAC
/// prompt), the helper argument(s), the app folder as the working directory.
/// runas cannot redirect output - that is fine: the collector reports to the
/// app over the named pipe, never through the launch.
///
/// The unit-tested seams here are the PURE ones only (argument shaping,
/// outcome classification - the UAC-cancel branch included). The launch itself
/// is an adapter verified on real hardware; no test ever invokes it (a test
/// must never raise a UAC prompt). The elevation is never retried
/// automatically (the SmartEnableLauncher precedent).
/// </summary>
public static class DeepScanLauncher
{
    /// <summary>The elevation verb of the launch: the UAC "run as
    /// administrator" prompt.</summary>
    public const string ElevateVerb = "runas";

    /// <summary>The helper argument that puts the app's binary into collector
    /// mode (ticket #24: "the app's own binary relaunched elevated with a
    /// helper argument"). The logon task's command uses the SAME constant - one
    /// definition, two launch paths.</summary>
    public const string CollectorArgument = "--deep-scan-collector";

    /// <summary>The Enable launch's extra flag: the elevated collector
    /// registers the per-user logon scheduled task at startup (probe P1: a
    /// non-elevated app cannot - "Access is denied" on /sc ONLOGON).</summary>
    public const string RegisterLogonTaskArgument = "--register-logon-task";

    /// <summary>
    /// Pure: the argument string of one collector launch - the helper argument,
    /// plus the logon-task registration flag on the Enable launch. The ONE
    /// place in the app where the collector arguments are shaped.
    /// </summary>
    public static string BuildArguments(bool registerLogonTask) =>
        registerLogonTask
            ? CollectorArgument + " " + RegisterLogonTaskArgument
            : CollectorArgument;

    /// <summary>
    /// Pure: classifies one launch attempt's outcome from its exception
    /// (null = launched without error) - the ONE shared classification
    /// (<see cref="LaunchClassifier"/>, code-review finding: the const +
    /// switch lived 3x), mapped onto this domain's outcome. The cancel
    /// branch is the ticket's explicit requirement: a cancelled UAC prompt
    /// changes nothing - Deep scan stays unavailable - and the elevation is
    /// never retried automatically.
    /// </summary>
    public static DeepScanLaunchOutcome ClassifyOutcome(Exception? error) =>
        LaunchClassifier.Classify(error) switch
        {
            LaunchClassifier.Outcome.Launched => DeepScanLaunchOutcome.Launched,
            LaunchClassifier.Outcome.Cancelled => DeepScanLaunchOutcome.Cancelled,
            _ => DeepScanLaunchOutcome.Failed,
        };

    /// <summary>
    /// Pure: whether one launch outcome earns the Enable flow's follow-through
    /// (waiting for the pipe connection + the task-registration result). Only
    /// an ACTUAL launch does - a cancelled UAC prompt (or any failed launch)
    /// changes nothing, and the elevation is never retried automatically. The
    /// App's Enable handler consumes exactly this.
    /// </summary>
    public static bool EarnsEnableFollowThrough(DeepScanLaunchOutcome outcome) =>
        outcome == DeepScanLaunchOutcome.Launched;

    /// <summary>
    /// Pure: the ProcessStartInfo of one collector launch - the established
    /// runas shape (UseShellExecute + the runas verb), the helper arguments,
    /// and the app's own folder as the working directory. Split from
    /// <see cref="LaunchCollector"/> so the shape is verifiable without ever
    /// raising a UAC prompt. Internal for the tests (the launch itself stays an
    /// adapter).
    /// </summary>
    internal static ProcessStartInfo BuildStartInfo(string exePath, bool registerLogonTask) => new()
    {
        FileName = exePath,
        Arguments = BuildArguments(registerLogonTask),
        UseShellExecute = true,
        Verb = ElevateVerb,
        // The app's own folder: the collector is a relaunch of the same exe;
        // the working directory is the exe's folder (runas would otherwise
        // default it to system32).
        WorkingDirectory = Path.GetDirectoryName(exePath) ?? AppContext.BaseDirectory,
    };

    /// <summary>
    /// Launches the app's own binary elevated as the Deep-scan collector. Never
    /// throws: a failed launch - a cancelled UAC prompt included - surfaces as
    /// the outcome, and the caller degrades to "nothing changed". The process
    /// is neither waited on nor captured (runas cannot redirect output); the
    /// collector reports over the named pipe, and the Enable flow's wait
    /// decides the result.
    /// </summary>
    public static DeepScanLaunchOutcome LaunchCollector(string exePath, bool registerLogonTask)
    {
        if (string.IsNullOrEmpty(exePath))
        {
            // No binary path (should never happen - the app is running from it):
            // nothing to elevate.
            Debug.WriteLine("[ssd-watchdog] deep-scan collector launch: no executable path; unavailable.");
            return DeepScanLaunchOutcome.Failed;
        }

        var startInfo = BuildStartInfo(exePath, registerLogonTask);

        try
        {
            using Process? process = Process.Start(startInfo);
            // Fire-and-forget BY DESIGN: the elevated collector runs its own
            // lifecycle (it exits when the app is gone); the Enable flow's pipe
            // wait carries the result. Nothing here ever re-elevates.
            return DeepScanLaunchOutcome.Launched;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[ssd-watchdog] deep-scan collector launch failed: {ex.Message}");
            return ClassifyOutcome(ex);
        }
    }
}