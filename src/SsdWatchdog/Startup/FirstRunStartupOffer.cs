namespace SsdWatchdog.Startup;

/// <summary>
/// The first-run "start with Windows" offer (spec: Distribution and updates,
/// user story 34). Logic only - the marker and the Run-key entry are injected,
/// so the decision behaviour is testable with fakes.
///
/// Behaviour: offer exactly once (until <see cref="MarkOffered"/> is called);
/// applying the toggle writes the start-with-Windows entry straight away, so
/// closing the dialog without pressing Done still keeps the user's choice.
/// </summary>
public sealed class FirstRunStartupOffer
{
    private readonly IFirstRunMarker _marker;
    private readonly IStartWithWindowsEntry _entry;

    public FirstRunStartupOffer(IFirstRunMarker marker, IStartWithWindowsEntry entry)
    {
        _marker = marker;
        _entry = entry;
    }

    /// <summary>Whether the offer should be shown (first run only).</summary>
    public bool ShouldOffer => !_marker.HasCompletedFirstRun;

    /// <summary>Current start-with-Windows state, for the toggle's initial value.</summary>
    public bool IsStartWithWindowsEnabled => _entry.IsEnabled;

    /// <summary>Apply the user's toggle choice to the start-with-Windows entry.</summary>
    public void ApplyStartWithWindows(bool enabled) => _entry.SetEnabled(enabled);

    /// <summary>Record that the offer was made, so it is not shown again.</summary>
    public void MarkOffered() => _marker.MarkFirstRunComplete();
}