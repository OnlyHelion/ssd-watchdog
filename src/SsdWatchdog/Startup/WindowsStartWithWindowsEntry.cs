using Microsoft.Win32;

namespace SsdWatchdog.Startup;

/// <summary>
/// Start-with-Windows via the per-user HKCU Run key - no elevation required,
/// matching the spec's per-user install decision. The value is the quoted
/// path to the running executable (Environment.ProcessPath is correct for
/// single-file publishes, where Assembly.Location is empty).
/// </summary>
public sealed class WindowsStartWithWindowsEntry : IStartWithWindowsEntry
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "SSD Watchdog";

    public bool IsEnabled
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath);
            return key?.GetValue(ValueName) is string { Length: > 0 };
        }
    }

    public void SetEnabled(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath);
        if (enabled)
        {
            var exePath = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(exePath))
            {
                key.SetValue(ValueName, $"\"{exePath}\"");
            }
        }
        else if (key.GetValue(ValueName) is not null)
        {
            key.DeleteValue(ValueName);
        }
    }
}