using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace SsdWatchdog;

/// <summary>
/// Single-line text that rolls slowly (marquee) when it does not fit its slot
/// (hand-check round 1, ticket #8): the drive cards' model names are long, the
/// slot is fixed, and the interface tag stays locked at the row's edge. The
/// full text stays in the element - its automation peer keeps naming it in
/// full - and only a RenderTransform moves it, so the layout never jitters.
///
/// The roll is driven by ONE shared DispatcherTimer and a wall-clock phase:
/// every instance computes its offset from the same epoch, so replacing the
/// dashboard's items (every tick rebuilds the view-models) never restarts or
/// desynchronises a roll in progress. Hovering pauses the roll where it is
/// and resumes it without a jump, so a long name can be read at leisure.
/// </summary>
public class MarqueeText : Border
{
    /// <summary>Roll speed in px/second - slow and subtle on purpose.</summary>
    private const double PixelsPerSecond = 30;

    /// <summary>Pause at each end of the roll, in seconds.</summary>
    private const double HoldSeconds = 1.5;

    /// <summary>
    /// Below this overflow (px) the text counts as fitting: no roll. A couple
    /// of pixels of slack absorbs layout rounding - a 0.8px overflow would
    /// otherwise run an invisible roll and jitter the text by a pixel.
    /// </summary>
    private const double OverflowEpsilon = 2.0;

    private static readonly List<MarqueeText> Active = [];
    private static readonly DateTime EpochUtc = DateTime.UtcNow;
    private static DispatcherTimer? _driver;

    private readonly TextBlock _text = new() { TextWrapping = TextWrapping.NoWrap };
    private readonly TranslateTransform _shift = new();

    private double _overflow;

    /// <summary>Seconds added to the shared phase while this instance was hovered.</summary>
    private double _phaseOffset;

    /// <summary>When the hover pause began; null while not hovered.</summary>
    private DateTime? _hoverStartedUtc;

    public MarqueeText()
    {
        // The roll is clipped to the slot: the text runs out of sight at the
        // edges instead of bleeding over the card.
        ClipToBounds = true;

        _text.RenderTransform = _shift;
        Child = _text;

        Loaded += (_, _) =>
        {
            Register(this);
            RecomputeOverflow();
        };
        Unloaded += (_, _) => Unregister(this);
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

    /// <summary>
    /// Measures the text at its natural width and caches how far it overflows
    /// the slot. Called on load, on text change, and on every size change (the
    /// window resize reflows the cards).
    /// </summary>
    private void RecomputeOverflow()
    {
        if (!IsLoaded || ActualWidth <= 0 || string.IsNullOrEmpty(Text))
        {
            _overflow = 0;
            _shift.X = 0;
            return;
        }

        _text.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        _overflow = Math.Max(0, _text.DesiredSize.Width - ActualWidth);

        if (_overflow <= OverflowEpsilon)
        {
            _shift.X = 0;
        }
    }

    // ---------- the shared roll driver ----------

    private static void Register(MarqueeText instance)
    {
        if (Active.Contains(instance))
        {
            return;
        }

        Active.Add(instance);

        // One timer for the whole app, created once: every Register used to
        // append another Tick handler, and the dashboard rebuilds its items
        // every tick (the handlers would pile up).
        if (_driver == null)
        {
            DispatcherTimer timer = new(DispatcherPriority.Render)
            {
                Interval = TimeSpan.FromMilliseconds(30),
            };
            timer.Tick += (_, _) => Tick();
            _driver = timer;
        }

        _driver.Start();
    }

    private static void Unregister(MarqueeText instance)
    {
        if (!Active.Remove(instance))
        {
            return;
        }

        instance._shift.X = 0;
        if (Active.Count == 0)
        {
            _driver!.Stop();
        }
    }

    private static void Tick()
    {
        double elapsed = (DateTime.UtcNow - EpochUtc).TotalSeconds;
        for (int i = Active.Count - 1; i >= 0; i--)
        {
            Active[i].ApplyPhase(elapsed);
        }

        if (Active.Count == 0)
        {
            _driver!.Stop();
        }
    }

    /// <summary>
    /// Places the text for the shared clock phase: hold at the start, roll
    /// left at <see cref="PixelsPerSecond"/>, hold at the end, wrap. Hovering
    /// freezes the roll where it is; the paused time is excluded from the
    /// phase so resuming never jumps.
    /// </summary>
    private void ApplyPhase(double elapsedSeconds)
    {
        if (_overflow <= OverflowEpsilon)
        {
            if (_shift.X != 0)
            {
                _shift.X = 0;
            }
            return;
        }

        if (IsMouseOver)
        {
            _hoverStartedUtc ??= DateTime.UtcNow;
            return;
        }

        if (_hoverStartedUtc is { } started)
        {
            _phaseOffset += (DateTime.UtcNow - started).TotalSeconds;
            _hoverStartedUtc = null;
        }

        double travel = _overflow / PixelsPerSecond;
        double cycle = travel + 2 * HoldSeconds;
        double position = (elapsedSeconds + _phaseOffset) % cycle;

        _shift.X = position < HoldSeconds
            ? 0
            : position < HoldSeconds + travel
                ? -(position - HoldSeconds) * PixelsPerSecond
                : -_overflow;
    }
}