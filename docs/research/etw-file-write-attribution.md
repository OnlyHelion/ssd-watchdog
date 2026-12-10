# ETW per-process file-write attribution - feasibility notes (SSD Watchdog v2 deep scan)

Date: 2026-12-10. Researcher: subagent. Sources appended per area.

## Area 1: ETW providers for per-process file-write attribution

### Microsoft-Windows-Kernel-File
- Provider GUID: {EDD08927-9CC4-4E65-B970-C2560FB5C289} (implemented in ntoskrnl.exe).
  Sources: https://intel.mjolnirsecurity.com/artifact-etw-logs , https://kernullist.github.io/kernullist-blog/posts/etw-internals-deep-dive ,
  https://github.com/repnz/etw-providers-docs/blob/master/Manifests-Win10-18990/Microsoft-Windows-Kernel-File.xml
- Keywords (mask values from manifest): KERNEL_FILE_KEYWORD_CREATE, KERNEL_FILE_KEYWORD_DELETE_PATH (0x400), KERNEL_FILE_KEYWORD_READ (0x100),
  KERNEL_FILE_KEYWORD_WRITE (0x200), plus KERNEL_FILE_KEYWORD_FILEIO and KERNEL_FILE_KEYWORD_FILENAME (used by Velociraptor artifact).
- Key events (manifest, Win10 17134/18990):
  - EID 10 NameCreate, EID 11 NameDelete, EID 12 Create (UnicodeString FileName), EID 19 Rename, EID 27 RenamePath, EID 30 CreateNewFile
    (EID mapping confirmed by Velociraptor artifact Windows.ETW.KernelFile).
  - EID 16 Write / Write_V1: fields ByteOffset, Irp, ThreadId/IssuingThreadId, FileObject, FileKey, IOSize, IOFlags - **no FileName in the event**.
    Source: https://h0pe-ay.github.io/ETW-Microsoft-Windows-Kernel-File , manifest XML above.
- CONSEQUENCE: write events carry byte counts (IOSize) + FileObject pointer but NOT the file name. File name must be reconstructed by
  correlating FileObject pointer with earlier Create/Open/NameCreate events that DO carry the FileName string (handle reconstruction).
  This is the same pattern Procmon-style tools use.
- Velociraptor note: "We can only attach to this provider when running as NT_USER/SYSTEM" -> https://docs.velociraptor.app/artifact_references/pages/windows.etw.kernelfile
  (i.e., not attachable from a plain user context; admin/SYSTEM required).

### Full Kernel-File manifest (Win10 18990 - latest snapshot in repnz/etw-providers-docs; repo has no Win11 folder)
Source: https://raw.githubusercontent.com/repnz/etw-providers-docs/master/Manifests-Win10-18990/Microsoft-Windows-Kernel-File.xml
- Keywords: FILENAME=0x10, FILEIO=0x20, OP_END=0x40, CREATE=0x80, READ=0x100, WRITE=0x200,
  DELETE_PATH=0x400, RENAME_SETLINK_PATH=0x800, CREATE_NEW_FILE=0x1000.
- Events (v0/v1 pairs where noted):
  - 10 NameCreate / 11 NameDelete (FILENAME kw; FileKey + FileName)
  - 12 Create v0/v1 (FILEIO|CREATE; Irp, ThreadId, FileObject, CreateOptions, CreateAttributes, ShareAccess, **FileName**)
  - 13 Cleanup / 14 Close (FILEIO only; Irp, ThreadId, FileObject, FileKey)  <- map-eviction events, no name
  - 15 Read v0/v1 (FILEIO|READ; ByteOffset, Irp, ThreadId, FileObject, FileKey, IOSize, IOFlags[, ExtraFlags v1])
  - 16 Write v0/v1 (FILEIO|WRITE; same shape as Read + IOSize)  <- **the byte-count event; no FileName**
  - 17 SetInformation, 18 SetDelete, 19/29 Rename, 20 DirEnum, 21 Flush, 22 QueryInformation, 23 FSCTL,
    24 OperationEnd (OP_END; Irp, ExtraInformation, Status), 25 DirNotify (FILEIO only)
  - 26 DeletePath / 27 RenamePath / 28 SetLinkPath (DELETE_PATH / RENAME_SETLINK_PATH; **FilePath** present)
  - 30 CreateNewFile (CREATE_NEW_FILE; CreateArgs incl. **FileName**)
  - 31-34 Set/QuerySecurity, Set/QueryEA (v1, FILEIO)
- Keyword matching is ANY-of (Velociraptor enables 0x1490 = FILENAME|CREATE|DELETE_PATH|CREATE_NEW_FILE and gets
  EIDs 10/11/12/19/27/30 - consistent with OR semantics). Enabling FILEIO (0x20) alone pulls in Create/Read/Close/Flush/
  DirEnum/FSCTL/OperationEnd/DirNotify etc. = maximal volume; enabling only WRITE (0x200) gives writes but NO
  Close/Cleanup events, so the FileObject->name map cannot be evicted (stale entries + FileObject pointer-reuse risk).
- Practical keyword sets:
  - Minimal write-only: WRITE (0x200). Byte counts yes, names no, no eviction.
  - Attribution set: WRITE | CREATE | CREATE_NEW_FILE | FILENAME (+ DELETE_PATH | RENAME_SETLINK_PATH for path churn)
    + FILEIO if you accept Close/Cleanup for eviction and the extra volume.

