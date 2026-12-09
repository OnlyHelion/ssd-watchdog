using System.Runtime.InteropServices;

namespace SsdWatchdog.Monitoring;

/// <summary>
/// Win32 entry points used by the monitoring adapters. All are per-user,
/// non-elevated calls (core detection needs no admin rights).
/// </summary>
internal static class NativeMethods
{
    [StructLayout(LayoutKind.Sequential)]
    public struct LASTINPUTINFO
    {
        public uint cbSize;

        /// <summary>Tick count of the last keyboard/mouse event (32-bit GetTickCount).</summary>
        public uint dwTime;
    }

    /// <summary>
    /// Time of the last input event in this session (session-local: correct for
    /// a tray app running in the user session, wrong for a session-0 service).
    /// </summary>
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetLastInputInfo(ref LASTINPUTINFO plii);

    /// <summary>
    /// Sets the explicit AppUserModelID for the current process - required for
    /// desktop toasts from an unpackaged app (see
    /// https://learn.microsoft.com/en-us/windows/win32/shell/quickstart-sending-desktop-toast).
    /// Call before creating any notification.
    /// NOTE: the shell32 export is spelled "...AppUserModelID" (capital ID);
    /// the C# name keeps the docs' lowercase style via EntryPoint.
    /// </summary>
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SetCurrentProcessExplicitAppUserModelID")]
    public static extern int SetCurrentProcessExplicitAppUserModelId([MarshalAs(UnmanagedType.LPWStr)] string appID);
}