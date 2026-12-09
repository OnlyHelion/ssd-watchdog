using System.Runtime.InteropServices;
using System.Text;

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

    /// <summary>
    /// Opens a handle to a process with limited query information - enough
    /// for <see cref="QueryFullProcessImageName"/> and granted without
    /// elevation for the processes a per-user tray app watches (ticket #7:
    /// allowlist path verification).
    /// </summary>
    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern IntPtr OpenProcess(
        uint dwDesiredAccess,
        [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle,
        int dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool CloseHandle(IntPtr hObject);

    /// <summary>
    /// Full image path of a process (Unicode). <paramref name="lpdwSize"/> is
    /// the buffer capacity in characters and receives the length written; on
    /// failure with ERROR_INSUFFICIENT_BUFFER it receives the required size.
    /// </summary>
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool QueryFullProcessImageName(
        IntPtr hProcess,
        int dwFlags,
        StringBuilder lpExeName,
        ref int lpdwSize);
}