namespace SsdWatchdog.Detection;

/// <summary>
/// One allowlist entry (ticket #7): a known-normal writer the user has
/// vouched for. <paramref name="Name"/> is the process name as typed (matched
/// case-insensitively against the PDH instance base name after normalisation -
/// see <see cref="Allowlist"/>); <paramref name="Path"/>, when given, is the
/// full image path the writer must resolve to before it is suppressed (defends
/// against a different executable wearing the same name); <paramref name="Note"/>
/// is human-only context (shown nowhere in v1; the file is the audit surface).
/// </summary>
/// <param name="Name">Process name (with or without ".exe"; "#N" suffixes never apply to entries).</param>
/// <param name="Path">Optional full image path for verification; blank means name-only matching.</param>
/// <param name="Note">Optional human context for the file's auditor.</param>
public sealed record AllowlistEntry(string Name, string? Path = null, string? Note = null);