using SsdWatchdog.Smart;

namespace SsdWatchdog.Tests;

/// <summary>
/// The Simple view's switched-off notice action-state decision (ticket
/// #12's refinement, the spinner round): the [Enable] button shows when the
/// notice shows and no Enable action is in progress; the small spinner
/// shows IN PLACE OF the button while one is. The decision is the row VM's
/// pure seam (<see cref="DriveRowViewModel.SmartEnableActionFor"/>), the
/// same shape the Advanced cards' factory makes - pinned here without a
/// window. The spinner's RENDERING (both views) is verified by the probe +
/// UIA captures; the copy itself is WearCopyTests' territory.
/// </summary>
public class DriveRowSmartEnableTests
{
    private static WearInfo SwitchedOff(string device = "/dev/sdb") => new(
        SmartAvailable: false,
        Source: WearSource.None,
        PercentOfRatedEndurance: null,
        WrittenTb: null,
        RatedTbwTb: null,
        HealthPassed: null,
        PowerOnHours: null,
        TemperatureC: null,
        ReallocatedSectors: null,
        PendingSectors: null,
        UncorrectableSectors: null,
        SpareAvailablePercent: null,
        ModelName: "ST4000DM004-2CV104",
        SmartSupport: SmartSupportState.Disabled,
        DeviceName: device,
        TypeHint: "sat");

    private static WearInfo Readable() => new(
        SmartAvailable: true,
        Source: WearSource.CuratedEndurance,
        PercentOfRatedEndurance: 3.2,
        WrittenTb: null,
        RatedTbwTb: null,
        HealthPassed: true,
        PowerOnHours: null,
        TemperatureC: null,
        ReallocatedSectors: 0,
        PendingSectors: 0,
        UncorrectableSectors: 0,
        SpareAvailablePercent: null,
        ModelName: "Samsung SSD 980 PRO 1TB",
        SmartSupport: SmartSupportState.Enabled,
        DeviceName: "/dev/sda",
        TypeHint: null);

    [Fact]
    public void TheSwitchedOffNoticeShowsTheButtonWhenNoActionIsInProgress()
    {
        var (showButton, showSpinner) = DriveRowViewModel.SmartEnableActionFor(
            SwitchedOff(), device => false);

        Assert.True(showButton);
        Assert.False(showSpinner);
    }

    [Fact]
    public void TheSwitchedOffNoticeSwapsTheButtonForTheSpinnerWhileAnActionIsInProgress()
    {
        // The user's round: after clicking Enable the button is GONE and the
        // spinner takes its place - the sentence stays, nothing else joins.
        var (showButton, showSpinner) = DriveRowViewModel.SmartEnableActionFor(
            SwitchedOff("/dev/sdb"), device => device == "/dev/sdb");

        Assert.False(showButton);
        Assert.True(showSpinner);
    }

    [Fact]
    public void AnActionInProgressOnAnotherDeviceLeavesThisRowsButton()
    {
        // The state is per device: one drive's in-flight Enable never swaps
        // another drive's button.
        var (showButton, showSpinner) = DriveRowViewModel.SmartEnableActionFor(
            SwitchedOff("/dev/sdb"), device => device == "/dev/sdc");

        Assert.True(showButton);
        Assert.False(showSpinner);
    }

    [Fact]
    public void AReadableRowHasNeitherButtonNorSpinner()
    {
        // No switched-off notice: neither ever shows - even while some
        // device's action is "in progress" (the state can only outlive the
        // notice by a publish or two; the line never spins on real data).
        var (showButton, showSpinner) = DriveRowViewModel.SmartEnableActionFor(
            Readable(), _ => true);

        Assert.False(showButton);
        Assert.False(showSpinner);
    }

    [Fact]
    public void AGenericReadFailureHasNeitherButtonNorSpinner()
    {
        // The button belongs to the switched-off notice ONLY (the existing
        // contract): a genuine read failure keeps its graceful line, no
        // action - spinner round included.
        var genericUnreadable = SwitchedOff() with { SmartSupport = SmartSupportState.Unknown };

        var (showButton, showSpinner) = DriveRowViewModel.SmartEnableActionFor(
            genericUnreadable, _ => true);

        Assert.False(showButton);
        Assert.False(showSpinner);
    }

    [Fact]
    public void ANullWearOrANullResolverNeverShowsEither()
    {
        // Before the first SMART sample there is no wear info; a null
        // resolver means "never in progress" - the button stays the notice's
        // quiet default.
        var (nullWearButton, nullWearSpinner) = DriveRowViewModel.SmartEnableActionFor(null, _ => true);
        Assert.False(nullWearButton);
        Assert.False(nullWearSpinner);

        var (nullResolverButton, nullResolverSpinner) = DriveRowViewModel.SmartEnableActionFor(SwitchedOff(), null);
        Assert.True(nullResolverButton);
        Assert.False(nullResolverSpinner);
    }
}
