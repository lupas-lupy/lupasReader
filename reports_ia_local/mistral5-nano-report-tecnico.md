# LupasReader — Technical Design Report

## 1. Executive summary

LupasReader is a cross-platform desktop application built with Avalonia and .NET 10. It provides comic and ebook reading, library and explorer management, image effects, OCR, local translation, text-to-speech, dictionary lookup, and CBZ/EPUB/PDF/audio export.

The application uses a conventional MVVM structure with a composition root in `App.axaml.cs`, singleton services and view models, SQLite persistence through `Microsoft.Data.Sqlite`, SkiaSharp-backed rendering, and a source abstraction for multiple comic/archive formats. The main architectural strength is the separation between source ingestion, caching, view models, and views. The main design constraints are the large view-model/view classes, shared singleton state, hand-written parsers and native interop, and several asynchronous paths that require careful lifetime and error handling.

## 2. Scope and verification

| Item | Result |
|---|---|
| Source root | `src/LupasReader` |
| Tracked non-build files | 137 |
| Text/source/resource files analyzed | 135 |
| Binary assets accounted for | `Assets/icon.ico`, `Assets/icon.png` |
| Text lines read completely | 74,386 |
| Generated directories excluded from source analysis | `bin/` and `obj/` |
| Existing `reports_ia_local` content | Not read or used |
| Build verification | `dotnet build src/LupasReader/LupasReader.csproj --no-restore` succeeded with 0 errors and 0 warnings |
| Localization verification | Six JSON locales parsed successfully; each contains 786 keys with the same key set as `en.json` |

The coverage ledger in section 15 records the module totals. Binary icons were inspected as assets rather than as text; they do not contain source lines. The `bin/` and `obj/` directories contain generated compiler output and were not treated as handwritten source.

## 3. Architectural overview

```text
Program.Main
  -> SingleInstanceService arbitration
  -> App composition root
  -> ServiceProvider (repositories, services, view models)
  -> MainWindow
  -> TabViewModel
  -> ReaderViewModel / EpubReaderViewModel / ExplorerViewModel / LibraryViewModel
  -> Views and custom controls
```

### 3.1 Layer responsibilities

| Layer | Paths | Responsibility |
|---|---|---|
| Bootstrap | `Program.cs`, `App.axaml.cs`, `app.manifest` | Process startup, single-instance IPC, dependency injection, theme, crash reporting, shutdown |
| Presentation | `Views/`, `Styles/`, `App.axaml` | AXAML layouts, dialogs, window behavior, code-behind interaction |
| Presentation logic | `ViewModels/` | MVVM state, commands, navigation, session persistence, export and reader coordination |
| Custom rendering | `Controls/`, `Views/Helpers/` | SkiaSharp drawing, page layout, EPUB block rendering, selection and drag helpers |
| Domain models | `Models/` | Settings, library entries, comic pages, ebook settings, shortcuts, shared bitmap ownership |
| Persistence | `Data/` | SQLite schema, migrations, repositories, transactions and cache maintenance |
| Content services | `Services/Sources/` | Folder, ZIP, RAR/7z/TAR, PDF, EPUB and clipboard comic sources |
| Ebook services | `Services/Epub/` | EPUB/FB2/Markdown/TXT parsing, CSS/HTML handling, TTS, dictionary and audio export |
| AI services | `Services/Ocr/`, `Services/Translation/` | Windows/ONNX OCR, model discovery, translation and tokenization |
| Export and platform services | `Services/` root | CBZ/EPUB/PDF export, images, backup, logging, localization, shortcuts and plugins |

## 4. Startup, IPC and application lifetime

1. `Program.Main` acquires `SingleInstanceService` before starting Avalonia.
2. A secondary process forwards an initial file or activation request to the primary process and exits.
3. The primary process builds the Avalonia application and starts the classic desktop lifetime.
4. `App.OnFrameworkInitializationCompleted` optionally resets the database, builds the service provider, resolves settings/logging, applies the theme, starts session initialization and starts the IPC listener.
5. `MainWindowViewModel.InitializeSessionAsync` restores tabs and the initial document.
6. `ShutdownRequested` saves session state, disposes view models and services, and releases the service provider.

Important design observations:

- `App.axaml.cs` is the composition root and also contains CLI parsing, IPC handling, theme handling, crash reporting and shutdown logic. This concentrates several concerns in one class (`App.axaml.cs:28-168`, `App.axaml.cs:204-238`).
- Services and several view models are registered as singletons (`App.axaml.cs:204-238`). This is appropriate for shared repositories and engines, but it makes ownership and cross-tab behavior important.
- The primary/secondary protocol uses a named pipe with bounded line length and connection/read timeouts (`Services/SingleInstanceService.cs:11-19`, `:79-183`, `:219-242`).
- Crash handlers are attached after database reset and service-provider construction (`App.axaml.cs:31-53`), so early startup failures have less diagnostic coverage than later failures.

## 5. Dependency injection and module boundaries

The service provider registers:

- `AppDatabase` and eight repositories.
- `AppSettings` loaded through `SettingsRepository`.
- Logging, TTS, OCR, translation, dictionary, localization, shortcut, image, cover and export services.
- Library, Explorer, Settings, Help, Export, Batch Export and Main Window view models.

The main dependency directions are:

```text
Views -> ViewModels -> Services / Repositories -> Models / SQLite
Controls -> Models / SkiaSharp / Avalonia
Services.Epub -> Models / Sources helpers / SkiaSharp / native TTS and audio APIs
Services.Ocr and Services.Translation -> Models / ONNX Runtime / tokenizers
```

There are also upward dependencies from services or view models into controls/views, such as `ReaderViewModel` using `ComicCanvasControl` and `EpubReaderViewModel` using `EpubReaderView.BuildTranslationUrl`. These dependencies reduce testability and should be replaced by injected abstractions or shared utilities.

## 6. Data and persistence design

### 6.1 Database kernel

`Data/AppDatabase.cs` owns:

- SQLite connection creation with WAL and a busy timeout.
- Schema creation and incremental column migrations.
- Library collection migration and path indexes.
- Database compaction and path normalization helpers.

The schema includes `Settings`, `Library`, `LibraryCollections`, `LibraryTags`, `LibraryItemTags`, `SessionTabs`, `ThumbnailCache`, `EbookBookmarks`, `ComicBookmarks`, `EffectPresets`, `EbookHighlights`, `ExplorerCovers`, `ExplorerBookmarks`, and `Shortcuts` (`Data/AppDatabase.cs:128-254`).

### 6.2 Repository responsibilities

| Repository | Main responsibility |
|---|---|
| `SettingsRepository` | Loads and saves the application settings map |
| `LibraryRepository` | Library entries, reading progress, collections, tags, covers and image/ebook settings |
| `SessionRepository` | Saves and restores tab order, page/chapter position and active state |
| `ThumbnailCacheRepository` | Thumbnail blobs and orphan cleanup |
| `EbookAnnotationRepository` | Ebook bookmarks and highlights |
| `EffectPresetRepository` | Named comic image-effect presets |
| `ExplorerRepository` | Explorer cover cache and folder bookmarks |
| `ShortcutRepository` | Custom shortcut bindings |

Settings are persisted as key/value rows and mapped manually to `AppSettings`. Library and ebook settings use JSON payloads. Transactions are used for multi-step writes, and several background operations use fresh SQLite connections.

## 7. Comic ingestion, caching and export

### 7.1 Source abstraction

`Services/Sources/IComicSource.cs` defines the common page and metadata contract. `ComicSourceFactory` selects an implementation using directory/file type, magic bytes and extension fallback:

| Source | Input |
|---|---|
| `FolderComicSource` | Directory of image files |
| `ZipComicSource` | ZIP/CBZ with positional entry access |
| `SharpCompressComicSource` | RAR/CBR, 7z/CB7 and TAR/CBT, including solid-stream handling |
| `PdfComicSource` | PDF rendered through PDFtoImage/PDFium |
| `EpubComicSource` | Image-only EPUB resources |
| `ClipboardComicSource` | In-memory clipboard image |

`ComicSourceHelpers` centralizes image extension checks, natural ordering, metadata-path filtering, bounded stream reads and image-dimension validation.

### 7.2 Reading and cache pipeline

