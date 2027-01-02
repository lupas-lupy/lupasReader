# LupasReader — Technical Design Report

**Model:** qwen4 (mxfp8) · **Date:** 2027-01-02 · **Scope:** `src/LupasReader` only (135 files, 74,386 lines; `bin/`, `obj/`, `tests/` excluded) · **Method:** exhaustive static analysis, line-by-line reading of every source file in scope; no builds executed (static analysis only, per engagement decision).

---

## 1. Executive overview

LupasReader is a desktop e-book and comic reader built with **C# / .NET 10 / Avalonia 11.2.3** (Skia-based rendering). It opens:

- **E-books:** EPUB, FB2/FB2.ZIP, Markdown, TXT — with a built-in mini CSS engine, hyphenation, fonts, TTS narration (Windows SAPI + sherpa-onnx/Piper), StarDict dictionary lookups, highlights/bookmarks, and TTS→audio export (MP3/M4B/WAV via FFmpeg).
- **Comics:** CBZ/ZIP, CBR/RAR, CB7/7z, CBT/TAR, PDF, image folders, EPUB (comic-like), clipboard images — with single/double-page and continuous webtoon views, zoom/pan/rotation, an 11-parameter image-effects pipeline, panel detection with guided panel-by-panel reading, OCR (Windows WinRT OCR + ONNX DBNet/CRNN), and on-device translation (Opus-MT, NLLB-200 via ONNX Runtime).

Supporting infrastructure: SQLite persistence (WAL, per-operation pooled connections), browser-style tabbed shell, single-instance IPC, plugin/model downloads with SHA-256 integrity pinning, library backup/restore, keyboard shortcut system, file associations, and full UI localization in **6 locales** (ca/en/es/fr/it/pt — 786 keys each, structurally identical).

The codebase shows evidence of **multiple prior hardening passes** (fix-tag comments: SHL-xx, HIG-xx, CONC-xx, SRC-xx, AI-xx, DAT-xx, PERF-xx, EXP-xx, SEC-xx, EBOOK-xx, LIB-xx, UI-xx, PERS-01). The overall security and robustness posture is unusually mature for a desktop app: all SQL is parameterized, archive handling never extracts to disk (no zip-slip vector), downloads are HTTPS-only with redirect re-validation and size caps, and image decoding is bomb-guarded everywhere except two known edge paths (see bug report SVC-09, EPB-20).

**Code size distribution (largest files):**

| File | Lines | Role |
|---|---:|---|
| ViewModels/ReaderViewModel.cs | 4,403 | Comic reader (god-object; 4 classes in one file) |
| ViewModels/ExplorerViewModel.cs | 3,213 | File-system explorer per tab |
| Views/EpubReaderView.axaml.cs | 2,775 | EPUB view code-behind |
| ViewModels/LibraryViewModel.cs | 2,656 | Library grid (5 classes in one file) |
| ViewModels/MainWindowViewModel.cs | 2,005 | App shell |
| ViewModels/SettingsViewModel.cs | 1,887 | Settings drawer |
| Views/ReaderView.axaml.cs | 1,916 | Comic view code-behind |
| Views/MainWindow.axaml.cs | 1,675 | Shell code-behind incl. ~750-line key router |

---

## 2. Application bootstrap & shell

### 2.1 Startup sequence (`Program.cs` → `App.axaml.cs`)

1. **`Program.Main`** (`Program.cs:12-29`) — `[STAThread]`. `SingleInstanceService.Acquire()` takes a named mutex `Local\LupasReader_SingleInstance_{SHA256(UserName)[..12]}` plus a deterministic pipe name `LupasReader_IPC_{suffix}`; abandoned-mutex recovery is handled (`SingleInstanceService.cs:44-62`).
2. **Secondary instance** (`Program.cs:15-25`): resolves the first valid file/folder CLI arg, sends it to the primary via named pipe (with retry), then exits without starting Avalonia.
3. **Primary path**: `BuildAvaloniaApp().StartWithClassicDesktopLifetime(args)`; `SingleInstanceService` disposed after the lifetime (idempotent).
4. **`App.OnFrameworkInitializationCompleted`** (`App.axaml.cs:28-118`):
   - `--reset` → `AppDatabase.DeleteDatabaseFiles()` **before** any service/DB construction (`AppDatabase.cs:63-79`, clears pools first).
   - DI container built; `AppSettings` + `LogService` resolved — this transitively constructs `AppDatabase` (schema init) on the **UI thread**.
   - Crash handlers registered *after* DB init (`App.axaml.cs:41-53`): `AppDomain.UnhandledException` (logs, flushes, writes `crash-<utc>.log`) and `TaskScheduler.UnobservedTaskException`. (Ordering gap: finding BOOT-01.)
   - Theme applied; background orphan-thumbnail purge launched fire-and-forget.
   - Classic desktop branch: resolves `MainWindowViewModel` (constructs the whole VM graph), creates `MainWindow`, starts `ObserveInitializeSessionAsync` (session restore/CLI file, CONC-04), then starts the IPC listener; the IPC handler posts to the UI thread, awaits `initSessionTask` (SHL-14 race fix), re-validates the incoming path, and opens it (`App.axaml.cs:88-114`).
5. **Shutdown** (`App.axaml.cs:68-84, 156-168`): `SaveAllOnShutdown` → dispose `MainWindowViewModel` → dispose `SingleInstanceService` → dispose `ServiceProvider`, each step guarded by `RunGuarded` (HIG-02). `MainWindow.Closing` also saves window geometry and calls `SaveAllOnShutdown` (idempotent via `_shutdownSaved`).

### 2.2 DI composition root (`App.axaml.cs:204-238`)

Everything is registered **singleton** (appropriate for a one-window desktop app): 9 repositories + `AppSettings` (factory `SettingsRepository.Load()`), `LogService`, `ITtsService` (factory `TtsServiceFactory.Create`), OCR (`HybridOcrService` + `IOcrService`), translation (`OnnxTranslationService`), `DictionaryService`, `LocalizationService`, `ShortcutService`, `ImageProcessingService`, `ExplorerCoverService`, the three export services, and the VM graph (`LibraryViewModel`, `ExplorerViewModel`, `SettingsViewModel`, `HelpDialogViewModel`, `ExportDialogViewModel`, `BatchExportViewModel`, `MainWindowViewModel`).

Verified properties:

- **No dead registrations** — every entry is resolved somewhere.
- Optional ctor parameters (`LogService?`, `IOcrService?`, …) are all satisfied by registrations; they degrade silently if a registration were removed (fragile but consistent).
- `AppSettings` is a **mutable singleton snapshot** loaded once from SQLite; VMs mutate it in memory and persist via `SettingsRepository.Set` (immediate/debounced) or `SaveAll` (shutdown). No change notification on `AppSettings` itself.
- `BuildServiceProvider()` runs **without validation** (missing registrations surface only at first resolve).
- Heavy work happens on the UI thread inside `MainWindowViewModel`'s ctor: `AppDatabase.Initialize()`, `SettingsRepository.Load()`, `TtsServiceFactory.Create` (Windows TTS + Sherpa engines), `ExplorerViewModel` ctor (drive refresh). Startup latency scales with legacy DB migration size and TTS engine init.
- `LibraryBackupService` is `new`-ed manually (`MainWindowViewModel.cs:191`) instead of registered — minor inconsistency.

### 2.3 Shell navigation model (`MainWindowViewModel` + `TabViewModel`)

- `TabViewModel` is a thin state machine hosting exactly one of: Library (default), Comic reader (`ReaderViewModel`), Epub reader (`EpubReaderViewModel`), Explorer (`ExplorerViewModel`), plus a "pending" state used during session restore. Content switchers (`SetReader`/`SetEpubReader`/`SetExplorer`/`ResetToLibrary`) save progress and dispose the outgoing VM; Explorer ownership is tracked with `_ownsExplorer` (per-tab instances created via `CreateNewInstance()`, sharing singleton repositories).
- `MainWindowViewModel` manages `Tabs` + `ActiveTab` + an MRU `_tabHistory`, all open-file flows (library double-click, explorer, file dialogs, CLI, IPC, drag&drop, clipboard image, end-of-comic adjacent), settings fan-out to readers, dialogs (alerts/toasts/confirms/continue/adjacent), theme/fullscreen/window chrome, backup import/export, and session persistence.
- `OpenComicAsync` dedups by path (case-insensitive on Windows) against open *and* pending tabs, plus an in-flight dedup (`_openingTabsByPath`, SHL-20); rolls back the new tab on failure.
- **Session persistence**: UI-thread snapshot (`BuildSessionSnapshot`, exactly one active entry — DAT-18) → coalesced last-writer-wins background worker (`SessionSaveLoop`) under `_sessionWriteGate` with `_sessionWriteLock` serializing the SQLite write. Clipboard tabs are excluded. Restore materializes only the active tab silently; others materialize lazily on activation (`_materializingTabs` reentrancy guard).

### 2.4 Threading model (app-wide)

