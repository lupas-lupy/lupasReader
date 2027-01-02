# LupasReader — Bug Report

| | |
|---|---|
| **Document** | Bug catalog — type and severity |
| **App** | LupasReader (`src/LupasReader`) |
| **Date** | 2027-01-01 |
| **Scope** | `src/LupasReader` only — static analysis, no builds run |
| **Reports** | `-report-tecnico.md` · `-report-mejoras.md` · `-report-resumen.md` |

Legend — confidence of this analysis:
- **✓** verified directly in this run (line numbers checked)
- **◈** survey-verified (found during codebase survey; not re-read in full detail)

Severity rubric:
- **Critical** — crash / data loss / security breach
- **High** — broken feature / wrong output / crash on plausible input
- **Medium** — degraded behaviour / intermittent issue / maintainability risk
- **Low** — cosmetic / hygiene / dead-code

> Evidence of severity is judgement, not a measurement — no runtime execution was performed.

---

## Critical (0)

None found. The most severe items are rated High/Medium in this table.

## High

| # | Finding | Location | Confidence | Impact |
|---|---------|----------|------------|--------|
| H1 | **Unbounded recursion in EPUB HTML parser** — `ExtractBlocks` recurses on every `blockquote`/`li`/`figure` without a depth cap; pathological / hostile EPUB content (deeply nested blocks) can overflow the stack and crash the app | `Services/Epub/EpubHtmlParser.cs:595` `CollectSubtreeAnchors`, `:602` `ExtractBlocks` (recursion at `:694`, `:763`) | ✓ | Crash on plausible untrusted input (EPUB is user-supplied) |
| H2 | **Silent BPE→Unigram fallback in translation** — `LoadSubwordEncoder` catches any non-I/O exception and substitutes the Unigram tokenizer with only an `info` log; a Llama-BPE model with a decode bug produces silently wrong translations | `Services/Translation/OnnxTranslationService.cs:862-878` | ✓ | Silently wrong translation output |
| H3 | **View-layer DI access** — `Views/EpubReaderView.axaml.cs` pulls `ITranslationService` and `LogService` from `(Application.Current as App)?.Services` inside the view (the view should not know about the DI container) | `Views/EpubReaderView.axaml.cs:1812,1820` | ✓ | Layering violation; untestable view; brittle |
| H4 | **`SettingsRepository.SaveAll` manual mirror of ~90 AppSettings properties** — adding a property to `AppSettings` without adding the `(nameof(...), ...)` entry silently breaks persistence with no exception | `Data/SettingsRepository.cs:221-...` (array of `(string Key, object? Val)`) | ✓ | Silent data loss of new settings |

## Medium

