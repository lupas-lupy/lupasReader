# LupasReader — Improvements Report

| | |
|---|---|
| **Document** | Design/architecture/functional improvement proposals |
| **App** | LupasReader (`src/LupasReader`) |
| **Date** | 2027-01-01 |
| **Scope** | `src/LupasReader` only — static analysis, no builds run |
| **Reports** | `-report-tecnico.md` · `-report-bugs.md` · `-report-resumen.md` |

Each proposal is tagged **Priority** (P1 = do first, P2 = medium, P3 = backlog), with a rationale
and expected impact. "Effort" is a coarse estimate (S = days, M = weeks, L = months).

---

## A. Architecture & design patterns

### A1. Split the mega view models (P1, M)
**Problem.** `ReaderViewModel` (3,910 lines) is the biggest file in the project and owns OCR, TTS,
translation, guided view, effects, thumbnails, webtoon state, chapters, bookmarks and settings
debounce queues. `ExplorerViewModel` (2,866) similarly combines file manager logic, watcher,
debounced cover loading and 5 nested view models. `LibraryViewModel` (2,356) combines
collections/tags/covers and 3 nested view models in one file.
**Proposal.** Follow the pattern already used by `EpubReaderViewModel` (split across 5
`.cs` files: base + `.Annotations` + `.Options` + `.Search` + `.Tts`): extract focused services
for the big concerns — e.g. `ReaderOcrController`, `ReaderTtsController`, `ReaderTranslationController`,
`GuidedViewController`, `EffectsController` — with `ReaderViewModel` as a thin façade. Extract
helper nested VM types to dedicated files.
**Impact.** Reviewability, testability, and reduced accidental regressions.

### A2. View-layer DI → presentation services (P1, S)
**Problem.** `Views/EpubReaderView.axaml.cs:1812` and `:1820` access
`(Application.Current as App)?.Services?.GetService<ITranslationService>()` directly from the view.
`Views/LibraryView.axaml.cs:205,251` also construct services with `new`.
**Proposal.** Inject services into views via constructor/`DataContext`, or expose a narrow
`ITranslationService` façade on the owning view-model. Ban `new` and DI access inside views.
**Impact.** Proper layering; views become testable against fakes.

### A3. DI lifetime and graph hygiene (P2, M)
**Problem.** Singleton-only registration; `LibraryViewModel`, `ExplorerViewModel`,
`SettingsViewModel`, `HelpDialogViewModel`, `ExportDialogViewModel`, `BatchExportViewModel` are all
created eagerly at startup; `AppSettings` is materialized at DI time.
**Proposal.** Lazy-materialize top-level VMs (`GetRequiredService<LibraryViewModel>()` only when the
tab is opened, or a `Lazy<TService>` wrapper), and defer `AppSettings` load to first use.
**Impact.** Faster startup, less memory, fewer singletons holding windows alive.

### A4. Static/Singleton mix → uniform injection (P2, S)
**Problem.** `ComicSourceFactory` (and `PlatformService`) are static, while everything else is
singleton-registered. `ComicSourceFactory.Open` is called directly by the app and tests.
**Proposal.** Introduce `IComicSourceFactory` (or a `IComicSourceRegistry`) injected into callers;
keep the static helpers as thin wrappers for tests.
**Impact.** Replaceable/testable sources; uniform wiring.

### A5. Duplicated export pipelines (P2, S)
**Problem.** `CbzExportService`/`EpubExportService`/`PdfExportService` each duplicate ~95 lines of
option-merging, concurrency, tmp-file + atomic move, and error handling.
**Proposal.** Extract a shared `ExportPipeline` helper (`ImageProcessingService.ProcessForExport`
already exists; wrap it into a single `RunExportAsync(options)`).
**Impact.** Fewer drift bugs; one place to fix security/correctness issues.

### A6. Export-options XAML duplication (P2, S)
**Problem.** The export-options section is copied verbatim across `ExportDialog.axaml`,
`BatchExportDialog.axaml` and `SettingsDrawerView.axaml` (format/quality/scale/threads
comboboxes, `Loc[export.*]` keys).
**Proposal.** Extract a reusable `<uc:ExportOptionsPanel>` UserControl; keep the three call sites.
**Impact.** Single change point; fewer missed renames.

