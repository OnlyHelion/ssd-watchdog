using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace SsdWatchdog;

/// <summary>
/// Single-line text that rolls slowly (marquee) ONLY while the mouse hovers
/// the card it sits on, and only when it does not fit its slot (hand-check
/// round 2, ticket #8 - the user: "only if the text is too long, also only do
/// it on mouse hover on that card"). The card's Border raises the hover
/// (<see cref="BeginHoverRoll"/>/<see cref="EndHoverRoll"/>); this control
/// never listens to the mouse itself - a Border with no background is not
/// hit-testable, and "that card" is bigger than the name slot.
///
/// States:
/// - Static (default): the text trims cleanly from the right with an
///   ellipsis (<see cref="TextTrimming.CharacterEllipsis"/>). It is NEVER
///   caught mid-roll at rest - round 1's continuous roll froze wherever the
///   clock happened to be, clipping the name at both ends ("amsung SSD 860
///   EVO 500G"); the static state now always shows the name's start,
///   ellipsised. Hand-check r5b (ticket #8) makes this a structural
///   guarantee: <see cref="SetMode"/> is the single point where the mode
///   and the inner TextBlock's trimming move together, so the rest state
///   can never render untrimmed - whatever the geometry, at rest the name
///   trims at a character boundary with an ellipsis, never a mid-glyph
///   hard clip (the clip - <see cref="ClipToBounds"/> - only ever bites
///   mid-roll, when the full text is deliberately shown).
/// - Rolling (hover, and only when the name overflows): the roll starts at
///   the beginning, runs left at <see cref="PixelsPerSecond"/>, and holds at
///   the end for as long as the hover lasts. One calm pass per hover.
/// - Returning (just left): the text eases back to the start over
///   <see cref="ReturnSeconds"/> - no jump, no snap - then trims again.
///
/// The full text stays in the element (the inner TextBlock keeps naming it
/// in full for UI automation), and only a RenderTransform moves it, so the
/// layout never jitters. The interface tag stays locked at the row's edge -
/// it lives outside this control.
/// </summary>
public class MarqueeText : Border
{
    /// <summary>Roll speed in px/second - slow and subtle on purpose.</summary>
    public const double PixelsPerSecond = 30;

    /// <summary>
    /// Return-to-start duration in seconds when the hover ends: a short
    /// ease-out glide, calm rather than a snap back.
    /// </summary>
    public const double ReturnSeconds = 0.25;

    /// <summary>
    /// Below this overflow (px) the text counts as fitting: no roll, just the
    /// trimmed static state. The slack absorbs sub-pixel layout/rounding
    /// noise ONLY - hand-check r5 (ticket #8) proved a bigger gate is a
    /// trap: the r4 spacing change widened the card columns, and a genuinely
    /// truncated name (ellipsis showing, 1.89 px over its slot) fell under
    /// the old 2 px gate and stopped rolling on hover - the user's regression
    /// report ("the cards names don't scroll when the card is under mouse
    /// hover?"). The user's round-2 rule is "only when the name is too long
    /// to fit": ANY real overflow must roll, however small (the reveal is
    /// the point - the ellipsis giving way to the full name); only noise
    /// that is not truncation at all stays static.
    /// </summary>
    public const double OverflowEpsilon = 0.5;

    private enum Mode
    {
        /// <summary>Static: trimmed from the right, sitting at the start.</summary>
        Static,

        /// <summary>Rolling left under hover (only when overflowing).</summary>
        Rolling,

        /// <summary>Easing back to the start after the hover ended.</summary>
        Returning,
    }

    private readonly TextBlock _text = new()
    {
        TextWrapping = TextWrapping.NoWrap,
        TextTrimming = TextTrimming.CharacterEllipsis,
    };

    private readonly TranslateTransform _shift = new();

    private DispatcherTimer? _timer;
    private Mode _mode = Mode.Static;
    private double _overflow;
    private DateTime _rollStartedUtc;
    private double _returnFromX;
    private DateTime _returnStartedUtc;

    public MarqueeText()
    {
        // The roll is clipped to the slot: the text runs out of sight at the
        // edges instead of bleeding over the card.
        ClipToBounds = true;

        _text.RenderTransform = _shift;
        Child = _text;

        Loaded += (_, _) => RecomputeOverflow();
        Unloaded += (_, _) => StopTimer();
        SizeChanged += (_, _) => RecomputeOverflow();
    }

