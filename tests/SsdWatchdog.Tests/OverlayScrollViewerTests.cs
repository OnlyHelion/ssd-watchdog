using SsdWatchdog;
using Xunit;

namespace SsdWatchdog.Tests;

/// <summary>
/// Tests for the auto-hiding edge scrollbar's pure decision (hand-check
/// round 5, ticket #2 - the user: "goes invisi when not in use"). The fade
/// animation and the mouse/wheel wiring live in the control; the SHOW/HIDE
/// decision itself is pure - the seam the UI verification leans on: visible
/// while the mouse is in the edge strip or a thumb is dragged, and for a
/// short grace (<see cref="OverlayScrollViewer.HoldSeconds"/>) after the last
/// scroll interaction; hidden once idle.
/// </summary>
public class OverlayScrollViewerTests
{
    private static readonly DateTime Now = new(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void IdlePastTheHoldHidesTheBar()
    {
        // Last interaction a while ago, mouse away, no drag: hidden.
        DateTime lastActivity = Now.AddSeconds(-OverlayScrollViewer.HoldSeconds - 0.1);
        Assert.False(OverlayScrollViewer.ShouldShowScrollBar(
            Now, mouseInStrip: false, dragging: false, lastActivityUtc: lastActivity,
            holdSeconds: OverlayScrollViewer.HoldSeconds));
    }

    [Fact]
    public void RecentScrollInteractionShowsTheBar()
    {
        // A wheel/scroll/drag moment ago: shown (the fade-in target).
        DateTime lastActivity = Now.AddSeconds(-0.2);
        Assert.True(OverlayScrollViewer.ShouldShowScrollBar(
            Now, mouseInStrip: false, dragging: false, lastActivityUtc: lastActivity,
            holdSeconds: OverlayScrollViewer.HoldSeconds));
    }

    [Fact]
    public void TheHoldBoundaryIsStrict()
    {
        // Exactly holdSeconds after the last interaction: the grace is over.
        DateTime lastActivity = Now.AddSeconds(-OverlayScrollViewer.HoldSeconds);
        Assert.False(OverlayScrollViewer.ShouldShowScrollBar(
            Now, mouseInStrip: false, dragging: false, lastActivityUtc: lastActivity,
            holdSeconds: OverlayScrollViewer.HoldSeconds));
    }

    [Fact]
    public void MouseInEdgeStripShowsTheBarEvenWhenIdle()
    {
        // The strip hover alone keeps it visible, however old the last
        // interaction is (the user reaching for the edge reveals it).
        DateTime lastActivity = Now.AddSeconds(-60);
        Assert.True(OverlayScrollViewer.ShouldShowScrollBar(
            Now, mouseInStrip: true, dragging: false, lastActivityUtc: lastActivity,
            holdSeconds: OverlayScrollViewer.HoldSeconds));
    }

    [Fact]
    public void DraggingShowsTheBarEvenAwayFromTheStrip()
    {
        // A thumb drag outlives the strip: the bar stays visible for the
        // whole drag, wherever the mouse wanders.
        DateTime lastActivity = Now.AddSeconds(-60);
        Assert.True(OverlayScrollViewer.ShouldShowScrollBar(
            Now, mouseInStrip: false, dragging: true, lastActivityUtc: lastActivity,
            holdSeconds: OverlayScrollViewer.HoldSeconds));
    }

    [Fact]
    public void TheTimingsAreCalmNotSnappy()
    {
        // The brief's feel: a readable grace after activity, a quick fade in,
        // a calmer fade out - and the fade-out inside the ~0.5-1 s band.
        Assert.InRange(OverlayScrollViewer.HoldSeconds, 0.5, 2.0);
        Assert.InRange(OverlayScrollViewer.FadeInSeconds, 0.05, 0.5);
        Assert.InRange(OverlayScrollViewer.FadeOutSeconds, 0.5, 1.0);
        Assert.True(OverlayScrollViewer.FadeInSeconds < OverlayScrollViewer.FadeOutSeconds);
    }
}