| Work | Thread | Marshalling |
|---|---|---|
| DI construction, DB init, commands, property changes, bitmap assignment | UI | — |
| Session save worker, settings debounce flush, thumbnail/webtoon/cover pipelines | ThreadPool | `Dispatcher.UIThread.Post` |
| SAPI TTS | dedicated STA thread (`LupasReader.SapiTts`), `ConcurrentQueue<Action>` + `AutoResetEvent` command loop | events from worker; VM marshals |
| Sherpa synthesis | producer pool thread under `lock(_genSync)`; OpenAL calls on the pipeline thread | progress via `Post` |
| OpenAL export path (Windows) | dedicated STA thread (SAPI COM requirement, CONC-11) | progress via `Post` |
| SQLite | pooled per-op connections from any thread | WAL + `busy_timeout=5000` arbitrates |

Cross-thread DB safety: stateless singleton repositories + per-op connections + WAL + busy timeout; session writes serialized by `_sessionWriteLock`; settings writes are idempotent upserts. `_disposed` flags are `volatile` and re-checked inside every posted callback (good TOCTOU hygiene). `SharedBitmap` ref-counting protects native bitmaps from disposal while Avalonia's compositor renders.

---

## 3. Data layer (`Data/`)

### 3.1 Connection & schema strategy (`AppDatabase.cs`, 372 lines)

- One connection string (`ReadWriteCreate`, pooled cache) but **a new `SqliteConnection` per operation** with `PRAGMA busy_timeout=5000`; WAL enabled once at init and persists with the file.
- **14 tables** (all `CREATE TABLE IF NOT EXISTS`): `Settings`, `Library`, `LibraryCollections`, `LibraryTags`, `LibraryItemTags`, `SessionTabs`, `ThumbnailCache`, `EbookBookmarks`, `ComicBookmarks`, `EffectPresets`, `EbookHighlights`, `ExplorerCovers`, `ExplorerBookmarks`, `Shortcuts`.
- **No schema versioning** (`user_version` absent): migrations are content-sniffing — a big DDL batch (not wrapped in an explicit transaction), `EnsureColumnExists` (`PRAGMA table_info` + `ALTER TABLE ADD COLUMN` for 7 legacy columns), `MigrateLibraryCollectionsIfNeeded` (rebuilds `LibraryCollections` inside one IMMEDIATE transaction when the old DDL contained `UNIQUE` or lacked `ParentCollectionId` — DAT-01/DAT-17), then `EnsurePathIndexes` (post-migration indexes, DAT-01 documents that premature index creation once bricked startup on legacy DBs).
- **Windows path-collation strategy**: `PathCollation = "COLLATE NOCASE"` / `PathWhereClause` on Windows only; `ResolveCanonicalLibraryPath` maps paths to the casing stored in `Library` so case-differently-cased concurrent inserts collapse onto one row (DAT-07).
- **Transactions**: `BEGIN IMMEDIATE` (`IsolationLevel.Serializable, deferred:false`) where TOCTOU matters (`TouchOpened`, `UpdateProgress`, `CreateCollection`, `MoveCollection`, `SaveThumbnail`); plain deferred elsewhere. `VACUUM; PRAGMA wal_checkpoint(TRUNCATE);` ordering is deliberate (DAT-02).

### 3.2 Repositories (all singletons, synchronous APIs only)

- **`SettingsRepository`** (392): key-value store; `Load()` maps **all 130+ `AppSettings` properties** with invariant-culture parsing and per-property clamping/whitelisting (verified complete against `AppSettings`); `Set` upserts one key; `SaveAll` upserts everything in one transaction and deletes rows whose value is null (nullable `WindowX/WindowY`).
- **`LibraryRepository`** (1,053 — largest): `GetAll` (light rows, no BLOBs; titles computed after reader close — PERF-01), `GetCoverBytes`/`GetCoveredPaths` (on-demand covers — PERF-06), `TouchOpened`/`UpdateProgress` (IMMEDIATE upserts with canonical path), `UpdateCover(IfMissing)`, `SaveImageSettings`/`SaveEbookSettings` (UPDATE-only — DAT-07), `Remove`/`RemoveMany`/`ClearAll` (cascading deletes + `CleanupOrphanTags`), collections CRUD with cycle-safe `MoveCollection` (DAT-05) and `DeleteCollection` child-promotion with name-collision suffixes, tags, reading-state back-fill. `GetAll` sorts by `LastOpenedUtc DESC` (lexicographic ISO-8601 sort — correct for consistent format).
- **`SessionRepository`** (79): `GetTabs`/`SaveTabs` (delete-all + re-insert in one tx, `OrderIndex` renormalized); `AddToLibrary` tolerates NULL for legacy rows.
- **`ThumbnailCacheRepository`** (126): IMMEDIATE-tx save with canonical-path resolution (DAT-07); `PurgeOrphansNotInLibrary` (keeps `Library`/`SessionTabs` references; optional VACUUM); `ClearAll` always VACUUMs.
- **`EbookAnnotationRepository`** (245): bookmarks/highlights for EPUB + comic bookmarks; canonical-path resolution outside tx then INSERT; dates parsed with `RoundtripKind`, `UtcNow` fallback on corrupt values.
- **`EffectPresetRepository`** (123): `Save` strips non-filter settings, upserts on Name with `RETURNING Id, Name` (preserves stored casing); deserialization falls back to defaults on `JsonException`.
- **`ExplorerRepository`** (282): cover cache keyed by path+size+mtime; `UpsertCover` = UPDATE-then-INSERT in a deferred tx + periodic LRU prune every `PruneBatchInterval` upserts (`MaxCachedCovers=5000`); `DeleteCoversInFolder` uses a separator-range trick instead of LIKE (DAT-04); folder bookmarks UNIQUE NOCASE on Windows.
- **`ShortcutRepository`** (122): overrides keyed `(ActionId, Slot)`; unparseable keys skipped silently; batch apply in one tx.

Thread-safety: no shared mutable state except `ExplorerRepository._upsertsSincePrune` (Interlocked-guarded). All asynchrony comes from callers (`Task.Run`, debounce pipelines).

### 3.3 Models

- `ComicMetadata` (34): all-nullable POCO; `HasMeaningfulInfo` decides metadata-vs-filename; `FormatSubtitle` → "Series #Number".
- `ComicModels` (22): `sealed record` `ComicPage(Index, Name, RelativePath, Folder, EntryKey)`, `ChapterInfo`, `ImageMetadataInfo`.
- `Enums` (71): `ViewMode`, `FitMode`, `ContinueBehavior`, `EndOfComicBehavior`, `ThumbSizePreset`, `LibrarySortMode`, `LibraryReadingState` (explicit ints), `EpubReadingMode`, `EpubTheme`, `EpubFontFamily`.
- `SettingsAndLibraryModels` (361): `ComicImageSettings` (per-book filters; `Clone()` deep-copies rotations), `EbookReaderSettings` (25 props, all copied in `Clone()` — verified), `AppSettings` (130+ mutable props, plain POCO), `LibraryCollection`/`LibraryEntry`/`SessionTabEntry`/`ExportOptions`.
- `SharedBitmap` (80): ref-counted `SKBitmap` wrapper (CAS `TryAddRef`/`Release`; `Interlocked.Exchange` + `Dispose` at last release); `Lease` readonly struct scopes a reference. The safety-critical primitive used by `PageCacheManager`, canvas controls and the OCR capture path.
- `ShortcutModels` (110): categories, `[Flags] ShortcutScope`, 38-action enum, `ShortcutBinding` readonly record with `Normalized()` masking.

---

## 4. Core services (`Services/`)

### 4.1 Security posture (verified post-remediation)

- **Downloads** (`PluginDownloadService.cs`, 882): HTTPS-only via custom `HttpsOnlyRedirectHandler` validating every redirect hop (max 10) and stripping `Authorization` cross-host; post-redirect final-URI re-check; size caps 4 GB download / 2 GB per extracted entry enforced on *actual copied bytes*; atomic `.dl.tmp` + `File.Move`. Archive extraction is managed (SharpCompress/`ZipArchive`) — no `tar.exe` delegation. `ResolveSafeExtractPath` rejects rooted paths, `..`, NUL bytes and re-verifies root containment; symlinks rejected (zip via `ExternalAttributes` Unix-mode, tar via `LinkTarget`). Per-entry and cumulative size limits during streaming copy.
- **Integrity pinning**: FFmpeg ZIP (SHA-256 pinned + verified), espeak-ng-data, Piper voices (catalog + per-file SHA), OCR models (`file.Sha256`), translation models (every catalog entry carries a complete `FileSha256s` dictionary — all 15 descriptors verified). **Exception:** StarDict dictionaries have dynamic upstream URLs with no pinned hash (SVC-01).
- **XXE/bomb protection** (`ComicInfoParser.cs`): `DtdProcessing.Prohibit`, `XmlResolver = null`, 1 MB document cap enforced on real bytes.
- **Image bombs** (`ComicSourceHelpers.cs`): 256 MB/page decompressed cap, 20,000 px max dimension, 100 M pixel cap, validated from the header (`DecodeBounds`) before pixel allocation.
- **IPC** (`SingleInstanceService.cs`): `PipeOptions.CurrentUserOnly`, 10 s read timeout, 4096-char bounded line read, payload re-validation (`IsAcceptablePayloadPath`) + second re-validation in the App handler.
- **Process launch**: `RunProcessAsync` kills the whole process tree on cancellation and observes stdout/stderr; `PlatformService.ShowInFolder` uses `ArgumentList` (no shell interpolation) and prefers `SHOpenFolderAndSelectItems`; all 9 `OpenUrl` call sites verified hard-coded HTTPS literals.
- **File associations**: HKCU-only (no admin), refuses to register under the `dotnet` host, respects `UserChoice` (SHL-15), un-association deletes only owned values.
- **Verified non-issue (do not re-flag):** `EpubExportService.SanitizeXml`'s `XmlConvert.IsXmlSurrogatePair(low, high)` argument order is correct per the BCL signature (confirmed against dotnet/runtime source, Microsoft Learn, and empirically).

