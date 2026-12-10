using SsdWatchdog.Detection;

namespace SsdWatchdog;

/// <summary>
/// Plain-language copy for the Simple view and the anomaly toast (ticket 3).
///
/// Pure module: no WPF, no I/O, no state - unit-tested at the copy seam (the
/// ticket 2 convention). The plain-language rules stay: no jargon ("TBW",
/// "Signature", "incident", "threshold", "anomaly", ...), no false alarm when
/// nothing is wrong, calm tone. The winning look is the S2 variant on the A1
/// dark skin from prototype/ui-variations (design source of truth - never
/// merged).
/// </summary>
public static class SimpleViewCopy
{
    /// <summary>The one-line verdict when nothing is wrong.</summary>
    public const string AllClearVerdict = "All clear - watching your drives.";

    /// <summary>The verdict when at least one drive is writing excessively.</summary>
    public static string ProblemVerdict(IReadOnlyList<string> affectedDrives) => affectedDrives.Count switch
    {
        1 => $"Something is writing a lot to your {affectedDrives[0]} drive.",
        _ => $"Something is writing a lot to {affectedDrives.Count} of your drives.",
    };

    // ---------- tray quick status (code-review finding 6) ----------

    /// <summary>
    /// The tray's quick-status states: the tooltip and icon reflect the live
    /// verdict at a glance. Priority: a signature-confirmed problem beats
    /// active excessive writing, which beats an early warning, which beats
    /// all clear.
    /// </summary>
    public enum TrayStatus
    {
        /// <summary>Nothing needs attention (green check).</summary>
        AllClear,

        /// <summary>Installed software is inside a known affected range (amber).</summary>
        EarlyWarning,

        /// <summary>Drives are writing excessively (amber).</summary>
        WritingTooMuch,

        /// <summary>A signature-confirmed problem affects a drive (red).</summary>
        KnownProblem,
    }

    /// <summary>
    /// Classifies the tray status from the latest result: red when a
    /// signature-confirmed problem affects a drive, amber when drives are
    /// writing excessively, amber for an early warning (an installed version
    /// inside a known affected range), green when nothing needs attention.
    /// </summary>
    public static TrayStatus ClassifyTrayStatus(IReadOnlyList<DriveState> driveStates, int exposureCount)
    {
        if (driveStates.Contains(DriveState.KnownProblem))
        {
            return TrayStatus.KnownProblem;
        }

        if (driveStates.Contains(DriveState.WritingTooMuch))
        {
            return TrayStatus.WritingTooMuch;
        }

        return exposureCount > 0 ? TrayStatus.EarlyWarning : TrayStatus.AllClear;
    }

    /// <summary>
    /// The tray tooltip's verdict half (the App prefixes the brand name):
    /// plain language, calm, honest - the same rules as every Simple-view
    /// string. The excessive-writing verdict reuses the tested
    /// <see cref="ProblemVerdict"/> wording, which names the affected drives.
    /// </summary>
    public static string TrayTooltip(TrayStatus status, IReadOnlyList<string> affectedDrives) => status switch
    {
        TrayStatus.KnownProblem => "A known problem is affecting your drives.",
        TrayStatus.WritingTooMuch => ProblemVerdict(affectedDrives),
        TrayStatus.EarlyWarning => "An early warning about software on your PC.",
        _ => AllClearVerdict,
    };

    /// <summary>Per-drive status words (ticket 3's exact words).</summary>
    public const string StatusHealthy = "Healthy";
    public const string StatusWritingTooMuch = "Writing too much";

    /// <summary>Plain headline under a healthy drive row.</summary>
    public const string HealthyHeadline = "Nothing unusual detected on this drive.";

    /// <summary>Plain headline under a drive that is writing excessively.</summary>
    public const string ProblemHeadline = "Something keeps writing far more than it should to this drive.";

    /// <summary>Shown while the first samples are still being gathered.</summary>
    public const string GatheringNote = "Gathering information about your drives...";

    /// <summary>Shown when drive activity cannot be read on this PC.</summary>
    public const string UnavailableNote = "Drive activity can't be read on this PC.";

