using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace SsdWatchdog.Monitoring;

/// <summary>
/// <see cref="IProcessImagePathResolver"/> on PDH + Win32 (ticket #7):
/// "Process\ID Process" maps the instance name to a PID, then
/// OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION) + QueryFullProcessImageName
/// give the full image path. Both are per-user, non-elevated calls - the
/// limited-information access right is deliberately reachable without admin
/// for the processes a tray app watches.
///
/// Thin adapter: no unit surface in v1 (spec: engine-seam-only); its output
/// is verified through the enricher's faked resolver and the launch checks.
/// Resolution is best effort: anything unexpected degrades to null, and the
/// candidate stays unverified (the engine then does not suppress it).
/// </summary>
public sealed class ProcessImagePathResolver : IProcessImagePathResolver
{
    private const string ProcessCategoryName = "Process";
    private const string IdProcessCounterName = "ID Process";

    /// <summary>PROCESS_QUERY_LIMITED_INFORMATION: enough for image-name queries.</summary>
    private const uint ProcessQueryLimitedInformation = 0x1000;

    private const int ErrorInsufficientBuffer = 122;

    public string? Resolve(string instanceName)
    {
        try
        {
            if (!TryGetProcessId(instanceName, out var pid))
            {
                return null;
            }

            return QueryImagePath(pid);
        }
        catch (Exception)
        {
            // Best effort, as documented above.
            return null;
        }
    }

    private static bool TryGetProcessId(string instanceName, out int pid)
    {
        pid = 0;

        try
        {
            // "ID Process" is a base counter: no priming read needed.
            using var counter = new PerformanceCounter(ProcessCategoryName, IdProcessCounterName, instanceName);
            pid = (int)counter.NextValue();
            return pid > 0;
        }
        catch (InvalidOperationException)
        {
            return false; // instance vanished between ticks
        }
    }

    private static string? QueryImagePath(int pid)
    {
        IntPtr handle = NativeMethods.OpenProcess(ProcessQueryLimitedInformation, bInheritHandle: false, pid);
        if (handle == IntPtr.Zero)
        {
            // Access denied (elevated / other-user process) or the process is gone.
            return null;
        }

        try
        {
            // Long paths exceed MAX_PATH; grow the buffer once if needed.
            var capacity = 1024;
            var buffer = new StringBuilder(capacity);
            var size = capacity;
            if (!NativeMethods.QueryFullProcessImageName(handle, dwFlags: 0, buffer, ref size))
            {
                if (Marshal.GetLastWin32Error() != ErrorInsufficientBuffer || size <= capacity)
                {
                    return null;
                }

                buffer = new StringBuilder(size);
                size = buffer.Capacity;
                if (!NativeMethods.QueryFullProcessImageName(handle, dwFlags: 0, buffer, ref size))
                {
                    return null;
                }
            }

            var path = buffer.ToString(0, size);
            return path.Length > 0 ? path : null;
        }
        finally
        {
            NativeMethods.CloseHandle(handle);
        }
    }
}