using System.ComponentModel;
using System.Diagnostics;
using SsdWatchdog.Smart;

namespace SsdWatchdog.Tests.Smart;

/// <summary>
/// The enable launcher's PURE seams (ticket #12's refinement): the argument
/// shaping of the one elevated "-s on" action, and the outcome classification
/// - the UAC-cancel branch included. The launch itself is an adapter with no
/// unit-test surface (the spec's engine-seam convention): no test ever raises
/// a UAC prompt, and nothing here ever runs -s against a real drive.
/// </summary>
public class SmartEnableLauncherTests
{
    // ---------- argument shaping ----------

    [Fact]
    public void TheEnableActionTurnsSmartOnForTheDevice()
    {
        // The ticket's argument shape: "-s on <device>".
        Assert.Equal("-s on /dev/sdb", SmartEnableLauncher.BuildArguments("/dev/sdb", null));
    }

    [Fact]
    public void TheEnableActionCarriesTheTypeHintWhenScanOpenReportedOne()
    {
        // The device is addressed exactly as the fleet read did: the -d hint
        // scan-open reported rides along (the shape the reader uses too).
        Assert.Equal("-s on /dev/sdb -d sat", SmartEnableLauncher.BuildArguments("/dev/sdb", "sat"));
        Assert.Equal(@"-s on \\.\PHYSICALDRIVE4 -d megaraid,0",
            SmartEnableLauncher.BuildArguments(@"\\.\PHYSICALDRIVE4", "megaraid,0"));
    }

    [Fact]
    public void AnEmptyTypeHintIsOmittedNotEmitted()
    {
        // A null OR empty hint shapes the same argument: the optional -d is
        // simply not there (smartctl auto-detects), never a dangling flag.
        Assert.Equal("-s on /dev/sdb", SmartEnableLauncher.BuildArguments("/dev/sdb", string.Empty));
    }

    // ---------- outcome classification (the cancel branch) ----------

    [Fact]
    public void ASuccessfulLaunchIsLaunched()
    {
        // No exception = the UAC prompt was approved and the process started.
        Assert.Equal(SmartEnableLaunchOutcome.Launched, SmartEnableLauncher.ClassifyOutcome(null));
    }

    [Fact]
    public void ACancelledUacPromptIsCancelledNotFailed()
    {
        // The ticket's explicit requirement: the user clicked No/Cancel on the
        // UAC prompt (Win32 ERROR_CANCELLED = 1223). Nothing changed - the
        // notice stays - and this is NOT a failure to log or retry on.
        Assert.Equal(
            SmartEnableLaunchOutcome.Cancelled,
            SmartEnableLauncher.ClassifyOutcome(new Win32Exception(1223)));
    }

    [Fact]
    public void AnyOtherLaunchProblemIsAFailedLaunch()
    {
        // A different Win32 error (e.g. the elevation was denied by policy)
        // and any non-Win32 exception are failures - handled exactly like a
        // cancel by the scheduling decision, but classified honestly.
        Assert.Equal(
            SmartEnableLaunchOutcome.Failed,
            SmartEnableLauncher.ClassifyOutcome(new Win32Exception(5))); // access denied
        Assert.Equal(
            SmartEnableLaunchOutcome.Failed,
            SmartEnableLauncher.ClassifyOutcome(new InvalidOperationException("no")));
    }

    // ---------- the scheduling decision ----------

    [Fact]
    public void OnlyAnActualLaunchEarnsThePostEnableRefresh()
    {
        // The pure contract the App's handler consumes: the re-read is
        // scheduled ONLY when the elevated action actually launched. A
        // cancelled prompt changes nothing, and the elevation is never
        // retried automatically.
        Assert.True(SmartEnableLauncher.EarnsPostEnableRefresh(SmartEnableLaunchOutcome.Launched));
        Assert.False(SmartEnableLauncher.EarnsPostEnableRefresh(SmartEnableLaunchOutcome.Cancelled));
        Assert.False(SmartEnableLauncher.EarnsPostEnableRefresh(SmartEnableLaunchOutcome.Failed));
    }

    // ---------- the launch shape's fixed facts ----------

    [Fact]
    public void TheLaunchShapeIsTheRunasVerbAndAFewSecondsOfPatience()
    {
        // The ticket's shape: Verb="runas" (the UAC prompt) - and the
        // post-enable re-read waits "a few seconds" (5-10 s): long enough
        // for the elevated smartctl to apply the setting, short enough that
        // the wear line refreshes promptly.
        Assert.Equal("runas", SmartEnableLauncher.ElevateVerb);

        TimeSpan delay = SmartSamplingLoop.DefaultPostEnableRefreshDelay;
        Assert.InRange(delay, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10));
    }

    [Fact]
    public void TheLaunchShapeIsShellExecuteRunasFromTheSmartmontoolsFolder()
    {
        // The pure launch shape (no process is started - the seam exists so
        // this is verifiable without ever raising a UAC prompt): shell
        // execute + the runas verb, the -s on arguments, and the bundled
        // smartmontools folder as the working directory (drivedb.h
        // resolution - the same folder the read paths run from).
        ProcessStartInfo startInfo = SmartEnableLauncher.BuildStartInfo(
            "/dev/sdb", "sat", @"K:\app\smartmontools\smartctl-nc.exe");

        Assert.Equal(@"K:\app\smartmontools\smartctl-nc.exe", startInfo.FileName);
        Assert.Equal("-s on /dev/sdb -d sat", startInfo.Arguments);
        Assert.True(startInfo.UseShellExecute);
        Assert.Equal("runas", startInfo.Verb);
        Assert.Equal(@"K:\app\smartmontools", startInfo.WorkingDirectory);
    }

    [Fact]
    public void TheLaunchShapeNeverRedirectsOutput()
    {
        // runas cannot redirect output - the launch shape reflects that: no
        // redirection flags, nothing for the post-enable re-read to miss.
        ProcessStartInfo startInfo = SmartEnableLauncher.BuildStartInfo(
            "/dev/sdb", null, @"K:\app\smartmontools\smartctl-nc.exe");

        Assert.False(startInfo.RedirectStandardOutput);
        Assert.False(startInfo.RedirectStandardError);
        Assert.False(startInfo.RedirectStandardInput);
    }
}