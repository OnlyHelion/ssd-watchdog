using SsdWatchdog.DeepScan;

namespace SsdWatchdog.Tests.DeepScan;

/// <summary>
/// The Deep-scan entry-argument classifier's PURE surface (ticket #24): which
/// mode the process's command line selects, and the verification hooks'
/// argument reads. The modes themselves (collector, headless enable/disable)
/// are adapters verified on hardware; this classifier is the pure branch
/// decision the composition root consumes - and it must NEVER match an
/// ordinary app start (the tray app's own arguments select None).
/// </summary>
public class DeepScanEntryArgsTests
{
    // ---------- mode classification ----------

    [Fact]
    public void NoArgumentsSelectsNoEntryMode()
    {
        // The ordinary app start (tray app): no deep-scan mode.
        Assert.Equal(DeepScanEntryMode.None, DeepScanEntryArgs.Classify([]));
        Assert.Equal(DeepScanEntryMode.None, DeepScanEntryArgs.Classify(["--unrelated", "42"]));
    }

    [Fact]
    public void TheCollectorArgumentSelectsCollectorMode()
    {
        // The app's own binary relaunched elevated: collector mode, with or
        // without the Enable launch's registration flag.
        Assert.Equal(DeepScanEntryMode.Collector, DeepScanEntryArgs.Classify(["--deep-scan-collector"]));
        Assert.Equal(
            DeepScanEntryMode.Collector,
            DeepScanEntryArgs.Classify(["--deep-scan-collector", "--register-logon-task"]));
    }

    [Fact]
    public void TheEnableArgumentSelectsEnableMode()
    {
        // The headless verification hook: drive the Enable flow without a UI.
        Assert.Equal(DeepScanEntryMode.Enable, DeepScanEntryArgs.Classify(["--deep-scan-enable"]));
        Assert.Equal(
            DeepScanEntryMode.Enable,
            DeepScanEntryArgs.Classify(["--deep-scan-enable", "--disable-sentinel", @"C:\s.txt"]));
    }

    [Fact]
    public void TheDisableArgumentSelectsDisableMode()
    {
        // The headless verification hook: drive the Disable flow without a UI.
        Assert.Equal(DeepScanEntryMode.Disable, DeepScanEntryArgs.Classify(["--deep-scan-disable"]));
    }

    [Fact]
    public void MatchingIsCaseInsensitive()
    {
        // The arguments are user-typed on a hardware-run command line; case
        // must not silently drop into tray-app mode.
        Assert.Equal(DeepScanEntryMode.Collector, DeepScanEntryArgs.Classify(["--DEEP-SCAN-COLLECTOR"]));
        Assert.Equal(DeepScanEntryMode.Enable, DeepScanEntryArgs.Classify(["--Deep-Scan-Enable"]));
        Assert.Equal(DeepScanEntryMode.Disable, DeepScanEntryArgs.Classify(["--DEEP-SCAN-DISABLE"]));
    }

    [Fact]
    public void TheCollectorModeWinsWhenArgumentsConflict()
    {
        // The modes are mutually exclusive in practice; the classifier is
        // deterministic anyway (collector first - it is the elevated path and
        // must never be shadowed by a stray flag).
        Assert.Equal(
            DeepScanEntryMode.Collector,
            DeepScanEntryArgs.Classify(["--deep-scan-enable", "--deep-scan-collector"]));
    }

    // ---------- the registration flag ----------

    [Fact]
    public void TheRegisterLogonTaskFlagIsRecognised()
    {
        // Enable's launch carries the flag; the sign-in task's command does
        // not (the task resumes the collector WITHOUT re-registering).
        Assert.True(DeepScanEntryArgs.HasRegisterLogonTaskFlag(["--deep-scan-collector", "--register-logon-task"]));
        Assert.False(DeepScanEntryArgs.HasRegisterLogonTaskFlag(["--deep-scan-collector"]));
        Assert.False(DeepScanEntryArgs.HasRegisterLogonTaskFlag([]));
    }

    // ---------- the disable sentinel ----------

    [Fact]
    public void TheDisableSentinelPathIsReadFromTheNextToken()
    {
        // "--disable-sentinel <path>": the harness tells the headless host
        // where to write results (and how to trigger Disable).
        Assert.Equal(
            @"C:\tmp\s.txt",
            DeepScanEntryArgs.TryGetDisableSentinelPath(["--deep-scan-enable", "--disable-sentinel", @"C:\tmp\s.txt"]));
    }

    [Fact]
    public void TheDisableSentinelPathIsReadFromTheEqualsForm()
    {
        Assert.Equal(
            @"C:\tmp\s.txt",
            DeepScanEntryArgs.TryGetDisableSentinelPath(["--disable-sentinel=C:\\tmp\\s.txt"]));
    }

    [Fact]
    public void AMissingSentinelArgumentYieldsNull()
    {
        // No sentinel: the host still runs (results go to stdout), and the
        // standalone Disable flow never needs one.
        Assert.Null(DeepScanEntryArgs.TryGetDisableSentinelPath(["--deep-scan-enable"]));
        Assert.Null(DeepScanEntryArgs.TryGetDisableSentinelPath([]));
        // A sentinel argument with nothing after it: null, never a crash.
        Assert.Null(DeepScanEntryArgs.TryGetDisableSentinelPath(["--disable-sentinel"]));
    }
}