# The "SSD issue": GPU drivers (AMD/NVIDIA) and other programs writing constantly — claim investigation

**Date:** 2026-12-09 · **Method:** websearch leads → primary sources where reachable; every claim labeled PRIMARY (vendor doc/spec/first-party statement, or first-party user report on a vendor forum) or SECONDARY (press/community write-up). Arithmetic marked "calc" is mine.
**Updated:** 2026-12-09 — follow-up §5 added (Razer software + Chrome extension write reports).

---

## Summary (short answer)

The claim is **real but conflated and partly exaggerated**. It refers to **two specific, vendor-confirmed driver bugs from late 2026**, not a general phenomenon of drivers "constantly killing SSDs":

1. **AMD:** the *AMD External Events Utility* (`atieclxx.exe`) in Adrenalin 26.10.1/26.10.2 wrote continuously at ~0.3–5 MB/s (≈26–432 GB/day) on affected systems — including copying its own ~660 KB executable to a system directory every second. AMD confirmed it (support notice PA-365) and fixed it in Adrenalin 26.11.1 (Nov 12, 2026, RX 7000+) and 26.12.1 (Dec 3, 2026, Polaris/Vega). A milder version of the same logging behavior was already reported in **November 2025** — so it is a recurring bug class, not brand-new.
2. **NVIDIA:** GeForce drivers 621.14/621.24 (Nov 2026) had the *NVIDIA Display Container LS* service (`NVDisplay.Container.exe`) rewriting its log file `nvlog.nvlgstg` instead of appending, with user-measured idle writes of ~3 GB/h up to an estimated 30 GB/h. NVIDIA acknowledged it and shipped hotfix 621.35 (Nov 20), then the permanent fix in WHQL 621.40 (late Nov).

**"Degrades" is supported; "kills them" is not.** At reported rates, a typical 1 TB TLC SSD (600 TBW rating) loses roughly **1.5–8% of its rated endurance per year** at typical bug rates, and up to ~26–44%/year in worst-case sustained scenarios — i.e., years to decades to reach the rating, not weeks. No evidence was found of SSDs actually dying en masse from these bugs; reports are health-percentage declines and accelerated-wear anecdotes. Low-endurance QLC drives (~220 TBW/1 TB) are the realistic risk zone if a worst-case rate runs for years. "Other programs" writing constantly is mostly **normal, design-intended behavior** (pagefile, hibernation file, crash dumps, shader caches, browsers, screen-recording caches); a few anomalous components (e.g., an NVIDIA FrameView SDK service reportedly writing 36 GB/day) exist only as unverified user reports.

---

## 1. What the "current SSD issue" actually is

### 1.1 AMD: External Events Utility write loop (Adrenalin 26.10.x, fixed 26.11.1 / 26.12.1)

