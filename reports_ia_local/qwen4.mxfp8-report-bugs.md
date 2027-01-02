# LupasReader — Bug & Risk Catalog

**Model:** qwen4 (mxfp8) · **Date:** 2027-01-02 · **Scope:** `src/LupasReader` only (135 files, 74,386 lines) · **Method:** exhaustive static analysis, line-by-line; every finding verified against the actual code before inclusion. No builds executed.

---

## 1. Methodology & definitions

**Severity rubric**

| Severity | Definition |
|---|---|
| Critical | Crash, data loss, or data corruption in realistic use |
| High | Major feature broken or system-wide freeze |
| Medium | Edge-case defect, performance defect, or hardening gap |
| Low | Code smell, latent hazard, minor inconsistency |

**Status**

- **CONFIRMED** — defect or provably suboptimal behavior visible in the code.
- **RISK** — plausible defect depending on runtime conditions not fully reproducible statically.

**Type categories:** correctness · concurrency · performance · security · data-integrity · resource-leak · UI/UX · i18n · robustness · maintainability.

**Important context:** the codebase carries explicit fix-tag comments from prior hardening passes (SHL-14, HIG-01/02, CONC-04/06/07/10/11/12, SRC-01/02/03, AI-01…AI-28, DAT-01…DAT-18, PERF-01…PERF-10, EXP-01/02, SEC-01…SEC-15, EBOOK-01…EBOOK-08, LIB-03…LIB-06, UI-02…UI-05, PERS-01). Already-fixed issues are **not** re-reported; several verified non-issues are listed in §3.

## 2. Findings tally

**Total: 163 findings — 0 Critical · 2 High · 42 Medium · 119 Low.**

| Module (analysis) | Critical | High | Medium | Low | Total |
|---|---:|---:|---:|---:|---:|
| Bootstrap / Models / Data — `BOOT` | 0 | 0 | 3 | 14 | 17 |
| EPUB engine & TTS stack — `EPB` | 0 | 1 | 9 | 19 | 29 |
| Core services — `SVC` | 0 | 0 | 1 | 10 | 11 |
| Comic sources / OCR / Translation — `SRC` | 0 | 0 | 5 | 19 | 24 |
| Reader & shell ViewModels — `VMR` | 0 | 0 | 7 | 16 | 23 |
| Library / Explorer / Settings VMs — `VML` | 0 | 1 | 7 | 12 | 20 |
| EPUB VMs & dialogs — `VME` | 0 | 0 | 4 | 15 | 19 |
| Views / Controls / Styles — `UIW` | 0 | 0 | 6 | 14 | 20 |
| **Total** | **0** | **2** | **42** | **119** | **163** |

---

## 3. Verified false positives & documented non-issues (excluded)

The following were investigated and **excluded** from the catalog — future reviewers should not re-flag them:

1. **`.Result` blocking usages (4 sites)** — all guarded by completion checks; verified safe.
2. **Mutable statics (19 sites)** — all benign (caches, cursors, comparison utilities).
3. **`async void` (9 sites)** — all standard Avalonia event handlers (the framework pattern).
4. **`EpubExportService.SanitizeXml` L372 `XmlConvert.IsXmlSurrogatePair(s[i+1], c)`** — argument order is **correct**: the BCL signature is `IsXmlSurrogatePair(char lowChar, char highChar)` (confirmed against dotnet/runtime source, Microsoft Learn, and empirically). A one-line comment is recommended so it is not "fixed" into a real bug.
5. **SAPI `<silence msec="..."/>` in `WindowsTtsService.SynthesizeParagraphsToWavFile`** — documented SAPI 5.4 XML tag; not a bug.
6. **Locale files** — all 6 locales structurally identical (786 keys each); no missing keys (a few values are intentionally untranslated, e.g. fr "Double page (D)").
7. **DI registrations** — no dead registrations and no missing registrations for the observed constructor graph (all verified).
8. **Zip-slip** — does not exist by construction: the comic-source layer never writes archive entries to disk; export layers sanitize output paths.

---

## 4. Critical findings

**None.** No crash, data-loss, or corruption defect was confirmed at Critical severity. (The closest hazards are EPB-01 below and the latent overwrite in EPB-08.)

---

## 5. High findings (detailed)

### EPB-01 — OpenAL context is current on only one thread; Pause/Resume/Stop/position/volume from other threads can silently no-op

- **Severity:** High · **Type:** concurrency · **Status:** RISK (needs runtime verification; code evidence conclusive on the single-`MakeContextCurrent` fact)
- **Location:** `Services/Epub/OpenAlAudioPlayer.cs:199-204, 226-237, 364-413, 418-450`; `Services/Epub/SherpaTtsService.cs:362, 400, 406, 416`; UI-thread callers: `ViewModels/EpubReaderViewModel.Tts.cs:82, 96`.
- **Evidence:** `MakeContextCurrent` is invoked **exactly once in the whole repo** (grep-verified), inside `EnsureOpen`, which runs on the TTS pipeline thread:
  ```csharp
  _context = _alc.CreateContext(_device, null);
  if (_context == null || !_alc.MakeContextCurrent(_context))
  ```
  Meanwhile `Pause()`/`Resume()`/`Stop()`/`SetVolume()`/`TryGetPlaybackPosition()` are plain `_al.*` calls executed under `_sync` on whatever thread the caller is on — the UI thread for pause/resume/stop/volume (via `SherpaTtsService.Pause/Resume/Stop` and `Speak`), the progress task for `TryGetPlaybackPosition`.
- **Impact:** OpenAL contexts are thread-local; `al*` calls from a thread without a current context fail (typically `AL_INVALID_OPERATION`, returned via error state, not thrown — Silk.NET does not marshal). If it manifests, for **Piper voices only**: Pause doesn't pause (audio keeps playing while the UI shows "paused"), Stop leaves up to 4 queued buffers (several seconds) still playing, volume changes are lost, and word-level progress tracking stalls. Intermittent across machines/drivers. The SAPI path is unaffected (dedicated STA worker).
- **Fix:** Make the player own a single "audio thread" (command queue consumed on the thread that called `MakeContextCurrent` — the same pattern already used by `WindowsTtsService`), or re-make the context current at the start of each public method after acquiring `_sync`. Add `GetError` checks after critical calls and log them.

### VML-01 — Synchronous full-library reload on every mutation path (UI-thread freeze)

- **Severity:** High · **Type:** performance / UI-thread blocking · **Status:** CONFIRMED
- **Location:** `ViewModels/LibraryViewModel.cs:912-918`; callers: `:1701-1716, :1996-2001, :2102, :2135, :2297, :2425, :2436, :2443, :2522, :2606, :2654`.
- **Evidence:**
  ```csharp
  public void Refresh()
  {
      _refreshGeneration++;
      IsLibraryLoading = false;
      ApplyRefreshSnapshot(_libraryRepo.GetAll(), _libraryRepo.GetCoveredPaths(),
                            _libraryRepo.GetAllCollections());
  }
  ```
  UI-thread callers include `RemovePaths` (remove from library), `ClearAll`, collection rename/confirm, delete-collections (both variants), collection-cover set, cover-picker select, and tag confirmation.
- **Impact:** `Refresh()` performs three full SQLite queries; `LibraryRepository.GetAll()` additionally calls `Directory.Exists` **per row** for title computation (~2,000 syscalls per refresh on a 2k-entry library); `RebuildDisplayItems` eagerly constructs a card VM for **every** entry. On a library of thousands of books, each removal/tag-edit/collection-op freezes the UI for seconds. Async variants exist (`RefreshAsync`, `MoveSelectionToCollectionAsync`) but the paths above do not use them.
- **Fix:** Convert all mutation commands to `Task.Run` + `RefreshAsync` (the pattern already used by `MoveSelectionToCollectionAsync`), or better, apply targeted in-place updates to `_allEntries`/`DisplayItems`; move the per-row `Directory.Exists` title resolution out of `GetAll()` (persist titles or resolve lazily in card VMs).

---

## 6. Medium findings (detailed, by module)

### 6.1 Bootstrap / Models / Data

#### BOOT-01 — Crash handlers registered after DB/service initialization; startup failures leave no crash report
- **Type:** correctness · **Status:** RISK · **Location:** `App.axaml.cs:35-53`
- **Evidence:** `Services.GetRequiredService<AppSettings>()` transitively runs `AppDatabase.Initialize()` (schema DDL/migrations) **before** the `UnhandledException` handler and `TryWriteCrashReport` are wired.
- **Impact:** A corrupted DB, locked file, or unforeseen legacy-schema shape (the DAT-01 comment proves startup-killing schema failures have occurred before) makes the app fail to start with no `crash-*.log` and no log entry — field diagnosis of "app won't start" reports becomes very hard.
- **Fix:** Register the crash handler (with a Trace/crash-file fallback that needs no services) at the very top of `OnFrameworkInitializationCompleted`, or wrap service resolution in try/catch that writes a report and shows a fatal-error dialog.

#### BOOT-04 — `ExplorerRepository.UpsertCover` UPDATE-then-INSERT races under concurrent cover extraction
- **Type:** concurrency · **Status:** RISK · **Location:** `Data/ExplorerRepository.cs:49-104` (callers `ExplorerViewModel.cs:1420-1460, 3055-3061`)
- **Evidence:** Deferred transaction doing `UPDATE … WHERE FilePath=@path`; if `updated == 0`, `INSERT`. Up to 4 parallel worker tasks per explorer instance, and multiple explorer tabs share the singleton repository.
- **Impact:** Two connections on the same uncached path both see `updated == 0` and both INSERT → one gets `SQLITE_CONSTRAINT_PRIMARYKEY` (busy_timeout does not help constraint violations); deferred-tx lock upgrades can also surface BUSY after 5 s. Caught and logged (app survives), but that pass loses the cover and logs noise. Every other write path uses IMMEDIATE transactions or UPSERTs — this is the outlier.
- **Fix:** Single `INSERT … ON CONFLICT(FilePath) DO UPDATE SET …` statement (and/or `BEGIN IMMEDIATE`).

#### BOOT-09 — `LibraryRepository.ClearAll` leaves `SessionTabs` intact → cleared books reappear after restart
- **Type:** data-integrity · **Status:** RISK · **Location:** `Data/LibraryRepository.cs:349-371` (session interplay `MainWindowViewModel.cs:1880-1888`)
- **Evidence:** `ClearAll` deletes Library/tags/collections/thumbnails/bookmarks/highlights but deliberately not `SessionTabs`; the shutdown session snapshot saves reader tabs with `AddToLibrary = !t.Reader.IsNotInLibrary`.
- **Impact:** "Clear library" deletes all rows, but tabs open at clear time persist with `AddToLibrary=true`; next launch reopens them and re-adds the books — the cleared library silently refills itself with exactly the books that were open. Surprising; violates the operation's intent.
- **Fix:** In `ClearAll`, also delete (or demote `AddToLibrary`) matching `SessionTabs` rows in the same transaction, or mark open readers `IsNotInLibrary` when the library is cleared.

### 6.2 EPUB engine & TTS stack