### Microsoft-Windows-Kernel-IO
- winevt-kb lists "Microsoft-Windows-Kernel-IO" GUID {abf1f586-2e50-4ba8-928d-49044e6f0db7}, log type System,
  message file %SystemRoot%\system32\Microsoft-Windows-System-Events.dll (Windows 11 21H2 entry).
  Source: https://winevt-kb.readthedocs.io/en/latest/sources/eventlog-providers/Provider-Microsoft-Windows-Kernel-IO.html
- An IT SPY 2023 thesis figure references "Events and Tasks defined by the Microsoft-Windows-Kernel-IO provider".
  Source: https://www.itspy.cz/wp-content/uploads/2023/10/it_spy_2023_diplomova_prace_38.pdf
- VERIFIED (manifest inspected, Win10 18990 snapshot, 4.3 KB): Kernel-IO carries ONLY volume-mount events -
  EID 1 VolumeMountStart, 2 VolumeMountStop, 3 VolumeMountStop3 (keyword VolumeMounts=0x1; VolumeGuid + VolumeName),
  plus obfuscated tasks (FilterName, DumpEncryptionFailureReason). NOT file/data I/O. Useless for write attribution.
  Source: https://raw.githubusercontent.com/repnz/etw-providers-docs/master/Manifests-Win10-18990/Microsoft-Windows-Kernel-IO.xml
- Microsoft-Windows-Kernel-Disk {C7BDE69A-E1E0-4177-B6EF-283AD1525271} also exists (Analytic channel 0x10 only).
  Manifest (same repo, 2 KB): ZERO named events, obfuscated task_0/task_014 only. Templates show physical disk IRP
  records: (DiskNumber, IrpFlags, TransferSize, Reserved, ByteOffset, FileObject, IORequestPacket, HighResResponseTime).
  No file names, undocumented event IDs, and physical I/O != logical writes (cache coalescing). NOT a viable candidate.
  (An etducky.com blog claim that Kernel-Disk carries "file paths" is wrong per the actual manifest; that site looks
  AI-generated - do not trust it.) Sources: manifest XML above, https://etducky.com/blog/troubleshoot-windows-performance-etw

### Admin requirement
- Enabling kernel ETW providers needs SeSystemProfilePrivilege ("Profile system performance"), held by default only by
  Administrators and NT SERVICE\WdiServiceHost. Additionally, controlling ANY ETW session is checked against the
  per-provider-GUID security descriptor under HKLM\SYSTEM\CurrentControlSet\Control\WMI\Security, whose default grants
  go to SYSTEM, Administrators, service accounts and BUILTIN\Performance Log Users - not standard users.
  Sources: https://vilimpoc.org (dotfiles blobdiff README, xperf/wpr access-denied analysis),
  https://github.com/Idov31/EtwLeakKernel ("administrative privileges are required to start consuming from ETW providers"),
  https://github.com/Azure/diagnostics-eventflow/issues/141 (ETW capture needs admin or Performance Log Users),
  https://docs.fluentbit.io/manual/data-pipeline/inputs/event-tracing-windows.md (system logger sessions require admin).
- Kernel-File specifically: Velociraptor artifact notes it can only be attached when running as SYSTEM/admin.
  Source: https://docs.velociraptor.app/artifact_references/pages/windows.etw.kernelfile
- VERDICT: real-time Kernel-File consumption requires elevation (admin). Matches the app's existing explicit
  user-click elevation path (SmartEnableLauncher pattern). No non-admin way to enable the provider.

### Availability Win10 22H2 / Win11
- Manifest present since Win10 17134 (repnz has 17134, 18990 snapshots; provider implemented in ntoskrnl.exe per
  AFUNKT/BSI analysis). Same provider GUID on Win11; no newer manifest folder published in that repo (latest 18990).
  winevt-kb tracks the SAME GUID {edd08927} from Windows 2008/7/8.0 (message file advapi32.dll) through Win10
  1511..20H2 / 2016 / 2019 / Win11 21H2 (message file moved to Microsoft-Windows-System-Events.dll on Win8.1+).
  Source: https://winevt-kb.readthedocs.io/en/latest/sources/eventlog-providers/Provider-Microsoft-Windows-Kernel-File.html
