namespace SsdWatchdog.Smart;

/// <summary>Transport protocol a SMART device was read over (from smartctl's report).</summary>
public enum SmartDeviceProtocol
{
    Unknown,
    Nvme,
    Ata,
}

/// <summary>
/// What the smartctl report says about SMART support on the drive itself - the
/// envelope's <c>smart_support</c> block (available + enabled). Distinct from
/// <see cref="SmartDeviceSnapshot.IsReadable"/>: a drive can be supported and
/// enabled yet unreadable this cycle (device busy, timeout - a transient read
/// failure), and a drive can report support it has switched off at the drive
/// level (factory default or user choice). Ticket #12.
/// </summary>
public enum SmartSupportState
{
    /// <summary>The report did not say (no smart_support block, or a field missing
    /// from it - older smartctl or a non-standard device). Never assume more.</summary>
    Unknown,

    /// <summary>SMART is supported and enabled on the drive.</summary>
    Enabled,

    /// <summary>SMART is supported but switched off at the drive level. The state
    /// is stable - it does not heal on its own; an elevated 'smartctl -s on' or the
    /// drive vendor's tool turns it back on. Ticket #33: the report's enabled=false
    /// is smartmontools' verdict through ONE SMART RETURN STATUS probe whose
    /// failure reads exactly like a disabled drive, so the sampling loop
    /// confirms the state with a second agreeing read before the notice shows.
    /// Ticket #12's refinement: the notice pairs with an [Enable] button that runs
    /// the bundled smartctl elevated on the user's explicit click - the ONLY path
    /// in the app that elevates or runs -s (never on startup, never
    /// automatically, never a retry of a cancel).</summary>
    Disabled,

    /// <summary>The drive/controller reports no SMART support at all
    /// (available=false): switching nothing on would help.</summary>
    Unsupported,
}

/// <summary>Which signal produced a drive's wear percentage (null when no signal exists).</summary>
public enum WearSource
{
    /// <summary>No endurance signal - health and write totals only (the HDD path).</summary>
    None,

    /// <summary>smartctl's drivedb-normalised endurance figure (endurance_used, 7.5+).</summary>
    CuratedEndurance,

    /// <summary>The NVMe SMART/Health log's percentage_used field.</summary>
    NvmePercentageUsed,

    /// <summary>A vendor ATA life attribute (231/233/202/169/232), direction from its name.</summary>
    AtaLifeAttribute,

    /// <summary>Total written bytes against the drive's curated TBW rating.</summary>
    TbwRating,
}

/// <summary>
/// One ATA SMART attribute row from smartctl's JSON (id 5/197/198 health counters,
/// 241/246 write totals, vendor life attributes). Name comes from drivedb.h when the
/// bundled database knows the model - the only reliable label source (attribute ids
/// are vendor-specific; e.g. 231 is "SSD Life Left" on Kingston but Temperature on Intel).
/// </summary>
/// <param name="Id">SMART attribute id.</param>
/// <param name="Name">drivedb-provided name (may be empty when the model is unknown).</param>
/// <param name="NormalizedValue">The normalised 0-100 (or 1-253) value column.</param>
/// <param name="RawValue">The raw 48/64-bit value column (units are vendor-specific).</param>
public readonly record struct SmartAttribute(int Id, string Name, int NormalizedValue, long RawValue);

