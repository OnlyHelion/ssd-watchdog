namespace SsdWatchdog.DeepScan;

/// <summary>
/// The Deep-scan process entry modes (ticket #24): which mode the command
/// line selects. The tray app (the normal start) selects <see
/// cref="DeepScanEntryMode.None"/>; the other modes are the mechanism's
/// non-UI paths - the elevated collector, and the headless verification
/// hooks the hardware runs drive the mechanism with directly ("hardware
/// verification may drive the mechanism directly", ticket #24).
/// </summary>
public enum DeepScanEntryMode
{
    /// <summary>The normal tray app (no deep-scan mode).</summary>
    None,

    /// <summary>Collector mode: the app's own binary relaunched elevated,
    /// attributing writes and streaming them to the app's pipe.</summary>
    Collector,

    /// <summary>Headless Enable: drive the Enable flow without a UI (the
    /// verification hook), optionally hosting the session afterwards.</summary>
    Enable,

    /// <summary>Headless Disable: drive the Disable flow without a UI (the
    /// verification hook).</summary>
    Disable,
}

/// <summary>
/// The PURE entry-argument classifier (ticket #24): the composition root's
/// branch decision at the TOP of OnStartup, before any WPF/tray/monitoring
/// init. Matching is case-insensitive (the arguments are typed on a hardware
/// run's command line); the collector mode wins when arguments conflict (the
/// elevated path is never shadowed). The modes' bodies are adapters verified
/// on hardware - this branch decision is the pure part, pinned by
/// SsdWatchdog.Tests.
/// </summary>
public static class DeepScanEntryArgs
{
    /// <summary>The headless Enable hook's argument.</summary>
    public const string EnableArgument = "--deep-scan-enable";

    /// <summary>The headless Disable hook's argument.</summary>
    public const string DisableArgument = "--deep-scan-disable";

    /// <summary>The headless Enable hook's result/trigger file: the host
    /// writes its flow results there, and the harness triggers Disable by
    /// creating it.</summary>
    public const string DisableSentinelArgument = "--disable-sentinel";

    /// <summary>
    /// Pure: which entry mode one argument list selects (None = the normal
    /// tray app).
    /// </summary>
    public static DeepScanEntryMode Classify(IReadOnlyList<string> args)
    {
        foreach (string arg in args)
        {
            if (arg.Equals(DeepScanLauncher.CollectorArgument, StringComparison.OrdinalIgnoreCase))
            {
                return DeepScanEntryMode.Collector;
            }
        }

        foreach (string arg in args)
        {
            if (arg.Equals(EnableArgument, StringComparison.OrdinalIgnoreCase))
            {
                return DeepScanEntryMode.Enable;
            }
        }

        foreach (string arg in args)
        {
            if (arg.Equals(DisableArgument, StringComparison.OrdinalIgnoreCase))
            {
                return DeepScanEntryMode.Disable;
            }
        }

        return DeepScanEntryMode.None;
    }

    /// <summary>
    /// Pure: whether one argument list carries the logon-task registration
    /// flag (the Enable launch's extra flag - the sign-in task's command
    /// deliberately does NOT carry it, or every sign-in would re-register).
    /// </summary>
    public static bool HasRegisterLogonTaskFlag(IReadOnlyList<string> args) =>
        args.Any(arg => arg.Equals(DeepScanLauncher.RegisterLogonTaskArgument, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Pure: the disable-sentinel path of one argument list, or null. Both
    /// shapes read: "--disable-sentinel &lt;path&gt;" (the next token) and
    /// "--disable-sentinel=&lt;path&gt;". An argument with nothing after it
    /// yields null, never a crash.
    /// </summary>
    public static string? TryGetDisableSentinelPath(IReadOnlyList<string> args)
    {
        for (int i = 0; i < args.Count; i++)
        {
            string arg = args[i];
            if (arg.StartsWith(DisableSentinelArgument + "=", StringComparison.OrdinalIgnoreCase))
            {
                string inline = arg[(DisableSentinelArgument.Length + 1)..];
                return inline.Length > 0 ? inline : null;
            }

            if (arg.Equals(DisableSentinelArgument, StringComparison.OrdinalIgnoreCase) && i + 1 < args.Count)
            {
                return args[i + 1];
            }
        }

        return null;
    }
}