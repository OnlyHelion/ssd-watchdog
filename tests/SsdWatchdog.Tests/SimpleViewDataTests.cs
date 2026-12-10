using SsdWatchdog;
using SsdWatchdog.Detection;
using Xunit;

namespace SsdWatchdog.Tests;

/// <summary>
/// Tests for the Simple view's budget-problem placement seam (ticket #27):
/// the pure shaping of the open daily-budget episodes plus the engine's
/// attribution projection into the Simple view's nested rows (under the top
/// drive's row) and the residual list (today's copy + the discovery hint).
/// The XAML is verified by hand/UI automation (the view precedent);
/// everything here is plain logic over the same immutable payload the
/// monitor thread publishes.
/// </summary>
public class SimpleViewDataTests
{
    private static IncidentEpisode BudgetEpisode(string subject, bool open = true) =>
        SmartFixtures.Episode(
            IncidentKind.DailyBudgetExceeded,
            subject: subject,
            drive: null,
            topWriter: subject,
            dismissedUtc: open ? null : new DateTimeOffset(2026, 12, 9, 15, 0, 0, TimeSpan.Zero));

    private static ProcessAttribution ChromeAttribution =>
        new(
            "chrome",
            [new VolumeTotal("E:", 11_800_000_000), new VolumeTotal("C:", 2_400_000_000)],
            [new FileTotal(@"E:\pak.dat", 11_800_000_000)]);

    // ---------- with data: name the top drive, nest under its row ----------

    [Fact]
    public void BudgetProblemWithAttributionNestsUnderTheTopDriveRow()
    {
        // The ticket's with-data state: the problem names the top drive (the
        // biggest volume first) and nests under that drive's row. The figure
        // is the process's attributed TOTAL (11.8 + 2.4 = 14.2 GB), plain
        // language, no hint line (the hint is the no-data case's).
        var placement = SimpleViewData.BuildBudgetProblems(
            [BudgetEpisode("chrome")],
            [ChromeAttribution],
            ["C:", "E:"]);

        var nested = Assert.Single(placement.NestedByDrive);
        Assert.Equal("E:", nested.Key);
        var row = Assert.Single(nested.Value);
        Assert.Equal("chrome wrote 14.2 GB, mostly to E:", row.Title);
        Assert.Null(row.Hint);
        Assert.Empty(placement.Residual);
    }

    [Fact]
    public void BudgetProblemJoinAndDriveMatchAreCaseInsensitive()
    {
        // The join between the episode's subject (the PDH instance name) and
        // the attribution window's key, and the drive's row lookup: the same
        // case-insensitive convention as every other process-name/drive join
        // in the app.
        var placement = SimpleViewData.BuildBudgetProblems(
            [BudgetEpisode("Chrome")],
            [new ProcessAttribution(
                "CHROME",
                [new VolumeTotal("e:", 2_000_000_000)],
                [])],
            ["E:"]);

        var nested = Assert.Single(placement.NestedByDrive);
        Assert.Equal("e:", nested.Key);
        // The nested lookup stays case-insensitive (the row's drive and the
        // attribution's drive may differ in case; the join must still hold).
        var lookupRow = Assert.Single(placement.NestedByDrive["E:"]);
        var row = Assert.Single(nested.Value);
        Assert.Same(row, lookupRow);
        Assert.Equal("Chrome wrote 2.0 GB, mostly to e:", row.Title);
    }

    [Fact]
    public void BudgetProblemJoinCopesWithTheInstanceSuffix()
    {
        // The code-review fix's mirror of #26's join coping: the budget
        // episode's subject carries the PDH instance form ("chrome#23") while
        // the attribution window's keys are the collector's base names
        // ("chrome"). The join normalises the subject the same way the
        // Advanced timeline does - so a suffixed subject still fires the
        // drive mention and nests under the top drive's row (the copy keeps
        // the subject as the engine saw it; the app presents raw instance
        // names everywhere else too).
        var placement = SimpleViewData.BuildBudgetProblems(
            [BudgetEpisode("chrome#23")],
            [ChromeAttribution],
            ["C:", "E:"]);

        var nested = Assert.Single(placement.NestedByDrive);
        Assert.Equal("E:", nested.Key);
        var row = Assert.Single(nested.Value);
        Assert.Equal("chrome#23 wrote 14.2 GB, mostly to E:", row.Title);
        Assert.Null(row.Hint);
        Assert.Empty(placement.Residual);
    }

    [Fact]
    public void BudgetProblemJoinDoesNotOverJoinADifferentProcess()
    {
        // The coping's boundary: normalising the instance suffix must not
        // join a genuinely DIFFERENT process - "chrome#23" normalises to
        // "chrome", which is not "chromium". The row keeps today's copy +
        // the hint (the no-data fallback), never a wrong drive mention.
        var placement = SimpleViewData.BuildBudgetProblems(
            [BudgetEpisode("chrome#23")],
            [new ProcessAttribution(
                "chromium",
                [new VolumeTotal("E:", 9_000_000_000)],
                [])],
            ["C:", "E:"]);

        Assert.Empty(placement.NestedByDrive);
        var row = Assert.Single(placement.Residual);
        Assert.Equal("chrome#23 has written more than its usual amount today.", row.Title);
        Assert.NotNull(row.Hint);
    }

    // ---------- without data: today's copy + the discovery hint ----------