#### EPB-02 — Malformed HTML with bare `&` degrades the entire chapter to plain text
- **Type:** correctness · **Status:** CONFIRMED · **Location:** `EpubHtmlParser.cs:557-586, 521-555, 110-121`
- **Evidence:** `SanitizeHtmlToXml` only handles well-formed named entities (`EntityRegex` = `&([a-zA-Z][a-zA-Z0-9]*);`); bare ampersands (e.g. "AT&T") are never escaped, so `XDocument.Load` throws in both attempts and `Parse` falls through to the plain-text fallback that strips all tags.
- **Impact:** Any EPUB chapter containing invalid-but-common HTML renders as unstyled text with no images/tables/headings — fidelity collapses for the whole chapter.
- **Fix:** Escape bare ampersands (`&(?![a-zA-Z][a-zA-Z0-9]*;|#\d+;|#[xX][0-9a-fA-F]+;)` → `&amp;`) and consider auto-closing common unclosed block tags.

#### EPB-03 — Corrupt or oversized zip entries abort opening the whole EPUB
- **Type:** correctness · **Status:** CONFIRMED · **Location:** `EpubBook.cs:198, 263, 828, 862` vs guarded path `585-605`
- **Evidence:** Open-time reads (cover, comic-detection sampling up to 12 chapters) call `ReadBytesStatic` directly with no exception handling; it throws `InvalidDataException` on >100 MB entries and any corrupt deflate/CRC error propagates. The runtime path (`ReadResourceBytes`) catches and returns null; `Open`'s catch only disposes and rethrows.
- **Impact:** A slightly corrupted EPUB (one bad entry among many) fails to open entirely instead of opening the readable 99%.
- **Fix:** Wrap open-time reads in try/catch returning null on `InvalidDataException`, mirroring `ReadResourceBytes`; fail open only when OPF/manifest/spine themselves are unreadable.

#### EPB-04 — FB2/TXT/MD books fully parsed into memory at open; huge files can consume GBs of RAM
- **Type:** performance · **Status:** RISK · **Location:** `Fb2Parser.cs:81-182`; `TextBookParser.cs:16-24`; `MarkdownBookParser.cs:10-26`
- **Evidence:** FB2 parses every section into blocks eagerly and keeps the XDocument alive (150 MB cap); TXT/MD do `File.ReadAllBytes` + full string + block list (100 MB caps).
- **Impact:** A large FB2 is held as XDocument + Base64 strings + block model simultaneously (XDocument alone multiplies XML size several-fold); multi-GB working sets and long open times on memory-constrained machines.
- **Fix:** Lazy chapter materialization (parse section k on first access, LRU cache) or streaming decode; at minimum document the cap.

#### EPB-05 — No chapter-block cache for EPUB: every read re-reads the zip and re-parses HTML
- **Type:** performance · **Status:** CONFIRMED · **Location:** `EpubBook.cs:293-304`
- **Evidence:** `ReadChapterBlocks` = zip read + decode + CSS merge + `EpubHtmlParser.Parse`, no memoization (unlike `_cssTextCache`). Callers: whole-book search (reads *every* chapter per query), TTS prefetch, cover rendering, export, internal-link footnotes.
- **Impact:** Re-opening a chapter after layout change, or searching a 100-chapter book, repeatedly pays full parse cost; search is O(book) per query with no cross-query caching.
- **Fix:** Bounded per-chapter block cache (4-8 chapter LRU keyed by href + parse-params), invalidated on dispose; reuse for links/footnotes/cover.

#### EPB-06 — StarDict `.dict.gz` (non-dictzip) reads require O(offset) sequential decompression per definition
- **Type:** performance · **Status:** CONFIRMED · **Location:** `StarDictService.cs:500-529` (used at `:328`)
- **Evidence:** Without a dictzip `RA` header, `ReadDefinition` decompresses from byte 0 up to the entry offset (512 MB skip cap).
- **Impact:** For large `.dict.gz` dictionaries, each lookup — especially late-alphabet entries — takes seconds of CPU; a 6-result lookup multiplies it. Word lookup in a big downloaded StarDict feels frozen.
- **Fix:** Prefer dictzip dictionaries (document it), or cache a sparse block index (checkpoints every ~8 MB); optionally require `.dict.dz` above a size threshold.

#### EPB-07 — Piper `tokens.txt` regeneration skips multi-rune phonemes
- **Type:** functionality · **Status:** RISK · **Location:** `PiperVoiceDiscovery.cs:195-207`
- **Evidence:** Only single-rune keys of `phoneme_id_map` (`CountRunes(prop.Name) == 1`) are written to `tokens.txt`.
- **Impact:** Piper/espeak-ng phoneme maps can contain multi-codepoint phones; the incomplete tokens file can make sherpa-onnx fail to load the model or mispronounce/replace unknown phones. Only affects models shipped without a valid `tokens.txt`.
- **Fix:** Write all phoneme entries (drop the filter) or validate the generated file against the map size and warn on skips.

#### EPB-08 — Audio export with multiple chapters in non-whole-book, non-merge mode writes all chapters to the same file
- **Type:** data-integrity · **Status:** RISK (latent) · **Location:** `AudioExportService.cs:408-410`
- **Evidence:** `targetFile = options.IsWholeBook && !options.MergeIntoSingleFile ? BuildChapterOutputPath(...) : options.OutputPath` — with `IsWholeBook == false` and >1 chapter, every chapter finalizes to the same path; only the last survives.
- **Impact:** Currently unreachable from the UI (the dialog sends exactly one chapter when `!IsWholeBook`), but the public API silently destroys data if any future caller passes multiple chapters in that mode.
- **Fix:** Treat `ChapterIndices.Count > 1 && !effectiveSingleFile` as folder mode (or error out) rather than keying off `IsWholeBook` alone.

#### EPB-09 — Windows TTS: synchronous interop calls can block the UI thread up to 3 s
- **Type:** performance · **Status:** CONFIRMED (mitigated by caching) · **Location:** `TtsService.cs:487-520, 652-667`
- **Evidence:** `InvokeOnWorker` waits `tcs.Task.Wait(TimeSpan.FromSeconds(3))`; `GetAudioOutputs()` (UI picker) uses it; the 30 s cache (AI-26) only helps after first enumeration and isn't stored when the result is empty. `GetVoices()` (registry + one COM token per entry) also runs on the caller thread.
- **Impact:** First enumeration of SAPI audio outputs (COM + driver enumeration, occasionally slow) freezes the UI up to 3 s when opening the audio-output picker; voices enumeration likewise.
- **Fix:** Populate voice/output caches on a background task at startup/refresh; serve UI from cache with a loading state.

#### EPB-19 — Pagination with the real Avalonia measurer runs on the UI thread and can hitch on large chapters
- **Type:** performance · **Status:** RISK · **Location:** `EpubHtmlParser.cs:124-263`; caller `EpubReaderViewModel.Tts.cs:641-652`
- **Evidence:** The VM notes `PaginateBlocks` "DEBE ejecutarse en el hilo de UI" and passes `PageHeightMeasurer`; each block fill and every binary-search split probe calls `MeasurePage` (real control creation + measure).
- **Impact:** Very long chapters (hundreds of blocks, many long paragraphs needing binary-search splits) can take seconds of UI-thread time on chapter change/resize, freezing interaction. The EBOOK-03 single-base-measure optimization helps but per-probe cost remains.
- **Fix:** Cache measurement results per (block, width) during a pagination pass; cap split probes; precompute page breaks off-thread where the measurer permits.

### 6.3 Core services

#### SVC-01 — StarDict dictionary downloads have no SHA-256 integrity pinning
- **Type:** security (supply-chain / integrity) · **Status:** CONFIRMED gap (exploitation requires upstream/CDN compromise or TLS break)
- **Location:** `PluginDownloadService.cs:281-282, 585-591, 157-168`
- **Evidence:** `DownloadDictionariesAsync` calls `DownloadFileAsync` with no expected-hash argument; `VerifyDownloadedFileAsync` returns early when no hash is provided. All six dictionary ids resolve to *dynamic* upstream URLs with no pinned hash. The SEC-03 comment explicitly acknowledges this (HTTPS + size cap as mitigation). By contrast FFmpeg, espeak, Piper voices, OCR and translation models are all SHA-pinned.
- **Impact:** A compromised upstream host/CDN/DNS-TLS path delivers tampered `.ifo/.dict/.idx` content, downloaded, extracted into the plugin directory, and loaded without detection. Dictionaries are parsed (not executed), limiting blast radius to parser misbehavior/corrupted content.
- **Fix:** Pin SHA-256 per released dictionary version (wikt-* releases are tag-pinned artifacts and can be pinned like Piper voices); at minimum record/display a content hash after download and offer re-verification, or keep the explicit user-facing warning.

### 6.4 Comic sources / OCR / Translation

#### SRC-01 — Solid-stream read errors silently abort every remaining page; error never surfaced
- **Type:** correctness · **Status:** CONFIRMED (behavior) · **Location:** `SharpCompressComicSource.cs:261-275, 48, 389-390`
- **Evidence:** The background reader catches any exception, stores `LastSolidReadError`, and Trace-warnings — then exits. After `_bgFinished`, every page resolves via `_solidCache.GetValueOrDefault(index)` → `null`. `LastSolidReadError` is read only by tests (grep-verified); nothing goes through `LogService`.
- **Impact:** A single unreadable entry (decompression error, >256 MB entry, I/O hiccup) in a **solid** RAR/7z makes every later page blank/"corrupt" in the viewer and "invalid image bytes" in exports, with only a Trace warning. Solid archives are the common case for scanned CBR/CB7 — one bad entry silently degrades the rest of the book.
- **Fix:** (1) Per-entry try/catch in the background loop with `MoveToNextEntry()` continuation, marking only that page missing; (2) surface the failure through `IComicSource` + `LogService` so the UI can show "partially readable archive".

#### SRC-02 — Hardcoded WinRT vtable slots with no functional validation
- **Type:** correctness · **Status:** RISK · **Location:** `WindowsOcrService.cs:274, 292-299, 246, 61, 494, 507, 611`
- **Evidence:** Hand-rolled `delegate* unmanaged[Stdcall]` dispatch at fixed slot numbers for `IOcrEngine`, `IAsyncInfo`, `IOcrResult`, `ILanguage`, `IVectorView`, `IBuffer`, `IBufferByteAccess`, `SoftwareBitmap`. `VTable` only null-checks the pointer/slot; no test ever exercises a real slot.
- **Impact:** Microsoft does not guarantee these ABI details; a slot shift on any Windows build calls the wrong function pointer → access violations (crash) or silent garbage. The entire Windows OCR engine depends on it.
- **Fix:** Replace with CsWinRT projections (compile-time checked), or at minimum add CI integration tests exercising every slot against live WinRT objects on each OS build.