### A7. Dialog-like UI → real modal windows (P3, M)
**Problem.** Settings/Help/Export/BatchExport/ComicEffectsPanel are `IsVisible` UserControls
stacked inside `MainWindow` (no focus trapping, no real modality, duplicated `PropertyChanged`-based
focus management, FindByName routing).
**Proposal.** Use Avalonia modal dialogs (`Window.ShowDialog`) or a consistent overlay-dialog
`Control` with proper `IsModal()` semantics and `CanBeFocused` management.
**Impact.** Keyboard/focus correctness; accessibility.

### A8. `AppSettings` god object → typed settings groups (P2, M)
**Problem.** `AppSettings` is a flat ~90-property bag; adding a property requires a manual
`(nameof(...), ...)` entry in `SettingsRepository.SaveAll` — a documented drift risk.
**Proposal.** Split into nested groups (`ComicSettings`, `EbookSettings`, `TtsSettings`,
`ExplorerSettings`, …) or keep a flat bag but generate the persistence mapping
(e.g. `IReadOnlyDictionary<string, Func<AppSettings, object?>>`), with a startup test asserting
both directions parity.
**Impact.** Eliminates silently-unpersisted settings.

### A9. Settings store key hygiene (P3, S)
**Problem.** `SettingsRepository` uses a manual `(key, value)` array and string-typed keys;
`DefaultViewModeKey` constant exists because `ViewMode` clashes with the enum.
**Proposal.** A `SettingsKey` static class + central typed accessors; add a test asserting
`nameof(AppSettings.X)` coverage for every property.
**Impact.** Drift detection; refactor safety.

### A10. Shared `SharedBitmap` wrapper → owned lifecycle (P3, M)
**Problem.** `SharedBitmap` is hand-rolled; acquire/release is by hand at ~10 call sites, and the
caller must remember to release.
**Proposal.** Wrap in `IDisposable`/RAII (e.g. `SharedBitmapLease : IDisposable`); enforce release via
`using` and compile-time checks where possible; eliminate entirely by using Avalonia's
`SharedBitmap`-equivalent or Skia handles with explicit ownership.
**Impact.** Fewer leaks and fewer "who owns this" questions.

---

## B. Technical & robustness

### B1. `EpubHtmlParser` unbounded recursion (P1, S)
**Problem.** Recursive `ExtractBlocks`/`CollectSubtreeAnchors`/`ExtractFootnoteText` with no depth
cap — pathological or hostile nesting (e.g. 10k `<blockquote>`) can overflow the stack.
**Proposal.** Add a depth/budget parameter (e.g. `maxDepth = 200`); fail gracefully past it.
**Impact.** Crash prevention; robustness on untrusted EPUB content.

### B2. No schema-version guard (P2, S)
**Problem.** Migrations are ad-hoc string-based idempotent DDL; there is no `PRAGMA user_version`
check, so the app cannot detect its own schema version.
**Proposal.** Add `user_version` guard + explicit migration registry.
**Impact.** Defensive startup; faster troubleshooting.

### B3. `OnnxTranslationService` silent BPE→Unigram fallback (P1, S)
**Problem.** `LoadSubwordEncoder` catches any non-IO exception and substitutes the Unigram tokenizer
with no user-visible signal (`log.Info(...)` only). Wrong-tokenizer models produce plausible but
wrong translations silently.
**Proposal.** Fail loudly for Llama-BPE-only models (throw or `log.Warn` + reject); only fall back
when the file is actually a Unigram `.spm`.
**Impact.** Correctness of translations; honest user feedback.

### B4. `HybridOcrService._activeEngine` races (P3, S)
**Problem.** `ActiveEngine` is a plain `string` field, read/written on UI and inference threads.
**Proposal.** Make it `volatile`/lock-protected; make the getter snapshot-consistent.
**Impact.** Benign but avoids engine thrash.

