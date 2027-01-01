# LupasReader — Improvement Report

| | |
|---|---|
| **Document** | swift.qwen4.mxfp8-report-mejoras.md |
| **Date** | 2026-12-31 |
| **Scope** | `src/LupasReader` — 135 files, ~74,400 lines (100%, excluding build artifacts) |
| **Method** | Consolidated from the 10 module audits; every proposal traces to verified findings in the bugs report (`swift.qwen4.mxfp8-report-bugs.md`) or to structural observations in the technical report |
| **Contents** | 85 proposals across 9 domains + cross-cutting consolidation themes + phased roadmap |

---

## 1. Executive Summary

The codebase is architecturally sound (clean MVVM layering, single DI root, thread-safe-by-construction data access, strong native-resource hygiene). The improvement opportunities therefore cluster into three groups:

1. **Completing in-progress hardening** — several fix families (off-UI-thread migration, cache bounding, event unsubscription, CTS lifecycle) are ~80% applied; finishing them removes whole bug classes cheaply.
2. **Extracting shared helpers for repeated idioms** — CTS-slot swaps, debounce/suppress-save protocols, drag/capture state machines, and fire-and-forget logging are each re-implemented 3-40 times with small divergences that *are* the bugs.
3. **Structural consolidation** — five god-files (ReaderViewModel 4,403; ExplorerViewModel 3,213; EpubReaderView.axaml.cs 2,775; LibraryViewModel 2,656; MainWindowViewModel 2,005 lines) concentrate risk; the existing partial-class strategy for `EpubReaderViewModel` is the right direction and should extend.

None of these indicate architectural instability. The highest-value single investments are: the SQLite transaction/UPSERT standardization (§3.7), the guarded open-file pipeline (§3.8), off-thread model/DB discovery (§4.2/4.3/4.6), and the migration robustness fix (the only High-severity bug, DAT-04).

---

## 2. Cross-Cutting Consolidation Themes

Each theme eliminates a *class* of defects rather than one instance.

### T1 — Shared CTS-slot helper
**Covers:** LEX-03, LEX-05, LEX-07, MWV-08.
Four inconsistent `Interlocked.Exchange(...).Cancel()` copies (`BatchExportViewModel.cs:520`, `AudioExportDialogViewModel.cs:391/485`, `TranslationWindowViewModel.cs:195`, `ExplorerViewModel.cs:3030`) plus the toast CTS (`MainWindowViewModel.cs:1744-1747`). Extract one `CtsSlot` type: cancel displaced token, dispose only after the prior run exits, never dispose mid-flight. *Impact: high · Effort: S.*

### T2 — OptionSaveCoordinator / suppress-flag protocol
**Covers:** ERVM-07/08, RVW-02, LEX-10; IMP-E9 below.
The `_suppressOptionSave`/`_suppressSave`/`_suppressEffectsSync`/`_suppressSync` flag protocol is written in ~60 places across 5 EpubReaderViewModel partials, `ReaderViewModel`, `ComicEffectsViewModel`, and `SettingsViewModel` — two of them without try/finally (stuck-flag blackouts). One coordinator (suppress-when + schedule/clone/flush) makes "programmatic change ⇒ don't persist" auditable in a single place. *Impact: high · Effort: L (mechanical).*

### T3 — Unified drag/resize + pointer-capture state machine
**Covers:** VWB-01, VWB-10.
Three implementations with identical semantics: `FloatingPanelDragHelper`, `MainWindow` batch-progress (`:1581-1647`), `ReaderView` OCR/guided panels (`:1436-1446, :1567-1577`). Two have defective cancel paths. Extract one helper with mandatory `PointerCaptureLost` → cancel+release, and self-reset when the button is not pressed. *Impact: high · Effort: M.*

### T4 — Standardized fire-and-forget with logging
**Covers:** MWV-06, LEX-04, LEX-10(P10), RVW-12, ERVM-04, VWB-05, VWB-06.
`MainWindowViewModel.FireAndForget` already exists; ~15 sites still use bare `_ = Task.Run(...)` or `async void` with empty/pre-try-unguarded catches. Route all through the helper (or await command handlers). *Impact: medium · Effort: S.*

### T5 — Finish off-UI-thread migration
**Covers:** LEX-02, MWV-05, RVW-06/07, ERVM-08, OCR-01, SVC-15, DAT-06(related).
Favorites writes were migrated to `EnqueueBackgroundWrite`; collections/tags/covers, comic-open DB prep, OCR/TTS model discovery, and localization lookups were not. One systematic pass (see per-domain items) removes per-open/per-panel jank. *Impact: high · Effort: M.*

