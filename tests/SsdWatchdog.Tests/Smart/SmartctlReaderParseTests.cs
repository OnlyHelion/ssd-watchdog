using SsdWatchdog.Smart;

namespace SsdWatchdog.Tests.Smart;

/// <summary>
/// The smartctl envelope's smart_support block -> <see cref="SmartSupportState"/>
/// (ticket #12): a drive-level "SMART is switched off" must arrive as its own
/// state, distinct from a genuine read failure, and a report that never said
/// anything about support must never be assumed to have said it. Fixtures are
/// the report shapes smartctl emits (identity + messages-only when SMART is
/// off); the parser is the contract under test - the live adapter is verified
/// on real hardware (spec: adapters verified through seams + real machines).
/// </summary>
public class SmartctlReaderParseTests
{
    /// <summary>A messages-only report for a drive whose SMART is switched off:
    /// identity present (smartctl reads it even with SMART off), no health
    /// block, smart_support saying available but not enabled.</summary>
    private const string SmartOffEnvelope = """
    {
      "device": { "name": "/dev/sdb", "type": "ata", "protocol": "ATA" },
      "model_name": "ST4000DM004-2CV104",
      "serial_number": "ZFN1VLJQ",
      "fw_version": "CC26",
      "user_capacity": { "bytes": 4000787030016, "blocks": 7814037168, "block_size": 512 },
      "smart_support": { "available": true, "enabled": false },
      "ata_version_8": false,
      "smartctl": {
        "version": [ 7, 5 ],
        "exit_status": 2,
        "messages": [
          { "string": "Smartctl is unable to read SMART data: SMART is disabled on this drive." }
        ]
      }
    }
    """;

    /// <summary>The healthy shape every drive on the test machine reports:
    /// support available and enabled, health block present.</summary>
    private const string HealthyEnvelope = """
    {
      "device": { "name": "/dev/sdc", "type": "ata", "protocol": "ATA" },
      "model_name": "Samsung SSD 860 EVO 500GB",
      "serial_number": "S4XBNZFN607510H",
      "smart_support": { "available": true, "enabled": true },
      "ata_smart_attributes": { "table": [ { "id": 5, "name": "Reallocated_Sector_Ct", "value": 100, "raw": 0 } ] },
      "smart_status": { "passed": true },
      "smartctl": { "version": [ 7, 5 ], "exit_status": 4 }
    }
    """;

    /// <summary>The REAL smartctl 7.5 Windows envelope for an enabled drive -
    /// the JSON companion of the human-readable sequence
    /// "SMART support is: Available - device has SMART capability." /
    /// "Enabled status cached by OS, trying SMART RETURN STATUS cmd." /
    /// "SMART support is: Enabled" (ticket #33's ground-truth probe of
    /// /dev/sdb, non-elevated, 2026-12-10). Trimmed to the fields the parser
    /// reads; field shapes kept exactly as smartctl emits them (raw as
    /// {value,string}, flags object, exit_status 4 with the admin-limited
    /// reads).</summary>
    private const string RealWindowsEnabledEnvelope = """
    {
      "json_format_version": [ 1, 0 ],
      "smartctl": { "version": [ 7, 5 ], "pre_release": false, "svn_revision": "5714",
        "argv": [ "smartctl", "--json=c", "-a", "/dev/sdb", "-d", "ata" ], "exit_status": 4 },
      "device": { "name": "/dev/sdb", "info_name": "/dev/sdb", "type": "ata", "protocol": "ATA" },
      "model_family": "Seagate BarraCuda 3.5 (SMR)",
      "model_name": "ST4000DM004-2CV104",
      "serial_number": "ZFN1VLJQ",
      "firmware_version": "0001",
      "in_smartctl_database": true,
      "smart_support": { "available": true, "enabled": true },
      "smart_status": { "passed": true },
      "ata_smart_attributes": { "revision": 10, "table": [
        { "id": 5, "name": "Reallocated_Sector_Ct", "value": 100, "worst": 100,
          "flags": { "value": 51, "string": "PO--CK ", "prefailure": true },
          "raw": { "value": 0, "string": "0" } },
        { "id": 241, "name": "Total_LBAs_Written", "value": 100, "worst": 253,
          "flags": { "value": 0, "string": "------ " },
          "raw": { "value": 53207804101, "string": "53207804101" } }
      ] },
      "spare_available": { "current_percent": 100 },
      "power_on_time": { "hours": 25542, "minutes": 11 },
      "power_cycle_count": 1878,
      "temperature": { "current": 32 }
    }
    """;

    [Fact]
    public void SmartSwitchedOffAtDriveLevelIsItsOwnState()
    {
        // Ticket #12: enabled=false with no health data is NOT a read failure -
        // the report told us the drive's SMART is switched off. The identity
        // (model/serial) still parses, so the mapping can still bind the
        // drive to its letter.
        var snapshot = SmartctlReader.ParseReport("/dev/sdb", SmartOffEnvelope, processExitCode: 2);

        Assert.False(snapshot.IsReadable);
        Assert.Equal(SmartSupportState.Disabled, snapshot.SmartSupport);
        Assert.Equal("ST4000DM004-2CV104", snapshot.ModelName);
        Assert.Equal("ZFN1VLJQ", snapshot.SerialNumber);
    }