    /// <summary>The displayed text. The full value stays in the UIA name.</summary>
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
        nameof(Text), typeof(string), typeof(MarqueeText),
        new PropertyMetadata(string.Empty, OnTextChanged));

    public string Text
    {
        get => (string)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    /// <summary>
    /// Font size forwarded to the inner text (NaN = unset: the inherited value
    /// stands). A separate DP identity does not inherit on its own, hence the
    /// explicit forwarding.
    /// </summary>
    public static readonly DependencyProperty FontSizeProperty = DependencyProperty.Register(
        nameof(FontSize), typeof(double), typeof(MarqueeText),
        new PropertyMetadata(double.NaN, OnFontSizeChanged));

    public double FontSize
    {
        get => (double)GetValue(FontSizeProperty);
        set => SetValue(FontSizeProperty, value);
    }

    /// <summary>Font weight forwarded to the inner text (null = unset).</summary>
    public static readonly DependencyProperty FontWeightProperty = DependencyProperty.Register(
        nameof(FontWeight), typeof(FontWeight?), typeof(MarqueeText),
        new PropertyMetadata(null, OnFontWeightChanged));

    public FontWeight? FontWeight
    {
        get => (FontWeight?)GetValue(FontWeightProperty);
        set => SetValue(FontWeightProperty, value);
    }

    private static void OnTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        MarqueeText owner = (MarqueeText)d;
        owner._text.Text = (string)e.NewValue;
        owner.GoStatic();
        owner.RecomputeOverflow();
    }

    private static void OnFontSizeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is double size && !double.IsNaN(size))
        {
            ((MarqueeText)d)._text.FontSize = size;
        }
    }

    private static void OnFontWeightChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is FontWeight weight)
        {
            ((MarqueeText)d)._text.FontWeight = weight;
        }
    }

    // ---------- the hover-driven roll ----------

    /// <summary>
    /// The mouse entered the card: start the roll IF the name overflows its
    /// slot (a name that fits stays static, trimmed - nothing to roll). The
    /// roll always begins at the start of the name.
    /// </summary>
    public void BeginHoverRoll()
    {
        RecomputeOverflow();

        if (_overflow <= OverflowEpsilon)
        {
            GoStatic();
            return;
        }

        SetMode(Mode.Rolling);
        _rollStartedUtc = DateTime.UtcNow;
        _shift.X = 0;
        StartTimer();
    }

    /// <summary>
    /// The mouse left the card: ease back to the start (calm, no jump) unless
    /// already there, then trim again. Re-entering mid-return simply restarts
    /// the roll from the start.
    /// </summary>
    public void EndHoverRoll()
    {
        if (_mode == Mode.Returning)
        {
            return;
        }

        if (_mode == Mode.Rolling && _shift.X < -OverflowEpsilon)
        {
            SetMode(Mode.Returning);
            _returnFromX = _shift.X;
            _returnStartedUtc = DateTime.UtcNow;
            return; // the timer keeps running until the glide finishes
        }

        GoStatic();
    }

    /// <summary>
    /// The single point where the mode and the inner TextBlock's trimming
    /// move together (hand-check r5b, ticket #8): Static is the only state
    /// that trims at rest - <see cref="TextTrimming.CharacterEllipsis"/>,
    /// trimming at a character boundary, never a mid-glyph hard clip. Rolling
    /// and Returning show the full text (the roll reveals the tail; the
    /// ease-back glides home untrimmed) and end in <see cref="GoStatic"/>,
    /// which restores the rest trim. Routing every transition through here
    /// makes "rest = ellipsised" structural rather than a convention.
    /// </summary>
    private void SetMode(Mode mode)
    {
        _mode = mode;
        _text.TextTrimming = mode == Mode.Static
            ? TextTrimming.CharacterEllipsis
            : TextTrimming.None;
    }

    /// <summary>Back to the resting state: start position, trimmed, timer off.</summary>
    private void GoStatic()
    {
        SetMode(Mode.Static);
        _shift.X = 0;
        StopTimer();
    }

    /// <summary>
    /// Measures the text at its natural width and caches how far it overflows
    /// the slot. Called on load, on text change, and on every size change
    /// (the window resize reflows the cards). A name that stops overflowing
    /// (wider window) drops straight back to the static state.
    /// </summary>
    private void RecomputeOverflow()
    {
        // The slot is the gate: with no arranged width there is nothing to
        // overflow (an element that was never arranged has ActualWidth 0,
        // loaded or not - hand-check r5b relaxed the former !IsLoaded check,
        // which only ever duplicated this condition, so a directly-arranged
        // element - the unit tests' harness - recomputes too).
        if (ActualWidth <= 0 || string.IsNullOrEmpty(Text))
        {
            _overflow = 0;
            if (_mode != Mode.Static)
            {
                GoStatic();
            }
            else
            {
                _shift.X = 0;
            }

            return;
        }

        _text.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        _overflow = OverflowFor(_text.DesiredSize.Width, ActualWidth);

        if (_overflow <= OverflowEpsilon && _mode != Mode.Static)
        {
            GoStatic();
        }
    }

    // ---------- the timer ----------

    private void StartTimer()
    {
        _timer ??= new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(30),
        };
        _timer.Tick -= OnTick; // never stack handlers across re-entries
        _timer.Tick += OnTick;
        _timer.Start();
    }

    private void StopTimer()
    {
        _timer?.Stop();
    }

    private void OnTick(object? sender, EventArgs e)
    {
        switch (_mode)
        {
            case Mode.Rolling:
                double rolled = RollOffset((DateTime.UtcNow - _rollStartedUtc).TotalSeconds, _overflow);
                if (_overflow <= OverflowEpsilon)
                {
                    GoStatic();
                    break;
                }

                _shift.X = rolled;
                break;

            case Mode.Returning:
                double back = ReturnOffset(_returnFromX, (DateTime.UtcNow - _returnStartedUtc).TotalSeconds, ReturnSeconds);
                if (back == 0)
                {
                    GoStatic();
                    break;
                }

                _shift.X = back;
                break;
        }
    }

    // ---------- pure phase math (the testable seam) ----------

    /// <summary>
    /// How far the text overflows its slot (px): the natural width minus the
    /// slot width, never negative.
    /// </summary>
    public static double OverflowFor(double naturalWidth, double slotWidth) =>
        Math.Max(0, naturalWidth - slotWidth);

    /// <summary>
    /// The roll's horizontal offset after <paramref name="elapsedSeconds"/>
    /// seconds of hover: a linear leftward run of
    /// <paramref name="overflow"/> px at <see cref="PixelsPerSecond"/>,
    /// clamped at the end (the name holds there for as long as the hover
    /// lasts). Returns 0 when there is nothing to roll.
    /// </summary>
    public static double RollOffset(double elapsedSeconds, double overflow)
    {
        if (overflow <= 0 || elapsedSeconds <= 0)
        {
            return 0;
        }

        double travelSeconds = overflow / PixelsPerSecond;
        double progress = Math.Min(elapsedSeconds / travelSeconds, 1.0);
        return -progress * overflow;
    }

    /// <summary>
    /// The calm return after the hover ended: from <paramref name="fromX"/>
    /// (negative) back to 0 over <paramref name="durationSeconds"/> with a
    /// quadratic ease-out - quick to leave, gentle settling at the start.
    /// Clamped to [0, duration]; 0 once home.
    /// </summary>
    public static double ReturnOffset(double fromX, double elapsedSeconds, double durationSeconds)
    {
        if (durationSeconds <= 0)
        {
            return 0;
        }

        double t = Math.Min(Math.Max(elapsedSeconds, 0) / durationSeconds, 1.0);
        double remaining = 1.0 - t;
        return fromX * remaining * remaining;
    }

    // ---------- test seams (hand-check r5b, ticket #8) ----------

    /// <summary>
    /// The inner TextBlock that renders (and at rest trims) the name - the
    /// seam the rest-invariant tests read the trimming mode from.
    /// </summary>
    internal TextBlock InnerText => _text;

    /// <summary>
    /// Drives one timer tick synchronously. The dispatcher timer needs a
    /// message pump to tick on its own; a unit test advances the roll /
    /// return phase by hand instead (with real elapsed time between calls).
    /// </summary>
    internal void TickForTesting() => OnTick(this, EventArgs.Empty);
}