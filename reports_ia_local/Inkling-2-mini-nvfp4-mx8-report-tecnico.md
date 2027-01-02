# LupasReader — Technical Design Report

| | |
|---|---|
| **Document** | Technical design |
| **App** | LupasReader (`src/LupasReader`) |
| **Date** | 2027-01-01 |
| **Scope** | `src/LupasReader` only — all source files (C#, XAML, JSON, styles, csproj). Build artifacts (`bin/`, `obj/`) excluded. No builds were run; this is a static analysis. |
| **Files analysed** | 134 source files, ~74.4k lines of text (C#/XAML/JSON/styles) |
| **Reports** | `Inkling-2-mini-nvfp4-mx8-report-mejoras.md` · `-report-bugs.md` · `-report-resumen.md` |

> The information in this document comes exclusively from the source tree. Where it describes
> intent (e.g. a "DAT-07" comment), that is what the code says it intends — it is a design
> critique / design description, not a runtime measurement.

---

## 1. Overview

**LupasReader** is a cross-platform desktop reader for comics, manga and eBooks (EPUB 2/3, FB2,
Markdown, TXT), built on .NET 10 and Avalonia UI. It combines:

- A **comic/manga reader** with CBZ/CBR/CB7/CBT/PDF/EPUB (image-only)/folder-of-images sources,
  single/double/Webtoon/Manga view modes, real-time effects pipeline (brightness, contrast,
  gamma, exposure, temperature, saturation, auto-levels, auto-crop, rotation, magnifier),
  guided panel view (`G`), OCR, and CBZ/PDF/EPUB export.
- A **native eBook reader** for EPUB 2/3, FB2/FB2.ZIP, Markdown and plain text — TOC tree with HTML
  anchors, scroll and paginated modes, highlighted notes/bookmarks, custom themes, system/portable
  fonts, hyphenation, justification, and TTS.
- A **local SQLite-backed library** with collections, tags, favorites, cover caching, progress
  tracking, search, sort and a file-system **Explorer** tab.
- **Local AI**: dual-engine OCR (Windows WinRT + ONNX PaddleOCR), local neural translation (Opus-MT /
  NLLB-200 via ONNX Runtime), TTS (Windows SAPI + Piper/sherpa-onnx offline), and a StarDict
  offline dictionary.
- **Shell features**: single instance (mutex + named-pipe IPC), CLI args / `--reset`, session
  persistence across launches, 6 hot-switchable locales, custom title bar, crash reporting.

## 2. Technology stack

| Layer | Choice |
|---|---|
| Platform | .NET 10 (`net10.0`), `WinExe`, Win32/Linux/macOS |
| UI | Avalonia 11.2.3 (`Avalonia`, `Avalonia.Desktop`, `Avalonia.Themes.Fluent`, `Avalonia.Fonts.Inter`, `Avalonia.Skia`, `Avalonia.Controls.ColorPicker`, `Avalonia.Controls.ItemsRepeater`) |
| MVVM | CommunityToolkit.Mvvm 8.3.2 (`ObservableObject`, `[ObservableProperty]`, `[RelayCommand]`) |
| Imaging | SkiaSharp via Avalonia.Skia (`SKBitmap`, custom `ICustomDrawOperation` pipeline) |
| Archives | SharpCompress 0.50.12 (CBZ/RAR/7z/TAR, unified `SharpCompressComicSource`) |
| PDF | PDFtoImage 5.0.0 (SkiaSharp-backed rendering) |
| AI / OCR / Translation | Microsoft.ML.OnnxRuntime.Managed 1.17.1, Microsoft.ML.Tokenizers 1.0.2, sherpa-onnx (k2fsa) `[1.12.0, 2.0.0)`, Microsoft.ML.Tokenizers 1.0.2 |
| Audio | Silk.NET.OpenAL + OpenAL Soft |
| Storage | Microsoft.Data.Sqlite 11.0.1 + SQLitePCLRaw.lib.e_sqlite3 (bundled native) |
| Windows glue | `BuiltInComInteropSupport` (COM interop for WinRT OCR and SAPI) |
| DI | `Microsoft.Extensions.DependencyInjection` 11.0.1 (singleton-only, in-app via `App.axaml.cs`) |
| UI perf | `AvaloniaUseCompiledBindingsByDefault=true` |

The csproj also declares `InternalsVisibleTo` for two test assemblies (`LupasReader.Tests`,
`LupasReader.HeadlessTests`).

## 3. Solution structure

Solution (`LupasReader.sln`): the app + two test projects (unit tests and headless UI tests).

`src/LupasReader` folder map:

| Folder | Contents | Size |
|---|---|---|
| `Controls/` | `ComicCanvasControl` (1281), `JustifiedParagraphControl` (1243), `WebtoonPageControl` (157), `ColorSwatchButton` (104) | custom SkiaSharp renderers |
| `Data/` | `AppDatabase` (328), `LibraryRepository` (959), `SettingsRepository` (368), `ExplorerRepository` (250), `EbookAnnotationRepository` (229), `ThumbnailCacheRepository` (112), `SessionRepository` (70), `ShortcutRepository` (112), `EffectPresetRepository` (112) | SQLite access |
| `Models/` | `SettingsAndLibraryModels` (336), `Enums` (61), `ShortcutModels` (96), `SharedBitmap` (69), `ComicModels` (19), `ComicMetadata` (31) | DTOs + enums |
| `Services/` | 16 root services + 4 clusters (`Epub/` 14, `Ocr/` 6, `Sources/` 13, `Translation/` 4) | ~8.5k lines |
| `Styles/` | `AppStyles.axaml` (218) | global class styles |
| `ViewModels/` | 18 files, 5 partial-class VMs (`ReaderViewModel`, `EpubReaderViewModel`, `LibraryViewModel`, `ExplorerViewModel`, etc.) | ~14k lines |
| `Views/` | 14 XAML views + code-behind + `Helpers/` (`EpubBlockRenderer` 1079, `FloatingPanelDragHelper` 174) | ~8k lines |
| `Assets/` | `icon.ico/.png`, `Locales/*.json` (6), `Tools/ffmpeg.exe` (~110 MB embedded) | resources |

Root files: `Program.cs` (36), `App.axaml` (66), `App.axaml.cs` (262), `app.manifest`, `LupasReader.csproj` (56).

### Hotspots (file size, lines)

| File | Lines | Lines note |
|---|---|---|
| `ViewModels/ReaderViewModel.cs` | 3,910 | OCR/TTS/translation/guided/effects in one class |
| `ViewModels/ExplorerViewModel.cs` | 2,866 | file manager + watcher + thumbnails |
| `Views/EpubReaderView.axaml.cs` | 2,470 | view-layer DI + 8 dispatcher timers |
| `ViewModels/LibraryViewModel.cs` | 2,356 | collections/tags/covers + 3 nested VM hierarchies |
| `ViewModels/MainWindowViewModel.cs` | 1,786 | tabs + session persistence + dialogs |
| `ViewModels/SettingsViewModel.cs` | 1,663 | 8 tabs + plugin downloads |
| `Views/ReaderView.axaml.cs` | 1,695 | OCR overlay/guided/scrub |
| `Views/MainWindow.axaml.cs` | 1,558 | chrome, focus, dynamic views |
| `Controls/ComicCanvasControl.cs` | 1,281 | layout/clamp/guided/magnifier |
| `Controls/JustifiedParagraphControl.cs` | 1,243 | hand-rolled text layout |

## 4. Startup and lifecycle

1. `Program.Main` (`Program.cs`): acquires the **single-instance mutex**
   (`Local\LupasReader_SingleInstance_{SHA256(user)}` + named pipe IPC). If not primary: suppresses
   `--reset`, foregrounds the primary instance, resolves the initial file argument, sends it over IPC
   (with a retry), and returns.
2. `App.Initialize` → `AvaloniaXamlLoader.Load` (XAML).
3. `App.OnFrameworkInitializationCompleted` (`App.axaml.cs`, 262 lines):
   - `--reset` → `AppDatabase.DeleteDatabaseFiles()` (db + WAL + SHM).
   - Builds the **singleton-only DI graph** (`App.ConfigureServices`, lines 204–238).
   - Resolves singletons (`AppSettings` from `SettingsRepository.Load()`, `LogService`, TTS factory,
     OCR factory, export services).
   - Wires crash handlers (`AppDomain.UnhandledException`, `TaskScheduler.UnobservedTaskException`)
     which log + write `crash-*.log` reports.
   - `ApplyTheme(settings.Theme)` (Dark default).
   - Fires a background task to purge orphan thumbnails (guarded, logs failures).
   - Constructs `MainWindowViewModel` + `MainWindow`, sets `desktop.MainWindow`.
   - Hooks `SessionSaveLoop`-debounced session persistence and `SingleInstance` IPC listening:
     incoming paths are awaited against init, then focused and opened in a new tab.
   - On shutdown: unhooks crash/theme handlers, `SaveAllOnShutdown` → VM dispose →
     single-instance dispose → service-provider dispose (all guarded, `RunGuarded`).
4. Session restore: `MainWindowViewModel.InitializeSessionAsync` restores saved tabs (validates
   paths; `library://` / `explorer://` special schemes), CLI file wins, IPC path handled.

## 5. Architecture and patterns

### 5.1 MVVM + singleton-only DI (App.axaml.cs:204–238)
All ViewModels (`MainWindowViewModel`, `LibraryViewModel`, `ExplorerViewModel`, `SettingsViewModel`,
`HelpDialogViewModel`, `ExportDialogViewModel`, `BatchExportViewModel`) and services
(`AppDatabase`, all repositories, `LogService`, `ITtsService`, `IOcrService`, `ITranslationService`,
`DictionaryService`, `LocalizationService`, `ShortcutService`, `ImageProcessingService`,
`ExplorerCoverService`, `Cbz/Epub/PdfExportService`) are registered as **singletons**;
`ReaderViewModel`/`EpubReaderViewModel` are constructed lazily by `TabViewModel`. `AppSettings` is
materialized at DI time from `SettingsRepository.Load()`.

**Notable consequence**: the app already holds a full singleton graph eagerly, even for tabs that
will never open — e.g. `LibraryViewModel`, `ExplorerViewModel`, `SettingsViewModel` are created at
startup. ViewModels are injected into `MainWindowViewModel`'s constructor (19 collaborators).

### 5.2 MVVM wiring
- Views use `DataContext` bound to ViewModels. `x:DataType` is used on roots (MainWindow, Reader,
  Explorer, EpubReader, Settings, TtsSettings…) but `LibraryView`/`ExplorerView` use untyped
  `x:Object` DataTemplates with nested dispatch (`DataType="vm:LibraryCardViewModel"`) — inconsistent.
- `CommunityToolkit.Mvvm`: `[ObservableProperty]`, `[RelayCommand]`, partial-method hooks
  (`OnXChanged`), `[RelayCommand]`-replacement commands. `ViewModelBase` is a bare
  `ObservableObject`.
- `ReaderViewModel` (3,910 lines) is **not** split into partial classes, while the only other large
  VM (`EpubReaderViewModel`) is split across 5 files (`.Annotations`, `.Options`, `.Search`, `.Tts`,
  and the base).
- Commands are string-typed (`CommandParameter="FitWidth"`/`"Webtoon"`/`"Rate"`/`"Rate"`…) instead of
  enums/typed args.
- Nested VM helper hierarchies live in the same file as the parent VM (e.g.
  `LibraryCardViewModel`, `SettingsViewModel.OcrModelOptionViewModel`).

### 5.3 Singletons and statics
- Static: `ComicSourceFactory` (magic-byte + extension detection), `PlatformService` (OS integration,
  clipboard, DIB parsing, `ShowInFolder`).
- Singletons: repositories and services.
- `SharedBitmap` — hand-rolled atomic refcount wrapper around `SKBitmap` (`Volatile.Read` +
  `Interlocked.CompareExchange` CAS loop) used to share bitmaps between UI thread and Skia
  composition/capture. Non-standard for Avalonia/Skia; manual acquire/release discipline at ~10
  call sites.
- `SharedBitmap` / `EpubBlockRenderer` — the `EpubBlockRenderer` view helper also keeps a 48 MB LRU
  image bitmap cache with `LinkedList` ordering.

### 5.4 View layer with real logic
`Views/EpubReaderView.axaml.cs` (2,470), `Views/ReaderView.axaml.cs` (1,695),
`Views/MainWindow.axaml.cs` (1,558), `Views/LibraryView.axaml.cs` (1,308),
`Views/ExplorerView.axaml.cs` (1,035) each host substantial logic: OCR overlay geometry, guided-panel
drag/resize, thumbnails resize, scrub, context menus, dialog focus management, dynamic view creation,
drag & drop, etc. Dialog-like UI (Settings/Help/Export/BatchExport/ComicEffectsPanel) is implemented
as `IsVisible` UserControls stacked inside `MainWindow` — not real modal windows — with
FindDescendant/FindByName + focus routing in code-behind.

### 5.5 Single-instance and IPC
`SingleInstanceService`: named mutex (`Local\LupasReader_SingleInstance_{SHA256(user)}`) + named
pipe IPC. Primary instance listens via `ListenLoopAsync`; incoming paths are validated
(`ComicSourceHelpers.IsSupportedComicFile` or `Directory.Exists`) and opened via
`vm.OpenComicAsync(path, openInNewTabIfReading: true)`. Non-primary exits and forwards the file arg
with retry.

### 5.6 Local state & singleton services
`ObservableCollection<TabViewModel>` drives the tab strip (`ItemsControl` + `DataTemplate`).
`TabViewModel` is the pending-state holder (`PendingPath`, lazy-materialized
`ReaderViewModel`/`EpubReaderViewModel`/`ExplorerViewModel`). `MainWindowViewModel` owns the tab
lifecycle, session save loop (debounced, `SessionRepository`), dialogs and library/import logic.

## 6. Data layer (SQLite)

`AppDatabase` (328 lines) — a `IDisposable` wrapper over Microsoft.Data.Sqlite. Database at
`%AppData%/LupasReader/lupas_reader.db` (overridable via ctor), WAL mode, `busy_timeout=5000`.
`CreateConnection()` returns a pooled connection per call. All repositories are synchronous — no
`Task` surfaces.

**Tables** (11): `Settings` (Key/Value TEXT), `Library` (FilePath PK, CurrentPage, TotalPages,
CoverBlob, ImageSettingsJson, EbookSettingsJson, MetadataJson, IsFavorite, ReadingState, CollectionId,
LastOpenedUtc), `LibraryCollections` (Id PK, Name COLLATE NOCASE, ParentCollectionId, CustomCoverBlob, …),
`LibraryTags`, `LibraryItemTags` (composite PK), `SessionTabs`, `ThumbnailCache` (FilePath+PageIndex),
`EbookBookmarks`, `ComicBookmarks`, `EffectPresets` (Name UNIQUE COLLATE NOCASE, SettingsJson),
`EbookHighlights` (+EndBlockIndex), `ExplorerCovers` (FilePath PK, FolderPath, …), `ExplorerBookmarks` (FolderPath UNIQUE),
`Shortcuts` (ActionId+Slot composite PK).

**Migrations** — ad-hoc string-based idempotent DDL (`EnsureColumnExists`,
`MigrateLibraryCollectionsIfNeeded` — table rebuild under `Serializable` IMMEDIATE tx,
`EnsurePathIndexes` — Windows-only NOCASE indexes). **No `user_version` pragmas or schema-version
guard** — migrations are entangled with app code.

**Consistency patterns**: canonical-path resolution (`ResolveCanonicalLibraryPath`) before writes;
key writes in `Serializable, deferred: false` (immediate) transactions (DAT-07); `PathCollation` =
`COLLATE NOCASE` on Windows only, intersected into `PathWhereClause` by string interpolation.

**Repositories**:
- `LibraryRepository` (959) — heavy SQL: aggregates, tags, collections, covers, progress. Async-free,
  `foreach` rows; `Directory.Exists` per entry deferred to after close.
- `SettingsRepository` (368) — flat Settings store; ~90 manually-maintained `(key, value)` entries
  mirrored by hand into the SaveAll array (drift risk).
- `EbookAnnotationRepository`, `ThumbnailCacheRepository`, `ExplorerRepository`, `SessionRepository`,
  `ShortcutRepository`, `EffectPresetRepository` — same sync pattern; delete-all + re-insert session save.
- `ThumbnailCacheRepository.PurgeOrphansNotInLibrary` — orphan thumbnail cleanup.

## 7. Services inventory

### 7.1 Sources (`Services/Sources/`, 13 files)
- `IComicSource` (19) — public contract: `FilePath`, `Pages`, `Chapters`, `Metadata`, `IsSolidStream`,
  `GetPageBytesAsync`, `DecodePageAsync`, `GetPageInfoAsync`.
- `ComicSourceFactory` (131) — static, magic-byte detection (ZIP/RAR v4/v5/7z/PDF/POSIX ustar/legacy
  GNU tar with full checksum) + extension fallback; oversized-file guard.
- `ZipComicSource` (163) — low-level O(1) ZIP reader (no extraction), `_pageEntries` array.
- `SharpCompressComicSource` (501) — unified base for RAR/7z/TAR. **Solid-stream support**: on
  construction, archive disposed, background sequential reader caches pages (256 MB cap, FIFO),
  waiter TCS pattern; `ExtractEvictedSolidPageAsync` re-opens and scans O(n) per evicted page.
- Small subclasses: `RarComicSource`, `SevenZipComicSource` (re-opens archive for scope),
  `TarComicSource` (format detected by contents), `ZipComicSource`.
- `FolderComicSource` (98), `EpubComicSource` (64 — adapts `EpubBook` as comic source),
  `ClipboardComicSource` (43 — ephemeral 1-page source), `PdfComicSource` (168 — PDFtoImage render).
- `ComicSourceHelpers` (221) — bounded reads, `IsImageFile`, `IsSupportedComicFile`,
  `NormalizeRelativePath`, `BuildChapters`, natural-sort.
- `NaturalSortComparer` — numeric-aware, deliberately non-standard semantics (see bugs).

### 7.2 Ocr (`Services/Ocr/`, 6 files)
- `IOcrService` (27) — contract: `IsSupported`, `GetAvailableLanguages`, `RecognizeAsync`.
  `OcrServiceFactory` → `HybridOcrService`.
- `HybridOcrService` (76) — coordinator; Windows WinRT + ONNX; `ActiveEngine` = plain string
  (no sync — benign race, see bugs).
- `OnnxOcrService` (880) — `RefCountedSession<T>`, `OnnxSessionPool<T>` (shared detector + up to 2
  recognizers), session pool with validate-on-publish; `OcrModelCatalog` (178) + discovery (211) —
  sha-256 pinned catalogs; `OcrTextPostProcessor` (353) — structural cleanup of OCR output.
- `WindowsOcrService` (~850 lines) — raw WinRT interop via `[DllImport]` + vtable slot poking;
  COM apartment discipline; 32-bit-unsafe raw pointer paths.

### 7.3 Translation (`Services/Translation/`, 4 files)
- `ITranslationService` (36) — contract: `TranslateAsync`, `UnloadCurrentModel/Async`.
- `OnnxTranslationService` (939) — direct (Opus-MT) + bridge-pair translation; 320-char segments;
  480-token hard cap; `SentencePieceUnigramTokenizer` (224) as fallback tokenizer; 256-entry LRU;
  ORT session creation (encoder+decoder) with leak-safe fallback.
- `TranslationModelCatalog` (387) — sha-256 pinned catalog (Opus-MT + NLLB-200).
- `TranslationModelDiscovery` (172) — walks exe + AppData; English-bridge descriptor matching.

### 7.4 Epub / audio (`Services/Epub/`, 14 files)
- `TtsService` (1098) — facade: Windows SAPI (in STA worker) + sherpa TTS (OpenAL); factory +
  `CompositeTtsService`; WAV synthesis to file; `_voice` SAPI COM object in STA worker.
- `SherpaTtsService` (805) — sherpa-onnx + OpenAL; `SherpaModelLeasePool` (ref-counted model cache);
  sentence split + progress events; blocking waits inside `Task.Run` pipelines.
- `OpenAlAudioPlayer` (517) — AL soft device management; `EnqueuePcm16` bounded queue.
- `AudioExportService` (871) — ffmpeg-based audio export (Windows STA thread / non-Windows Task.Run);
  ffmpeg download + sha-256 verification + PE validation.
- `EpubBook` (888) — EPUB 2/3 reader (OPF/manifest/spine/nav/title); `IsComicLike` detection;
  bounded resources.
- `EpubHtmlParser` (1095) — HTML → content blocks; recursive extractor (no depth cap).
- `EpubCssParser` (989) — inline style → block style; selector cascade, contrast guard.
- `EpubHyphenator` (303) — simple syllable-based hyphenator (es/ca/fr/it/pt/en).
- `Fb2Parser` (610) — FB2/.fb2.zip with 50 MB limit.
- `MarkdownBookParser` (660) — GFM subset; images bounded; SEC-04 path-traversal protection.
- `TextBookParser` (138) — plain-text; `ChapterHeadingRegex`.
- `EpubCoverRenderer` (195) — cover JPEG (540×720) via Skia.
- `EpubFontService` (129) — system/portable fonts (`fonts/` dir).
- `StarDictService` (676) — .ifo/.idx/.dict[.gz|.dz] reader; .dz zip-range support.
- `PiperVoiceCatalog`/`PiperVoiceDiscovery` (173/493) — 23-voice catalog; file-integrity validation;
  `.prepared/` copies (never mutate source files).

### 7.5 Export services (root)
`CbzExportService` (184), `EpubExportService` (347), `PdfExportService` (320) — duplicated ~95-line
processing pipelines; `AudioExportService` (above, 871). All share `ImageProcessingService.ProcessForExport`
+ tmp-file + atomic move; no central export pipeline helper.

### 7.6 Infra/support (root)
- `LogService` (235) — bounded channel (4096) with DropOldest; single reader; flush with stale
  sequence guard; `crash-*.log` on shutdown.
- `PageCacheManager` (340) — `SharedBitmap`-backed page cache with `SemaphoreSlim` gate; 250 ms
  precache window (not true LRU).
- `ComicInfoParser` (113) — XML parse, `DtdProcessing.Prohibit`, 1 MB cap.
- `ComicPanelDetectorService` (854) — raster pipeline: grayscale → adaptive mask → flood-fill gutters
  → components → projection-valley splits → reading-order sort; pure, no I/O.
- `ImageProcessingService` (551) — color filters, auto-levels (histogram clip), auto-crop, cover JPEG,
  thumbnails, export chain (validate → decode → filter → encode).
- `LibraryBackupService` (711) — JSON backup with atomic write; `MaxBackupFileBytes` 64 MB;
  parameterized SQL on import.
- `PluginDownloadService` (768) — HTTPS redirects (SEC-05), sha-256 verification, path-traversal
  (SEC-04), file extraction.
- `ShortcutService` (442) — keybindings + conflict/swap logic.
- `PlatformService` (748) — OS integration (foreground, show-in-folder, clipboard DIB, drag&drop).
- `SingleInstanceService` (231) — mutex + IPC + listen loop.
- `LocalizationService` (118) — JSON locales with disk fallback; `en` → `es` fallback chain;
  strips HTML tags on lookup.
- `FileAssociationService` (118) — registry-based; `IsInvalidHostExecutable` rejects dotnet host.
- `HiddenControlFocusGuard` (52) — restores focus when floating controls hide.
- `ExplorerCoverService` (122) — folder-cover extraction.
- `PageCacheManager`, `ComicInfoParser`, `LogService`, `ShortcutService` — see above.

## 8. Comic reader pipeline

1. User opens a path → `ComicSourceHelpers.IsSupportedComicFile` / `ComicSourceFactory.Open`.
2. Comics render through `ComicCanvasControl` (layout, clamp, double-page offset, rotation, guides,
   magnifier, OCR overlay) and `WebtoonPageControl` (single-page scroll). Filters apply via
   `CreateFilteredPaintScope` (14-param filter stack: gamma/brightness/contrast/saturation/black/
   exposure/grayscale/warm/invert/sharp/temp).
3. `ComicPanelDetectorService` detects regions for guided view; `ComicEffectsViewModel` owns effect
   presets; `ImageProcessingService` for level/crop; `PageCacheManager` + `ThumbnailCacheRepository`
   (SQLite) for thumbnails.
4. OCR: selection → original-res capture → `HybridOcrService.RecognizeAsync` (Windows/ONNX) →
   post-process (`OcrTextPostProcessor`) → display/copy/TTS/translate.
5. Effects: `ComicEffectsViewModel` handles presets/auto-levels/auto-crop; settings are persisted.
6. Export: `CbzExportService` builds `.cbz` via `ImageProcessingService.ProcessForExport` + tmp file
   + atomic move (multi-threaded, progress + cancel via `CancellationTokenSource`).
7. `ReaderViewModel.cs` (3,910 lines) is the orchestrator: navigation, pagination, thumbnails,
   chapters, webtoon state, bookmarks, guided view, OCR state machine, translation pipeline, TTS,
   settings debounce queues.

## 9. eBook reader pipeline

1. `EpubBook.Open` / `Fb2Parser.Open` / `MarkdownBookParser.Parse` / `TextBookParser.Parse` →
   `EpubBook` (OPF/manifest/spine/nav parsed; comic-like EPUBs redirect to the comic reader).
2. `EpubHtmlParser` → content blocks (recursive extractor, **no depth cap** — see bugs),
   `EpubCssParser` → block styles → `EpubBlockRenderer` (view helper, 1,079 lines) → Avalonia tree.
3. `JustifiedParagraphControl` renders paginated mode (hand-rolled text layout, hyphenation,
   selection, highlights, TOC tree, search, TTS progress bands).
4. `EpubReaderViewModel` (split across 5 files) — options, annotations, search, TTS; same DI-from-view
   pattern via `(Application.Current as App)?.Services?.GetService<ITranslationService>()`.
5. Extras: TOC (`nav.xhtml`/`toc.ncx`) with `#fragment` anchors, spread/paginated mode, themes
   (Dark/Light/Sepia/Custom), fonts (system + portable `fonts/`), StarDict dictionary, TTS
   (Windows SAPI + Piper/sherpa offline), audio export via ffmpeg.

## 10. AI features

- **OCR** — Windows WinRT (`WindowsOcrService`) or ONNX (`OnnxOcrService` + `OnnxSessionPool`, 2
  recognizer cache, sha-256 pinned catalogs); `HybridOcrService` dispatcher; post-processing;
  TTS/translation on top.
- **Translation** — `OnnxTranslationService`: direct (Opus-MT pairs) + bridge (English middle
  language); NLLB-200 support; 480-token hard cap per segment, 320-char segment split; 256-entry LRU;
  encoder SHA-256 pinned; SentencePiece Unigram fallback tokenizer (silently — see bugs).
- **TTS** — `TtsService` factory: `WindowsTtsService` (SAPI in STA worker, 3 s timeout on
  `InvokeOnWorker`) + `SherpaTtsService` (sherpa-onnx + OpenAL, ref-counted model pool, blocking
  waits inside `Task.Run`); `CompositeTtsService` routes by `sherpa:` voice prefix; 20+ built-in
  voice catalog entries; WAV export via `AudioExportService` (ffmpeg + sha-256 verification).
- **StarDict** — `.ifo` + `.idx/.idx.gz` + `.dict/.dict.dz` + `.syn`; in-memory parsed entries;
  path-traversal safe.
- **Guided view** — panel detection → smooth zoom + TTS reading (`ReaderViewModel` +
  `ComicPanelDetectorService` + `ITtsService`).

## 11. Exports

| Service | Formats | Engine |
|---|---|---|
| `CbzExportService` (184) | CBZ | SharpCompress; multi-threaded (`SemaphoreSlim`), tmp file + atomic move |
| `EpubExportService` (347) | EPUB | HTML/CSS/images; tmp file + atomic move |
| `PdfExportService` (320) | PDF | SkiaSharp page render → PDF |
| `AudioExportService` (871) | MP3 / WAV | ffmpeg (embedded on Windows, downloaded otherwise) + sha-256 verification |

All share `ImageProcessingService.ProcessForExport` + tmp-file + atomic move pattern; duplication
is deliberate (~95 lines each).

## 12. Localization, theming, shell

- **Locales** — 6 (es, en, it, fr, pt, ca), all with identical 786-key coverage; flat JSON;
  `LocalizationService` with `en` fallback → `es` base; HTML-stripping on lookup; hot-swappable
  at runtime (`ApplyTheme`/`CurrentLanguage` events).
- **Theming** — `App.axaml` theme dictionaries (Dark/Light) for `BgPrimary`/`Accent`/`Text`/`Border`
  brushes; `AppStyles.axaml` (global class styles; no spacing/typography tokens; hardcoded hex).
- **Shell** — custom title bar, drag & drop, CLI args, `--reset`, single instance, crash reports,
  session persistence (debounced write), hot-swappable language.

## 13. Testing & build

- `tests/LupasReader.Tests` (102 .cs) — unit tests, internals via `InternalsVisibleTo`.
- `tests/LupasReader.HeadlessTests` (18 .cs) — headless UI tests.
- No test suite ships in the repo as a separate folder outside `src/`; tests reference the app
  assembly only.
- Build: `dotnet build` (no build was run for this analysis). Publish handled via csproj
  `RemoveCreatedumpFromPublish` target (Windows-specific cleanup).
- `Assets/Tools/ffmpeg.exe` (~110 MB) is embedded as an `EmbeddedResource` and only conditionally
  embedded when present.

## 14. Known technical constraints

1. **Singleton-only DI + god classes** — `ReaderViewModel` at 3,910 lines and
   `ExplorerViewModel` at 2,866 lines carry OCR/TTS/translation/panel-detection/effects/watcher
   logic in one class each.
2. **No schema-version guard** — ad-hoc idempotent migrations only (no `user_version`); the DB
   cannot detect its own schema version.
3. **All repositories synchronous** — SQLite access happens on the UI thread for the main VMs; no
   off-loading of library writes.
4. **~110 MB embedded ffmpeg** — bloats the bundle; only needed on Windows.
5. **No tests for some flows** — guided view, panel detection and webtoon layout lack dedicated
   test coverage visible from the repo.
6. **String-typed command parameters** + flat key/value `SettingsRepository` — drift risk.
7. **No true LRU** — `PageCacheManager` evicts oldest-first, not least-recently-used.
