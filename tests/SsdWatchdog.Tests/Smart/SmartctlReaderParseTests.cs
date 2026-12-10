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
}