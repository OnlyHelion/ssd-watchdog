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