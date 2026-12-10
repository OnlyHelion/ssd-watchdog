namespace SsdWatchdog.DeepScan;

/// <summary>
/// The per-user logon scheduled task's command shaping (ticket #24: "Enable
/// registers a per-user logon scheduled task ('run with highest privileges') so
/// the collector resumes silently at sign-in"; "Disable ... removes the task").
/// Pure string shaping only - the schtasks.exe execution is an adapter verified
/// on real hardware (probe P1: a non-elevated app cannot register it - "Access
/// is denied" - so the ELEVATED collector does the registration at Enable; the
/// app does the removal/revival/query, whose denial branches the hardware runs
/// pin down).
///
/// The nested /tr quoting is the bug-prone part: the task command itself
/// contains quotes (the exe path, which may contain spaces - the installed app
/// lives under "Programs\SSD Watchdog"), so for the command line to hand
/// schtasks.exe the right /tr value those inner quotes are escaped (\") and the
/// whole /tr value is quoted. Pinned exactly by SsdWatchdog.Tests.
/// </summary>
public static class DeepScanTask
{
    /// <summary>The task's user-visible name (what the Enable flow discloses
    /// and what the user sees in Task Scheduler).</summary>
    public const string TaskName = "SSD Watchdog Deep Scan";

    /// <summary>The schtasks executable the adapters invoke.</summary>
    public const string SchtasksExe = "schtasks.exe";

    /// <summary>
    /// Pure: the task's run command (/tr) - the app's binary with the collector
    /// helper argument, the exe path quoted (it may contain spaces). NOT the
    /// registration flag: the task resumes the collector at sign-in without
    /// re-registering (Enable already registered it; after a Disable removed
    /// it, re-registering at sign-in would resurrect it).
    /// </summary>
    public static string BuildTaskCommand(string exePath) =>
        "\"" + exePath + "\" " + DeepScanLauncher.CollectorArgument;

    /// <summary>
    /// Pure: the schtasks arguments that register the task - the ONLOGON
    /// trigger, HIGHEST run level ("run with highest privileges"), /f for an
    /// idempotent overwrite (no confirmation prompt). The /tr value's inner
    /// quotes are escaped for the command line. Run by the ELEVATED collector
    /// at Enable (probe P1: a non-elevated app is denied).
    /// </summary>
    public static string BuildCreateArguments(string exePath)
    {
        string escapedTaskCommand = BuildTaskCommand(exePath).Replace("\"", "\\\"");
        return $"/create /tn \"{TaskName}\" /tr \"{escapedTaskCommand}\" /sc ONLOGON /rl HIGHEST /f";
    }

    /// <summary>
    /// Pure: the schtasks arguments that remove the task (Disable). /f removes
    /// it without a confirmation prompt.
    /// </summary>
    public static string BuildDeleteArguments() =>
        $"/delete /tn \"{TaskName}\" /f";

    /// <summary>
    /// Pure: the schtasks arguments that trigger the task now (best-effort
    /// revival: the app starts and the collector is absent - it exited when the
    /// app was last gone - so the app triggers the task rather than re-prompting
    /// for elevation).
    /// </summary>
    public static string BuildRunArguments() =>
        $"/run /tn \"{TaskName}\"";

    /// <summary>
    /// Pure: the schtasks arguments that read the task back (the Enable/Disable
    /// flows verify registration/removal; the hardware runs inspect Run Level /
    /// Logon Mode / Run As). Verbose, list form.
    /// </summary>
    public static string BuildQueryArguments() =>
        $"/query /tn \"{TaskName}\" /v /fo LIST";

    /// <summary>
    /// Adapter (hardware-verified, no unit surface): runs schtasks.exe with the
    /// given arguments and classifies the outcome. Never throws - a failed or
    /// timed-out run surfaces as (false, detail). Used by the elevated collector
    /// (register at Enable, remove on a Disable-directed shutdown) and by the
    /// app (remove/revival/query, whose denial branches the hardware runs pin
    /// down - probe P1: a non-elevated app is denied registration).
    /// </summary>
    public static (bool Ok, string Detail) Run(string arguments)
    {
        try
        {
            using var process = new System.Diagnostics.Process
            {
                StartInfo = new System.Diagnostics.ProcessStartInfo(SchtasksExe, arguments)
                {
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                },
            };
            process.Start();
            string stdout = process.StandardOutput.ReadToEnd();
            string stderr = process.StandardError.ReadToEnd();
            if (!process.WaitForExit(TimeSpan.FromSeconds(15)))
            {
                try { process.Kill(entireProcessTree: true); } catch { /* best effort */ }
                return (false, "schtasks timed out");
            }
            string detail = (stdout + " " + stderr).Trim();
            return (process.ExitCode == 0, detail);
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }
}