### B5. Blocking waits in TTS pipelines (P2, S)
**Problem.** `SherpaTtsService.RunSpeakPipeline` does blocking `Task.Run`-unsafe waits
(`_pipelineGate.Wait`, `localChannel.Writer.WriteAsync(...).AsTask().GetAwaiter().GetResult()`,
`producer.Wait`) — works but makes cancellation unreliable. `WindowsTtsService.InvokeOnWorker`
has a 3 s timeout whose side effects are not rolled back.
**Proposal.** Convert pipelines to fully async/await + `CancellationToken`; document timeout
behavior; rollover Windows TtsService to a `Task.Run`-compatible `TaskCompletionSource`.
**Impact.** Reliable cancellation; less risk of stuck threads.

### B6. Idempotency & transactions inconsistency (P2, S)
**Problem.** `EbookAnnotationRepository` resolves canonical paths without a surrounding transaction
(lines 78/152/222), while `LibraryRepository` uses immediate transactions (DAT-07 pattern);
`ExplorerRepository.DeleteCoversInFolder` uses exclusive upper-bound range (good) but
`EscapeLikePattern` is dead.
**Proposal.** Wrap read-then-write in `Serializable IMMEDIATE` transactions everywhere; remove dead code.
**Impact.** Consistency; fewer TOCTOU windows.

### B7. `SharedBitmap.Release()` CAS loop (P3, S)
**Problem.** `Release()` retries in an unbounded CAS loop; `TryAddRef`/`Release` loops can spin under
heavy contention.
**Proposal.** Use `Interlocked.Decrement`/`CompareExchange` with a bounded retry or a
`WaitManagedLock`.
**Impact.** Minor; correct under contention.

### B8. File-open and OS-call error handling (P2, S)
**Problem.** `LogService.WriteEntryToDisk`, `HelpDialog.axaml.cs`, and `MainWindow.axaml.cs` use
`try { … } catch { }` — failures are silent. `WindowsOcrService` swallows RoInitialize failures.
**Proposal.** Log swallowed exceptions at debug/warn level; add a guarded fallback.
**Impact.** Diagnosability.

### B9. Schema-inconsistent strings (P3, S)
**Problem.** Several string-typed keys and enum-like strings are used inline
(`"FitWidth"`, `"Webtoon"`, `"png"/"jpg"/"webp"`, `"percent"/"maxWidth"/"maxHeight"`).
**Proposal.** Centralize as `static class` constants (`ExportFormats.Webp` etc.).
**Impact.** Rename safety.

---

## C. Performance

### C1. Thumbnail and cover caches (P1, S)
**Problem.** Thumbnails are decoded on demand with `Directory.Exists` per entry in library refresh
(documented DAT-06/PERF-01). `PageCacheManager` uses oldest-first eviction (not LRU) and its
`StartPrecache` window is 250 ms.
**Proposal.** Keep the SQLite cache; ensure eviction is LRU with a `LinkedList` ordering (like the
`EpubBlockRenderer` image cache, which is already correct); cap the precache window; index the
library refresh path.
**Impact.** Opening large comics faster; smoother scrub.

### C2. PDF export per-page rendering (P2, S)
**Problem.** `PdfComicSource.GetPageBytesAsync` re-renders each PDF page per call — no cache.
**Proposal.** Page-bytes LRU for PDF sources.
**Impact.** Smoother PDF reads; less disk pressure.

### C3. SharpCompress solid-stream re-open per evicted page (P2, S)
**Problem.** `ExtractEvictedSolidPageAsync` re-opens the archive and scans for the target entry —
O(n) per evicted page.
**Proposal.** Cache the solid-page bytes by `PageIndex`; or defer eviction until a page is needed,
keeping the archive handle open for the session.
**Impact.** Smoother long-form reads (CBR/CB7).

### C4. EpubComicSource allocation-heavy Task.Run (P3, S)
**Problem.** `EpubComicSource.GetPageBytesAsync` wraps the book read in `Task.Run` — allocation-heavy
and unnecessary when the book is already in memory.
**Proposal.** Synchronous path for in-memory sources; `Task.Run` only for genuinely streaming sources.
**Impact.** Lower GC pressure.

