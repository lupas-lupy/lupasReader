# LupasReader — Technical Design Report

| | |
|---|---|
| **Document** | swift.qwen4.mxfp8-report-tecnico.md |
| **Date** | 2026-12-31 |
| **Scope** | `src/LupasReader` — 135 source/config files, ~74,400 lines (100% of the source tree, excluding `bin/`/`obj/` build artifacts) |
| **Method** | Line-by-line audit of every source file, cross-checked by direct re-reading of cited evidence |
| **Product** | LupasReader v1.0.0 — desktop comic (CBZ/ZIP/RAR/7Z/TAR/PDF/folder) and ebook (EPUB/FB2/Markdown/TXT) reader with offline TTS, OCR, and machine translation |

---

## 1. Executive Overview

LupasReader is a Windows-first desktop application built on **Avalonia UI 11.2.3** targeting **.NET 10** (`net10.0`, nullable reference types enabled, unsafe blocks allowed). It follows a strict **MVVM architecture** with dependency injection via `Microsoft.Extensions.DependencyInjection`, source-generated MVVM plumbing from **CommunityToolkit.Mvvm**, and a **SQLite** persistence layer accessed through per-call pooled connections.

The application is functionally rich: a comic reader with Skia-based canvas rendering (zoom/pan/magnifier/webtoon smooth-scroll/panel-guided view), an EPUB reader with a hand-written HTML/CSS parsing and justification pipeline, offline TTS (sherpa-onnx + Piper voices, Windows SAPI fallback, OpenAL playback), OCR (Windows WinRT + cross-platform PaddleOCR/RapidOCR via ONNX Runtime), offline machine translation (Opus-MT/NLLB via ONNX), a file explorer with live watching, a library with collections/tags/thumbnails, plugins/models download manager, and export pipelines (CBZ/EPUB/PDF/WAV).

Notably, the codebase carries **inline audit-fix markers** (`SHL-xx`, `HIG-xx`, `CONC-xx`, `SEC-xx`, `PERF-xx`, `EPUB-xx`, `EBOOK-xx`, `AI-xx`, `COM-xx`, `LIB-xx`, `EXPL-xx`, `SRC-xx`, `DAT-xx`, `UI-xx`), evidencing multiple prior hardening passes; all markers found in the audited files were verified as present and behaviorally correct.

---

## 2. Technology Stack & Dependencies

From `LupasReader.csproj`:

| Package | Version | Role |
|---|---|---|
| Avalonia / .Desktop / .Skia / .Themes.Fluent / .Fonts.Inter | 11.2.3 | UI framework, Skia rendering, Fluent theme |
| Avalonia.Controls.ItemsRepeater / .ColorPicker | 11.1.5 / 11.2.3 | Virtualized lists, color swatches |
| CommunityToolkit.Mvvm | 8.3.2 | `[ObservableProperty]`, `[RelayCommand]` source generators |
| Microsoft.Extensions.DependencyInjection | 11.0.1 | Composition root (`App.axaml.cs:204-238`) |
| Microsoft.Data.Sqlite + SQLitePCLRaw.lib.e_sqlite3 | 11.0.1 / 3.53.4.1-pre1 | Persistence (WAL, `busy_timeout=5000`) |
| Microsoft.ML.OnnxRuntime.Managed / Microsoft.ML.Tokenizers | 1.17.1 / 1.0.2 | OCR engines, translation models, tokenizers |
| org.k2fsa.sherpa.onnx | [1.12.0, 2.0.0) | Offline TTS synthesis |
| Silk.NET.OpenAL (+ Soft.Native) | 2.22.0 / 1.23.1 | Audio playback queue |
| SharpCompress | 0.50.12 | RAR/7Z/TAR archive reading |
| PDFtoImage | 5.0.0 | PDF page rendering |
| Tmds.DBus.Protocol | 0.21.3 | Linux/macOS single-instance IPC (Windows uses named pipes) |