```text
IComicSource
  -> GetPageBytesAsync
  -> decode / validate image
  -> ImageProcessingService effects
  -> PageCacheManager raw and processed caches
  -> SharedBitmap reference counting
  -> ReaderViewModel / ComicCanvasControl / WebtoonPageControl
```

`PageCacheManager` coordinates concurrent loads, preloading, processed-image invalidation and eviction. `SharedBitmap` wraps native `SKBitmap` objects with reference counting so renderers can retain a bitmap while it is being drawn.

### 7.3 Export pipeline

- CBZ export reads pages through `IComicSource`, applies image processing, and writes a ZIP archive.
- EPUB export writes the EPUB container, metadata, navigation and processed images.
- PDF export renders pages and writes a PDF stream with page tasks and progress reporting.
- Audio export synthesizes ebook chapters through TTS and uses FFmpeg for final audio formats.

## 8. Ebook and EPUB design

`EpubBook` is the common book model for EPUB, FB2, Markdown and TXT inputs. It opens containers, reads OPF/manifest/spine/TOC information, resolves internal links and exposes chapters, resources and prebuilt blocks.

The processing pipeline is:

```text
EpubBook.OpenDocument
  -> format-specific parser
  -> ReadChapterBlocks
  -> EpubHtmlParser / CSS parser
  -> EpubContentBlock model
  -> EpubReaderViewModel
  -> EpubReaderView / EpubBlockRenderer / JustifiedParagraphControl
```

Notable components:

- `EpubCssParser`: a hand-written CSS subset with selector matching, declarations, colors and length handling.
- `EpubHtmlParser`: HTML-to-block conversion, inline styles, links, tables and pagination.
- `EpubBlockRenderer`: creates text, image, table and paragraph controls and manages image caches.
- `JustifiedParagraphControl`: custom text composition, justification, selection, highlighting and TTS visuals.
- `StarDictService`: StarDict dictionary lookup, including gzip/dictzip handling.
- `TtsService`: composite TTS routing between Windows SAPI and Sherpa ONNX voices.
- `AudioExportService`: chapter synthesis and FFmpeg-based audio export.

## 9. OCR, translation and model discovery

### 9.1 OCR

`HybridOcrService` selects between:

- `WindowsOcrService`: Windows OCR through WinRT/COM interop.
- `OnnxOcrService`: ONNX Runtime PaddleOCR-style detection and recognition.

Model discovery and catalogs locate detector, recognizer and dictionary files. `OcrTextPostProcessor` cleans lines, joins paragraphs and processes scanned bubble text. OCR results are returned through `IOcrService` and `OcrRecognitionResult`.

### 9.2 Translation

`OnnxTranslationService` implements direct and two-hop translation. It uses:

- Encoder/decoder ONNX sessions.
- SentencePiece unigram fallback tokenization.
- `Microsoft.ML.Tokenizers` for supported tokenizer formats.
- Model discovery/catalogs for local model selection.
- A semaphore and LRU-style cache to serialize model use and reduce repeated work.

## 10. Presentation and interaction design

The UI uses AXAML views with compiled bindings and CommunityToolkit.Mvvm observable properties/commands. The main window hosts library, reader, EPUB reader, explorer, settings, export, batch export and help experiences.

Custom rendering includes:

- `ComicCanvasControl`: single/double-page comic rendering, pan/zoom, magnifier, guided panels and OCR capture.
- `WebtoonPageControl`: continuous vertical comic reading.
- `JustifiedParagraphControl`: EPUB paragraph layout and text selection.
- `EpubBlockRenderer`: chapter block construction and cached image handling.
- `FloatingPanelDragHelper`: shared floating-panel drag/resize behavior.

Some views subscribe to view-model events in code-behind, while others rely primarily on bindings. This is functional but makes interaction and lifetime rules harder to standardize.

## 11. Cross-cutting services

| Service | Role |
|---|---|
| `LocalizationService` | Loads six locale JSON files and performs named-placeholder replacement |
| `LogService` | Bounded asynchronous log queue, file rotation and flush support |
| `ShortcutService` | Shortcut normalization, conflict detection and binding persistence |
| `PlatformService` | Platform-specific window, file association and native image helpers |
| `LibraryBackupService` | Library backup and restore operations |
| `PluginDownloadService` | Download, verify and extract FFmpeg/model/voice packages |
| `SingleInstanceService` | Mutex and named-pipe single-instance coordination |
| `ImageProcessingService` | Crop, rotation, levels, filters and export processing |
| `PageCacheManager` | Comic page loading, preprocessing and cache coordination |