| # | Finding | Location | Confidence | Impact |
|---|---------|----------|------------|--------|
| M1 | **`EbookAnnotationRepository` canonical-path read outside a transaction** — inconsistent with the DAT-07 pattern (`tx = Serializable IMMEDIATE`) used elsewhere; TOCTOU window | `Data/EbookAnnotationRepository.cs:78,152,222` | ✓ | Inconsistent writes; rare race |
| M2 | **`OnnxOcrService` `TryRunWithTimeout` dead production code** — blocking `task.Wait(timeout)` path; test-only but ships in the main binary | `Services/Ocr/OnnxOcrService.cs:473-518` | ◈ | Dead weight; confusion |
| M3 | **`HybridOcrService._activeEngine` plain string** — no sync; read/written across UI and inference threads | `Services/Ocr/HybridOcrService.cs:17-24` | ✓ | Benign race; engine flips |
| M4 | **TTS blocking waits in pipelines** — `RunSpeakPipeline` uses blocking `Wait`/`.GetAwaiter().GetResult()` inside `Task.Run`; cancellation unreliable | `Services/Epub/SherpaTtsService.cs:466,524,547,557,558,588` | ◈ | Stuck/aborted synthesis; flaky UX |
| M5 | **`WindowsTtsService.InvokeOnWorker` 3 s timeout with un-rolled-back side effects** — on timeout, the caller gets a fallback but the worker may still perform side effects | `Services/Epub/TtsService.cs` (InvokeOnWorker) | ◈ | Inconsistent state after timeout |
| M6 | **`HybridOcrService` constructed with defaults** instead of DI — `OcrServiceFactory.Create` wires `.Create(log)` then the container calls `new HybridOcrService(logService: log)` | `Services/Ocr/IOcrService.cs:35`, `Services/Ocr/HybridOcrService.cs:24-25` | ◈ | Wrong pattern; possible inconsistency |
| M7 | **`LibraryView.axaml.cs` and `BatchExportViewModel` construct services with `new`** instead of DI-injected singletons | `Views/LibraryView.axaml.cs:205,251`, `ViewModels/BatchExportViewModel.cs:108-109` | ◈ | Double-instantiation, double-disposal hazards |
| M8 | **`SharpCompressComicSource.ExtractEvictedSolidPageAsync` re-opens the archive per evicted page** — O(n) scan per eviction; two concurrent evictions of the same page race | `Services/Sources/SharpCompressComicSource.cs:324-...` | ◈ | Performance / correctness |
| M9 | **`PdfComicSource` re-renders every page per call** — no page-byte cache; `GetPageBytesAsync` renders with no memoization | `Services/Sources/PdfComicSource.cs:...` | ◈ | Performance |
| M10 | **`PageCacheManager` oldest-first (not LRU) eviction** | `Services/PageCacheManager.cs` | ◈ | Wrong eviction priority |
| M11 | **No schema-version guard** — ad-hoc string-based idempotent migrations; no `PRAGMA user_version`; app cannot detect its own schema version | `Data/AppDatabase.cs:119-268` | ◈ | Silent unknown-schema states |
| M12 | **Detail metadata card doesn't fall back to Title** — `ComicMetadata.FormatSubtitle` never falls back from missing subtitle → title | `Models/ComicMetadata.cs` | ◈ | Thin UI |
| M13 | **`WindowsOcrService` swallows `RoInitialize` failures** — `[ThreadStatic] t_roInitialized` left false; OCR then fails silently on the same apartment | `Services/Ocr/WindowsOcrService.cs:823-835` | ✓ | Silent OCR failure |
| M14 | **Export-options XAML duplicated** — same export-options section copied verbatim across `ExportDialog.axaml`, `BatchExportDialog.axaml` and `SettingsDrawerView.axaml` (3+ copies) | `Views/ExportDialog.axaml`, `Views/BatchExportDialog.axaml`, `Views/SettingsDrawerView.axaml` | ◈ | Drift; missed renames |
| M15 | **Settings drawer strings hardcode catalog names in XAML** — `"FreeDict EN↔ES"`, `"WikDict EN↔ES"`, `"PP-OCRv5 (HF)"`, `"RapidOCR (HF)"` inline in XAML instead of data-driven | `Views/SettingsDrawerView.axaml:945-963,1151-1153` | ◈ | Copy drift |
| M16 | **Orphan-thumbnail purge fires at startup before `MainWindow` is shown** — `Task.Run(...)` started in `OnFrameworkInitializationCompleted` before the UI is ready | `App.axaml.cs:56-58` | ✓ | Startup-time work on a cold path |

## Low