#### SRC-03 — Evicted solid pages are re-extracted by re-scanning the archive from the beginning
- **Type:** performance · **Status:** CONFIRMED · **Location:** `SharpCompressComicSource.cs:324-361`
- **Evidence:** `ExtractEvictedSolidPageAsync` reopens the file and decompresses every entry from the start until it finds the target (linear `MoveToNextEntry` scan).
- **Impact:** Backward navigation through a large solid archive costs a full-prefix decompression per page flip — seconds-to-minutes of CPU per page for multi-hundred-MB archives.
- **Fix:** Build a rel→entry-offset index during the background pass when the format permits seeking, or persist extracted pages to a bounded on-disk temp cache; at minimum cache the re-scan result for the previous page.

#### SRC-04 — ONNX detector output-shape assumption fails silently on non-standard models
- **Type:** correctness · **Status:** RISK · **Location:** `OnnxOcrService.cs:747-750`
- **Evidence:** `probMap.Length < targetW * targetH` → returns empty box list with no diagnostic; `results[0]` taken blindly (no output-name check).
- **Impact:** Discovery accepts **any** `*_det*.onnx` the user drops in; exporters differ in whether the probability map is at input resolution or downsampled (/2, /4). A downsampled output yields zero boxes → "no text found" with no diagnostic.
- **Fix:** Log actual vs expected tensor dims on the length check; optionally support downsampled maps by scaling coordinates; validate output names/shapes once per session load.

#### SRC-05 — One failing segment aborts the entire translation and discards completed work
- **Type:** correctness · **Status:** RISK · **Location:** `OnnxTranslationService.cs:295-308`
- **Evidence:** No per-segment try/catch around `TranslateSegment`; it can throw (`TimeoutException` after 120 s, `OnnxRuntimeException`, `InvalidOperationException` from `encoderResults.First(...)` when output names differ).
- **Impact:** A single pathological segment (e.g., OCR-garbage line making the decoder loop until timeout) fails the whole book translation after potentially minutes of work; all completed segments are lost (not cached, not returned).
- **Fix:** Per-segment try/catch; emit source text or a placeholder and continue; cache failures so retries are fast; report the failed segment index through progress.

### 6.5 Reader & shell ViewModels

#### VMR-01 — Corrupt-page banner persists after switching to Webtoon mode
- **Type:** UI · **Status:** CONFIRMED (deterministic) · **Location:** `ReaderViewModel.cs:1075-1085` vs `1122-1123`
- **Evidence:** The webtoon branch returns at line 1084 **before** `HasCorruptPage = false; CorruptPageMessage = "";` (only reached in the non-webtoon path).
- **Impact:** Open comic with a bad page in single mode → banner shows → switch to webtoon → stale "page #X corrupt" banner remains on screen (webtoon flags corrupt pages per-item instead).
- **Fix:** Move the corrupt-banner reset to the top of `RenderCurrentPageAsync`, before the webtoon branch.

#### VMR-02 — Render pipeline leaks SharedBitmap refs on non-cancellation exceptions; render errors unobserved
- **Type:** resource-leak · **Status:** RISK · **Location:** `ReaderViewModel.cs:1127-1221, 1458`
- **Evidence:** The outer catch handles only `OperationCanceledException` (releasing `bmpL`/`bmpR`). Any other exception after a bitmap was acquired but before `LeftBitmap = bmpL` (e.g. from `_loc.Translate`, logging) propagates without releasing — the native SKBitmap is pinned forever. Every fire-and-forget render call site discards the task.
- **Impact:** Permanent native-memory leak per occurrence; exceptions become unobserved task exceptions with no per-context logging.
- **Fix:** Wrap the body in `try/catch (Exception)` releasing both bitmaps and logging (or `finally` with a "delivered" flag); route render calls through observed fire-and-forget.

#### VMR-03 — Synchronous SQLite writes on the UI thread on every tab switch/close
- **Type:** performance · **Status:** CONFIRMED · **Location:** `ReaderViewModel.cs:4345-4353`; `MainWindowViewModel.cs:588-589, 599-600, 1939-1943`; `TabViewModel.cs:209-215`
- **Evidence:** `SaveProgressNow()` runs `_libraryRepo.UpdateProgress` + settings flushes synchronously; invoked from `ActivateTab`, `NewTab`, tab close, shutdown.
- **Impact:** With a large library DB, slow disk, or lock contention (session worker / thumbnail writes may hold locks), every tab click stalls the UI.
- **Fix:** Queue progress updates into the coalesced background writer used for sessions; keep only in-memory state on the UI thread.

#### VMR-04 — Heavy initialization runs synchronously in the ReaderViewModel constructor on the UI thread
- **Type:** performance · **Status:** CONFIRMED · **Location:** `ReaderViewModel.cs:716-719, 2183-2189, 1757-1764, 696`
- **Evidence:** Ctor runs `SyncFromSettings()`, `InitializeOcrAndTts()` (TTS voices + OpenAL audio-output enumeration), `BuildChaptersAndThumbnails()` (N item VMs), `LoadBookmarks()` (SQLite), plus `ComicEffectsViewModel` ctor → presets SQLite query.
- **Impact:** Opening any comic blocks the UI thread for voice/device enumeration + two SQLite queries + N allocations; on slow Sherpa/OpenAL enumeration the open feels frozen (the loading overlay itself cannot animate).
- **Fix:** Move TTS/OpenAL enumeration and bookmarks/presets to background (both are re-entrant), or defer `InitializeOcrAndTts` until the OCR panel is first opened.

#### VMR-05 — Debounced OCR-settings save serializes the live shared `_settings` object on a pool thread
- **Type:** data-integrity · **Status:** RISK · **Location:** `ReaderViewModel.cs:2407-2513`
- **Evidence:** `SaveOcrSettings` mutates the shared `AppSettings` on the UI thread; 300 ms later a pool thread serializes that same instance. If the user keeps tweaking, properties mutate *during* serialization → torn snapshot persisted. Contrast: `SaveImageSettingsToLibrary` correctly clones before debouncing.
- **Impact:** DB can receive a mix of old/new OCR settings values.
- **Fix:** Snapshot the OCR settings subset into an immutable record under a lock when scheduling; persist the snapshot (or lock `_settings` during `SaveAll`).

#### VMR-06 — Adjacent-comic dialog acts on whatever tab is active when confirmed, not the tab that raised it
- **Type:** correctness · **Status:** CONFIRMED · **Location:** `MainWindowViewModel.cs:1247-1261`; shortcut evidence `MainWindow.axaml.cs:1229-1234`
- **Evidence:** The prompt is raised for a specific reader, but the target tab is not captured; `ConfirmAdjacentComicAsync` calls `OpenComicAsync(path, openInNewTabIfReading: false)` which replaces **ActiveTab**'s content. Global shortcuts (`SwitchRelativeTab`/`NewTab`/`CloseTab`) still work while the dialog is open (only TextBox focus is excluded).
- **Impact:** Reach end of comic A (Ask mode) → dialog shows → Ctrl+Tab to another tab → Confirm → the *other* tab is replaced (or a library tab converted into a reader), silently discarding its reading state.
- **Fix:** Capture the source `TabViewModel`/reader when raising the dialog and re-validate (`Tabs.Contains` + `ReferenceEquals`) before opening — the same guard `OpenAdjacentComicAsync` already uses; block tab shortcuts while a modal prompt is open.

#### VMR-07 — Toggling AutoLevels/AutoCrop in Webtoon mode reloads every loaded page serially
- **Type:** performance · **Status:** CONFIRMED · **Location:** `ReaderViewModel.cs:961-973, 1980-1998`
- **Evidence:** `InvalidateWebtoonPagesForReRender` invalidates and re-requests **all** loaded pages (up to ~45 with default precache 30); each goes through the 2-slot decode gate with full auto-levels/auto-crop processing.
- **Impact:** Mid-book webtoon scroll visibly stalls for seconds while ~40 pages re-process before scrolling can resume.
- **Fix:** Only invalidate/reload pages in the visible range (the view knows its viewport); let `EnsureWebtoonRangeLoaded` handle the rest lazily on scroll.

### 6.6 Library / Explorer / Settings ViewModels

#### VML-02 — Pending background write not awaited on dispose; write chain can be dropped
- **Type:** data-integrity · **Status:** RISK · **Location:** `LibraryViewModel.cs:1659-1671, 2631-2634, 753-768`
- **Evidence:** `EnqueueBackgroundWrite` serializes via `await prev`, but `RemoveEntry` **overwrites** `_pendingWriteTask` directly; `Dispose()` never awaits it.
- **Impact:** A queued favorite/state write can race a removal; a write in flight at shutdown isn't awaited — the process may exit before the SQLite write commits (window is milliseconds; loss unlikely but unverified).
- **Fix:** Chain `RemoveEntry` through `EnqueueBackgroundWrite`; await/join `_pendingWriteTask` in a shutdown hook.

#### VML-03 — Tag confirmation runs N sequential per-tag transactions on the UI thread
- **Type:** performance · **Status:** CONFIRMED · **Location:** `LibraryViewModel.cs:2586-2606`
- **Evidence:** `foreach (choice in TagChoices) AddTagToItems/RemoveTagFromItems(...)` — each repo call opens its own connection/transaction and resolves canonical paths per file — then a full `Refresh()`.
- **Impact:** Editing tags on a large selection with several tags = (checked choices) × (connection + per-file path resolution) + full reload, all on the UI thread — seconds-long freeze on big batches.
- **Fix:** Batch repository API `SetItemTagsBulk(paths, add[], remove[])` in one transaction inside `Task.Run`, then `RefreshAsync`.

#### VML-04 — Watcher flush can hit a cold library cache and run `GetAll()` on the UI thread
- **Type:** performance · **Status:** RISK · **Location:** `ExplorerViewModel.cs:2954`; cache pre-warm `:421-439`
- **Evidence:** `libMap ??= GetLibrarySnapshot().Map` inside the UI-thread `ProcessPendingFsChanges`; `GetLibrarySnapshot` falls back to `_libraryRepo.GetAll()` when the cache is invalid; pre-warm is fire-and-forget.
- **Impact:** Unpredictable UI stalls in Explorer after library changes, proportional to library size (same root cause as VML-01, watcher path).
- **Fix:** Make the flush path async (compute `libMap` in `Task.Run`, apply badges after), or apply badges lazily per item.

#### VML-05 — Back/forward history loses entries when navigation fails
- **Type:** correctness · **Status:** CONFIRMED · **Location:** `ExplorerViewModel.cs:1986-2006`
- **Evidence:** `string target = _backStack.Pop();` then `if (TryNavigate(target, ...) && ...) _forwardStack.Push(previous);` — on failure the popped entry is gone **and** the current path isn't pushed to forward.
- **Impact:** If the target folder was deleted since it was pushed, both the target and the current location vanish from history; repeated failed backs erode history silently.
- **Fix:** Re-push `target` (or keep a failed list) when `TryNavigate` returns false; optionally auto-advance to the next valid entry.

