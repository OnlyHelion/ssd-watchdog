using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace SsdWatchdog.Smart;

/// <summary>
/// Binds SMART device snapshots to the Simple view's drive letters. Thin
/// adapter (no dedicated test surface in v1 - verified on real hardware and
/// through the running app). Must never throw: any mapping failure degrades
/// to "unmapped" observations (drive = null), which still reach the engine's
/// per-device reports for the Advanced view.
/// </summary>
public interface IPhysicalDriveMap
{
    IReadOnlyList<SmartWearObservation> MapToDrives(IReadOnlyList<SmartDeviceSnapshot> snapshots);
}

/// <summary>
/// The drive-letter &lt;-&gt; physical-disk mapping, built entirely from
/// read-only per-user Win32 queries (no admin, no WMI, no extra dependencies
/// - every step byte-verified on a live 6-drive machine, ticket #5 notes):
///
///   1. letter -> disk number: open the volume ("\\.\C:") and ask
///      IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS where its extents live.
///   2. disk number -> identity: IOCTL_STORAGE_QUERY_PROPERTY on
///      "\\.\PHYSICALDRIVE-n" returns the product (model) and serial -
///      the same query smartmontools itself uses without elevation.
///   3. snapshot -> disk: serial first (strongest key; SATA serials match
///      exactly), then model (NVMe serials reported by smartctl and by the
///      Windows storage descriptor differ - the model string is the exact
///      fallback). Each disk is consumed by at most one snapshot; identical
///      models are matched in report order (documented v1 limitation: per-
///      drive counters of two identical drives can be swapped, while model-
///      level figures are unaffected).
///
/// Disks with no lettered volume stay unmapped by design - their wear still
/// reaches the engine's per-device reports.
/// </summary>
public sealed class VolumeDiskMap : IPhysicalDriveMap
{
    private const int MaxDiskExtents = 64;
    private const int DescriptorBufferSize = 512;

    public IReadOnlyList<SmartWearObservation> MapToDrives(IReadOnlyList<SmartDeviceSnapshot> snapshots)
    {
        try
        {
            return MapCore(snapshots);
        }
        catch (Exception ex)
        {
            // Mapping is best-effort context: on any failure every snapshot
            // stays unmapped (wear still reported per device).
            Debug.WriteLine($"[ssd-watchdog] physical drive mapping failed: {ex.Message}");
            return snapshots.Select(s => new SmartWearObservation(null, s)).ToList();
        }
    }

    private static IReadOnlyList<SmartWearObservation> MapCore(IReadOnlyList<SmartDeviceSnapshot> snapshots)
    {
        var lettersByDisk = BuildLettersByDisk();
        var identities = BuildIdentities(lettersByDisk.Keys);
        var diskBySnapshot = MatchSnapshots(snapshots, identities);

        var observations = new List<SmartWearObservation>(snapshots.Count);
        foreach (var snapshot in snapshots)
        {
            string? drive = null;
            if (diskBySnapshot.TryGetValue(snapshot, out int disk) &&
                lettersByDisk.TryGetValue(disk, out var letters))
            {
                drive = letters.Count > 0 ? letters[0] : null;
            }

            observations.Add(new SmartWearObservation(drive, snapshot));
        }

        return observations;
    }

    /// <summary>Disk number -> lettered volumes on it (letters sorted, e.g. "C:").</summary>
    private static Dictionary<int, List<string>> BuildLettersByDisk()
    {
        var lettersByDisk = new Dictionary<int, List<string>>();

        DriveInfo[] drives;
        try
        {
            drives = DriveInfo.GetDrives();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[ssd-watchdog] drive enumeration failed: {ex.Message}");
            return lettersByDisk;
        }

        foreach (var drive in drives)
        {
            if (drive.DriveType is not (DriveType.Fixed or DriveType.Removable))
            {
                continue; // no optical/network drives in the Simple view rows
            }

            bool ready;
            try
            {
                ready = drive.IsReady;
            }
            catch (Exception)
            {
                ready = false;
            }

            if (!ready)
            {
                continue;
            }

            string volumePath = @"\\.\" + drive.Name.TrimEnd('\\'); // "C:\" -> "\\.\C:"
            foreach (int disk in GetVolumeDiskExtents(volumePath))
            {
                if (!lettersByDisk.TryGetValue(disk, out var letters))
                {
                    letters = [];
                    lettersByDisk[disk] = letters;
                }

                // Canonical "C:" form (letter + colon, no backslash) - the
                // same drive-string shape WriteRateSampler reports, so the
                // engine's wear lookup keys line up.
                letters.Add(drive.Name.TrimEnd('\\'));
            }
        }

        foreach (var letters in lettersByDisk.Values)
        {
            letters.Sort(StringComparer.OrdinalIgnoreCase);
        }

        return lettersByDisk;
    }