- v1-only events 31-34 (Set/QuerySecurity, Set/QueryEA) already present in the 18990 snapshot. No public evidence of
  event-set changes on Win11 22H2-25H2 (repnz has no Win11 folder; winevt-kb coverage ends at 21H2). Provider lives in
  ntoskrnl.exe and is stable. SPEC ITEM: verify event set on target builds via `wevtutil gp Microsoft-Windows-Kernel-File
  /ge /gm` or EtwExplorer before locking decoders (PeekBuddy's own recommendation).
- Elastic Security Labs notes modern "System Provider GUIDs" (EnableTraceEx2 on system logger sessions, Win10 SDK 20348+
  era) are a DIFFERENT control surface from the Microsoft-Windows-Kernel-* manifest providers; Kernel-File remains the
  manifest provider to enable. Source: https://www.elastic.co/security-labs/blog/kernel-etw-best-etw
- SESSION TYPE nuance (matters for architecture):
  - MS docs say "The NT Kernel Logger session is the only session that can accept events from kernel event providers"
    (nt-kernel-logger-constants.md) - that refers to the LEGACY class-based kernel events (e.g. FileIoGuid 90cbdc39-...).
    Source: https://github.com/MicrosoftDocs/win32/blob/docs/desktop-src/ETW/nt-kernel-logger-constants.md
  - Empirically, manifest kernel providers DO work on named sessions: a 2017 SO example enables
    Microsoft-Windows-Kernel-File on named session "ETWEventSession" with keyword 0x200 and receives real Write events
    (header PID valid, e.g. PID=11376, IOSize=7, IssuingThreadId present).
    Source: https://stackoverflow.com/questions/46060945/get-filename-from-fileobject-or-filekey-in-event-trace-etw-file-log-c-sharp
  - NT Kernel Logger is single-instance system-wide: goetw notes enabling kernel flags "can fail if another kernel
    session is already running"; PeekBuddy says flatly "The NT Kernel Logger is single-instance; do not use it."
  - RECOMMENDATION: dedicated named session (e.g. "SSDWatchdog-DeepScan") + EnableProvider(Guid edd08927, level,
    keywords); stop any stale session of that name at start (TraceEventSessionOptions.NoRestartOnCreate exists);
    verify empirically on 22H2 + Win11 target builds.
- PID validity: modern Kernel-File manifest events carry the issuing PID in the event header (SO example; Velociraptor
  correlates System.ProcessID; PeekBuddy uses EVENT_HEADER.ProcessId). The old MSDN Win7 caveat that "process and
  thread id values of the IO events ... are not valid" applies to the LEGACY Win7 kernel-trace events, not this provider.
  Sources: https://learn.microsoft.com/en-us/archive/msdn-magazine/2009/october/core-instrumentation-events-in-windows-7-part-2 ,
  https://docs.velociraptor.app/artifact_references/pages/windows.etw.kernelfile

## Area 2: TraceEvent library
- NuGet package id: **Microsoft.Diagnostics.Tracing.TraceEvent** (not "TraceEvent"; the bare "TraceEvent" id is an old
  unrelated/legacy package). Latest: **4.0.2** (2026-11-20); 4.0.0 (2026-10-14); 3.2.x line through 3.2.8; 3.1.x line
  widely used (3.1.21 had 22M downloads). Source: https://www.nuget.org/packages/Microsoft.Diagnostics.Tracing.TraceEvent
- License: **MIT** (NuGet page "MIT license" link; repo microsoft/perfview). Source: same NuGet page.
- Target frameworks: package contains **netstandard2.0** only; NuGet computes compatibility for net5.0..net10.0(-windows)
  and net461..net481. So it works on .NET 10 (netstandard2.0 is consumable by net10.0). Documentation says ".NET Desktop
  4.6.2+ or .NET/.NET Core netstandard2.0+". Sources: NuGet page Frameworks tab,
  https://github.com/Microsoft/perfview/blob/master/documentation/TraceEvent/TraceEventLibrary.md
- Dependencies (netstandard2.0): Microsoft.Diagnostics.NETCore.Client >= 0.2.661903, Microsoft.Win32.Registry >= 5.0.0,
  System.Collections.Immutable >= 10.0.7, System.Reflection.Metadata >= 9.0.8, System.Reflection.TypeExtensions >= 4.7.0,
  System.Runtime.CompilerServices.Unsafe >= 6.1.2, System.Text.Json >= 10.0.3. (NuGet Dependencies tab.)
- Built-in Kernel-File decoder: class **MicrosoftWindowsKernelFileTraceEventParser** exists in
  src/TraceEvent/Parsers/Microsoft-Windows-Kernel-File.cs (provider GUID + Keywords enum matching the manifest:
  Filename=0x10, Fileio=0x20, Opend=0x40, Create=0x80, Read=0x100, Write=0x200, Deletepath=0x400,
  Renamesetlinkpath=0x800, Createnewfile=0x1000). BUT as of main it only wires up ONE event: EID 12 Create ->
  FileIOCreateTraceData (forwards to Microsoft.Diagnostics.Tracing.Parsers.Kernel types with Kernel state).
  No built-in Write/Read event decoder in that file. Source:
  https://github.com/microsoft/perfview/blob/main/src/TraceEvent/Parsers/Microsoft-Windows-Kernel-File.cs
- Package contents (4.0.2 nupkg, inspected 2026-12-10):
  - lib/netstandard2.0: Microsoft.Diagnostics.Tracing.TraceEvent.dll (3.2 MB), Microsoft.Diagnostics.FastSerialization.dll,
    Dia2Lib.dll (58 KB, COM interop), TraceReloggerLib.dll (23 KB, COM interop).
  - build/native/{x86,amd64,arm64}: KernelTraceControl.dll (181-260 KB), msdia140.dll (2.1-5 MB, DIA symbol SDK).
  - build/Microsoft.Diagnostics.Tracing.TraceEvent.props: unconditionally adds the arch-matching native DLLs +
    TraceReloggerLib.dll + Dia2Lib.dll as <None> items with CopyToOutputDirectory=PreserveNewest
    (conditions: ProcessorArchitecture msil/x86/amd64/arm64 + RID win-*).
  - SINGLE-FILE IMPLICATION: a net10.0-windows x64 win-x64 self-contained single-file publish would pick up
    amd64\KernelTraceControl.dll + amd64\msdia140.dll (~2.5 MB) + the 2 COM interop assemblies as content items
    unless removed. msdia140/Dia2Lib/TraceReloggerLib are PerfView symbol/relogger features, not needed for a plain
    ETW consumer. VERIFIED: KernelTraceControl.dll is P/Invoked only by ETWKernelControl.cs (WPT Kernel Trace Control
    API: StartKernelTrace with stack-tracing IDs, StartWindowsHeapSession, CreateMergedTraceFile used by
    ZippedETLWriter) and is loaded lazily from an arch subfolder; a plain named-session + EnableProvider consumer never
    touches it. So for deep scan ALL FOUR extra binaries (KernelTraceControl.dll, msdia140.dll, Dia2Lib.dll,
    TraceReloggerLib.dll) are dead weight - remove the props-added items (<None Remove=...> after the PackageReference)
    or mark ExcludeFromSingleFile; ~2.5 MB saved. Sources:
    https://github.com/microsoft/perfview/blob/main/src/TraceEvent/ETWKernelControl.cs ,
    https://lowleveldesign.wordpress.com/2020/10/13/a-cpu-sampling-profiler-in-less-than-200-lines (CreateMergedTraceFile
    usage), package props file (inspected).
