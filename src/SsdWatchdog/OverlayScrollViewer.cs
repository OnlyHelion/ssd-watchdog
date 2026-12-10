using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace SsdWatchdog;

/// <summary>
/// A <see cref="ScrollViewer"/> whose vertical scrollbar is an edge overlay
/// that AUTO-HIDES (hand-check round 5, ticket #2 - the user: "make it so the
/// scroll bar is like a part of the edge? and that it goes invisi when not in
/// use?"). The template (App.xaml's OverlayScrollViewerStyle) hangs the bar in
/// a strip that reaches past the content cell into the shell's right margin,
/// so the thin capsule sits FLUSH with the window's outer edge and never eats
/// content width. This control owns the fade behaviour:
/// - Idle = hidden: fully transparent when there is no scroll interaction,
///   the mouse is away from the edge strip and no thumb is being dragged.
///   When the content fits (no overflow) the template's computed visibility
///   collapses the bar entirely - the fade never matters there.
/// - Fade IN (quick) on: mouse wheel over the viewer, scroll activity (any
///   offset change), a thumb drag, or the mouse entering the edge strip.
/// - Fade OUT (calm) once idle: a <see cref="HoldSeconds"/> grace after the
///   last activity / strip leave, then a <see cref="FadeOutSeconds"/> fade.
/// The thumb styling (semi-transparent light grey, brightening on hover/drag)
/// stays the r4 treatment in App.xaml - only the placement and the fade are
/// new. The bar keeps its UIA identity (AutomationId VerticalScrollBar) at
/// every opacity: automation and screen readers always find it; only the
/// pixels hide.
/// </summary>
public class OverlayScrollViewer : ScrollViewer
{
    /// <summary>
    /// Grace period the bar stays fully visible after the last scroll
    /// interaction or after the mouse leaves the edge strip - long enough to
    /// read the scroll position, short enough to feel "gone when not in use".
    /// </summary>
    public const double HoldSeconds = 1.0;

    /// <summary>Fade-in duration (seconds): the bar appears quickly on activity.</summary>
    public const double FadeInSeconds = 0.15;

    /// <summary>Fade-out duration (seconds): the calm disappearance after idle.</summary>
    public const double FadeOutSeconds = 0.6;

    /// <summary>
    /// The edge strip's width in DIPs. The template (App.xaml) hangs it past
    /// the content cell into the shell's right margin - the SAME 28 the shell
    /// insets use (MainWindow.xaml's root grid margin) - so the bar lands
    /// flush with the window's outer edge. Kept in sync with the template's
    /// strip width.
    /// </summary>
    public const double EdgeStripWidth = 28;

    private static readonly TimeSpan TickInterval = TimeSpan.FromMilliseconds(100);

    private ScrollBar? _verticalBar;
    private DispatcherTimer? _timer;
    private DateTime _lastActivityUtc = DateTime.MinValue;
    private double _lastOffset;
    private bool _mouseInStrip;
    private bool _dragging;
    private double _opacityTarget;

    public OverlayScrollViewer()
    {
        // Observers only - the viewer keeps its own scrolling behaviour.
        PreviewMouseWheel += (_, _) => NoteActivity();
        ScrollChanged += OnScrollChanged;
        PreviewMouseMove += OnPreviewMouseMove;
        PreviewMouseLeftButtonDown += OnPreviewMouseLeftButtonDown;
        MouseLeftButtonUp += OnMouseLeftButtonUp;
        Loaded += (_, _) => EnsureTimer();
        Unloaded += (_, _) => StopTimer();
    }

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        _verticalBar = GetTemplateChild("PART_VerticalScrollBar") as ScrollBar;

