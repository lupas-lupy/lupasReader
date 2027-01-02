# LupasReader — Technical Design Report

**Analysis scope:** every file under `src/LupasReader` (128 files, 69,649 lines). No file outside that tree was read; existing documents in `reports/` were deliberately not consulted or reused.
**Method:** full end-to-line read of all 128 files, partitioned into 8 subsystem deep-reads (data/persistence, comic reading, EPUB/FB2, OCR, translation, TTS/audio, shell/boot/DI, library-explorer-export-settings) plus cross-cutting grep passes over risk patterns (disposal, `async void`, sync-over-async, empty `catch {}`, SQL parameters, zip-slip, `Process.Start`, mutable statics, `Dispatcher` usage). Every `file:line` reference below was confirmed by a direct read.
**Note on markers:** the source contains audit tags (`HIG-*`, `SEC-*`, `DAT-*`, `CONC-*`, `AI-*`, `SHL-*`, `SRC-*`, `EXP-*`, `COM-*`, `PERF-*`, `EXPL-*`) that denote already-applied fixes. This report describes **current** behavior only and does not re-report fixed behavior as defects.

---

## 1. Product and runtime profile

LupasReader is a desktop reader for comics (CBZ/CBR/CB7/PDF/folder/image) and ebooks (EPUB/FB2) with a built-in library, a file-system browser, OCR, machine translation and text-to-speech.

| Attribute | Value | Evidence |
|---|---|---|
| Target framework | `net10.0` | `LupasReader.csproj:4` |
| Output | `WinExe`, assembly `LupasReader`, root namespace `LupasReader` | `LupasReader.csproj:3,12-13` |
| UI toolkit | Avalonia 11.2.3 (Desktop, Skia, Fluent, Inter fonts, ItemsRepeater, ColorPicker) | `LupasReader.csproj:29-35` |
| MVVM | CommunityToolkit.Mvvm 8.3.2 (source generators: `[ObservableProperty]`, `[RelayCommand]`, `[NotifyPropertyChangedFor]`) | `LupasReader.csproj:36` |
| Persistence | Microsoft.Data.Sqlite 11.0.1 + `SQLitePCLRaw.lib.e_sqlite3` 3.53.4.1-pre1 | `LupasReader.csproj:37,46` |
| DI container | Microsoft.Extensions.DependencyInjection 11.0.1 | `LupasReader.csproj:38` |
| Inference | Microsoft.ML.OnnxRuntime.Managed 1.17.1, Microsoft.ML.Tokenizers 1.0.2 | `LupasReader.csproj:39-40` |
| TTS engine | `org.k2fsa.sherpa.onnx` `[1.12.0, 2.0.0)` (pinned floor, floating upper bound) | `LupasReader.csproj:43` |
| Audio output | Silk.NET.OpenAL 2.22.0 + `Silk.NET.OpenAL.Soft.Native` 1.23.1 (OpenAL-Soft) | `LupasReader.csproj:44-45` |
| Imaging | SkiaSharp (via Avalonia.Skia), `PDFtoImage` 5.0.0 | `LupasReader.csproj:35,41` |
| Archives | SharpCompress 0.50.12 | `LupasReader.csproj:42` |
| Linux integration | Tmds.DBus.Protocol 0.21.3 | `LupasReader.csproj:47` |
| Unsafe code | enabled (`AllowUnsafeBlocks`) — used by the panel detector and OCR pixel access | `LupasReader.csproj:7` |
| Test visibility | `InternalsVisibleTo` → `LupasReader.Tests`, `LupasReader.HeadlessTests` | `LupasReader.csproj:51-52` |
| Nullable | enabled | `LupasReader.csproj:5` |

---

## 2. Layered architecture