### C5. Thumbnail-cache eviction (P3, S)
**Problem.** `ThumbnailCacheRepository` purges orphans at startup, but does not prune pages that were
never requested; large libraries accrue unused bytes.
**Proposal.** Add a TTL/max-age sweep (e.g. delete thumbnails older than 90 days for entries not
opened recently).
**Impact.** Smaller DB.

---

## D. Functional improvements

### D1. Accessibility (P2, M)
**Problem.** Dialogs are `IsVisible` overlays with focus-routing hacks; missing keyboard navigation
for dialogs; no screen-reader annotations; no `AutomationProperties`.
**Proposal.** Modal windows; keyboard-first navigation; automation metadata (`AutomationProperties.Name`,
`HotkeyProperties`) for key controls.
**Impact.** Inclusion; Windows UX.

### D2. Multi-tab UX polish (P2, S)
**Problem.** `MainWindowViewModel` holds `ObservableCollection<TabViewModel>` with heavy tab-lifecycle
 logic; tab reordering and tab close are not user-editable in the UI.
**Proposal.** Drag-to-reorder tabs; close-all/close-other commands; tab context menus.
**Impact.** Daily-driver feel.

### D3. Comic/eBook export notifications (P3, S)
**Problem.** Exports run in the background; user must poll a status area.
**Proposal.** Toast/snackbar on completion; errors surfaced through `LogService` + toast, not silent
catch-blocks.
**Impact.** Transparency.

### D4. Search-by-content in the eBook reader (P2, M)
**Problem.** `EpubReaderViewModel.Search` exists but is not wired to the whole-book index;
highlights/bookmarks are not searchable.
**Proposal.** Whole-book text index (like the current `SearchViewModel`) with incremental rebuild
when the book changes.
**Impact.** Fast finding of text across the book.

### D5. Orphan thumbnail cleanup on shape change (P3, S)
**Problem.** Thumbnail purge only runs at startup; large libraries keep stale rows.
**Proposal.** Trigger purge after the first 1–2 sessions or when the DB exceeds a size threshold.
**Impact.** Smaller DB.

### D6. ComicInfo.xml parsing to details view (P3, S)
**Problem.** `IComicSource.Metadata` is parsed eagerly, but `ComicMetadata.FormatSubtitle` does not
fall back to Title — the details card is thin.
**Proposal.** Enrich the metadata card with more of the `ComicInfo.xml` fields (publisher, series,
reading time, language).
**Impact.** Richer metadata UX.

---

## E. UX & polish

### E1. Replace string-typed command parameters (P3, S)
**Problem.** `CommandParameter="FitWidth"`/`"Webtoon"`/`"Rate"`/`"Volume"`/`"Pitch"` are raw strings.
**Proposal.** Enums or typed `ICommand` parameter types.
**Impact.** Refactor safety, compile-time checking.

### E2. Remove dead code (P3, S)
**Problem.** `ExplorerRepository.EscapeLikePattern` (dead), `ComicCanvasControl.MathHelpers` (unused),
`OnnxOcrService.TryRunWithTimeout` (test-only), 50+ trailing blank lines in `WindowsOcrService.cs`,
`ComicCanvasControl.DrawBitmapWithSampling` redundancy, `HybridOcrService` unreachable branch.
**Proposal.** Delete or refactor to production use; add `CAExplicitInit`/`.gitignore` hygiene.
**Impact.** Lower cognitive load.

### E3. Consistent binding patterns (P2, S)
**Problem.** Some roots use `x:DataType`, others untyped `x:Object` DataTemplates with nested
`DataType` dispatch — losing compile-time safety on the most complex views.
**Proposal.** Adopt `x:DataType` for Library/Explorer roots; drop untyped dispatches.
**Impact.** Compiler-checked bindings.

### E4. Hardcoded strings (P2, S)
**Problem.** `"LupasReader"`, project URL, brand names, and catalog strings are hardcoded in XAML;
help dialog and URLs are un-localized.
**Proposal.** Move brand strings to the localization catalog; keep project URL in a constants class.
**Impact.** Consistency; localization completeness.

