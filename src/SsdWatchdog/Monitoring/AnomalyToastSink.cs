using System.Diagnostics;
using Microsoft.Toolkit.Uwp.Notifications;
using SsdWatchdog.Detection;

namespace SsdWatchdog.Monitoring;

/// <summary>
/// Delivers anomaly toasts (Microsoft.Toolkit.Uwp.Notifications, ADR-0001).
///
/// Unpackaged-WPF requirement: the process must carry an AppUserModelID
/// before any toast is created. App.OnStartup calls
/// SetCurrentProcessExplicitAppUserModelId(<see cref="AppUserModelId"/>)
/// first thing. (The MS desktop-toast quickstart also describes a Start-menu
/// shortcut carrying System.AppUserModel.ID; the installer ticket owns the
/// shortcut - see the ticket-3 work log for what remains.)
///
/// Defense in depth on "exactly once per incident": the engine emits one
/// alert per incident at the seam; the toast tag (a stable short hash of the
/// incident id) additionally makes any re-shown toast replace the previous
/// one instead of stacking.
///
/// Note: user notification settings (per-app toggle, Focus assist, quiet
/// hours) can still suppress a toast - that is outside the app's control and
/// "not shown" is not treated as failure.
/// </summary>
public sealed class AnomalyToastSink : IAlertSink
{
    /// <summary>
    /// The app's AppUserModelID. Set on the process at startup; the installer
    /// (ticket #9) should also stamp it on the Start-menu shortcut.
    /// </summary>
    public const string AppUserModelId = "OnlyHelion.SsdWatchdog";

    private readonly double _dailyBudgetBytes;

    public AnomalyToastSink(DetectionConfig config)
    {
        _dailyBudgetBytes = config.DailyBudgetBytes;
    }

    public void Deliver(AnomalyAlert alert)
    {
        var incident = alert.Incident;
        string tag = SimpleViewCopy.ToastTag(incident);

        var builder = new ToastContentBuilder();
        if (alert.Signature is { } signature)
        {
            // Signature-confirmed (ticket #4): name the bug and give its one
            // fix action - the toast is immediate, exactly once per incident.
            builder.AddText(SimpleViewCopy.SignatureToastHeadline(signature));
            builder.AddText(SimpleViewCopy.SignatureToastBody(signature));
        }
        else
        {
            builder.AddText(SimpleViewCopy.ToastHeadline(incident));
            builder.AddText(SimpleViewCopy.ToastBody(incident, _dailyBudgetBytes));
        }

        builder.Show(toast =>
        {
            // Max 16 characters each; same tag => replace, not stack.
            toast.Tag = tag;
            toast.Group = tag;
        });

        Debug.WriteLine($"[ssd-watchdog] anomaly toast delivered: {incident.Id}");
    }
}