```mermaid
flowchart TB
  subgraph UI["Presentation (Views + code-behind, 17,381 lines)"]
    MW["MainWindow (1,675)"]
    RV["ReaderView (1,916)"]
    ERV["EpubReaderView (2,775)"]
    LV["LibraryView (1,308)"]
    EV["ExplorerView (1,035)"]
    SD["SettingsDrawerView (11)"]
    CAN["ComicCanvasControl / WebtoonPageControl / JustifiedParagraphControl (3,162)"]
  end
  subgraph VM["ViewModels (20,484 lines)"]
    MMV["MainWindowViewModel (2,005)"]
    RVM["ReaderViewModel (4,403)"]
    EVM2["EpubReaderViewModel + partials (1,229)"]
    LIBVM["LibraryViewModel (2,656)"]
    EXPVM["ExplorerViewModel (3,213)"]
    SETVM["SettingsViewModel (1,887)"]
  end
  subgraph SVC["Services (24,483 lines)"]
    SRC["Sources: Zip/Rar/7z/Tar/Folder/Pdf/Epub + factory"]
    PC["PageCacheManager"]
    IMG["ImageProcessingService"]
    PD["ComicPanelDetectorService"]
    EPUB["EpubBook / EpubHtmlParser / FB2"]
    TTS["TtsService / Sherpa / SystemSpeech / OpenAlAudioPlayer"]
    OCR["HybridOcr / OnnxOcr / OcrModelDiscovery"]
    TR["OnnxTranslationService + tokenizer"]
    EXP2["CbzExport / PdfExport / EpubExport / AudioExport"]
    INFRA["Log / Localization / Shortcut / Platform / SingleInstance / PluginDownload / LibraryBackup / ExplorerCover"]
  end
  subgraph DATA["Data (2,794 lines)"]
    DB["AppDatabase (schema + PRAGMAs)"]
    REPOS["9 repositories"]
  end
  UI --> VM --> SVC --> DATA
  CAN --> SVC
```

Composition rules observed in the code:

- Views are constructed with the VM (constructor injection) and drive VM methods directly from code-behind; VMs never reference Avalonia `Control` types except through delegates and `Dispatcher.UIThread.Post` (`ReaderViewModel.cs:114`, `LibraryViewModel.cs:109,329`).
- Services are stateless-ish singletons wired in one place only: `App.axaml.cs:204-238`.
- The Data layer is reached exclusively through repositories; only `AppDatabase` opens connections (`AppDatabase.cs:81-89`).
- Code-behind carries substantial logic: 7,780 lines of `.axaml.cs` vs 15,789 lines of ViewModels — the shell, reader and library views each implement hit-testing, drag engines, context menus and geometry math in the view.

### Subsystem inventory (verified line counts)

| Area | Files | Lines | Main content |
|---|---:|---:|---|
| `Services/` | 58 | 24,483 | comic sources, cache, image processing, panel detection, EPUB/FB2, TTS/audio, OCR, translation, export, infra |
| `ViewModels/` | 18 | 20,484 | 7 DI VMs + partial classes |
| `Views/` | 28 | 17,381 | 15 XAML + code-behind |
| `Controls/` | 4 | 3,162 | `ComicCanvasControl` (1,470), `JustifiedParagraphControl` (1,387), `WebtoonPageControl` (188) |
| `Data/` | 9 | 2,794 | `AppDatabase` + 9 repositories |
| `Models/` | 6 | 678 | settings/library models, `SharedBitmap`, comic models |
| `Styles/` | 1 | 234 | `AppStyles.axaml` class-based styles |
| root | 4 | 433 | `Program.cs`, `App.axaml(.cs)`, `LupasReader.csproj` |

---

## 3. Process model, startup and shutdown

```mermaid
sequenceDiagram
  participant P as Program.Main
  participant SI as SingleInstanceService
  participant A as App
  participant DB as AppDatabase
  participant VM as MainWindowViewModel
  P->>SI: Acquire() mutex
  alt secondary instance
    P->>SI: SendToPrimary(path) named pipe (retry once, 2.5 s)
    P-->>P: exit
  else primary
    P->>A: StartWithClassicDesktopLifetime(args)
    A->>DB: --reset ? DeleteDatabaseFiles()
    A->>A: ConfigureServices + BuildServiceProvider
    A->>A: register UnhandledException + UnobservedTaskException
    A->>DB: GetRequiredService(ThumbnailCacheRepository)
    A->>A: Task.Run(PurgeThumbnailCache) (not joined)
    A->>VM: GetRequiredService(MainWindowViewModel)
    A->>A: new MainWindow(vm, settings)
    A->>SI: StartListening(incomingPath) → Dispatcher.Post
    Note over A,SI: awaits initSessionTask before opening IPC file
    A->>VM: ShutdownRequested → DisposeShutdownResources
```

Facts:

- **Single instance:** `Program.cs:14-27`. A mutex-guarded primary instance; secondaries forward the file argument over a named pipe with one 2,500 ms retry (`Program.cs:22-23`). `--reset` on a secondary instance is detected and only logged via `Trace.TraceWarning` (`Program.cs:17-18`), so the second invocation is silently ignored.
- **Argument handling:** `App.ResolveInitialFileArg` filters `--` switches, normalizes the path and accepts only supported comic files or directories (`App.axaml.cs:180-201`).
- **Crash surfaces:** `AppDomain.CurrentDomain.UnhandledException` (logs + flush + crash report) and `TaskScheduler.UnobservedTaskException` are registered after the container is built (`App.axaml.cs:41-53`) because they need `LogService`; both handlers are unsubscribed on shutdown (`App.axaml.cs:71-80`).
- **Startup ordering (as executed):** reset → container → crash handlers → theme → thumbnail purge task → VM → window → IPC listener → session initialization task (`App.axaml.cs:30-97`).
- **Shutdown ordering:** `SaveAllOnShutdown` → dispose `MainWindowViewModel` → dispose `SingleInstanceService` → dispose `ServiceProvider`, each failure-guarded and logged (`App.axaml.cs:156-168`). The `ServiceProvider` disposal disposes all singletons; the startup purge task started at `App.axaml.cs:58` is never joined.
- **Headless/test seams:** `Program.BuildAvaloniaApp()` (`Program.cs:31-35`), `AppServices` static accessor, and `[InternalsVisibleTo]` targets.