    /// <summary>
    /// Allowlisted writers (ticket #7): suppressed from alerts and incidents,
    /// but visible - a calm, muted line saying known-normal writers are
    /// writing and nothing is being done about them.
    /// </summary>
    public static string AllowlistedWritersNote(int count) => count == 1
        ? "1 allowlisted writer is writing - no action taken."
        : $"{count} allowlisted writers are writing - no action taken.";

    /// <summary>First toast line: what is happening, in plain language.</summary>
    public static string ToastHeadline(Incident incident) => incident.Kind switch
    {
        IncidentKind.SustainedIdleWrite => incident.Drive is null
            ? "Something is writing a lot while your PC was idle."
            : $"Something is writing a lot to your {incident.Drive} drive.",
        IncidentKind.DailyBudgetExceeded => UsualAmountWrittenLine(incident.Subject),
        _ => "Something unusual is writing to your drives.",
    };

    /// <summary>Second toast line: who is behind it (or an honest "don't know").</summary>
    public static string ToastBody(Incident incident, double dailyBudgetBytes) => incident.Kind switch
    {
        IncidentKind.SustainedIdleWrite => incident.TopWriterProcess == DetectionEngine.UnknownWriter
            ? "We couldn't pin down which program it was."
            : $"The biggest writer was {incident.TopWriterProcess}.",
        IncidentKind.DailyBudgetExceeded => $"It used more than {FormatGigabytes(dailyBudgetBytes)} in a single day.",
        _ => "You can open SSD Watchdog to see what is happening.",
    };

    /// <summary>Toast tag for defense-in-depth dedup (max 16 characters): stable per
    /// incident, so a re-shown toast replaces the old one instead of stacking.</summary>
    public static string ToastTag(Incident incident)
    {
        // FNV-1a 64-bit over the incident id, rendered as 16 hex chars.
        ulong hash = 14695981039346656037UL;
        foreach (byte b in System.Text.Encoding.UTF8.GetBytes(incident.Id))
        {
            hash ^= b;
            hash *= 1099511628211UL;
        }

        return hash.ToString("x16");
    }

    // ---------- ticket #4: named problems, Signature toasts, exposure warnings ----------

    /// <summary>
    /// Title of a named (Signature-confirmed) problem. Wording differs for
    /// vendor-confirmed bugs vs report-based complaints (spec: the Simple-view
    /// wording should differ accordingly).
    /// </summary>
    public static string NamedProblemTitle(SignatureMatch match) =>
        match.VendorConfirmed
            ? $"Known {match.Software} bug"
            : $"Reported {match.Software} problem";

    /// <summary>Detail under a named problem: the one fix action (nothing else).</summary>
    public static string NamedProblemDetail(SignatureMatch match) => match.FixAction;

    /// <summary>
    /// The timeline's plain-language note for a Signature-confirmed incident:
    /// "known &lt;software&gt; bug" for a vendor-confirmed bug, "reported
    /// &lt;software&gt; problem" for a report-based one - the same wording
    /// distinction as <see cref="NamedProblemTitle"/>, in the timeline's
    /// lowercase form ("&lt;subject&gt; - &lt;note&gt;"). The templates live
    /// in the copy seam, not the composition root (code-review finding 10);
    /// they live HERE because the bug/problem wording distinction is ticket
    /// #4's Simple-view convention and keeping both surfaces' templates
    /// together is what stops them drifting apart.
    /// </summary>
    public static string SignatureNote(bool vendorConfirmed, string software) =>
        vendorConfirmed
            ? $"known {software} bug"
            : $"reported {software} problem";

    /// <summary>Signature-match toast headline: names the bug (ticket #4, user story 10).</summary>
    public static string SignatureToastHeadline(SignatureMatch match) =>
        match.VendorConfirmed
            ? $"Known {match.Software} bug detected."
            : $"Reported {match.Software} problem detected.";

    /// <summary>Signature-match toast body: the one fix action (user story 11).</summary>
    public static string SignatureToastBody(SignatureMatch match) => match.FixAction;

