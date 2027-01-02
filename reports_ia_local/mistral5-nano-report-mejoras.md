# LupasReader — Architecture, Technical and Functional Improvement Report

## 1. Purpose and prioritization

This report proposes changes based only on the source under `src/LupasReader`. Priorities reflect potential impact on availability, data integrity, security and maintainability. Recommendations are separated from the bug catalog so that architectural improvements are not confused with reproduced defects.

## 2. Priority 0 — availability, integrity and ownership

| ID | Priority | Category | Proposal | Evidence and expected benefit |
|---|---|---|---|---|
| IMP-001 | P0 | Parser security | Add a maximum nesting depth to HTML, FB2 and Markdown block/inline traversal. Flatten or reject content beyond the limit instead of recursing indefinitely. | `EpubHtmlParser.cs:602,694,763,930,998`, `Fb2Parser.cs:343,364,603,642`, and `MarkdownBookParser.cs:465` recursively process input-controlled markup without a depth guard. This reduces the risk of stack exhaustion from crafted books. |
| IMP-002 | P0 | Resource security | Add maximum entry/page counts for archives and books, in addition to the existing per-entry byte limits. | `ZipComicSource.cs:59-67`, `SharpCompressComicSource.cs:82-89`, `FolderComicSource.cs:60-65`, `PdfComicSource.cs:44-48`, and `EpubBook.cs:132,261` can build page/metadata collections without a count ceiling. A global budget will reduce memory and CPU denial-of-service risk. |
| IMP-003 | P0 | Service ownership | Introduce a TTS arbitration service or per-tab speech sessions. Do not call `Stop()` on a shared engine from an unrelated tab's disposal. | `App.axaml.cs:218` registers one TTS service; `MainWindowViewModel.cs:798,1058,1155` shares it across tabs; `ReaderViewModel.cs:4381-4384` and `EpubReaderViewModel.cs:1177-1183` stop it unconditionally. This prevents cross-tab playback interruption and event cross-talk. |
| IMP-004 | P0 | Async error handling | Route every discarded task through a common `FireAndForget`/`ObserveAsync` helper that catches and logs all exceptions, or await tasks explicitly. | Numerous `_ = RenderCurrentPageAsync()` calls occur in `ReaderViewModel.cs` (for example `1458`, `1651`, `1687`, `1863`, `1987`, `1997`, `2142`, `2607`, `2615`, `2664`), while the method's outer catch handles only cancellation at `1216-1220`. A consistent policy prevents unobserved exceptions. |
| IMP-005 | P0 | Data consistency | Serialize immutable snapshots for all debounced settings writes. Clone settings at scheduling time and pass the snapshot to the background task. | `EpubReaderViewModel.Options.cs:46-61` passes the live `_ebookSettings` object at `:54`; `ReaderViewModel.cs:2503-2512` similarly saves the live `_settings`. This avoids torn JSON and lost updates while the UI continues to mutate state. |
| IMP-006 | P0 | Native resource safety | Acquire a reference before every `SharedBitmap.Bitmap` check/use and release it in `finally`. Make ownership explicit at the API boundary. | `ReaderViewModel.cs:2885-2910` and `3086-3093` check `LeftBitmap?.Bitmap` and then access it repeatedly without a retained reference; reassignment and disposal can release the old bitmap at `442-450` and `4388-4389`. A lease/SafeHandle pattern will reduce use-after-free risk. |
| IMP-007 | P0 | Export correctness | Represent failed, empty, cancelled and successfully exported chapters separately in audio export results. | `AudioExportService.cs:456-460` counts TTS failure or a missing WAV as `skippedEmpty`; `:498-499` and `:559` can produce misleading messages or a successful result with no output. Accurate result semantics will make retries and user feedback reliable. |

## 3. Priority 1 — architecture and design patterns

### 3.1 Composition root and service lifetimes

Split `App.axaml.cs` into focused units such as:

- `CrashReporter` for handlers and crash files.
- `CliArgumentParser` for command-line and initial-file resolution.
- `ServiceConfig` for dependency registration.
- `ApplicationLifecycle` for startup, IPC and shutdown orchestration.

Keep `App` as the Avalonia adapter rather than the owner of every application concern. This follows the single-responsibility principle and makes startup ordering and disposal easier to test.

Define lifetime rules explicitly:

- Repositories, database connections and immutable configuration can be shared.
- Window-bound view models should have window or tab lifetimes rather than unconditional application singletons where practical.
- Engines shared across tabs need a single owner for events, cancellation and disposal.
- `Program` and `App` should not depend on each other through static members; move single-instance coordination behind an injected startup service.

### 3.2 Reduce large-class and layer coupling

Split the existing large classes along the same partial-class pattern already used by `EpubReaderViewModel`:

- `ReaderViewModel`: page rendering, OCR, guided panels, translation, TTS and persistence.
- `MainWindowViewModel`: tabs, session, library import/export and global dialogs.
- `ExplorerViewModel`: navigation, watcher, covers and library integration.
- `EpubReaderView.axaml.cs`: selection coordination, floating panels, rendering and navigation.

Move shared helpers out of UI types:

- Move CJK breakability and other text utilities out of `Controls` into a shared services/utility layer.
- Replace direct view-model references to `ComicCanvasControl` and `EpubReaderView` with injected interfaces or pure functions.
- Extract cross-block selection and floating-panel behavior into dedicated coordinators/helpers.

These changes reduce cyclic dependencies and make unit testing possible without an Avalonia visual tree.

### 3.3 Standardize asynchronous and lifetime patterns

Adopt one set of conventions across the application:

- Every background operation receives a cancellation token and a generation/lifetime guard.
- Every fire-and-forget task has an observed exception path.
- Every native resource has one owner and one release path.
- Every debounce operation captures an immutable snapshot and cancels the previous operation.
- Disposal awaits or safely cancels all tasks that use disposed books, sessions, caches or native engines.

`MainWindowViewModel.FireAndForget`/`ObserveAsync` is a useful starting point, but the same pattern must be applied consistently to reader and EPUB operations.

### 3.4 Strengthen persistence design

- Add explicit foreign keys or transactional cleanup for `SessionTabs`, `ExplorerCovers`, annotations and thumbnails when library entries are removed. `LibraryRepository.cs:280-370` currently leaves some related rows behind.
- Use canonical path columns or appropriate collations for path uniqueness instead of relying only on application-level normalization.
- Add atomic tag creation with `INSERT ... ON CONFLICT DO NOTHING` followed by a select, or handle constraint conflicts and re-read.
- Version JSON settings payloads and generate or test the settings mapping to prevent key drift.
- Make `ThumbnailCacheRepository.ClearAll` vacuum only when rows were actually deleted, matching the conditional behavior in `PurgeOrphansNotInLibrary` (`ThumbnailCacheRepository.cs:75-124`).
- Add the missing non-Windows path indexes identified in `AppDatabase.cs:285-301` where query plans require them.

## 4. Priority 1 — technical improvements

### 4.1 Comic sources and caches

- Extract solid-stream coordination from `SharpCompressComicSource` into a dedicated `SolidStreamManager` with explicit waiter, cancellation and eviction ownership.
- Correct the eviction loop at `SharpCompressComicSource.cs:307-311`: skipping and consuming the current page tuple can destroy the eviction trigger. Add a concurrency test that re-stores an evicted page.
- Preserve duplicate archive entries by key or reject duplicates explicitly. In the non-solid SharpCompress path, both pages can remain in `Pages` while `_entriesByKey.TryAdd` keeps only the first entry (`SharpCompressComicSource.cs:95-114`, `:429-444`).
- Add bounded metadata caches and document their invalidation. `PageCacheManager` size/info caches and EPUB chunk-height caches should have size or generation limits.
- Cache PDF renders or expose a bitmap-oriented API to avoid repeated PDFium rendering and PNG encoding on every request (`PdfComicSource.cs:109-145`).
- Provide a lightweight first-page/cover operation instead of opening and indexing an entire source just to obtain a cover.