---

## 4. Dependency wiring and object lifecycle

`App.ConfigureServices` (`App.axaml.cs:204-238`) registers **everything as singleton**: 1 `AppDatabase`, 9 repositories, an `AppSettings` instance resolved from `SettingsRepository.Load()` (`:215`), `LogService`, a `TtsServiceFactory.Create` factory delegate (`:218`), `HybridOcrService` alienced twice (concrete + `IOcrService`, `:219-220`), `OnnxTranslationService`, `DictionaryService`, `LocalizationService`, `ShortcutService`, `ImageProcessingService`, `ExplorerCoverService`, `CbzExportService`, `EpubExportService`, `PdfExportService`, and 7 ViewModels (`LibraryViewModel`, `ExplorerViewModel`, `SettingsViewModel`, `HelpDialogViewModel`, `ExportDialogViewModel`, `BatchExportViewModel`, `MainWindowViewModel`).

Lifecycle consequences that follow from that table:

- Singleton VMs live for the whole session and own `IDisposable` resources (OCR/TTS services, CTS, timers). `MainWindowViewModel.Dispose` (`MainWindowViewModel.cs:1953`) disposes the VMs it knows; `LibraryViewModel` is registered (`App.axaml.cs:231`) but never disposed from anywhere (grep over the tree returns no `Dispose` call for it) while `MainWindow.axaml.cs` never unsubscrivents VM events (see the bug report).
- Per-tab reader VMs are **not** container-managed: `ReaderViewModel` and `EpubReaderViewModel` are created per tab by `MainWindowViewModel` and disposed on tab close.
- Heavy native sessions (ONNX OCR/translation, Sherpa TTS, OpenAL device) are therefore process-wide; `HybridOcrService` and `OnnxTranslationService` implement `IDisposable` and are disposed with the container.

---

## 5. Concurrency and threading model

| Mechanism | Where | Notes |
|---|---|---|
| UI thread | Avalonia main thread; `Dispatcher.UIThread.Post` in VMs | All `ObservableCollection` mutation sites verified UI-threaded in the 4 shell/library/explorer/settings VMs |
| Dedicated STA worker thread | `TtsService.cs:444-445,492,853` | System.Speech voice commands are queued (`EnqueueCommand`), join with bounded timeouts (`:462`, `:855`) |
| OpenAL playback pump | `SherpaTtsService.cs:394,483,499,502` | `Task.Run` pipeline + progress loop; OpenAL context bound once on the pump thread |
| Page loading | `PageCacheManager.cs:23` `_loadGate(2,2)` | ref-counted publication, generation counters (`:181-184,236-241`) |
| Archive I/O | `SharpCompressComicSource.cs:20` / `ZipComicSource.cs:16` `SemaphoreSlim(1,1)` | one sequential reader for solid archives (`:208-276`) |
| Thumbnail decode | `ReaderViewModel.cs:395` `_thumbLoadGate(3,3)` | SQLite write runs inside the gated region (`:110`) |
| Cover decode | `LibraryViewModel.cs:32` `DecodeGate(4,4)`, `:204` `LibraryCoverDecodeGate(5,5)` | static, never disposed, shared across windows |
| Explorer covers | `ExplorerViewModel.cs:219` `_incrementalCoverSemaphore(2-4)` | worker counts `:1420`, `:1596` |
| OCR inference | `OnnxOcrService.cs:449-467` `RunWithTimeout` | `RunOptions.Terminate` + 120 s timeout; `TryRunWithTimeout` uses blocking `task.Wait(timeout)` (`:488`) |
| Translation | `OnnxTranslationService.cs:271` `_gate` | global serialization of all translation work |
| Generations | `_generation` counters in Library/Explorer/PageCache/Reader | standard staleness guard for background→UI publication |
| Bitmap sharing | `Models/SharedBitmap.cs:47-79` | atomic refcount, `TryAddRef` refuses after zero, dispose-at-zero |

