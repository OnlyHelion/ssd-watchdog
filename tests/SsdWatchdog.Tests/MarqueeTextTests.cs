using SsdWatchdog;
using Xunit;

namespace SsdWatchdog.Tests;

/// <summary>
/// Tests for the hover marquee's pure phase math (hand-check round 2,
/// ticket #8): the roll is hover-gated and overflow-gated in the control,
/// but the offsets themselves are pure functions - the seam the UI
/// verification leans on. The user's contract: static = trimmed clean at
/// the right (never mid-roll), hover = one calm leftward pass, leave = an
/// ease-out glide back to the start.
/// </summary>
public class MarqueeTextTests
{
    [Fact]
    public void OverflowIsTheNaturalWidthMinusTheSlotNeverNegative()
    {
        Assert.Equal(250, MarqueeText.OverflowFor(400, 150));
        Assert.Equal(0, MarqueeText.OverflowFor(150, 150)); // fits exactly
        Assert.Equal(0, MarqueeText.OverflowFor(100, 150)); // fits with slack
        Assert.Equal(0.8, MarqueeText.OverflowFor(150.8, 150), precision: 10);
    }

    [Fact]
    public void TheOverflowGateAbsorbsNoiseButNotRealTruncation()
    {
        // Hand-check r5 (ticket #8): the gate must stay ABOVE sub-pixel
        // layout noise and BELOW real truncation. The r4 spacing change left
        // a genuinely-truncated name (ellipsis showing) 1.89 px over its
        // slot; the old 2 px gate swallowed it and the name stopped rolling
        // on hover. Measured case: natural 188.17 in a 186.28 slot.
        Assert.InRange(MarqueeText.OverflowEpsilon, 0.0, 1.0);
        Assert.True(
            MarqueeText.OverflowFor(188.17, 186.28) > MarqueeText.OverflowEpsilon,
            "a genuinely truncated name must open the hover gate");
        Assert.True(
            MarqueeText.OverflowFor(186.4, 186.28) < MarqueeText.OverflowEpsilon,
            "sub-pixel rounding noise must not open the gate");
    }

    [Fact]
    public void TheRollStartsAtTheBeginningOfTheName()
    {
        // Hover enter: the text sits at the start (the static clipping state
        // shows the same beginning), so the roll never opens mid-name.
        Assert.Equal(0, MarqueeText.RollOffset(0, 250));
        Assert.Equal(0, MarqueeText.RollOffset(-1, 250)); // never negative time
    }

    [Fact]
    public void TheRollRunsAtTheDeclaredSpeedAndHoldsAtTheEnd()
    {
        // 30 px/s: one second of hover moves exactly 30 px...
        Assert.Equal(-30, MarqueeText.RollOffset(1, 300), precision: 10);
        Assert.Equal(-15, MarqueeText.RollOffset(0.5, 60), precision: 10);

        // ...and the pass CLAMPS at the end (the name holds there for as
        // long as the hover lasts - no wrap, no second pass).
        double overflow = 60;
        double travelSeconds = overflow / MarqueeText.PixelsPerSecond;
        Assert.Equal(-overflow, MarqueeText.RollOffset(travelSeconds, overflow), precision: 10);
        Assert.Equal(-overflow, MarqueeText.RollOffset(travelSeconds + 5, overflow), precision: 10);
        Assert.Equal(-overflow, MarqueeText.RollOffset(1000, overflow), precision: 10);
    }

    [Fact]
    public void TheRollIsMonotonicTowardTheEnd()
    {
        // The offset only ever moves left (or holds): the text never
        // jitters back mid-roll.
        double previous = 0;
        for (double t = 0; t <= 4; t += 0.1)
        {
            double offset = MarqueeText.RollOffset(t, 90);
            Assert.InRange(offset, -90 - 1e-9, previous + 1e-9);
            previous = offset;
        }
    }

    [Fact]
    public void NothingToRollMeansNoOffset()
    {
        // A name that fits (or an unknown overflow) never moves.
        Assert.Equal(0, MarqueeText.RollOffset(5, 0));
        Assert.Equal(0, MarqueeText.RollOffset(5, -10));
    }

    [Fact]
    public void TheReturnGlidesHomeAndStopsThere()
    {
        // Leave: from wherever the roll reached, back to the start over the
        // return duration - and exactly home once (no overshoot past 0).
        Assert.Equal(-60, MarqueeText.ReturnOffset(-60, 0, 0.25), precision: 10);
        Assert.Equal(0, MarqueeText.ReturnOffset(-60, 0.25, 0.25), precision: 10);
        Assert.Equal(0, MarqueeText.ReturnOffset(-60, 1, 0.25), precision: 10);
        Assert.Equal(0, MarqueeText.ReturnOffset(-60, 1000, 0.25), precision: 10);
    }

    [Fact]
    public void TheReturnIsAnEaseOutNotASnap()
    {
        // Quadratic ease-out: quick to leave, gentle settling at the start.
        // At half the duration a linear snap would be halfway home; the
        // ease-out has already covered most of it, and early on it moves
        // FASTER than linear (the calm comes from the settle, not the push).
        double halfway = MarqueeText.ReturnOffset(-60, 0.125, 0.25);
        Assert.Equal(-15, halfway, precision: 10); // (1 - 0.5)^2 * -60

        double early = MarqueeText.ReturnOffset(-60, 0.025, 0.25); // t = 0.1
        Assert.True(
            Math.Abs(early) < Math.Abs(-60) * 0.9,
            $"expected more than 10% of the distance covered in the first tenth, got {early}");
        Assert.True(early < halfway && halfway < 0); // monotonic toward 0
    }

    [Fact]
    public void TheReturnWithoutADurationIsInstant()
    {
        Assert.Equal(0, MarqueeText.ReturnOffset(-60, 0.1, 0));
        Assert.Equal(0, MarqueeText.ReturnOffset(-60, 0.1, -1));
    }
}