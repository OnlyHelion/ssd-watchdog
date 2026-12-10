using System.Globalization;
using SsdWatchdog.Smart;

namespace SsdWatchdog;

/// <summary>
/// Plain-language wear sentences for the Simple view drive rows (ticket 5).
///
/// Pure module: no WPF, no I/O, no state - unit-tested at the copy seam (the
/// ticket 2 convention). The plain-language rules stay: the drive's rated
/// endurance is "its rated write life" - never "TBW", never "SMART", never
/// "endurance". A row gets at most one wear sentence; when nothing honest can
/// be said (health unknown, no totals, no percentage), the line is null and
/// the row simply shows no wear text.
/// </summary>
public static class WearCopy
{
    /// <summary>Shown when SMART could not be read for this drive this cycle.</summary>
    public const string UnavailableLine = "Drive health can't be read for this drive.";

    /// <summary>Shown when the report says SMART is switched off on the drive
    /// itself (ticket #12). The jargon rule's one exception: these are the
    /// user's own words for the state, and the enable command is the one piece
    /// of jargon the ticket requires - the app itself never runs it (spec:
    /// read-only, unelevated).</summary>
    public const string SmartDisabledLine =
        "SMART is switched off on this drive. It can be enabled from an elevated prompt (smartctl -s on <device>) or the vendor tool.";

    /// <summary>Shown when less than 1% of the rated write life is used.</summary>
    public const string BarelyUsedLine = "This drive has barely used any of its rated write life.";

    /// <summary>Shown when the drive's own health check reports failure.</summary>
    public const string HealthFailingLine = "The drive's health check is failing.";

    /// <summary>Shown when the drive's own health check passed.</summary>
    public const string HealthOkLine = "Health check passed.";

    /// <summary>
    /// The wear sentence for one drive row, or null when there is nothing
    /// honest to say. Priority: percentage of rated write life (the headline
    /// figure) -> written total with an honest "rating unknown" -> the drive's
    /// own health verdict.
    /// </summary>
    public static string? WearSentence(WearInfo wear)
    {
        if (!wear.SmartAvailable)
        {
            // Ticket #12: a drive whose SMART is switched off at the drive
            // level is not a read failure - say what the report said, and the
            // way back. Everything else unreadable keeps the generic line.
            return wear.SmartSupport == SmartSupportState.Disabled
                ? SmartDisabledLine
                : UnavailableLine;
        }

        if (wear.PercentOfRatedEndurance is { } percent)
        {
            return percent < 1
                ? BarelyUsedLine
                : $"About {FormatPercent(percent)}% of this drive's rated write life is used.";
        }

        if (wear.WrittenTb is { } writtenTb)
        {
            string total = writtenTb >= 1
                ? $"{writtenTb.ToString("0.#", CultureInfo.InvariantCulture)} TB"
                : $"{(writtenTb * 1000).ToString("0.#", CultureInfo.InvariantCulture)} GB";
            return $"This drive has written about {total} in total. We don't have a rated write-life figure for it.";
        }

        return wear.HealthPassed switch
        {
            false => HealthFailingLine,
            true => HealthOkLine,
            null => null,
        };
    }

    /// <summary>Percent with one decimal below 10 (low wear is the common case
    /// and deserves the precision), whole numbers above.</summary>
    private static string FormatPercent(double percent) =>
        percent < 10
            ? percent.ToString("0.#", CultureInfo.InvariantCulture)
            : Math.Round(percent).ToString("0", CultureInfo.InvariantCulture);
}