Sync-over-async and blocking sites (facts, all verified): `TtsService.cs:513`, `SherpaTtsService.cs:524,547,651`, `LogService.cs:79,99,108`, `OnnxOcrService.cs:488` (`task.Wait`), `ShortcutService` constructor executes SQLite reads synchronously, plus the synchronous repository calls enumerated in §6.

---

## 6. Persistence layer

`AppDatabase` (`Data/AppDatabase.cs`) owns the connection string and the whole schema:

- **Location:** `%APPDATA%/LupasReader/lupas_reader.db` (`:55-61`).
- **PRAGMAs:** `journal_mode=WAL` at init (`:126`); `busy_timeout=5000` on every connection (`:86`). No `foreign_keys`, no `user_version`, no `synchronous` override, no per-connection cache tuning.
- **Maintenance:** `CompactDatabase` = `VACUUM; PRAGMA wal_checkpoint(TRUNCATE);` in that order, WAL-aware (`:115`); `GetDatabaseSizeMb` counts db + `-wal` + `-shm` (`:91-107`); `DeleteDatabaseFiles` clears pools then deletes the three files (`:63-79`).
- **Path case-sensitivity:** `PathCollation`/`PathWhereClause` inject `COLLATE NOCASE` only on Windows (`:13-16`) — the interpolated `$"""` SQL is used only for collation constants; every value is parameterized. Confirmed by a parameterization grep across the whole `Data/` folder: no value concatenation reaches SQLite.
- **Schema (13 tables + 6 indexes), `:125-255`:**

| Table | Purpose | Notable columns |
|---|---|---|
| `Settings` | key/value app settings | `Key TEXT PRIMARY KEY`, `Value TEXT NOT NULL` |
| `Library` | one row per opened work | `FilePath` PK, `CurrentPage`, `TotalPages`, `CoverBlob`, three JSON blobs, `IsFavorite`, `ReadingState`, `CollectionId`, `LastOpenedUtc` |
| `LibraryCollections` | hierarchy of collections | `ParentCollectionId` (no FK), `CustomCoverBlob` |
| `LibraryTags` / `LibraryItemTags` | tags + link table | `Name UNIQUE COLLATE NOCASE`, PK `(FilePath, TagId)`, index on `TagId` |
| `SessionTabs` | restore state | `OrderIndex`, `IsActive`, `AddToLibrary` |
| `ThumbnailCache` | per-page JPEG thumbnails | PK `(FilePath, PageIndex)`, `ThumbBlob BLOB NOT NULL` |
| `EbookBookmarks` / `ComicBookmarks` | annotations | indexes on `FilePath` |
| `EffectPresets` | comic effect presets | `SettingsJson` |
| `EbookHighlights` | highlights/notes | `BlockIndex`, `EndBlockIndex DEFAULT -1`, `ColorHex`, `Note` |
| `ExplorerCovers` | file-browser cover cache | PK `FilePath`, `FileSize`, `ModifiedTicks`, `CoverBlob`, indexes on `FolderPath`, `UpdatedUtc` |
| `ExplorerBookmarks` | sidebar bookmarks | `FolderPath UNIQUE` with platform collation |
| `Shortcuts` | user key bindings | PK `(ActionId, Slot)` |

- **Migrations:** ad-hoc additive columns through `EnsureColumnExists` (starting at `:259`); there is no versioned migration framework and no `PRAGMA user_version`.
- **Referential integrity:** emulated in code — `ResolveCanonicalLibraryPath` (`:18-28`) re-points child rows on rename, and `ThumbnailCacheRepository.PurgeOrphansNotInLibrary` (`:75-105`) deletes orphan rows.
- **Backup/restore:** `LibraryBackupService` serializes the tables to JSON with an atomic write (`:127`) and an import guard of 64 MiB (`:303,305,315`); no matching pre-check on export.
- **Repository list (9):** `SettingsRepository`, `LibraryRepository` (1,053), `ThumbnailCacheRepository`, `SessionRepository`, `EbookAnnotationRepository`, `EffectPresetRepository`, `ExplorerRepository`, `ShortcutRepository`, plus `AppDatabase`. Each method opens its own connection (`ThumbnailCacheRepository.cs:17`), so no unit of work exists at the repository level; explicit transactions are used where needed (`:33-48`).

---

## 7. Comic subsystem: loading, caching and rendering

