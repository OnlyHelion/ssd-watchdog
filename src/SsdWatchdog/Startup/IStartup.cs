namespace SsdWatchdog.Startup;

/// <summary>
/// The per-user "start with Windows" switch. The v1 implementation is the
/// HKCU Run key (no elevation needed); the interface keeps the first-run
/// offer testable with a fake.
/// </summary>
public interface IStartWithWindowsEntry
{
    /// <summary>Whether start-with-Windows is currently on.</summary>
    bool IsEnabled { get; }

    /// <summary>Turn start-with-Windows on or off.</summary>
    void SetEnabled(bool enabled);
}

/// <summary>
/// Tracks whether the first-run offer has already been made, so the
/// "start with Windows" toggle is offered exactly once.
/// </summary>
public interface IFirstRunMarker
{
    /// <summary>Whether the first run has already completed.</summary>
    bool HasCompletedFirstRun { get; }

    /// <summary>Record that the first run completed.</summary>
    void MarkFirstRunComplete();
}