        // Start fully hidden: the bar fades in on the first activity, never
        // flashes on load. (Content that fits collapses the bar via the
        // template's computed-visibility binding regardless.)
        _opacityTarget = 0;
        if (_verticalBar is { } bar)
        {
            bar.Opacity = 0;
        }
    }

    // ---------- the decision (pure - the testable seam) ----------

    /// <summary>
    /// Whether the scrollbar shows right now: the mouse is in the edge strip,
    /// or a thumb is being dragged, or the last scroll interaction is less
    /// than <paramref name="holdSeconds"/> ago. Pure - unit-tested.
    /// </summary>
    public static bool ShouldShowScrollBar(
        DateTime nowUtc, bool mouseInStrip, bool dragging,
        DateTime lastActivityUtc, double holdSeconds) =>
        mouseInStrip || dragging || (nowUtc - lastActivityUtc).TotalSeconds < holdSeconds;

    // ---------- activity ----------

    private void NoteActivity()
    {
        _lastActivityUtc = DateTime.UtcNow;
        EnsureTimer();
    }

    private void OnScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        // Layout passes (first arrange, window resize) raise ScrollChanged
        // without the offset moving; counting those would flash the bar on
        // load. Only a real offset change is scroll activity.
        if (Math.Abs(e.VerticalOffset - _lastOffset) < 0.001)
        {
            _lastOffset = e.VerticalOffset;
            return;
        }

        _lastOffset = e.VerticalOffset;
        NoteActivity();
    }

    private void OnPreviewMouseMove(object sender, MouseEventArgs e)
    {
        Point p = e.GetPosition(this);
        bool inStrip = p.X >= ActualWidth && p.X <= ActualWidth + EdgeStripWidth
                       && p.Y >= 0 && p.Y <= ActualHeight;

        if (inStrip != _mouseInStrip)
        {
            _mouseInStrip = inStrip;
            if (!inStrip)
            {
                // Leaving the strip starts the idle grace from now, so the
                // bar holds once more before it fades.
                _lastActivityUtc = DateTime.UtcNow;
            }

            EnsureTimer();
            Evaluate();
        }
        else if (inStrip)
        {
            NoteActivity();
        }
    }

    private void OnPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        // A press in the edge strip zone is (most likely) a thumb grab: hold
        // the bar visible for the whole drag, wherever the mouse wanders.
        // Capture here so the release is guaranteed to come back even if the
        // drag ends outside the window (a thumb press re-captures itself a
        // moment later - the capture simply moves to it, drag unaffected).
        Point p = e.GetPosition(this);
        if (p.X >= ActualWidth)
        {
            _dragging = true;
            CaptureMouse();
            NoteActivity();
        }
    }

    private void OnMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_dragging)
        {
            _dragging = false;
            _lastActivityUtc = DateTime.UtcNow; // one last grace after release
            EnsureTimer();
            Evaluate();
        }
    }

    // ---------- the fade ----------

    private void EnsureTimer()
    {
        if (_timer is null)
        {
            _timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TickInterval };
            _timer.Tick += (_, _) => Evaluate();
        }

        if (IsLoaded && !_timer.IsEnabled)
        {
            _timer.Start();
        }
    }

    private void StopTimer() => _timer?.Stop();

    private void Evaluate()
    {
        // Safety net: if the button went up without a MouseLeftButtonUp ever
        // reaching us (system cancellation), the drag flag cannot strand.
        if (_dragging && Mouse.LeftButton == MouseButtonState.Released)
        {
            _dragging = false;
            _lastActivityUtc = DateTime.UtcNow;
        }

        bool show = ShouldShowScrollBar(
            DateTime.UtcNow, _mouseInStrip, _dragging, _lastActivityUtc, HoldSeconds);

        double target = show ? 1.0 : 0.0;
        if (Math.Abs(target - _opacityTarget) > 0.001)
        {
            _opacityTarget = target;
            AnimateOpacity(target);
        }

        // Settled and hidden: stop ticking until the next activity.
        if (!show && _opacityTarget == 0 && _verticalBar is { } bar && bar.Opacity < 0.01)
        {
            StopTimer();
        }
    }

    private void AnimateOpacity(double to)
    {
        if (_verticalBar is not { } bar)
        {
            return;
        }

        var animation = new DoubleAnimation(
            to,
            TimeSpan.FromSeconds(to == 1.0 ? FadeInSeconds : FadeOutSeconds))
        {
            FillBehavior = FillBehavior.HoldEnd,
        };
        bar.BeginAnimation(
            UIElement.OpacityProperty, animation, HandoffBehavior.SnapshotAndReplace);
    }
}