### T6 — Cache-bounding discipline
**Covers:** DAT-06, ERVM-09, UI-07, RVW-04, SVC-11.
Eviction patterns already exist in the codebase (ExplorerCovers cap 5,000; EpubBlockRenderer 48 MB LRU; sherpa pool LRU). Apply the same to `ThumbnailCache`, search plain-text cache, `BrushCache`, `PageRotations`, page metadata caches. *Impact: medium · Effort: S-M each.*

### T7 — Single-statement UPSERT + uniform BEGIN IMMEDIATE
**Covers:** DAT-01, DAT-02, DAT-03, EPUB-C04, MWV-12.
`INSERT ... ON CONFLICT ... DO (NOTHING|UPDATE)` replaces every check-then-write; `BeginTransaction(IsolationLevel.Serializable, deferred: false)` everywhere + retry on `SQLITE_BUSY_SNAPSHOT` (codes 517/261). `EffectPresets` already uses the correct pattern. *Impact: high · Effort: M.*

### T8 — Guarded open-file pipeline
**Covers:** MWV-01, MWV-11, MWV-12, MWV-13.
One entry point owning: dedupe map (`_openingTabsByPath`), existing-tab check, try/catch around source-open→attach (dispose `IComicSource`/`EpubBook` on failure), captured source-tab for prompts, and continue-dialog state clearing. All current callers route through it. *Impact: high · Effort: M.*

### T9 — Exception-safe lifecycle swaps
**Covers:** MWV-02, MWV-03, ERVM-01.
`SaveProgressNow` inside try/catch before `Dispose`; stepwise try/catch in `SaveAllOnShutdown`; per-VM background-task tracker joined by `Dispose` before disposing the book/source. *Impact: medium-high · Effort: S-M.*

---

## 3. Domain Proposals

### 3.1 EPUB Reader ViewModels + Settings (VM-E1..E9)

| ID | Proposal | Refs | Impact | Effort |
|---|---|---|---|---|
| VM-E1 | **Single guarded TTS entry point**: funnel every `_tts.Speak` (Tts.cs:754, EpubReaderViewModel.cs:1107-1116) through one method that bumps `_ttsSpeakSerial` and resets advance state; reject/queue while playing/paused | ERVM-05 | High (user-visible dead-end) | S/M |
| VM-E2 | **`volatile bool _disposed`** (EpubReaderViewModel.cs:64) or Interlocked-int pattern from SettingsViewModel.cs:99 — background tasks read it for correctness | ERVM-12 | Medium | S |
| VM-E3 | **Clone settings snapshot on UI thread** before debounced background save (`Options.cs:46-61`); `Clone()` already exists | ERVM-07 | Medium | S |
| VM-E4 | **Consolidate persistence behind debounce**: ~20 sync `SaveBookOptions()` sites (Options.cs, Annotations.cs, Tts.cs) + ~30 sync `_settingsRepo.Set` calls in SettingsViewModel → debounced paths; sync only in Dispose flush | ERVM-08 | Medium-high | M |
| VM-E5 | **Observability for silent failures**: log faulted annotation-load branch (Annotations.cs:39-43); try/catch+log `RefreshFileAssociationsAsync` (SettingsViewModel.cs:1177-1194) like its sibling (:1552-1558) | ERVM-02/04 | Medium | S |
| VM-E6 | **Bound search plain-text cache** (Search.cs:33): LRU cap of a few chapters or clear on CloseSearch/Dispose | ERVM-09 | Medium | S/M |
| VM-E7 | **Per-VM background-task tracker** joined by Dispose (chapter load Tts.cs:508/626, search, fonts) + in-flight-load tracking per chapter to block duplicate advances | ERVM-01/10 | High (crash-proof shutdown; no double-speak) | M/L |
| VM-E8 | **Micro logic fixes**: `PageInChapter >= 0` in GoToBookmark (Annotations.cs:248); hoist mode-aware comparison above both search-fallback branches (Search.cs:276 vs :299) | ERVM-03/06 | Low-medium | S |
| VM-E9 | **OptionSaveCoordinator** — see theme T2 | — | High (maintainability) | L |

### 3.2 Comic Reader ViewModel (VM-C1..C8)