/// <summary>
/// One device's SMART reading as produced by the smartctl adapter - plain data only,
/// no maths (the wear maths lives at the Detection Engine seam). Never throws on a
/// failed read: <see cref="IsReadable"/> is false and <see cref="ErrorMessage"/>
/// explains (messages-only JSON, permission denied, timeout, missing smartctl).
/// </summary>
/// <param name="DeviceName">smartctl device name (e.g. "/dev/sde" or "\\.\PHYSICALDRIVE4").</param>
/// <param name="ModelName">Model string from the report.</param>
/// <param name="SerialNumber">Serial number from the report, when present - the
/// strongest key for matching a device to its physical disk (NVMe serials
/// reported by smartctl and by Windows' storage descriptor can differ; the
/// model string is the fallback key).</param>
/// <param name="Protocol">nvme/ata as reported by smartctl.</param>
/// <param name="IsReadable">False when SMART could not be read (messages-only JSON,
/// access denied, timeout, missing smartctl) - the graceful-degradation signal.</param>
/// <param name="ErrorMessage">Why the read failed, when it did.</param>
/// <param name="ExitStatus">smartctl's 8-bit exit status (also in the JSON envelope).
/// Bits 3/4/5 are health flags; bits 0/1/2 mean "no data this cycle".</param>
/// <param name="SmartStatusPassed">smart_status.passed from the JSON envelope.</param>
/// <param name="EnduranceUsedPercent">smartctl 7.5 endurance_used.current_percent: the
/// drivedb-normalised percentage of rated endurance used (ATA via drivedb, NVMe from
/// the log). The most trustworthy percentage source when present.</param>
/// <param name="PercentageUsed">NVMe log percentage_used (allowed to exceed 100;
/// values above 254 are reported as 255 by the device).</param>
/// <param name="DataUnitsWritten">NVMe log data_units_written: 1000 x 512-byte units,
/// rounded up; bytes = value x 512,000. 0 means "not reported", never a baseline.</param>
/// <param name="CapacityBytes">user_capacity.bytes when the report includes it
/// (NVMe yes, ATA no) - used for capacity-banded TBW ratings.</param>
/// <param name="TemperatureC">Current temperature from the envelope.</param>
/// <param name="PowerOnHours">Power-on hours (envelope or NVMe log).</param>
/// <param name="PowerCycleCount">Power cycle count when reported.</param>
/// <param name="SpareAvailablePercent">NVMe available_spare.current_percent
/// (100 = all spare available).</param>
/// <param name="CriticalWarning">NVMe critical_warning bits (0 = none).</param>
/// <param name="MediaErrors">NVMe media_errors count.</param>
/// <param name="Attributes">ATA attribute table (empty for NVMe devices).</param>
/// <param name="SmartSupport">What the report says about SMART support on the drive
/// itself (the envelope's smart_support block). Defaults to
/// <see cref="SmartSupportState.Unknown"/> - a read that produced no report
/// (no output, unparseable JSON) never claims more than it saw.</param>
/// <param name="TypeHint">The <c>-d</c> type hint <c>--scan-open</c> reported for the
/// device (e.g. "sat" behind a RAID controller), or null when scan-open reported
/// none. Not part of the report itself - the reader carries it so every surface
/// that addresses the device again (ticket #12's Enable action, the post-enable
/// targeted re-read) can address it exactly as the fleet read did.</param>
public sealed record SmartDeviceSnapshot(
    string DeviceName,
    string ModelName,
    string? SerialNumber = null,
    SmartDeviceProtocol Protocol = SmartDeviceProtocol.Unknown,
    bool IsReadable = true,
    string? ErrorMessage = null,
    int? ExitStatus = null,
    bool? SmartStatusPassed = null,
    int? EnduranceUsedPercent = null,
    int? PercentageUsed = null,
    long? DataUnitsWritten = null,
    long? CapacityBytes = null,
    double? TemperatureC = null,
    long? PowerOnHours = null,
    long? PowerCycleCount = null,
    int? SpareAvailablePercent = null,
    int? CriticalWarning = null,
    long? MediaErrors = null,
    IReadOnlyList<SmartAttribute>? Attributes = null,
    SmartSupportState SmartSupport = SmartSupportState.Unknown,
    string? TypeHint = null);

/// <summary>
/// One SMART reading bound to the Simple view's drive letter, when the physical
/// drive behind the letter is known (the app-layer mapping resolves device -> disk
/// -> letter). Drive is null when the device has no lettered volume on this PC -
/// its wear is still reported per device for the Advanced view.
/// </summary>
/// <param name="Drive">Drive letter instance (e.g. "C:"), or null when unmapped.</param>
/// <param name="Snapshot">The device's SMART reading.</param>
public sealed record SmartWearObservation(string? Drive, SmartDeviceSnapshot Snapshot);