## 12. Security and robustness controls already present

The source contains several deliberate defenses:

- XML parsers disable DTD processing and external resolvers and limit entity expansion.
- Comic stream reads use actual-byte limits rather than trusting declared archive sizes.
- Image decoding checks dimensions and pixel counts before full bitmap allocation.
- Archive extraction rejects rooted paths, `..` segments and links, and applies byte limits during copying.
- Downloaded tools are checked with SHA-256 and, where applicable, PE metadata.
- IPC messages have payload and read-time limits.
- Several export and download paths use temporary files and atomic moves.

These controls should be preserved while adding the improvements described in the separate improvements report.

## 13. Build and dependency profile

`LupasReader.csproj` targets `net10.0`, enables nullable reference types and implicit usings, allows unsafe blocks, and uses Avalonia compiled bindings by default.

| Dependency area | Versions declared in source |
|---|---|
| Avalonia core/desktop/theme/Skia | 11.2.3 |
| Avalonia ItemsRepeater | 11.1.5 |
| CommunityToolkit.Mvvm | 8.3.2 |
| Microsoft.Data.Sqlite | 11.0.1 |
| ONNX Runtime Managed | 1.17.1 |
| Microsoft.ML.Tokenizers | 1.0.2 |
| PDFtoImage | 5.0.0 |
| SharpCompress | 0.50.12 |
| Sherpa ONNX | `[1.12.0, 2.0.0)` |
| Silk.NET OpenAL | 2.22.0 / 1.23.1 native Soft |
| SQLitePCLRaw native library | 3.53.4.1-pre1 |
| Tmds.DBus.Protocol | 0.21.3 |

The mixed Avalonia version, floating Sherpa range and prerelease native SQLite package are reproducibility and compatibility risks worth addressing in the improvements report.

## 14. Design assessment

### Strengths

- Clear source abstraction for multiple comic formats.
- MVVM and compiled bindings provide a maintainable presentation foundation.
- SQLite repositories centralize persistence.
- Reference-counted native bitmaps and bounded stream/pixel reads show explicit resource-safety intent.
- Local OCR, translation, TTS and dictionary capabilities are integrated rather than delegated to a remote service.
- Six locale files have consistent key coverage.

### Constraints

- Several classes are very large: `ReaderViewModel.cs` (4,403 lines), `ExplorerViewModel.cs` (3,213), `MainWindowViewModel.cs` (2,005), `EpubReaderView.axaml.cs` (2,775), and `LibraryViewModel.cs` (2,656).
- Shared singleton engines and view models require explicit ownership rules.
- Hand-written HTML/CSS/Markdown parsers and raw WinRT/ONNX interop increase the need for defensive validation and tests.
- Some asynchronous operations discard tasks or serialize mutable objects on background threads.
- Some views and services depend on concrete UI types, weakening layer separation.

## 15. Coverage ledger

| Module group | Files | Lines read |
|---|---:|---:|
| Root bootstrap/project files | 5 | 442 |
| Models and Data | 15 | 3,472 |
| Controls, Styles and locale JSON | 11 | 8,124 |
| Core reader and main-window view models | 7 | 9,745 |
| Other view models | 11 | 10,739 |
| EPUB services | 16 | 10,844 |
| OCR and Translation services | 12 | 4,809 |
| Core services and comic sources | 30 | 8,830 |
| Views and view helpers | 28 | 17,381 |
| **Total text files** | **135** | **74,386** |

Two additional binary assets, `Assets/icon.ico` and `Assets/icon.png`, are included in the 137-file inventory.

## 16. Validation notes

- Every text file was read in chunks until the reader reported no remaining content; the four module batches completed with no read errors.
- The project builds successfully without restore using the existing assets.
- Locale JSON parsing and key-set comparison completed successfully.
- No runtime exploit test, external test suite, or generated `bin/`/`obj/` source analysis was performed. Findings that require a specific model, OS, or concurrency schedule are labeled as potential in the bug report rather than presented as reproduced failures.