| ID | Proposal | Refs | Impact | Effort |
|---|---|---|---|---|
| VM-C1 | **Off-thread ctor init**: move OCR/TTS voice+model discovery and bookmark load out of the synchronous constructor (ReaderViewModel.cs:716-719); post results to UI; cache discovery with TTL (also fixes commands at :2195, :2867, :3611, :4034) | RVW-06/07 | High (tab-open jank) | M |
| VM-C2 | **Unsubscribe + dispose `Effects`** (3 events at :697+) and `_panelDetector` (:547) in `Dispose` | RVW-01/10 | Medium | S |
| VM-C3 | **try/finally around all `_suppressEffectsSync` blocks** (:738-758, :2114-2134, :2152-2190) — pattern already correct at :2200-2230 | RVW-02 | Medium | S |
| VM-C4 | **Centralize the debounce-CTS pattern** (ShowHud :1043, SaveOcrSettings :2482, SaveImageSettingsToLibrary :4296, ScheduleSaveProgress :4254 duplicate cancel/new/delay/flush ~80 lines) → shared helper (see T1/T2) | — | Medium | M |
| VM-C5 | **Prune `PageRotations`** on navigation/close (:2050-2051) | RVW-04 | Low-medium | S |
| VM-C6 | **Reset corrupt-page state on webtoon render path** (:1075-1084 early-return) and log page-size probe failures (:1111 empty catch) | RVW-03/11 | Low | S |
| VM-C7 | **Snapshot effect params on UI thread** before `Task.Run` cropping (:4241-4242) | RVW-08 | Low | S |
| VM-C8 | **Synchronous bitmap dispose when `_disposed`** in ThumbnailItemViewModel (:156-168, :180-187) instead of posting; guard posted lambdas with `_disposed` (:946) | RVW-09/15 | Low | S |

### 3.3 Shell / Tabs (VM-S1..S8)

| ID | Proposal | Refs | Impact | Effort |
|---|---|---|---|---|
| VM-S1 | **Single guarded open-file pipeline** — see theme T8 | MWV-01/11/12/13 | High | M |
| VM-S2 | **Comic-open DB prep in `Task.Run`** mirroring the EPUB path (MainWindowViewModel.cs:1028-1041 vs :1102) | MWV-05 | Medium | S |
| VM-S3 | **Symmetric event unsubscription in `Dispose`** (Library, SettingsVm, BatchExportVm, observed epub :1968); guard `Tabs.Count == 0` at :881 | MWV-04/10 | Medium | S |
| VM-S4 | **Exception-safe reader/EPUB swap in TabViewModel**: try/catch-log around each `SaveProgressNow` before `Dispose` (TabViewModel.cs:121-125 et al.) | MWV-02 | Medium | S |
| VM-S5 | **Stepwise try/catch in `SaveAllOnShutdown`** so settings always persist (:1939-1950) | MWV-03 | Medium | S |
| VM-S6 | **Centralize dialog pending-state** (continue/adjacent/missing/import) in one object with clear-on-tab-close/reset semantics | MWV-01/13 | Medium | M |
| VM-S7 | **Replace `_ = SomeTask()` with `FireAndForget`** (~11 sites, e.g. :604) | MWV-06 | Low | S |
| VM-S8 | **Restored tabs into `_tabHistory`** (AcquireInitTab :480-482) so CloseTab's MRU pick is complete | MWV-07 | Low | S |

### 3.4 Library / Explorer / Dialog VMs (VM-L1..L10)