#### VML-06 — Linear scans of the file list per watcher event / per incremental cover (O(events×files))
- **Type:** performance · **Status:** CONFIRMED · **Location:** `ExplorerViewModel.cs:2870, 2879, 2901, 2937, 3042, 3051, 3070`
- **Evidence:** `_allFilesInDir` is a `List<>`; each watcher event does `FirstOrDefault`/`Contains` scans (up to 3 `Contains` per incremental cover load).
- **Impact:** On a directory with tens of thousands of files plus a burst of FS events (extraction, sync clients), the UI-thread flush degrades quadratically.
- **Fix:** Maintain a parallel `Dictionary<string, item>` keyed by path with the OS-appropriate comparer (also fixes VML-07 consistently).

#### VML-07 — Unconditional case-insensitive path comparisons in VM logic on case-sensitive platforms
- **Type:** correctness (cross-platform) · **Status:** RISK · **Location:** `ExplorerViewModel.cs:1675, 1692-1693, 2850-2851` (contrast `AppDatabase.PathWhereClause`, Windows-only NOCASE)
- **Evidence:** `string.Equals(entry.FilePath, path, StringComparison.OrdinalIgnoreCase)` while the repository layer deliberately uses case-sensitive matching for `FilePath` on non-Windows.
- **Impact:** On Linux/macOS, two library entries differing only in case can legitimately coexist; VM matching can toggle the wrong entry or merge distinct watcher events.
- **Fix:** Centralize a `PathComparer` (OrdinalIgnoreCase on Windows, Ordinal elsewhere) used consistently in VM and repo layers.

#### VML-09 — `_suppressSave` flag is not exception-safe; handlers reset it unconditionally
- **Type:** correctness (silent settings data loss) · **Status:** RISK · **Location:** `SettingsViewModel.cs:418-503, 718-720, 728-730, 1046-1060`; correct pattern exists at `:1491-1504, 1573-1585`
- **Evidence:** `SyncFromAppSettings` sets `_suppressSave = true`, runs 80+ property sets, sets `false` — no try/finally. Handler resets also clobber an outer suppression if nested.
- **Impact:** If any setter or DB write inside the suppressed region throws (e.g., SQLITE_BUSY past 5 s), `_suppressSave` stays `true` forever: every subsequent settings change updates memory but is **never persisted** — silent loss across restarts.
- **Fix:** Wrap suppressed regions in `try { … } finally { _suppressSave = prev; }` everywhere (adopt the existing correct pattern).

### 6.7 EPUB VMs & dialogs

#### VME-01 — Stale `_ttsAdvanceOnResume` skips a paragraph on pause/resume after skipping during the inter-paragraph pause
- **Type:** concurrency · **Status:** CONFIRMED · **Location:** `EpubReaderViewModel.Tts.cs:77-98, 126-136, 726-727, 828-831`
- **Evidence:** Pausing during the inter-paragraph pause arms `_ttsAdvanceOnResume = true`; resume consumes it and advances. `SpeakReadingBlock` clears `_ttsAdvancePending` but **not** `_ttsAdvanceOnResume`.
- **Impact:** Repro: paragraph N finishes → delay starts → pause (flag stays true) → Next (advance to N+1; flag not cleared) → pause/resume while N+1 speaks → stale flag triggers `AdvanceTtsFromCurrent()`, silently skipping the remainder of N+1. The stale flag also survives chapter navigation while paused. Narration loses text.
- **Fix:** Clear `_ttsAdvanceOnResume` alongside `_ttsAdvancePending` in `SpeakReadingBlock` (or in next/prev-paragraph handlers after advancing).

#### VME-02 — Dictionary word read-aloud hijacks active narration without serial bookkeeping
- **Type:** correctness · **Status:** CONFIRMED · **Location:** `EpubReaderViewModel.cs:1107-1116` (with `Tts.cs:811-820`)
- **Evidence:** `SpeakDictionaryWord` calls `_tts.Speak(...)` without incrementing `_ttsSpeakSerial` and without touching `IsTtsPlaying`/`_ttsAdvancePending`; the engine purges the current utterance.
- **Impact:** Looking up a word during narration replaces the current paragraph; on completion `OnTtsSpeakCompleted` sees an unchanged serial + `_ttsAdvancePending == true` and advances — the rest of the narrated paragraph is skipped. Idle case: `IsTtsPlaying` flips inconsistently. TTS state machine and engine diverge.
- **Fix:** Route dictionary speech through the same bookkeeping (increment serial, reset pending) so the completion event is discarded, or disable the command while `IsTtsPlaying`.

#### VME-03 — Scroll-mode bookmarks at chapter block 0 are inert
- **Type:** UI · **Status:** CONFIRMED · **Location:** `EpubReaderViewModel.Annotations.cs:60-61, 248-251`
- **Evidence:** Bookmark key in scroll mode is the scroll block index (can be 0), but navigation is gated by `entry.PageInChapter > 0`.
- **Impact:** A bookmark at the very top of a chapter in scroll mode can be created and listed, but clicking it does nothing — a dead item.
- **Fix:** Accept `>= 0` (the navigation path already handles index 0) or special-case 0 to scroll-to-top.

#### VME-04 — ExportDialogViewModel writes SQLite synchronously on every option change
- **Type:** performance · **Status:** RISK · **Location:** `ExportDialogViewModel.cs:157-246` (with `SettingsRepository.cs:199-219`)
- **Evidence:** Each `OnXChanged` handler calls `_settingsRepo.Set(...)` which opens a **fresh connection** per call; slider drags fire continuously; `OnScaleModeIndexChanged` does up to 3 writes per change. The sibling EpubReaderViewModel already solves this with a 300 ms debounce — this dialog is the outlier.
- **Impact:** Dragging quality/scale makes the dialog janky and generates hundreds of writes for one drag on slow disks/AV-locked files.
- **Fix:** Reuse the debounce pattern (or persist on dialog close/export start), and/or add a batched `SetMany`.

### 6.8 Views / Controls / Styles

#### UIW-01 — Loading overlay blocks all keyboard input, including Escape, with no cancel path
- **Type:** UI/UX · **Status:** CONFIRMED · **Location:** `MainWindow.axaml.cs:851-856`; `MainWindow.axaml:430-444`
- **Evidence:** `if (_vm.IsLoading) { e.Handled = true; return; }` is the top priority in the key router; the overlay contains only an indeterminate ProgressBar + message — no cancel button.
- **Impact:** If a load (book open, library scan, import) hangs or takes unexpectedly long, the user cannot dismiss the overlay or interrupt anything via keyboard — the whole window is input-dead until the VM clears `IsLoading`.
- **Fix:** Allow Escape (or a dedicated key) through to a `CancelLoadingCommand`; add a Cancel button; plumb `CancellationToken` into long-running loads.

