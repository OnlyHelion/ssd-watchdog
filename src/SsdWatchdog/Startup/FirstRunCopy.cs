namespace SsdWatchdog.Startup;

/// <summary>
/// Plain-language copy for the first-run "start with Windows" dialog
/// (ticket 9). Same rules as the Simple view copy: no jargon, calm tone.
/// </summary>
public static class FirstRunCopy
{
    public const string Heading = "Welcome to SSD Watchdog";

    public const string Question =
        "Would you like SSD Watchdog to start automatically when you sign in to Windows?";

    public const string ToggleLabel = "Start SSD Watchdog when I sign in to Windows";

    public const string DoneButton = "Done";

    public const string LaterHint = "You can change this any time from the tray menu.";
}