| ID | Proposal | Refs | Impact | Effort |
|---|---|---|---|---|
| VM-L1 | **Shared CTS-slot helper** — theme T1 | LEX-03/05/07 | High (class fix) | S |
| VM-L2 | **Finish off-UI-thread migration in LibraryViewModel**: collection CRUD, tag enumeration (cache `GetAllTags`), cover BLOB writes, sync `Refresh()` via existing async infra (:917, :1078, :2284, :2434 et al.) | LEX-02 | High (large libraries) | M |
| VM-L3 | **AudioExportDialogViewModel lifecycle**: `IDisposable` + window `Closed` → cancel `_cts`/`_ffmpegDownloadCts`; `_disposed` guards on post-export writes (:18, :541-554) | LEX-01 | Medium-high | S |
| VM-L4 | **Batch-export temp sweep**: delete orphaned `{name}.tmp_*.{ext}` on dialog open (:610, :658-667) | LEX-06 | Low | S |
| VM-L5 | **try/finally around `_suppressSync`** (ComicEffectsViewModel.cs:127-144, :176-191) | LEX-10 | Medium | S |
| VM-L6 | **Session-token export completion**: `ReferenceEquals(_source, session)` guard on `IsOpen=false; _source=null; IsExporting=false` (ExportDialogViewModel.cs:322-324) | LEX-09 | Medium | S |
| VM-L7 | **Null-out stale `SelectedTarget`** after `Targets.Clear()` (TranslationWindowViewModel.cs:86, :122-125) | LEX-08 | Low | S |
| VM-L8 | **Unify log-message language**: hardcoded Spanish in logs (ExplorerViewModel.cs:2490/2531, ComicEffectsViewModel.cs:108) → invariant English | — | Low (maintainability) | M |
| VM-L9 | **Parallelize `AddFolderToLibraryAsync`**: bounded `Parallel.ForEachAsync` with progress instead of sequential per-file loop (ExplorerViewModel.cs:2497-2533) | — | High (minutes-long imports) | M |
| VM-L10 | **Await/track fire-and-forget entry points** (BatchExportViewModel.cs:236/319, ExplorerViewModel.cs:433/1044/1068/1240) | LEX-04 | Medium | S |

### 3.5 Views / XAML / Code-behind (UI-1..UI-9, VWB-1..VWB-8)

| ID | Proposal | Refs | Impact | Effort |
|---|---|---|---|---|
| UI-1 | **Theme-aware `OverlayBrush`** in App.axaml dictionaries replacing 34 hardcoded scrim hexes across 9 view files; `#F87171` → theme `ErrorBrush` (AudioExportWindow.axaml:19) | UI-02 | Medium | S |
| UI-2 | **BatchExportDialog adaptive sizing**: `MaxHeight` + outer `ScrollViewer` mirroring HelpDialog's pattern (BatchExportDialog.axaml:11; HelpDialog.axaml:9,82) | UI-01 | Medium | S |
| UI-3 | **Async folder sizes** in Explorer detail Size column (cached, background enumeration) instead of hardcoded `—` (ExplorerView.axaml:778-786) | UI-04 | Medium | M |
| UI-4 | **ScrollViewer/MaxHeight on short-screen windows**: AudioExportWindow.axaml:7-9, TtsSettingsWindow.axaml:8-10 | UI-06 | Low-medium | S |
| UI-5 | **Accessibility**: localized `AutomationProperties.Name` on all glyph/emoji-only buttons (MainWindow.axaml:38,42,92; EpubReaderView.axaml:192,216-217,311-316; ComicEffectsPanel.axaml:20,44,73; HelpDialog.axaml:23) + `tb-win-btn:focus-visible` style (AppStyles.axaml:4-22) | UI-08/09 | Medium | M |
| UI-6 | **Bound `BrushCache`** (~256-entry LRU) + theme-derived `SelectionBrush` (JustifiedParagraphControl.cs:23-30, :103) | UI-07 | Low | S |
| UI-7 | **Shared highlight-swatch model** for the 5 highlight colors (hex duplicated in Background+Tag; EpubReaderView.axaml:300-309) with accessible names | UI-05 | Low | S |
| UI-8 | **Replace `$parent[UserControl]` cast chains** with named-element/template DataContext bindings (EpubReaderView.axaml:193,219; ExplorerView.axaml:779,789,803; LibraryView.axaml:403,411) | UI-11 | Low | M |
| UI-9 | **`<dpiAwareness>PerMonitorV2</dpiAwareness>`** in app.manifest + cross-DPI switch testing of the Skia canvas | UI-12 | Low | S |
| VWB-1 | **Unified drag/resize state machine** — theme T3 | VWB-01/10 | High (class fix) | M |
| VWB-2 | **Move browser translation out of the view**: `ITranslationLauncher` service or VM command (EpubReaderView.axaml.cs:1853-1884) | VWB-04 | Medium (testability) | S |
| VWB-3 | **`FireAndForget` for remaining async-void handlers** (SelectionCopy_Click :2316; RunExplorerAsync :583-593) — theme T4 | VWB-05/06 | Low | S |
| VWB-4 | **Kill ancestor-walks to the VM** (NightBtn_Click :2261) via attached property or scoped locator | — | Low | S |
| VWB-5 | **Cache active-view resolution in MainWindow** instead of per-keystroke visual-tree walks (:828+); the ActiveTab change handler (:283-289) already knows when it changes | VWB-08 | Low-medium | S |
| VWB-6 | **Data-driven list prefixes**: expose rendered bullet prefix length on the block model instead of magic `2` (EpubReaderView.axaml.cs:2406) | VWB-03 | Low | S |
| VWB-7 | **Timer disposal discipline**: dispose/unsubscribe `LibraryView._autoScrollTimer` on detach (:637-659); EpubReaderView :184-205 is the model | VWB-07 | Low | S |
| VWB-8 | **Async shutdown persistence**: `MainWindow.Closing` (:140-156) synchronous `SaveAllOnShutdown` delays close on large libraries → background persist + short join | — | Low-medium | M |

