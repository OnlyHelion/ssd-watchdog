using SsdWatchdog.DeepScan;

namespace SsdWatchdog.Tests.DeepScan;

/// <summary>
/// The logon-task command shaping (ticket #24: "logon-task command shaping",
/// "Enable registers a per-user logon scheduled task ('run with highest
/// privileges')"; Disable removes it). Pure string shaping only - the
/// schtasks.exe execution is an adapter verified on hardware (probe P1: a
/// non-elevated app cannot register it, so the elevated collector does). The
/// nested /tr quoting is the bug-prone part, pinned here exactly.
/// </summary>
public class DeepScanTaskTests
{
    // ---------- the task identity ----------

    [Fact]
    public void TheTaskHasAUserVisibleName()
    {
        // The Enable flow discloses the task (spec user story 3); the name is
        // what the user sees in Task Scheduler and in the disclosure copy.
        Assert.Equal("SSD Watchdog Deep Scan", DeepScanTask.TaskName);
    }

    [Fact]
    public void TheTaskCommandRunsTheCollectorWithoutReRegistering()
    {
        // The logon task resumes the collector silently at sign-in: it runs the
        // app's binary with the helper argument ONLY - never the registration
        // flag (Enable already registered the task; re-registering at every
        // sign-in would be wrong, especially after a Disable removed it).
        Assert.Equal(
            "\"K:\\app\\ssd-watchdog.exe\" --deep-scan-collector",
            DeepScanTask.BuildTaskCommand(@"K:\app\ssd-watchdog.exe"));
    }

    [Fact]
    public void TheTaskCommandQuotesAnExePathContainingSpaces()
    {
        // The installed app lives under "Programs\SSD Watchdog" (a space) - the
        // exe path MUST be quoted in the task command or Task Scheduler splits
        // it at the space.
        Assert.Equal(
            "\"C:\\Users\\tonyc\\AppData\\Local\\Programs\\SSD Watchdog\\ssd-watchdog.exe\" --deep-scan-collector",
            DeepScanTask.BuildTaskCommand(@"C:\Users\tonyc\AppData\Local\Programs\SSD Watchdog\ssd-watchdog.exe"));
    }

    // ---------- the create command ----------

    [Fact]
    public void TheCreateCommandIsAnElevatedPerUserLogonTask()
    {
        // schtasks /create: the task name (quoted - it has spaces), the task
        // command as /tr, the ONLOGON trigger, HIGHEST run level ("run with
        // highest privileges" - the ticket's words), and /f (idempotent
        // overwrite, no confirmation prompt).
        string args = DeepScanTask.BuildCreateArguments(@"K:\app\ssd-watchdog.exe");

        Assert.Contains("/create", args);
        Assert.Contains("/tn \"SSD Watchdog Deep Scan\"", args);
        Assert.Contains("/sc ONLOGON", args);
        Assert.Contains("/rl HIGHEST", args);
        Assert.EndsWith("/f", args);
    }

    [Fact]
    public void TheCreateCommandEscapesTheNestedTaskCommand()
    {
        // The /tr value itself contains quotes (the exe path). For the command
        // line to hand schtasks.exe the right /tr value, those inner quotes are
        // escaped (\") and the whole /tr value is quoted - the classic schtasks
        // /tr nested-quoting shape.
        string args = DeepScanTask.BuildCreateArguments(@"K:\app\ssd-watchdog.exe");

        Assert.Contains("/tr \"\\\"K:\\app\\ssd-watchdog.exe\\\" --deep-scan-collector\"", args);
    }

    // ---------- the delete command ----------

    [Fact]
    public void TheDeleteCommandRemovesTheTaskForcefully()
    {
        // Disable removes the task: /delete /tn <name> /f (no confirmation).
        Assert.Equal(
            "/delete /tn \"SSD Watchdog Deep Scan\" /f",
            DeepScanTask.BuildDeleteArguments());
    }

    // ---------- the run (revival) command ----------

    [Fact]
    public void TheRunCommandTriggersTheTaskForRevival()
    {
        // Best-effort revival: when the app starts and the collector is absent
        // (it exited when the app was last gone), the app triggers the task
        // rather than re-prompting. /run /tn <name>.
        Assert.Equal(
            "/run /tn \"SSD Watchdog Deep Scan\"",
            DeepScanTask.BuildRunArguments());
    }

    // ---------- the query command (verification) ----------

    [Fact]
    public void TheQueryCommandReadsTheTaskBack()
    {
        // The Enable/Disable flows query the task back to verify registration /
        // removal (and the hardware runs inspect Run Level / Logon Mode).
        // /query /tn <name>.
        Assert.Equal(
            "/query /tn \"SSD Watchdog Deep Scan\" /v /fo LIST",
            DeepScanTask.BuildQueryArguments());
    }
}