    /// <summary>
    /// Exposure warning headline (ticket #4, user story 12): the installed
    /// software is one of the versions with the problem. No version numbers
    /// here - those belong inside the fix instruction only.
    /// </summary>
    public static string ExposureHeadline(ExposureResult exposure) =>
        exposure.VendorConfirmed
            ? $"Your {exposure.Software} is a version with a known problem."
            : $"Your {exposure.Software} is a version reported to cause this problem.";

    // ---------- budget problems (ticket #27): drive mention, discovery hint ----------

    /// <summary>
    /// The drive mention of a budget problem WITH attribution data (ticket
    /// #27, user story 17): the problem names the top drive in plain language
    /// - the "chrome wrote 14 GB, mostly to E:" phrasing (the trailing colon
    /// is the drive letter's own). The figure is the process's attributed
    /// total over the rolling window, in the same units the attribution
    /// figures use (GB above 1 GB, MB below, one decimal). Drive letters are
    /// fine; no jargon.
    /// </summary>
    public static string BudgetProblemDriveLine(string process, long totalBytes, string drive) =>
        $"{process} wrote {FormatAttributionBytes(totalBytes)}, mostly to {drive}";

    /// <summary>
    /// The today's copy of a budget problem WITHOUT attribution data (ticket
    /// #27, user story 18): the plain-language description of the problem the
    /// app already uses - one shared template with the toast headline, so the
    /// two surfaces can never drift apart. The row pairs it with the
    /// <see cref="DeepScanDiscoveryHint"/> discovery line.
    /// </summary>
    public static string BudgetProblemTodayLine(string process) => UsualAmountWrittenLine(process);

    /// <summary>
    /// The one-line discovery hint paired with today's copy WITHOUT data
    /// (ticket #27, user story 18): "Deep scan" is the feature name
    /// (glossary); the hint points at the Advanced view, where the
    /// file-level detail lives - the feature made discoverable from where
    /// users already look.
    /// </summary>
    public const string DeepScanDiscoveryHint = "Deep scan in the Advanced view shows which files.";

    /// <summary>
    /// The residual panel's header for budget problems without a drive row to
    /// nest under (ticket #27): plain language, matching the card's own words.
    /// No jargon - the Simple view's rule holds over the header too.
    /// </summary>
    public const string WritingMoreThanUsualHeader = "WRITING MORE THAN USUAL";

    /// <summary>
    /// The plain-language description of a daily-budget problem - the wording
    /// both surfaces share (the toast headline and the Simple-view problem
    /// row). One template lives here so the words stay identical (the
    /// SignatureNote precedent: keeping both surfaces' templates together is
    /// what stops them drifting apart).
    /// </summary>
    private static string UsualAmountWrittenLine(string subject) =>
        $"{subject} has written more than its usual amount today.";

    /// <summary>
    /// The attribution figure's wording, matching the Advanced timeline's
    /// figures for the same data (GB above 1 GB, MB below, one decimal,
    /// invariant - the honest units the footprint figures use).
    /// </summary>
    private static string FormatAttributionBytes(long bytes) => bytes >= 1_000_000_000
        ? $"{(bytes / 1_000_000_000.0).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)} GB"
        : $"{(bytes / 1_000_000.0).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)} MB";

    // ---------- ticket #6: Self-footprint footer ----------

    /// <summary>
    /// Plain-language Self-footprint line for the Simple-view footer (ticket #6,
    /// user story 31): how much this app has written today, measured with the
    /// same counters it watches. No jargon; the figure is honest and calm.
    /// </summary>
    public static string SelfFootprintLine(long todayBytes) => todayBytes switch
    {
        >= 1_000_000_000 =>
            $"This app has written about {(todayBytes / 1_000_000_000.0).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture)} GB today.",
        >= 1_000_000 =>
            $"This app has written about {(todayBytes / 1_000_000.0).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture)} MB today.",
        _ => "This app has written less than 1 MB today.",
    };

    private static string FormatGigabytes(double bytes)
    {
        double gigabytes = bytes / 1_000_000_000;
        return $"{gigabytes:0.#} GB";
    }
}