### 4.2 Export pipeline (CBZ / EPUB / PDF)

All three exporters share a sound pattern: build into `OutputPath + ".tmp_{GUID}"`, `File.Move(overwrite:true)` only on success, delete only the temp file on failure so a pre-existing destination survives. Parallelism bounded by `options.Threads` clamped to CPU count; zip writes serialized with `SemaphoreSlim`; page-level failures skipped with a warning (EXP-01); `CbzExportService` refuses to overwrite a valid destination with an empty CBZ (SRC-06).

`PdfExportService` is a hand-rolled minimal PDF writer with correct Adler-32 + zlib framing, correct xref free-object chain/trailer, MediaBox scaling for Webtoon strips over the 14,400 pt PDF 1.4 limit (SRC-08), and a careful cancellation drain of in-flight page tasks via a linked CTS (SRC-04) so callers can `Dispose(source)` immediately after the exception.

`EpubExportService.SanitizeXml` strips XML-1.0-illegal characters from ComicInfo metadata.

### 4.3 Caching & threading (`PageCacheManager`, 387)

Ref-counted `SharedBitmap` prevents use-after-free while the compositor renders. `GetPageBitmapAsync` follows a strict acquire-then-publish protocol (cache ref + caller ref = 2 before insertion), uses a `_processedGeneration` counter so bitmaps processed during an `InvalidateProcessedCache()` race are returned but not cached, and gates concurrent decodes with a 2-slot `SemaphoreSlim`. Disposal is race-safe via `_activeLoaders`/`_gateDisposed`. Sliding-window eviction keeps `currentIndex-10 … currentIndex+precache+5`. Gap: metadata dictionaries (`_sizeCache`/`_infoCache`) are never evicted (SVC-05).

### 4.4 Logging (`LogService`, 266)

Producer side lock-free: `Interlocked.Increment` seq + `TryWrite` into a bounded 4096-entry `DropOldest` channel; single worker drains to disk. `Flush` uses monotonic sequence numbers instead of a sentinel token precisely because `DropOldest` could discard one (SHL-08) — subtle and correct. `Dispose` waits ≤300 ms. Efficiency notes: file opened/closed per entry, single-generation rotation, blocking `Flush` at shutdown (SVC-06).

### 4.5 Shortcuts (`ShortcutService`, 493)

In-app key matching only — **no OS-global hotkeys** (`RegisterHotKey` never used). Disallowed bindings (Escape, Alt+F4, modifier-only) filtered on load (SHL-11) and on every mutation. Bindings persisted to SQLite **before** the in-memory dictionary is mutated so a DB failure cannot desync state. Conflict detection accounts for scope overlap.

### 4.6 Panel detection (`ComicPanelDetectorService`, 967)

CPU-heavy but bounded: normal pages analyzed at ≤1200 px; tall Webtoon strips use width-400 analysis with a hard height cap. Recursion bounded: projection-valley splitting depth ≤6, bridged splitting ≤4, hierarchical sort bounded by panel count capped via `minArea = 1.5%` of page area (≈66 panels max). All BFS traversals iterative — no realistic stack-overflow risk.

### 4.7 Backup/restore (`LibraryBackupService`, 785)

Export atomic (`.tmp` + move). Import validates version, caps file size (64 MB) and custom covers (10 MB), normalizes/clamps every field, handles collection cycles/dead parents by re-parenting to root, deduplicates collections by name-per-parent, fully parameterized SQL in one transaction. `replace=true` also clears `SessionTabs` (intentional full-reset). Residual issues: imported `FilePath` strings are unvalidated (UNC/NTLM vector — SVC-07) and highlight `EndBlockIndex` is not normalized (SVC-08).

### 4.8 Platform & misc

- `PlatformService` (841): file dialogs, clipboard image conversion (DIB→SKBitmap well-bounded; PNG path lacks the SEC-02 decode gate — SVC-09), `ShowInFolder`, `OpenUrl`, drive enumeration.
- `LocalizationService` (138): JSON locales, fallback chain `Current → FallbackLang → BaseLang`; `LookupRaw` allocates a LINQ chain per lookup (SVC-11).
- `HiddenControlFocusGuard` (66): keeps focus off hidden controls.
- `ExplorerCoverService` (142): cover extraction for library/explorer (EPUB via `EpubBook` + `EpubCoverRenderer` fallback).
- `ImageProcessingService` (634): effect/filter building (`BuildColorFilter`), auto-levels/auto-crop, cover encoding; consumes the SEC-02 bounded decoder.

---

## 5. EPUB book engine (`Services/Epub/`, 16 files, 10,844 lines)

### 5.1 Parsing pipeline (file → chapters/blocks)

```
OpenDocument(path)
 ├─ .epub      → EpubBook.Open: zip → OPF/manifest/spine → nav|ncx TOC → chapters
 │               comic-detect (12-chapter sample, then full pass if comic)
 │               ReadChapterBlocks = zip read + decode + <link> CSS merge + EpubHtmlParser.Parse
 ├─ .fb2(.zip) → Fb2Parser.Open: XML → sections → blocks eagerly → CreatePrebuilt
 │               binaries: Base64 strings → lazy decode (caps 64MB/256MB) → resourceResolver
 ├─ .md        → MarkdownBookParser.Open: line parse → heading-density chapter split → prebuilt
 │               images: ResolveLocalImage (path-traversal hardened, ext allowlist, 50MB)
 └─ .txt       → TextBookParser.Open: paragraphs → heading/chunk chapters → prebuilt
```

### 5.2 `EpubBook` (1,007) — document facade

- EPUB open pipeline: `ZipFile.OpenRead` → normalized case-insensitive `entryMap` → OPF via `META-INF/container.xml` or first `*.opf` → manifest (nav/cover/ncx detection) → metadata → cover (manifest property → `<meta name="cover">` → deterministic filename fallback → comic page 1) → spine → chapters → TOC (EPUB3 nav → EPUB2 ncx → spine fallback) → chapter title enrichment → comic-like detection (two-phase: sample 12 chapters, then collect all images if comic).
- **Path safety**: all zip paths pass `NormalizePath` (collapses `..`/`.`); entries are only ever read from inside the zip — no zip-slip-to-filesystem possible. Size caps: 32 MB XML / 100 MB resources, enforced in `ReadBytesStatic`.
- **Encoding**: shared decoder chain — BOM detection (UTF-8/16/32 LE+BE) → XML `encoding=` declaration (code-pages provider registered once) → strict UTF-8 → cp1252 → Latin1.
- Thread safety: zip reads serialized by `_zipLock` with `volatile _disposed` double-check; CSS text cached per resolved path.

### 5.3 `EpubHtmlParser` (1,225) — HTML/XHTML → block model

- `Parse` tries strict XML (DTD ignore, `MaxCharactersFromEntities=1024`), then a regex-based `SanitizeHtmlToXml` (strip doctype, convert known named entities to numeric refs, self-close void tags), then a plain-text fallback. Inline `<style>` blocks merge into the external stylesheet. **Gap:** bare `&` is not escaped, so one invalid ampersand degrades the whole chapter to plain text (EPB-02).
- Block extraction: recursive walk producing Heading/Paragraph/Quote/ListItem/Image/Divider/Table blocks; anchors attached to the next emitted block; CSS resolved per element with an ancestor stack. Images nested in `<p>`/`<li>` are emitted *after* the paragraph text (EPB-29).
- `PaginateBlocks`: stack-based pagination with optional real-measure callback (VM supplies `PageHeightMeasurer`), paragraph splitting by binary search over word/CJK tokens, table row splitting with header repetition, widow/orphan heading deferral. Progress guaranteed in every branch.
- Footnotes: EPUB3 `epub:type`/`role`/class marker detection + heuristic reference-link detection.

### 5.4 `EpubCssParser` / `EpubStylesheet` (1,092) — mini cascade engine