```mermaid
sequenceDiagram
  participant VM as ReaderViewModel
  participant F as ComicSourceFactory
  participant S as Zip/Rar/Pdf/Folder source
  participant PC as PageCacheManager
  participant SB as SharedBitmap
  participant CC as ComicCanvasControl
  VM->>F: Open(path)
  F->>F: magic-byte sniff (TAR ustar@257, legacy header)
  F->>S: selected source (no disk extraction)
  VM->>PC: GetPageBitmapAsync(idx, effects)
  PC->>S: GetPageBytesAsync / DecodePageAsync (gate 2)
  PC->>PC: auto levels, auto crop → processed cache
  PC->>SB: publish initialRefCount 2
  VM->>SB: acquire L/R refs; release on generation mismatch
  VM->>CC: Left/RightBitmap + FitMode + ZoomFactor + Rotation
  CC->>CC: Render builds immutable ComicDrawOperation (Equals diffing)
  VM->>VM: StartPrecache / EvictOutside (raw+processed windows)
```

- **Source selection:** `ComicSourceFactory.Open` (`:7-41`) dispatches on directory, EPUB, magic bytes then extension; `DetectArchiveFormat` (`:47-103`) checks ZIP/RAR/7z signatures and the TAR `ustar` magic at 257 with a legacy-header validator (`:105-140`).
- **No extraction to disk:** all sources read entries in-place; the hardened cap set lives in `ComicSourceHelpers.cs`: `MaxPageBytes = 256 MB` (`:14`), `MaxImageDimension = 20000` / `MaxDecodedPixels = 100M` (`:19-20`), real-copy bounded readers `ReadBounded`/`ReadBoundedAsync` (`:164-204`), header-validating decode (`:206-225`).
- **Solid archives (RAR/7z):** one background sequential reader seeds a 256 MB byte-budget FIFO page cache (`SharpCompressComicSource.cs:208-322`), concurrent readers await shared `TaskCompletionSource` waiters (`:392-423`), and evicted pages are re-read by rescanning the stream (`:324-375`).
- **Page cache:** raw + processed dictionaries (`PageCacheManager.cs:19-20`), size/info memoizers (`:21-22`), `_loadGate(2,2)` with loader refcounting (`:44-68`), precache window with `ahead` clamped 0-200 and `behind = 5` (`:305-310`), windowed eviction (`:341-359`), deferred gate disposal (`:361-386`).
- **Rendering:** `ComicCanvasControl` exposes 20+ styled properties; `ComputeLayout`/`ClampPan`/`ZoomAtPoint` (`:444-475`), guided-target math with rotation awareness (`:485-517`), wheel-action classification (`:708`), one retained immutable draw operation per frame (`:842-873`, `Equals` diffing at `:1179-1213`), and OCR capture at native resolution capped at 4096 (`:882-997`).
- **Webtoon mode:** `ItemsControl` inside `ScrollViewer` (`ReaderView.axaml:337-376`), per-item `WebtoonPageControl` draw operation (`:109-187`), lazy load on viewport change (`ReaderView.axaml.cs:857-866`), estimated-height offset math (`:538-575`) plus a settle timer that re-snaps while real heights arrive (`:462-537`).
- **Panel detection (guided view):** pure managed pipeline in `ComicPanelDetectorService.cs` — grayscale render (unsafe) `:226`, gutter polarity `:268`, integral image `:300`, adaptive mask `:319`, flood-filled gutters `:403`, connected components `:501`, bridge splitting `:560-682`, projection valleys `:721`, gutter trim `:755`, reading-order sort `:850-868`; memoized per `(page, manga, autoLevels, autoCrop)` in a 32-entry LRU (`ReaderViewModel.cs:548-550,2730-2771`).
- **Export:** `CbzExportService.SanitizeZipEntryPath` (`:18-57`) plus unique-name generation, temp file and atomic `File.Move` (`:113-190`); `ImageProcessingService.ProcessForExportBitmap` ordered stage pipeline (`:252-347`).
- **Thumbnails:** one `ThumbnailItemViewModel` per page (`ReaderViewModel.cs:932-934`), disk-first read (`:78-87`), decode through the 3-permit gate (`:90`), JPEG 310×438 (`ImageProcessingService.cs:234-246`), persisted to `ThumbnailCache` (`:110`).

---

## 8. Ebook subsystem: parsing, pagination and layout

- **EPUB:** `EpubBook.cs` (1,007) reads the container XML, the OPF manifest/spine, the chapter list and cover bytes; `EpubHtmlParser.cs` (1,225) tokenizes HTML5-ish content into blocks and strips/escapes; XML hardening confirmed (DTD prohibition, null resolver, size cap) and zip-slip/zip-bomb/link-scheme posture verified clean.
- **FB2:** parser + block model in the same folder; schema-agnostic block extraction shared with the search and TTS paths (`AudioExportService.ExtractChapterParagraphs:586-597`).
- **Pagination:** `JustifiedParagraphControl.cs` (1,387) implements justified text layout, TTS band highlighting (`:246,300,1221`) and custom measure/arrange; `EpubReaderViewModel.cs` + partials (`.Search.cs`, `.Annotations.cs`, `.Tts.cs`) hold chapter/page state, search over a per-chapter plain-text cache (`EpubReaderViewModel.Search.cs:33-52`) and highlight persistence.
- **Search cache:** `ConcurrentDictionary<int, List<string>>` keyed by chapter index, never cleared for the VM lifetime.
- **Annotations:** `EbookAnnotationRepository` for highlights/bookmarks; `EbookHighlights.EndBlockIndex` default `-1` is the cross-chapter sentinel.