Embedded resources: locale JSONs (copy-to-output), optional `Assets/Tools/ffmpeg.exe` (embedded, for audio export). A publish target strips `createdump.exe` on Windows (`csproj:57-59`). `InternalsVisibleTo` is declared for `LupasReader.Tests` and `LupasReader.HeadlessTests` (`csproj:51-52`), indicating an out-of-tree test strategy that can exercise internals (pure static helpers are deliberately extracted for testability, e.g. `ComicCanvasControl.ComputeWheelAction`, `ReaderViewModel.ComputeDoublePageIndices`).

---

## 3. Architecture

### 3.1 Layer diagram

```mermaid
flowchart TB
    subgraph Views["Views (Avalonia XAML + code-behind)"]
        MW[MainWindow shell]
        LV[LibraryView]
        EV[ExplorerView]
        RV[ReaderView comic]
        ERV[EpubReaderView]
        DLG[Dialogs: Export / BatchExport / AudioExport / Settings drawer / Help / Effects / TTS]
    end
    subgraph Controls["Custom Controls (Skia)"]
        CC[ComicCanvasControl]
        WP[WebtoonPageControl]
        JP[JustifiedParagraphControl]
        CS[ColorSwatchButton]
    end
    subgraph VMs["ViewModels (CommunityToolkit.Mvvm)"]
        MWVM[MainWindowViewModel]
        TV[TabViewModel per-tab]
        RVM[ReaderViewModel comic]
        ERVM[EpubReaderViewModel 5 partials]
        LVM[LibraryViewModel]
        EXVM[ExplorerViewModel]
        SVM[SettingsViewModel + dialog VMs]
    end
    subgraph Services["Services"]
        SRC[Sources: IComicSource + 12 impls]
        EPUBSVC[Epub: parsers, TTS, OpenAL, dict]
        OCRSVC[Ocr: Windows/ONNX/Hybrid]
        TRNSVC[Translation: ONNX]
        ROOT[Export CBZ/EPUB/PDF, PluginDownload, Log, Localization, PageCache, Shortcuts, SingleInstance, Platform, ImageProcessing, LibraryBackup]
    end
    subgraph Data["Data"]
        DB[(AppDatabase SQLite WAL)]
        REPOS[9 repositories, pooled conn per call]
    end
    MW --> MWVM --> TV
    TV --> RVM & ERVM & EXVM & LVM
    MWVM --> LVM & SVM
    RVM & ERVM --> SRC & EPUBSVC & OCRSVC & TRNSVC & ROOT
    LVM & EXVM & SVM --> REPOS --> DB
    RVM --> CC & WP
    ERVM --> JP
```

### 3.2 Composition root & lifetime

