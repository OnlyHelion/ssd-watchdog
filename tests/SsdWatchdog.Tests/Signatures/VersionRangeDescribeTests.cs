using SsdWatchdog.Signatures;

namespace SsdWatchdog.Tests.Signatures;

/// <summary>
/// The affected-range description for the Advanced view's Exposure table
/// (ticket #8): the feed's version-range specs rendered as plain text. Pure
/// formatting - the matcher's semantics are tested in the engine tests.
/// </summary>
public class VersionRangeDescribeTests
{
    [Fact]
    public void BoundsFormReadsAsAMinToMaxRange() =>
        Assert.Equal(
            "621.14 - 621.24",
            new VersionRangeSpec { Min = "621.14", Max = "621.24" }.Describe());

    [Fact]
    public void FloatPrefixReadsAsAWildcardLine() =>
        Assert.Equal("26.10.x", new VersionRangeSpec { FloatPrefix = "26.10." }.Describe());

    [Fact]
    public void SingleVersionRangeNamesTheVersion() =>
        Assert.Equal(
            "32.0.21045.16010",
            new VersionRangeSpec { Min = "32.0.21045.16010", Max = "32.0.21045.16010" }.Describe());

    [Fact]
    public void OpenEndedRangesNameTheirBound()
    {
        Assert.Equal("621.14 and later", new VersionRangeSpec { Min = "621.14" }.Describe());
        Assert.Equal("up to 621.24", new VersionRangeSpec { Max = "621.24" }.Describe());
    }

    [Fact]
    public void AnEmptyRangeSaysAnyVersion() =>
        Assert.Equal("any version", new VersionRangeSpec().Describe());
}