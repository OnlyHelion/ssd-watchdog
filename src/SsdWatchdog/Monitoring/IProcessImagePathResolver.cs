namespace SsdWatchdog.Monitoring;

/// <summary>
/// Resolves the full image path of a process (ticket #7: allowlist path
/// verification). Implementations never throw - a process that cannot be
/// resolved simply yields null, and the caller leaves the candidate
/// unverified (the engine then does not suppress it).
/// </summary>
public interface IProcessImagePathResolver
{
    /// <summary>
    /// The full image path of the process behind a PDH instance name
    /// (e.g. "chrome#1"), or null when it cannot be resolved (instance gone,
    /// access denied, ...).
    /// </summary>
    string? Resolve(string instanceName);
}