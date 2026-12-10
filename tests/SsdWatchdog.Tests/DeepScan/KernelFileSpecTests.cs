using SsdWatchdog.DeepScan;

namespace SsdWatchdog.Tests.DeepScan;

/// <summary>
/// The decoding-spec constants (ticket #24): the provider identity, the keyword
/// mask, and the event ids, pinned against the manifest transcription in
/// docs/research/etw-file-write-attribution.md (Area 1; repnz 18990 snapshot,
/// verified live on 26H2 by ticket #22). The mask arithmetic is pinned because
/// the spike's selftest caught a real bug here once (0x1090 vs 0x1290) - the
/// numbers must match the manifest, never a hand-computed guess.
/// </summary>
public class KernelFileSpecTests
{
    [Fact]
    public void TheProviderIsTheKernelFileManifestProvider()
    {
        // The manifest provider (research doc Area 1), not the legacy kernel
        // parser and not the NT Kernel Logger session.
        Assert.Equal("Microsoft-Windows-Kernel-File", KernelFileSpec.ProviderName);
        Assert.Equal(Guid.Parse("edd08927-9cc4-4e65-b970-c2560fb5c289"), KernelFileSpec.ProviderGuid);
    }

    [Fact]
    public void TheDeepScanKeywordMaskIsTheTicketsAttributionSetPlusPathChurn()
    {
        // Ticket #24: "write/create/create-new-file/filename keywords +
        // path-churn keywords". Manifest masks: FILENAME 0x10, CREATE 0x80,
        // WRITE 0x200, DELETE_PATH 0x400, RENAME_SETLINK_PATH 0x800,
        // CREATE_NEW_FILE 0x1000.
        Assert.Equal(0x1E90UL, KernelFileSpec.DeepScanKeywords);
    }

    [Fact]
    public void TheKeywordMaskIsTheUnionOfItsManifestParts()
    {
        // The union arithmetic itself (the spike caught a wrong hand-computed
        // mask once): the product mask equals the sum of the six named parts.
        ulong union = KernelFileSpec.KeywordFilename
            | KernelFileSpec.KeywordCreate
            | KernelFileSpec.KeywordWrite
            | KernelFileSpec.KeywordDeletePath
            | KernelFileSpec.KeywordRenameSetlinkPath
            | KernelFileSpec.KeywordCreateNewFile;
        Assert.Equal(KernelFileSpec.DeepScanKeywords, union);
    }

    [Fact]
    public void TheKeywordMaskExcludesFileioReadAndOpEnd()
    {
        // FILEIO is the documented fallback decision (spec: "only if
        // handle-close eviction proves worth its volume" - never measured, so
        // bounded LRU + TTL + path-churn eviction stands); READ is out of
        // scope (writes only); OP_END carries nothing.
        Assert.Equal(0UL, KernelFileSpec.DeepScanKeywords & KernelFileSpec.KeywordFileio);
        Assert.Equal(0UL, KernelFileSpec.DeepScanKeywords & KernelFileSpec.KeywordRead);
        Assert.Equal(0UL, KernelFileSpec.DeepScanKeywords & KernelFileSpec.KeywordOpend);
    }

    [Fact]
    public void TheEventIdsMatchTheManifestTasks()
    {
        // Manifest task values (research doc Area 1): the events the product
        // decodes, plus the FILEIO-only eviction events it deliberately does
        // NOT enable (kept as constants so the decoder's "not captured"
        // comments stay checkable).
        Assert.Equal(10, KernelFileSpec.EidNameCreate);
        Assert.Equal(11, KernelFileSpec.EidNameDelete);
        Assert.Equal(12, KernelFileSpec.EidCreate);
        Assert.Equal(13, KernelFileSpec.EidCleanup);
        Assert.Equal(14, KernelFileSpec.EidClose);
        Assert.Equal(16, KernelFileSpec.EidWrite);
        Assert.Equal(26, KernelFileSpec.EidDeletePath);
        Assert.Equal(27, KernelFileSpec.EidRenamePath);
        Assert.Equal(28, KernelFileSpec.EidSetLinkPath);
        Assert.Equal(30, KernelFileSpec.EidCreateNewFile);
    }

    [Fact]
    public void TheSessionNameIsADedicatedNamedSession()
    {
        // Not the NT Kernel Logger (single-instance system-wide - research doc
        // Area 1 recommendation): a dedicated named session, reclaimed when
        // stale (TraceEvent default options).
        Assert.Equal("SSDWatchdog-DeepScan", KernelFileSpec.SessionName);
    }
}