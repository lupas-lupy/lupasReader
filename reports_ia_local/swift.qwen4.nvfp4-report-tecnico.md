# LupasReader — Technical Design Report

> **Model:** swift.qwen4.nvfp4 · **Date:** 2027-01-01
> **Scope:** exclusively `src/LupasReader` (129 source files + 6 locale JSONs; binaries excluded)
> **Method:** line-by-line read of every source file by subsystem, cross-cutting scans (threading, locks, cancellation, SQL, event wiring), and independent spot-verification of load-bearing claims (16/16 confirmed). Companion documents: `…-report-bugs.md`, `…-report-mejoras.md`, `…-report-resumen.md`.

---

## 1. Product and runtime profile

**LupasReader** is a Windows-first desktop reader application built on **.NET 10 (net10.0)** and **Avalonia UI 11.2.3**. Its functional surface, all observable in the source:

| Domain | Capabilities (evidence in `src/LupasReader`) |
|---|---|
| Comic reading | CBZ/CBR/ZIP/7Z/TAR/RAR archives, image folders, PDF, image-EPUB; single/double-page spreads, webtoon scroll mode, zoom/fit/rotation, manga mode, auto-levels, auto-crop, 12+ image effects, magnifier, guided panel-by-panel reading with panel detection |
| Ebook reading | EPUB 2/3 (zip), FB2, Markdown, TXT; TOC navigation, pagination + scroll modes, bookmarks, highlights, notes, in-book search, dictionary (StarDict), fonts, hyphenation, dark-theme color adaptation |
| Speech | Windows SAPI TTS and offline neural TTS (sherpa-onnx/VITS-Piper), word-level progress highlighting, sleep timer, audio book export (WAV/MP3/M4B via ffmpeg) |
| OCR | Hybrid engine: PaddleOCR/RapidOCR ONNX (det+rec pipeline) and Windows.Media.Ocr (hand-rolled WinRT interop); region capture, bubble refinement, ink-strip recovery |
| Translation | ONNX opus-mt (11 pairs) + NLLB-200 models, direct or English-bridge translation, sentence-piece tokenizers (LlamaTokenizer + custom unigram fallback) |
| Library management | SQLite-backed library with hierarchical collections, tags, favorites, reading state, covers, backup/restore (JSON v1) |
| File explorer | Drives/quick-access/folder browsing with thumbnail cover cache, multi-collection import |
| Shell | Tabs, drag-reorder, custom titlebar, global shortcut system (43 actions, editable), 6-locale i18n (ca/en/es/fr/it/pt), dark/light themes, night filter, file associations, single-instance IPC |
| Export | CBZ / EPUB 3 fixed-layout / hand-rolled PDF 1.4 writer; single-comic and batch modes |

**Platform:** the project targets Windows (`WinExe`, WinRT interop, registry file associations, SAPI COM), but the Avalonia stack and several code paths (`OperatingSystem.IsWindows()` guards) keep Linux/macOS viability in mind (ffmpeg extraction has Unix exec-bit handling; DBus single-instance transport exists via `Tmds.DBus.Protocol`).

## 2. Technology stack and dependencies (`LupasReader.csproj`)