- PRIVILEGE HANDLING: TraceEventSession enables SeSystemProfilePrivilege itself internally
    (TraceEventSession.cs: "The Profile event requires the SeSystemProfilePrivilege to succeed, so set it." +
    SetPrivilege(SE_SYSTEM_PROFILE_PRIVILEGE) calls); SetDebugPrivilege() (SeDebugPrivilege) is a separate opt-in.
    An ELEVATED process therefore needs no manual privilege code; a non-elevated process gets access denied.
    Source: https://raw.githubusercontent.com/microsoft/perfview/main/src/TraceEvent/TraceEventSession.cs
- RELEASE NOTES v4.0.0 (2026-10-14): "PerfView and TraceEvent 4.0.0 require Windows 10+ to run"; "Remove 32-bit support
    from PerfView" (PerfView only); security hardening (validate serialized string lengths, kernel thread/EventPipe
    payload bounds). Fine for SSD Watchdog (Win10 22H2+, x64-only). 4.0.2 (2026-11-20) is a patch. Actively maintained
    (BenchmarkDotNet, 93M downloads/period, depends on it). Source:
    https://github.com/microsoft/perfview/releases/tag/v4.0.0
- Known single-file issues in the tracker: #2035 (2025) turned out to be user error ("mea culpa" - empty amd64 folder
  in their repro); #1002 (2019, .NET Core 3.0 era) COM interop DLL BundleRelativePath clash - pre-netstandard2.0-only
  packaging; #814 (2018) native DLL relative-location probing hack. No open single-file blocker found for the current
  netstandard2.0-only package. Sources: https://github.com/microsoft/perfview/issues/2035 ,
  https://github.com/microsoft/perfview/issues/1002 , https://github.com/microsoft/perfview/issues/814
- TraceEventSession API surface (from ProcMonX usage, 2018-2020 code): constructor
  TraceEventSession(KernelTraceEventParser.KernelSessionName, TraceEventSessionOptions.NoRestartOnCreate) with
  BufferSizeMB = 128 and CpuSampleIntervalMSec; EnableKernelProvider(keywords); source.Process() on a dedicated
  low-priority thread; session.EventsLost property for drop reporting; Flush()/Stop(); static SetDebugPrivilege().
  Source: https://raw.githubusercontent.com/zodiacon/ProcMonX/master/ProcMonX/Tracing/TraceManager.cs
- KernelTraceEventParser (Microsoft.Diagnostics.Tracing.Parsers.Kernel) has built-in Kernel-File decoders:
  FileIOCreate, FileIORead, FileIOWrite, FileIOClose, FileIOFlush, FileIOFileDelete, FileIORename, FileIOMapFile,
  FileIOUnmapFile, FileIOMapFileDCStart/Stop (ProcMonX wires all of these on a kernel session).
  Source: same TraceManager.cs.
- IMPORTANT DISTINCTION (verified in source): KernelTraceEventParser lives at
    src/TraceEvent/Parsers/KernelTraceEventParser.cs (566 KB, namespace Microsoft.Diagnostics.Tracing.Parsers.Kernel)
    and its FileIO* events belong to the LEGACY "Windows Kernel" provider (GUID 9e814aad-3204-11d2-9a82-006008a86939),
    matched by task GUID + opcode and enabled via NT Kernel Logger flags (Keywords: DiskFileIO=0x200 "mapping of file
    IDs to actual (kernel) file names", DiskIO=0x100, Process=0x1, ImageLoad=0x4, ...). ProcMonX used that legacy path.
    It is NOT the Kernel-File manifest provider.
    Source: https://raw.githubusercontent.com/microsoft/perfview/main/src/TraceEvent/Parsers/KernelTraceEventParser.cs
- For the manifest provider (edd08927) the built-in MicrosoftWindowsKernelFileTraceEventParser wires ONLY Create
    (EID 12). Options for Write/Close/etc.: (a) hand-written event templates from the manifest XML (small - ~6 events,
    quoted in Area 1), (b) TDH-based generic decoding via RegisteredTraceEventParser (decodes ANY registered provider
    by name at runtime - the SO example shows Kernel-File Write events decoded with IOSize/IssuingThreadId through
    RegisteredTraceEventParser.All + PayloadByName), or (c) TraceParserGen from the manifest. Recommendation: (a) or (b);
    (b) needs no generated code. Sources: parser file above, SO link above.

## Area 3: Event volume, filtering, pitfalls
- ETW throughput ceiling: "ETW is implemented in the kernel and can easily handle 100,000 events/second".
  Source: https://spin.atomicobject.com/etw-performance-analysis
- Same source, important semantics: "Disk read/write events only occur when a request is satisfied by the disk.
  If a request was answered from the OS cache, it will only trigger File IO events." (i.e., file-level events fire
  regardless of cache; disk-level events only on physical I/O - Kernel-File is the file-level layer.)
