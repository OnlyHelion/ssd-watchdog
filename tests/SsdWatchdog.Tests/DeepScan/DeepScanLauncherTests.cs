using System.ComponentModel;
using System.Diagnostics;
using SsdWatchdog.DeepScan;

namespace SsdWatchdog.Tests.DeepScan;

/// <summary>
/// The Deep-scan collector launcher's PURE seams (ticket #24: "launch argument
/// shaping, outcome classification (cancel branch included)"), following the
/// SmartEnableLauncher precedent exactly. The launch itself is an adapter with
/// no unit-test surface: no test ever raises a UAC prompt, and nothing here
/// ever starts the real collector. The app itself never elevates - only this
/// one explicit Enable click does.
/// </summary>
public class DeepScanLauncherTests
{
    // ---------- launch argument shaping ----------

    [Fact]
    public void TheCollectorLaunchCarriesTheHelperArgument()
    {
        // The app's own binary relaunched elevated with the helper argument -
        // the ONE argument that puts the binary into collector mode.
        Assert.Equal("--deep-scan-collector", DeepScanLauncher.BuildArguments(registerLogonTask: false));
    }

    [Fact]
    public void TheEnableLaunchAlsoAsksForTheLogonTaskRegistration()
    {
        // Enable registers the per-user logon task ("run with highest
        // privileges") so the collector resumes silently at sign-in. The
        // registration flag rides the Enable launch (the elevated collector
        // does the registration - probe P1: a non-elevated app cannot).
        Assert.Equal(
            "--deep-scan-collector --register-logon-task",
            DeepScanLauncher.BuildArguments(registerLogonTask: true));
    }

    [Fact]
    public void TheHelperArgumentIsASingleSourceOfTruth()
    {
        // The logon task's command (ticket #24 task shaping) and this launch
        // shape both use the SAME helper-argument constant - one definition.
        Assert.Equal("--deep-scan-collector", DeepScanLauncher.CollectorArgument);
        Assert.Contains(DeepScanLauncher.CollectorArgument, DeepScanLauncher.BuildArguments(false));
        Assert.Contains(DeepScanLauncher.CollectorArgument, DeepScanLauncher.BuildArguments(true));
    }

    // ---------- outcome classification (the cancel branch) ----------

    [Fact]
    public void ASuccessfulLaunchIsLaunched()
    {
        // No exception = the UAC prompt was approved and the collector started.
        Assert.Equal(DeepScanLaunchOutcome.Launched, DeepScanLauncher.ClassifyOutcome(null));
    }

    [Fact]
    public void ACancelledUacPromptIsCancelledNotFailed()
    {
        // The ticket's explicit requirement: the user clicked No/Cancel on the
        // UAC prompt (Win32 ERROR_CANCELLED = 1223). Deep scan stays plainly
        // unavailable - and this is NOT a failure to log or retry on.
        Assert.Equal(
            DeepScanLaunchOutcome.Cancelled,
            DeepScanLauncher.ClassifyOutcome(new Win32Exception(1223)));
    }

    [Fact]
    public void AnyOtherLaunchProblemIsAFailedLaunch()
    {
        // A different Win32 error (elevation denied by policy, the binary
        // missing) and any non-Win32 exception are failures - handled like a
        // cancel by the "nothing changed" decision, but classified honestly.
        Assert.Equal(
            DeepScanLaunchOutcome.Failed,
            DeepScanLauncher.ClassifyOutcome(new Win32Exception(5))); // access denied
        Assert.Equal(
            DeepScanLaunchOutcome.Failed,
            DeepScanLauncher.ClassifyOutcome(new InvalidOperationException("no")));
    }

    [Fact]
    public void NeitherACancelNorAFailureIsEverRetriedAutomatically()
    {
        // The SmartEnableLauncher precedent, stated for Deep scan: only an
        // ACTUAL launch leaves the app doing anything. A cancelled prompt (or
        // any failed launch) changes nothing, and the elevation is never
        // retried automatically. The App's Enable handler consumes exactly this.
        Assert.True(DeepScanLauncher.EarnsEnableFollowThrough(DeepScanLaunchOutcome.Launched));
        Assert.False(DeepScanLauncher.EarnsEnableFollowThrough(DeepScanLaunchOutcome.Cancelled));
        Assert.False(DeepScanLauncher.EarnsEnableFollowThrough(DeepScanLaunchOutcome.Failed));
    }

    // ---------- the launch shape's fixed facts ----------

    [Fact]
    public void TheLaunchShapeIsTheRunasVerbOnTheAppsOwnBinary()
    {
        // The established runas shape (SmartEnableLauncher precedent): shell
        // execute + the runas verb, on the app's OWN binary (the collector is
        // a relaunch of the same exe, not a separate program).
        Assert.Equal("runas", DeepScanLauncher.ElevateVerb);

        ProcessStartInfo startInfo = DeepScanLauncher.BuildStartInfo(
            @"K:\app\ssd-watchdog.exe", registerLogonTask: true);

        Assert.Equal(@"K:\app\ssd-watchdog.exe", startInfo.FileName);
        Assert.Equal("--deep-scan-collector --register-logon-task", startInfo.Arguments);
        Assert.True(startInfo.UseShellExecute);
        Assert.Equal("runas", startInfo.Verb);
        Assert.Equal(@"K:\app", startInfo.WorkingDirectory);
    }

    [Fact]
    public void TheLaunchShapeNeverRedirectsOutput()
    {
        // runas cannot redirect output - the launch shape reflects that: no
        // redirection flags, nothing for the collector to write back through.
        // (The collector reports to the app over the named pipe instead.)
        ProcessStartInfo startInfo = DeepScanLauncher.BuildStartInfo(
            @"K:\app\ssd-watchdog.exe", registerLogonTask: false);

        Assert.False(startInfo.RedirectStandardOutput);
        Assert.False(startInfo.RedirectStandardError);
        Assert.False(startInfo.RedirectStandardInput);
    }
}