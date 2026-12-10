using System.ComponentModel;

namespace SsdWatchdog.Tests;

/// <summary>
/// The shared launch classification (code-review finding: the Win32
/// ERROR_CANCELLED const + the Launched/Cancelled/Failed switch lived 3x -
/// SmartEnableLauncher (v1), DeepScanLauncher (#24), UpdateHandoff (#28)).
/// The decision now lives in ONE place (<see cref="LaunchClassifier"/>);
/// each domain keeps its own outcome enum (its follow-through differs), and
/// the three domains' own tests pin the wiring. No test ever raises a UAC
/// prompt - the classification is pure over the exception shape.
/// </summary>
public class LaunchClassifierTests
{
    [Fact]
    public void NoErrorIsALaunch()
    {
        // null = the launch started without error: each domain maps this to
        // its own Launched.
        Assert.Equal(LaunchClassifier.Outcome.Launched, LaunchClassifier.Classify(null));
    }

    [Fact]
    public void TheCancelledUacPromptIsWin32Error1223()
    {
        // The user clicked No/Cancel on the UAC prompt: nothing changed in
        // any domain (each domain's copy says so in its own words), and the
        // elevation is never retried automatically.
        Assert.Equal(1223, LaunchClassifier.Win32ErrorCancelled);
        Assert.Equal(
            LaunchClassifier.Outcome.Cancelled,
            LaunchClassifier.Classify(new Win32Exception(LaunchClassifier.Win32ErrorCancelled)));
    }

    [Fact]
    public void AnyOtherFailureIsAFailure()
    {
        // A missing binary, elevation denied by policy, a broken pipe: the
        // launch failed - handled like a cancel by the domains (no automatic
        // retry), but classified honestly.
        Assert.Equal(
            LaunchClassifier.Outcome.Failed,
            LaunchClassifier.Classify(new Win32Exception(5))); // access denied
        Assert.Equal(
            LaunchClassifier.Outcome.Failed,
            LaunchClassifier.Classify(new InvalidOperationException("no")));
    }
}