### 4.2 EPUB, CSS and Markdown

- Add parser depth and output-size budgets, not only input-byte limits.
- Detect case-insensitive entry-map collisions in `EpubBook.cs:131-137` and choose a deterministic policy; ZIP entry names are case-sensitive.
- Remove or constrain the filename-only chapter fallback at `EpubBook.cs:462-471` so identically named files in different directories cannot redirect links incorrectly.
- Support the CSS features commonly needed for readable books, especially universal selectors, percentage units and more robust nested-rule parsing, or document the supported subset and degrade gracefully.
- Replace flat Markdown inline parsing with a stack-based parser for nested emphasis and complete inline comment handling (`MarkdownBookParser.cs:142-154`, `:518-559`, `:561-642`, `:733-734`).
- Handle non-HTTP URI schemes explicitly instead of treating them as relative internal links (`EpubHtmlParser.cs:1009-1035`).
- Add character-level breaking for overlong words in cover rendering (`EpubCoverRenderer.cs:205-215`).

### 4.3 OCR and translation

- Normalize OCR failures into `OcrRecognitionResult` with a non-null error message. `OnnxOcrService.RecognizeAsync` currently catches only `ObjectDisposedException` at `436-443`, while timeout and ONNX errors can escape from `449-466`.
- Fail fast with a visible diagnostic when an OCR model has no usable charset. The empty-charset path at `OnnxOcrService.cs:621-646` and decoder behavior at `993-997` can otherwise look like an empty page.
- Validate model output ranks before reading logits. `ArgMaxLastPosition` reads `dims[1]` and `dims[2]` without checking `dims.Length` at `OnnxTranslationService.cs:591-595`.
- Validate tokenizer vocabulary IDs against the actual model format. The array branch at `1020-1035` uses sequential indexes and ignores a possible explicit second value; add fixture tests for every supported tokenizer JSON representation.
- If decoder present tensors are borrowed, assert that every decoder step emits the complete expected key set or clone the tensors. The stale-key path involves `OnnxTranslationService.cs:506-515`, `:547`, `:553-555` and `:584`.
- Build a persistent seek index for plain-gzip StarDict dictionaries. The fallback at `StarDictService.cs:500-529` repeatedly decompresses from the beginning and can perform up to 512 MB of discard work per lookup.
- Use invariant culture for deterministic text normalization and add cancellation to long-running panel detection and OCR preprocessing.

### 4.4 UI and rendering

- Clear or generation-tag `_scrollChunkHeights` on chapter changes. It is declared at `EpubReaderView.axaml.cs:720`, written at `815`, `886` and `932`, and cleared only for layout-affecting properties at `278-300`.
- Keep the existing 48 MB LRU bitmap cache in `EpubBlockRenderer.cs:42-45,83-95`; extend the same bounded-cache discipline to size, cell-width and chunk-height caches.
- Replace the degenerate `Math.Clamp(height, 40, 40)` in `MainWindow.axaml.cs:815` with an explicit, tested title-strip calculation. It currently always produces 40 pixels.
- Implement meaningful equality for `WebtoonDrawOperation` or document why scene-graph reuse is intentionally disabled (`WebtoonPageControl.cs:156`).
- Replace deprecated drag/drop APIs and remove warning suppressions where possible.
- Standardize view event subscription and disposal, including timers and code-behind handlers, even where current singleton lifetimes happen to mask leaks.

## 5. Priority 2 — functional and usability improvements

