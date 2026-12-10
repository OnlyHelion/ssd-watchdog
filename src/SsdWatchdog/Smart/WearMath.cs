namespace SsdWatchdog.Smart;

/// <summary>
/// The wear maths - the only place it lives (spec: wear computed at the engine
/// seam). Pure function of one SMART snapshot + the curated TBW table; no I/O,
/// no state. Tested through the Detection Engine, never directly.
///
/// Percentage priority (first signal that exists wins):
///   1. endurance_used - smartctl's drivedb-normalised figure (7.5+): trustworthy
///      per-model value for NVMe and ATA when the bundled drivedb knows the drive.
///   2. NVMe percentage_used - the raw log field (may exceed 100; 255 = saturated).
///   3. ATA vendor life attribute - direction from the drivedb name (see below).
///   4. TBW rating - total written bytes vs the curated model rating.
/// None of these existing is the HDD path: health + write totals, no percentage.
/// </summary>
internal static class WearMath
{
    public static WearInfo Compute(SmartDeviceSnapshot snapshot, TbwRatingTable ratings)
    {
        var health = HealthPassed(snapshot);

        double? percent = null;
        var source = WearSource.None;

        if (snapshot.EnduranceUsedPercent is { } endurance)
        {
            percent = endurance;
            source = WearSource.CuratedEndurance;
        }
        else if (snapshot.PercentageUsed is { } used)
        {
            // NVMe log field: allowed to exceed 100; devices saturate values
            // above 254 at 255. Passed through as-is - the figure is honest.
            percent = used;
            source = WearSource.NvmePercentageUsed;
        }
        else if (AtaLifePercent(snapshot) is { } life)
        {
            percent = life;
            source = WearSource.AtaLifeAttribute;
        }

        // Total written bytes and the curated rating feed both the TBW percentage
        // (when no stronger signal exists) and the honest totals shown without one.
        double? writtenBytes = null;
        if (snapshot.Protocol == SmartDeviceProtocol.Nvme && snapshot.DataUnitsWritten is { } units && units > 0)
        {
            // NVMe data_units_written counts 1000 x 512-byte units, rounded up;
            // 0 means "not reported", never a baseline. Decimal SI throughout.
            writtenBytes = units * 512_000.0;
        }
        else if (snapshot.Protocol == SmartDeviceProtocol.Ata)
        {
            writtenBytes = AtaWrittenBytes(snapshot);
        }

        double? writtenTb = writtenBytes is { } written ? written / TbBytes : null;
        double? ratedTbw = ratings.LookUp(snapshot.ModelName, snapshot.CapacityBytes);

        if (percent is null && writtenBytes is > 0 && ratedTbw is > 0)
        {
            percent = writtenBytes.Value / (ratedTbw.Value * TbBytes) * 100;
            source = WearSource.TbwRating;
        }

        return new WearInfo(
            SmartAvailable: snapshot.IsReadable,
            Source: source,
            PercentOfRatedEndurance: percent,
            WrittenTb: writtenTb,
            RatedTbwTb: ratedTbw,
            HealthPassed: health,
            PowerOnHours: snapshot.PowerOnHours,
            TemperatureC: snapshot.TemperatureC,
            ReallocatedSectors: FindRawValue(snapshot, 5),
            PendingSectors: FindRawValue(snapshot, 197),
            UncorrectableSectors: FindRawValue(snapshot, 198),
            SpareAvailablePercent: snapshot.SpareAvailablePercent,
            ModelName: snapshot.ModelName,
            Protocol: snapshot.Protocol,
            // Ticket #12: the report's smart_support state rides the wear info
            // untouched - the copy seams decide what it means for the line.
            SmartSupport: snapshot.SmartSupport,
            // Ticket #12's refinement: the device's identity + scan-open's
            // type hint ride along too - the switched-off notice pairs with
            // the Enable action, and that action addresses this device.
            DeviceName: snapshot.DeviceName,
            TypeHint: snapshot.TypeHint);
    }

    /// <summary>Decimal terabyte (10^12 bytes) - TBW ratings are decimal, per the ledger.</summary>
    private const double TbBytes = 1_000_000_000_000;

    /// <summary>ATA attribute ids that can carry a host-write total (units vary by vendor).</summary>
    private static readonly int[] WriteTotalIds = [241, 246];

    /// <summary>
    /// ATA host-write total in bytes. The raw value's units are vendor-specific
    /// (Seagate/WD count 512-byte LBAs, some count GB or 32 MiB units), so the
    /// drivedb-provided name decides: only interpret the count when the name
    /// states its units - an unlabelled counter is not guessed.
    /// </summary>
    private static double? AtaWrittenBytes(SmartDeviceSnapshot snapshot)
    {
        if (snapshot.Attributes is not { Count: > 0 })
        {
            return null;
        }

        foreach (var id in WriteTotalIds)
        {
            SmartAttribute? match = null;
            foreach (var a in snapshot.Attributes)
            {
                if (a.Id == id)
                {
                    match = a;
                    break;
                }
            }

            if (match is not { } attr)
            {
                continue;
            }

            if (UnitBytesFromName(attr.Name) is { } unitBytes && attr.RawValue > 0)
            {
                return attr.RawValue * unitBytes;
            }
        }

        return null;
    }