- Procmon (minifilter-based, captures ALL file/registry/process ops) on an idle Windows machine generates
  "thousands of events per second" - upper bound reference for what full-op tracing looks like.
  Source: https://www.reverseengineering.app/en/learn/behavioral-monitoring
- PeekBuddy (Rust file monitor, Oct 2026) design notes for ETW Kernel-File attribution - directly on point:
  - "ETW is best-effort: events drop under load. Attribution is enrichment, never a loss signal for file events."
  - Real-time sessions deliver on buffer fill or flush timer (latency/wake implications).
  - "The NT Kernel Logger is single-instance; do not use it." (use a named session instead)
  - Health: poll EventsLost / RealTimeBuffersLost via ControlTraceW(QUERY); treat increases as "attribution degraded".
  - Planned spike measured CPU overhead at 10k and 100k ev/s churn (issue closed as not planned before publishing
    numbers; no ev/s figure published).
  - Source: https://github.com/nobuddyorg/PeekBuddy/issues/80
- Event loss causes (MS docs): real-time consumer not consuming fast enough, or backing file/disk too slow;
  no control over the missing events. Source: https://github.com/MicrosoftDocs/win32/blob/docs/desktop-src/ETW/about-event-tracing.md
- Consumer-side strategies observed in the wild:
  - Kernel-side keyword filtering (EnableTraceEx2 MatchAnyKeyword) is the main volume lever - e.g. Velociraptor
    0x1490 (FILENAME|CREATE|DELETE_PATH|CREATE_NEW_FILE) skips all READ/WRITE/FILEIO chatter.
  - ProcMonX: 128 MB session buffers (BufferSizeMB), dedicated lowest-priority processing thread, consumer-side
    filters (ProcessIdFilter / ProcessNameFilter - ETW has no producer-side PID filter for these providers).
  - PeekBuddy: EVENT_TRACE_NO_PER_PROCESSOR_BUFFERING, fixed-layout parsing instead of generic TDH, bounded LRU
    for the FileObject->name map, ring buffer for correlation.