### 3.6 Core Services + Sources (SVC-1..SVC-8)

| ID | Proposal | Refs | Impact | Effort |
|---|---|---|---|---|
| SVC-1 | **Shared ComicInfo discovery**: one root-first-then-any-depth finder in `ComicSourceHelpers` used by Zip/Folder/SharpCompress sources; set state only after successful parse | SVC-09/10 | Medium (consistency) | S |
| SVC-2 | **Log writer hardening**: persistent `StreamWriter`, independent rotation try/catch (fallback append-in-place), numbered generations `.1`-`.3`, `FlushAsync` | SVC-04 | Medium | S/M |
| SVC-3 | **Atomic dictionary/model install**: stage → rename dest→dest.old → move stage in → delete/restore; verify local hash when SHA-256 known, re-download on mismatch | SVC-06/07 | Medium (self-healing installs) | S |
| SVC-4 | **Redirect content cloning**: snapshot body bytes once, rebuild `ByteArrayContent` per hop, dispose old request only after handoff | SVC-05 | Medium (future POST APIs) | S |
| SVC-5 | **UserChoice-aware associations**: per-extension outcomes, warn on foreign UserChoice, deep-link `ms-settings:defaultapps` | SVC-02 | Medium | M |
| SVC-6 | **PDF export fast path**: pass decoded bitmaps from PdfComicSource to PdfExportService (`TryGetPageImageAsync`) instead of render→PNG→re-encode | SVC-12 | Medium | M |
| SVC-7 | **Metadata cache windowing** (PageCacheManager `_sizeCache`/`_infoCache`) + **localization chain caching** (invalidate on language change) | SVC-11/15 | Low | S each |
| SVC-8 | **Regression tests** for pure/internal-static fixes: `SanitizeXml` surrogate handling, `ResolveSafeExtractPath` segments, redirect content cloning — the `InternalsVisibleTo` test assemblies already exist | — | Medium | S |

### 3.7 EPUB Format Services (EPS-1..EPS-13)

| ID | Proposal | Refs | Impact | Effort |
|---|---|---|---|---|
| EPS-1 | **`@font-face` extraction → EpubFontService**; unwrap or log other dropped at-rules (`@supports`/responsive `@media`/`@page`) | EpubCssParser.cs:287-311 (EPUB-C01) | High (user-visible rendering) | M |
| EPS-2 | **Depth cap (~64) with flattening** in recursive HTML/FB2 parsers | EpubHtmlParser.cs:602,694,763; Fb2Parser.cs:343,364 (EPUB-C08) | Medium (crash DoS from untrusted books) | S |
| EPS-3 | **Memoize chapter parse results** for the `_prebuiltChapterBlocks == null` fallback (lock-guarded dictionary) | EpubBook.cs:293-304 (EPUB-C02) | Medium | S |
| EPS-4 | **`ConcurrentDictionary.GetOrAdd`** for CSS cache | EpubBook.cs:330-348 (EPUB-C04) | Low | S |
| EPS-5 | **Resolve symlink/junction targets** (`File.ResolveLinkTarget`) + re-run prefix containment in `ResolveLocalImage` | MarkdownBookParser.cs:675-685 (EPUB-C12) | Medium (closes read escape) | S |
| EPS-6 | **Precomputed anchor→(chapter,block) index**; cross-chapter fallback restricted to spine order | EpubBook.cs:508-521 (EPUB-C03) | Medium | M |
| EPS-7 | **Undecodable entities**: keep verbatim or U+FFFD instead of `" "` | EpubHtmlParser.cs:566-568 (EPUB-C05) | Low-medium | S |
| EPS-8 | **Require preceding whitespace** before stripping bare `←/↑/▲` footnote back-markers | EpubHtmlParser.cs:1130-1141 (EPUB-C07) | Low | S |
| EPS-9 | **Fallback title** when `.fb2.zip` strip yields "" | Fb2Parser.cs:656-661 (EPUB-C09) | Low | S |
| EPS-10 | **Pass Markdown base dir as `chapterHref`** for embedded HTML blocks | MarkdownBookParser.cs:463-465 (EPUB-C10) | Low-medium | S |
| EPS-11 | **Reuse once-only `Encoding.RegisterProvider`** static | TextBookParser.cs:18; Fb2Parser.cs:241 (EPUB-C13) | Low | S |
| EPS-12 | **Surface a UI hint/log** after a paused queue-full audio drop (keep CONC-10 policy) | OpenAlAudioPlayer.cs:301-307 (EPUB-C14) | Low | S |
| EPS-13 | **Drop redundant `ancestors.Add(tableEl)`** or guard with Contains | EpubHtmlParser.cs:647→719→818 (EPUB-C06) | Low | S |