    /// <summary>Bytes per unit implied by a write-total attribute's drivedb name.</summary>
    private static double? UnitBytesFromName(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        if (name.Contains("32MiB", StringComparison.OrdinalIgnoreCase))
        {
            return 32 * 1024 * 1024;
        }

        if (name.Contains("MiB", StringComparison.OrdinalIgnoreCase))
        {
            return 1024 * 1024;
        }

        if (name.Contains("GB", StringComparison.OrdinalIgnoreCase))
        {
            return 1_000_000_000;
        }

        if (name.Contains("LBA", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("Sector", StringComparison.OrdinalIgnoreCase))
        {
            // ATA logical sector size: 512 bytes is the v1 assumption (the ATA
            // JSON envelope carries no logical_block_size; 4Kn consumer drives
            // are rare and their totals would be off by 8x - revisit if seen).
            return 512;
        }

        return null;
    }

    /// <summary>Raw value of an ATA attribute by id (null when not reported).</summary>
    private static long? FindRawValue(SmartDeviceSnapshot snapshot, int id)
    {
        if (snapshot.Attributes is not { Count: > 0 })
        {
            return null;
        }

        foreach (var a in snapshot.Attributes)
        {
            if (a.Id == id)
            {
                return a.RawValue;
            }
        }

        return null;
    }

    /// <summary>
    /// Health verdict: smart_status.passed from the envelope, overridden to false
    /// when any exit-status health bit is set (bit 3 = "DISK FAILING", bits 4/5 =
    /// prefail attributes at or below threshold at some point).
    /// </summary>
    private static bool? HealthPassed(SmartDeviceSnapshot snapshot)
    {
        const int healthBits = 8 | 16 | 32;
        if (snapshot.ExitStatus is { } exit && (exit & healthBits) != 0)
        {
            return false;
        }

        return snapshot.SmartStatusPassed;
    }

    /// <summary>ATA attribute ids that can carry a vendor life indicator.</summary>
    private static readonly int[] LifeAttributeIds = [231, 233, 202, 169, 232];

    /// <summary>
    /// Percentage used from a vendor ATA life attribute. There is no standard:
    /// ids and directions are vendor-specific, and the drivedb-provided NAME is
    /// the only safe guide - id 231 is "SSD Life Left" on Kingston/Phison/Silicon
    /// Motion but TEMPERATURE on Intel (the label trap), and an unlabelled
    /// attribute (drivedb does not know the model) is skipped rather than
    /// guessed, so a temperature reading can never become a false wear alarm.
    /// </summary>
    private static double? AtaLifePercent(SmartDeviceSnapshot snapshot)
    {
        if (snapshot.Attributes is not { Count: > 0 })
        {
            return null;
        }

        foreach (var id in LifeAttributeIds)
        {
            SmartAttribute? match = null;
            foreach (var a in snapshot.Attributes)
            {
                if (a.Id == id)
                {
                    match = a;
                    break;
                }
            }

            if (match is not { } attr || string.IsNullOrWhiteSpace(attr.Name))
            {
                continue;
            }

            string name = attr.Name;
            int value = Math.Clamp(attr.NormalizedValue, 0, 100);

            switch (id)
            {
                case 231:
                    // Intel trap: 231 = Temperature_Celsius. Only life/left names qualify.
                    if (name.Contains("Temperature", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    if (name.Contains("Life", StringComparison.OrdinalIgnoreCase) ||
                        name.Contains("Left", StringComparison.OrdinalIgnoreCase))
                    {
                        return 100 - value; // counts down 100 -> 0
                    }

                    continue;

                case 233:
                    // "Media_Wearout_Indicator" counts down 100 -> 1. Kingston's
                    // 233 "Lifetime_Writes_to_Flash" is GB written, not a life
                    // indicator - the "Wear" name guard excludes it.
                    if (name.Contains("Wear", StringComparison.OrdinalIgnoreCase))
                    {
                        return 100 - value;
                    }

                    continue;

                default:
                    // 202/169/232: direction from the name.
                    if (name.Contains("Remain", StringComparison.OrdinalIgnoreCase))
                    {
                        return 100 - value;
                    }

                    if (name.Contains("Used", StringComparison.OrdinalIgnoreCase))
                    {
                        return value;
                    }

                    continue;
            }
        }

        return null;
    }
}