using SsdWatchdog.Detection;
using SsdWatchdog.Smart;

namespace SsdWatchdog;

/// <summary>
/// One Simple-view drive row (presentation only - all detection logic lives in
/// the Detection Engine; the words come from the tested copy seam).
/// </summary>
public sealed class DriveRowViewModel
{
    public required string Drive { get; init; }

    public required DriveState State { get; init; }

    /// <summary>
    /// The plain-language wear sentence for this row (ticket #5), or null when
    /// there is nothing honest to show yet (before the first SMART sample, or
    /// when the drive's health cannot be determined at all). Words come from
    /// the tested copy seam (WearCopy).
    /// </summary>
    public string? WearSentence { get; init; }

    /// <summary>
    /// Named (Signature-confirmed) problems on THIS drive (code-review finding
    /// 5): nested under the drive's row instead of a separate panel. Matches
    /// whose drive is unknown, or the row list does not carry, stay in the
    /// residual KNOWN PROBLEMS panel - an honest fallback, never a silent drop.
    /// </summary>
    public IReadOnlyList<NamedProblemRowViewModel> Problems { get; init; } = [];

    /// <summary>
    /// Budget problems on THIS drive (ticket #27): open daily-budget problems
    /// whose attribution names this drive as the top - nested under the row
    /// in plain language ("chrome wrote 14.2 GB, mostly to E:"). Problems
    /// without a drive to nest under stay in the residual WRITING MORE THAN
    /// USUAL panel - an honest fallback, never a silent drop.
    /// </summary>
    public IReadOnlyList<BudgetProblemRowViewModel> BudgetProblems { get; init; } = [];

    /// <summary>
    /// True when the wear line is ticket #12's switched-off notice: the row
    /// pairs the sentence with the one action that turns SMART back on - the
    /// [Enable] button beside it (the decision lives at the copy seam,
    /// WearCopy.IsSmartDisabledNotice).
    /// </summary>
    public bool ShowSmartEnable { get; init; }

    /// <summary>The smartctl device name the enable action addresses (empty
    /// unless <see cref="ShowSmartEnable"/>).</summary>
    public string SmartDeviceName { get; init; } = string.Empty;

    /// <summary>The device's scan-open type hint (null when none), so the
    /// enable action addresses the device exactly as the fleet read did.</summary>
    public string? SmartTypeHint { get; init; }

    /// <summary>True when the switched-off notice shows AND no Enable action
    /// is in progress for this row's device: the [Enable] button renders
    /// beside the sentence (ticket #12's refinement, the spinner round -
    /// while an action IS in progress the spinner takes the button's place
    /// instead; <see cref="SmartEnableActionFor"/> is the decision).</summary>
    public bool ShowSmartEnableButton { get; init; }

    /// <summary>True when the switched-off notice shows AND this row's
    /// Enable action IS in progress: the small spinner renders IN PLACE OF
    /// the button until the post-enable refresh resolves, the launch
    /// reverts it, or the absolute timeout ends it
    /// (Smart.SmartEnableCoordinator owns the state).</summary>
    public bool ShowSmartEnableSpinner { get; init; }

    /// <summary>
    /// The switched-off notice's action state for one row (ticket #12's
    /// refinement, the spinner round): the [Enable] button shows when the
    /// notice shows and no Enable action is in progress; the spinner shows
    /// IN PLACE OF the button while one is. The decision is a pure seam -
    /// both views' factories make it the same way - so it is unit-testable
    /// without a window. Internal for the tests (the views consume it
    /// through the projection).
    /// </summary>
    /// <param name="wear">The row's wear info (null before the first SMART
    /// sample).</param>
    /// <param name="enableInProgress">Whether one device's Enable action is
    /// in progress (the coordinator's read side; null = never).</param>
    internal static (bool ShowButton, bool ShowSpinner) SmartEnableActionFor(
        WearInfo? wear,
        Func<string, bool>? enableInProgress)
    {
        if (wear is null || !WearCopy.IsSmartDisabledNotice(wear))
        {
            return (false, false); // no switched-off notice: neither the button nor the spinner.
        }

        bool inProgress = enableInProgress?.Invoke(wear.DeviceName) ?? false;
        return inProgress ? (false, true) : (true, false);
    }

    public bool HasProblems => Problems.Count > 0;

    /// <summary>Budget problems nested on this drive (ticket #27).</summary>
    public bool HasBudgetProblems => BudgetProblems.Count > 0;

    /// <summary>Any non-healthy state: amber (generic) or red (signature-confirmed).</summary>
    public bool IsProblem => State != DriveState.Healthy;

    /// <summary>Signature-confirmed problem on this drive (red, ticket #4).</summary>
    public bool IsKnownProblem => State == DriveState.KnownProblem;

    public bool HasWearLine => WearSentence is not null;

    public string StatusText => IsProblem ? SimpleViewCopy.StatusWritingTooMuch : SimpleViewCopy.StatusHealthy;

    public string Headline => IsProblem ? SimpleViewCopy.ProblemHeadline : SimpleViewCopy.HealthyHeadline;

    /// <summary>Screen-reader / automation name for the row container.</summary>
    public string AutomationName => $"{Drive} drive - {StatusText}";

    // ItemsControl containers take their UIA name from the item's ToString();
    // override it so the row is announced as "C: drive - Healthy", not the
    // type name.
    public override string ToString() => AutomationName;
}