### 3.8 OCR + Translation (AI-1..AI-6)

| ID | Proposal | Refs | Impact | Effort |
|---|---|---|---|---|
| AI-1 | **Pre-warm OCR inventory** on a background thread at construction; `IsSupported`/`GetInventoryAsync` cache-only with refresh hook; thread `ct` into discovery | OnnxOcrService.cs:366,385-391 (OCR-01/02) | Medium-high | S/M |
| AI-2 | **Own the LlamaTokenizer lifetime** in `LoadedTranslationModel.Dispose()` | OnnxTranslationService.cs:866-871,957-961 (TRN-01) | Medium (only native leak found) | S |
| AI-3 | **Fail-loud tokenizer config**: reject load when pad/eos unresolvable; wrap the three `JsonDocument.Parse` sites with descriptive "corrupt model file" errors | OnnxTranslationService.cs:963-990 (TRN-03) | Medium | S |
| AI-4 | **Tighten detector preference**: exact Id/FileName equality first; resync `activeFolder` | OcrModelDiscovery.cs:140-149 (OCR-05) | Medium | S |
| AI-5 | **Throttle progress materialization**: count-only reports or sampled snapshot instead of per-segment `sb.ToString()` (O(n²)); also emit a truncation marker at the 480-token cap and after the 12-identical-token break | OnnxTranslationService.cs:291,307,899-900,567-577 (TRN-04/02/05) | Medium | S |
| AI-6 | **Cut bubble-extraction allocations**: pooled arrays instead of 3× `bool[w*h]` per call (~25 MB transient at 4K) | OcrTextPostProcessor.cs:195,226,253 | Low-medium | S |

### 3.9 Data Layer (DB-1..DB-6)

| ID | Proposal | Refs | Impact | Effort |
|---|---|---|---|---|
| DB-1 | **Uniform `BEGIN IMMEDIATE` + retry** on SQLITE_BUSY_SNAPSHOT (517/261) for all read-then-write paths | DAT-03 (13 sites) | High | M |
| DB-2 | **Single-statement UPSERTs** for LibraryTags, ExplorerCovers (EffectPresets already correct) | DAT-01/02 | High (races impossible) | S |
| DB-3 | **Bound thumbnail/cover caches**: count or byte cap + periodic LRU prune mirroring `PruneExcessCoversCore` | DAT-06 | Medium-high | M |
| DB-4 | **C#-computed case-fold key column** for Library paths (SQL NOCASE folds ASCII only; Windows folds full Unicode) | DAT-05 (~14 sites) | Medium (non-ASCII libraries) | M |
| DB-5 | **Version + transactionalize migration**: `user_version` stamp, one IMMEDIATE tx, `sqlite_master` read inside it, dedupe siblings before `UX_` index creation, non-fatal index failure | DAT-04/11 | High (guarantees app starts on legacy DBs) | M |
| DB-6 | **Harden `SharedBitmap.Lease`**: `Interlocked.Exchange`-clear `_owner` on first dispose; migrate raw `TryAddRef`/`Release` pairs to leases | DAT-07 | Medium (removes use-after-free footgun) | S |

---

## 4. Impact / Effort Matrix (top items)