    [Fact]
    public void BudgetProblemWithoutAttributionKeepsTodaysCopyPlusTheHint()
    {
        // The ticket's no-data state: today's copy (the tested plain-language
        // problem wording) + the one-line Deep scan discovery hint, in the
        // residual list - there is no drive to nest under.
        var placement = SimpleViewData.BuildBudgetProblems(
            [BudgetEpisode("chrome")],
            [],
            ["C:", "E:"]);

        Assert.Empty(placement.NestedByDrive);
        var row = Assert.Single(placement.Residual);
        Assert.Equal("chrome has written more than its usual amount today.", row.Title);
        Assert.Equal("Deep scan in the Advanced view shows which files.", row.Hint);
    }

    [Fact]
    public void BudgetProblemWithNoWindowDataFallsBackTheSameWay()
    {
        // Partial data falls back cleanly (the #25 fallback precedent): an
        // attribution entry with no volumes, or no entry for the process at
        // all, both keep today's copy + the hint.
        var noVolumes = SimpleViewData.BuildBudgetProblems(
            [BudgetEpisode("chrome")],
            [new ProcessAttribution("chrome", [], [])],
            ["C:", "E:"]);
        var otherProcess = SimpleViewData.BuildBudgetProblems(
            [BudgetEpisode("chrome")],
            [new ProcessAttribution(
                "backup",
                [new VolumeTotal("E:", 1_000_000_000)],
                [])],
            ["C:", "E:"]);

        foreach (SimpleViewBudgetProblems placement in new[] { noVolumes, otherProcess })
        {
            Assert.Empty(placement.NestedByDrive);
            var row = Assert.Single(placement.Residual);
            Assert.Equal("chrome has written more than its usual amount today.", row.Title);
            Assert.NotNull(row.Hint);
        }
    }

    [Fact]
    public void BudgetProblemWithUnknownTopDriveFallsBackTheSameWay()
    {
        // The top volume carries no drive letter (a UNC/rootless path):
        // attribution degrades to unknown, never to a wrong drive - the row
        // cannot name a drive, so it keeps today's copy + the hint.
        var placement = SimpleViewData.BuildBudgetProblems(
            [BudgetEpisode("chrome")],
            [new ProcessAttribution(
                "chrome",
                [new VolumeTotal(null, 5_000_000_000)],
                [])],
            ["C:", "E:"]);

        Assert.Empty(placement.NestedByDrive);
        var row = Assert.Single(placement.Residual);
        Assert.Equal("chrome has written more than its usual amount today.", row.Title);
        Assert.NotNull(row.Hint);
    }

    [Fact]
    public void BudgetProblemWhoseDriveHasNoRowStaysResidualWithTheDriveMention()
    {
        // The honest-fallback precedent (the named problems' residual panel):
        // a known top drive the row list does not carry cannot nest - the
        // drive mention is real data, so the row keeps it (no hint) in the
        // residual list rather than dropping silently.
        var placement = SimpleViewData.BuildBudgetProblems(
            [BudgetEpisode("chrome")],
            [new ProcessAttribution(
                "chrome",
                [new VolumeTotal("F:", 3_000_000_000)],
                [])],
            ["C:", "E:"]);

        Assert.Empty(placement.NestedByDrive);
        var row = Assert.Single(placement.Residual);
        Assert.Equal("chrome wrote 3.0 GB, mostly to F:", row.Title);
        Assert.Null(row.Hint);
    }

    // ---------- scope: which episodes project ----------

    [Fact]
    public void OnlyOpenBudgetEpisodesProject()
    {
        // Incidents persist until dismissed: a dismissed budget problem is
        // history (the timeline keeps it), never a Simple-view problem. Other
        // kinds are not budget problems and never project here.
        var placement = SimpleViewData.BuildBudgetProblems(
            [
                BudgetEpisode("chrome", open: false),
                SmartFixtures.Episode(
                    IncidentKind.SustainedIdleWrite, subject: "C:", drive: "C:", topWriter: "chrome"),
                SmartFixtures.Episode(
                    IncidentKind.SignatureMatch, subject: "chrome", drive: null, topWriter: "chrome"),
            ],
            [ChromeAttribution],
            ["C:", "E:"]);

        Assert.Empty(placement.NestedByDrive);
        Assert.Empty(placement.Residual);
    }

    [Fact]
    public void EmptyTimelineProjectsNothing()
    {
        var placement = SimpleViewData.BuildBudgetProblems([], [ChromeAttribution], ["C:", "E:"]);

        Assert.Empty(placement.NestedByDrive);
        Assert.Empty(placement.Residual);
    }

    // ---------- multiple problems: placement + order ----------

    [Fact]
    public void MultipleBudgetProblemsSplitByDataAndKeepTimelineOrder()
    {
        // Newest first (the timeline's order): chrome carries data and nests
        // under E:; backup has none and stays residual - both visible, order
        // preserved within each placement.
        var placement = SimpleViewData.BuildBudgetProblems(
            [BudgetEpisode("chrome"), BudgetEpisode("backup"), BudgetEpisode("msedge")],
            [ChromeAttribution],
            ["C:", "E:"]);

        var chrome = Assert.Single(placement.NestedByDrive["E:"]);
        Assert.Equal("chrome wrote 14.2 GB, mostly to E:", chrome.Title);

        Assert.Equal(2, placement.Residual.Count);
        Assert.Equal("backup has written more than its usual amount today.", placement.Residual[0].Title);
        Assert.Equal("msedge has written more than its usual amount today.", placement.Residual[1].Title);
    }
}