#### UIW-02 — Fixed-pixel dialog sizes exceed the enforced minimum window size and get clipped
- **Type:** layout (DPI & small-window) · **Status:** CONFIRMED · **Location:** `BatchExportDialog.axaml:11` (860×640); `SettingsDrawerView.axaml:11` (720 wide, MaxHeight 635 + 16 margins); `MainWindow.axaml.cs:50-51` (min window 900×600)
- **Evidence:** Neither dialog has a ScrollViewer fallback around its fixed-size body (sub-regions scroll, chrome doesn't).
- **Impact:** At the enforced minimum window, the 640 px-tall batch dialog and the 635 px drawer + margins are taller than the available content area and are visually clipped — bottom buttons unreachable. Same class at 100% scaling on short screens.
- **Fix:** Constrain dialogs to the host (`MaxHeight` bound to parent bounds, `*` rows) or wrap the body in a ScrollViewer; size from resources instead of fixed pixels.

#### UIW-03 — `WebtoonDrawOperation.Equals` always returns `false`, defeating scene-graph diffing
- **Type:** performance · **Status:** CONFIRMED · **Location:** `WebtoonPageControl.cs:154-156` (contrast `ComicDrawOperation.Equals`, `ComicCanvasControl.cs:1179-1214`, which does full field comparison)
- **Impact:** In webtoon mode — exactly the scenario with many visible page controls — every scene re-record is treated as changed, forcing re-render of every visible page's custom op each frame instead of reusing unchanged ops. Wastes GPU/CPU during scroll and idle repaints.
- **Fix:** Implement field-based equality (bounds, SharedBitmap references, effect values, preview flag) mirroring `ComicDrawOperation.Equals`.

#### UIW-04 — LRU image-cache eviction can dispose bitmaps still displayed in the visual tree
- **Type:** resource lifecycle · **Status:** RISK · **Location:** `EpubBlockRenderer.cs:83-96` (eviction), `97-100`; consumers `EpubReaderView.axaml.cs:195/240/263, 595`
- **Evidence:** Cached bitmaps are handed directly to `Image.Source`; nothing marks them "in use by the live tree"; eviction is purely insertion-order at the 48 MB cap.
- **Impact:** For image-heavy EPUBs exceeding the cap, paths that re-render while old chunks remain attached (resize/repaginate bursts, selection-restore force-renders) can dispose a bitmap currently assigned to a visible `Image` → render exceptions or blank images.
- **Fix:** Track live references (ref-count per bitmap on assign/detach), or refuse to evict recently-used entries, or copy-on-evict instead of dispose.

#### UIW-05 — Heavy synchronous layout/text measurement on the UI thread inside render & scroll passes
- **Type:** performance · **Status:** CONFIRMED · **Location:** `EpubBlockRenderer.cs:750-755`; `JustifiedParagraphControl.cs:458-678, 1192-1203`; chunked-scroll trigger in `EpubReaderView.axaml.cs` (`ScrollChunkSize = 40`)
- **Evidence:** Table cells measured synchronously on cache miss; `EnsureComposed` creates one `TextLayout` per word plus hyphenation probes, invoked from `MeasureOverride` and `Render` whenever width changes ≥0.1 px; chunked scroll recreates controls per render window.
- **Impact:** Opening a chapter with many justified paragraphs/tables, or continuous resizing/scrolling, performs hundreds of text-shaping operations on the UI thread per render window — observable jank on large EPUBs.
- **Fix:** Cache composed layouts with width quantization (e.g., 4 px buckets), pre-measure table cells once per (text, font) key across renders, consider off-thread measurement with placeholder heights.

#### UIW-06 — Parameterless designer constructor leaves `_vm` null while `OnKeyDown`/`OnKeyUp` dereference it unguarded
- **Type:** robustness · **Status:** RISK · **Location:** `MainWindow.axaml.cs:37-40, 828-856, 1664-1674`
- **Evidence:** `if (_vm.HelpVm.IsOpen && …)` (line 834) and `_vm.ActiveTab?.Reader` (line 1667) without null checks, while most other handlers use `_vm?.`.
- **Impact:** Any instantiation path using the parameterless constructor (XAML designer/previewer, tooling, future DI misconfiguration) produces a `NullReferenceException` on the first key event. Runtime DI construction is safe — hence RISK.
- **Fix:** `if (_vm is null) return;` at the top of both handlers, or remove the designer constructor.

---

## 7. Low findings (compact catalog — 119 entries)

Columns: **ID · Type · Status · Location · Issue.**

### 7.1 Bootstrap / Models / Data (14)

| ID | Type | Status | Location | Issue |
|---|---|---|---|---|
| BOOT-02 | functionality | CONFIRMED | Program.cs:15-19 | `--reset` on a secondary instance is silently ignored (Trace-only warning); users believe the reset happened |
| BOOT-03 | correctness | RISK | Program.cs:21-24 | IPC handoff can block the launcher ≈25-30 s (2 × 6 retries), then silently drops the requested file |
| BOOT-05 | concurrency | RISK | App.axaml.cs:56-58; ThumbnailCacheRepository.cs:75-105 | Startup orphan-thumbnail purge can race freshly-saved thumbnails of non-library books opened via CLI (wasted re-decode; narrow window) |
| BOOT-06 | concurrency | RISK | LibraryRepository.cs:657-749 | `DeleteCollection` child promotion uses a deferred tx + name snapshot; a concurrent collection rename can violate `UX_LibraryCollections_Parent_Name` (uncaught, UI shows failure toast) |
| BOOT-07 | concurrency | RISK | LibraryRepository.cs:991-1001 | `GetOrCreateTagId` check-then-insert TOCTOU can violate `LibraryTags.Name` UNIQUE under concurrent tag ops (deferred txs) |
| BOOT-08 | lifecycle | RISK | SharedBitmap.cs:34-79 | Struct `Lease` double-dispose hazard (copying a value-type lease decrements twice); `Bitmap` property safe only by documented contract — no compile-time enforcement |
| BOOT-10 | packaging | RISK | LupasReader.csproj:55-59 | `RemoveCreatedumpFromPublish` deletes createdump.exe regardless of publish RID — would break Linux/macOS crash dumps if those RIDs are ever published |
| BOOT-11 | maintainability | CONFIRMED | LupasReader.csproj:46 | Pre-release `SQLitePCLRaw.lib.e_sqlite3 3.53.4.1-pre1` pinned in production without documented reason |
| BOOT-12 | risk | RISK | app.manifest:1-9 | Manifest identity `LupasReader.Desktop` ≠ assembly name `LupasReader`; no DPI-awareness or `longPathAware` sections |
| BOOT-13 | correctness | CONFIRMED | SettingsRepository.cs:199-219 vs 375-382 | `Set(key, null)` stores `""` while `SaveAll` deletes the row for null — inconsistent null semantics |
| BOOT-14 | risk | RISK | App.axaml.cs:247 | Crash report filename has second resolution — two same-second crashes overwrite each other |
| BOOT-15 | functionality | CONFIRMED | App.axaml.cs:180-202 | Only the first valid CLI file argument is opened; remaining args silently ignored (no log) |
| BOOT-16 | risk | RISK | AppDatabase.cs:304-341 | Collections migration relies on `sqlite_master.sql` string heuristics + a fixed column list; unknown legacy columns would be silently dropped |
| BOOT-17 | data-integrity | RISK | AppDatabase.cs:119-268 | Schema-init DDL batch not wrapped in an explicit transaction — mid-failure leaves a partially-migrated schema (statements idempotent, but startup may abort first) |

### 7.2 EPUB engine & TTS stack (19)

| ID | Type | Status | Location | Issue |
|---|---|---|---|---|
| EPB-10 | correctness | CONFIRMED | AudioExportService.cs:456-460 | Failed chapter synthesis counted as "empty" (`skippedEmpty++`), hiding real TTS failures from the result counters |
| EPB-11 | correctness | CONFIRMED | AudioExportService.cs:735-753 | `GetWavDurationMs` doesn't skip `fmt` chunk remainder → WAVE_FORMAT_EXTENSIBLE (18/40-byte) chunks desynchronize chunk walking; M4B timestamps can be 0 |
| EPB-12 | correctness | CONFIRMED | EpubCssParser.cs:975-988 | 4-digit CSS hex colors drop alpha (`#fff0` fully transparent renders as opaque white) |
| EPB-13 | maintainability | RISK | EpubCssParser.cs:171 | `EpubStylesheet.Empty` is a shared mutable singleton combined with public mutating `MergeFrom` — latent cross-chapter style bleed for the first user |
| EPB-14 | resource-leak | CONFIRMED | TtsService.cs:447-457, 844-858 | `WindowsTtsService` ctor leaks `initDone` (and possibly `_wakeEvent`) on the timeout path; `Dispose` skips `_wakeEvent` if worker doesn't exit in 2 s |
| EPB-15 | correctness | RISK | EpubBook.cs:462-471 | `FindChapterIndexByHref` filename-only fallback can resolve internal links to the wrong chapter in multi-volume EPUBs with identical filenames |
| EPB-16 | performance | CONFIRMED | EpubBook.cs:821-846 | Comic-like detection reads+decodes+regex-scans up to 12 full chapters synchronously at open (early-exit mitigates; still seconds on big books) |
| EPB-17 | correctness | RISK | MarkdownBookParser.cs:448-461 | An unclosed HTML block in Markdown (no blank-line break) swallows the remainder of the file into one fragment |
| EPB-18 | UI | CONFIRMED | EpubCoverRenderer.cs:193-222 | Fallback cover renderer overflows the page for words wider than the column (no hard-split, no clipping) |
| EPB-20 | security | RISK | MarkdownBookParser.cs:675-685 | MD local-image resolver checks prefix without resolving symlinks/junctions — container-escape vector for image files (50 MB cap limits impact) |
| EPB-21 | correctness | RISK | StarDictService.cs:174-188 | Binary search assumes case-insensitive-compatible index order; self-consistent after re-sort but locale-sorted idx files can produce duplicate adjacency the walk misses (folded-index fallback covers most cases) |
| EPB-22 | concurrency | RISK | SherpaTtsService.cs:718-775 | Concurrent `EnsureModelLoaded` for the same voice can build duplicate native models (no lock during `new OfflineTts`); correctness preserved by lease pool, wasted CPU/RAM |
| EPB-23 | data-integrity | RISK | PiperVoiceDiscovery.cs:269-270 | `.prepared` voice copies refreshed only when the new file is strictly larger; prepared-dir key hashes the *path*, not content — same-size replacement stays stale |
| EPB-24 | performance | CONFIRMED | SherpaTtsService.cs:303-306, 511-514 | WAV export synthesis and live playback serialize on the same `_genSync` lock — export while listening stutters playback (acceptable, undocumented) |
| EPB-25 | maintainability | RISK | EpubHyphenator.cs:45-67, 254-258 | English Liang patterns partially ineffective after `MinLeft`/`MinRight` filtering — some curated patterns contribute nothing |
| EPB-26 | data-integrity | RISK | EpubBook.cs:131-137 | EPUB entry map is case-insensitive: entries differing only by case silently collide (last wins) |
| EPB-27 | correctness | CONFIRMED | Fb2Parser.cs:656-661 | FB2 base title empty for a file literally named `.fb2.zip` (cosmetic extreme edge case) |
| EPB-28 | performance | CONFIRMED | EpubBook.cs:531-534 | Resolving an internal link/footnote on a zip-backed book re-reads and re-parses the target chapter (compounds EPB-05) |
| EPB-29 | correctness | CONFIRMED | EpubHtmlParser.cs:731-742, 697-708 | Images nested inside `<p>`/`<li>` are emitted after the whole paragraph text — mid-paragraph inline images change reading order |

### 7.3 Core services (10)

| ID | Type | Status | Location | Issue |
|---|---|---|---|---|
| SVC-02 | robustness | CONFIRMED | PluginDownloadService.cs:500-501, 545-546 | Pre-existing model/dictionary files skipped on existence + length>0 only — corrupt/wrong files accepted forever; no verify/repair action |
| SVC-03 | security | RISK | PluginDownloadService.cs:710, 821/827, 865/871 | `ResolveSafeExtractPath` checks `:` only in `segments[0]` — NTFS alternate-data-stream writes possible in non-first segments (confined to destination root; inert for dictionary loaders) |
| SVC-04 | security | RISK | SingleInstanceService.cs:40-42, 213-217; App.axaml.cs:88-114 | IPC pipe name deterministic/guessable (`SHA256(UserName)[..12]`); same-user processes can request opening arbitrary existing paths incl. UNC → NTLM hash leak; `PipeOptions.CurrentUserOnly` limits scope |
| SVC-05 | performance | CONFIRMED | PageCacheManager.cs:21-22, 341-359 | `_sizeCache`/`_infoCache` metadata dictionaries never evicted (bounded by Pages.Count; a few MB per tab on pathological archives) |
| SVC-06 | performance | CONFIRMED | LogService.cs:159, 227-250, 75-110 | File opened/closed per entry + `Directory.CreateDirectory` per entry; single `.1` rotation generation; blocking `Flush` on UI thread at shutdown (≤500 ms); path captured at enqueue time |
| SVC-07 | security | RISK | LibraryBackupService.cs:497-524, 541-573, 645 | Backup import stores arbitrary `FilePath` strings (no scheme/UNC validation); `RegenerateCoversAsync` later opens them — crafted backup can list arbitrary paths and trigger SMB connections (NTLM leak) |
| SVC-08 | data-validation | CONFIRMED | LibraryBackupService.cs:383, 735, 746 | Highlight `EndBlockIndex` not validated on import (`-7` or `BlockIndex-5` persist); rendering may misbehave until deleted |
| SVC-09 | security/DoS | RISK | PlatformService.cs:477-491, 575-589, 407-416 | Clipboard image pipeline bypasses the SEC-02 DecodeBounds gate — huge clipboard PNG decoded at full resolution; clipboard-dropped file read in full with no size cap |
| SVC-10 | robustness | RISK | PluginDownloadService.cs:288-290 | Dictionary install deletes old dir **before** atomic move — crash in between leaves neither installed; leftover stage dirs never adopted |
| SVC-11 | performance | CONFIRMED | LocalizationService.cs:120-128 | `LookupRaw` allocates array + LINQ distinct chain per lookup on every localized label; fallback chain changes only on language change |

### 7.4 Comic sources / OCR / Translation (19)

| ID | Type | Status | Location | Issue |
|---|---|---|---|---|
| SRC-06 | correctness | CONFIRMED | ZipComicSource.cs:33; SharpCompressComicSource.cs:171 | File held without `FileShare.Delete` — open CBZs can't be moved/deleted/renamed (inconsistent with PdfComicSource and the codebase's own comments) |
| SRC-07 | correctness | CONFIRMED | ZipComicSource.cs:40-42 vs SharpCompressComicSource.cs:62-65 | ComicInfo.xml lookup differs: ZIP root-only, SharpCompress any-depth; duplicate-handling policies differ |
| SRC-08 | data-integrity | RISK | SharpCompressComicSource.cs:105-114, 426-444 | Non-solid archives: duplicate entry keys collapse to the first (`TryAdd`) — second page shows the first entry's bytes (solid mode was fixed with queues; non-solid wasn't) |
| SRC-09 | maintainability | CONFIRMED | SharpCompressComicSource.cs:22-24 vs 91 | Comment documents `OrdinalIgnoreCase` but the dictionary is built with `Ordinal` — a maintainer "fixing" the code to match could break dequeue matching |
| SRC-10 | correctness | RISK | FolderComicSource.cs:60, 86-91 | TOCTOU on page open (deleted file throws out of `GetPageBytesAsync`, callers catch broadly); `"*.*"` glob skips extensionless files on Unix |
| SRC-11 | correctness | RISK | OnnxOcrService.cs:990-997 | CTC decode silently drops out-of-charset classes; `charset.Count → ' '` masks dict/model mismatches; empty charset yields near-empty output with success-ish results |
| SRC-12 | performance | RISK | WindowsOcrService.cs:131-161, 267 | Systemic failures (missing language pack → null engine) still run the full 6-pass retry ladder, re-creating the engine and re-preprocessing per pass |
| SRC-13 | data-integrity | CONFIRMED | OnnxTranslationService.cs:296-300, 398-419 | Translation LRU cache stores failed/empty results permanently — transient empties never retried in-session |
| SRC-14 | performance | CONFIRMED | OnnxTranslationService.cs:291, 307 | Progress reports `sb.ToString()` per segment — O(n²) cumulative string allocation for long books |
| SRC-15 | maintainability | CONFIRMED | OnnxOcrService.cs:217-229 | Session pool "LRU" eviction is actually insertion-order FIFO (comment claims LRU); hot recognizers can be evicted |
| SRC-16 | i18n | RISK | SentencePieceUnigramTokenizer.cs:15, 126-150 | Hardcoded FormKC normalization + constant −100 unknown penalty; ignores the `.spm` model's own normalizer config — script-dependent `<unk>` spam |
| SRC-17 | correctness | RISK | OnnxTranslationService.cs:591-596 | Decoder argmax assumes rank-3 logits `[1, seq, vocab]`; rank-2 exports produce garbage/exception (OCR side handles both ranks) |
| SRC-18 | performance | CONFIRMED | OnnxTranslationService.cs:26, 125-138, 312-325 | Translation fully serialized behind one gate; deferred unload can leave a model resident indefinitely; a 10-min translation blocks everything |
| SRC-19 | resource-leak | CONFIRMED | WindowsOcrService.cs:820-832 | COM initialized per thread (MTA, `[ThreadStatic]`) but never uninitialized — standard practice, harmless, noted for completeness |
| SRC-20 | performance | RISK | OnnxTranslationService.cs:812-826; TranslationModelCatalog.cs:302-325 | Very large models (NLLB 1.3B FP32 ≈7.5 GB) load without memory guards — OOM risk on limited-RAM machines after minutes of I/O |
| SRC-21 | performance | CONFIRMED | PdfComicSource.cs:109-118 | `GetPageBytesAsync` re-encodes the rendered page to PNG quality 100 — doubles per-page CPU vs other sources for byte-only callers |
| SRC-22 | performance | CONFIRMED | OnnxOcrService.cs:431-434 | OCR copies the whole bitmap before inference — transient 2× memory on huge scans (page crops limit real impact) |
| SRC-23 | i18n | CONFIRMED | OcrTextPostProcessor.cs:124-128 | `FormatScannedBubbleText` lowercases with `CurrentCulture` — Turkish `I→ı` alters language-independent content |
| SRC-24 | security | RISK | OcrModelDiscovery.cs:55-154; TranslationModelDiscovery.cs:99-153 | Installed models never re-verified against catalog hashes (existence/size only) — corrupted/tampered files loaded by ONNX Runtime |

