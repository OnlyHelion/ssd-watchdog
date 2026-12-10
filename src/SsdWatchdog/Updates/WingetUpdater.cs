using System.ComponentModel;
using System.Diagnostics;

namespace SsdWatchdog.Updates;

/// <summary>
/// The winget side of the update handoff (ticket #28): a read-only presence
/// probe and the upgrade handoff for a winget-managed install.
///
/// Launch shape (the SmartEnableLauncher precedent): the PURE parts are the
/// argument shaping and the output classification - both unit-tested. The
/// adapters (running winget) are manual-verified only: no test ever runs
/// winget. The upgrade runs in a visible console window - the handoff is the
/// user's to watch and confirm; the app never patches itself and never
/// retries a cancelled or failed handoff automatically.
/// </summary>
public static class WingetUpdater
{
    /// <summary>
    /// The winget package id (README; microsoft/winget-pkgs#502675). Both the
    /// probe and the upgrade address it exactly (<c>-e --id</c>).
    /// </summary>
    public const string PackageId = "OnlyHelion.SSDWatchdog";

    /// <summary>
    /// How long the read-only probe may take before the app gives up on an
    /// answer (a hung winget must never hold the notice hostage).
    /// </summary>
    internal static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(30);

    /// <summary>Pure: the arguments of the read-only presence probe.</summary>
    public static string BuildListArguments() => $"-e --id {PackageId}";

    /// <summary>Pure: the arguments of the upgrade handoff.</summary>
    public static string BuildUpgradeArguments() => $"-e --id {PackageId}";

    /// <summary>
    /// Pure: classifies one probe's stdout. The Id column of winget's table
    /// carries the package when it is managed; the criteria-miss message
    /// ("No installed package found matching input criteria.", exit
    /// 0x8A150014 - observed on the dev machine) means it is not. No output
    /// at all: the app cannot know. Any other non-empty output degrades to
    /// NotInstalled - the download handoff is the safe path either way.
    /// </summary>
    public static WingetPresence ClassifyList(string? output)
    {
        if (string.IsNullOrWhiteSpace(output))
        {
            return WingetPresence.Unavailable;
        }

        return output.Contains(PackageId, StringComparison.OrdinalIgnoreCase)
            ? WingetPresence.Installed
            : WingetPresence.NotInstalled;
    }

    /// <summary>
    /// Adapter (manual-verified only - no test ever runs winget): runs the
    /// read-only presence probe and classifies its output. Never throws: a
    /// missing winget CLI, a probe failure, or a hang all resolve to
    /// <see cref="WingetPresence.Unavailable"/> - the download handoff
    /// covers every "cannot know" case. An app-shutdown cancellation
    /// propagates, like every other non-answer in the check's pipeline.
    /// </summary>
    public static async Task<WingetPresence> DetectPresenceAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var process = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = "winget",
                    Arguments = BuildListArguments(),
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                },
            };
            process.Start();

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(ProbeTimeout);

            // Read before waiting: the table (or the miss message) is stdout.
            var output = await process.StandardOutput.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            return ClassifyList(output);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // The probe hung past ProbeTimeout: no answer, not an error.
            return WingetPresence.Unavailable;
        }
        catch (OperationCanceledException)
        {
            // App shutting down mid-probe: propagate, like every non-answer.
            throw;
        }
        catch (Exception)
        {
            // winget CLI missing (Win32Exception/FileNotFound/...) or the
            // probe failed: cannot know - the download handoff covers it.
            return WingetPresence.Unavailable;
        }
    }

    /// <summary>
    /// Adapter (manual-verified only): hands one upgrade off to winget in a
    /// visible console window - the user watches the handoff and confirms
    /// anything it asks. Never throws: the outcome is classified (the
    /// UAC-cancel branch included) and anything but
    /// <see cref="HandoffLaunchOutcome.Launched"/> lets the caller degrade
    /// to the download handoff. The handoff is never retried automatically.
    /// </summary>
    public static HandoffLaunchOutcome LaunchUpgrade()
    {
        try
        {
            using Process? process = Process.Start(new ProcessStartInfo
            {
                FileName = "winget",
                Arguments = BuildUpgradeArguments(),
                UseShellExecute = true, // a visible console window: the handoff is the user's
            });
            return HandoffLaunchOutcome.Launched;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[ssd-watchdog] winget upgrade handoff failed: {ex.Message}");
            return UpdateHandoff.ClassifyLaunchOutcome(ex);
        }
    }
}