namespace SsdWatchdog.Config;

/// <summary>
/// The Deep-scan section of the config (ticket #24): the opt-in enable state.
/// Deep scan is OFF until the user explicitly enables it (spec: "Deep scan is
/// off until enabled"; user story 1) - the one knob here is that persisted
/// choice, written additively by the Enable/Disable flows (the SaveViewMode
/// precedent: user state lives in the same plain-JSON file the admin edits).
/// Additive like every other section - a missing file, section, or key keeps
/// the built-in default (off), so an admin's existing file upgrades cleanly.
/// </summary>
/// <param name="Enabled">Whether Deep scan attribution is enabled (the collector + logon task lifecycle).</param>
public sealed record DeepScanConfig(bool Enabled)
{
    /// <summary>The built-in default: off (opt-in).</summary>
    public static DeepScanConfig Defaults { get; } = new(false);
}