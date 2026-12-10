using System.Runtime.ExceptionServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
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

    // ---------- hand-check r5b (ticket #8): the static-ellipsis safety net ----------
    //
    // The user's report: a borderline name ("Samsung SSD 990 EVO Plus 2TB")
    // clipped at the slot edge instead of fitting. Two guarantees follow:
    // (1) the card head reclaims enough px that borderline names FIT at the
    // default geometry (verified by measurement, not by these tests - font
    // metrics are not unit-testable); (2) whatever the geometry, the REST
    // state always trims at a character boundary with an ellipsis - never a
    // mid-glyph hard clip. The tests below pin (2) on a real control: the
    // inner TextBlock carries TextTrimming.CharacterEllipsis at rest, the
    // hover roll (and its ease-back) is the only untrimmed state, and every
    // path home ends trimmed again. WPF elements need an STA thread.

    private static void RunOnStaThread(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure != null)
        {
            ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }

    [Fact]
    public void TheRestStateTrimsAtCharacterBoundaryWithAnEllipsis()
    {
        RunOnStaThread(() =>
        {
            var marquee = new MarqueeText { Text = "Samsung SSD 990 EVO Plus 2TB" };

            // At rest the inner TextBlock trims with the character ellipsis
            // (no wrap: a hard clip mid-glyph is the failure mode to pin out).
            Assert.Equal(TextTrimming.CharacterEllipsis, marquee.InnerText.TextTrimming);
            Assert.Equal(TextWrapping.NoWrap, marquee.InnerText.TextWrapping);
        });
    }

    [Fact]
    public void TextChangesNeverLeaveTheRestStateUntrimmed()
    {
        RunOnStaThread(() =>
        {
            var marquee = new MarqueeText();
            marquee.Text = "Samsung SSD 990 EVO Plus 2TB";
            Assert.Equal(TextTrimming.CharacterEllipsis, marquee.InnerText.TextTrimming);

            marquee.Text = "";
            Assert.Equal(TextTrimming.CharacterEllipsis, marquee.InnerText.TextTrimming);

            marquee.Text = "An extremely long model name that overflows any slot imaginable";
            Assert.Equal(TextTrimming.CharacterEllipsis, marquee.InnerText.TextTrimming);
        });
    }

    [Fact]
    public void HoverOnAFittingNameStaysTrimmedAndStill()
    {
        RunOnStaThread(() =>
        {
            // No explicit Width: the arrange rect alone drives the slot size,
            // exactly as a grid column arranges the marquee.
            var marquee = new MarqueeText { Text = "Samsung SSD 990 EVO Plus 2TB" };
            marquee.Measure(new Size(400, 24));
            marquee.Arrange(new Rect(0, 0, 400, 24)); // the name fits the slot

            // Hover a name that fits: the gate stays closed - the rest trim
            // is never dropped for a name with nothing to reveal.
            marquee.BeginHoverRoll();
            Assert.Equal(TextTrimming.CharacterEllipsis, marquee.InnerText.TextTrimming);

            marquee.EndHoverRoll();
            Assert.Equal(TextTrimming.CharacterEllipsis, marquee.InnerText.TextTrimming);
        });
    }

    [Fact]
    public void TheHoverRollCycleEndsBackAtTheEllipsisTrim()
    {
        RunOnStaThread(() =>
        {
            var marquee = new MarqueeText
            {
                Text = "Samsung SSD 990 EVO Plus 2TB - an extremely long model name",
            };
            marquee.Measure(new Size(120, 24));
            marquee.Arrange(new Rect(0, 0, 120, 24)); // slot 120 -> overflows

            // Hover an overflowing name: the roll opens - the full text is
            // shown untrimmed (that is the reveal; the clip carries it).
            marquee.BeginHoverRoll();
            Assert.Equal(TextTrimming.None, marquee.InnerText.TextTrimming);

            // Let the roll move, then leave: the ease-back glides home
            // untrimmed...
            Thread.Sleep(60);
            marquee.TickForTesting();
            marquee.EndHoverRoll();
            Assert.Equal(TextTrimming.None, marquee.InnerText.TextTrimming);

            // ...and once home (the return duration has passed), the rest
            // trim is back - the cycle never parks untrimmed.
            Thread.Sleep(300);
            marquee.TickForTesting();
            Assert.Equal(TextTrimming.CharacterEllipsis, marquee.InnerText.TextTrimming);
        });
    }

    [Fact]
    public void AGeometryChangeThatMakesTheNameFitClosesTheGateAndRetrim()
    {
        RunOnStaThread(() =>
        {
            var marquee = new MarqueeText { Text = "Samsung SSD 990 EVO Plus 2TB" };
            marquee.Measure(new Size(120, 24));
            marquee.Arrange(new Rect(0, 0, 120, 24)); // overflows

            marquee.BeginHoverRoll();
            Assert.Equal(TextTrimming.None, marquee.InnerText.TextTrimming); // rolling

            // The window widens (resize re-arranges the card): the layout
            // pass raises SizeChanged and the control recomputes by itself -
            // the name now fits, so the rest trim returns at once, even
            // mid-roll. (A directly-arranged element needs the explicit
            // UpdateLayout to run that layout pass - a real window does it
            // for free.)
            marquee.Arrange(new Rect(0, 0, 400, 24));
            marquee.UpdateLayout();
            Assert.Equal(TextTrimming.CharacterEllipsis, marquee.InnerText.TextTrimming);
        });
    }
}