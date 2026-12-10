using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace SsdWatchdog;

/// <summary>
/// The switched-off notice's in-progress indicator (ticket #12's
/// refinement, the spinner round): the user's hand-check saw the Enable
/// round trip go "static" between the UAC approval and the refreshed line -
/// "if something was happening it should do like a loading spinner". This
/// small control IS that spinner: it takes the [Enable] button's place on
/// the click's line (both views, one shared state -
/// <see cref="Smart.SmartEnableCoordinator"/>) until the post-enable
/// refresh resolves, the launch reverts it, or the absolute timeout ends
/// it.
///
/// Presentation only: the geometry and the token palette live in the
/// SmartEnableSpinnerStyle (App.xaml - a rotating dashed arc, no new
/// colours), and the rotation is one calm turn per
/// <see cref="RotationSeconds"/>, started when the template applies. UIA
/// announces it as "Enabling SMART on this drive" (the style sets the
/// name); it is not focusable - an indicator, never an action.
/// </summary>
public class SmartEnableSpinner : Control
{
    /// <summary>How long one rotation takes: calm, not urgent - the line
    /// says "something is happening", it does not alarm.</summary>
    public const double RotationSeconds = 1.2;

    /// <summary>The template part's name: the rotating transform the spin
    /// targets (the style owns the geometry).</summary>
    private const string RotationTransformName = "SpinnerDashes";

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();

        // BeginAnimation replaces any animation already on the property, so
        // a template re-apply (the view toggles re-realise rows) can never
        // stack a second spin.
        if (GetTemplateChild(RotationTransformName) is RotateTransform rotation)
        {
            rotation.BeginAnimation(
                RotateTransform.AngleProperty,
                new DoubleAnimation(0, 360, new Duration(TimeSpan.FromSeconds(RotationSeconds)))
                {
                    RepeatBehavior = RepeatBehavior.Forever,
                });
        }
    }

    /// <summary>
    /// The spinner's UIA presence: an element named "Enabling SMART on this
    /// drive" (the style sets the name - the button's name in the progressive
    /// tense), so the in-progress state is findable and announceable while
    /// it runs. An image-shaped indicator: it carries meaning, never action
    /// (a plain Control has no peer by default, and without one the name
    /// would never reach the UIA tree).
    /// </summary>
    protected override AutomationPeer OnCreateAutomationPeer() => new SpinnerAutomationPeer(this);

    private sealed class SpinnerAutomationPeer : FrameworkElementAutomationPeer
    {
        public SpinnerAutomationPeer(SmartEnableSpinner owner) : base(owner)
        {
        }

        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Image;
    }
}