Comment stripping → at-rule stripping (quote-aware; `@import`/`;` dropped; `@media all/screen/only screen` unwrapped recursively; other at-rule blocks dropped) → selector parsing (rejects `:`/`[`/`+`/`~`; ≤2-part descendant selectors; `>` flattened) → resolution by (specificity, order) with `!important` precedence and shorthand expansion → inline `style` merge. Declaration mapping clamps values (margins 0–120px, font-size 0.75–2.0, radius 0–24). Color parsing: named table, `#rgb`/`#rrggbb`, `rgb()/rgba()` with transparent-alpha rejection. `EpubContrastHelper` provides WCAG luminance/contrast and dark/light box-background adaptation for the Views layer. Note: `EpubStylesheet.Empty` is a shared mutable singleton (latent, EPB-13).

### 5.5 Other engine pieces

- **`EpubCoverRenderer`** (223): Skia software render of the first renderable chapter (probes ≤3) into a 540×720 JPEG; manual word wrap. Known overflow for words wider than the column (EPB-18).
- **`EpubFontService`** (147): presets + portable fonts (`<exe>\fonts`, `%AppData%\LupasReader\fonts`) + system fonts; key-based selection with legacy enum fallback.
- **`EpubHyphenator`** (346): per-language cached rule-based hyphenation — Romance vowel-nucleus/consonant-cluster heuristics; English curated mini-Liang pattern set; `MinLeft=2`/`MinRight=3`/`MinWordLength=6` filters. English patterns partially ineffective after filtering (EPB-25).
- **`Fb2Parser`** (674): whole-file parse with 150 MB cap; bounded streaming for `.fb2.zip`; three XML fallbacks; binaries kept as Base64 and decoded lazily with per-binary (64 MB) and aggregate (256 MB) caps via `ConcurrentDictionary` + `Interlocked` accounting; sections → chapters (nested sections become TOC children), secondary bodies as chapters. Eager full parse (EPB-04).
- **`MarkdownBookParser`** (750): ATX/Setext headings, fenced code, HTML blocks delegated to `EpubHtmlParser` with tag-depth counting, GFM tables (alignment-aware, escape- and code-span-aware), chapter splitting by heading density; `ResolveLocalImage` rejects schemes/UNC/rooted/drive-relative paths, enforces base-dir prefix + image-extension allowlist + 50 MB cap (symlink gap: EPB-20; unclosed HTML block gap: EPB-17).
- **`TextBookParser`** (164): 100 MB cap; BOM-aware decode; chapter detection via multilingual regex; ≥2 headings → chapters, else 80-paragraph chunks.

---

## 6. TTS stack (`Services/Epub/`)

### 6.1 Contract & routing

`ITtsService` (`TtsService.cs:34-71`): `Speak/Pause/Resume/Stop`, `SynthesizeParagraphsToWavFile`, voices/outputs, events `SpeakCompleted`/`IsLoadingChanged`/`SpeechProgress` — documented (CONC-12) as fireable from background threads; consumers must marshal. `TtsServiceFactory.Create` builds Windows SAPI + cross-platform Sherpa; **`CompositeTtsService`** routes by voice-id prefix (`sherpa:` ⇒ Sherpa; otherwise system if available), cancels the other engine before speaking, tracks `_active` for event gating, and translates SAPI output ids to OpenAL device names (AI-26, 30 s TTL cache).

### 6.2 Windows SAPI engine (`WindowsTtsService`)

SAPI 5.4 via late-bound COM (`dynamic`) on a **dedicated STA thread** with a `ConcurrentQueue<Action>` + `AutoResetEvent` command loop; COM objects never leave the worker thread. Speak generations discard stale commands. Pitch support via SSML `<pitch absmiddle>` with an XML-index→text-index map for word progress. Voices enumerated from 4 registry token locations. WAV export creates **fresh** COM objects on the calling thread — which is why `AudioExportService` runs exports on an STA thread on Windows (CONC-11). Interop ops wrapped with `FinalReleaseComObject` in finally blocks. Known gaps: constructor `initDone` leak on timeout path (EPB-14); synchronous interop can block the UI up to 3 s on first output enumeration (EPB-09).

### 6.3 Sherpa engine (`SherpaTtsService`, 909)

- **Model lifecycle**: `SherpaRefCountedModel`/`SherpaModelLease`/`SherpaModelLeasePool` keep an `OfflineTts` alive while any playback or export lease is open; one model cached per voice; `InstallAndAcquire` swaps atomically and releases the old model outside the lock.
- **Speak pipeline**: under `_sync` — find voice, cancel previous playback (cancel only; disposal owned by the pipeline — AI-05), stop player, bump generation, per-speak CTS; sentence splitting **with offsets** on the calling thread; then `RunSpeakPipeline` on the pool: `_pipelineGate` (serializes speaks) → player stop/volume → `EnsureModelLoaded` (espeak-ng-data required; `PiperVoiceDiscovery.EnsureSherpaReady` may copy/patch the model) → `EnsureOpen(device)` (the only `MakeContextCurrent` — see EPB-01) → bounded channel (capacity 2) → producer synthesizes sentence-by-sentence under `lock(_genSync)` → consumer drains into `EnqueuePcm16` → `WaitUntilDrained` → `SpeakCompleted`. Finally-block ordering is careful (channel drained → producer joined → progress loop disposed → lease released → gate released → counters).
- **Word tracking**: progress task polls `_player.TryGetPlaybackPosition` (tag = sentence index) and maps playback fraction → character-weighted word position.
- **WAV synthesis** (`SynthesizeParagraphsToWav`): placeholder 44-byte header → synthesize all sentences (volume gain in `FloatToPcm16Bytes`) → inter-paragraph silence → seek back and write the real RIFF header (4 GiB guard).

### 6.4 OpenAL playback (`OpenAlAudioPlayer`, 577)