- **UI:** Avalonia 11.2.3 (Fluent theme, Skia, ItemsRepeater, ColorPicker), compiled bindings by default.
- **MVVM:** CommunityToolkit.Mvvm 8.3.2 (`ObservableObject`, `[ObservableProperty]`, `[RelayCommand]`).
- **Data:** Microsoft.Data.Sqlite 11.0.1 (+ e_sqlite3 native), WAL mode, connection-per-operation.
- **DI:** Microsoft.Extensions.DependencyInjection (all singletons).
- **ML/native:** Microsoft.ML.OnnxRuntime.Managed 1.17.1 (OCR + translation), org.k2fsa.sherpa.onnx 1.12.x (TTS), Microsoft.ML.Tokenizers (LlamaTokenizer).
- **Media:** Silk.NET.OpenAL 2.22 + OpenAL Soft native (playback), PDFtoImage 5.0 (PDF page rasterization), SkiaSharp (all image work).
- **Archives:** SharpCompress 0.50.12 (7Z/RAR/TAR/ZIP solid handling).
- **IPC:** Tmds.DBus.Protocol 0.21.3 (Linux/macOS) + named pipes (Windows).
- **Bundled tool:** `ffmpeg.exe` embedded as a resource (110 MB), extracted to `%AppData%\LupasReader\tools` on demand.
- `AllowUnsafeBlocks` is enabled — unsafe code is concentrated in WinRT interop (`WindowsOcrService`), OpenAL (`OpenAlAudioPlayer`), clipboard/DIB (`PlatformService`), pixel routines (`ComicPanelDetectorService`, `OcrTextPostProcessor`).

## 3. Layered architecture

```mermaid
graph TD
    subgraph Views["Views (AXAML + code-behind)"]
        MW[MainWindow]
        RV[ReaderView]
        EV[EpubReaderView]
        LV[LibraryView]
        XV[ExplorerView]
        DLG[Dialogs: Export / Batch / TTS / Help]
        HELPERS[Helpers: EpubBlockRenderer, FloatingPanelDragHelper]
        CONTROLS[Controls: ComicCanvasControl, WebtoonPageControl, JustifiedParagraphControl, ColorSwatchButton]
    end
    subgraph VMs["ViewModels"]
        MWMV[MainWindowViewModel]
        RVM[ReaderViewModel 4404 LOC]
        ERVM[EpubReaderViewModel x5 partials]
        LVM[LibraryViewModel 2656 LOC]
        XVM[ExplorerViewModel 3213 LOC]
        SVM[SettingsViewModel 1887 LOC]
        OTH[Tab / Effects / Export / Batch / Help / AudioExport / TranslationWindow]
    end
    subgraph Services["Services"]
        SRC[Sources: factory + 11 formats]
        EPUBSVC[Epub: parsers, CSS, TTS, OpenAL, StarDict]
        OCRSVC[Ocr: hybrid / onnx / winrt]
        TRSVC[Translation: onnx + tokenizers]
        CORE[Platform / Log / Localization / Shortcut / SingleInstance / ImageProcessing / PanelDetector / PageCache / PluginDownload / Backup / FileAssociation]
        EXP[Export: Cbz / Epub / Pdf]
    end
    subgraph Data["Data (repositories + AppDatabase)"]
        REPOS[Settings / Library / ThumbnailCache / Session / EbookAnnotation / EffectPreset / Explorer / Shortcut]
        DB[(SQLite WAL)]
    end
    subgraph Models["Models (POCOs, enums, SharedBitmap)"]
    end

    Views --> VMs
    VMs --> Services
    VMs --> Data
    Services --> Data
    Data --> DB
    VMs --> Models
    Services --> Models
    Views --> CONTROLS
    Views --> HELPERS
```

**Layering notes**

- The dependency direction is clean **except two VM→View static dependencies** in `ReaderViewModel`: `Controls.ComicCanvasControl.CreateFilteredPaintScope` (line 3043) and `Views.EpubReaderView.BuildTranslationUrl` (line 4205). These invert the layering (see `…-report-mejoras.md` IMP-014).
- Code-behind is substantial: `EpubReaderView.axaml.cs` 2,775 lines, `ReaderView.axaml.cs` 1,916, `MainWindow.axaml.cs` 1,675, `LibraryView.axaml.cs` 1,308. Several of them own real logic (scroll-window virtualization, cross-block selection coordination, drag/resize, shortcut dispatch), not just wiring.
- `App.axaml.cs` is the composition root: all services and VMs are **singletons** registered in `ConfigureServices` (lines 204–238).

## 4. Process model: startup and shutdown

