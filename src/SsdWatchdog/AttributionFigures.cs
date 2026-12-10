namespace SsdWatchdog;

/// <summary>
/// The attribution figure's wording - ONE formatter both surfaces share
/// (code-review finding: SimpleViewCopy and AdvancedViewCopy carried
/// character-identical copies of it - an explicit no-drift requirement
/// implemented by copy-paste; the SignatureNote precedent - keeping both
/// surfaces' templates together is what stops them drifting apart - says
/// ONE shared helper both copy seams call instead). GB above 1 GB, MB
/// below, one decimal, invariant (the honest units the footprint figures
/// use). Pure module: no WPF, no I/O, no state - the no-drift pin lives
/// on the copy seams' tests (SsdWatchdog.Tests).
/// </summary>
internal static class AttributionFigures
{
    /// <summary>One byte count rendered in the attribution figures' units:
    /// GB above 1 GB, MB below, one decimal, invariant ("11.8 GB").</summary>
    internal static string Format(long bytes) => bytes >= 1_000_000_000
        ? $"{(bytes / 1_000_000_000.0).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)} GB"
        : $"{(bytes / 1_000_000.0).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)} MB";
}