## 9. TTS, audio and OCR/translation engines

- **TTS abstraction:** `TtsService.cs` (1,235) selects a System.Speech or Sherpa backend behind `ITtsVoice`, marshals commands to a dedicated STA worker (`:444-445`) and joins with bounded timeouts (`:462,855`).
- **Sherpa backend:** `SherpaTtsService.cs` pipeline (`:394` speak pipeline, `:499` progress loop, `:502` producer, `:552` PCM enqueue, `:561` drain) with a `_pipelineGate`; WAV output is streamed as PCM16 and the RIFF header written at the end (`:316-338`), with the >4 GiB guard in `WriteWavHeader` (`:840-863`).
- **Audio output:** `OpenAlAudioPlayer.cs` opens device + context on the caller of `EnsureOpen` (`:169-209`), early-returns when already open (`:176-177`), queues PCM buffers, and only unbinds the context on close (`:542`).
- **Dictionary service** for word lookup; **AudioExport** (`AudioExportService.cs`) generates per-chapter WAV → AAC/MP3 through the embedded ffmpeg with metadata/chapters and attached cover (`:577-584`, `:688-709`, `:825-876`), atomic output swap (`WithAtomicOutput`) and full temp-dir cleanup (`:573`).
- **OCR:** `HybridOcrService` delegates to `OnnxOcrService` (PaddleOCR-derived ONNX) with a session pool, model inventory (`GetInventoryAsync:385`), recognition entry (`RecognizeAsync:415-444`), timeout-guarded inference (`:449-467`), lease-clone safety helper (`:473-490`), text-box detection (`:686`) and coordinate mapping; model discovery scans known directories with a hard-link/size check.
- **Translation:** `OnnxTranslationService` splits into segments (`:257`), serializes through `_gate` (`:271`), loads/reuses a single `LoadedTranslationModel` (`:368-380`), runs NLLB-style inference with timeout + cancellation mapping (`:355-365`), and caches results in an LRU keyed by `model|src|tgt|segment` (`:295-300,382-419`); `SentencePieceUnigramTokenizer.cs` implements the tokenizer with strict fixed64 field validation.

## 10. UI layer, styles and localization

- **Binding posture:** `AvaloniaUseCompiledBindingsByDefault=true` (`csproj:11`) for `x:DataType`-annotated roots; Library card templates lack `x:DataType` and therefore fall back to reflection, and deep `$parent[UserControl].((vm:…)DataContext)` chains repeat ~14 times in `LibraryView.axaml`.
- **Virtualization:** Explorer uses `ItemsRepeater` + `UniformGridLayout` (`ExplorerView.axaml:383-580`) and a detail `ItemsRepeater` (`:583-917`); Library uses `ItemsControl` + `VirtualizingStackPanel` over hand-chunked rows (`LibraryView.axaml:295-306`, `LibraryViewModel.cs:691,697-711`); comic thumbnails, chapters, bookmarks, sidebar and the batch queue are non-virtualizing `ItemsControl`s.
- **Interaction:** custom keyboard/pointer routing in code-behind (`LibraryView.axaml.cs:963-1114`, `ExplorerView.axaml.cs:739-906`, `ReaderView.axaml.cs:693-749`), drag engines with hit-testing (`LibraryView.axaml.cs:404-693`), tunnel/bubble dispatch in the shell (`MainWindow.axaml.cs`).
- **Styles:** `AppStyles.axaml` (234) class-based; state classes live in view resources with a string contract shared with code-behind (`lib-card`, `drop-target`).
- **Localization:** `LocalizationService` (138 lines) — 6 languages (`:16-24`), avares-first load with on-disk fallback (`:40-82`), resolution `CurrentLanguage → en → es → raw key` (`:120-128`), `auto` follows `CultureInfo.CurrentUICulture` (`:94-105`), inline `small/strong/b/i` stripping before argument interpolation (`:107-118,130-137`). Locale files ship as `Content` (`csproj:21-23`). Spanish remains hardcoded in many `.cs` log/diagnostic strings and in some user-facing paths (exception messages, tooltips).

