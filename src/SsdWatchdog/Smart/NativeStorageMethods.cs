using System.Runtime.InteropServices;

namespace SsdWatchdog.Smart;

/// <summary>
/// Win32 storage entry points used by the physical-drive mapping (ticket #5).
/// All are read-only, per-user queries - verified on real hardware to work
/// without admin rights (the spec: core features never require elevation).
/// Struct layouts follow the Windows SDK headers (winioctl.h / ntddstor.h)
/// and were byte-verified against a live 6-drive machine:
///   - VOLUME_DISK_EXTENTS: NumberOfDiskExtents at offset 0, 4 bytes of
///     alignment padding (DISK_EXTENT contains LARGE_INTEGER fields), then
///     DISK_EXTENT records of 24 bytes each: DiskNumber (DWORD) at +0,
///     StartingOffset (LARGE_INTEGER) at +8, ExtentLength (LARGE_INTEGER)
///     at +16.
///   - STORAGE_DEVICE_DESCRIPTOR: ProductIdOffset at +16, SerialNumberOffset
///     at +24 (both byte offsets into the same buffer; strings are zero-
///     terminated ASCII). smartmontools itself uses this query ("works
///     without admin rights" - os_win32.cpp).
/// </summary>
internal static class NativeStorageMethods
{
    /// <summary>IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS (winioctl.h: FILE_DEVICE_VOLUME base, function 0, buffered).</summary>
    public const uint IoctlVolumeGetVolumeDiskExtents = 0x00560000;

    /// <summary>IOCTL_STORAGE_QUERY_PROPERTY (ntddstor.h: FILE_DEVICE_MASS_STORAGE 0x2D, function 0x0500, buffered).</summary>
    public const uint IoctlStorageQueryProperty = 0x002d1400;

    /// <summary>STORAGE_PROPERTY_ID.StorageDeviceProperty (the device descriptor query).</summary>
    public const uint StorageDeviceProperty = 0;

    /// <summary>STORAGE_QUERY_TYPE.PropertyStandardQuery.</summary>
    public const uint PropertyStandardQuery = 0;

    public const uint OpenExisting = 3;
    public const uint ShareRead = 0x00000001;
    public const uint ShareWrite = 0x00000002;
    public const uint FileAttributesNormal = 0x80;

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    public static extern IntPtr CreateFileW(
        string fileName,
        uint desiredAccess,
        uint shareMode,
        IntPtr securityAttributes,
        uint creationDisposition,
        uint flagsAndAttributes,
        IntPtr templateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool DeviceIoControl(
        IntPtr hDevice,
        uint ioControlCode,
        IntPtr inBuffer,
        uint inBufferSize,
        IntPtr outBuffer,
        uint outBufferSize,
        out uint bytesReturned,
        IntPtr overLapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool CloseHandle(IntPtr hObject);
}