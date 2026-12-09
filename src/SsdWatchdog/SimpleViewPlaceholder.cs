namespace SsdWatchdog;

/// <summary>
/// Plain-language copy for the Simple view's placeholder state (ticket 2).
///
/// Pure module: no WPF, no I/O, no state - unit-tested at the copy seam.
/// Later tickets replace the placeholder strings with real per-drive status,
/// but the plain-language rules stay: no jargon ("TBW", "Signature match",
/// "idle write rate"), no false alarm, calm tone. The winning look is the S2
/// variant on the A1 dark skin from prototype/ui-variations (design source of
/// truth - never merged).
/// </summary>
public static class SimpleViewPlaceholder
{
    public const string BrandName = "SSD Watchdog";

    public const string BrandTagline = "keeps an eye on what writes to your drives";

    /// <summary>The one-line verdict shown at the top of the Simple view.</summary>
    public const string Verdict = "All clear - watching your drives.";

    /// <summary>Calm reassurance under the verdict.</summary>
    public const string Detail =
        "Nothing unusual has been detected. SSD Watchdog keeps watching in the background " +
        "and will tell you here, in plain language, if anything needs your attention.";

    /// <summary>Honest note that per-drive rows are not real data yet.</summary>
    public const string PerDriveNote = "Per-drive status will appear here soon.";

    /// <summary>Shown when the user opens the Advanced view toggle before it has data.</summary>
    public const string AdvancedNote =
        "The Advanced view - detailed figures, history, and the watchdog's own footprint - " +
        "arrives in a later update.";

    /// <summary>Footer line: privacy stance in plain language.</summary>
    public const string FooterLine =
        "Nothing you see here ever leaves your PC. Free and open source.";
}