| # | Finding | Location | Confidence | Impact |
|---|---------|----------|------------|--------|
| L1 | **`EscapeLikePattern` dead helper** in `ExplorerRepository` — kept after DAT-04 replaced `LIKE` with exclusive upper-bound range | `Data/ExplorerRepository.cs:30` | ◈ | Dead code |
| L2 | **`ComicCanvasControl.MathHelpers` unused** — dead class (`Hypot`) | `Controls/ComicCanvasControl.cs:876-879` | ◈ | Dead code |
| L3 | **`WindowsOcrService` trailing blank lines** — 50+ trailing blank lines at end of file | `Services/Ocr/WindowsOcrService.cs:848-862` | ✓ | Noise |
| L4 | **`SharedBitmap.Release()` unbounded CAS loop** — can spin under heavy contention | `Models/SharedBitmap.cs:67-83` | ✓ | Minor thrash |
| L5 | **`HybridOcrService` setter accepts non-ONNX for `ActiveEngine`** — silent coercion | `Services/Ocr/HybridOcrService.cs:33-37` | ✓ | Low confusion |
| L6 | **Unlocalized hardcoded strings in HelpDialog** — brand name `"LupasReader"`, URL `https://reader.lupasfreeware.org/` — plus `Process.Start` with swallowed catch | `Views/HelpDialog.axaml:137,141`, `Views/HelpDialog.axaml.cs:18` | ◈ | Inconsistency |
| L7 | **`EpubComicSource.GetPageBytesAsync` wraps `_book` in `Task.Run`** — unnecessary allocation-heavy path for in-memory sources | `Services/Sources/EpubComicSource.cs:...` | ◈ | GC pressure |
| L8 | **`NaturalSortComparer` non-standard semantics** — punctuation ranks below digits ("A1" < "1A"); leading-zero tokens diverge from pure numeric comparison | `Services/Sources/NaturalSortComparer.cs:...` | ◈ | Wrong sort in exotic filenames |
| L9 | **`EpubHtmlParser` uses `DtdProcessing.Ignore`** — lenient ET expansion (only `MaxCharactersFromEntities=1024` for entity expansion); no document-size cap on the input string itself | `Services/Epub/EpubHtmlParser.cs:...` | ✓ | Acceptable risk; note |
| L10 | **`TranslationModelDiscovery` `IsDefault` clause effectively dead** for the Nllb fallback | `Services/Translation/TranslationModelDiscovery.cs:29-32` | ◈ | Code hygiene |
| L11 | **`TranslationModelCatalog.IsInstalled` O(n) per call, not cached** — called from UI | `Services/Translation/TranslationModelCatalog.cs:138-187` | ◈ | Minor perf |
| L12 | **`OcrModelDiscovery` `activeFolder` set in two semantics** (any-root vs det/rec root) | `Services/Ocr/OcrModelDiscovery.cs:76,112,129` | ◈ | Subtle behavior |
| L13 | **`TranslationModelDiscovery` `ComputeEnglishBridges` — `seenIds` skips descriptors across roots** | `Services/Translation/TranslationModelDiscovery.cs` | ◈ | Low confusion |
| L14 | **`LogService.WriteEntryToDisk` swallow-all catch** — never fails this path | `Services/LogService.cs:244-248` | ◈ | Discrepancy |
| L15 | **`MainWindow.axaml.cs` hardcoded suggestion filename `"lupasreader-library"`** — magic string | `Views/MainWindow.axaml.cs:554` | ◈ | Hygiene |
| L16 | **Settings drawer reset buttons hardcode default values in XAML** — `ToolTip.Tip="100"`, `"0.00"`, `"6500 K"`, `"_export"` | `Views/SettingsDrawerView.axaml:353,224,225,248,266,278` | ◈ | Drift |
| L17 | **`SettingsRepository` silent skip on unknown shortcuts** — `Enum.TryParse` ignored on load, no log | `Data/ShortcutRepository.cs:30-34` | ◈ | Silent bug masked |
| L18 | **`TranslationModelCatalog` / `OcrModelCatalog` / `PiperVoiceCatalog` are duplicated across apps and bat scripts** — single-source drift (app + bat + installer) | `Services/Translation/TranslationModelCatalog.cs`, `Services/Ocr/OcrModelCatalog.cs`, `Services/Epub/PiperVoiceCatalog.cs` | ◈ | Pin drift |
| L19 | **String-typed command parameters** — `"FitWidth"`, `"Webtoon"`, `"Rate"`, `"Volume"`, `"Pitch"` | `Views/*.axaml`, `ViewModels/*` | ◈ | Rename risk |
| L20 | **Hardcoded brand name/URL in `LibraryView.axaml:40` and constant duplicated in help** — localization mismatch | `Views/LibraryView.axaml:40` | ◈ | Cosmetic |

## Observation — intentionally correct

These were examined and judged **not** bugs (for completeness):

- `ComicInfoParser`: `DtdProcessing.Prohibit` + `MaxCharactersInDocument = 1 MB` — bulletproof.
- `PluginDownloadService`: HTTPS-only + sha-256 + SEC-04/05 path-traversal protection.
- `CompositeTtsService`: routes by `sherpa:` prefix; correct.
- `SharpCompressComicSource` solid reader: proper waiter-TCS pattern; disposal race admitted in code.
- `LogService` bounded channel with DropOldest + stale-sequence flush fix.
- `AppSettings` clamps/invariant culture reads in `SettingsRepository.TryGet*` (DAT-08).
- `EpubBlockRenderer` 48 MB LRU with LinkedList ordering; `_imageBitmapCache` disposes properly.
- `OnnxSessionPool` ref-counted release pattern; `DetachAllLocked` correctly releases holders.

## Findings sorted by module

| Module | Critical | High | Medium | Low |
|---|---|---|---|---|
| ViewModels | 0 | 1 (H3) | 1 (M7) | 1 |
| Views | 0 | 1 (H3) | 3 (M13, M14, M15) | 3 |
| Controls | 0 | 0 | 0 | 2 |
| Services | 0 | 0 | 4 (M1, M5, M6, M8) | 8 |
| OCR | 0 | 0 | 2 (M2, M3, M13) | 2 |
| Translation | 0 | 1 (H2) | 0 | 4 |
| EPUB | 0 | 1 (H1) | 2 (M1) | 2 |
| Data | 0 | 1 (H4) | 4 (M11) | 3 |

---

## Known non-findings / out of scope

- No build, test run or runtime profile was performed. Severity is judgement from static reading.
- No security audit was performed beyond the (already well-defended) SEC-04/05/06/07 category comments visible in code.
- No runtime measurements (memory, CPU, startup time) were made — the report is structural.
- Existing `reports_ia_local/` reports from other tools were **not** read or reused.