    /// <summary>
    /// The disk numbers a volume's extents live on (IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS).
    /// Empty on any failure (missing volume, access denied, unresponsive device).
    /// </summary>
    private static List<int> GetVolumeDiskExtents(string volumePath)
    {
        IntPtr handle = NativeStorageMethods.CreateFileW(
            volumePath,
            desiredAccess: 0,
            shareMode: NativeStorageMethods.ShareRead | NativeStorageMethods.ShareWrite,
            securityAttributes: IntPtr.Zero,
            creationDisposition: NativeStorageMethods.OpenExisting,
            flagsAndAttributes: 0,
            templateFile: IntPtr.Zero);

        if (handle == IntPtr.Zero || handle == new IntPtr(-1))
        {
            return [];
        }

        try
        {
            int bufferSize = 4 + MaxDiskExtents * 24; // count + padding + extents
            IntPtr buffer = Marshal.AllocHGlobal(bufferSize);
            try
            {
                if (!NativeStorageMethods.DeviceIoControl(
                        handle,
                        NativeStorageMethods.IoctlVolumeGetVolumeDiskExtents,
                        IntPtr.Zero,
                        0,
                        buffer,
                        (uint)bufferSize,
                        out _,
                        IntPtr.Zero))
                {
                    return [];
                }

                int count = Math.Min(Marshal.ReadInt32(buffer), MaxDiskExtents);
                var disks = new List<int>(count);
                for (int i = 0; i < count; i++)
                {
                    // DISK_EXTENT: DiskNumber (DWORD) at +0 within the 24-byte record;
                    // records start at buffer offset 8 (count + alignment padding).
                    int disk = Marshal.ReadInt32(buffer, 8 + i * 24);
                    if (disk >= 0)
                    {
                        disks.Add(disk);
                    }
                }

                return disks;
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
        finally
        {
            NativeStorageMethods.CloseHandle(handle);
        }
    }

    private readonly record struct DiskIdentity(int Number, string Model, string Serial);

    /// <summary>Identities for the given disk numbers (failures skipped - graceful).</summary>
    private static Dictionary<int, DiskIdentity> BuildIdentities(IEnumerable<int> diskNumbers)
    {
        var identities = new Dictionary<int, DiskIdentity>();

        foreach (int number in diskNumbers)
        {
            DiskIdentity? identity = QueryDiskIdentity(number);
            if (identity is { } found &&
                (!string.IsNullOrWhiteSpace(found.Model) || !string.IsNullOrWhiteSpace(found.Serial)))
            {
                identities[number] = found;
            }
        }

        return identities;
    }

    /// <summary>
    /// Model + serial of one physical disk via IOCTL_STORAGE_QUERY_PROPERTY
    /// (STORAGE_DEVICE_DESCRIPTOR: ProductIdOffset at +16, SerialNumberOffset
    /// at +24; strings are zero-terminated ASCII at those offsets).
    /// </summary>
    private static DiskIdentity? QueryDiskIdentity(int diskNumber)
    {
        string path = $"\\\\.\\PHYSICALDRIVE{diskNumber}";
        IntPtr handle = NativeStorageMethods.CreateFileW(
            path,
            desiredAccess: 0,
            shareMode: NativeStorageMethods.ShareRead | NativeStorageMethods.ShareWrite,
            securityAttributes: IntPtr.Zero,
            creationDisposition: NativeStorageMethods.OpenExisting,
            flagsAndAttributes: 0,
            templateFile: IntPtr.Zero);

        if (handle == IntPtr.Zero || handle == new IntPtr(-1))
        {
            return null; // disk not present / not openable: skip gracefully
        }

        try
        {
            byte[] query = new byte[12]; // STORAGE_PROPERTY_QUERY: PropertyId + QueryType (+1 spare byte)
            BitConverter.TryWriteBytes(query.AsSpan(0, 4), NativeStorageMethods.StorageDeviceProperty);
            BitConverter.TryWriteBytes(query.AsSpan(4, 4), NativeStorageMethods.PropertyStandardQuery);

            byte[] buffer = new byte[DescriptorBufferSize];
            IntPtr queryPtr = Marshal.AllocHGlobal(query.Length);
            IntPtr bufferPtr = Marshal.AllocHGlobal(buffer.Length);
            try
            {
                Marshal.Copy(query, 0, queryPtr, query.Length);
                if (!NativeStorageMethods.DeviceIoControl(
                        handle,
                        NativeStorageMethods.IoctlStorageQueryProperty,
                        queryPtr,
                        (uint)query.Length,
                        bufferPtr,
                        (uint)buffer.Length,
                        out uint returned,
                        IntPtr.Zero))
                {
                    return null;
                }

                int length = (int)Math.Min(returned, (uint)buffer.Length);
                Marshal.Copy(bufferPtr, buffer, 0, length);

                int productOffset = buffer.Length >= 20 ? BitConverter.ToInt32(buffer, 16) : 0;
                int serialOffset = buffer.Length >= 28 ? BitConverter.ToInt32(buffer, 24) : 0;

                return new DiskIdentity(
                    diskNumber,
                    ReadAscii(buffer, productOffset),
                    ReadAscii(buffer, serialOffset));
            }
            finally
            {
                Marshal.FreeHGlobal(queryPtr);
                Marshal.FreeHGlobal(bufferPtr);
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[ssd-watchdog] storage descriptor query failed for disk {diskNumber}: {ex.Message}");
            return null;
        }
        finally
        {
            NativeStorageMethods.CloseHandle(handle);
        }
    }

    private static string ReadAscii(byte[] buffer, int offset)
    {
        if (offset <= 0 || offset >= buffer.Length)
        {
            return string.Empty;
        }

        int end = offset;
        while (end < buffer.Length && buffer[end] != 0)
        {
            end++;
        }

        return Encoding.ASCII.GetString(buffer, offset, end - offset).Trim();
    }

    /// <summary>
    /// Snapshot -> disk number: serial pass first (exact, case-insensitive),
    /// then model pass (normalised equality). Each identity is consumed once.
    /// </summary>
    private static Dictionary<SmartDeviceSnapshot, int> MatchSnapshots(
        IReadOnlyList<SmartDeviceSnapshot> snapshots,
        Dictionary<int, DiskIdentity> identities)
    {
        var matches = new Dictionary<SmartDeviceSnapshot, int>();
        var consumed = new HashSet<int>();

        foreach (var snapshot in snapshots)
        {
            if (!string.IsNullOrWhiteSpace(snapshot.SerialNumber))
            {
                foreach (var (number, identity) in identities)
                {
                    if (consumed.Contains(number))
                    {
                        continue;
                    }

                    if (string.Equals(Normalize(snapshot.SerialNumber), Normalize(identity.Serial), StringComparison.OrdinalIgnoreCase))
                    {
                        matches[snapshot] = number;
                        consumed.Add(number);
                        break;
                    }
                }
            }
        }

        foreach (var snapshot in snapshots)
        {
            if (matches.ContainsKey(snapshot) || string.IsNullOrWhiteSpace(snapshot.ModelName))
            {
                continue;
            }

            foreach (var (number, identity) in identities)
            {
                if (consumed.Contains(number))
                {
                    continue;
                }

                if (string.Equals(Normalize(snapshot.ModelName), Normalize(identity.Model), StringComparison.OrdinalIgnoreCase))
                {
                    matches[snapshot] = number;
                    consumed.Add(number);
                    break;
                }
            }
        }

        return matches;
    }

    private static string Normalize(string value) =>
        string.Join(' ', value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}