| | **Effort S** | **Effort M** | **Effort L** |
|---|---|---|---|
| **High impact** | DB-2 (UPSERTs), VM-S3/S4/S5 (lifecycle guards), VM-L1/L3 (CTS+lifecycle), EPS-2 (parser depth cap), VM-E1 (TTS entry), DB-6 | DB-1 (IMMEDIATE), DB-5 (migration), VM-S1 (open pipeline), VM-L2/L9 (off-thread+parallel import), VM-C1 (ctor init), EPS-1 (@font-face), VWB-1 (drag unification), T7 | VM-E9/T2 (OptionSaveCoordinator) |
| **Medium impact** | VM-E2/E3/E5/E8, VM-C2/C3/C5-C8, VM-S2/S7/S8, VM-L4-L7/L10, UI-1/2/4/6/7/9, VWB-3-VWB-7, SVC-1/3/4/7/8, EPS-3-EPS-5/EPS-7-EPS-13, AI-1-AI-5 | VM-E4/E7, VM-C4, VM-S6, VM-L8, UI-3/UI-5/UI-8, SVC-5/SVC-6, EPS-6, VWB-8 | — |
| **Low impact** | UI-10-class micro items (app.manifest DPI), SVC-2 partial | UI-8, VWB-8 | — |

## 5. Recommended Roadmap

**Phase 1 — Quick wins (effort S, ~1-2 weeks, no architectural risk).**
Priority order: DB-5 + DB-2 (only High bug + race class) → VM-E1 (TTS dead-end) → VM-S3/S4/S5 + TabViewModel guards (leak/data-loss on swap & shutdown) → VM-L1/L3 (CTS + export lifecycle) → EPS-2 (crash DoS) → VM-C2/C3, VM-L5 (stuck-flag class) → UI-2 (clipping) → SVC-3/SVC-4, VM-E8 (micro correctness) → AI-2 (native leak).

**Phase 2 — High-impact consolidation (~1 month).**
T7 standardization complete (DB-1/DB-3/DB-4) → T8 open pipeline (VM-S1, VM-S6) → T5 off-thread pass (VM-C1, VM-S2, VM-L2, AI-1, VM-E4) → T3 drag unification (VWB-1) → EPS-1 (@font-face) + EPS-5 (symlink) → VM-L9 (parallel import) → UI-1/UI-5 (theming + a11y) → SVC-5/SVC-6.

**Phase 3 — Structural (quarter).**
T2 OptionSaveCoordinator + debounce-CTS helper (VM-E9, VM-C4) → god-file splitting guided by the partial-class precedent (ReaderViewModel, ExplorerViewModel, EpubReaderView code-behind) → SVC-8 regression-test suite on the extracted pure helpers → UI-8 binding hygiene → VWB-8 async shutdown.

---

## 6. UX Observations (not defects)

1. **Wheel over wide comics pans horizontally** (`ComicCanvasControl.cs:731-732` returns `PanHorizontal`, applied at `:793-797` with valid clamping). Verified intentional — an earlier audit claim of a "dead zone" was disproven. If users find vertical-wheel-horizontal-pan surprising, consider an explicit preference or a one-time hint; no code defect.
2. **Shutdown blocks on synchronous persistence** (MainWindow.Closing → `SaveAllOnShutdown`, MWV-09/VWB-8): correct for durability, but noticeable on large libraries; Phase-3 item.
3. **File-association success can mislead** when Windows `UserChoice` overrides (SVC-02): the fix is partly UX (guide to `ms-settings:defaultapps`).

## 7. Intentional Patterns — Do Not "Fix"

- **Static DragOver/Drop handlers** in `BatchExportDialog.axaml.cs` — registered once per process, leak-free; per-instance subscriptions would be a regression (VWB-09).
- **GFM table leniency** (header cell count ≠ separator) in `MarkdownBookParser.cs:283` — deliberate; at most normalize alignments (EPS note).
- **Audio drop policy after 30 s paused** (CONC-10, `OpenAlAudioPlayer.cs:301-321`) — keep; only add observability (EPS-12).
- **`Math.Clamp` defensive clamp** in `SentencePieceUnigramTokenizer.cs:116` — unreachable defense by induction; harmless.

## 8. Limitations

- Effort estimates are relative (S ≈ <1 day, M ≈ days, L ≈ week+ including tests) and assume no concurrent refactors.
- Impact ratings derive from static analysis; no telemetry exists to rank user-facing frequency (e.g., how often DAT-03's `SQLITE_BUSY_SNAPSHOT` fires in the wild).
- God-file splitting (Phase 3) is proposed directionally; a detailed seam analysis per file would precede execution.