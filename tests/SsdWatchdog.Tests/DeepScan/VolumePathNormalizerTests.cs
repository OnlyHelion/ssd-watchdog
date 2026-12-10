using SsdWatchdog.DeepScan;

namespace SsdWatchdog.Tests.DeepScan;

/// <summary>
/// The volume-to-drive path normalisation (ticket #24, ADR-0002 measured
/// caveat: file names arrive as \Device\HarddiskVolumeN\..., NOT drive
/// letters - research addendum A2; a normaliser that only knows drive letters
/// dumps everything into the null-drive bucket, spike-measured at 744 MB).
/// Pure logic over a volume-number -> drive-letter map; the map itself is
/// built by the QueryDosDevice adapter (hardware-verified, probe P4). The
/// spike's path-volume code had ordering bugs here, so the parsing edges are
/// pinned explicitly.
/// </summary>
public class VolumePathNormalizerTests
{
    // A measured-shape map: this machine's C: is HarddiskVolume4 (probe P4).
    private static readonly Dictionary<int, string> Map = new()
    {
        [4] = "C",
        [6] = "D",
        [8] = "E",
        [14] = "K",
    };

    [Fact]
    public void ADeviceVolumePathNormalisesToItsDriveLetter()
    {
        // The measured shape: \Device\HarddiskVolumeN\rest -> X:\rest.
        Assert.Equal(@"C:\Users\tonyc\file.dat",
            VolumePathNormalizer.Normalize(@"\Device\HarddiskVolume4\Users\tonyc\file.dat", Map));
        Assert.Equal(@"D:\spike22-load\a.bin",
            VolumePathNormalizer.Normalize(@"\Device\HarddiskVolume6\spike22-load\a.bin", Map));
    }

    [Fact]
    public void MultiDigitVolumeNumbersParseGreedy()
    {
        // HarddiskVolume14 (K:) must not mis-parse as 4 + "1"... the digit run
        // is read greedily, so 14 is one number.
        Assert.Equal(@"K:\data\x.log",
            VolumePathNormalizer.Normalize(@"\Device\HarddiskVolume14\data\x.log", Map));
        Assert.True(VolumePathNormalizer.TryParseHarddiskVolume(
            @"\Device\HarddiskVolume14\x", out int n, out string remainder));
        Assert.Equal(14, n);
        Assert.Equal(@"\x", remainder);
    }

    [Fact]
    public void AnUnmappedVolumePassesThroughUnchanged()
    {
        // A volume with no drive letter (hidden/system/reserved): pass the
        // \Device\ path through. #23's drive derivation yields null for it and
        // the row is still recorded - honest degradation, never a wrong drive.
        const string path = @"\Device\HarddiskVolume99\some\file.dat";
        Assert.Equal(path, VolumePathNormalizer.Normalize(path, Map));
    }

    [Fact]
    public void ADriveLetterPathPassesThroughUnchanged()
    {
        // The provider's shapes are \Device\ (addendum A2); a drive-letter path
        // (if one ever arrives) is already in seam shape - untouched.
        const string path = @"C:\already\fine.dat";
        Assert.Equal(path, VolumePathNormalizer.Normalize(path, Map));
    }

    [Fact]
    public void ANonDevicePathPassesThroughUnchanged()
    {
        // UNC, relative, other \Device\ namespaces: not our shape, untouched.
        Assert.Equal(@"\\server\share\f.txt", VolumePathNormalizer.Normalize(@"\\server\share\f.txt", Map));
        Assert.Equal(@"relative.txt", VolumePathNormalizer.Normalize("relative.txt", Map));
        Assert.Equal(@"\Device\LANMANServer\share\f.txt",
            VolumePathNormalizer.Normalize(@"\Device\LANMANServer\share\f.txt", Map));
    }

    [Fact]
    public void TheVolumeRootNormalisesToTheDriveRoot()
    {
        // \Device\HarddiskVolumeN with no file part: the drive root (one
        // backslash), never a bare "C:".
        Assert.Equal(@"C:\", VolumePathNormalizer.Normalize(@"\Device\HarddiskVolume4", Map));
    }

    [Fact]
    public void ParsingRejectsNearMisses()
    {
        // Not a volume path: no digits after the prefix, a non-separator after
        // the digits, or a short/empty string.
        Assert.False(VolumePathNormalizer.TryParseHarddiskVolume(@"\Device\HarddiskVolume", out _, out _));
        Assert.False(VolumePathNormalizer.TryParseHarddiskVolume(@"\Device\HarddiskVolumeX\y", out _, out _));
        Assert.False(VolumePathNormalizer.TryParseHarddiskVolume(@"\Device\HarddiskVolume4x\y", out _, out _));
        Assert.False(VolumePathNormalizer.TryParseHarddiskVolume(@"", out _, out _));
        Assert.False(VolumePathNormalizer.TryParseHarddiskVolume(@"C:\a", out _, out _));
    }

    [Fact]
    public void ParsingIsCaseTolerantOnThePrefix()
    {
        // The provider's casing is fixed, but the match is tolerant anyway.
        Assert.True(VolumePathNormalizer.TryParseHarddiskVolume(
            @"\device\harddiskvolume4\x", out int n, out _));
        Assert.Equal(4, n);
    }

    [Fact]
    public void AnEmptyMapPassesEverythingThrough()
    {
        const string path = @"\Device\HarddiskVolume4\file.dat";
        Assert.Equal(path, VolumePathNormalizer.Normalize(path, new Dictionary<int, string>()));
    }
}