using SsdWatchdog.Detection;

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

    public bool HasProblems => Problems.Count > 0;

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