- **What it is:** `atieclxx.exe` ("AMD External Events Client Module", part of the AMD External Events Utility service, which handles monitor detection, hotkeys, display events) entered a state of continuous disk writes on some systems while idle, and additionally when moving/resizing application windows.
- **Affected versions:** Adrenalin 26.10.1 and 26.10.2 per AMD's confirmation coverage; community reports trace it further back (one user claims "first manifested in 26.5.1", ~6 months before the fix — **unverified user claim**). A TPU forum thread ("Warning for Windows 10 and 11 users running newer AMD GPU drivers") indicates it was known from ~September 2026 or earlier.
- **Mechanism reported:** heise reports the service "copied its own executable file, about 660 KB in size, to a system directory every second" (~56 GB/day per an independent developer's measurement, SECONDARY). igor'sLAB's Nov 2025 predecessor report ties the behavior to log dumps in `C:\Windows\System32\AMD\EEUDumps`.
- **Write rates (user/press reports, SECONDARY):** 0.3–1.5 MB/s typical, up to 5 MB/s sustained (≈26–432 GB/day, calc); PC Gamer cites a user whose `atieclxx.exe` did 19.5 GB of writes in a short window.
- **AMD's official response (PRIMARY, content verified via quotes):**
  - Support notice **PA-365** (https://www.amd.com/en/resources/support-articles/faqs/PA-365.html) explicitly names **Radeon RX 7000 and RX 9000** as affected and points to the fix in Adrenalin 26.11.1. (Note: amd.com pages repeatedly timed out on direct fetch; PA-365 content is verified via igor'sLAB's verbatim citation and cross-referenced reporting — treated as primary-source content reached second-hand.)
  - **Adrenalin 26.11.1 release notes** (https://www.amd.com/en/resources/support-articles/release-notes/RN-RAD-WIN-26-11-1.html, Nov 12, 2026, "Optional" driver), Fixed Issues, quoted verbatim by TechPowerUp:
    > "Excessive writes to the system drive may be observed while the system is idle on Radeon™ RX 7000 series graphics products and above."
    > "Excessive writes to the system drive may be observed while moving or resizing application windows."
  - **Adrenalin 26.12.1** (Dec 3, 2026; package 23.19.27.06) extended the same two fixes to older **RX 400 / RX 500 / Vega / Radeon VII** (Polaris/Vega) GPUs — reported by wccftech/tweaktown/igorsLAB citing AMD's release notes.
- **Scope caveats:** not every system/GPU was affected (multiple RX 6600/6700 XT users saw nothing); Windows-only; AMD never published a technical root-cause analysis (igor'sLAB explicitly notes this).

### 1.2 NVIDIA: `nvlog.nvlgstg` rewrite bug (GeForce 621.14/621.24, fixed 621.35 hotfix → 621.40 WHQL)

- **What it is:** the "NVIDIA Display Container LS" service (`NVDisplay.Container.exe`, needed for NVIDIA Control Panel/App) repeatedly **rewrote** its binary log file `C:\ProgramData\NVIDIA Corporation\nvtopps\nct\nvlog.nvlgstg` while the PC was idle, instead of appending (TechSpot's characterization of the mechanism, SECONDARY).
- **Affected versions:** introduced in **621.14** (released Nov 4, 2026; per NVIDIA forum user "Andergraude", bug "new in 621.14") and present in **621.24** (Nov 12, 2026). Baseline: older 621.01 logged only ~2 MB per 5-minute idle window.
- **Write rates (user measurements, SECONDARY/first-party forum reports):** ~3 GB/h measured by one user on 621.14; up to **30 GB/h estimated** by another on 621.24 (≈720 GB/day, calc); heise reports "hundreds of GB per day" from affected users; others saw a steady ~20 MB with no runaway.
- **NVIDIA's official response (PRIMARY):**
  - Hotfix page **GeForce Hotfix Display Driver 621.35** (Nov 20, 2026), NVIDIA custhelp answer a_id/5940 (https://nvidia.custhelp.com/app/answers/detail/a_id/5940). Direct fetch returns 403 (bot-blocked); its single Fixed-issue line is quoted verbatim by TechPowerUp and Notebookcheck:
    > "Excessive writes to file nvlog.nvlgstg may occur in the background."
  - **NVIDIA Customer Care** announced the hotfix on X: https://x.com/nvidiacc/status/2123899436892033037 (first-party; not fetched).
  - NVIDIA GeForce forum threads (first-party user reports; JS-gated, not directly fetched): 621.14 feedback thread https://www.nvidia.com/en-us/geforce/forums/game-ready-drivers/13/592433/geforce-grd-62114-feedback-thread-released-11426/ ; hotfix announcement https://www.nvidia.com/en-us/geforce/forums/game-ready-drivers/13/593169/announcing-geforce-hotfix-driver-62135-released-11/3634901/ ; 621.40 feedback https://www.nvidia.com/en-us/geforce/forums/game-ready-drivers/13/593258/-/
  - TechSpot (Nov 19/20): "Nvidia has acknowledged the issue... The company confirmed that a background process could repeatedly write large amounts of data to the nvlog.nvlgstg file."
- **Fix saga:** hotfix 621.35 was reportedly **incomplete** — users reported writes returning after hours (wccftech, heise Nov 23; TPU Nov 21 "issue returns"). The WHQL **GeForce 621.40** (late Nov 2026) "fixed the SSD write bug for good" per multiple users on NVIDIA's feedback thread (TPU, Nov 26). 621.40 introduced a *separate* issue — black screens/flicker on some RTX 50-series systems — which NVIDIA had **not officially acknowledged** as of Nov 26. Latest WHQL as of Dec 9, 2026: **621.47**; no new widespread write-bug reports surfaced in searches.
- **Workarounds documented at the time:** stop the Display Container LS service, delete `nvlog.nvlgstg`, restart (TechSpot: cuts usage "up to 91%", temporary); set service to Manual (breaks Control Panel/App); roll back to 621.01.

### 1.3 This is a recurring bug class, not a one-off (history)

- **Nov 15, 2025 — igor'sLAB (SECONDARY, citing Reddit user Takia_Gecko's log analysis):** AMD drivers wrote "an unusually high number of SSD writes" on **mouse movements and window moves**, with new entries appearing in `C:\Windows\System32\AMD\EEUDumps` within seconds; observed rate ~1 MB/s; **no official AMD statement at the time**. igor'sLAB concluded the volume (~86 GB/day ≈ 31.5 TB/yr) was a non-issue for modern SSDs ("several decades" to a 1200 TBW rating). Source thread: https://www.reddit.com/r/Amd/comments/1ovw0qf/amd_drivers_performing_hundreds_of_ssd_writes/
- A TPU forum commenter claiming ex-Microsoft experience says this class of "debug logging left enabled in release builds" bug recurs "every few years" (forum comment — **not authority**, but consistent with the 2025→2026 pattern).
- The 2026 AMD incident escalated from log-spam (2025, ~1 MB/s on interaction) to a self-copying/continuous-write loop (2026, up to 5 MB/s idle), which is why it triggered the "SSD killer" headlines.

### 1.4 Timeline

| Date (2026 unless noted) | Event |
|---|---|
| Nov 15, **2025** | igor'sLAB reports AMD EEUDumps log-spam on mouse/window movement (~1 MB/s); no AMD statement |
| ~Sep–Oct | TPU forum thread reports `atieclxx` writes on Win10/11 with newer AMD drivers |
| Nov 4 | NVIDIA GeForce 621.14 released; `nvlog.nvlgstg` rewrite bug reported |
| Nov 9 | TechPowerUp/VideoCardz: AMD confirms excessive SSD writes in 26.10.1/26.10.2; fix promised |
| Nov 12 | AMD Adrenalin **26.11.1** (optional) fixes idle + window-move writes (RX 7000+); NVIDIA 621.24 released; community stopgap tool published (github.com/necanditool/Radeon-atieclxx-SSD-Fix) |
| Nov 18 | Tom's Hardware: NVIDIA bug "hammers SSDs with up to 30 GB/h" |
| Nov 19–20 | NVIDIA acknowledges; hotfix **621.35** released (custhelp a_id/5940; Customer Care tweet) |
| Nov 21–23 | Reports 621.35 doesn't fully fix it; heise: workaround = roll back to 621.01 |
| ~Nov 24–25 | WHQL **621.40** fixes SSD writes; separate black-screen reports on some RTX 50 cards (unacknowledged by NVIDIA) |
| Dec 3 | AMD Adrenalin **26.12.1** extends fix to Polaris/Vega (RX 400/500/Vega/Radeon VII) |
| Dec 9 (today) | Latest WHQL: NVIDIA 621.47, AMD 26.11.2; no new write-bug reports found |

---

## 2. Tracing each write source to primary sources

| Claim / write source | Status | Primary source (attempted) | Secondary leads |
|---|---|---|---|
| AMD `atieclxx.exe` continuous idle writes, 26.10.1/26.10.2 | **Confirmed by AMD** | AMD PA-365 (fetch blocked; quoted by igor'sLAB); Adrenalin 26.11.1 release notes (fetch blocked; quoted verbatim by TPU + amd.com search snippet) | TPU 354605/354756, VideoCardz, heise, chipdispatch, TechSpot |
| AMD 26.11.1 fix text "Excessive writes to the system drive... idle... RX 7000 and above" + window move/resize | **Confirmed (AMD release notes)** | RN-RAD-WIN-26-11-1.html on amd.com | TPU 354756 (verbatim quote) |
| AMD 26.12.1 fix for RX 400/500/Vega/Radeon VII (pkg 23.19.27.06) | **Confirmed (AMD release notes, via press)** | 26.12.1 release notes on amd.com (not fetched) | wccftech (Dec 3), tweaktown, igor'sLAB, windowsforum |
| AMD "copies own 660 KB exe every second" / "5 MB/s = 432 GB/day" | **Report-based; AMD never confirmed specifics** | — | heise (independent dev measurement), chipdispatch, TechSpot (>400 GB/day) |
| NVIDIA `NVDisplay.Container.exe` rewriting `nvlog.nvlgstg` on 621.14/621.24 | **Confirmed by NVIDIA** | custhelp a_id/5940 (403; fix line quoted by TPU/Notebookcheck); Customer Care tweet; NVIDIA forum threads (first-party reports, JS-gated) | Tom's HW Nov 18, TechSpot Nov 19, heise Nov 23, wccftech |
| NVIDIA "up to 30 GB/h" | **User estimate, not vendor-confirmed** | — (NVIDIA's fix line says only "excessive writes") | Tom's HW (user reports 3 GB/h measured, 30 GB/h estimated) |
| NVIDIA 621.35 hotfix incomplete; 621.40 final fix | **User/forum-confirmed; NVIDIA shipped both** | NVIDIA forum 621.40 feedback thread | TPU 355102/355247, wccftech, heise |
| "SSD health −1%/month for 16 months" (AMD) | **Single-user report; unverified** | — | Tom's HW, CNET/PC Gamer, desertdatarecovery (which itself flags it as one owner's report) |
| FrameView SDK service wrote 36 GB/day (NVIDIA App component) | **Unverified user report** | — | TPU 355247 |
| AMD ReLive/Instant Replay recording cache hammers boot NVMe | **User comment; plausible, known ReLive behavior** | — | TPU 354756 comment #19 |
| Normal OS writers: pagefile, hiberfil, crash dumps | **Documented by Microsoft** | MS Learn: [Introduction to the page file](https://learn.microsoft.com/en-us/troubleshoot/windows-client/performance/introduction-to-the-page-file); [page file size & crash dumps](https://learn.microsoft.com/en-us/troubleshoot/windows-client/performance/how-to-determine-the-appropriate-page-file-size-for-64-bit-versions-of-windows); [configure failure/dump options](https://learn.microsoft.com/en-us/troubleshoot/windows-client/performance/configure-system-failure-and-recovery-options) | — |

**Verdict on "drivers writing constantly":** For *affected* systems during the bug windows, yes — continuously, at volumes far above normal (MB/s-scale idle writes from a logging service). For *unaffected* systems, no. Neither vendor claimed otherwise: NVIDIA's own fix note says only "excessive writes," and AMD's notes say writes "may be observed." The dramatic numbers (30 GB/h, 432 GB/day, 1%/month) come from user measurements and press, not vendor statements.

---

## 3. Quantification / reality check: write volumes vs. endurance

### 3.1 Reported bug write volumes (convert to per-year, calc)

| Source | Rate | Per day | Per year (24/7) |
|---|---|---|---|
| AMD typical (0.3–1.5 MB/s) | 0.3–1.5 MB/s | 26–130 GB | **9.5–47 TB** |
| AMD worst reported (5 MB/s) | 5 MB/s | 432 GB | **158 TB** |
| NVIDIA measured (621.14, one user) | ~3 GB/h | 72 GB | **26 TB** |
| NVIDIA worst estimate (621.24) | ~30 GB/h | 720 GB | **263 TB** |
| AMD 2025 precedent (EEUDumps) | ~1 MB/s | 86 GB | **31.5 TB** |

Caveats: rates are from idle PCs; real machines are powered off much of the time; and host-side writes overstate NAND wear because SSD caches (SLC caching, DRAM/HMB write buffering) and the FTL absorb/coalesce some writes — igor'sLAB makes exactly this point, and a TPU commenter estimated ≤17 TB total over the bug's ~6-month life in the worst case.

### 3.2 SSD endurance ratings (vendor specs)

| Drive | NAND | 1 TB TBW | Larger caps | Source |
|---|---|---|---|---|
| Samsung 990 PRO | TLC | **600 TB** | 1200 TB (2 TB), 2400 TB (4 TB); 5-yr warranty | **PRIMARY**: Samsung datasheet PDF (download.semiconductor.samsung.com/.../samsung_nvme_ssd_990_pro_datasheet_rev.2.0.pdf; "TBW means Terabytes Written, Warranty provides coverage for the stated time period or the TBW, whichever comes first") |
| WD Blue SN580 | TLC | **300 TB** | 150/300/600/900 TB (250 GB–2 TB); 5-yr warranty; "TBW values calculated using JEDEC client workload (JESD219)" | **PRIMARY**: WD product brief PDF (documents.sandisk.com/.../product-brief-wd-blue-sn580-nvme-ssd.pdf) |
| Crucial P3 | **QLC** | **220 TB** | 110/220/440/800 TB (500 GB–4 TB); 5-yr warranty | SECONDARY (PCWorld, TechPowerUp SSD database, PCPartPicker); Crucial's own spec page not fetched |

Notes: TBW is a **warranty threshold, not a failure point** — drives typically survive well beyond rated TBW (P/E cycling headroom). The JEDEC client workload (JESD219) is the standard workload basis vendors use for TBW; there is no JEDEC "SSD lifespan" spec that a few extra TB/year violates outright.

### 3.3 Wear math (calc; assumes 24/7 operation at the stated rate — a worst case)

Against a **1 TB TLC drive rated 600 TBW** (Samsung 990 PRO class):

| Scenario | TB/yr | % of TBW/yr | Years to reach TBW |
|---|---|---|---|
| AMD typical (0.3–1.5 MB/s) | 9.5–47 | 1.6–7.9% | 13–63 yrs |
| AMD worst (5 MB/s) | 158 | 26% | ~3.8 yrs |
| NVIDIA measured (~3 GB/h) | 26 | 4.4% | ~23 yrs |
| NVIDIA worst (~30 GB/h) | 263 | 44% | ~2.3 yrs |

Against a **1 TB QLC drive rated 220 TBW** (Crucial P3 class): AMD worst = **72%/yr (~1.4 yrs to rating)**; NVIDIA worst = **>100%/yr (rating consumed in <1 yr)**. This matches heise's point that QLC drives — which tolerate far fewer writes — are the ones genuinely at risk, and Tom's Hardware's own estimate that the NVIDIA bug "would use up to 5% of a typical 1TB SSD's rated endurance each year" (consistent with the ~3 GB/h measured rate).

Cross-checks: igor'sLAB's 2025 analysis (~1 MB/s = decades to a 1200 TBW 2 TB drive) and the "1% health/month" user claim (12%/yr → ~8 yrs to 100%, i.e., the drive was nowhere near death) are both consistent with "accelerated wear, not rapid death." Vendor health percentages (e.g., "Percentage Used") are estimated metrics, not direct failure indicators; one TPU user's smartctl sample showed 1% used / 26.5 TB written on a Kingston drive after years of normal use.

### 3.4 Verdict on the user's claim

- **"Writing to SSDs constantly with high amounts of data"** — **Supported for affected systems** during the bug windows (two confirmed driver bugs; 0.3 MB/s–5 MB/s AMD, up to ~30 GB/h NVIDIA worst case, 24/7 accumulation). **Not supported as a general statement**: most users saw no abnormal writes, and both vendors' official language is hedged ("may be observed", "excessive writes").
- **"Which degrades"** — **Supported in principle**: every unnecessary host write consumes endurance; affected users reported health-percentage declines. Magnitude: typically a few % of TBW per year, worst case tens of % per year on 24/7 machines.
- **"And kills them"** — **Exaggerated / not evidenced**: no reports of SSDs actually failing en masse from these bugs were found; even worst-case sustained rates imply years (TLC) to ~1–2 years (QLC) to reach the *warranty* threshold, which is not the point where drives die. The fear is realistic mainly for (a) QLC/low-TBW drives, (b) always-on systems, (c) the longest exposure windows — and it is now moot on fixed drivers (NVIDIA ≥621.40/621.47, AMD ≥26.11.1/26.11.2, ≥26.12.1 for older GPUs).
- **"Other programs"** — mostly **normal operating writes**: pagefile/hiberfil/crash-dump I/O (Microsoft-documented), shader-cache compilation (one Reddit user saw 100% disk during shader compile and misattributed it to the bug), browser caches, and recording/overlay caches (AMD ReLive/Instant Replay; a TPU commenter noted disabling them stopped background hammering). Anomalous non-driver writers reported: NVIDIA **FrameView SDK** service (~36 GB/day, single user, unverified) — resolved by uninstalling the NVIDIA App per that user. A healthy-system comparison from the TPU thread: Firefox out-wrote the (unaffected) AMD driver stack by ~2 orders of magnitude in a short session.
- **Follow-up (Razer & Chrome extensions, added 2026-12-09):** Both circulated in the same Nov 2026 wave but are **separate, unconfirmed, report-based complaints** — Razer's standalone 7.1 Surround Sound utility (`rzappengine.exe`) measured at ~640 KB/s–1 MB/s nonstop (3.2 GB in ~2 h, one user), and the Adobe Acrobat Chrome extension tied to ~300 GB of 3-day churn by one user plus a May 2026 Adobe-forum report of it regenerating 4 MB log files on enterprise PCs. No Razer/Adobe/Google confirmation or fix as of Dec 9, 2026; computed wear is modest (a few % of TBW/yr). See §5.

---

## 4. Open questions / could not verify

1. **Root cause of both bugs** — neither vendor published a technical analysis. The "debug logging left on in release builds" explanation is a forum theory (ex-Microsoft commenter), not a vendor statement. Whether AMD's idle-write bug and window-move bug share a cause is unknown (igor'sLAB notes the release notes don't say).
2. **amd.com primary pages not directly fetched** — PA-365 and the 26.11.1/26.12.1 release notes repeatedly timed out on fetch; their content is verified via verbatim quotes from TechPowerUp/igor'sLAB and an amd.com search-result snippet. NVIDIA custhelp a_id/5940 returned 403; its fix line is verified via TPU/Notebookcheck quotes. NVIDIA forum threads and the Customer Care tweet are JS/X-gated and were not fetched.
3. **Prevalence** — no data on what fraction of systems were affected. Many users (various GPU gens, Win10/11) reported zero abnormal writes; some claim RTX 50-series was unaffected, while a 5080 owner reported being affected (conflicting forum reports). AMD's official scope (RX 7000+) doesn't cover RX 6000/5000, yet older-card users reported issues — 26.12.1's existence implies older gens were affected too.
4. **Exact write rates** — the 30 GB/h and 432 GB/day figures are user estimates/extrapolations, not controlled measurements; measured values spanned ~20 MB/steady to 3 GB/h. No independent lab replication exists (igor'sLAB: "no independent, systematically comparable measurements").
5. **"1% SSD health per month for 16 months"** — single Reddit user report; unverifiable; also sits oddly with the bug's apparent timeline (some claims trace it to ~26.5.1, ~6 months before the fix), unless the user's driver history or the 2025 EEUDumps behavior explains the longer window.
6. **FrameView SDK 36 GB/day** — single user report via TPU; no vendor comment.
7. **Whether 621.40's black-screen regressions or any post-fix driver reintroduced write behavior** — as of Dec 9, 2026 (621.47 / 26.11.2 WHQL) no new widespread reports surfaced in searches, but absence of headlines isn't proof.
8. **JEDEC/ONFI angle** — no JEDEC or ONFI standard governs "driver write budgets"; TBW ratings rest on the JEDEC client workload (JESD219, per WD's datasheet footnote). The specs themselves were not fetched (paywalled/registration-gated); footnote text taken from vendor PDF search snippets.
9. **"Vibe-coded drivers" / AI-authored-code speculation** in forum threads is commentary, not evidence; no vendor has attributed either bug to AI-generated code.

---

## 5. Follow-up: Razer software and Chrome extension reports

The user also asked about reports involving **Razer** (Synapse/Cortex/Chroma services) and **Chrome extensions** in the same "programs writing constantly to SSDs" issue. Both are real report-based complaints that circulated in the same November 2026 news wave — but unlike the AMD/NVIDIA driver bugs, **neither has vendor confirmation or a fix** as of Dec 9, 2026.

### 5.1 Razer: `rzappengine.exe` (7.1 Surround Sound) and long-standing Synapse logging complaints

**Nov 2026 report (first-party user measurement):**
- Reddit user u/Stefouch (r/razer, thread 1y3hy35, ~Nov 2026 — PRIMARY user report): after installing the **standalone Razer 7.1 Surround Sound utility** for a BlackShark V3 X Hyperspeed headset (without full Synapse 4), found `rzappengine.exe` writing to disk nonstop: **~640 KB/s idle, rising to ~1 MB/s during audio playback**, not decreasing until the app is restarted; ~1 GB of total I/O writes within minutes; a Process Explorer screenshot showed **3.2 GB "I/O Write Bytes" accumulated in roughly two hours**. Measured with Sysinternals Process Explorer + Windows Resource Monitor. Thread: https://www.reddit.com/r/razer/comments/1y3hy35/rzappengineexe_71_surround_sound_is_constantly/
- The same thread spread to r/Amd_Intel_Nvidia (1y7ixq8) as "Not just NVIDIA's drivers, but Razer's Audio Utility is also wearing down SSDs."
- **wccftech, Nov 27, 2026** (SECONDARY): https://wccftech.com/razer-audio-utility-wearing-down-ssds-3-2gb-io-write-bytes — reports the measurement, computes 3.2 GB ≈ 55–85 min of runtime at the stated rates, and quotes a Reddit commenter saying aggressive disk logging "has long been a characteristic of Razer's background software ecosystem"; blocking write permissions to the log directory breaks functionality, and the community workaround is a directory junction redirecting Razer's AppData folder to another drive or a RAM drive.
- Aggregator coverage (SECONDARY, low authority): vgtimes, pctestbench, wisevoter, ground.news, hardwarebrief; wisevoter explicitly notes the report does not state whether Razer responded. **petapixel, Dec 3, 2026** (SECONDARY) groups "AMD, NVIDIA, Razer, and Adobe software bugs" in the same SSD-wear news wave: https://petapixel.com/2026/12/03/bad-news-for-ssds-as-major-software-reportedly-runs-wild/

**Is this new? No — but it is unconfirmed:**
- **Razer Insider** (Razer's own forum; PRIMARY user-report venue, but the site returns 403 to automated fetches, so content is via search snippets and dates are unverified): an older thread "Synapse constantly writes logs to disk" describes Synapse 2/3 writing logs to `ProgramData/Razer/GameManager/Logs` (https://insider.razer.com/razer-synapse-3-29/synapse-constantly-writes-logs-to-disk-39348), and "18 Razer processes with loads of writing to my disks. Is this normal?" includes a user reporting **20+ GB of writes and deletes in one week** of an idle laptop (https://insider.razer.com/razer-synapse-3-29/18-razer-processes-with-loads-of-writing-to-my-disks-is-this-normal-67517). Board placement/thread IDs suggest the Synapse 3 era — i.e., **years-old complaints**, treated here as evidence of a recurring pattern, not verified content.
- **No official Razer statement, acknowledgment, or fix** for the write behavior was found in searches up to Dec 9, 2026. (Razer Insider does have active Synapse 4 bug threads — e.g., a RazerAppEngine GDI-object leak and post-update malfunctions — but none addresses SSD writes; the Dec 8, 2026 release-feedback thread lists detection/profile bugs only.)

**Verdict (Razer):** report-based single-user measurement (plausible, self-consistent rates and screenshot) + years of community complaints about Razer logging; **no vendor confirmation**. The component implicated in Nov 2026 is the standalone 7.1 Surround Sound app (`rzappengine.exe`, shared with Synapse), not Chroma/RzSvc specifically.

### 5.2 Chrome extensions: Adobe Acrobat service-worker churn + log-file filling

**Nov 2026 report (first-party user measurement):**
- Reddit user u/xenius_ykk (r/pcmasterrace, thread 1y4d4y2 — PRIMARY user report): on a largely idle Windows 11 PC, PowerShell showed **Chrome had accumulated >300 GB of write I/O in ~3 days** while its total local cache occupied only ~3.5 GB — i.e., write/evict/rewrite **churn**, not storage growth. Traced to an **Adobe-associated service worker registered on adobe.com** that repeatedly populated and replaced **~1 GB of cached data** ("a quota-filling service worker"), continuing **overnight even with Chrome windows closed**. The **Adobe Acrobat** extension (Chrome Web Store ID `efaidnbmnnibpcajpcglclefindmkaj`; wccftech cites 350M+ users) was implicated. Thread: https://www.reddit.com/r/pcmasterrace/comments/1y4d4y2/psa_an_idle_chrome_extension_wrote_300_gb_to_my/
- User's remediation: uninstall the extension, unregister its service worker, clear site data, restart Chrome → idle writes fell from **~730 MB to ~135 MB per 5 minutes** (>81% reduction).
- **wccftech, Nov 25, 2026** (SECONDARY): https://wccftech.com/your-chrome-extensions-could-be-silently-wearing-out-your-ssd-adobe-acrobat-extension-implicated-in-over-300gb-of-write-activity-in-just-three-days — explicitly frames this as following the AMD/NVIDIA controversy; carries an important measurement caveat: **Windows' WriteTransferCount includes non-storage I/O (e.g., network transfers), so the 300 GB figure is not a definitive physical-SSD-write measurement**. Diagnostic pointers: `chrome://serviceworker-internals/`, `chrome://extensions/`, and disabling "continue running background apps" at `chrome://settings/system`.
- Same-story secondary coverage: neowin, windowsreport, pccentral, pcgameshardware, techbriefly, securityonline, digg.

**An earlier, first-party incident (May 2026) — Adobe's own community forum:**
- Thread "Acrobat Chrome extension filling disk with logs" (posted May 18, 2026; fetched directly — PRIMARY user report with Adobe staff engagement): https://community.adobe.com/questions-9/acrobat-chrome-extension-filling-disk-with-logs-1562002
  - Enterprise IT admin (JonathanBuller): many **Windows 11 Enterprise 24H2** machines (AD group-policy managed, Chrome 148.0.7778.168) with **completely full disks**; the Chrome logging directory named with the extension's ID was full of **4 MB log files "constantly creating"**; deleting them doesn't help — they come back; **only removing the extension stops it**.
  - **Adobe employee Amit Goel** (May 19, 2026) responded requesting the `.log`/`.ldb`/`manifest` files from `Local Extension Settings\efaidnbmnnibpcajpcglclefindmkaj` (the LevelDB-backed extension storage files) to investigate; an Adobe Community Manager offered a private channel to the product team (May 22, 2026). **No public resolution or fix appears in the thread**, and no Adobe fix announcement was found as of Dec 9, 2026 (ugetfix, SECONDARY, claims "Adobe has published no fix yet").
- Older lead: a Google Chrome Help community thread titled "Chrome writes massive data to my SSD (daily about 20+ gb!)" (https://support.google.com/chrome/thread/218682599/) — first-party forum, but the page is JS-rendered and its content could not be fetched; a search snippet attributes the behavior to Chrome's "always restore tabs" option writing session data. Date unknown; it suggests Chrome write-volume complaints **predate 2026**. Marked as a lead, not evidence.

**Mechanism reality-check from Chrome's own docs (PRIMARY):**
- The Chrome Storage API documentation (https://developer.chrome.com/docs/extensions/reference/api/storage, fetched) shows extension storage is **quota-limited and write-throttled by design**: `storage.local` caps at 10 MB (unless `unlimitedStorage`), `storage.sync` at ~100 KB with 120 writes/min and 1,800 writes/hour ceilings, and `storage.session` is memory-only. Normal extension storage therefore **cannot explain ~100 GB/day**; the reported churn must come from cache/service-worker behavior or a log-file bug — consistent with both the Nov 2026 (service worker cache-quota refill) and May 2026 (LevelDB log files) reports.
- General Chrome cache writes, session/restore data, and OS-level writers (pagefile, hiberfil, crash dumps — Microsoft docs cited in §2/§3) remain **normal, design-intended** behavior; the makeuseof/superchargebrowser-style "Chrome 100% disk usage" advice articles (SECONDARY) reflect that baseline, not a bug.

**Verdict (Chrome/Adobe):** two distinct report clusters — (a) Nov 2026 single-user service-worker churn (~300 GB/3 days, ~81% reducible by removal; measurement caveat applies) and (b) May 2026 enterprise log-filling (4 MB logs regenerating until disks fill), with **Adobe staff engaging on (b) but no public fix or admission found**, and **no Google/Chrome statement on either**. Adobe has not confirmed a bug.

### 5.3 Quantification vs. endurance (calc; reuses §3.2 TBW table)

| Writer | Reported rate | Per day (24/7) | Per year | % of 1 TB TLC (600 TBW)/yr | % of 1 TB QLC (220 TBW)/yr |
|---|---|---|---|---|---|
| Razer `rzappengine.exe` (640 KB/s–1 MB/s nonstop) | 0.6–1 MB/s | 53–82 GB | 19–30 TB | 3.2–5% | 8.7–13.7% |
| Razer, realistic headset use (4–6 h/day) | 0.6–1 MB/s | 8–20 GB | 3–7 TB | 0.5–1.2% | 1.4–3.2% |
| Chrome/Adobe service worker (300 GB / 3 days avg) | ~1.2 MB/s | ~100 GB | ~36.5 TB | ~6% | ~17% |
| Chrome idle, pre-fix measurement (730 MB/5 min) | ~2.4 MB/s | ~210 GB | ~77 TB | ~13% | ~35% |
| Chrome idle, post-fix residual (135 MB/5 min) | ~0.45 MB/s | ~39 GB | ~14 TB | ~2.3% | ~6.4% |

Caveats: (1) the WriteTransferCount caveat above means the Chrome figures may overstate physical NAND writes; (2) SLC caching/write amplification mean host writes ≠ cell wear (§3.1); (3) none of these run 24/7 for typical users; (4) the May 2026 Adobe log issue is primarily a **disk-capacity** failure (disks filling up), with its write rate unquantified in the forum thread. Even at sustained worst-case rates, these writers consume single-digit to low-double-digit percentages of a TLC drive's TBW per year — **wasteful, measurable, but not "SSD-killing"**; the QLC/always-on corner is again where relative risk grows. This matches the main report's verdict: the confirmed, vendor-admitted runaway writers remain the two GPU-driver bugs; Razer/Adobe are report-based extras with no vendor confirmation.

### 5.4 Tied to the 2026 driver discourse, or independent?

**Both.** The Razer story (Nov 27) and the Chrome/Adobe story (Nov 25) were published *as extensions of* the AMD/NVIDIA SSD-wear news cycle — wccftech explicitly frames them that way, and petapixel (Dec 3) groups all four vendors' issues together. But the underlying complaints are independent and older: Razer Insider's Synapse logging threads predate 2026 (Synapse 3 era, dates unverified), the Adobe log-filling report is from May 2026 on Adobe's own forum, and the Chrome Help "20+ GB/day" thread (undated, unfetchable) suggests similar grievances earlier. So the user's observation is partially right: Razer and Chrome-extension writes **were part of the same public discourse**, but they are not connected to the two confirmed driver bugs — they are separate, largely unconfirmed, recurring complaints about background logging/caching.

---

## Source list

**Primary (vendor/first-party; fetch status noted):**
- AMD Adrenalin 26.11.1 release notes — https://www.amd.com/en/resources/support-articles/release-notes/RN-RAD-WIN-26-11-1.html (fetch blocked; verbatim via TPU)
- AMD support notice PA-365 — https://www.amd.com/en/resources/support-articles/faqs/PA-365.html (fetch blocked; via igor'sLAB)
- NVIDIA custhelp hotfix 621.35 — https://nvidia.custhelp.com/app/answers/detail/a_id/5940 (403; fix line via TPU/Notebookcheck)
- NVIDIA Customer Care tweet — https://x.com/nvidiacc/status/2123899436892033037
- NVIDIA GeForce forum threads — https://www.nvidia.com/en-us/geforce/forums/game-ready-drivers/13/592433/... , /13/593169/... , /13/593258/... (first-party user reports)
- Samsung 990 PRO datasheet — https://download.semiconductor.samsung.com/resources/data-sheet/samsung_nvme_ssd_990_pro_datasheet_rev.2.0.pdf
- WD Blue SN580 product brief — https://documents.sandisk.com/content/dam/asset-library/en_us/assets/public/western-digital/product/internal-drives/wd-blue-ssd/product-brief-wd-blue-sn580-nvme-ssd.pdf
- Microsoft Learn: page file / crash-dump docs — see §2 table
- Community stopgap tool — https://github.com/necanditool/Radeon-atieclxx-SSD-Fix
- Reddit first-party reports — r/Amd 1ovw0qf (2025 EEUDumps), r/pcmasterrace 1xqk7gs (PSA), r/nvidia 1y1gw1s (621.35 measurement), r/AMDHelp 1y37fj2 (shader-compile confusion)

**Secondary (press/community; leads, not authority):**
- heise (EN) Nov 23, 2026 — https://heise.de/en/news/After-AMD-Nvidia-s-GeForce-driver-also-excessively-wears-out-SSDs-11535137.html
- Tom's Hardware Nov 18, 2026 (NVIDIA) — https://www.tomshardware.com/pc-components/gpu-drivers/nvidia-geforce-driver-bug-reportedly-hammers-ssds-with-up-to-30gb-of-writes-per-hour-users-trace-massive-idle-wear-to-background-service-newer-driver-reportedly-still-affected
- Tom's Hardware Nov 2026 (AMD) — https://www.tomshardware.com/pc-components/gpu-drivers/amd-adrenalin-bug-could-be-writing-data-continuously-wearing-out-ssds-radeon-owner-claims-external-events-utility-used-up-1-percent-of-ssd-health-every-month-for-over-a-year
- TechPowerUp Nov 9/12/21/26, 2026 — /354605/, /354756/, /355072/, /355247/
- TechSpot Nov 19–20, 2026 — https://www.techspot.com/news/114618-nvidia-latest-drivers-may-wearing-out-ssd-tens.html ; https://www.techspot.com/news/114496-amd-confirms-gpu-driver-bug-writing-data-continuously.html
- igor'sLAB Nov 16, 2026 — https://www.igorslab.de/en/amd-adrenalin-26-11-1-fixes-excessive-ssd-writes-radeon-rx-7000-rx-9000/ ; Nov 15, 2025 — https://www.igorslab.de/en/amds-graphics-driver-generates-an-unusually-high-number-of-ssd-writes-during-mouse-movements-amds-graphics-driver-er/
- wccftech Dec 3, 2026 — https://wccftech.com/amd-extends-its-fix-for-idle-ssd-writes-that-hit-5-mb-s-to-older-radeon-rx-400-and-500-gpus-with-adrenalin-26-12-1/
- tweaktown — https://www.tweaktown.com/news/115081/... ; Notebookcheck — https://notebookcheck.net/...1456096.0.html ; CNET — https://cnet.com/tech/computing/amd-gpu-ssd-bug-fix ; PC Gamer — https://pcgamer.com/hardware/graphics-cards/amd-users-are-reporting-a-misfiring-utility-is-eating-ssd-health-by-1-percent-a-month-... ; chipdispatch — https://chipdispatch.com/articles/amd-radeon-drivers-write-to-ssds-around-the-clock-fix-targets-adrenalin-26-11-1 ; desertdatarecovery — https://www.desertdatarecovery.com/gpu-driver-ssd-write-bug-check-wear/

**Follow-up sources (§5):**

Primary / first-party:
- Reddit u/Stefouch, r/razer 1y3hy35 (rzappengine.exe / 7.1 Surround Sound) — https://www.reddit.com/r/razer/comments/1y3hy35/rzappengineexe_71_surround_sound_is_constantly/
- Reddit u/xenius_ykk, r/pcmasterrace 1y4d4y2 (idle Chrome extension ~300 GB/3 days) — https://www.reddit.com/r/pcmasterrace/comments/1y4d4y2/psa_an_idle_chrome_extension_wrote_300_gb_to_my/
- Reddit r/Amd_Intel_Nvidia 1y7ixq8 (Razer story spread) — https://www.reddit.com/r/Amd_Intel_Nvidia/comments/1y7ixq8/
- Adobe Community: "Acrobat Chrome extension filling disk with logs" (May 18–22, 2026; fetched; Adobe employee engagement) — https://community.adobe.com/questions-9/acrobat-chrome-extension-filling-disk-with-logs-1562002
- Chrome Web Store: Adobe Acrobat listing — https://chromewebstore.google.com/detail/adobe-acrobat-pdf-edit-co/efaidnbmnnibpcajpcglclefindmkaj
- Chrome/developer.chrome.com Storage API docs (quotas + write throttles; fetched) — https://developer.chrome.com/docs/extensions/reference/api/storage
- Razer Insider threads (vendor forum; 403 to fetch, content via search snippets, dates unverified) — https://insider.razer.com/razer-synapse-3-29/synapse-constantly-writes-logs-to-disk-39348 ; https://insider.razer.com/razer-synapse-3-29/18-razer-processes-with-loads-of-writing-to-my-disks-is-this-normal-67517
- Google Chrome Help thread "Chrome writes massive data to my SSD (daily about 20+ gb!)" (lead only; JS-rendered, content not fetchable) — https://support.google.com/chrome/thread/218682599/

Secondary:
- wccftech Nov 27, 2026 (Razer) — https://wccftech.com/razer-audio-utility-wearing-down-ssds-3-2gb-io-write-bytes
- wccftech Nov 25, 2026 (Adobe Acrobat extension; WriteTransferCount caveat) — https://wccftech.com/your-chrome-extensions-could-be-silently-wearing-out-your-ssd-adobe-acrobat-extension-implicated-in-over-300gb-of-write-activity-in-just-three-days
- petapixel Dec 3, 2026 (AMD/NVIDIA/Razer/Adobe grouped) — https://petapixel.com/2026/12/03/bad-news-for-ssds-as-major-software-reportedly-runs-wild/
- Aggregators/low authority: vgtimes.com, pctestbench.com, wisevoter.com, ground.news, hardwarebrief.com (Razer); neowin.net, windowsreport.com, pccentral.net, pcgameshardware.de, techbriefly.com, securityonline.info, digg.com (Chrome/Adobe); ugetfix.com ("Adobe has published no fix yet"); makeuseof.com, superchargebrowser.com (general Chrome-cache advice)