- (Concrete ev/s figure for WRITE-only Kernel-File on a busy desktop: not found in public sources; the deep-scan
  spec should include a measured spike. Reasonable expectation: hundreds to low thousands of write events/s on a
  busy desktop based on Procmon idle "thousands/s" for ALL ops and ETW's 100k/s ceiling.)

## Area 4: Non-admin alternatives (and why weaker)
- USN journal (fsutil/DeviceIoControl FSCTL_READ_USN_JOURNAL):
  - Privileged read needs SeManageVolumePrivilege => admin in practice.
    Sources: https://www.meziantou.net/reading-usn-journal-with-dotnet.htm ,
    https://github.com/wangfu91/usn-journal-rs ("require Windows and Administrator privileges"),
    PowershellGallery WindowsSecurityAudit Get-FileSystemJournal.ps1 (warns admin required).
  - Non-admin path exists since Win10: FSCTL_READ_UNPRIVILEGED_USN_JOURNAL works for a standard user via
    guid-dir / FILE_TRAVERSE / backup-root handles (measured on 24H2 26100 + 25H2 26200, NTFS and ReFS).
    Source: https://raw.githubusercontent.com/nobuddyorg/PeekBuddy/main/docs/spikes/0001-unprivileged-usn.md
  - BUT on NTFS the records NEVER carry file names (empty for every token incl. admin on 24H2/25H2) - only FRN +
    parent FRN; naming requires a cached FRN->path map + OpenFileById, which cannot name deleted files.
    Same source. (ReFS edge: privileged read returned names to a standard user on diskpart ReFS VHDs - unconfirmed
    on client SKUs, "a lead and not a basis for a decision".)
  - FATAL for this feature regardless of privileges: USN records carry NO process identity and NO byte counts
    (reason flags only). Cannot answer "which process wrote N bytes to which file".
- FileSystemWatcher / ReadDirectoryChangesW(-Ex):
  - No admin needed; but per-directory watches only, name+action only (no byte counts), no writing-process identity,
    buffer overflow = silent gap (zero-byte completion), watch dies on root deletion, volume detach hangs pending read.
  - Measured (PeekBuddy spike 0002, Win11 26200 + Server 2025, NTFS): ~107 B/record; 1 MiB buffer per watch survives
    100 ms reader stalls at ~36k records/s; 64 KiB overflows at 50 ms stalls; writer-bound ~9.5k file ops/s on a
    4-vCPU runner, ~1.9k ops/s on an owner N150 laptop. Sources:
    https://raw.githubusercontent.com/nobuddyorg/PeekBuddy/main/docs/spikes/0002-rdcw-throughput.md
  - Also: RDCW gives no attribution across processes and misses everything outside watched trees.
- Security auditing event 4663 (Object Access):
  - Requires TWO admin-configured things: audit policy (auditpol /subcategory "File System") AND a SACL on each
    audited object (icacls /audit, Set-Acl, or GPO Global Object Access Auditing). Without SACL: nothing logged.
  - Logs process name + access mask (e.g. 0x2/0x4 write bits, 0x10000 delete) but NO byte counts; success-only
    (no failure events); SACLs do not follow renames reliably (MS Q&A: 4663 missing after rename scenarios).
  - Volume: "Everyone:All access" on a busy dir = hundreds of thousands of events/min; Security log default 20 MB
    wraps fast. Reading the Security log itself needs admin or Event Log Readers membership.
  - Sources: https://www.evtxparser.com/en/events/security/4663 ,
    https://www.manageengine.com/products/active-directory-audit/how-to/track-changes-in-shared-folder-on-file-server.html ,
    https://learn.microsoft.com/en-us/answers/questions/6077402/ , https://wolfcore.co.uk/resources/detection-and-response/windows-event-id-4663-object-access
  - Verdict: workable only for a handful of pre-designated sensitive paths; cannot cover "all writes on all drives"
    and still needs admin to set up + admin/ELR to read. Weaker than ETW on every axis for this feature.

## Area 3 additions: volume/buffer specifics
- MSDN (Win7 core instrumentation, still the best public statement on IO event volume): "IO events usually result in a
  very large volume of events, which may require increasing the number and/or size of the buffers for the kernel
  session (-nb option in logman)." Source:
  https://learn.microsoft.com/en-us/archive/msdn-magazine/2009/october/core-instrumentation-events-in-windows-7-part-2
- TraceEventSession defaults (from source): BufferSizeMB = max(64, ProcessorCount * 2); EventsLost property reads
  properties->EventsLost; IsRealTime property; NoRestartOnCreate option; static SetDebugPrivilege().
- fsharplu (Microsoft) EtwListener pattern: poll session.EventsLost and log a warning when it increases.
  Source: https://github.com/microsoft/fsharplu/blob/main/FSharpLu.Windows/EtwListener.fs
- goetw (Go) legacy-kernel path: session flags EVENT_TRACE_FLAG_DISK_FILE_IO | EVENT_TRACE_FLAG_FILE_IO |
  EVENT_TRACE_FLAG_CSWITCH; producer-side filters by EventID and process name available on that path.
  Source: https://github.com/tekert/goetw
- Aggregate-and-discard is the right consumer design for this feature: the deep-scan output is (PID, file/volume,
  bytes) rollups, not an event log - keep a bounded per-file counter table + bounded FileObject LRU, drop raw events
  immediately. PeekBuddy's equivalent: bounded LRU + fixed-capacity correlation ring + 0-alloc warm consumer path.

## Area 5: Precedents
- Process Monitor (Procmon) - how it configures tracing:
  - Kernel driver (PROCMONxx.SYS): file system via a MINIFILTER on fltmgr (pre/post-operation IRP interception at a
    configured altitude), registry via CmRegisterCallbackEx, process/thread via PsSetCreateProcessNotifyRoutineEx /
    PsSetCreateThreadNotifyRoutine, images via PsSetLoadImageNotifyRoutineEx. Network via ETW.
  - Historically consumed the NT Kernel Logger ETW session; contemporary versions use a dedicated "PROCMON TRACE"
    ETW session. Requires admin (driver load). Idle machine still produces thousands of events/s (all op types).
  - Sources: https://unrealemo.space/blog/lttrung97/interpreting-process-monitor-result ,
    https://unrealemo.space/blog/lttrung97/procmon-advanced-usage-and-analysis ,
    https://kudijo.exblog.jp/26910672 (Windows Internals quote), https://github.com/procveil/ProcMon ,
    https://www.reverseengineering.app/en/learn/behavioral-monitoring
- ProcMonX (zodiacon) - the ETW-only ProcMon alternative, and the closest .NET precedent:
  - MIT, ~475 stars, ARCHIVED (read-only) Nov 7 2020. Uses TraceEvent: NT Kernel Logger session
    (KernelTraceEventParser.KernelSessionName, NoRestartOnCreate), BufferSizeMB=128, EnableKernelProvider(Keywords.All),
    dedicated ThreadPriority.Lowest background consumer thread, consumer-side ProcessIdFilter/ProcessNameFilter,
    session.EventsLost for drop reporting. Wired FileIORead/FileIOWrite/FileIOCreate/FileIOClose/FileIOFlush/
    FileIOFileDelete/FileIORename/FileIOMap*/DiskIO* callbacks (legacy Windows-Kernel-provider path, see Area 2).
  - Sources: https://github.com/zodiacon/ProcMonX ,
    https://raw.githubusercontent.com/zodiacon/ProcMonX/master/ProcMonX/Tracing/TraceManager.cs ,
    blog: http://blogs.microsoft.co.il/pavely/2018/01/17/procmon-vs-procmonx/
- Other precedents (non-.NET but same provider/technique):
  - Velociraptor artifact Windows.ETW.KernelFile: watch_etw on GUID edd08927, keyword mask 0x1490, EID map
    10/11/12/19/27/30; notes admin/SYSTEM-only attachment.
    https://docs.velociraptor.app/artifact_references/pages/windows.etw.kernelfile
  - goetw (Go): kernel real-time session + provider/EventID/process-name filters. https://github.com/tekert/goetw
  - ferrisetw (Rust): ETW for Rust; PeekBuddy rejected it (pins windows 0.57, WIP, no release since 2024-06).
    https://github.com/nobuddyorg/PeekBuddy/issues/80
  - PeekBuddy issue #80 (Rust file monitor): the most complete public design for "who did it" via Kernel-File -
    named session, EnableTraceEx2, keyword set, FileObject->name bounded LRU evicted on close/cleanup, PID from event
    header, EventsLost health polling, "attribution is enrichment, never a loss signal". Closed as not planned
    (spike numbers never published), but the design + gotchas are public and match this feature's shape.
  - fsharplu EtwListener.fs (Microsoft, F#): real-time session + EventsLost monitoring pattern.
  - SO 46060945 + jymcheong gist: minimal C# named-session + EnableProvider + RegisteredTraceEventParser pattern,
    "Need admin rights" noted. https://stackoverflow.com/questions/46060945/ ,
    https://gist.github.com/jymcheong/cfddf6b2406d71fd6ecf5d325e8e7e4d
  - Biswa96/TraceEvent: real-time ETW samples using documented/undocumented APIs. https://github.com/Biswa96/TraceEvent
- Bottom line for .NET examples: NO maintained dedicated open-source .NET Kernel-File file-write tracer was found.
  Closest: ProcMonX (archived, legacy provider path), PerfView/TraceEvent samples (31_KernelAndClrMonitor etc.),
  fsharplu, the SO/gist snippets. SSD Watchdog's deep scan would be among the first .NET apps doing manifest
  Kernel-File write attribution - the manifest XML in Area 1 is the complete decoding spec needed.

## Verdict / recommended stack (for the v2 deep-scan spec)
1. PROVIDER: Microsoft-Windows-Kernel-File {EDD08927-9CC4-4E65-B970-C2560FB5C289} only. Kernel-IO = volume mounts
   (dead end); Kernel-Disk = obfuscated physical-disk IRPs (dead end); nothing else on Win10/Win11 beats it for
   per-process file-write bytes.
2. SESSION: dedicated named real-time session (NOT NT Kernel Logger - single-instance). Keywords:
   WRITE 0x200 (byte counts) + CREATE 0x80 + CREATE_NEW_FILE 0x1000 + FILENAME 0x10 (name map) +
   DELETE_PATH 0x400 + RENAME_SETLINK_PATH 0x800 (path churn); add FILEIO 0x20 ONLY if Close/Cleanup eviction of the
   FileObject map is worth the extra volume (it is the only way to evict; without it, bounded LRU + TTL is the fallback).
3. CORRELATION: Write EID 16 (IOSize bytes, FileObject ptr, PID in header) joined against Create/NameCreate/
   CreateNewFile (FileName) via FileObject pointer in a bounded LRU. Attribute to volume by mapping the file path's
   root to the drive. Aggregate per (PID, volume, file) - discard raw events.
4. ADMIN: elevation REQUIRED (kernel provider: SeSystemProfilePrivilege + session-control SD; Velociraptor: SYSTEM).
   Fits the existing pattern: opt-in user click -> bundled elevated helper (SmartEnableLauncher precedent) runs the
   session, streams aggregates to the tray app; core app stays non-elevated. TraceEvent handles the privilege itself.
5. LIBRARY: Microsoft.Diagnostics.Tracing.TraceEvent 4.0.2 (MIT, netstandard2.0 -> fine on net10.0-windows x64,
   Win10+ required - matches support floor). Strip the 4 props-added binaries from the single-file bundle; smoke-test
   the publish. Decode via hand-written templates or RegisteredTraceEventParser (built-in Kernel-File parser covers
   Create only).
6. VOLUME/RELIABILITY: best-effort. ETW ceiling ~100k ev/s; expected WRITE+CREATE subset on a busy desktop is
   hundreds-to-low-thousands ev/s (no public figure - MEASURE in a spike on the dev machine). Mitigations: keyword
   filtering, buffers >= default max(64, CPU*2) MB, lowest-priority consumer thread, aggregate-and-discard,
   EventsLost monitoring -> surface "attribution degraded" instead of silent wrong numbers.
7. RED FLAGS / OPEN QUESTIONS (spike before building):
   - Write events carry NO file name; FileObject-pointer correlation is approximate (pointer reuse after free,
     possible cross-CPU reorder). Procmon avoided this with a minifilter; ETW consumers live with it.
   - mmap / cache-manager lazy writes: does Kernel-File carry the ACTING process PID, or System (PID 4) for
     flushed pages? PeekBuddy left this as an open spike question; browsers/databases that mmap could be
     misattributed or missed. TEST IT.
   - Stale-session reclaim on crash/restart; single consumer per session.
   - No non-admin fallback exists that answers "which process wrote N bytes to which file" (USN: no PID/no bytes +
     no names on NTFS; RDCW: no PID/no bytes; 4663: admin setup, no bytes). If elevation is refused, deep scan is
     simply unavailable - say so in the UI rather than degrading to a weaker source.

---

## Spike addendum - ticket #22, measured on real hardware (2026-12-10)

Throwaway tracer (kept OUT of the repo, %TEMP%\opencode\spike-22-tracer\) ran a named
"SSDWatchdog-Spike22" session, keywords 0x1290 (FILENAME|CREATE|WRITE|CREATE_NEW_FILE), 128 MB
buffers, lowest-priority consumer, aggregate-and-discard, on Win11 26H2 (build 26300), 32 GB.
Verdict + full numbers: docs/adr/0002-deep-scan-via-kernel-file-etw.md. Findings below are the
decoding knowledge ticket #24 (real source) needs.

### A1. Manifest verified live; event versions
- `wevtutil gp Microsoft-Windows-Kernel-File /ge /gm` works WITHOUT admin and the live 26H2
  manifest matches the repnz 18990 snapshot exactly (keywords, EID set, v0/v1 pairs, v1-only
  31-34). The Area 1 XML remains the decoding spec.
- On 26H2 the provider emits **v1 only** for EID 12/16/30; 10/11 are v0-only (no v1 exists).
  Decoders must still handle v0 (older builds) - TDH does this automatically.
- TDH-observed field names (runtime, via RegisteredTraceEventParser + PayloadNames):
  - 12/1 + 30/1 (CreateArgs_V1): Irp, FileObject, IssuingThreadId, CreateOptions,
    CreateAttributes, ShareAccess, FileName
  - 16/1 (ReadArgs_V1, Write reuses the Read template): ByteOffset, Irp, FileObject, FileKey,
    IssuingThreadId, IOSize, IOFlags, ExtraFlags
  - 10/0 + 11/0 (NameCreateArgs): FileKey, FileName
- Manifest layout (x64 TDH natural alignment; pinned by the tracer selftest): v0 Create =
  Irp@0, ThreadId@8, FileObject@16, CreateOptions@24, CreateAttributes@28, ShareAccess@32,
  FileName@36; v1 Create = Irp@0, FileObject@8, IssuingThreadId@16, CreateOptions@20,
  CreateAttributes@24, ShareAccess@28, FileName@32; v0 Write = ByteOffset@0, Irp@8, ThreadId@16,
  FileObject@24, FileKey@32, IOSize@40, IOFlags@44 (48 B); v1 Write = ByteOffset@0, Irp@8,
  FileObject@16, FileKey@24, IssuingThreadId@32, IOSize@36, IOFlags@40, ExtraFlags@44 (48 B).

### A2. Path shape - NOT drive letters
Every FileName in the window arrived as `\Device\HarddiskVolumeN\...` (e.g.
`\Device\HarddiskVolume4\Users\tonyc\...`). No `\??\D:\...` or drive-letter shape was observed.
The product's per-drive rows need volume->drive mapping (Kernel-IO's VolumeMountStart events
carry VolumeGuid + VolumeName - a lead for that mapping). A volume normalizer that only knows
drive letters dumps everything into a relative-path bucket (measured: 744.76 MB went to
"<relative>" in the spike tracer).

### A3. Correlation keys
- FileObject (EID 12/30 Create -> EID 16 Write) is the ONLY correlation key available without
  FILEIO: Create events do NOT carry FileKey, so the NameCreate/NameDelete FileKey->name maps
  cannot join to Writes. With FILEIO enabled, Close/Cleanup (FileObject + FileKey) would add
  eviction signals - and FileKey might become joinable; unmeasured here (ticket fixed the subset).
- Pointer reuse is REAL and was measured: 124 MiB of the window's 857.5 MiB write bytes (14.5%;
  upper bound ~18% with suspicious rows) was attributed to stale names - e.g. a 190 KB DLL with
  LastWriteTime a month old absorbing 124 MiB "writes". Mechanism: file A in-window maps pointer
  P->name; A closes (no Close event without FILEIO); P reused by file B created BEFORE the window
  (no in-window Create re-Sets P); B's writes hit stale N. Mitigations for #24: FILEIO eviction
  (volume cost unknown), shorter TTL, bounded LRU, and the Q8 degraded-attribution copy. Never
  present rows as exact.