### 7.5 Reader & shell ViewModels (16)

| ID | Type | Status | Location | Issue |
|---|---|---|---|---|
| VMR-08 | correctness | RISK | MainWindowViewModel.cs:1077-1085, 1194-1216 | Continue-reading dialog state (`_pendingContinueReader`/page/prompt) overwritten by a second open before answering — first book silently left at page 0 |
| VMR-09 | maintainability | CONFIRMED | ReaderViewModel.cs (23 sites); MainWindowViewModel.cs (13 sites) | Pervasive unobserved fire-and-forget (`_ = Task...`) with inconsistent exception handling; MainWindow has the right helper (`FireAndForget`/`ObserveAsync`) but Reader never uses it |
| VMR-10 | resource-leak | RISK | TabViewModel.cs:156-185 | `SetExplorer` same-instance call with `ownsInstance:false` silently drops ownership — instance orphaned, never disposed (no current call site triggers it) |
| VMR-11 | resource-leak | RISK | MainWindowViewModel.cs:219-321 vs 1953-1997 | Library/SettingsVm/BatchExport subscriptions never removed in `Dispose` — late events during shutdown could act on a disposed shell (practically unreachable) |
| VMR-12 | performance | CONFIRMED | MainWindowViewModel.cs:528-542, 1072-1089 | Duplicate page render on open/activate (generation guard makes it safe but doubles cache probing/precaching work per open) |
| VMR-13 | concurrency | RISK | ReaderViewModel.cs:4154, 4173 vs 3069-3082 | `_guidedAutoTtsCts?.Token` read relies on dispose-ordering discipline (CTS disposed before flag cleared) — one refactor from `ObjectDisposedException` |
| VMR-14 | correctness | RISK | ReaderViewModel.cs:3149-3170 | Guided translation loop re-reads mutable UI selection per block — changing target mid-queue produces a mixed-language speech queue; null-forgiveness assumes selection can't vanish |
| VMR-15 | maintainability | CONFIRMED | ReaderViewModel.cs:706; MainWindowViewModel.cs:200 | `PageCacheManager` and the shared OCR fallback created without `LogService` — precache/OCR errors bypass logging |
| VMR-16 | concurrency | RISK | MainWindowViewModel.cs:360-374 | `EndLoading` counter race: `Interlocked.Exchange(0)` between Decrement and re-check can erase a concurrent `BeginLoading` — overlay can clear early (not reproducible today; API not thread-safe by design) |
| VMR-17 | correctness | CONFIRMED | MainWindowViewModel.cs:472-483 | Session-restored tabs never added to `_tabHistory` — MRU ordering treats them as unknown |
| VMR-18 | correctness | RISK | MainWindowViewModel.cs:607-608 | `SelectTab(null)` inserts null into history and sets `ActiveTab = null` (all other tab APIs null-check) |
| VMR-19 | performance | CONFIRMED | MainWindowViewModel.cs:706-723, 749-760 | Clipboard image decoded twice (validate + source); non-Windows presence check materializes the entire clipboard image |
| VMR-20 | performance | RISK | ReaderViewModel.cs:689-692 | Per-reader OCR/TTS fallback (`OcrServiceFactory.Create(logService)`) would create heavy ONNX/Sherpa instances per tab on the UI thread if a construction path ever omits the shared services |
| VMR-21 | performance | CONFIRMED | ReaderViewModel.cs:983-995, 1019 | `UnloadWebtoonPagesOutside` scans the entire page collection on every webtoon page change (O(N) on the UI thread inside a scroll callback) |
| VMR-22 | maintainability | CONFIRMED | ReaderViewModel.cs:3043-3046, 4205 | VM depends on View/Controls statics (`ComicCanvasControl.CreateFilteredPaintScope`, `EpubReaderView.BuildTranslationUrl`) — two owners of the filter pipeline can drift; VM untestable headless |
| VMR-23 | maintainability | CONFIRMED | ReaderViewModel.cs:2553-2567, 2455-2466, 753-754 | Guided TTS delay persisted to two stores with different semantics (per-comic `ComicImage` + global `_settings`) — two sources of truth for one knob |

### 7.6 Library / Explorer / Settings ViewModels (12)

| ID | Type | Status | Location | Issue |
|---|---|---|---|---|
| VML-08 | robustness | CONFIRMED | ExplorerViewModel.cs:402-411 | Localization-change handler lacks the `_disposed` guard LibraryViewModel has — post-disposal collection mutations reachable via per-tab disposal |
| VML-10 | robustness | RISK | SettingsViewModel.cs:1235-1291 | VACUUM/cache-clear can fail with SQLITE_BUSY under concurrent readers; raw `ex.Message` surfaced, no retry, no localized message |
| VML-11 | performance | RISK | SettingsViewModel.cs:1227-1232 | File-association apply performs registry writes synchronously on the UI thread (hundreds of ms possible) |
| VML-12 | performance | CONFIRMED | SettingsViewModel.cs:326-327 | Settings VM ctor scans the fonts folder synchronously on the UI thread at startup (DI singleton) |
| VML-13 | maintainability | CONFIRMED | ExplorerViewModel.cs:3158-3170, 466-472 | Dead code: `SaveDriveLastPaths` and sync `RefreshLibraryBadges` never called — sync badge path would be a VML-01-class regression if wired |
| VML-14 | resource-mgmt | CONFIRMED | ExplorerViewModel.cs:219, 212-213 | `_incrementalCoverSemaphore` undisposed; back/forward stacks uncapped (strings only) |
| VML-15 | data-integrity | RISK | SettingsViewModel.cs:366-394 | Debounced slider saves (300 ms) lost on crash/kill (self-healing on next change) |
| VML-16 | threading | RISK | SettingsViewModel.cs:1409 | Plugin refresh mutates shared `HybridOcrService.ActiveEngine` from a background thread — belongs in the UI-thread apply phase |
| VML-17 | i18n | CONFIRMED | ExplorerViewModel.cs:69, 153, 165-173 | Date/size formatting ignores user culture (hardcoded `"yyyy-MM-dd HH:mm"`, fixed byte units) |
| VML-18 | performance | RISK | ExplorerViewModel.cs:398, 534-550 | Drive enumeration in ctor uses the sync path; `IsReady` on a dead mapped network drive can block seconds at startup and per new explorer tab |
| VML-19 | resource-mgmt | CONFIRMED | SettingsViewModel.cs:1155-1166, 396-412 | Dispose cancels 6 download CTSs without disposing; flush early-return skips debounce-CTS cleanup |
| VML-20 | maintainability | CONFIRMED | SettingsViewModel.cs:1303-1310, 1006-1013 | `IndexToBgKey` maps custom-color index 5 to "default" (trap for future callers); export-format change silently resets tuned quality without confirmation |

### 7.7 EPUB VMs & dialogs (15)