/// <summary>
/// One drive's computed wear at the Detection Engine seam: what the views show.
/// PercentOfRatedEndurance is the plain "how much of the rated write life is used"
/// figure (can exceed 100 on NVMe; null when no rating/signal exists - the HDD
/// path shows health and write totals instead).
/// </summary>
/// <param name="SmartAvailable">False when SMART could not be read this cycle.</param>
/// <param name="Source">Which signal produced the percentage (None when there is none).</param>
/// <param name="PercentOfRatedEndurance">Percentage of the drive's rated write life
/// used; null when unknown.</param>
/// <param name="WrittenTb">Decimal TB written in total, when the drive reported it.</param>
/// <param name="RatedTbwTb">The curated TBW rating matched for the model, in decimal TB.</param>
/// <param name="HealthPassed">null when health could not be determined.</param>
/// <param name="PowerOnHours">Power-on hours when reported.</param>
/// <param name="TemperatureC">Current temperature when reported.</param>
/// <param name="ReallocatedSectors">ATA attribute 5 raw count.</param>
/// <param name="PendingSectors">ATA attribute 197 raw count.</param>
/// <param name="UncorrectableSectors">ATA attribute 198 raw count.</param>
/// <param name="SpareAvailablePercent">NVMe available spare when reported.</param>
/// <param name="ModelName">The drive's model string.</param>
/// <param name="Protocol">The device's transport protocol as smartctl reported it
/// (ticket #8: the Advanced view's drive cards show the interface tag). Unknown
/// when the reader could not determine it.</param>
/// <param name="SmartSupport">What the report said about SMART support on the
/// drive itself (ticket #12). The wear lines use it to tell a drive-level
/// "switched off" state apart from a genuine read failure; it rides along with
/// the wear info so both views' copy seams can decide.</param>
/// <param name="DeviceName">The smartctl device name the reading came from
/// (e.g. "/dev/sde"). The wear line for a switched-off drive pairs with the
/// one action that turns SMART back on, and that action addresses the device
/// by this name (ticket #12's refinement) - so the identity rides the wear
/// info to both views. Empty when a fixture builds a WearInfo without one.</param>
/// <param name="TypeHint">The <c>-d</c> type hint scan-open reported for the
/// device (null when none), carried so the enable action can address the
/// device exactly as the fleet read did (ticket #12's refinement).</param>
public sealed record WearInfo(
    bool SmartAvailable,
    WearSource Source,
    double? PercentOfRatedEndurance,
    double? WrittenTb,
    double? RatedTbwTb,
    bool? HealthPassed,
    long? PowerOnHours,
    double? TemperatureC,
    long? ReallocatedSectors,
    long? PendingSectors,
    long? UncorrectableSectors,
    int? SpareAvailablePercent,
    string ModelName,
    SmartDeviceProtocol Protocol = SmartDeviceProtocol.Unknown,
    SmartSupportState SmartSupport = SmartSupportState.Unknown,
    string DeviceName = "",
    string? TypeHint = null);

/// <summary>
/// Per-device wear as the engine last computed it - the exposure surface for the
/// Advanced view (ticket #8): devices are keyed by smartctl device name and exist
/// even when no Simple-view drive letter maps to them. The unmapped ones
/// (Drive null) are the Advanced view's named-devices section; the mapped ones
/// already ride their drive cards.
/// </summary>
/// <param name="DeviceName">smartctl device name.</param>
/// <param name="ModelName">The drive's model string.</param>
/// <param name="Protocol">nvme/ata as reported.</param>
/// <param name="Drive">The drive letter this device maps to, or null when unmapped
/// (code-review finding 7: the mapping fact travels with the report so the UI can
/// tell the two surfaces apart honestly).</param>
/// <param name="Wear">The computed wear for this device.</param>
/// <param name="SampledAt">Engine clock time of the feed that produced this report.</param>
public sealed record DeviceWearReport(
    string DeviceName,
    string ModelName,
    SmartDeviceProtocol Protocol,
    string? Drive,
    WearInfo Wear,
    DateTimeOffset SampledAt);