| Area | Proposal | Reason |
|---|---|---|
| Export UX | Add per-item retry and a detailed failed/empty/cancelled breakdown to batch and audio exports. | Current audio failure semantics can hide the actual cause and provide no useful recovery path. |
| Reading progress | Centralize progress calculation so library, explorer and reader views use the same 0–100 semantics. | Existing implementations clamp differently for single-page and single-chapter content. |
| Localization | Standardize named placeholders and add automated key/placeholder parity tests to CI. | Six locale files currently have matching key sets, but indexed and named formatting styles coexist. |
| Localization | Move fallback chapter titles and hardcoded log messages into resources or invariant constants. | Some fallback/logging paths are not localized consistently. |
| Batch export | Preserve case-distinct files on case-sensitive file systems. | Some queue deduplication uses `OrdinalIgnoreCase` unconditionally, which can discard distinct Linux/macOS inputs. |
| Settings | Debounce high-frequency slider and splitter writes as already done for other settings. | Immediate SQLite writes during dragging can amplify I/O and create UI stalls. |
| Explorer | Virtualize or restrict background cover decoding to visible items. | The current background pass can process every file in the active filter. |
| Help/accessibility | Document copy-selection and OCR/TTS shortcuts and add keyboard-focused tests for dialogs and floating panels. | Several capabilities are implemented but discoverability and keyboard behavior need verification. |

## 6. Security and supply-chain hardening

1. Validate every archive path segment for drive/ADS colon usage, trailing dot/space variants and platform-specific invalid names in `PluginDownloadService.ResolveSafeExtractPath` (`697-733`). Preserve the existing rooted-path, `..`, link and containment checks.
2. Make IPC identity checks fail closed when the transport cannot provide the expected user-only guarantee. `SingleInstanceService.cs:185-207` currently returns `true` for several identity-check failure modes and relies on `CurrentUserOnly` for transport protection.
3. Pin dependency versions and add a lock file or central package management. Align `Avalonia.Controls.ItemsRepeater` with the other Avalonia packages, replace the floating Sherpa range, and evaluate a stable SQLite native bundle instead of `3.53.4.1-pre1` (`LupasReader.csproj`).
4. Make required tool embedding fail the build with a clear error when FFmpeg assets are absent instead of silently producing an incomplete package.
5. Audit `AllowUnsafeBlocks` and raw WinRT vtable calls; prefer projected/managed APIs or add platform-specific interop tests.
6. Keep the existing XML hardening, bounded reads, pixel limits, SHA-256 checks and atomic file moves. Add regression tests so these controls are not weakened during refactoring.

## 7. Recommended implementation sequence

1. **Stabilize input handling:** parser depth limits, entry-count budgets, extraction path tests and malicious-book fixtures.
2. **Stabilize ownership:** TTS arbitration, immutable settings snapshots, native bitmap leases and consistent task observation.
3. **Correct user-visible results:** export result semantics, OCR error reporting, duplicate archive entries and link/resource resolution.
4. **Refactor architecture:** composition root, large-class splitting, dependency inversion and lifetime standardization.
5. **Improve performance and usability:** cache budgets, StarDict indexing, PDF reuse, debounced writes and localization/UX improvements.

## 8. Verification plan for the changes

- Unit-test deeply nested EPUB/FB2/Markdown inputs and archives with excessive entry counts.
- Test TTS with two tabs open, closing an inactive tab during playback, and disposing readers during speech events.
- Test concurrent settings mutation during debounce and verify that persisted JSON is a valid snapshot.
- Test native bitmap release during guided OCR and page reassignment under a thread-affinity test harness.
- Test duplicate ZIP/RAR/7z/TAR entry names, case-colliding EPUB entries and duplicate chapter file names.
- Test OCR missing dictionaries, unexpected ONNX output ranks, tokenizer fixtures and StarDict plain-gzip dictionaries.
- Run the existing build plus new parser, cache, repository and UI-lifetime regression tests before each refactoring phase.

## 9. Practices to preserve

Preserve the source abstraction, MVVM foundation, transaction usage, bounded stream reads, image-dimension checks, XML resolver hardening, download hash verification and atomic output patterns. These are strong foundations for the proposed changes.
