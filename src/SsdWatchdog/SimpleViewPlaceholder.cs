namespace SsdWatchdog;

/// <summary>
/// Brand and standing copy for the main window (ticket 2).
///
/// Pure module: no WPF, no I/O, no state - unit-tested at the copy seam.
/// State-dependent copy (verdicts, per-drive status, toast text) lives in
/// <see cref="SimpleViewCopy"/> since ticket 3 replaced the placeholder with
/// real per-drive status. The plain-language rules stay: no jargon ("TBW",
/// "Signature match", "idle write rate"), no false alarm, calm tone. The
/// winning look is the S2 variant on the A1 dark skin from
/// prototype/ui-variations (design source of truth - never merged).
/// </summary>
public static class SimpleViewPlaceholder
{
    public const string BrandName = "SSD Watchdog";

    public const string BrandTagline = "keeps an eye on what writes to your drives";

    /// <summary>Shown when the user opens the Advanced view toggle before it has data.</summary>
    public const string AdvancedNote =
        "The Advanced view - detailed figures, history, and the watchdog's own footprint - " +
        "arrives in a later update.";

    /// <summary>Footer line: privacy stance in plain language.</summary>
    public const string FooterLine =
        "Nothing you see here ever leaves your PC. Free and open source.";
}