| ID | Type | Status | Location | Issue |
|---|---|---|---|---|
| VME-05 | concurrency | RISK | EpubReaderViewModel.cs:1215-1226 | `Dispose` awaits only the search task before `_book.Dispose()`; `_chapterLoadTask`/`_fontsLoadTask`/`_ttsNextChapterLoadTask` unobserved (EpubBook's internal guards limit damage; confusing shutdown HUD possible) |
| VME-06 | i18n | CONFIRMED | EpubReaderViewModel.cs:876-882 | Hardcoded Spanish chapter-load-failure HUD + raw exception text (every other string goes through `_loc[...]`) |
| VME-07 | correctness | CONFIRMED | EpubReaderViewModel.Search.cs:295-304 | Scroll-mode search fallback hardcodes `OrdinalIgnoreCase`, ignoring the case-sensitivity toggle the paginated path honors |
| VME-08 | correctness | RISK | EpubReaderViewModel.Annotations.cs:39-42 | Annotation load failures silently swallowed — panels appear empty with no log/feedback, indistinguishable from "no annotations" |
| VME-09 | UI | RISK | AudioExportDialogViewModel.cs:266-291, 186-212 | Async FFmpeg detection can flip format WAV→MP3 before the user touches the format combo, silently replacing a user-picked output folder with the default path |
| VME-10 | concurrency | RISK | TranslationWindowViewModel.cs:194-199, 253-261 | Superseded translation CTS disposed immediately after its await; if the service holds the token past cancellation, `ObjectDisposedException` can surface |
| VME-11 | UI | RISK | AudioExportDialogViewModel.cs:371-379 | Output-path browse not gated during an active export — UI shows a target the export isn't writing to |
| VME-12 | maintainability | RISK | ComicEffectsViewModel.cs:125-145, 169-194, 296-317 | Suppression flags without try/finally — a throw inside the window sticks `_suppressSync` true and silently kills the live effects preview |
| VME-13 | UI | RISK | BatchExportViewModel.cs:504-507, 550-557, 691-696 | `RunConversionAsync` early-return (invalid suffix) leaves `IsOpen=false` + progress modal open — user stuck (unreachable via UI today; latent trap) |
| VME-14 | data-integrity | RISK | BatchExportViewModel.cs:610, 658-667, 706-709 | Temp conversion files (`*.tmp_{guid}`) orphaned if the process dies mid-conversion — no startup sweep |
| VME-15 | correctness | RISK | EpubReaderViewModel.Tts.cs:557-573, 162-168, 673-676 | TTS auto-advance targets a page of the OLD pagination snapshot; if pagination changed between snapshot and advance, `SpeakVisibleBlock` returns silently — bar shows "playing", nothing narrated, no completion will ever arrive |
| VME-16 | data-integrity | RISK | EpubReaderViewModel.Options.cs:46-54 | Debounced book-options save reads the mutable `_ebookSettings` from a background thread — torn snapshot possible (new FontKey + old FontSize) |
| VME-17 | correctness | RISK | EpubReaderViewModel.Options.cs:408-478 | `ResetAllOptions` doesn't reset TocWidth, IsTocVisible, SidePanelTabIndex, ClickToTurnPage, ShowHighlights — all persisted per book |
| VME-18 | maintainability | CONFIRMED | BatchExportViewModel.cs:63, 531-538; ExportDialogViewModel.cs:32, 287-297 | Stale `_formatIndex` comments (omit jpg) + format/scale mapping duplicated across both export dialogs — drift already visible |
| VME-19 | UI | CONFIRMED | EpubReaderViewModel.cs:1007-1011, 1166 | Scroll-mode progress/percent moves only at chapter boundaries; resumption lands at chapter start, ignoring within-chapter position (design limitation) |

### 7.8 Views / Controls / Styles (14)

| ID | Type | Status | Location | Issue |
|---|---|---|---|---|
| UIW-07 | resource-lifecycle | RISK | ReaderView.axaml.cs:1092-1148 | OCR crop ownership flag (`cropTransferred = true`) set **before** the async hand-off — if `ProcessOcrCropAsync` throws early, a multi-MB bitmap leaks (flag can't distinguish handed-off from attempted) |
| UIW-08 | robustness | CONFIRMED | FloatingPanelDragHelper.cs:119-128, 139, 197 | Double position-changed callback per pointer move; `CancelDrag`/`CancelResize` don't release pointer capture (swallowed clicks until next release) |
| UIW-09 | architecture | CONFIRMED | ReaderView.axaml.cs:350, 771; LibraryView.axaml.cs:164-165, 225; MainWindow.axaml.cs:297-358 | Cross-view coupling through `MainWindow.DataContext` shape and `FindDescendantOfType` visual-tree walks for key routing — renames/relocations silently break routing; views untestable in isolation |
| UIW-10 | theming | CONFIRMED | MainWindow.axaml:431, 449; BatchExportDialog.axaml:10, 143, 151, 210, 234; ExportDialog.axaml:8, 82; HelpDialog.axaml:8; ComicEffectsPanel.axaml:226; AudioExportWindow.axaml:19-20, 120-124; TtsSettingsContent.axaml:47; AppStyles.axaml:20-21 | Hardcoded non-theme colors: five different scrim alphas (`#77`-`#B0`), night filter `#ff8c00`, status colors — off-palette in light theme |
| UIW-11 | code-smell | CONFIRMED | SettingsDrawerView.axaml (~20 sites); ComicEffectsPanel.axaml (9); TtsSettingsContent.axaml (4) | ~30 reset tooltips hardcode VM default values (drift when defaults change); `"_export"` watermark reads like a leaked XAML escape |
| UIW-12 | privacy/i18n | CONFIRMED | EpubReaderView.axaml.cs:1853-1884 (+1662, 1869, 2153); EpubBlockRenderer.cs:230, 441 | Web translation: target language follows UI language (no user choice, `"es"` hardcoded fallback); full selected text embedded in third-party URLs (browser history/proxy logging, no warning); Spanish diagnostics strings |
| UIW-13 | robustness | RISK | AudioExportWindow.axaml.cs:29-36 | Close-block during export relies entirely on the VM command eventually invoking `RequestClose` — if cancellation fails, the window becomes un-closable by any means |
| UIW-14 | correctness | RISK | EpubBlockRenderer.cs:990-993 | Book-global highlights (`BlockIndex < 0`) render on paragraphs but are silently skipped inside table cells — inconsistent visual behavior |
| UIW-15 | UX | CONFIRMED | BatchExportDialog.axaml:142-252; code-behind | BatchExportDialog sub-panels (effects, export options, recursive prompt, delete confirm) have no Escape handling — inconsistent with the app's Escape-everywhere pattern |
| UIW-16 | code-smell | CONFIRMED | HelpDialog.axaml:141; HelpDialog.axaml.cs:18 | Website URL duplicated as independent literals in XAML and code-behind (drift risk) |
| UIW-17 | performance | CONFIRMED | ComicCanvasControl.cs:1342-1358 | Per-draw `PeekPixels` + `SKImage.FromPixels` allocation in the sampling path — steady garbage during pan/zoom/magnifier animation (16-60 fps) |
| UIW-18 | performance | CONFIRMED | EpubBlockRenderer.cs:600-636 | Table column-width normalization adds/subtracts 1 px at a time — thousands of iterations for wide tables with few columns |
| UIW-19 | maintainability | CONFIRMED | MainWindow.axaml.cs:232-287, 828-~1580; MainWindow.axaml:110-119 | Monolithic ~750-line `OnKeyDown` if/else chain + parallel focus-restore if/else chains (asymmetry between them is an existing bug class); all main views instantiated eagerly at startup |
| UIW-20 | code-smell | CONFIRMED | ComicCanvasControl.cs:471, 780, 312-313; JustifiedParagraphControl.cs:25, 31-34; ReaderView.axaml.cs:139-142 | Duplicated constants (zoom clamp `0.25, 4.0` in two places) and three hand-rolled static cursor caches; `BrushCache` never evicted |

---

## 8. Index by type

Each finding is listed once under its primary type.

| Type | Findings |
|---|---|
| **Concurrency** (11) | EPB-01 (H), EPB-22, BOOT-04 (M), BOOT-05, BOOT-06, BOOT-07, VMR-13, VMR-16, VME-01 (M), VME-05, VME-10 |
| **Correctness** (27) | EPB-02 (M), EPB-03 (M), EPB-11, EPB-12, EPB-15, EPB-21, EPB-27, EPB-29, BOOT-03, BOOT-13, BOOT-15, SRC-01 (M), SRC-02 (M), SRC-06, SRC-07, SRC-10, SRC-11, SRC-17, VMR-06 (M), VMR-08, VMR-14, VMR-17, VMR-18, VML-05 (M), VML-07 (M), VME-02 (M), VME-07, VME-15, VME-17, UIW-14 |
| **Performance** (37) | EPB-04 (M), EPB-05 (M), EPB-06 (M), EPB-09 (M), EPB-16, EPB-19 (M), EPB-24, EPB-28, SVC-05, SVC-06, SVC-11, SRC-03 (M), SRC-12, SRC-14, SRC-18, SRC-20, SRC-21, SRC-22, VMR-03 (M), VMR-04 (M), VMR-07 (M), VMR-12, VMR-19, VMR-20, VMR-21, VML-01 (H), VML-03 (M), VML-04 (M), VML-06 (M), VML-11, VML-12, VML-18, VME-04 (M), UIW-03 (M), UIW-05 (M), UIW-17, UIW-18 |
| **Security / trust boundaries** (8) | SVC-01 (M), SVC-03, SVC-04, SVC-07, SVC-09, SRC-24, EPB-20, UIW-12 (privacy) |
| **Data integrity / validation** (12) | BOOT-09 (M), BOOT-17, EPB-08 (M), EPB-23, EPB-26, SRC-08, SRC-13, VMR-05 (M), VML-02 (M), VML-15, VME-14, VME-16, SVC-08 |
| **Resource leak / lifecycle** (9) | VMR-02 (M), EPB-14, VMR-10, VMR-11, SRC-19, VML-14, VML-19, UIW-07, BOOT-08 |
| **UI / UX** (10) | VMR-01 (M), VME-03 (M), UIW-01 (M), UIW-02 (M), EPB-18, VME-09, VME-11, VME-13, VME-19, UIW-15 |
| **i18n / localization** (6) | VME-06, SRC-16, SRC-23, VML-17, UIW-11, UIW-12 |
| **Robustness / hardening** (7) | SVC-02, SVC-10, VML-08, VML-10, UIW-06 (M), UIW-08, UIW-13 |
| **Functionality** (3) | BOOT-02, BOOT-15*, EPB-07 (M) |
| **Maintainability / code smell / architecture** (20+) | BOOT-11, EPB-13, EPB-25, SRC-09, SRC-15, VMR-09, VMR-15, VMR-22, VMR-23, VML-13, VML-20, VME-12, VME-18, UIW-09, UIW-16, UIW-19, UIW-20, VML-14 (mgmt), VML-19 (mgmt), BOOT-16, BOOT-10, BOOT-12, BOOT-14 |

\* BOOT-15 also functional-UX. Type assignments are primary-classification; several findings have secondary aspects (e.g., UIW-12 is privacy + i18n).

## 9. Recommended fix priority (top of the backlog)

1. **EPB-01** (High) — single-owner audio thread or per-call `MakeContextCurrent`; removes a whole class of "works on my machine" Piper-audio bugs.
2. **VML-01** (High) — async/in-place library refresh; removes the dominant large-library freeze.
3. **SRC-01 + SRC-05** (Medium) — per-entry fault tolerance and per-segment error isolation: the two worst *silent* failure modes (half-readable solid comics; lost translations).
4. **BOOT-01/BOOT-17** (Medium/Low) — crash reporter before services + transactional schema init: every field startup failure becomes diagnosable.
5. **VML-09 + VME-12** (Medium/Low) — exception-safe suppression flags: one-line-per-site fix eliminating silent settings/effects-loss modes.
6. **VMR-02 + VMR-09** (Medium/Low) — render-pipeline exception safety + unified fire-and-forget observation.
7. **VMR-03/04 + VME-04** (Medium) — move sync SQLite/initialization off the UI thread.
8. **UIW-01** (Medium) — Escape/Cancel path for the loading overlay.
9. **SRC-02** (Medium) — retire hand-rolled WinRT vtable dispatch (latent crash risk on OS updates).
10. **SVC-01 + SVC-04/07** (Medium/Low) — integrity pinning for dictionaries and UNC rejection in IPC/backup paths.

The full 78-proposal roadmap is in `qwen4.mxfp8-report-mejoras.md`.

---

## Appendix — Traceability: analyzed files (135 files, 74,386 lines)

Every file below was read completely, line by line, before findings were cataloged. Line counts verified with `(Get-Content).Count`.

| File | Lines | | File | Lines |
|---|---:|---|---|---:|
| src\LupasReader\App.axaml | 75 | | src\LupasReader\Services\Epub\PiperVoiceDiscovery.cs | 552 |
| src\LupasReader\App.axaml.cs | 262 | | src\LupasReader\Services\Epub\SherpaTtsService.cs | 909 |
| src\LupasReader\app.manifest | 9 | | src\LupasReader\Services\Epub\StarDictService.cs | 779 |
| src\LupasReader\LupasReader.csproj | 60 | | src\LupasReader\Services\Epub\TextBookParser.cs | 164 |
| src\LupasReader\Program.cs | 36 | | src\LupasReader\Services\Epub\TtsService.cs | 1,235 |
| src\LupasReader\Assets\Locales\ca.json | 788 | | src\LupasReader\Services\EpubExportService.cs | 385 |
| src\LupasReader\Assets\Locales\en.json | 788 | | src\LupasReader\Services\ExplorerCoverService.cs | 142 |
| src\LupasReader\Assets\Locales\es.json | 788 | | src\LupasReader\Services\FileAssociationService.cs | 143 |
| src\LupasReader\Assets\Locales\fr.json | 788 | | src\LupasReader\Services\HiddenControlFocusGuard.cs | 66 |
| src\LupasReader\Assets\Locales\it.json | 788 | | src\LupasReader\Services\ImageProcessingService.cs | 634 |
| src\LupasReader\Assets\Locales\pt.json | 788 | | src\LupasReader\Services\LibraryBackupService.cs | 785 |
| src\LupasReader\Controls\ColorSwatchButton.cs | 117 | | src\LupasReader\Services\LocalizationService.cs | 138 |
| src\LupasReader\Controls\ComicCanvasControl.cs | 1,470 | | src\LupasReader\Services\LogService.cs | 266 |
| src\LupasReader\Controls\JustifiedParagraphControl.cs | 1,387 | | src\LupasReader\Services\Ocr\HybridOcrService.cs | 89 |
| src\LupasReader\Controls\WebtoonPageControl.cs | 188 | | src\LupasReader\Services\Ocr\IOcrService.cs | 36 |
| src\LupasReader\Data\AppDatabase.cs | 372 | | src\LupasReader\Services\Ocr\OcrModelCatalog.cs | 189 |
| src\LupasReader\Data\EbookAnnotationRepository.cs | 245 | | src\LupasReader\Services\Ocr\OcrModelDiscovery.cs | 245 |
| src\LupasReader\Data\EffectPresetRepository.cs | 123 | | src\LupasReader\Services\Ocr\OcrTextPostProcessor.cs | 411 |
| src\LupasReader\Data\ExplorerRepository.cs | 282 | | src\LupasReader\Services\Ocr\OnnxOcrService.cs | 1,014 |
| src\LupasReader\Data\LibraryRepository.cs | 1,053 | | src\LupasReader\Services\Ocr\WindowsOcrService.cs | 848 |
| src\LupasReader\Data\SessionRepository.cs | 79 | | src\LupasReader\Services\PageCacheManager.cs | 387 |
| src\LupasReader\Data\SettingsRepository.cs | 392 | | src\LupasReader\Services\PdfExportService.cs | 365 |
| src\LupasReader\Data\ShortcutRepository.cs | 122 | | src\LupasReader\Services\PlatformService.cs | 841 |
| src\LupasReader\Data\ThumbnailCacheRepository.cs | 126 | | src\LupasReader\Services\PluginDownloadService.cs | 882 |
| src\LupasReader\Models\ComicMetadata.cs | 34 | | src\LupasReader\Services\ShortcutService.cs | 493 |
| src\LupasReader\Models\ComicModels.cs | 22 | | src\LupasReader\Services\SingleInstanceService.cs | 259 |
| src\LupasReader\Models\Enums.cs | 71 | | src\LupasReader\Services\Sources\ClipboardComicSource.cs | 52 |
| src\LupasReader\Models\SettingsAndLibraryModels.cs | 361 | | src\LupasReader\Services\Sources\ComicSourceFactory.cs | 152 |
| src\LupasReader\Models\SharedBitmap.cs | 80 | | src\LupasReader\Services\Sources\ComicSourceHelpers.cs | 248 |
| src\LupasReader\Models\ShortcutModels.cs | 110 | | src\LupasReader\Services\Sources\EpubComicSource.cs | 75 |
| src\LupasReader\Services\CbzExportService.cs | 208 | | src\LupasReader\Services\Sources\FolderComicSource.cs | 110 |
| src\LupasReader\Services\ComicInfoParser.cs | 131 | | src\LupasReader\Services\Sources\IComicSource.cs | 23 |
| src\LupasReader\Services\ComicPanelDetectorService.cs | 967 | | src\LupasReader\Services\Sources\NaturalSortComparer.cs | 76 |
| src\LupasReader\Services\Epub\AudioExportService.cs | 972 | | src\LupasReader\Services\Sources\PdfComicSource.cs | 195 |
| src\LupasReader\Services\Epub\EpubBook.cs | 1,007 | | src\LupasReader\Services\Sources\RarComicSource.cs | 16 |
| src\LupasReader\Services\Epub\EpubCoverRenderer.cs | 223 | | src\LupasReader\Services\Sources\SevenZipComicSource.cs | 26 |
| src\LupasReader\Services\Epub\EpubCssParser.cs | 1,092 | | src\LupasReader\Services\Sources\SharpCompressComicSource.cs | 566 |
| src\LupasReader\Services\Epub\EpubFontService.cs | 147 | | src\LupasReader\Services\Sources\TarComicSource.cs | 15 |
| src\LupasReader\Services\Epub\EpubHtmlParser.cs | 1,225 | | src\LupasReader\Services\Sources\ZipComicSource.cs | 184 |
| src\LupasReader\Services\Epub\EpubHyphenator.cs | 346 | | src\LupasReader\Services\Translation\ITranslationService.cs | 42 |
| src\LupasReader\Services\Epub\Fb2Parser.cs | 674 | | src\LupasReader\Services\Translation\OnnxTranslationService.cs | 1,069 |
| src\LupasReader\Services\Epub\MarkdownBookParser.cs | 750 | | src\LupasReader\Services\Translation\SentencePieceUnigramTokenizer.cs | 255 |
| src\LupasReader\Services\Epub\OpenAlAudioPlayer.cs | 577 | | src\LupasReader\Services\Translation\TranslationModelCatalog.cs | 405 |
| src\LupasReader\Services\Epub\PiperVoiceCatalog.cs | 192 | | src\LupasReader\Services\Translation\TranslationModelDiscovery.cs | 206 |
| src\LupasReader\Styles\AppStyles.axaml | 234 | | src\LupasReader\ViewModels\AudioExportDialogViewModel.cs | 569 |
| src\LupasReader\ViewModels\BatchExportViewModel.cs | 734 | | src\LupasReader\ViewModels\ComicEffectsViewModel.cs | 360 |
| src\LupasReader\ViewModels\EpubReaderViewModel.Annotations.cs | 266 | | src\LupasReader\ViewModels\EpubReaderViewModel.cs | 1,229 |
| src\LupasReader\ViewModels\EpubReaderViewModel.Options.cs | 659 | | src\LupasReader\ViewModels\EpubReaderViewModel.Search.cs | 328 |
| src\LupasReader\ViewModels\EpubReaderViewModel.Tts.cs | 855 | | src\LupasReader\ViewModels\ExplorerViewModel.cs | 3,213 |
| src\LupasReader\ViewModels\ExportDialogViewModel.cs | 370 | | src\LupasReader\ViewModels\HelpDialogViewModel.cs | 460 |
| src\LupasReader\ViewModels\LibraryViewModel.cs | 2,656 | | src\LupasReader\ViewModels\MainWindowViewModel.cs | 2,005 |
| src\LupasReader\ViewModels\ReaderViewModel.cs | 4,403 | | src\LupasReader\ViewModels\SettingsViewModel.cs | 1,887 |
| src\LupasReader\ViewModels\TabViewModel.cs | 220 | | src\LupasReader\ViewModels\TranslationWindowViewModel.cs | 263 |
| src\LupasReader\ViewModels\ViewModelBase.cs | 7 | | src\LupasReader\Views\AudioExportWindow.axaml | 182 |
| src\LupasReader\Views\AudioExportWindow.axaml.cs | 76 | | src\LupasReader\Views\BatchExportDialog.axaml | 254 |
| src\LupasReader\Views\BatchExportDialog.axaml.cs | 59 | | src\LupasReader\Views\ComicEffectsPanel.axaml | 249 |
| src\LupasReader\Views\ComicEffectsPanel.axaml.cs | 78 | | src\LupasReader\Views\EpubReaderView.axaml | 1,115 |
| src\LupasReader\Views\EpubReaderView.axaml.cs | 2,775 | | src\LupasReader\Views\ExplorerView.axaml | 1,048 |
| src\LupasReader\Views\ExplorerView.axaml.cs | 1,035 | | src\LupasReader\Views\ExportDialog.axaml | 98 |
| src\LupasReader\Views\ExportDialog.axaml.cs | 11 | | src\LupasReader\Views\HelpDialog.axaml | 180 |
| src\LupasReader\Views\HelpDialog.axaml.cs | 25 | | src\LupasReader\Views\Helpers\EpubBlockRenderer.cs | 1,192 |
| src\LupasReader\Views\Helpers\FloatingPanelDragHelper.cs | 198 | | src\LupasReader\Views\LibraryView.axaml | 794 |
| src\LupasReader\Views\LibraryView.axaml.cs | 1,308 | | src\LupasReader\Views\MainWindow.axaml | 452 |
| src\LupasReader\Views\MainWindow.axaml.cs | 1,675 | | src\LupasReader\Views\ReaderView.axaml | 1,197 |
| src\LupasReader\Views\ReaderView.axaml.cs | 1,916 | | src\LupasReader\Views\SettingsDrawerView.axaml | 1,246 |
| src\LupasReader\Views\SettingsDrawerView.axaml.cs | 11 | | src\LupasReader\Views\TtsSettingsContent.axaml | 135 |
| src\LupasReader\Views\TtsSettingsContent.axaml.cs | 21 | | src\LupasReader\Views\TtsSettingsWindow.axaml | 26 |
| src\LupasReader\Views\TtsSettingsWindow.axaml.cs | 25 | | | |

**Total: 135 files · 74,386 lines · 100% read coverage.**

*End of bug catalog.*