```mermaid
sequenceDiagram
    participant P as Program.Main [STAThread]
    participant SI as SingleInstanceService
    participant A as App
    participant DI as ServiceProvider
    participant MW as MainWindow
    P->>SI: Acquire() (mutex + abandoned-mutex recovery)
    alt secondary instance
        P->>SI: SendToPrimary(fileArg) (named pipe / DBus)
        P-->>P: exit
    else primary
        P->>A: BuildAvaloniaApp().StartWithClassicDesktopLifetime(args)
        A->>A: --reset? delete DB files
        A->>DI: ConfigureServices (all singletons)
        A->>A: ApplyTheme, hook UnhandledException + UnobservedTaskException (crash reports)
        A->>A: Task.Run thumbnail orphan purge
        A->>MW: new MainWindow(vm, settings)
        A->>A: ObserveInitializeSessionAsync (restore tabs / open CLI file)
        A->>SI: StartListening (IPC file-open, awaits initSessionTask)
        Note over A,MW: ShutdownRequested
        A->>MW: persist bounds + SaveAllOnShutdown (idempotent)
        A->>A: detach handlers, DisposeShutdownResources (RunGuarded per step)
    end
```

Key facts (verified):

- **Single instance:** `Program.cs:14-25` — mutex + named pipe (Windows) with same-user check, bounded payload (4096 chars), exponential backoff only for infra errors. The secondary forwards the file argument and exits; the primary awaits session init before opening received files (SHL-14).
- **Crash handling:** `App.axaml.cs:42-53` hooks both global exception events, flushes the log, and writes `crash-<utc>.log`. `TryWriteCrashReport` (240–261) is itself guarded.
- **Shutdown:** `ShutdownRequested` detaches handlers and runs `DisposeShutdownResources` with per-step guarding (`RunGuarded`, 139–149): `SaveAllOnShutdown` → VM dispose → single-instance dispose → service provider dispose.
- **Session persistence:** `MainWindowViewModel` runs a coalesced "last-wins" background SQLite writer under `_sessionSaveGate`/`_sessionWriteLock` (lines 1779–1830), with `PersistSession` self-posting to the UI thread via `CheckAccess` (1769–1773).

## 5. DI wiring and object lifecycle

- All registrations are singletons (`App.axaml.cs:204-238`), including every repository, every VM, `AppSettings` (factory: `SettingsRepository.Load()`), the TTS service (factory `TtsServiceFactory.Create`), the hybrid OCR service, and the translation service.
- `ReaderViewModel` and `EpubReaderViewModel` are **per-tab, constructed at runtime** (not DI); they receive injected services or own factory-created OCR/TTS instances (`_ownsOcrService`/`_ownsTtsService` flags, `ReaderViewModel.cs:689-693`).
- `TabViewModel` owns at most one reader/explorer VM and disposes the outgoing one on swap (`TabViewModel.cs:116-202`); explorer disposal is ownership-gated (`_ownsExplorer`).
- Native/long-lived resources are ref-counted or lease-based where they cross threads: `SharedBitmap` (bitmap refs), `SherpaRefCountedModel`/`SherpaModelLeasePool` (TTS models), `RefCountedSession`/`OnnxSessionPool` (ONNX sessions). The `…-report-bugs.md` catalog lists the one traced leak path (panel-detect `Task.Run(action, ct)`).

## 6. Concurrency and threading model

**Thread map (consolidated from all subsystems):**