    [Fact]
    public void EnabledSupportWithHealthDataStaysReadableAndEnabled()
    {
        var snapshot = SmartctlReader.ParseReport("/dev/sdc", HealthyEnvelope, processExitCode: 4);

        Assert.True(snapshot.IsReadable);
        Assert.Equal(SmartSupportState.Enabled, snapshot.SmartSupport);
    }

    [Fact]
    public void SupportAbsentEntirelyIsUnknownNotDisabled()
    {
        // Older smartctl / non-standard devices: no smart_support block.
        // Never assume more than the report said - the generic failure copy
        // stays the honest default.
        const string envelope = """
        {
          "device": { "name": "/dev/sda", "type": "ata", "protocol": "ATA" },
          "model_name": "Some Drive",
          "smartctl": { "version": [ 7, 4 ], "exit_status": 2, "messages": [ { "string": "Permission denied." } ] }
        }
        """;

        var snapshot = SmartctlReader.ParseReport("/dev/sda", envelope, processExitCode: 2);

        Assert.False(snapshot.IsReadable);
        Assert.Equal(SmartSupportState.Unknown, snapshot.SmartSupport);
    }

    [Fact]
    public void DriveReportingNoSmartSupportAtAllIsUnsupported()
    {
        // available=false: the drive/controller has no SMART to switch on -
        // distinct from switched-off (where enabling would help).
        const string envelope = """
        {
          "device": { "name": "/dev/sda", "type": "ata", "protocol": "ATA" },
          "model_name": "Some Drive",
          "smart_support": { "available": false, "enabled": false },
          "smartctl": { "version": [ 7, 5 ], "exit_status": 1, "messages": [ { "string": "Device does not support SMART." } ] }
        }
        """;

        var snapshot = SmartctlReader.ParseReport("/dev/sda", envelope, processExitCode: 1);

        Assert.False(snapshot.IsReadable);
        Assert.Equal(SmartSupportState.Unsupported, snapshot.SmartSupport);
    }

    [Fact]
    public void EnabledSupportWithNoHealthBlockIsEnabledNotDisabled()
    {
        // The transient read-failure shape (ticket #11): the drive says SMART
        // is enabled, yet this cycle's report carries no health block (device
        // busy, mid-read failure). The state stays Enabled - the failure is
        // the read, not the drive's support - so the cycle's retry can try
        // again and the generic failure copy stays honest.
        const string envelope = """
        {
          "device": { "name": "/dev/sdb", "type": "ata", "protocol": "ATA" },
          "model_name": "ST4000DM004-2CV104",
          "serial_number": "ZFN1VLJQ",
          "smart_support": { "available": true, "enabled": true },
          "smartctl": { "version": [ 7, 5 ], "exit_status": 2, "messages": [ { "string": "Read SMART data failed: device busy." } ] }
        }
        """;

        var snapshot = SmartctlReader.ParseReport("/dev/sdb", envelope, processExitCode: 2);

        Assert.False(snapshot.IsReadable);
        Assert.Equal(SmartSupportState.Enabled, snapshot.SmartSupport);
    }

    [Fact]
    public void TheRealEnabledEnvelopeNeverReadsAsSwitchedOff()
    {
        // Ticket #33: the envelope the live machine actually emits for an
        // enabled drive (the user's manual smartctl check: "SMART support is:
        // Enabled" on every ATA disk, via the OS-cached IDENTIFY + SMART
        // RETURN STATUS path) must parse as Enabled + readable - the
        // switched-off notice can never come from it.
        var snapshot = SmartctlReader.ParseReport("/dev/sdb", RealWindowsEnabledEnvelope, processExitCode: 4);

        Assert.True(snapshot.IsReadable);
        Assert.Equal(SmartSupportState.Enabled, snapshot.SmartSupport);
        Assert.Equal("ST4000DM004-2CV104", snapshot.ModelName);
        Assert.Equal("ZFN1VLJQ", snapshot.SerialNumber);
        // The real envelope's attribute rows carry raw as {value,string} -
        // the parser reads them (the wear totals depend on it).
        Assert.NotNull(snapshot.Attributes);
        Assert.Equal(53207804101, snapshot.Attributes!.Single(a => a.Id == 241).RawValue);
    }

    [Fact]
    public void EnabledFalseWithAHealthBlockStaysReadableAndNeverNotifies()
    {
        // Ticket #33's probe-failure shape when the follow-up reads still
        // succeed: smartmontools' single SMART RETURN STATUS probe failed
        // (its failure reads exactly like enabled=false) but the attribute
        // read landed - the envelope carries a health block. The snapshot
        // stays readable, so the notice's gate (!SmartAvailable && Disabled)
        // never fires: a drive that still reports health is never told it is
        // switched off.
        const string envelope = """
        {
          "device": { "name": "/dev/sdb", "type": "ata", "protocol": "ATA" },
          "model_name": "ST4000DM004-2CV104",
          "smart_support": { "available": true, "enabled": false },
          "smart_status": { "passed": true },
          "ata_smart_attributes": { "table": [ { "id": 5, "name": "Reallocated_Sector_Ct", "value": 100, "raw": 0 } ] },
          "smartctl": { "version": [ 7, 5 ], "exit_status": 4 }
        }
        """;

        var snapshot = SmartctlReader.ParseReport("/dev/sdb", envelope, processExitCode: 4);

        Assert.True(snapshot.IsReadable);
        Assert.Equal(SmartSupportState.Disabled, snapshot.SmartSupport);
    }
}