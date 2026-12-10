namespace SsdWatchdog;

/// <summary>
/// One Simple-view "known problem" row (ticket #4): a named, signature-
/// confirmed problem with exactly one fix action. Red. Presentation only -
/// the words come from the tested copy seam (SimpleViewCopy).
/// </summary>
public sealed class NamedProblemRowViewModel
{
    public required string Title { get; init; }

    public required string FixAction { get; init; }

    /// <summary>Screen-reader / automation name for the row container.</summary>
    public string AutomationName => Title;

    public override string ToString() => AutomationName;
}

/// <summary>
/// One Simple-view exposure warning row (ticket #4): installed software whose
/// version is inside a known affected range - the early warning, before any
/// runaway write is observed. Amber. Presentation only - the words come from
/// the tested copy seam (SimpleViewCopy).
/// </summary>
public sealed class ExposureRowViewModel
{
    public required string Headline { get; init; }

    public required string FixAction { get; init; }

    /// <summary>Screen-reader / automation name for the row container.</summary>
    public string AutomationName => Headline;

    public override string ToString() => AutomationName;
}

/// <summary>
/// One Simple-view budget-problem row (ticket #27): a process that wrote more
/// than its usual amount. WITH attribution data the title names the top drive
/// ("chrome wrote 14.2 GB, mostly to E:") and the row nests under that drive's
/// row; WITHOUT data the title is today's copy and <see cref="Hint"/> carries
/// the one-line Deep scan discovery hint. Amber - a generic problem, never
/// red (red stays reserved for signature-confirmed problems, ticket #4).
/// Presentation only - the words come from the tested copy seam (SimpleViewCopy).
/// </summary>
public sealed class BudgetProblemRowViewModel
{
    public required string Title { get; init; }

    /// <summary>
    /// The second line: the one-line Deep scan discovery hint when there is no
    /// attribution data to show (null when the row carries the drive mention -
    /// the hint is the no-data case's discoverability line).
    /// </summary>
    public string? Hint { get; init; }

    /// <summary>Screen-reader / automation name for the row container.</summary>
    public string AutomationName => Title;

    public override string ToString() => AutomationName;
}