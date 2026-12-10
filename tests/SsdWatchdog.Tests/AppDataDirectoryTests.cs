using SsdWatchdog;

namespace SsdWatchdog.Tests;

/// <summary>
/// The app data directory's PURE resolution (ticket #24's scratch isolation):
/// the SSD_WATCHDOG_DATA_DIR environment override redirects the app's
/// per-user data home (config file, database, first-run marker) so hardware
/// verification runs never touch the installed app's data. The environment
/// read itself is an adapter one-liner; the decision it feeds is pinned here.
/// </summary>
public class AppDataDirectoryTests
{
    [Fact]
    public void TheEnvironmentVariableNameIsTheScratchIsolationsKnob()
    {
        // The hardware runs set this to a scratch directory; the name is part
        // of the verification harness's contract.
        Assert.Equal("SSD_WATCHDOG_DATA_DIR", AppDataDirectory.EnvironmentVariableName);
    }

    [Fact]
    public void WithoutAnOverrideTheDefaultPerUserHomeIsUsed()
    {
        // The production location: %LOCALAPPDATA%\SSD Watchdog - per-user, no
        // elevation, non-roaming (the installed app's home, ticket #7).
        string expected = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SSD Watchdog");

        Assert.Equal(expected, AppDataDirectory.Resolve(overrideDirectory: null));
        Assert.Equal(expected, AppDataDirectory.Resolve(overrideDirectory: ""));
        Assert.Equal(expected, AppDataDirectory.Resolve(overrideDirectory: "   "));
    }

    [Fact]
    public void AnOverrideRedirectsTheDataHome()
    {
        // A set override wins verbatim (the scratch directory the harness
        // points at; no trimming games - the value is used as given).
        Assert.Equal(
            @"C:\scratch\ssd-watchdog",
            AppDataDirectory.Resolve(overrideDirectory: @"C:\scratch\ssd-watchdog"));
    }
}