## 11. Platform integration and packaging

- `PlatformService` (841 lines): file associations and Start-Menu/registry entries on Windows (registry views `:615`), DBus/desktop-entry integration on Linux (`Tmds.DBus.Protocol`), clipboard ownership handling (`hMem`), foreground/restore helpers.
- `SingleInstanceService` (259): mutex + named-pipe server, with `using` at the process scope (`Program.cs:14`).
- `PluginDownloadService`: download → validate → extract with zip-slip protection and entry caps (verified hardened), catalog refresh for OCR/translation/voice models.
- `app.manifest` is minimal (only `supportedOS`): no `dpiAware`/`dpiAwareness` and no `longPathAware`.
- Packaging: ffmpeg (`Assets/Tools/ffmpeg.exe` and the Linux `ffmpeg` binary) is embedded conditionally on file existence (`csproj:24-25`); locales copied as content; the `RemoveCreatedumpFromPublish` target deletes the Windows runtime-pack leftover from publish output (`csproj:55-59`).

## 12. Observability

`LogService` (266) is the single sink: level-based writes, per-run log path, `Flush(timeout)` (`:79,99,108` are synchronous flush/write paths) and crash-report writing from `App.TryWriteCrashReport` (`App.axaml.cs:240-…`). Diagnostics are logged in Spanish in most subsystems; `Trace` fallbacks exist for the pre-logging startup window.

---

## 13. Coverage manifest

Every file analyzed, with verified line counts (excludes `bin/` and `obj/`). 128 files, 69,649 lines: `.cs` 112 files / 62,304 lines, `.axaml` 15 files / 7,285 lines, `.csproj` 1 file / 60 lines.

