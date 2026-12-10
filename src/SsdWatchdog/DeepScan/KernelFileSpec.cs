namespace SsdWatchdog.DeepScan;

/// <summary>
/// Decoding-spec constants for Microsoft-Windows-Kernel-File (ticket #24):
/// transcribed from the manifest (docs/research/etw-file-write-attribution.md
/// Area 1; repnz 18990 snapshot) and VERIFIED against the live 26H2 manifest
/// by ticket #22's spike (research addendum A1). The keyword mask, event ids,
/// and provider identity are pinned by SsdWatchdog.Tests.DeepScan - the mask
/// arithmetic is a real bug class (the spike's selftest caught a wrong
/// hand-computed mask once), so the numbers must match the manifest.
/// </summary>
public static class KernelFileSpec
{
    public const string ProviderName = "Microsoft-Windows-Kernel-File";
    public static readonly Guid ProviderGuid = new("edd08927-9cc4-4e65-b970-c2560fb5c289");

    /// <summary>
    /// The dedicated named ETW session (ticket #24). NOT the NT Kernel Logger:
    /// that session is single-instance system-wide (research doc Area 1). The
    /// TraceEvent default session options reclaim a stale session of this name
    /// (spike-verified crash recovery), which is the stale-session reclaim the
    /// ticket requires.
    /// </summary>
    public const string SessionName = "SSDWatchdog-DeepScan";

    // Keywords (manifest masks; ANY-of matching - Velociraptor precedent).
    public const ulong KeywordFilename = 0x10;
    public const ulong KeywordFileio = 0x20;
    public const ulong KeywordOpend = 0x40;
    public const ulong KeywordCreate = 0x80;
    public const ulong KeywordRead = 0x100;
    public const ulong KeywordWrite = 0x200;
    public const ulong KeywordDeletePath = 0x400;
    public const ulong KeywordRenameSetlinkPath = 0x800;
    public const ulong KeywordCreateNewFile = 0x1000;

    /// <summary>
    /// The Deep-scan keyword set (ticket #24): write/create/create-new-file/
    /// filename keywords PLUS the path-churn keywords (delete-path,
    /// rename-set-link-path). Matches exactly EIDs 10/11/12/16/26/27/28/30.
    /// FILEIO (0x20) is deliberately EXCLUDED: the spec enables it "only if
    /// handle-close eviction of the name map proves worth its volume" - the
    /// spike never measured it - so the bounded LRU + TTL stands as the
    /// documented fallback, and the path-churn events (which DO carry the
    /// FileObject) provide namespace-mutation eviction at far lower volume.
    /// READ (0x100) is out of scope (writes only); OP_END (0x40) carries
    /// nothing the correlation needs.
    /// </summary>
    public const ulong DeepScanKeywords =
        KeywordFilename | KeywordCreate | KeywordWrite
        | KeywordDeletePath | KeywordRenameSetlinkPath | KeywordCreateNewFile; // 0x1E90

    // Event IDs (manifest task values).
    public const int EidNameCreate = 10;        // FILENAME; FileKey + FileName
    public const int EidNameDelete = 11;        // FILENAME; FileKey + FileName
    public const int EidCreate = 12;            // v0/v1; FILEIO|CREATE (matches on CREATE); CreateArgs
    public const int EidCleanup = 13;           // FILEIO only - NOT captured by DeepScanKeywords
    public const int EidClose = 14;             // FILEIO only - NOT captured by DeepScanKeywords
    public const int EidWrite = 16;             // v0/v1; FILEIO|WRITE (matches on WRITE); ReadArgs template
    public const int EidDeletePath = 26;        // DELETE_PATH; DeletePathArgs (FileObject + FilePath)
    public const int EidRenamePath = 27;        // RENAME_SETLINK_PATH; DeletePathArgs template
    public const int EidSetLinkPath = 28;       // RENAME_SETLINK_PATH; DeletePathArgs template
    public const int EidCreateNewFile = 30;     // v0/v1; CREATE_NEW_FILE; CreateArgs template
}