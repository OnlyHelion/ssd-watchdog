namespace SsdWatchdog.DeepScan;

/// <summary>
/// What a cancelled client wait in the collector's accept loop means (the
/// code-review fix's classification): the shutdown token winning (the app is
/// quitting) is never an expiry; a grace expiry after a client and a
/// first-client timeout before any client both exit the collector - keeping
/// the logon task either way (the caller shapes the message).
/// </summary>
internal enum DeepScanAcceptWaitCancellation
{
    /// <summary>The app is quitting: the loop's own condition exits.</summary>
    Shutdown,

    /// <summary>The grace window expired after a client connected then left:
    /// the app is gone - exit.</summary>
    GraceExpired,

    /// <summary>The first-client window expired before ANY client: the app
    /// never launched that session - exit (the orphan fix).</summary>
    FirstClientTimeout,
}

/// <summary>
/// The accept loop's wait decision (ticket #24's lifecycle clause,
/// code-review fix): the PURE shaping the collector's accept loop composes -
/// which window bounds the next client wait, and what a cancelled wait means.
/// The collector itself is adapter code (the pipe I/O) with no unit surface;
/// this decision is the unit-tested piece (the FileObjectLru /
/// SemanticEventBuffer precedent).
///
/// Two windows, one reason each (spec #21 "exits when the app is gone - no
/// orphaned elevated process"):
/// - after a client connected and then left: the GRACE window - the app
///   restarts and reconnects within it (the bounded buffer bridges the gap,
///   so attribution continuity is real);
/// - before ANY client: the FIRST-CLIENT window. The sign-in logon task
///   starts the collector whether or not the app ever launches that session
///   (start-with-Windows is opt-in), so an unbounded first-client wait would
///   leave an elevated collector + ETW session running indefinitely with no
///   consumer - the orphaned-elevated-process the lifecycle clause forbids.
///   Two hours: generous enough that a normal sign-in-to-launch gap never
///   hits it, finite enough that an orphan cannot persist all day - and a
///   LATER same-session app launch still works: the controller's client loop
///   triggers the logon task on its connect timeout (the task's command
///   carries no re-registration flag), so the collector resumes without a
///   second admin prompt. On expiry the collector exits cleanly and KEEPS
///   the logon task: the task is the enable mechanism - it resumes Deep scan
///   at the next sign-in (story 6: no admin prompt on every boot).
/// </summary>
internal static class DeepScanAcceptLoop
{
    /// <summary>The grace window after a client connected then left (the
    /// design's locked number, unchanged by the code-review fix).</summary>
    internal static readonly TimeSpan GracePeriod = TimeSpan.FromSeconds(120);

    /// <summary>The first-client window (the code-review fix's bound - see
    /// the type remarks for the choice + rationale).</summary>
    internal static readonly TimeSpan FirstClientWait = TimeSpan.FromHours(2);

    /// <summary>
    /// Pure: the wait window bounding the next client wait - the grace window
    /// once a client has connected, the first-client window before any.
    /// </summary>
    internal static TimeSpan WaitWindow(bool hadClient) => hadClient ? GracePeriod : FirstClientWait;

    /// <summary>
    /// Pure: what a cancelled client wait means - the shutdown token wins
    /// (the app is quitting; the loop's condition exits, never an expiry
    /// message), any other cancellation is the window that expired: grace
    /// after a client, first-client timeout before any.
    /// </summary>
    internal static DeepScanAcceptWaitCancellation ClassifyCancelledWait(bool shutdownRequested, bool hadClient) =>
        shutdownRequested
            ? DeepScanAcceptWaitCancellation.Shutdown
            : hadClient
                ? DeepScanAcceptWaitCancellation.GraceExpired
                : DeepScanAcceptWaitCancellation.FirstClientTimeout;
}