### E5. Spacing/typography tokens (P3, S)
**Problem.** `AppStyles.axaml` defines 42 global class styles with hardcoded hex and magic pixel
values (`CornerRadius="7"`, `FontSize="13.5"`).
**Proposal.** Add semantic tokens (spacing scale, typography scale, radius scale) as
`ResourceDictionary` entries.
**Impact.** Visual consistency; easier theming.

### E6. `AppStyles` global coupling (P3, S)
**Problem.** `tb-icon`/`primary-btn`/`tab-pill`/`kbd-badge` are used across ~8 views — global style
classes coupled across unrelated views.
**Proposal.** Scope styles to view/cluster; rename to view-specific classes.
**Impact.** Reduced cross-view surprises.

---

## F. Security & privacy

### F1. `PluginDownloadService` catalog drift check (P2, S)
**Problem.** Catalog entries pin sha-256, but the catalog is duplicated across the app
(`TranslationModelCatalog`/`OcrModelCatalog`/`PiperVoiceCatalog`) and the deployment scripts —
the download layer and the installer can diverge.
**Proposal.** One single catalog file included by the app; verify against the bat scripts in CI.
**Impact.** Consistent pins; fewer "wrong file" incidents.

### F2. File association / registry (P3, S)
**Problem.** `FileAssociationService` writes HKCU — by design — but has no confirmation dialog for
the user-visible file association change.
**Proposal.** Add an explicit confirmation flow.
**Impact.** Transparency.

### F3. FFmpeg download path (P2, S)
**Problem.** `AudioExportService` downloads a pinned ffmpeg zip (sha-256) from the internet and
extracts — no user-visible confirm dialog.
**Proposal.** Show a consent/progress dialog before the first download.
**Impact.** User trust; clarity about network use.

---

## G. Summary priority table

| # | Category | Proposal | Priority |
|---|---|---|---|
| A1 | Pattern | Split mega view models | P1 |
| A2 | Pattern | Remove view-layer DI | P1 |
| A3 | Pattern | Lazy VM materialization | P2 |
| A4 | Pattern | `IComicSourceFactory` | P2 |
| A5 | Architecture | Shared ExportPipeline | P2 |
| A6 | XAML | ExportOptionsPanel control | P2 |
| A7 | UX | Modal dialogs | P3 |
| A8 | Architecture | Settings groups | P2 |
| A9 | Architecture | Settings key class | P3 |
| A10 | Robustness | SharedBitmap RAII | P3 |
| B1 | Robustness | EpubHtmlParser depth cap | P1 |
| B2 | Robustness | Schema-version guard | P2 |
| B3 | Correctness | Translation fallback | P1 |
| B4 | Robustness | volatile ActiveEngine | P3 |
| B5 | Robustness | Async TTS pipelines | P2 |
| B6 | Correctness | Transaction consistency | P2 |
| B7 | Robustness | SharedBitmap CAS loop | P3 |
| B8 | Robustness | Log swallowed exceptions | P2 |
| B9 | Maintainability | Centralised string constants | P3 |
| C1 | Performance | LRU + indexed refresh | P1 |
| C2 | Performance | PDF page cache | P2 |
| C3 | Performance | Solid-stream cache | P2 |
| C4 | Performance | EpubComicSource sync path | P3 |
| C5 | Performance | Thumbnail TTL sweep | P3 |
| D1 | UX | Accessibility | P2 |
| D2 | Functional | Tab reordering | P2 |
| D3 | UX | Export toasts | P3 |
| D4 | Functional | Whole-book search | P2 |
| D5 | UX | Startup purge | P3 |
| D6 | Functional | Metadata card enrichment | P3 |
| E1 | UX | Typed commands | P3 |
| E2 | UX | Dead code | P3 |
| E3 | UX | x:DataType consistency | P2 |
| E4 | UX | Localized brand strings | P2 |
| E5 | UX | Style tokens | P3 |
| E6 | UX | Scoped styles | P3 |
| F1 | Security | Single catalog | P2 |
| F2 | Security | File association dialog | P3 |
| F3 | Security | FFmpeg download consent | P2 |
