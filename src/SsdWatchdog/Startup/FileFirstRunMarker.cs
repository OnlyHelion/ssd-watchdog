using System.IO;

namespace SsdWatchdog.Startup;

/// <summary>
/// First-run marker as a file under %LOCALAPPDATA%\SSD Watchdog - per-user,
/// no elevation, and it keeps any future per-user app data in one place.
/// Best effort: if the marker cannot be written, the offer simply appears
/// again next run (the safe direction).
/// </summary>
public sealed class FileFirstRunMarker : IFirstRunMarker
{
    private static string MarkerPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "SSD Watchdog",
        "first-run-complete");

    public bool HasCompletedFirstRun => File.Exists(MarkerPath);

    public void MarkFirstRunComplete()
    {
        try
        {
            var path = MarkerPath;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, DateTime.Now.ToString("O") + Environment.NewLine);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best effort, as documented above.
        }
    }
}