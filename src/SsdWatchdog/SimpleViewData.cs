using SsdWatchdog.Detection;
using SsdWatchdog.Signatures;

namespace SsdWatchdog;

/// <summary>
/// The Simple view's budget-problem placement (ticket #27): where each open
/// daily-budget problem lands - <see cref="NestedByDrive"/> maps a drive to
/// the problem rows nested under that drive's row (keys OrdinalIgnoreCase -
/// the drive-join convention), <see cref="Residual"/> keeps the problems with
/// no drive row to nest under (an honest fallback, never a silent drop - the
/// named-problem residual precedent).
/// </summary>
public sealed record SimpleViewBudgetProblems(
    IReadOnlyDictionary<string, IReadOnlyList<BudgetProblemRowViewModel>> NestedByDrive,
    IReadOnlyList<BudgetProblemRowViewModel> Residual);

/// <summary>
/// The Simple view's budget-problem projection (ticket #27): the open
/// daily-budget episodes plus the engine's attribution projection shape into
/// the Simple view's nested rows and residual list. The view stays a thin
/// projection: the words come from the tested copy seam (SimpleViewCopy),
/// the engine stays view-free, and the placement is pure logic. Pure module:
/// no WPF, no I/O, no state - unit-tested at the view-model seam (the
/// AdvancedViewData precedent).
/// </summary>
public static class SimpleViewData
{
    /// <summary>
    /// Projects the open daily-budget episodes (ticket #27). Each problem
    /// looks its process's attribution up by the episode's subject -
    /// normalised first (the PDH instance form "chrome#23" carries a "#N"
    /// suffix the attribution window's collector base names do not; the
    /// #26 join fix's coping, the app's process-name join convention), then
    /// case-insensitively (the #25 precedent): when the top volume - the
    /// projection's biggest-first entry - names a known drive the row list
    /// carries, the problem nests under that drive's row with the
    /// plain-language drive mention ("chrome
    /// wrote 14.2 GB, mostly to E:", the figure being the process's
    /// attributed total). Otherwise it keeps today's copy and carries the
    /// one-line Deep scan discovery hint in the residual list. A known top
    /// drive the row list does not carry keeps the drive mention in the
    /// residual list (honest fallback, never a silent drop). Order: the
    /// timeline's (newest first) is preserved within each placement.
    /// </summary>
    /// <param name="timeline">
    /// The engine's episode timeline (open + dismissed); only open
    /// daily-budget episodes project - a dismissed problem is history, and
    /// other kinds are not budget problems.
    /// </param>
    /// <param name="attribution">
    /// The engine's attribution projection (empty without Deep-scan data -
    /// the no-data state then falls back cleanly).
    /// </param>
    /// <param name="drivesWithRows">
    /// The drive letters the Simple view's row list carries (compared
    /// case-insensitively, like every other drive join in the app).
    /// </param>
    public static SimpleViewBudgetProblems BuildBudgetProblems(
        IReadOnlyList<IncidentEpisode> timeline,
        IReadOnlyList<ProcessAttribution>? attribution,
        IReadOnlyCollection<string> drivesWithRows)
    {
        var rowsForDrive = new HashSet<string>(drivesWithRows, StringComparer.OrdinalIgnoreCase);
        var nested = new Dictionary<string, List<BudgetProblemRowViewModel>>(StringComparer.OrdinalIgnoreCase);
        var residual = new List<BudgetProblemRowViewModel>();

        foreach (var episode in timeline)
        {
            if (episode.Kind != IncidentKind.DailyBudgetExceeded || !episode.IsOpen)
            {
                continue;
            }

            // The code-review fix's mirror of #26's join coping: the subject
            // carries the PDH instance form ("chrome#23") while the
            // attribution window's keys are the collector's base names
            // ("chrome") - normalise the subject (instance suffix + .exe)
            // before the case-insensitive compare, so a suffixed subject
            // still joins its family's attribution.
            string normalizedSubject = SignatureMatcher.NormalizeProcessName(episode.Subject);
            ProcessAttribution? processAttribution = attribution?.FirstOrDefault(a => string.Equals(
                a.ProcessName, normalizedSubject, StringComparison.OrdinalIgnoreCase));

            VolumeTotal? topVolume = processAttribution is { Volumes.Count: > 0 }
                ? processAttribution.Volumes[0]
                : null;

            if (topVolume?.Drive is { } drive && rowsForDrive.Contains(drive))
            {
                // With data: name the top drive, nest under its row. The
                // figure is the process's attributed total over the window.
                long totalBytes = processAttribution!.Volumes.Sum(v => v.WriteBytes);
                var row = new BudgetProblemRowViewModel
                {
                    Title = SimpleViewCopy.BudgetProblemDriveLine(episode.Subject, totalBytes, drive),
                };

                if (!nested.TryGetValue(drive, out var rows))
                {
                    rows = [];
                    nested[drive] = rows;
                }

                rows.Add(row);
            }
            else if (topVolume?.Drive is { } knownDrive)
            {
                // A known top drive the row list does not carry: the drive
                // mention is real data - keep it (no hint) in the residual
                // list rather than dropping silently.
                long totalBytes = processAttribution!.Volumes.Sum(v => v.WriteBytes);
                residual.Add(new BudgetProblemRowViewModel
                {
                    Title = SimpleViewCopy.BudgetProblemDriveLine(episode.Subject, totalBytes, knownDrive),
                });
            }
            else
            {
                // Without data (no attribution, no volumes, or an unknown
                // top drive): today's copy + the one-line discovery hint.
                residual.Add(new BudgetProblemRowViewModel
                {
                    Title = SimpleViewCopy.BudgetProblemTodayLine(episode.Subject),
                    Hint = SimpleViewCopy.DeepScanDiscoveryHint,
                });
            }
        }

        return new SimpleViewBudgetProblems(
            nested.ToDictionary(
                kv => kv.Key,
                kv => (IReadOnlyList<BudgetProblemRowViewModel>)kv.Value,
                StringComparer.OrdinalIgnoreCase),
            residual);
    }
}