| Context | Work |
|---|---|
| UI thread (`Dispatcher.UIThread`) | All observable property writes; all command/gesture entry points; pagination/measurement (Epub); `PersistSession`/`BuildSessionSnapshot`; several SQLite writes (see bugs catalog BUG-027) |
| Thread pool (`Task.Run`, `Parallel.ForEachAsync`) | All I/O: SQLite queries, archive/PDF/EPUB reads, image decode/encode, cover rendering, panel detection, OCR/translation/TTS synthesis, downloads, backup |
| Dedicated STA thread | SAPI COM object (`WindowsTtsService` worker `LupasReader.SapiTts`, `TtsService.cs:391-445`); audio export on Windows (`AudioExportService.cs:302-327`) |
| Audio pipeline threads | sherpa producer (synthesis under `_genSync`) + OpenAL consumer, bounded `Channel(2)` (`SherpaTtsService.cs:447-613`) |
| IPC listener thread | `SingleInstanceService._listenTask` |
| Log worker | `LogService` bounded `Channel(4096, DropOldest)` + sequence-based flush |

**Synchronization primitives observed (79 `lock` sites):** per-class private locks (`_sync` in Sherpa/OpenAL/StarDict/OCR, `_zipLock`/`_cssTextCache` in EpubBook, session gates in MainWindowViewModel, panel/settings locks in ReaderViewModel). `Interlocked` is used for generation counters, CTS swaps, and refcount CAS loops. `SemaphoreSlim` gates bound concurrency: OCR decode gate (2 permits), thumbnail gate (3), export zip writer (1), solid-archive I/O lock (1 per source), translation inference gate (1).

**Recurring correctness patterns (verified sound):**

- **Generation/serial counters** discard stale async results (`_renderGeneration`, `_chapterLoadGeneration`, `_ttsSpeakSerial`, Explorer `_drivesRefreshGen`/`_folderLoadGen`, OCR `_processedGeneration`).
- **Cancellation discipline:** per-operation CTS + `CancelAndDispose` helper (`ReaderViewModel.cs:408-414`); linked CTS + drain in export pipelines (`PdfExportService.cs:84-203`); `Task.Run(action, ct)` is used both correctly (delegate self-checks) and problematically (BUG-002).
- **Refcount leases** bridge background decode → UI compositor (`SharedBitmap.cs:50-79`, `PageCacheManager.cs:73-262` publishes with initial refcount 2).
- **Deferred disposal:** translation unload postponed while in flight (`OnnxTranslationService.cs:51-85`); solid-archive dispose deferred until background reader exits (`SharpCompressComicSource.cs:492-518`); Zip deferred finalize under `Wait(0)` (`ZipComicSource.cs:148-183`).

**Known weak spots** (detailed in the bugs catalog): non-volatile cross-thread bools (`ExplorerViewModel` cover flags, `EpubReaderViewModel._disposed`, `ReaderViewModel._loading`), sync-over-async blocks in the TTS producer/consumer and `OnnxOcrService.RunWithTimeout`, and several fire-and-forget `_ = Task.Run(...)` sites with no observability.

## 7. Persistence layer (`Data/`)

- **`AppDatabase`** (372 lines): one DB file under `%AppData%\LupasReader`; connection string `ReadWriteCreate; Cache=Default` + `PRAGMA busy_timeout=5000`; **WAL** enabled in the init batch; `CompactDatabase` does `VACUUM` + `wal_checkpoint(TRUNCATE)` in that order. Schema = one big `CREATE TABLE IF NOT EXISTS` batch + 7 ad-hoc `EnsureColumnExists` ALTERs (sniffed via `PRAGMA table_info`) + `MigrateLibraryCollectionsIfNeeded` (table rebuild inside one `BEGIN IMMEDIATE` tx). **No `user_version` tracking** — migrations are idempotent but string-sniffed (see IMP-008; conditional startup-brick risk BUG-005).
- **Tables:** `Settings` (key/value), `Library` (+ tags, collections with `ParentCollectionId` hierarchy, thumbnails), `SessionTabs`, `ComicBookmarks`, `EbookBookmarks`, `EbookHighlights`, `ExplorerCovers`, `ExplorerBookmarks`, `Shortcuts`, `EffectPresets`.
- **Connection model:** new `SqliteConnection` per operation (no pooling in the connection string); thread safety comes from connection-per-op + SQLite locking, not shared state. IMMEDIATE transactions guard check-then-write paths; canonical Windows path resolution (case-insensitive) is centralized in `AppDatabase` with two local variants (consolidation proposed, IMP-013).
- **SQL hygiene:** values are always parameterized; string interpolation appears only in clause fragments (`PathWhereClause`/`PathCollation` constants) and internal table/column names. No injection path found. Mixed parameter prefixes (`$fp` vs `@path`) are a style inconsistency only.
- **Models** are plain POCOs (no INPC) with exhaustive hand-written `Clone()` (verified 22/22 and 25/25 properties) and `FromDefaults` factories; `AppSettings` has ~170 properties mapped twice (Load parsing ~150 lines + SaveAll tuple list ~170 lines) — drift risk addressed by IMP-011.