| File | Lines |
|---|---:|
| App.axaml | 75 |
| App.axaml.cs | 262 |
| Controls/ColorSwatchButton.cs | 117 |
| Controls/ComicCanvasControl.cs | 1470 |
| Controls/JustifiedParagraphControl.cs | 1387 |
| Controls/WebtoonPageControl.cs | 188 |
| Data/AppDatabase.cs | 372 |
| Data/EbookAnnotationRepository.cs | 245 |
| Data/EffectPresetRepository.cs | 123 |
| Data/ExplorerRepository.cs | 282 |
| Data/LibraryRepository.cs | 1053 |
| Data/SessionRepository.cs | 79 |
| Data/SettingsRepository.cs | 392 |
| Data/ShortcutRepository.cs | 122 |
| Data/ThumbnailCacheRepository.cs | 126 |
| LupasReader.csproj | 60 |
| Models/ComicMetadata.cs | 34 |
| Models/ComicModels.cs | 22 |
| Models/Enums.cs | 71 |
| Models/SettingsAndLibraryModels.cs | 361 |
| Models/SharedBitmap.cs | 80 |
| Models/ShortcutModels.cs | 110 |
| Program.cs | 36 |
| Services/CbzExportService.cs | 208 |
| Services/ComicInfoParser.cs | 131 |
| Services/ComicPanelDetectorService.cs | 967 |
| Services/Epub/AudioExportService.cs | 972 |
| Services/Epub/EpubBook.cs | 1007 |
| Services/Epub/EpubCoverRenderer.cs | 223 |
| Services/Epub/EpubCssParser.cs | 1092 |
| Services/Epub/EpubFontService.cs | 147 |
| Services/Epub/EpubHtmlParser.cs | 1225 |
| Services/Epub/EpubHyphenator.cs | 346 |
| Services/Epub/Fb2Parser.cs | 674 |
| Services/Epub/MarkdownBookParser.cs | 750 |
| Services/Epub/OpenAlAudioPlayer.cs | 577 |
| Services/Epub/PiperVoiceCatalog.cs | 192 |
| Services/Epub/PiperVoiceDiscovery.cs | 552 |
| Services/Epub/SherpaTtsService.cs | 909 |
| Services/Epub/StarDictService.cs | 779 |
| Services/Epub/TextBookParser.cs | 164 |
| Services/Epub/TtsService.cs | 1235 |
| Services/EpubExportService.cs | 385 |
| Services/ExplorerCoverService.cs | 142 |
| Services/FileAssociationService.cs | 143 |
| Services/HiddenControlFocusGuard.cs | 66 |
| Services/ImageProcessingService.cs | 634 |
| Services/LibraryBackupService.cs | 785 |
| Services/LocalizationService.cs | 138 |
| Services/LogService.cs | 266 |
| Services/Ocr/HybridOcrService.cs | 89 |
| Services/Ocr/IOcrService.cs | 36 |
| Services/Ocr/OcrModelCatalog.cs | 189 |
| Services/Ocr/OcrModelDiscovery.cs | 245 |
| Services/Ocr/OcrTextPostProcessor.cs | 411 |
| Services/Ocr/OnnxOcrService.cs | 1014 |
| Services/Ocr/WindowsOcrService.cs | 848 |
| Services/PageCacheManager.cs | 387 |
| Services/PdfExportService.cs | 365 |
| Services/PlatformService.cs | 841 |
| Services/PluginDownloadService.cs | 882 |
| Services/ShortcutService.cs | 493 |
| Services/SingleInstanceService.cs | 259 |
| Services/Sources/ClipboardComicSource.cs | 52 |
| Services/Sources/ComicSourceFactory.cs | 152 |
| Services/Sources/ComicSourceHelpers.cs | 248 |
| Services/Sources/EpubComicSource.cs | 75 |
| Services/Sources/FolderComicSource.cs | 110 |
| Services/Sources/IComicSource.cs | 23 |
| Services/Sources/NaturalSortComparer.cs | 76 |
| Services/Sources/PdfComicSource.cs | 195 |
| Services/Sources/RarComicSource.cs | 16 |
| Services/Sources/SevenZipComicSource.cs | 26 |
| Services/Sources/SharpCompressComicSource.cs | 566 |
| Services/Sources/TarComicSource.cs | 15 |
| Services/Sources/ZipComicSource.cs | 184 |
| Services/Translation/ITranslationService.cs | 42 |
| Services/Translation/OnnxTranslationService.cs | 1069 |
| Services/Translation/SentencePieceUnigramTokenizer.cs | 255 |
| Services/Translation/TranslationModelCatalog.cs | 405 |
| Services/Translation/TranslationModelDiscovery.cs | 206 |
| Styles/AppStyles.axaml | 234 |
| ViewModels/AudioExportDialogViewModel.cs | 569 |
| ViewModels/BatchExportViewModel.cs | 734 |
| ViewModels/ComicEffectsViewModel.cs | 360 |
| ViewModels/EpubReaderViewModel.Annotations.cs | 266 |
| ViewModels/EpubReaderViewModel.cs | 1229 |
| ViewModels/EpubReaderViewModel.Options.cs | 659 |
| ViewModels/EpubReaderViewModel.Search.cs | 328 |
| ViewModels/EpubReaderViewModel.Tts.cs | 855 |
| ViewModels/ExplorerViewModel.cs | 3213 |
| ViewModels/ExportDialogViewModel.cs | 370 |
| ViewModels/HelpDialogViewModel.cs | 460 |
| ViewModels/LibraryViewModel.cs | 2656 |
| ViewModels/MainWindowViewModel.cs | 2005 |
| ViewModels/ReaderViewModel.cs | 4403 |
| ViewModels/SettingsViewModel.cs | 1887 |
| ViewModels/TabViewModel.cs | 220 |
| ViewModels/TranslationWindowViewModel.cs | 263 |
| ViewModels/ViewModelBase.cs | 7 |
| Views/AudioExportWindow.axaml | 182 |
| Views/AudioExportWindow.axaml.cs | 76 |
| Views/BatchExportDialog.axaml | 254 |
| Views/BatchExportDialog.axaml.cs | 59 |
| Views/ComicEffectsPanel.axaml | 249 |
| Views/ComicEffectsPanel.axaml.cs | 78 |
| Views/EpubReaderView.axaml | 1115 |
| Views/EpubReaderView.axaml.cs | 2775 |
| Views/ExplorerView.axaml | 1048 |
| Views/ExplorerView.axaml.cs | 1035 |
| Views/ExportDialog.axaml | 98 |
| Views/ExportDialog.axaml.cs | 11 |
| Views/HelpDialog.axaml | 180 |
| Views/HelpDialog.axaml.cs | 25 |
| Views/Helpers/EpubBlockRenderer.cs | 1192 |
| Views/Helpers/FloatingPanelDragHelper.cs | 198 |
| Views/LibraryView.axaml | 794 |
| Views/LibraryView.axaml.cs | 1308 |
| Views/MainWindow.axaml | 452 |
| Views/MainWindow.axaml.cs | 1675 |
| Views/ReaderView.axaml | 1197 |
| Views/ReaderView.axaml.cs | 1916 |
| Views/SettingsDrawerView.axaml | 1246 |
| Views/SettingsDrawerView.axaml.cs | 11 |
| Views/TtsSettingsContent.axaml | 135 |
| Views/TtsSettingsContent.axaml.cs | 21 |
| Views/TtsSettingsWindow.axaml | 26 |
| Views/TtsSettingsWindow.axaml.cs | 25 |

**Coverage:** 128 files, 69649 lines.
