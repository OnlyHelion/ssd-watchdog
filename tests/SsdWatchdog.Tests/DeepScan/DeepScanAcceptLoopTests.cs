using SsdWatchdog.DeepScan;

namespace SsdWatchdog.Tests.DeepScan;

/// <summary>
/// The accept loop's wait decision (ticket #24's lifecycle clause, code-review
/// fix): the PURE shaping the collector composes - which window bounds the
/// next client wait, and what a cancelled wait means. The collector itself is
/// adapter code (the ETW session, the pipe I/O) with no unit surface (the
/// FileObjectLru / SemanticEventBuffer precedent); this decision is the
/// unit-tested piece. The timeout path itself is NOT hardware-tested (it
/// would need a two-hour wait or a clock seam) - documented in the fix-round
/// notes instead.
/// </summary>
public class DeepScanAcceptLoopTests
{
    // ---------- the wait windows ----------

    [Fact]
    public void BeforeAnyClientTheWaitIsBoundedByTheFirstClientWindow()
    {
        // The orphan fix (spec #21 "exits when the app is gone - no orphaned
        // elevated process"): the sign-in logon task starts the collector
        // whether or not the app ever launches that session, so an unbounded
        // first-client wait would leave an elevated collector + ETW session
        // running indefinitely with no consumer. The window is generous - a
        // sign-in-to-launch gap is normal (start-with-Windows is opt-in), and
        // a later same-session app launch revives the collector through the
        // controller's task-triggered retry - but finite.
        Assert.Equal(TimeSpan.FromHours(2), DeepScanAcceptLoop.FirstClientWait);
        Assert.Equal(DeepScanAcceptLoop.FirstClientWait, DeepScanAcceptLoop.WaitWindow(hadClient: false));
    }

    [Fact]
    public void AfterAClientTheWaitIsTheGraceWindow()
    {
        // The design's locked grace window, unchanged: a client connected
        // then lost gets the grace window for the app to restart and
        // reconnect (the bounded buffer bridges the gap).
        Assert.Equal(TimeSpan.FromSeconds(120), DeepScanAcceptLoop.GracePeriod);
        Assert.Equal(DeepScanAcceptLoop.GracePeriod, DeepScanAcceptLoop.WaitWindow(hadClient: true));
    }

    // ---------- the cancellation decision ----------

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ShutdownDuringTheWaitIsNotAnExpiry(bool hadClient)
    {
        // The app is quitting: the shutdown token wins over whichever window
        // expired - the loop's own condition exits, and the exit is never
        // reported as "the app is gone" or as a timeout.
        Assert.Equal(
            DeepScanAcceptWaitCancellation.Shutdown,
            DeepScanAcceptLoop.ClassifyCancelledWait(shutdownRequested: true, hadClient));
    }

    [Fact]
    public void GraceExpiryAfterAClientExitsKeepingTheTask()
    {
        // The client connected then never came back within the grace window:
        // the app is gone - exit (the logon task stays; the caller shapes the
        // message). The pre-existing grace behaviour, pinned.
        Assert.Equal(
            DeepScanAcceptWaitCancellation.GraceExpired,
            DeepScanAcceptLoop.ClassifyCancelledWait(shutdownRequested: false, hadClient: true));
    }

    [Fact]
    public void FirstClientTimeoutExitsKeepingTheTask()
    {
        // The orphan edge (the code-review fix): no client within the
        // first-client window - exit CLEANLY, and the logon task STAYS: the
        // task is the enable mechanism (it resumes Deep scan at the next
        // sign-in), never removed by this exit.
        Assert.Equal(
            DeepScanAcceptWaitCancellation.FirstClientTimeout,
            DeepScanAcceptLoop.ClassifyCancelledWait(shutdownRequested: false, hadClient: false));
    }
}