## 8. Comic subsystem

```mermaid
flowchart LR
    F[File/folder/archive] --> CF[ComicSourceFactory.Open\nmagic-bytes first, ext fallback]
    CF --> Z[ZipComicSource\nentry table + ioLock]
    CF --> SC[SharpCompressComicSource\nsolid: bg sequential reader\n256MB cache + tombstones]
    CF --> P[PdfComicSource\nPDFtoImage]
    CF --> E[EpubComicSource]
    CF --> FL[FolderComicSource]
    Z & SC & P & E & FL --> PCM[PageCacheManager\nraw + processed SharedBitmap\n2-permit load gate\ngeneration-guarded]
    PCM --> RVM[ReaderViewModel\nrender pipeline\n_renderGeneration]
    RVM --> CC[ComicCanvasControl\nComicDrawOperation\nSkia effects 3x3 conv]
    RVM --> WC[WebtoonPageControl]
    RVM --> PD[ComicPanelDetectorService\nSobel -> mask -> flood-fill\n-> components -> valley split]
```

- **Format dispatch** (`ComicSourceFactory.cs:7-41`): magic-byte detection first (including legacy tar checksum validation), extension fallback; text-EPUBs rejected with a dedicated exception. Misnamed archives still open.
- **Security posture** (`ComicSourceHelpers`): decompression bounded by *actual* copied bytes (`MaxPageBytes` = 256 MB), image bombs checked header-only before materialization, ComicInfo.xml capped at 1 MB with DTD processing prohibited.
- **Solid archives** (`SharpCompressComicSource`, 566 lines): the most intricate piece — background sequential reader maps rel-paths to per-occurrence page queues (case-variant duplicates preserved), shared TCS waiters per page (SRC-01 protocol verified race-free), 256 MB capped FIFO cache with eviction tombstones, evicted pages re-extracted by rescan (perf cost, IMP-021). **One corrupt entry currently kills the rest of the archive** (BUG-003).
- **Page cache** (`PageCacheManager`, 387 lines): raw + processed dictionaries of refcounted bitmaps; `_processedGeneration` prevents stale effect results poisoning the cache; precache window `[current−10, current+ahead+5]` with 250 ms delay. Size/info dictionaries are never evicted (BUG low).
- **Rendering:** `ComicCanvasControl` (1,470 lines) emits a custom `ComicDrawOperation` that acquires `SharedBitmap` refs in its constructor and releases in `Dispose`; effects run as `SKColorFilter` + 3×3 convolution on the paint; magnifier re-renders inside a circular clip. Guided view adds panel detection + per-panel OCR/TTS queue (see §10).
- **Explorer** (`ExplorerViewModel`, 3,213 lines): drives/quick-access/folder enumeration off the UI thread, generation-guarded posts, 2–4 worker cover pools draining a visibility-priority queue, SQLite cover cache keyed on path/size/mtime, FileSystemWatcher that ignores content events to preserve previews (EXPL-10).

## 9. Ebook subsystem