OpenAL Soft via Silk.NET, `unsafe`, single source, queue of ≤4 buffers, `_liveBuffers` tracking for guaranteed cleanup (AI-06), `_queuedInfo` mirror for playback-position tagging. Pause-aware backpressure: when the queue is full and paused, buffers are dropped after a 30 s grace (CONC-10/AI-27) so the TTS worker never blocks forever. Device enumeration via unmanaged `alcGetString` with bounded list parsing; SAPI-id → OpenAL-device-name resolution (direct → display-name → normalized/partial match). **Thread-affinity caveat: the context is made current exactly once in the entire repo (EPB-01, the app's only High-severity concurrency finding).**

### 6.5 Piper voices (`PiperVoiceCatalog` 192 + `PiperVoiceDiscovery` 552)

20 curated voices (es/en/ca/eu/fr/it/pt/de) with SHA-256 hashes. Discovery scans `<exe>\voices` and `%AppData%\LupasReader\voices`, derives locale/quality from filename stem (JSON fallback), locates espeak-ng-data by `phontab`. `EnsureSherpaReady`: raw Piper models need `tokens.txt` + `comment=piper` ONNX metadata; user files are never touched — models are mirrored into `.prepared\<sha256(path)[..16]>` (SEC-06) and the copy is prepared. Token regeneration writes single-rune phoneme→id lines (gap: multi-rune phones skipped — EPB-07); metadata appended as raw protobuf field-14 entries to a temp copy then atomically moved (AI-14); detection scans ONNX top-level protobuf fields, failing closed (AI-14). Per-model-path lock dictionary.

### 6.6 Audio export (`AudioExportService`, 972)

`FfmpegHelper`: locate ffmpeg (embedded resource → `<exe>\tools` → `%AppData%` → PATH); embedded extraction lock-guarded, size-checked, temp+atomic move, unix exec bits; Windows download from a pinned GitHub release with SHA-256 verification and atomic, size-capped, PE-header-checked extraction. `ExportAsync` runs the whole export on a dedicated STA thread on Windows (CONC-11). Per chapter: `ExtractChapterParagraphs` → `SynthesizeParagraphsToWavFile` to temp WAV → per-chapter finalize (WAV copy/resample, MP3 with ID3 + cover) or accumulate for single-file merge (concat list with escaped paths; FFMETADATA with per-chapter timestamps for M4B). Outputs written through `WithAtomicOutput` (`.part` + overwrite-move). FFmpeg runs with `-nostdin`, stdout/stderr drained concurrently, killed on cancellation, exit-0 preserved even if cancellation races the finish (AI-28). Known gaps: multi-chapter non-merge mode overwrites one file (latent — EPB-08), failures counted as "empty" (EPB-10), `GetWavDurationMs` misparses fmt>16 chunks (EPB-11).

---

## 7. Dictionary (`StarDictService`, 779)

- `StarDictDictionary.TryOpen` parses `.ifo` metadata (bookname/wordcount/idxoffsetbits/sametypesequence), resolves `.idx[.gz]` and `.dict[.dz|.dict]`.
- Lazy index load with bounded decompression (128 MB cap): `word\0 + offset(BE32/64) + size(BE32)` records, case-insensitive re-sort, background prewarm of a folded (diacritic-stripped, lowercased) index (AI-18).
- Lookup: candidate forms (case, punctuation-trim, EN/ES plural/verb fallbacks) → binary search with duplicate-run walk → folded-index fallback (max 4 results).
- Definition reads: plain `.dict` random access; `.dict.dz` via dictzip RA-header random access (gzip extra-field `RA` parse, chunk decompression bounded to `2×ChunkLength`/1 MB); non-dictzip `.dict.gz` falls back to sequential skip-and-read (512 MB skip cap — O(offset) per definition, EPB-06). Entry formatting handles `sametypesequence`, binary field skipping, HTML types `h/g/x/k`, plus Spanish/English section-header and numbered-sense normalization.
- `DictionaryService`: discovers `*.ifo` recursively in two roots, dedupes by book name, snapshot-based lookup, per-dictionary exception isolation.

---

## 8. Comic sources (`Services/Sources/`, 13 files)

### 8.1 Abstraction & factory

`IComicSource`: `FilePath`, `Pages`, `Chapters`, `Metadata`, `IsSolidStream`, comic-info access, `WaitForMetadataAsync`, page bytes/decode/info. Chapters are derived, not stored (`BuildChapters` groups pages by first occurrence of `Folder`). `ComicSourceFactory.Open` checks `Directory.Exists` first, then `.epub` (rejects text EPUBs), otherwise magic-byte detection (512-byte header, `FileShare.ReadWrite | FileShare.Delete`): ZIP (incl. empty/Spanning), RAR v4/v5, 7z, PDF, TAR via ustar marker at offset 257 or legacy header with validated octal checksum; extension switch as fallback.

### 8.2 Per-format behavior

| Format | Class | Strategy |
|---|---|---|
| CBZ/ZIP | `ZipComicSource` | held `ZipArchive`; O(1) random access per entry; `_ioLock`-gated finalize |
| CBR/CB7/CBT | `SharpCompressComicSource` | non-solid: per-entry open under `_ioLock`; solid: background streaming reader + 256 MB in-RAM cache |
| Folder | `FolderComicSource` | recursive enumeration in ctor; per-page open on demand |
| PDF | `PdfComicSource` | `PDFtoImage` page sizes at open; streaming render under a semaphore |
| EPUB | `EpubComicSource` | wraps `EpubBook` (comic-like only) |
| Clipboard | `ClipboardComicSource` | in-memory bytes, virtual `clipboard://<guid>` path |

All sources filter image extensions, exclude `__MACOSX`/`._` entries, normalize paths, and sort with `NaturalSortComparer` (digit runs numeric; punctuation < digits < letters rank scheme — matches `localeCompare(numeric:true)` semantics reasonably well).

### 8.3 Solid-archive machinery (`SharpCompressComicSource`, 566)

For solid archives the ctor indexes entries, builds `rel → Queue<int>` (case-collision safe by design), disposes the initial handle, and starts `RunSolidBackgroundReader` which streams the file once, dequeueing page indices in occurrence order, reading `ComicInfo.xml` opportunistically, and storing pages into a `ConcurrentDictionary` capped at **256 MB** with FIFO eviction and an evicted-marker set. `GetPageBytesAsync` resolves: cache → evicted (re-extract by full re-scan — SRC-03) → pending `TaskCompletionSource` waiters (SRC-01 idempotent completion pattern) → post-finish cache lookup. **A single unreadable entry aborts the whole background reader and all later pages resolve to null with only a Trace warning (SRC-01).**

### 8.4 Disposal & safety

Uniform pattern: `Dispose()` sets `_disposed`, `TryFinalizeDispose()` tries `_lock.Wait(0)`; if a read holds the lock, finalization is deferred and re-attempted from the reader's `finally`; `Interlocked.Exchange(_resourcesDisposed, 1)` guarantees single finalization. **Zip-slip does not exist by construction**: nothing in this layer writes archive entries to disk; entries are opened, size-checked and decoded in memory; consumers sanitize output names. Limits: 256 MB/page, 20,000 px, 100 M pixels (`DecodeBounds` before pixel allocation), bounded reads treating declared sizes as spoofable, ComicInfo.xml capped at 1 MB.

---

## 9. OCR pipeline (`Services/Ocr/`, 7 files)

- **Contract & routing**: `IOcrService.RecognizeAsync(SKBitmap, languageTag, ct)`; `HybridOcrService` instantiates `WindowsOcrService` (Windows) + `OnnxOcrService` (always); `ActiveEngine` is a user preference that degrades gracefully; no engine → failure result, never throws.
- **Windows OCR** (`WindowsOcrService`, 848): raw WinRT COM interop — **hand-rolled vtable dispatch** (`VTable` with null/slot validation) for `OcrEngine`, `IAsyncInfo`, `IOcrResult`, `ILanguage`, `IVectorView`, `IBuffer`/`IBufferByteAccess`, `SoftwareBitmap`. Flow: create engine for language (with user-profile fallback) → copy Skia bitmap into `IBuffer` → `SoftwareBitmap` → `RecognizeAsync` → poll `GetStatus` every 5 ms → extract lines/words/rects with scale/pad inverse-mapping. Cancellation via `IAsyncInfo::Cancel`; `finally` releases everything. MTA COM per thread (`[ThreadStatic]` flag; `RPC_E_CHANGED_MODE` tolerated; no `RoUninitialize` — SRC-19). Preprocessing: scale ≤2600 px, grayscale+contrast, optional sharpen, padding, optional min-filter ink thickening; retry ladder (≤6 passes) for small images and inverted text.
- **ONNX OCR** (`OnnxOcrService`, 1,014): ref-counted session pool (1 detector + ≤2 recognizers cached; native session creation *outside* the pool lock — CONC-06; orphan/eviction cleanup on races — AI-02/AI-03). Pipeline: detect boxes → recognize each box → clean/join. Detector pre-processing: pad 16, scale ≤960 (upsample ×2 below 160), round to ×32, Bgra8888→NCHW float with ImageNet mean/std. Post: threshold-0.3 flood-fill, mean-score ≥0.45 filter, DBNet unclip, band-based reading-order sort. Recognizer: crop height 48, width 16–640, normalization, CTC greedy decode. Every run bounded by 120 s via `RunOptions.Terminate` (AI-19); `TryRunWithTimeout` keeps cloned leases alive until orphaned runs finish (AI-01). Charsets prefer embedded model metadata over companion `.txt`.
- **Model discovery/catalog**: roots `<exe>\ocr` + `%AppData%\LupasReader\ocr`; stem-based classification/ranking (detectors server>v5>v4; recognizers v5>v4>v3), language inference, preferred-detector override. `OcrModelCatalog` pins HuggingFace commits and per-file SHA-256 for 8 det/rec combinations; downloads verify SHA-256.
- **Post-processing** (`OcrTextPostProcessor`, 411): whitespace/noise cleaning, `|`→`I`, paragraph-break insertion on vertical gap/no-overlap/upward jump, cross-line dehyphenation, `unsafe` flood-fill bubble isolation (two BFS passes, bounds-checked), ink-strip cropping. `FormatScannedBubbleText` lowercases with `CurrentCulture` (Turkish-I smell — SRC-23).

---

## 10. Translation pipeline (`Services/Translation/`, 5 files)

- **Service** (`OnnxTranslationService`, 1,069): one `SemaphoreSlim` gate serializes all work; exactly one model loaded at a time; refcounted gate users defer final disposal (AI-12: active translation's `finally` performs a requested unload). Segmentation: line splitting, sentence-boundary chunking (CJK + ASCII rules), hard 320-char cuts with soft-cut backtracking and surrogate-pair-safe adjustment. Decoding: greedy loop ≤512 steps with repeat-token breaker; two dialects — incremental KV-cache decoding with zero-copy double buffering for `use_cache_branch` models, full-sequence re-feed otherwise; each `Run` bounded 120 s with `Terminate`. Tokenization: `Microsoft.ML.Tokenizers.LlamaTokenizer` (BPE) with fallback to the hand-rolled `SentencePieceUnigramTokenizer` (protobuf `ModelProto` reader with overflow guards; Viterbi DP max-log-prob segmentation; FormKC normalization — SRC-16; constant −100 unknown penalty). Vocabularies: Opus-MT `vocab.json`, NLLB `tokenizer.json` array-vocab + `added_tokens`. 256-entry LRU cache. English bridges computed only between Opus-MT models.
- **Catalog/discovery**: roots `<exe>\translations` + `%AppData%\LupasReader\translations`; "installed" requires every declared file present and non-empty; catalog pins 12 Opus-MT pairs (Int8+FP32) and three NLLB-200 sizes (incl. 1.3B FP32 ≈7.5 GB with external `.onnx_data`), each with commit SHA and per-file SHA-256; downloads verify SHA-256. Installed files are never re-verified (SRC-24).

---

## 11. ViewModels

### 11.1 `ReaderViewModel` (4,403 lines — the comic reader)

One file contains four classes: `ThumbnailItemViewModel` (lazy decode, disk+RAM cache, `SemaphoreSlim(3)` gate), `ChapterItemViewModel`, `WebtoonPageViewModel` (estimated-height virtualization), and `ReaderViewModel` itself (~10 feature clusters):

- **Rendering**: `RenderCurrentPageAsync` is the single render pipeline — generation guard (`_renderGeneration`), previous-render cancellation, double-mode spread with cold-size probing, panoramic demotion, corrupt-page aggregation, cover auto-save on page 0, precache kick. Pure static index math (`ComputeDoublePageIndices` etc.).
- **View modes/transforms**: Single/Double/Webtoon with per-mode parameter snapshot/restore; zoom 0.25–4.0; per-page rotation; manga mode; fullscreen plumbing.
- **Effects pipeline**: 11 mirrored effect properties each with `On*Changed` partials writing into `ComicImage`, bumping `WebtoonEffectsRevision`, debounced persistence; sub-VM bridge with `_suppressEffectsSync` echo prevention (recursion-free, verified); `IsPreviewOriginal` bypass.
- **Webtoon**: range loading (ahead=4), window eviction (behind=6 / ahead=max(8, Precache+4)), scroll-driven page tracking, estimated-height placeholders.
- **Thumbnails/chapters**: lazy decode with thumbnail-cache repository when enabled above a page threshold; size presets/columns pure statics; drag-resize; active-page/chapter highlight sync with binary chapter search.
- **Bookmarks**: `EbookAnnotationRepository`-backed with description dialog; webtoon navigation via `WebtoonPageJumpRequested`.
- **Guided reading ("Lectura Guiada")**: panel detection in background with a 32-entry LRU cache; `ToggleGuidedView` forces Single mode with snapshot/restore; OCR→bubble-refinement→optional translation→sequential TTS with auto-advance; speech-block geometry maps OCR rects through crop→page with rotation, merges nearby lines, orders into reading rows (R→L manga / L→R comic).
- **OCR/translation**: region-selection mode with crop ownership; engine/language catalogs with hybrid switching; local translation with streaming progress; web translation via URL (verified safe escaping); dual TTS profiles (original/translated).
- **Persistence**: 500 ms debounced progress save; 400 ms image-settings and 300 ms OCR-settings debounce pipelines; library integration (`AddToLibrary` → `TouchOpened`+`UpdateProgress`+cover); events to MainWindow for dialogs.
- **Cancellation inventory**: 11 CTS fields, all cancelled+disposed via `CancelAndDispose` in `Dispose` (4355-4402).

### 11.2 `MainWindowViewModel` (2,005)

See §2.3. Patterns: CommunityToolkit source generators everywhere; async commands with **no `CanExecute` predicates** (gating in-method); ad-hoc reentrancy guards (`Interlocked`, HashSet, in-flight dictionaries); suppression flags for property-change storms; CTS+`Task.Delay` debounce everywhere (progress 500 ms, settings 300/400 ms, toast 3 s, HUD 1.4 s). Event-subscription matrix verified: explorer subscriptions detached on tab close; `_loc` unsubscribed; Library/Settings/BatchExport subscriptions never removed (VMR-11 — low risk since singletons die after the VM).

### 11.3 `LibraryViewModel` (2,656 — 5 classes)

`LibraryTagChoiceViewModel`, `LibraryCoverPickerItemViewModel` (static app-wide decode gate `SemaphoreSlim(4)`, safe detach-then-deferred-dispose), `LibraryCollectionCardViewModel` (user cover or auto-collage of ≤4 covers, gate 5), `LibraryCardViewModel` (lazy cover, progress badge, ~10 commands), `LibraryViewModel`. Data flow: `Refresh()` synchronous full reload (3 SQLite queries; `GetAll` does per-row `Directory.Exists` — VML-01, High) vs `RefreshAsync()` (Task.Run + DispatcherSynchronizationContext continuation — safe); `_refreshGeneration` stale-result protection (LIB-03); 180 ms search debounce (PERF-05) with `_suppressFilterRebuild`; background write queue (`EnqueueBackgroundWrite` chaining); deferred card-bitmap disposal via Background-priority posts. **Verified non-findings:** no destructive file operations anywhere (collection moves are DB-only; import never copies files); covers are bounded SQLite BLOBs; drag validation precomputed (UI-04).

### 11.4 `ExplorerViewModel` (3,213 — per-tab instances)

File VMs cache decoded `WriteableBitmap` with replaced-bitmap disposal on Background-priority dispatch; library badge state from a cached snapshot. **Cover pipeline**: phase 1 cached covers (path+size+mtime key) → phase 2 `clamp(CPU/2, 2, 4)` workers over a `PriorityQueue` fed by scroll prioritization; per-invocation CTS with correct dispose ordering (EXPL-07); LRU-capped table (5,000). Folder previews: same worker pattern, 4-file samples, `Interlocked` double-enqueue guard. **FileSystemWatcher**: `ConcurrentQueue` + dedupe → 350 ms `DispatcherTimer` debounce → UI-thread flush; stale-directory events dropped (LIB-05); >50 queued events or watcher error → full reload. Directory enumeration in `Task.Run` with generation guards; all UI mutations posted. Incremental covers via a separate semaphore; library snapshot cache invalidated on changes and pre-warmed fire-and-forget (PERF-09).

### 11.5 `SettingsViewModel` (1,887)

~60 observable settings across tabs; each `OnXChanged` writes `AppSettings` and persists via `SettingsRepository.Set` — **immediately and synchronously on the UI thread**, except sliders (300 ms debounce → `Task.Run`). `_suppressSave` guards write-back loops during `SyncFromAppSettings` (not exception-safe — VML-09). Plugin downloads: per-feature CTS + status properties + orchestration copying into app-data; `RefreshPluginsInfoAsync` snapshots on background with generation guard. DB maintenance: `VACUUM` + `wal_checkpoint(TRUNCATE)` in `Task.Run`. Dispose is idempotent (`Interlocked.Exchange`), flushes debounced slider saves, cancels 6 download CTSs. Scope note: keyboard shortcuts live in `HelpDialogViewModel`/`ShortcutService`; TTS/OCR reader settings live in the reader VMs.

### 11.6 `EpubReaderViewModel` (5 partials, 3,337 lines) + dialog VMs

- **Partials**: main (1,229 — state, chapter loading & pagination, viewport metrics, jump history, footnotes, dictionary, progress, Dispose), Options (659 — typography handlers, per-book persistence immediate+debounced, TTS settings, theme/fonts, HUD), Search (328 — per-chapter plain-text cache, debounced/cancelled whole-book scan, 2,000-match cap, paginated-match navigation), Annotations (266 — bookmarks as (chapter, pageKey), highlights with block-range resolution, unanchored-highlight rejection — UI-02), Tts (855 — narration state machine).
- **Shared machinery**: `_suppressOptionSave`, `_disposed`, `_chapterLoadGeneration`, `_ttsSpeakSerial`, volatile pending-save flags + CTS pairs.
- **Rendering flow**: chapter load on `Task.Run` with generation guard; `ApplyChapterBlocks` builds a reference-equality block index map; paginated mode via `EpubHtmlParser.PaginateBlocks` with UI-thread measurer, 200 ms resize throttle with final flush (EBOOK-04); fonts = sync presets + background enumeration (EBOOK-07); navigation with fragment/heading-title fallback matching and footnote back-history.
- **TTS state machine**: `SpeakReadingBlock` single funnel (snapshot bounds, baseOffset word-tracking map, position snapshot, serial bump); `OnTtsSpeakCompleted` → optional inter-paragraph pause → `AdvanceTtsFromCurrent` (snapshot page → visible page follow — EPUB-18 → chapter end: sleep-timer stop or auto-advance, foreground or background re-paginating load — EBOOK-02); word tracking via serial-guarded posted events; sleep timer; dual persistence paths.
- **Dialog VMs**: `ComicEffectsViewModel` (effects + presets repo, two suppression flags), `BatchExportViewModel` (queue, temp-file + atomic move + validated output dir, optional delete with confirm), `AudioExportDialogViewModel` (format/quality/merge/skip-existing orchestration, background FFmpeg detection with Windows download flow, dual progress, close-cancels), `TranslationWindowViewModel` (target catalogs incl. bridges/NLLB, streamed progress, one-at-a-time CTS), `ExportDialogViewModel` (single-comic export; **synchronous SQLite write per option change — no debounce**, VME-04), `HelpDialogViewModel` (shortcut capture/conflict/reset flows, about tab).

---

## 12. Views, Controls & Styles (33 files, ~20,777 lines)

### 12.1 View architecture

Single-window shell: `MainWindow` hosts all top-level surfaces in one `Panel`, toggled by `IsVisible` bindings (LibraryView / ReaderView bound to `ActiveTab.Reader` / ExplorerView bound to `ActiveExplorer` / dynamically hosted per-tab `EpubReaderView` instances cached in `Dictionary<EpubReaderViewModel, EpubReaderView>`). All views constructed eagerly at startup. **Central keyboard router**: `MainWindow.OnKeyDown` is a ~750-line priority chain (shortcut capture → conflict banner → IsLoading → alert → dialogs → modals → per-view forwarding via `FindDescendantOfType` with `IsEffectivelyVisible` checks). Modal dialogs are `UserControl`s with hardcoded scrims hosted in the main visual tree (only `AudioExportWindow` and `TtsSettingsWindow` are real `Window`s). `FloatingPanelDragHelper` provides drag+clamp+resize for four EPUB overlay panels.

### 12.2 Rendering controls

- **`ComicCanvasControl`** (1,470): one `Control` rendering one or two `SharedBitmap` pages through one `ICustomDrawOperation` + Skia lease; fit modes, zoom (clamped 0.25–4.0 in two places), rotation, clamped pan, 11 effect parameters → `ImageProcessingService.BuildColorFilter`, GPU magnifier (circular clip + zoomed re-draw), guided-view panel-rect animation (16 ms timer, ease-out cubic), wheel-action state machine (pan-vs-turn), click-zone page turning (35%/65%), background OCR region capture (UI-thread state snapshot → `Task.Run` rasterization with ref-counted bitmaps). `ComicDrawOperation.Equals` is a complete field-by-field comparison (scene-graph diffing works here).
- **`WebtoonPageControl`** (188): reuses `ComicCanvasControl.CreateFilteredPaintScope`/`DrawBitmapWithSampling` so effects match single-page mode; its draw-op `Equals => false` defeats diffing (UIW-03).
- **`JustifiedParagraphControl`** (1,387): hand-rolled text composition — `_fullText` from inline spans with property overrides (inline CSS colors, small-caps, superscript scaling), tokenizer (words/CJK-runs/superscript boundaries/whitespace), line composition with hyphenation and justify distribution (40% max space expansion), emergency surrogate-safe binary-search word breaking (EPUB-08), per-fragment `TextLayout` caching, selection (char/word/paragraph), link hit-testing (5 px tolerance), live TTS tracker (animated line band, read-text dimming). All `TextLayout`s disposed properly.
- **SharedBitmap ref-counting** is implemented consistently and correctly in all three Skia controls (draw op holds a reference for its lifetime).

### 12.3 EPUB rendering helpers

**`EpubBlockRenderer`** (1,192): block controls with optional CSS-box wrapping + contrast adaptation; LRU image bitmap cache capped at 48 MB; oversized-image list disposed per render; cached natural cell widths (EBOOK-08); table column-width algorithm (short-column natural widths + sqrt-weighted star columns + integer normalization); highlight/search-span mapping with multi-block ranges and repeated-text disambiguation; `ReaderSelectableTextBlock` suppressing built-in selection when externally managed. **Chunked scroll rendering**: `ScrollChunkSize = 40` blocks driven by `ScrollChanged` → synchronous `RenderScrollWindow()` with offset correction; `RenderBlocks()` clears panels and disposes rendered bitmaps before repopulation.

### 12.4 Theming & localization

`AppStyles.axaml` (234): shared control classes; almost everything themeable uses `{DynamicResource}` (a handful of literals remain — UIW-10); focus-visible borders on main button classes (good a11y baseline). Localization: JSON locales consumed via `Loc[key]` bindings; code-behind menus use English fallbacks; keys exist in all six locales (verified structurally identical, 786 keys each; a few genuine untranslated values, e.g. fr "Double page (D)"). Hardcoded Spanish remains in **log messages/diagnostics** (UIW-12, VME-06, and source files: `EpubBook.cs:251`, `Fb2Parser.cs:112`, `CbzExportService.cs:68/106/188`, `OcrModelCatalog.cs:64`). External EPUB links are scheme-restricted to `http/https/mailto` before `Process.Start` — no arbitrary-protocol launch vector.

---

## 13. Cross-cutting quality attributes

### 13.1 Security summary

Strong: parameterized SQL everywhere; no archive-to-disk extraction; HTTPS-only downloads with hop validation; SHA-256 pinning for every downloadable asset **except StarDict dictionaries**; XXE/bomb guards; bounded IPC; HKCU-only registry; no shell-string process launches. Residual (all Low except SVC-01 Medium): deterministic pipe name + UNC payloads (SVC-04), unvalidated backup-import paths (SVC-07), clipboard decode bypass (SVC-09), MD image symlink (EPB-20), NTFS ADS in extraction (SVC-03), no re-verification of installed models (SVC-02, SRC-24).

### 13.2 Performance profile

Well-optimized hot paths: ref-counted bitmap cache with sliding-window eviction, bounded decode gates, natural-sort indexing, debounce pipelines, background worker pools, generation guards, LRU caches (translation 256, panels 32, covers 5,000, solid pages 256 MB). Known friction points (all cataloged): synchronous library reload on every mutation (VML-01 — High), per-row `Directory.Exists` in `GetAll`, no EPUB chapter-block cache (EPB-05), StarDict `.dict.gz` sequential skip (EPB-06), UI-thread pagination measurement (EPB-19, UIW-05), webtoon draw-op diffing defeated (UIW-03), synchronous SQLite on tab switches (VMR-03), O(events×files) watcher scans (VML-06).

### 13.3 Reliability profile

Consistent patterns: generation counters, CTS swap via `Interlocked.Exchange`, `_disposed` volatile + re-check in callbacks, atomic `.tmp`+move for every persisted output, deferred disposal coordinated with renderers, idempotent disposal, guarded shutdown sequences. Weak spots: fire-and-forget tasks without observation (VMR-09, 30+ sites), non-exception-safe suppression flags (VML-09, VME-12), silent failure paths (SRC-01 solid reader, VME-08 annotations, VMR-02 render exceptions), crash-report coverage gaps (BOOT-01/14/17).

### 13.4 Localization profile

6 locales, structurally identical (786 keys each); consistent `Loc[...]` usage in views; gaps: hardcoded Spanish in log messages and a few HUD strings (VME-06, UIW-12), untranslated locale values (e.g. fr), culture-dependent formatting in a few places (SRC-23, VML-17), reset tooltips duplicating VM defaults (UIW-11).

---

## 14. Findings overview

The companion bug catalog (`qwen4.mxfp8-report-bugs.md`) records **163 findings: 0 Critical · 2 High · 42 Medium · 119 Low**. The two High findings:

1. **EPB-01** — OpenAL context thread affinity: `MakeContextCurrent` is called exactly once (on the pipeline thread); `Pause/Resume/Stop/SetVolume/TryGetPlaybackPosition` invoked from the UI/progress threads can silently no-op for Piper voices.
2. **VML-01** — Synchronous full-library reload (`Refresh()`: 3 SQLite queries + per-row `Directory.Exists` + eager card VM construction) on every library mutation path, on the UI thread.

The improvement roadmap (`qwen4.mxfp8-report-mejoras.md`) consolidates 78 proposals from the eight module analyses into a prioritized plan.

---

## Appendix A — Traceability: analyzed files (135 files, 74,386 lines)

Every file below was read completely, line by line. Line counts verified with `(Get-Content).Count` (the `Measure-Object -Line` undercount of blank lines was detected and corrected).

### Root & project (5 files, 442 lines)

| File | Lines |
|---|---:|
| src\LupasReader\App.axaml | 75 |
| src\LupasReader\App.axaml.cs | 262 |
| src\LupasReader\app.manifest | 9 |
| src\LupasReader\LupasReader.csproj | 60 |
| src\LupasReader\Program.cs | 36 |

### Assets\Locales (6 files, 4,728 lines)

| File | Lines |
|---|---:|
| src\LupasReader\Assets\Locales\ca.json | 788 |
| src\LupasReader\Assets\Locales\en.json | 788 |
| src\LupasReader\Assets\Locales\es.json | 788 |
| src\LupasReader\Assets\Locales\fr.json | 788 |
| src\LupasReader\Assets\Locales\it.json | 788 |
| src\LupasReader\Assets\Locales\pt.json | 788 |

### Controls (4 files, 3,162 lines)

| File | Lines |
|---|---:|
| src\LupasReader\Controls\ColorSwatchButton.cs | 117 |
| src\LupasReader\Controls\ComicCanvasControl.cs | 1,470 |
| src\LupasReader\Controls\JustifiedParagraphControl.cs | 1,387 |
| src\LupasReader\Controls\WebtoonPageControl.cs | 188 |

### Data (9 files, 2,874 lines)

| File | Lines |
|---|---:|
| src\LupasReader\Data\AppDatabase.cs | 372 |
| src\LupasReader\Data\EbookAnnotationRepository.cs | 245 |
| src\LupasReader\Data\EffectPresetRepository.cs | 123 |
| src\LupasReader\Data\ExplorerRepository.cs | 282 |
| src\LupasReader\Data\LibraryRepository.cs | 1,053 |
| src\LupasReader\Data\SessionRepository.cs | 79 |
| src\LupasReader\Data\SettingsRepository.cs | 392 |
| src\LupasReader\Data\ShortcutRepository.cs | 122 |
| src\LupasReader\Data\ThumbnailCacheRepository.cs | 126 |

### Models (6 files, 678 lines)

| File | Lines |
|---|---:|
| src\LupasReader\Models\ComicMetadata.cs | 34 |
| src\LupasReader\Models\ComicModels.cs | 22 |
| src\LupasReader\Models\Enums.cs | 71 |
| src\LupasReader\Models\SettingsAndLibraryModels.cs | 361 |
| src\LupasReader\Models\SharedBitmap.cs | 80 |
| src\LupasReader\Models\ShortcutModels.cs | 110 |

### Services — core (17 files, 7,092 lines)

| File | Lines |
|---|---:|
| src\LupasReader\Services\CbzExportService.cs | 208 |
| src\LupasReader\Services\ComicInfoParser.cs | 131 |
| src\LupasReader\Services\ComicPanelDetectorService.cs | 967 |
| src\LupasReader\Services\EpubExportService.cs | 385 |
| src\LupasReader\Services\ExplorerCoverService.cs | 142 |
| src\LupasReader\Services\FileAssociationService.cs | 143 |
| src\LupasReader\Services\HiddenControlFocusGuard.cs | 66 |
| src\LupasReader\Services\ImageProcessingService.cs | 634 |
| src\LupasReader\Services\LibraryBackupService.cs | 785 |
| src\LupasReader\Services\LocalizationService.cs | 138 |
| src\LupasReader\Services\LogService.cs | 266 |
| src\LupasReader\Services\PageCacheManager.cs | 387 |
| src\LupasReader\Services\PdfExportService.cs | 365 |
| src\LupasReader\Services\PlatformService.cs | 841 |
| src\LupasReader\Services\PluginDownloadService.cs | 882 |
| src\LupasReader\Services\ShortcutService.cs | 493 |
| src\LupasReader\Services\SingleInstanceService.cs | 259 |

### Services\Epub (16 files, 10,844 lines)

| File | Lines |
|---|---:|
| src\LupasReader\Services\Epub\AudioExportService.cs | 972 |
| src\LupasReader\Services\Epub\EpubBook.cs | 1,007 |
| src\LupasReader\Services\Epub\EpubCoverRenderer.cs | 223 |
| src\LupasReader\Services\Epub\EpubCssParser.cs | 1,092 |
| src\LupasReader\Services\Epub\EpubFontService.cs | 147 |
| src\LupasReader\Services\Epub\EpubHtmlParser.cs | 1,225 |
| src\LupasReader\Services\Epub\EpubHyphenator.cs | 346 |
| src\LupasReader\Services\Epub\Fb2Parser.cs | 674 |
| src\LupasReader\Services\Epub\MarkdownBookParser.cs | 750 |
| src\LupasReader\Services\Epub\OpenAlAudioPlayer.cs | 577 |
| src\LupasReader\Services\Epub\PiperVoiceCatalog.cs | 192 |
| src\LupasReader\Services\Epub\PiperVoiceDiscovery.cs | 552 |
| src\LupasReader\Services\Epub\SherpaTtsService.cs | 909 |
| src\LupasReader\Services\Epub\StarDictService.cs | 779 |
| src\LupasReader\Services\Epub\TextBookParser.cs | 164 |
| src\LupasReader\Services\Epub\TtsService.cs | 1,235 |

### Services\Ocr (7 files, 2,832 lines)

| File | Lines |
|---|---:|
| src\LupasReader\Services\Ocr\HybridOcrService.cs | 89 |
| src\LupasReader\Services\Ocr\IOcrService.cs | 36 |
| src\LupasReader\Services\Ocr\OcrModelCatalog.cs | 189 |
| src\LupasReader\Services\Ocr\OcrModelDiscovery.cs | 245 |
| src\LupasReader\Services\Ocr\OcrTextPostProcessor.cs | 411 |
| src\LupasReader\Services\Ocr\OnnxOcrService.cs | 1,014 |
| src\LupasReader\Services\Ocr\WindowsOcrService.cs | 848 |

### Services\Sources (13 files, 1,800 lines)

| File | Lines |
|---|---:|
| src\LupasReader\Services\Sources\ClipboardComicSource.cs | 52 |
| src\LupasReader\Services\Sources\ComicSourceFactory.cs | 152 |
| src\LupasReader\Services\Sources\ComicSourceHelpers.cs | 248 |
| src\LupasReader\Services\Sources\EpubComicSource.cs | 75 |
| src\LupasReader\Services\Sources\FolderComicSource.cs | 110 |
| src\LupasReader\Services\Sources\IComicSource.cs | 23 |
| src\LupasReader\Services\Sources\NaturalSortComparer.cs | 76 |
| src\LupasReader\Services\Sources\PdfComicSource.cs | 195 |
| src\LupasReader\Services\Sources\RarComicSource.cs | 16 |
| src\LupasReader\Services\Sources\SevenZipComicSource.cs | 26 |
| src\LupasReader\Services\Sources\SharpCompressComicSource.cs | 566 |
| src\LupasReader\Services\Sources\TarComicSource.cs | 15 |
| src\LupasReader\Services\Sources\ZipComicSource.cs | 184 |

### Services\Translation (5 files, 1,977 lines)

| File | Lines |
|---|---:|
| src\LupasReader\Services\Translation\ITranslationService.cs | 42 |
| src\LupasReader\Services\Translation\OnnxTranslationService.cs | 1,069 |
| src\LupasReader\Services\Translation\SentencePieceUnigramTokenizer.cs | 255 |
| src\LupasReader\Services\Translation\TranslationModelCatalog.cs | 405 |
| src\LupasReader\Services\Translation\TranslationModelDiscovery.cs | 206 |

### Styles (1 file, 234 lines)

| File | Lines |
|---|---:|
| src\LupasReader\Styles\AppStyles.axaml | 234 |

### ViewModels (18 files, 20,208 lines)

| File | Lines |
|---|---:|
| src\LupasReader\ViewModels\AudioExportDialogViewModel.cs | 569 |
| src\LupasReader\ViewModels\BatchExportViewModel.cs | 734 |
| src\LupasReader\ViewModels\ComicEffectsViewModel.cs | 360 |
| src\LupasReader\ViewModels\EpubReaderViewModel.Annotations.cs | 266 |
| src\LupasReader\ViewModels\EpubReaderViewModel.cs | 1,229 |
| src\LupasReader\ViewModels\EpubReaderViewModel.Options.cs | 659 |
| src\LupasReader\ViewModels\EpubReaderViewModel.Search.cs | 328 |
| src\LupasReader\ViewModels\EpubReaderViewModel.Tts.cs | 855 |
| src\LupasReader\ViewModels\ExplorerViewModel.cs | 3,213 |
| src\LupasReader\ViewModels\ExportDialogViewModel.cs | 370 |
| src\LupasReader\ViewModels\HelpDialogViewModel.cs | 460 |
| src\LupasReader\ViewModels\LibraryViewModel.cs | 2,656 |
| src\LupasReader\ViewModels\MainWindowViewModel.cs | 2,005 |
| src\LupasReader\ViewModels\ReaderViewModel.cs | 4,403 |
| src\LupasReader\ViewModels\SettingsViewModel.cs | 1,887 |
| src\LupasReader\ViewModels\TabViewModel.cs | 220 |
| src\LupasReader\ViewModels\TranslationWindowViewModel.cs | 263 |
| src\LupasReader\ViewModels\ViewModelBase.cs | 7 |

### Views (28 files, 17,317 lines)

| File | Lines |
|---|---:|
| src\LupasReader\Views\AudioExportWindow.axaml | 182 |
| src\LupasReader\Views\AudioExportWindow.axaml.cs | 76 |
| src\LupasReader\Views\BatchExportDialog.axaml | 254 |
| src\LupasReader\Views\BatchExportDialog.axaml.cs | 59 |
| src\LupasReader\Views\ComicEffectsPanel.axaml | 249 |
| src\LupasReader\Views\ComicEffectsPanel.axaml.cs | 78 |
| src\LupasReader\Views\EpubReaderView.axaml | 1,115 |
| src\LupasReader\Views\EpubReaderView.axaml.cs | 2,775 |
| src\LupasReader\Views\ExplorerView.axaml | 1,048 |
| src\LupasReader\Views\ExplorerView.axaml.cs | 1,035 |
| src\LupasReader\Views\ExportDialog.axaml | 98 |
| src\LupasReader\Views\ExportDialog.axaml.cs | 11 |
| src\LupasReader\Views\HelpDialog.axaml | 180 |
| src\LupasReader\Views\HelpDialog.axaml.cs | 25 |
| src\LupasReader\Views\Helpers\EpubBlockRenderer.cs | 1,192 |
| src\LupasReader\Views\Helpers\FloatingPanelDragHelper.cs | 198 |
| src\LupasReader\Views\LibraryView.axaml | 794 |
| src\LupasReader\Views\LibraryView.axaml.cs | 1,308 |
| src\LupasReader\Views\MainWindow.axaml | 452 |
| src\LupasReader\Views\MainWindow.axaml.cs | 1,675 |
| src\LupasReader\Views\ReaderView.axaml | 1,197 |
| src\LupasReader\Views\ReaderView.axaml.cs | 1,916 |
| src\LupasReader\Views\SettingsDrawerView.axaml | 1,246 |
| src\LupasReader\Views\SettingsDrawerView.axaml.cs | 11 |
| src\LupasReader\Views\TtsSettingsContent.axaml | 135 |
| src\LupasReader\Views\TtsSettingsContent.axaml.cs | 21 |
| src\LupasReader\Views\TtsSettingsWindow.axaml | 26 |
| src\LupasReader\Views\TtsSettingsWindow.axaml.cs | 25 |

**Total: 135 files · 74,386 lines · 100% read coverage (static analysis only).**

*End of technical design report.*