### A4. TraceEvent 4.0.2 API traps (verified empirically)
- **EnableProvider's bool return is NOT a success signal** - it returns m_restarted (true only
  when it stopped+recreated an existing session). A new session returns false on SUCCESS. Real
  failures THROW: non-elevated -> UnauthorizedAccessException "Error Starting ETW: Access Denied
  (Administrator rights required to start ETW)". Success = no exception.
- Session lifecycle: default options (no NoRestartOnCreate) RECLAIM stale sessions of the name
  (RestartIfExist on 0xB7 HANDLEEXISTS) - good crash recovery, verified across runs. Dispose
  stops the session; a crashed consumer can leave an orphan session that the next run reclaims.
  EventsLost is an int property - read it BEFORE dispose.
- Delivery latency: real-time buffers batch; measured consumer lag avg 1,205 ms / max 2,975 ms
  under load (avg ~1.7 s idle). Product UX: aggregates update with ~1-3 s latency.
- Volume/loss measured: 2,626 ev/s average under load (peak second 37,960 writes), EventsLost 0
  with the mitigations in place; consumer CPU 0.35% of one core; ~5.7 MiB/s file-write traffic.
- mmap finding: dirty pages are invisible until flushed - a 128 MB mmap writer produced ZERO
  Write events during its 64 s chunk phase; all 128 MB surfaced in the FlushViewOfFile burst
  (648 ms) under the WRITER's PID (not System, not missed). Killed-without-flush late-flush
  attribution untested.

### A5. Single-file publish strip (verified)
- The package props add <None> CopyToOutputDirectory items for KernelTraceControl.dll +
  msdia140.dll (arch-matched) and the two COM interop assemblies. For win-x64 single-file the
  native pair (2,522,616 B) lands NEXT TO the exe (not inside the bundle).
- Strip that works: remove those <None> items in a target with BeforeTargets="BeforeBuild;..." -
  hooking only BeforePublish is too late (CopyToPublishDirectory=Always propagation is computed
  earlier). Stripped publish = exe + pdb only; exe size identical (77,380,710 B) -> nothing was
  lost from the bundle.
- Dia2Lib.dll + TraceReloggerLib.dll (82 KB) never appear in the single-file publish at all
  (zero exe-size impact); they only ride in plain build output via a NuGet copy path that
  Reference-item removal cannot reach. No action needed for single-file shipping.
- Smoke: stripped exe runs a real named-session ETW capture (10 s, 4,430 events, 0 lost).