- **Open/parse:** `EpubBook.OpenDocument` dispatches by extension → zip-backed EPUB or prebuilt FB2/MD/TXT with an injected `resourceResolver`. Hardened throughout: bounded entry reads (32 MB XML / 100 MB resources / 150 MB FB2), `DtdProcessing.Ignore`, `XmlResolver = null`, entity caps, zip path-traversal normalization.
- **HTML:** `EpubHtmlParser` (1,225 lines) uses **System.Xml.Linq** — strict XML, then a sanitize-and-retry pass (doctype strip, entity rewrite, void-tag self-closing), then a regex plain-text last resort. The last resort can delete text spans around stray `<` (BUG-010). Pagination (`PaginateBlocks`) is greedy fill with binary-search paragraph splitting (CJK-aware token level), table row splitting with header repeat, widow/orphan heading deferral; blocks carry source offsets so split halves re-anchor highlights.
- **CSS:** `EpubCssParser` (1,092 lines) is a regex-based subset: rule-block regex, ≤2-part selectors, specificity (id/class/tag), cascade per element, shorthand expansion, clamp ranges, dark-theme contrast adaptation. em/rem resolve against a hardcoded 18 px (BUG-013). No selector caching (IMP-033).
- **Layout/render:** `EpubBlockRenderer` (1,192 lines) builds Avalonia controls + `MeasurePageHeight` (real measurement drives pagination); bespoke table column-width algorithm; LRU bitmap cache (48 MB budget). `JustifiedParagraphControl` (1,387 lines) is a full custom line-layout engine: tokenization (words/CJK/superscript/hard breaks), `TextLayout` measurement, hyphenation (dependency-free per-language rules), emergency grapheme breaking, justification capped at 40% per space, selection/hit-testing/link hover/TTS band painting.
- **Other parsers:** FB2 (lazy base64 binaries with per-binary + aggregate RAM budgets), Markdown (line-oriented subset, path-traversal-hardened local images), TXT (blank-line chapters, heading detection), StarDict (pure-C# reader with dictzip random-access + sequential fallback, accent-folded index).
- **Reader VM** is split into 5 partials (state/core, options, annotations, search, TTS ≈ 3,340 lines) with a leaky boundary (dictionary/footnotes/fonts live in the main file); the view code-behind (2,775 lines) owns scroll-window chunk virtualization (40-block chunks with height-estimate + offset correction), a ~20-field cross-block selection coordinator, floating-panel drag helpers, TTS tracking, and fullscreen auto-hide. `ContentUpdated` is the universal invalidation event (perf consequence BUG-006/007).

## 10. Speech, OCR and translation engines

**TTS:** `TtsServiceFactory.Create` builds `WindowsTtsService` (SAPI on a dedicated STA thread; command queue + 3 s sync-call timeout; word-boundary mapping through `<pitch>` XML escape maps) and `SherpaTtsService` (ref-counted model leases; pipeline gate serializes OpenAL state; bounded channel backpressure with a 30 s paused-queue-full drop policy; character-weight word-position heuristic). `CompositeTtsService` routes by voice-id prefix (`sherpa:`) or engine availability, caching OpenAL device enumeration for 30 s. Audio export synthesizes per-chapter temp WAVs then converts/merges via ffmpeg (`ArgumentList`, `-nostdin`, concurrent stdout/stderr drain, atomic `.part` + move outputs, SHA-256-pinned ffmpeg download).

**OCR:** `HybridOcrService` resolves a sticky user preference with availability fallback. ONNX path: `OnnxSessionPool` (1 cached detector + ≤2 recognizers, refcounted leases, native session creation outside the lock, orphan eviction) → DBNet-style detection (flood-fill prob map, unclip) → per-box CTC greedy recognition with `RunOptions.Terminate` on a 120 s timer. Windows path: hand-rolled WinRT interop via raw vtable pointers (hardcoded slots — flagged as unverifiable-from-source risk), busy-poll of `IAsyncInfo` every 5 ms (no overall deadline, BUG-021), image preparation heuristics (scale/pad/contrast/unsharp/thicken) with a retry ladder. Post-processing: comic-aware line cleaning, geometry-based paragraph joining, de-hyphenation, bubble bitmap extraction (unsafe flood fills).

**Translation:** single loaded model behind a `SemaphoreSlim(1,1)` gate with deferred-disposal refcount; greedy decoder with **zero-copy double-buffered KV cache**, 120 s per-Run timeout, EOS/stop heuristics; LRU segment cache (256); English-bridge chaining for non-direct pairs; tokenizers: LlamaTokenizer (BPE) with a hand-rolled protobuf-reading unigram fallback (empirically validated against the repo's real `.spm` files by the audit agent).

**Downloads (`PluginDownloadService`):** shared `HttpClient` with HTTPS-only redirect handler (per-hop enforcement, Authorization stripped cross-host), pinned SHA-256 for every catalog file, size caps (4 GB download / 2 GB entry), pre-write path validation + symlink rejection, tmp+move atomicity, tree-kill on cancel. Weaknesses: deterministic `.dl.tmp` names (BUG-020), skip-if-exists without checksum (BUG-022), first-segment-only colon check (BUG low).

## 11. Shell, library and export

- **Shortcuts:** static catalog of 43 actions with scopes/defaults, SQLite overrides, disallowed-binding validation, conflict find/swap/replace with persist-before-mutate transactional semantics. Dispatch lives in a ~345-line `MainWindow.OnKeyDown` priority chain (loading → modals → reader overlays → global), guarded by a Tunnel focus-trap handler.
- **Localization:** 6 locale JSONs (verified structurally: 786 identical keys per locale, 0 missing/duplicate/empty); lookup order current→en→es; `Translate` strips HTML tags before interpolating args; fan-out via `PropertyChanged("Item[]")` re-evaluating `{Binding Loc[...]}`.
- **File associations:** HKCU `Software\Classes` ProgId + `UserChoice`-aware detection (the asymmetry is BUG-004); `SHChangeNotify` after apply.
- **Library:** hierarchical collections (BFS subtree counts, cycle-safe moves), tags, favorites, reading state, cover BLOBs, lazy per-card cover loading with detach-then-dispose-after-render; drag-drop with precomputed validators; generation-guarded refresh.
- **Backup:** JSON v1 (collections + covers + items + tags + annotations), single-transaction import with replace/keep modes, 64 MB import cap vs unbounded export (BUG-028), covers regenerated from source files.
- **Export:** CBZ (NoCompression for pre-compressed images, zip-entry path hardening, `written` guard so failed exports never overwrite), EPUB 3 fixed-layout (mimetype-first OCF, slot-based hrefs, EPUB3 nav, refines/marc relators metadata), PDF = **hand-rolled PDF 1.4 writer** (DCTDecode for JPEG, manual FlateDecode+zlib+Adler-32 for PNG/WebP, free-object xref list, pipelined deterministic write queue, cancel-and-drain). Batch mode: sequential items, parallel pages within an item, per-item isolation, atomic commit.

## 12. UI layer and styling

- `App.axaml` defines Dark/Light resource dictionaries (~30 semantic brush keys each); `AppStyles.axaml` (234 lines) provides titlebar/tab/card/kbd styles; all colors via `DynamicResource`.
- `MainWindow` hosts custom chrome, tab strip with drag-reorder, content host, modal overlay stack, toast, loading overlay, night-filter overlay.
- Focus management is systematic: `HiddenControlFocusGuard` (class handler on `IsVisibleProperty`), `FocusActiveView`/`FocusFirstFocusableIn` posts after every modal close, tunnel key-down guard.
- Floating panels (effects, guided options, OCR result, TTS player/settings, dictionary, translation, options, footnote) share `FloatingPanelDragHelper` (drag + clamp + edge/corner resize) — except `MainWindow`'s batch-progress panel, which hand-rolls the same logic (IMP-004).

## 13. Observability

- `LogService`: bounded async channel (4096, DropOldest), monotonic enqueue/process sequences for deterministic `Flush(ms)`, single 5 MB rotation (`.1`), guarded disposal. Sources are tagged (`AppDomain`, `Startup`, `SingleInstance`, subsystem tags like `GuidedPanels`, `EpubExport`…).
- Crash reports: `crash-<utc>.log` next to the active log on unhandled exceptions.
- Remediation comment tags throughout the code (COMP-, CONC-, SHL-, HIG-, DAT-, AI-, SEC-, SRC-, EXP-, EXPL-, UI-, LIB-, PERF-) show prior audit rounds were incorporated; the bugs catalog deliberately re-verifies rather than trusting these tags.

## 14. Code metrics and hotspots

**Totals (measured, LF-based):** ~62,400 C# lines + ~9,500 XAML lines across 129 source files (+6 locale JSONs, structural analysis; 3 binaries excluded).

**Top 12 files by size (LOC):**

| File | LOC | Note |
|---|---:|---|
| `ViewModels/ReaderViewModel.cs` | 4,404 | god-class, ~95 observable properties, 11 CTS fields, 4 locks |
| `ViewModels/ExplorerViewModel.cs` | 3,213 | |
| `Views/EpubReaderView.axaml.cs` | 2,775 | code-behind with 8 responsibilities |
| `ViewModels/LibraryViewModel.cs` | 2,656 | |
| `ViewModels/MainWindowViewModel.cs` | 2,006 | |
| `Views/ReaderView.axaml.cs` | 1,916 | |
| `ViewModels/SettingsViewModel.cs` | 1,887 | ~45 `OnXChanged` partials |
| `Services/Epub/TtsService.cs` | 1,235 | |
| `Services/Epub/EpubHtmlParser.cs` | 1,225 | |
| `Views/Helpers/EpubBlockRenderer.cs` | 1,192 | |
| `Views/MainWindow.axaml.cs` | 1,675 | incl. ~345-line `OnKeyDown` |
| `Services/PlatformService.cs` | 841 | |

**Cross-cutting counts:** 122 `Task.Run`, 79 `lock(`, ~148 `Dispatcher.UIThread` sites, 27 unsafe regions, 351 event `+=` vs 74 `-=` (app-lifetime singletons make most of the asymmetry benign; concrete fragile cases are in the bugs catalog), 8 `async void` (all code-behind event handlers).

## 15. Coverage manifest

Every `.cs`/`.axaml` file under `src/LupasReader` was read line-by-line to EOF by exactly one subsystem agent (counts below are actual EOF lengths, which exceed stale estimates); no file was modified.

| Subsystem (agent) | Files | Lines read |
|---|---:|---:|
| Shell/boot/DI/platform/styles/shortcuts/i18n (+6 locale JSONs structural) | 21 | 7,522 |
| Data + Models | 12 | 3,369 |
| Comic sources + canvas + panel detection + explorer | 26 | 11,640 |
| EPUB parsing/layout services + StarDict | 12 | 8,986 |
| EPUB reader VM partials + view | 7 | 7,227 |
| TTS + audio + export dialog | 13 | 5,471 |
| OCR + translation + downloads | 14 | 5,954 |
| Reader VM + view | 3 | 7,516 |
| Library/settings/backup/tabs/help | 12 | 9,689 |
| Export services + dialogs | 9 | 2,484 |
| **Total** | **129** | **~69,858** |

Excluded by scope (not source): `Assets/Tools/ffmpeg.exe`, `Assets/icon.png`, `Assets/icon.ico`. Locale JSONs received structural validation (key parity, duplicates, empties) rather than line-by-line reading.

**Verification note:** 16 load-bearing claims across subsystems were independently re-verified by the coordinating auditor (file:line exact) before inclusion in the companion reports — 16/16 confirmed, including all five High-severity findings.