`App.OnFrameworkInitializationCompleted` (`App.axaml.cs:28-118`) builds the container: **all registrations are singletons** — repositories, services, and the main VMs (`ConfigureServices`, `App.axaml.cs:204-238`). Per-document objects (`EpubBook`, `ReaderViewModel`'s source, `EpubReaderViewModel`) are created on demand and owned/disposed by their tab VM. Startup sequence: optional `--reset` DB wipe → DI → settings/log resolution → static exception handlers with crash-report dump (`App.axaml.cs:42-53, 240-261`) → theme → background thumbnail orphan purge → single-instance pipe listener (waits for session init before opening IPC-passed files, `App.axaml.cs:88-114`) → session restore (`InitializeSessionAsync`) observed via `ObserveInitializeSessionAsync` (CONC-04). Shutdown (`ShutdownRequested`) detaches handlers and runs `DisposeShutdownResources` — each step guarded by `RunGuarded` so one failure cannot skip the rest (HIG-02).

### 3.3 Threading model

- **UI-thread affinity**: all VM observable state is touched on the UI thread; background work is confined to `Task.Run` bodies operating on snapshots, marshalling results back via `Dispatcher.UIThread.Post` or captured `SynchronizationContext`.
- **Staleness control**: generation/serial counters (`_chapterLoadGeneration`, `_renderGeneration`, `_ttsSpeakSerial`, `_folderLoadGen`, `_generation` in `WebtoonPageViewModel`) discard stale async results; `Interlocked` for counters (`_loadingCount`, `_clipboardOpenInFlight`).
- **Cancellation**: per-purpose `CancellationTokenSource` with debounce patterns (CTS cancel/new/delay) for settings/progress saves; OCR/TTS engines use lease pools with reference counting.
- **Native/audio**: dedicated STA thread for SAPI (CONC-11), OpenAL worker thread with pause-only stopwatch accounting (AI-07), sherpa sessions behind a single-model gate with ref-counted leases (CONC-06/07/09).
- **DB**: fresh pooled connection per repository call; multi-statement writes in transactions; concurrency-sensitive ones use `BEGIN IMMEDIATE`.

### 3.4 Data flow (comic open → render)

```mermaid
sequenceDiagram
    participant U as User/CLI/IPC
    participant MWVM as MainWindowViewModel
    participant F as ComicSourceFactory
    participant S as IComicSource
    participant RVM as ReaderViewModel
    participant C as ComicCanvasControl
    U->>MWVM: OpenComicAsync(path)
    MWVM->>MWVM: dedupe (_openingTabsByPath, SHL-20)
    MWVM->>F: Open(path) (Task.Run)
    F->>S: Zip/SharpCompress/Pdf/Folder/Epub/Clipboard source
    S-->>MWVM: page list + ComicInfo (bg metadata TCS)
    MWVM->>RVM: new ReaderViewModel(source, ...)
    RVM->>RVM: PageCacheManager load gate (2)
    RVM-->>C: SharedBitmap lease per page
    C->>C: Render on UI compositor thread (CAS refcount guard)
```

EPUB flow: `EpubBook` opens the ZIP **in memory** (no on-disk extraction → no classic zip-slip surface), `EpubHtmlParser`/`EpubCssParser` produce `EpubContentBlock` trees, `EpubReaderViewModel` paginates into `VisibleBlocks`, `EpubBlockRenderer` builds controls with a 48 MB LRU bitmap cache, `JustifiedParagraphControl` performs hyphenation-aware justification (capped at 40% of available width to avoid rivers).

TTS flow: `TtsServiceFactory.Create` picks Windows SAPI, sherpa-onnx (Piper voices with `.prepared` hash-keyed staging), or `NullTtsService`; `EpubReaderViewModel.Tts` partial drives block advancement with `_ttsSpeakSerial` guards; `OpenAlAudioPlayer` queues PCM16 buffers with drop-after-30s-paused policy (CONC-10, documented trade-off).

---

## 4. Module Catalog

| Module | Files | Lines (approx.) | Responsibility |
|---|---:|---:|---|
| `ViewModels/` | 18 | 18,200 | All presentation state. `ReaderViewModel` (4,403) comic reading; `EpubReaderViewModel` (5 partials, 3,337) EPUB reading incl. TTS/search/annotations/options; `ExplorerViewModel` (3,213) FS browser + watcher + covers; `LibraryViewModel` (2,656) grid/collections/tags; `MainWindowViewModel` (2,005) shell/tabs/session; `SettingsViewModel` (1,887) + 7 dialog VMs |
| `Views/` (+Helpers) | 28 | 15,800 | 13 XAML views + code-behind; `EpubReaderView.axaml.cs` (2,775) heaviest: cross-block selection state machine, scroll-chunk virtualization, translation panel; `ReaderView.axaml.cs` (1,916): webtoon timers, OCR overlay; `MainWindow.axaml.cs` (1,675): tunnel key dispatch, tab drag-reorder; `EpubBlockRenderer` (1,192) block→control factory |
| `Services/Epub/` | 16 | 10,844 | `EpubBook` (container/ZIP/TOC/links), `EpubHtmlParser` (1,225), `EpubCssParser` (1,092), FB2/Markdown/TXT adapters, TTS (`TtsService` 1,235 incl. factory/SAPI/Null; `SherpaTtsService` 909; `OpenAlAudioPlayer` 577; `PiperVoiceDiscovery` 552), `AudioExportService` (972), `StarDictService` + `DictionaryService` (779) |
| `Services/` (root) | 17 | ~7,800 | Exports (CBZ zip-slip-safe, EPUB fixed-layout, hand-rolled PDF writer), `ComicPanelDetectorService` (967: flood-fill/CCL/reading-order), `PluginDownloadService` (882: HTTPS-gated downloads), `PlatformService` (841), `LibraryBackupService` (785), `PageCacheManager` (387), `ShortcutService`, `LocalizationService`, `LogService`, `SingleInstanceService`, `FileAssociationService`, `ImageProcessingService`, `HiddenControlFocusGuard`, `ExplorerCoverService` |
| `Controls/` | 4 | 2,785 | `ComicCanvasControl` (1,470: zoom 0.25-4.0, magnifier, guided view, pure-function wheel classifier), `JustifiedParagraphControl` (1,387), `WebtoonPageControl` (188), `ColorSwatchButton` (117) |
| `Services/Ocr/` | 7 | ~2,500 | `WindowsOcrService` (hand-rolled WinRT vtable bindings), `OnnxOcrService` (ref-counted session pool + LRU), `HybridOcrService` (prefers Windows), model discovery/catalog, post-processor with speech-bubble flood-fill |
| `Services/Translation/` | 5 | ~1,760 | `OnnxTranslationService` (Opus-MT/NLLB, single-model gate, 256-entry LRU, zero-copy KV cache, 480-token cap), hand-rolled Viterbi tokenizer fallback, catalog with pinned SHA-256 |
| `Services/Sources/` | 13 | ~1,520 | `IComicSource` abstraction + factory; `SharpCompressComicSource` workhorse (single-pass sequential reads, per-page TCS waiters, background ComicInfo reader); Zip/Folder/Pdf/Epub/Clipboard sources; bounded-read helpers (SEC-02/07/08) |
| `Data/` | 9 | ~2,800 | `AppDatabase` (11-table schema, WAL, migrations) + 8 repositories; fresh pooled connection per call → thread-safe by construction |
| `Models/` | 6 | 612 | DTOs, `ComicImageSettings`/`EbookReaderSettings` (JSON-persisted, complete `Clone()`), `SharedBitmap` (CAS refcount over `SKBitmap`), enums, shortcut models |
| Root/assets | ~10 | ~6,200 | `Program.cs` (single-instance bootstrap), `App.axaml` (Dark+Light dictionaries), `AppStyles.axaml`, `app.manifest`, 6 locale JSONs (786 keys each, full parity verified) |

---

## 5. Persistence Design

**SQLite schema** (`AppDatabase.cs:119-268`), 11 tables: `Settings` (KV, 132 keys verified symmetric between Load/Save), `Library` (FilePath PK, progress, cover BLOB, 3 JSON setting blobs, favorites/reading-state/collection), `LibraryCollections` (hierarchical, unique `(COALESCE(parent,0), Name NOCASE)`), `LibraryTags`/`LibraryItemTags`, `SessionTabs`, `ThumbnailCache` (per-page BLOB), `EbookBookmarks`/`ComicBookmarks`/`EbookHighlights`, `ExplorerCovers` (size/mtime validity, capped at 5,000 with batched pruning), `ExplorerBookmarks`, `Shortcuts`.

Migration strategy: 7× `EnsureColumnExists`, a table-rebuild migration for collections inside one IMMEDIATE transaction, path indexes; legacy databases are upgraded in place. Windows case-folding is centralized (`PathCollation`/`ResolveCanonicalLibraryPath`).

**Caching layers**: `PageCacheManager` (raw + processed bitmaps, gate=2, windowed eviction around current page), `ThumbnailCacheRepository` (orphan purge at startup + manual clear), `ExplorerCoverService` (capped), `EpubBlockRenderer` 48 MB LRU, sherpa session pool (LRU + lease refcount), translation model LRU (256), OCR inventory cache (version-guarded).

---

## 6. Native Resource & Lifetime Management

The strongest engineering area of the codebase (verified):

- **`SharedBitmap`** (`Models/SharedBitmap.cs`): atomic CAS refcount so the Avalonia compositor thread never touches a disposed native bitmap; `Lease`/`TryAcquireLease` helper exists (latent — call sites mostly use raw `TryAddRef`/`Release`).
- **sherpa-onnx**: ref-counted model lease pool with CAS, leases disposed outside locks, rejected models disposed (`SherpaTtsService.cs:28-51, 142-166`); 4 GiB RIFF WAV header guard.
- **OpenAL**: live buffers tracked and reclaimed (`OpenAlAudioPlayer.cs:252, 278`).
- **SAPI COM**: `Marshal.FinalReleaseComObject` on all paths (`TtsService.cs:599-604, 895-898`).
- **WinRT OCR**: validated vtable slots before dereference (AI-20), `using` outside `Task.Run` (AI-09).
- **Skia**: no `SKPaint` allocation inside paint handlers found; canvas/webtoon ref-count in draw ops; delayed disposal after visual detach.
- **Archives**: no on-disk extraction in EPUB path; `ComicSourceHelpers` enforces size caps and path normalization; CBZ export sanitizes entry paths.

---

## 7. Security Posture

- **Downloads** (`PluginDownloadService`): per-hop HTTPS validation incl. post-redirect re-check (SEC-01/05), safe extraction with symlink rejection, per-entry + cumulative size caps, colon (ADS) check on first segment only (residual, see bugs report SVC-08), SHA-256 verification when catalog provides it, process-tree kill on cancel.
- **Books as untrusted input**: TXT/MD/FB2 size caps (SEC-09/SEC-10), bounded XML/entry reads (SEC-02/07/08), Markdown local-image resolution with scheme/UNC/rooted rejection + prefix containment + extension allowlist + 50 MB cap (residual: symlink escape, EPUB-C12).
- **SQL**: parameterized everywhere; only compile-time constants interpolated (verified, no injection).
- **Single instance**: named pipes (Windows) / DBus (Linux); secondary instances forward args with retry.

---

## 8. Localization, Theming, Accessibility Surface

- 6 languages (ca/en/es/fr/it/pt), flat 786-key tables, **full parity verified programmatically**; all 667 `Loc[...]` XAML usages resolve. `LocalizationService` provides fallback chain + HTML strip before interpolation (SHL-13).
- Complete Dark + Light theme dictionaries in `App.axaml`; shared styles with `:focus-visible` accent borders; all modal overlays trap focus (`TabNavigation="Cycle"` ×11).
- Gaps: glyph-only buttons lack `AutomationProperties.Name` in several places; `tb-win-btn` has no focus-visible style; `app.manifest` lacks explicit `dpiAwareness`.

---

## 9. Codebase Metrics & Quality Observations

- **Size distribution**: 5 files exceed 2,500 lines (`ReaderViewModel` 4,403; `ExplorerViewModel` 3,213; `EpubReaderView.axaml.cs` 2,775; `LibraryViewModel` 2,656; `MainWindowViewModel` 2,005) — god-class candidates (see improvements report).
- **Partial-class strategy**: `EpubReaderViewModel` split into 5 partials by feature (core/TTS/search/options/annotations) — good direction, but shared flags (`_disposed`, `_suppressOptionSave`) create implicit cross-file protocols.
- **Testability**: pure static helpers extracted throughout (wheel classifier, double-page math, text extractors, predicates); VM test hooks (`WaitForChapterLoadedAsync`, `TriggerAdvanceTtsForTest`); `InternalsVisibleTo` test assemblies.
- **Hardening history**: 60+ distinct fix-marker IDs across 13 families; all markers present in audited files verified behaviorally correct — the residual defects in the bugs report are gaps *around* these fixes, not regressions of them.
- **Async hygiene**: predominantly disciplined (generation counters, CTS debounce, `FireAndForget` helper in `MainWindowViewModel`); residual fire-and-forget sites with unguarded pre-try regions are cataloged as low-severity bugs.

---

## 10. Summary Assessment

LupasReader is a well-architected, heavily hardened MVVM application: clean layering, single DI root, thread-safe-by-construction data access, defensive native-resource management, and a strong security posture for an app that treats user files as untrusted input. The principal structural risks are (1) very large view-models/views concentrating multiple responsibilities, (2) incomplete migration of DB work off the UI thread in some paths, (3) a family of check-then-write and deferred-transaction SQLite races, and (4) scattered duplication of small concurrency idioms (CTS slots, debounce, suppress-flags, drag/capture state machines) that would benefit from shared helpers. None of these indicate architectural instability; they are consolidation and completion tasks, detailed in the improvements report.
