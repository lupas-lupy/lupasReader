# LupasReader — Improvement Report

> **Model:** swift.qwen4.nvfp4 · **Date:** 2027-01-01
> **Scope:** exclusively `src/LupasReader`. Companion documents: `…-report-tecnico.md`, `…-report-bugs.md`, `…-report-resumen.md`.

---

## 1. Method and format

- 86 improvement proposals (IMP-001 … IMP-086) consolidated from the 10 subsystem audits (each read line-by-line to EOF) plus the coordinating auditor's cross-cutting scans.
- Every entry cites **current state with `file:line` evidence**, a concrete proposal, benefit, and risk/cost. Entries that prevent or generalize a cataloged defect cross-reference its `BUG-###` ID.
- Effort labels come from each audit's own risk/cost assessment (trivial / low / medium / high).
- Improvement ≠ bug fix: entries with BUG cross-references fix a cataloged defect but are framed at the pattern level so the whole class disappears, not just the instance.

## 2. Index

| Theme | Entries |
|---|---|
| **A. Structural decomposition** (god classes, code-behind, duplicated logic) | IMP-001 … IMP-005 |
| **B. Patterns & helpers** (shared abstractions, discipline, data-layer hygiene) | IMP-006 … IMP-020 |
| **C. Sources, rendering & caching** | IMP-021 … IMP-033 |
| **D. Concurrency, cancellation & disposal** | IMP-034 … IMP-041 |
| **E. Downloads & ML engine hygiene** | IMP-042 … IMP-050 |
| **F. UI-thread hygiene & performance** | IMP-051 … IMP-058 |
| **G. Observability, error surfacing & UX** | IMP-059 … IMP-074 |
| **H. Misc hardening** | IMP-075 … IMP-086 |

---

## A. Structural decomposition

### IMP-001 — Decompose `ReaderViewModel` into 12 focused collaborators · *architecture · high*
- **Current:** 4,403-line god class (~95 observable properties, 11 CTS fields, 4 locks) spanning rendering, navigation, view-mode persistence, effects, thumbnails, webtoon, guided view, OCR/TTS/translation, bookmarks, persistence, HUD (`ReaderViewModel.cs:362-4403`).
- **Proposal:** apply the decomposition map below; extract leaf clusters first (thumbnails, bookmarks, HUD, persistence); lean on the existing internal static test hooks (`PostLoadedBitmapForTest`, `OcrSettingsSaveDebounceMs`, `PanelCacheCount`).
- **Benefit:** testability, safer concurrency reasoning (fewer shared flags), smaller merge surface. · **Risk:** large refactor; mitigate with incremental extractions.

| Future class | Source lines (`ReaderViewModel.cs`) |
|---|---|
| `ComicPageRenderer` (single/double/panoramic/spread, image info, cover) | 1062–1384 |
| `ReaderNavigation` (GoTo/First/Last/Next/Prev/double-step/chapter lookup) | 1386–1572, 2071–2107 |
| `ViewModeController` (fit/zoom/view-mode/rotation + cross-mode persistence) | 1574–1676, 1846–1872, 2001–2054 |
| `EffectsCoordinator` | 696–704, 1262–1279, 1874–1998, 2109–2144 |
| `ThumbnailPanel` (+ `ThumbnailItemViewModel`) | 21–188, 807–947 |
| `WebtoonController` (VM side) | 949–1021, 216–217 |
| `GuidedViewCoordinator` (panel detection/cache/nav/toggle) | 543–583, 2576–2862 |
| `GuidedTtsPlayer` (queue + SpeakCompleted chain) | 3069–3082, 3084–3208, 3330–3374, 4137–4200 |
| `ComicOcrTranslation` (execution, settings, geometry) | 2146–2513, 2864–2996, 2998–3328, 3376–3593, 3595–3704, 3706–4200 (minus TTS player parts) |
| `SessionPersistence` (progress/settings debounce, AddToLibrary) | 4252–4353 |
| `HudService` | 1036–1060 |
| `BookmarksController` | 1757–1844 |

### IMP-002 — Decompose `EpubReaderView.axaml.cs` · *architecture · low*
- **Current:** 2,775 lines mixing rendering, selection coordination, TTS tracking, floating panels, menus, export — eight responsibilities: VM attach/events (226–374); block rendering + scroll-chunk virtualization (580–935); cross-block selection coordinator (~20 `_crossSel*` fields, 1134–1600); toolbar positioning + context menus (1648–1802, 2532–2658); TTS progress render + auto-scroll (470–540); floating-panel drag (110–142, 2175–2210, 2425–2469, 2679–2760); fullscreen bar auto-hide (1896–1967); feature handlers (2010–2530). ~25 `Dispatcher.UIThread.Post` sites; `RenderBlocks` invoked both synchronously and via posts with ad-hoc re-entrancy guards (`_scrollWindowUpdating`, `_contentUpdatePending`).
- **Proposal:** split into partial-class files (`…Rendering.cs`, `…Selection.cs`, `…FloatingPanels.cs`, `…Tts.cs`) and extract `ScrollWindowController`/`SelectionCoordinator` classes.
- **Benefit:** major maintainability win; enables unit-testing `ComputeScrollChunksToRender`-style math in isolation (already `internal static`). · **Risk:** low — mechanical; existing tests reference some internals.

### IMP-003 — Decompose `MainWindow.OnKeyDown` + dedupe shortcut capture · *architecture · medium*
- **Current:** ~345-line `OnKeyDown` with deeply nested modal/shortcut branching (`Views/MainWindow.axaml.cs:828-1573`); shortcut capture duplicated between the Tunnel handler (`:165-188`) and the top of `OnKeyDown` (`:834-846`).
- **Proposal:** decompose into per-scope handlers (`TryHandleModalKeys`, `TryHandleReaderShortcuts`, `TryHandleGlobalShortcuts`) returning `bool handled`; keep capture/conflict handling solely in the Tunnel handler (it already sets `e.Handled` and `OnKeyDown` returns early on it).
- **Benefit:** testability, readability, fewer priority-ordering mistakes. · **Risk:** medium — must preserve the exact priority chain; a `DispatchKeyDownForTest` hook exists at `:792` to lean on.

### IMP-004 — Reuse `FloatingPanelDragHelper` for the batch-progress panel · *patterns · low*
- **Current:** `Views/MainWindow.axaml.cs:1575-1662` hand-rolls batch-progress drag + resize + clamp, while `Views/Helpers/FloatingPanelDragHelper.cs` already implements the same behavior (used 4× in `EpubReaderView.axaml.cs:110-134`).
- **Proposal:** reuse the helper for `BatchProgressPanel`.
- **Benefit:** removes ~90 lines of duplicated pointer logic; single source of clamping/placement behavior. · **Risk:** low — verify the panel's min-size/default-placement mapping.

### IMP-005 — Decompose `ReaderView.axaml.cs` · *architecture · medium*
- **Current:** 1,916 lines mixing six concerns (webtoon scroll, progress scrub, OCR capture, panel drag/resize, bar auto-hide, context-menu export); the drag/resize pattern (`ClampPanelTransform` + capture + capture-lost) is repeated 4× (`ReaderView.axaml.cs:1408-1446, 1544-1633, 1676-1763, 823-855`).
- **Proposal:** extract `WebtoonScrollController`, `ProgressScrubController`, and a reusable `DragResizeBehavior`/attached property; move export/copy to a small command service.
- **Benefit:** view shrinks ~50%; behavior reuse; testability of pure `ClampPanelTransform`-style logic. · **Risk:** medium — XAML event names must be kept in sync.

---

## B. Patterns & helpers

### IMP-006 — Scoped suppressors · *patterns · low*
- **Current:** manual suppression flags in three VMs: `ReaderViewModel` `_suppressEffectsSync`/`_suppressOcrSave`/`_suppressThumbSync`/`_isSwitchingViewMode` — one path missing try/finally (`OnSelectedOcrEngineIndexChanged`, `ReaderViewModel.cs:3668-3671` = BUG-059); `SettingsViewModel` `_suppressSave` with unguarded windows (`SettingsViewModel.cs:342-358, 420-495, 718-720, 728-730`) vs correct usage (`:1046-1060`); `ComicEffectsViewModel` `_suppressSync` (`ComicEffectsViewModel.cs:125-145, 174-191` = BUG-075).
- **Proposal:** scoped disposable suppressors (`using var _ = BeginSuppressSave();` with a counter) or uniform try/finally around every suppression window.
- **Benefit:** eliminates the "flag stuck" data-loss class (BUG-059, BUG-075, Settings windows). · **Risk:** low — mechanical.

### IMP-007 — Single write path: retire the sync/async dual API · *patterns · low*
- **Current:** dead sync variants `SetFavoritesForPaths`/`SetReadingStateForPaths`/`MovePathsToCollection` (`LibraryViewModel.cs:1697-1716`, no callers); live context menus use the async twins (`LibraryView.axaml.cs:878-920`) but `RemovePaths` is still sync (`:957` = BUG-027); sync `Refresh()` used at 13+ sites (`LibraryViewModel.cs:1701, 1708, 1715, 1865, 2102, 2135, 2297, 2425, 2436, 2443, 2522, 2606, 2654`).
- **Proposal:** delete the dead sync variants; convert remaining sync callers to `Task.Run` + `RefreshAsync`; keep one write path (sync wrapper only for tests).
- **Benefit:** removes the UI-thread-write bug class; shrinks the API; consistent loading indicator. · **Risk:** low-medium — call-site audit; verify no test-only callers.

### IMP-008 — `PRAGMA user_version`-numbered migrations · *architecture · medium*
- **Current:** ad-hoc `EnsureColumnExists` + `sqlite_master`-sniffing table rebuild with no version tracking (`Data/AppDatabase.cs:259-267, 304-355`); migrations re-sniff every startup.
- **Proposal:** numbered migration list keyed on `PRAGMA user_version`; each migration runs once, in order, inside its own transaction.
- **Benefit:** deterministic upgrades; no re-sniffing; safe against future schema drift. · **Risk:** moderate refactor; needs a one-time baseline for existing DBs. Related: BUG-005.

### IMP-009 — `Persist<T>` helper for the ~45 `OnXChanged` partials · *patterns · low*
- **Current:** ~45 near-identical partials each duplicating `_settings.X = v; _settingsRepo.Set(...)` (`SettingsViewModel.cs:597-1111`).
- **Proposal:** a small `Persist<T>(ref slot, key, value)` helper.
- **Benefit:** large maintainability win, fewer copy-paste slips. · **Risk:** low — mechanical.

### IMP-010 — Shared `CoverLoader` helper · *patterns · medium*
- **Current:** identical "lazy cover load + gate + detached guard + post" logic duplicated in `LibraryCoverPickerItemViewModel` (`LibraryViewModel.cs:87-123`), `LibraryCollectionCardViewModel` (`:273-397`), `LibraryCardViewModel` (`:551-582`).
- **Proposal:** extract a shared `CoverLoader` helper (gate, decode width, detach token).
- **Benefit:** less duplication; single place to fix decode bugs. · **Risk:** medium.

### IMP-011 — Generate the `AppSettings` mapping · *patterns · medium*
- **Current:** ~170 properties mapped twice: ~150 lines of Load parsing + ~170 lines of SaveAll tuples (`Data/SettingsRepository.cs`); every new setting must be added twice.
- **Proposal:** generate the mapping from property metadata (source-generated attribute map or reflection with per-property clamp specs), or serialize `AppSettings` to a single JSON blob.
- **Benefit:** kills the drift risk and ~300 lines. · **Risk:** moderate — migration from key/value rows (or keep KV and generate both lists).

### IMP-012 — Shared inline-walker for FB2/EPUB · *architecture · medium*
- **Current:** `Services/Epub/Fb2Parser.cs:592-645` duplicates `Services/Epub/EpubHtmlParser.cs:898-1007` inline-walking with slightly different rules (no underline/color parity, no footnote-text extraction).
- **Proposal:** extract a shared inline-walker parameterized by a tag→style mapping.
- **Benefit:** one place to fix inline bugs; consistent behavior. · **Risk:** medium — keep FB2-specific link/`type="note"` handling.

### IMP-013 — Consolidate canonical-path resolvers · *patterns · low*
- **Current:** three canonical-path resolvers: `Data/AppDatabase.cs:18-28`, `Data/ThumbnailCacheRepository.cs:51-73`, `Data/LibraryRepository.cs:978-979`.
- **Proposal:** consolidate into one `AppDatabase` helper with an optional table list.
- **Benefit:** single place to fix Windows-casing rules (suspected NOCASE ASCII-only limitation, bugs report S2). · **Risk:** low.

### IMP-014 — Fix VM→View layering inversions · *architecture · low*
- **Current:** the VM depends on View-layer statics: `Controls.ComicCanvasControl.CreateFilteredPaintScope` (`ReaderViewModel.cs:3043`) and `Views.EpubReaderView.BuildTranslationUrl` (`ReaderViewModel.cs:4205`).
- **Proposal:** move effect painting into `ImageProcessingService` (or a new `ComicEffectsRenderer`) and URL building into a `TranslationUrlBuilder` service.
- **Benefit:** clean MVVM layering; VM unit-testable without Avalonia controls. · **Risk:** low — paint-scope logic must be verified against the canvas renderer to avoid visual drift.

### IMP-015 — `TabViewModel.SwapOut` helper · *patterns · low*
- **Current:** the `SaveProgressNow`/`Dispose`/null trio is repeated in five places (`ViewModels/TabViewModel.cs:116-202`).
- **Proposal:** private `SwapOut(bool disposeExplorerIfOwned)` helper.
- **Benefit:** disposal symmetry harder to break when new reader types appear. · **Risk:** low.

### IMP-016 — `DebouncedAction`/`CtsDebouncer` helper · *patterns · low*
- **Current:** four near-identical debounce implementations (`EpubReaderViewModel.Options.cs:38-117, 638-657`; HUD timer `:614-636`).
- **Proposal:** extract a small debouncer helper.
- **Benefit:** less duplication, fewer disposal bugs. · **Risk:** low.

### IMP-017 — Shared `ExportOptionsFactory` · *patterns · low*
- **Current:** options mapping (`FormatIndex`/`ScaleModeIndex` → strings) duplicated in `ExportDialogViewModel.cs:88-101, 187-193, 287-295` and `BatchExportViewModel.cs:130-146, 531-538`; both VMs re-implement quality/scale defaults.
- **Proposal:** extract a shared `ExportOptionsFactory`/value object and one `ExportOptionsBuilder` used by both VMs.
- **Benefit:** single source of truth for index↔string mapping; kills the stale-comment class of bugs (BUG-037). · **Risk:** low — refactor only.

### IMP-018 — Enums for export indices · *patterns · medium*
- **Current:** magic ints `FormatIndex`/`ScaleModeIndex`/`ExistingFileModeIndex` in both VMs (`ExportDialogViewModel.cs:32-34`), while batch already uses an enum for output format (`BatchExportViewModel.cs:28` `BatchOutputFormat`).
- **Proposal:** enums with a binding converter (or index properties computed from the enum).
- **Benefit:** type safety; no drift between switch arms. · **Risk:** XAML binding adjustments; moderate.

### IMP-019 — Centralize the zoom policy · *patterns · low*
- **Current:** zoom constants/paths fragmented: VM `ZoomIn/Out` 1.15 (`ReaderViewModel.cs:2004, 2012`); OCR overlay 1.1/0.9 (`ReaderView.axaml.cs:1174` = BUG-060); double-click 2.0 (`ReaderView.axaml.cs:384-394`).
- **Proposal:** one zoom policy on the canvas control (`ZoomBy(step, point)`) invoked by all inputs.
- **Benefit:** consistent behavior; removes drift-class bugs. · **Risk:** low.

### IMP-020 — Centralize effect clamping · *patterns · low*
- **Current:** effect value clamping duplicated in `SyncFromSettings` (`ReaderViewModel.cs:742-747`), setters (`:1911-1951`), and `ApplyUpdatedComicImageSettings` (`:2118-2123`).
- **Proposal:** centralize clamping in `ComicImageSettings` (validate-on-set) or one `ApplyEffectsToVm(ComicImageSettings)` method.
- **Benefit:** single source of truth; prevents divergence bugs. · **Risk:** low.

---

## C. Sources, rendering & caching

### IMP-021 — Batch solid re-extraction / rel→offset index · *perf · medium*
- **Current:** `ExtractEvictedSolidPageAsync` (`Services/Sources/SharpCompressComicSource.cs:345-358`) walks the archive from the start per evicted page; on a large solid archive with the 256 MB-capped cache, scrolling back thrashes.
- **Proposal:** batch consecutive evicted indices into one sequential pass, or cache a rel→byte-offset index.
- **Benefit:** removes repeated full scans during solid browsing. · **Risk:** medium.

### IMP-022 — Zip prefetch/decouple · *perf · low*
- **Current:** `ZipComicSource` holds `_ioLock` across the entire `ReadBoundedAsync` decompression (`Services/Sources/ZipComicSource.cs:98-112`); the lock is required (ZipArchive is not thread-safe), but the 2-permit `PageCacheManager` gate cannot pipeline behind it.
- **Proposal:** a small prefetch/decouple step — read bytes under the lock, decode outside it.
- **Benefit:** lets the 2-permit decode gate actually pipeline. · **Risk:** low.

### IMP-023 — Precache must not starve the visible page · *perf · low*
- **Current:** `_loadGate` has 2 permits (`Services/PageCacheManager.cs:23`) and the precache loop fetches up to 200 indices sequentially (`:305, 317-326`); a UI page request can queue behind precache decodes.
- **Proposal:** give the current-page request priority (separate gate or bypass).
- **Benefit:** visible page renders without queuing behind precache. · **Risk:** low.

### IMP-024 — Consistent cover encoding policy · *patterns · low*
- **Current:** `CreateCoverJpeg` letterboxes landscape images onto a fixed 540×720 black canvas (`Services/ExplorerCoverService.cs:207-219`) but leaves portrait images at scaled size (`:221-231`); combined with `CoverStretch` (`ViewModels/ExplorerViewModel.cs:126-128`, landscape→`Uniform`, portrait→`UniformToFill`), card cropping is inconsistent.
- **Proposal:** pick one policy (encode or stretch) for both orientations.
- **Benefit:** predictable card appearance. · **Risk:** low.

### IMP-025 — Archive-entry filename codepage handling · *functional · medium*
- **Current:** zero use of codepage 932/`Encoding.GetEncoding` anywhere in the comic sources; entry names come straight from `ZipArchive`/SharpCompress defaults, so Shift-JIS-named pages in non-UTF8-flagged CBZ/CBR will mojibake.
- **Proposal:** EFS-flag detection plus a user-selectable fallback codepage.
- **Benefit:** correct CJK page names from legacy archives. · **Risk:** medium — library-internal decoding not verifiable from this repo (bugs report S4-adjacent).

### IMP-026 — Surface or remove `LastSolidReadError` · *observability · low*
- **Current:** set at `Services/Sources/SharpCompressComicSource.cs:263`, never read anywhere in the codebase (grep-verified).
- **Proposal:** surface it in the reader UI ("page decode failed") or remove it.
- **Benefit:** a recorded error becomes actionable instead of invisible. · **Risk:** low. Related: BUG-003.

### IMP-027 — Align CPU/GPU sharpening paths · *patterns · medium*
- **Current:** the CPU fallback clamps channels by alpha for premultiplied input (`Services/ImageProcessingService.cs:601, 621-626`) while the GPU path uses `convolveAlpha: false` (`Controls/ComicCanvasControl.cs:1320-1327`); results can differ subtly between paths.
- **Proposal:** align the two implementations (or document the intended divergence).
- **Benefit:** consistent effects regardless of render path. · **Risk:** low-medium — visual regression testing.

### IMP-028 — Reduce per-item webtoon work · *perf · medium*
- **Current:** webtoon uses a non-virtualized `ItemsControl` (`Views/ReaderView.axaml:348-374`; rationale comment `349-352`: `VirtualizingStackPanel` underestimates extent), mitigated by a window (`EnsureWebtoonRangeLoaded`/`UnloadWebtoonPagesOutside`, `ReaderViewModel.cs:949-1000`) and a 20-tick settle timer (`ReaderView.axaml.cs:462-533`); `GetWebtoonTargetOffsetY`/`SmoothScrollWebtoonByFraction`/`CaptureWebtoonRegionAsync` each scan the whole subtree via `GetVisualDescendants()`.
- **Proposal:** keep all items realized but reduce per-item work (cache `TranslatePoint` results, avoid whole-subtree walks), or adopt precomputed offsets + virtualization once estimated heights are reliable.
- **Benefit:** lower scroll-time CPU on 500+ page webtoons. · **Risk:** medium — offset heuristics are delicate (COMP-02/03 comments).

### IMP-029 — Per-chapter plain-text cache · *perf · low*
- **Current:** `ExtractPlainText` is recomputed per scan (`ViewModels/EpubReaderViewModel.Annotations.cs:148`, `EpubReaderViewModel.Search.cs:297`, `Views/EpubReaderView.axaml.cs:843` = BUG-007); each call re-allocates plain text of the whole chapter. Search already caches per chapter (`Search.cs:33`); annotation/scroll paths don't.
- **Proposal:** shared per-chapter plain-text cache invalidated in `ApplyChapterBlocks`.
- **Benefit:** kills BUG-007; speeds selection commit and TTS chunk lookup. · **Risk:** low.

### IMP-030 — Bounded per-chapter parse cache in `EpubBook` · *perf · low*
- **Current:** `ReadChapterBlocks` parses on every call (`Services/Epub/EpubBook.cs:293-304`); footnote navigation re-parses the target chapter per click (`:531` = BUG-012).
- **Proposal:** add a bounded per-chapter cache (HTML string + blocks) inside `EpubBook`, invalidated on dispose.
- **Benefit:** cover probe, footnote nav, and repeated chapter visits stop re-parsing. · **Risk:** low — memory bounded by cache size; must respect `_disposed`.

### IMP-031 — StarDict chunked decompression cache · *perf · medium*
- **Current:** the sequential-gzip fallback (`Services/Epub/StarDictService.cs:500-529`) seeks from byte 0 per lookup when the dictzip RA header is absent (BUG-011).
- **Proposal:** chunked decompression cache keyed by offset range.
- **Benefit:** fast repeat lookups on non-RA dictionaries. · **Risk:** medium.

### IMP-032 — `data:`-URI image support · *functional · medium*
- **Current:** `Services/Epub/EpubHtmlParser.cs:795-798` drops `data:` images (BUG-009); comic-like detection also skips them (`Services/Epub/EpubBook.cs:881`), so data-URI comic EPUBs misclassify.
- **Proposal:** bounded base64 decode into a synthetic resource path.
- **Benefit:** converted-book (Calibre-style) compatibility. · **Risk:** medium — needs memory caps and comic-detection parity.

### IMP-033 — Per-element CSS resolution memoization · *perf · low*
- **Current:** `Services/Epub/EpubCssParser.cs:530-567` re-matches every rule against every element; no per-element memoization; pagination binary-search calls `ResolveElementDeclarations` repeatedly per probe.
- **Proposal:** cache resolution results per `XElement` (reference-keyed dictionary) within one chapter parse.
- **Benefit:** CSS-heavy books paginate faster. · **Risk:** low — cache lives for one `Parse` call.

---

## D. Concurrency, cancellation & disposal

### IMP-034 — Link caller cancellation into OCR `RunWithTimeout` · *functional · low*
- **Current:** `RunWithTimeout` ignores the caller's `ct` (`Services/Ocr/OnnxOcrService.cs:449-467`); a single `Run` can hold the worker up to 120 s after cancel.
- **Proposal:** link `ct` with the timeout CTS and treat `ct`-triggered `OnnxRuntimeException` as cancellation — the translation service already does this (`Services/Translation/OnnxTranslationService.cs:358-365`).
- **Benefit:** responsive cancel. · **Risk:** low — mirror the translation pattern.

### IMP-035 — Lifetime CTS + observed tasks in the EPUB reader · *technical · low*
- **Current:** `_disposed` plain bool + scattered fire-and-forget `_ = Task` (`EpubReaderViewModel.Search.cs:144`, `Views/EpubReaderView.axaml.cs:2273/2275`, `EpubReaderViewModel.Tts.cs:626`); `Dispose` defers book disposal until the *search* task only (BUG-041/042).
- **Proposal:** use a lifetime `CancellationTokenSource` and observe/await critical tasks.
- **Benefit:** hardens disposal; makes shutdown deterministic. · **Risk:** low.

### IMP-036 — Event-driven TTS completion instead of polling · *patterns · medium*
- **Current:** polling everywhere — `Services/Epub/TtsService.cs:528-607` (25/250 ms), `Services/Epub/OpenAlAudioPlayer.cs:309, 359` (20/25 ms), `Services/Epub/SherpaTtsService.cs:651` (45 ms).
- **Proposal:** where the native API offers callbacks/events (SAPI `StreamVolEvent`/event callbacks, OpenAL `AL_SOURCE_STATE` notifications), prefer event-driven completion; keep polling only for position estimation.
- **Benefit:** fewer CPU wakeups, lower latency, removes "poll threw" failure modes (BUG-018 class). · **Risk:** medium — callback marshalling must respect the STA/lock rules already in place.

### IMP-037 — `GuidedTtsPlayer` state machine · *architecture · medium*
- **Current:** guided TTS state spread across `_guidedTtsActive`, `_guidedSpeechQueue(+Index)`, `_guidedQueueIsTranslated`, `IsOcrTtsPlaying`, `IsOcrTranslatedTtsPlaying`, `_guidedAutoTtsCts` (`ReaderViewModel.cs:3069-3208, 4137-4200`).
- **Proposal:** dedicated `GuidedTtsPlayer` with an explicit state machine (Idle→Speaking(block i)→Advancing) owning its CTS and queue.
- **Benefit:** the queue-advance/auto-advance logic (`:4149-4182`) becomes auditable; fewer stuck-flag states. · **Risk:** medium.

### IMP-038 — `TtsReadingState` value object for EPUB TTS advance · *architecture · medium*
- **Current:** TTS advance logic is a 3-stage walk over snapshot pages (`EpubReaderViewModel.Tts.cs:526-628`) with subtle user-following semantics.
- **Proposal:** extract a `TtsReadingState` value object with explicit transitions + comments/tests.
- **Benefit:** the trickiest logic in the subsystem becomes testable. · **Risk:** medium.

### IMP-039 — Enforce the `SharedBitmap.Bitmap` lease contract · *patterns · low*
- **Current:** the `Bitmap` getter is only safe under a held ref — contract documented in an XML comment only (`Models/SharedBitmap.cs:34`).
- **Proposal:** add a debug-mode assertion, or make `Bitmap` private and force `TryAcquireLease()` usage.
- **Benefit:** prevents future misuse from background threads (BUG-002 class). · **Risk:** low.

### IMP-040 — Prune `PiperVoiceDiscovery.ModelLocks`; key prepared copies on (size, mtime) · *technical · low*
- **Current:** `Services/Epub/PiperVoiceDiscovery.cs:138` — `ModelLocks` dictionary never pruned; `:261` — prepared-dir mirror key is path-only (BUG-049: stale models when the source changes to equal/smaller size).
- **Proposal:** prune locks on voice removal (or accept bounded growth); key prepared copies on (size, mtime).
- **Benefit:** avoids the stale-model class of bugs. · **Risk:** low.

### IMP-041 — Uniform generation-counter discipline · *patterns · low*
- **Current:** `ExplorerViewModel` uses `++` for `_folderLoadGen`/`_fileLoadGen` (`ViewModels/ExplorerViewModel.cs:1124, 1235`) while drives/quick-access use `Interlocked` (`:521, 587`).
- **Proposal:** use `Interlocked.Increment` everywhere and `Volatile.Read` in the Post guards (`:1166, 1281`).
- **Benefit:** uniform staleness protection regardless of which thread posts. · **Risk:** low.

---

## E. Downloads & ML engine hygiene

### IMP-042 — GUID-suffixed download temp names · *technical · trivial*
- **Current:** fixed `destPath + ".dl.tmp"` (`Services/PluginDownloadService.cs:618, 672`) opened with `FileShare.None` (`:633, 684`) = BUG-020.
- **Proposal:** per-call temp name (e.g. `destPath + "." + Guid.NewGuid().ToString("N") + ".tmp"`).
- **Benefit:** concurrency-safe downloads of the same destination. · **Risk:** trivial.

### IMP-043 — Verify pinned SHA on skip + add a "repair" command · *functional · low*
- **Current:** pre-existing files skipped without checksum verification (`Services/PluginDownloadService.cs:500-501, 545-546` = BUG-022) while every catalog file has a pinned SHA-256.
- **Proposal:** verify the pinned SHA-256 on skip and re-download on mismatch; add a user-facing "repair" command.
- **Benefit:** self-healing installs; integrity story covers the files most likely to be corrupt. · **Risk:** one extra hash per file on startup paths.

### IMP-044 — HTTP Range resume for large model downloads · *technical · medium*
- **Current:** no resume support; a dropped 700 MB–7.5 GB model download restarts from zero (`DownloadFileWithProgressAsync`, `Services/PluginDownloadService.cs`).
- **Proposal:** keep the temp file, send `Range` on retry when the temp exists and the server supports it.
- **Benefit:** large downloads survive flaky links. · **Risk:** moderate — server semantics; the SHA check still gates the final file.

### IMP-045 — OCR inventory getters off the UI thread · *perf · low*
- **Current:** `IsSupported`/`GetInventory` do synchronous recursive directory scans (`Services/Ocr/OnnxOcrService.cs:366-383`), reachable via `HybridOcrService.IsOnnxAvailable`/`GetAvailableLanguages` (UI-thread callers not verified — bugs report D4).
- **Proposal:** property getters return the last cached inventory (possibly empty); refresh via `GetInventoryAsync` at startup/model-change events.
- **Benefit:** no UI stalls from disk enumeration. · **Risk:** slightly staler first-run availability (mitigate with one async priming call).

### IMP-046 — Remove dead test-only hooks from production files · *maintainability · none*
- **Current:** `TryRunWithTimeout` overloads (`Services/Ocr/OnnxOcrService.cs:473-518`) have zero production callers (repo-wide grep; only `tests\…` reference them); `ValidateVTableSlotForTest` (`Services/Ocr/WindowsOcrService.cs:801-802`) only validates null/negative inputs.
- **Proposal:** move behind `#if DEBUG`/InternalsVisibleTo test-only assembly, or delete the unused overload.
- **Benefit:** smaller attack/audit surface; no blocked-thread utility in prod code. · **Risk:** none.

### IMP-047 — Eviction honesty in the OCR session pool · *maintainability · trivial*
- **Current:** comment claims "LRU simple" but eviction iterates dictionary insertion order (`Services/Ocr/OnnxOcrService.cs:217-229`).
- **Proposal:** track last-use timestamps, or rename the comment.
- **Benefit:** predictable memory behavior. · **Risk:** trivial.

### IMP-048 — Bridge-translation progress UX · *functional · low*
- **Current:** hop-1 progress reports counts against `estimatedTotal = hop1Segments.Count * 2` and its partial text is discarded; the user sees a stall between hops (`Services/Translation/OnnxTranslationService.cs:211-230`).
- **Proposal:** label hops ("ES→EN 60%", "EN→ES 30%") or stream hop-1 partial text as interim.
- **Benefit:** perceived responsiveness during bridge translation. · **Risk:** low.

### IMP-049 — Fix the dead NLLB `IsDefault` clause · *functional · none*
- **Current:** `NllbModel` first tries the `IsDefault` NLLB descriptor (`Services/Translation/TranslationModelDiscovery.cs:29`) but no NLLB descriptor has `IsDefault: true` (`Services/Translation/TranslationModelCatalog.cs:258-325`).
- **Proposal:** mark `nllb-200` (Int8) as default, or drop the clause.
- **Benefit:** less confusion. · **Risk:** none.

### IMP-050 — Derive translation VM defaults from culture · *ux · trivial*
- **Current:** NLLB pickers default source=`en`, target=`es` (`ViewModels/TranslationWindowViewModel.cs:75-76`) while catalog defaults are ES→EN pairs (`Services/Translation/TranslationModelCatalog.cs:102, 113`).
- **Proposal:** derive defaults from the reader's language/UI culture.
- **Benefit:** fewer wrong-direction translations. · **Risk:** trivial — intent confirmation needed (bugs report D6-adjacent).

---

## F. UI-thread hygiene & performance

### IMP-051 — Cap the batch-progress log (O(n²) string concat) · *perf · trivial*
- **Current:** `ProgressLogText = ProgressLogText + Environment.NewLine + line;` (`ViewModels/BatchExportViewModel.cs:699-704`) — quadratic string copying on the UI thread, bound to a TextBox (`Views/MainWindow.axaml:277-289`).
- **Proposal:** cap the log to the last N lines, or use a `StringBuilder` snapshot rebuilt lazily.
- **Benefit:** removes quadratic UI work for large queues. · **Risk:** trivial.

### IMP-052 — Set-based bulk repository statements · *perf · low*
- **Current:** loops creating one command per path (`Data/LibraryRepository.cs:400-411, 419-434, 863-874, 330-344`).
- **Proposal:** single set-based statement (`WHERE FilePath IN (...)` with per-item parameters, or temp table).
- **Benefit:** fewer round-trips for bulk favorites/state/collection/removal ops. · **Risk:** low-moderate — IN-list size limits for huge selections.

### IMP-053 — Repository unit-of-work for "add to library" · *patterns · low*
- **Current:** `TouchOpened` + `UpdateProgress` + `SaveImageSettings` are 3 separate connections/transactions (`ViewModels/ReaderViewModel.cs:4335-4339`).
- **Proposal:** add a repository-level `AddToLibrary(path, pages, settings, metadata)` doing all writes in one IMMEDIATE transaction.
- **Benefit:** atomic "add to library"; fewer connections. · **Risk:** low — touches one VM call site.

### IMP-054 — Enable SQLite connection pooling · *perf · low*
- **Current:** new `SqliteConnection` per operation; connection string omits `Pooling` (Microsoft.Data.Sqlite default is off) (`Data/AppDatabase.cs:81-89`).
- **Proposal:** enable `Pooling=True` (or keep one shared connection behind a lightweight writer queue).
- **Benefit:** eliminates per-op open/close cost — significant for thumbnail-per-page saves and explorer scans. · **Risk:** low — the pool interacts correctly with `DeleteDatabaseFiles`' `ClearAllPools` (already called, `:66`).

### IMP-055 — Foreign keys + cascade deletes · *data integrity · medium*
- **Current:** no `PRAGMA foreign_keys` anywhere; `LibraryItemTags`/`CollectionId` orphans possible; orphan cleanup done by scans (`CleanupOrphanTags`).
- **Proposal:** enable FKs + `ON DELETE CASCADE` for tag links, thumbnails, bookmarks.
- **Benefit:** the DB enforces integrity; removes `CleanupOrphanTags` scans. · **Risk:** moderate — needs a cleanup pass over existing orphan data before enabling.

### IMP-056 — Cache entry titles (avoid per-entry `Directory.Exists`) · *perf · low*
- **Current:** `Directory.Exists` per entry on every `GetAll` (`Data/LibraryRepository.cs:55-56`).
- **Proposal:** cache titles keyed by path+existence with short TTL, or compute titles lazily in the VM.
- **Benefit:** removes thousands of syscalls per library refresh. · **Risk:** low.

### IMP-057 — Batch collection notifications during display rebuild · *perf · medium*
- **Current:** `DisplayItems`/`DisplayRows` rebuilt item-by-item (`ViewModels/LibraryViewModel.cs:697-711, 1198-1274`) → N `CollectionChanged` events per rebuild.
- **Proposal:** suppress/batch collection notifications during rebuild (or swap in a pre-built list).
- **Benefit:** faster rebuilds for large libraries. · **Risk:** medium — must preserve the detach/dispose ordering at `:1103-1136`.

### IMP-058 — Async annotation writes on selection actions · *perf · low*
- **Current:** `SpeakReadingBlock`-adjacent selection actions perform sync DB/UI-thread annotation writes (`ViewModels/EpubReaderViewModel.Annotations.cs:95/108/174`).
- **Proposal:** keep repo writes async like `LoadAnnotations` does.
- **Benefit:** no UI hitches on annotation add/remove with big DBs. · **Risk:** low.

---

## G. Observability, error surfacing & UX

### IMP-059 — Uniform fire-and-forget observability · *patterns · low*
- **Current:** fire-and-forget sites with no exception observation across subsystems: `_ = Task.Run(...)` blocks catching only `OperationCanceledException` at the outer level (`ViewModels/ExplorerViewModel.cs:1359, 1604`); `_ = Library.RefreshAsync()` bypassing `FireAndForget` (`ViewModels/MainWindowViewModel.cs:604, 662, 922, 1036, 1318`); batch tasks without logging continuations (`ViewModels/BatchExportViewModel.cs:236, 319, 448`); EPUB reader `_ = Task` sites (see IMP-035).
- **Proposal:** route through `FireAndForget` (context+alert) or attach fault-logging continuations; log non-OCE exceptions in outer catches.
- **Benefit:** uniform exception handling; no unobserved-exception blind spots. · **Risk:** low.

### IMP-060 — TTS error channel + voice-aware routing · *functional · low*
- **Current:** silent returns in `Services/Epub/SherpaTtsService.cs:345-346, 357-358, 371-380` (BUG-017); `CompositeTtsService` routes to sherpa whenever SAPI is unavailable (`Services/Epub/TtsService.cs:187-218`), regardless of voice presence → completion-driven flows stall with no feedback.
- **Proposal:** give `ITtsService` a `SpeakFailed`/error channel (or reuse `LastError` through the interface) and raise completion/failure on every early-return path; gate sherpa routing on `HasSherpaVoices`.
- **Benefit:** eliminates the stall-with-no-feedback class; robust reader auto-advance. · **Risk:** low — needs consumer updates to render errors.

### IMP-061 — FFmpeg-aware WAV sample-rate options · *functional · trivial*
- **Current:** the WAV sample-rate option silently does nothing without FFmpeg (`Services/Epub/AudioExportService.cs:341-342, 650-661`; `ViewModels/AudioExportDialogViewModel.cs:87` `NeedsFfmpeg` excludes WAV, `:327-334`) = BUG-015.
- **Proposal:** disable non-native rates when FFmpeg is missing, or require FFmpeg for resample.
- **Benefit:** fixes BUG-015; sets correct user expectations. · **Risk:** trivial UI change.

### IMP-062 — Rich per-chapter export outcome enum · *architecture · low*
- **Current:** `Services/Epub/AudioExportService.cs:456-460` conflates failure with emptiness (BUG-016: synthesis failures counted as "empty chapters", overall success reported).
- **Proposal:** return a per-chapter outcome enum (Exported/SkippedEmpty/SkippedExisting/Failed) from the synthesis step.
- **Benefit:** accurate progress/status. · **Risk:** small API change inside the service.

### IMP-063 — Surface queue truncation/abort; still raise `SpeakCompleted` · *functional · low*
- **Current:** `Services/Epub/OpenAlAudioPlayer.cs:301-307` — buffers silently truncated after 30 s paused queue-full; `Services/Epub/SherpaTtsService.cs:559-564` — `SpeakCompleted` is skipped if drain aborts on pause timeout (AI-27), so completion-driven flows stall after long pauses.
- **Proposal:** surface the truncation/abort as an event or `LastError`, and still raise `SpeakCompleted` (with a flag) when the pipeline finished without user `Stop`.
- **Benefit:** predictable auto-advance behavior after pause. · **Risk:** small — needs consumer agreement on semantics.

### IMP-064 — Delete the string-args `RunFfmpeg` overload · *maintainability · low*
- **Current:** `Services/Epub/AudioExportService.cs:908-927` — test-only overload builds `psi.Arguments` from a raw string and sniffs `-nostdin` as a substring (`:912`), a quoting/injection foot-gun production code must never adopt.
- **Proposal:** delete the overload or rewrite tests to use the `IReadOnlyList<string>` overload.
- **Benefit:** removes the foot-gun. · **Risk:** test-only refactor.

### IMP-065 — Collapse duplicated branches; drop dead `??` · *maintainability · trivial*
- **Current:** `Services/Epub/AudioExportService.cs:379-392` — two branches differing in one expression; `Services/Epub/SherpaTtsService.cs:749` — dead `espeakDir ?? ""` after the non-empty check at `:737-741`.
- **Proposal:** collapse the branch (`outDir = !effectiveSingleFile && wholeBookNonMerge ? OutputPath : GetDirectoryName(OutputPath)`), drop the `??`.
- **Benefit:** less duplication, easier review. · **Risk:** trivial.

### IMP-066 — Document (or fix) sherpa generator contention · *architecture · low*
- **Current:** `Services/Epub/SherpaTtsService.cs:303-306` and `:511-514` — `SynthesizeParagraphsToWav` (export) and playback share `_genSync`, so a concurrent export contends with live playback for the native generator.
- **Proposal:** document this and, if needed, give export its own `OfflineTts` pool entry (memory cost) or simply ensure the UI prevents simultaneous playback during export (the modal dialog already does).
- **Benefit:** clarity; avoids surprise audio stutter if export is ever made non-modal. · **Risk:** low if just documented.

### IMP-067 — Auto-close the audio export window after cancel · *ux · trivial*
- **Current:** `Views/AudioExportWindow.axaml.cs:29-36` — closing during export cancels and keeps the window open; a second close is required.
- **Proposal:** after cancellation finishes, auto-close or show an explicit "Closed — click to dismiss" state.
- **Benefit:** less confusing close flow. · **Risk:** trivial.

### IMP-068 — Surface search truncation · *ux · low*
- **Current:** search stops at the 2,000-match cap with no truncation indication; later chapters never searched (`ViewModels/EpubReaderViewModel.cs:58`, `EpubReaderViewModel.Search.cs:99/111/122` = BUG-044).
- **Proposal:** surface a "truncated" state in the match counter.
- **Benefit:** honest UX. · **Risk:** low.

### IMP-069 — Fine-grained EPUB reader invalidation · *patterns · medium*
- **Current:** `ContentUpdated` (`ViewModels/EpubReaderViewModel.cs:287`) is fired for every state change; `VisibleBlocks` is non-observable; scroll mode rebuilds all chunk placeholders per TTS paragraph (BUG-006).
- **Proposal:** replace with fine-grained invalidation (page changed / blocks changed / tts-active-only) and/or make `VisibleBlocks` notify.
- **Benefit:** fixes BUG-006-class churn; clearer view contract. · **Risk:** medium — must audit every `ContentUpdated` call site.

### IMP-070 — Name/centralize magic constants · *maintainability · low*
- **Current:** list-item prefix length `2` (`Views/EpubReaderView.axaml.cs:2406`), turn zones `0.35/0.65` (`:1297-1298`), chunk size 40 (`:95`).
- **Proposal:** derive the prefix from renderer output; name/centralize the constants.
- **Benefit:** fewer silent misalignments. · **Risk:** low.

### IMP-071 — Retire the height estimator when a measurer exists · *maintainability · low*
- **Current:** `Services/Epub/EpubHtmlParser.cs:481-519` heuristic estimator uses fixed 0.52 avg-char-width and constant 420 px image heights; real measurement exists via `measurePageHeight`.
- **Proposal:** when a measurer is supplied, retire the estimator entirely; keep it only as a fallback and label it as such in docs.
- **Benefit:** less dead divergent logic. · **Risk:** low.

### IMP-072 — Tokenizer instead of mega-regex in the Markdown parser · *maintainability · low*
- **Current:** `Services/Epub/MarkdownBookParser.cs:733` — single 12-alternative mega-regex.
- **Proposal:** split into ordered named-token scans or a small tokenizer; unit-test each token.
- **Benefit:** maintainability; easier fixes for edge cases (nested emphasis, escaped brackets). · **Risk:** low-medium.

### IMP-073 — Localize parser strings at the UI layer · *patterns · low*
- **Current:** user-facing strings in Spanish inside parsers (`Services/Epub/EpubBook.cs:122, 142, 694`; `Services/Epub/TextBookParser.cs:22`; `Services/Epub/Fb2Parser.cs:193`; cf. BUG-039 `ViewModels/EpubReaderViewModel.cs:881`).
- **Proposal:** move to exception types/neutral messages and localize at the UI layer.
- **Benefit:** consistent UX; testability. · **Risk:** low.

### IMP-074 — Set language before VMs are constructed · *technical · low*
- **Current:** dependent VMs are constructed before `MainWindowViewModel` calls `_loc.SetLanguage` (`ViewModels/MainWindowViewModel.cs:214`), so a VM can briefly observe the `BaseLang` default.
- **Proposal:** call `SetLanguage` during DI/app startup (in `App.OnFrameworkInitializationCompleted` before resolving VMs).
- **Benefit:** removes the transient wrong-language window. · **Risk:** low.

---

## H. Misc hardening

### IMP-075 — Persist batch-export options · *functional · low*
- **Current:** batch reads `_settings.ExportOutputFolder`/`ExportFileSuffix` (`ViewModels/BatchExportViewModel.cs:148-152`) but never writes back (no `SettingsRepository` injected, ctor `:98-105`), unlike the single-export VM which persists every option (`ViewModels/ExportDialogViewModel.cs:171-245`).
- **Proposal:** inject `SettingsRepository` and persist output folder/suffix/keep-structure/existing-mode on change or conversion start.
- **Benefit:** consistent behavior across dialogs. · **Risk:** low.

### IMP-076 — Deterministic zip entry order · *architecture · medium*
- **Current:** CBZ/EPUB zip entry order equals parallel completion order (`Services/CbzExportService.cs:137-182`, `Services/EpubExportService.cs:97-154`).
- **Proposal:** if reader-order compatibility matters, pre-create entries in page order (or convert in parallel, then write the zip sequentially — the `written`/tmp pattern already supports it).
- **Benefit:** deterministic archives for readers that honor central-directory order. · **Risk:** medium — sequential zip write cost (parallel decode retained).

### IMP-077 — PDF `/CreationDate` + `/ModDate` · *functional · trivial*
- **Current:** `Services/PdfExportService.cs:182-186` — Info dict has `/Title /Author /Subject /Producer` only; no `/CreationDate`, no `/ModDate`.
- **Proposal:** add ISO-8601 PDF dates.
- **Benefit:** better file properties in viewers. · **Risk:** trivial.

### IMP-078 — Simplify the default-threads expression · *maintainability · trivial*
- **Current:** `ViewModels/ExportDialogViewModel.cs:103` and `ViewModels/BatchExportViewModel.cs:145` — `int defThreads = Math.Max(1, Math.Min(MaxThreads, MaxThreads - 1));` (obscure; equals `Math.Max(1, MaxThreads - 1)`).
- **Proposal:** simplify the expression.
- **Benefit:** readability. · **Risk:** trivial.

### IMP-079 — Responsive export dialog sizing · *ux · low*
- **Current:** fixed dialog sizes `Views/BatchExportDialog.axaml:11` (`<Border Width="860" Height="640"`) and `Views/ExportDialog.axaml:9-16` (`Width="540"`).
- **Proposal:** use `MaxWidth`/`MaxHeight` with scrollbar fallback for small windows.
- **Benefit:** usability on small displays. · **Risk:** low — verify layout at reduced heights.

### IMP-080 — Route HelpDialog website open through `PlatformService` · *patterns · trivial*
- **Current:** `Views/HelpDialog.axaml.cs:14-24` opens the website with raw `Process.Start`, while the rest of the app uses `PlatformService.OpenUrl` (e.g. `ViewModels/SettingsViewModel.cs:1636, 1690`).
- **Proposal:** route through `PlatformService.OpenUrl`.
- **Benefit:** consistent error handling/platform behavior. · **Risk:** trivial.

### IMP-081 — Backdrop-cancel consistency for modals · *ux · trivial*
- **Current:** modal backdrop-cancel handlers everywhere except the two delete-with-items modals (`Views/LibraryView.axaml:570, 590` — no `PointerPressed`).
- **Proposal:** add backdrop handlers (or deliberately remove them all).
- **Benefit:** predictable UX. · **Risk:** trivial — confirm intent: destructive dialogs may be intentionally backdrop-proof; then document it.

### IMP-082 — Standardize SQL parameter prefixes · *maintainability · trivial*
- **Current:** mixed prefixes: `$fp`/`$json` (Library) vs `@path`/`@folder` (Explorer) across `Data/` repositories.
- **Proposal:** standardize on one prefix.
- **Benefit:** readability. · **Risk:** trivial.

### IMP-083 — Guard shutdown-save idempotence with a test · *patterns · low*
- **Current:** `App.axaml.cs:164` (`SaveAllOnShutdown`) and `Views/MainWindow.axaml.cs:155` (`Closing`) both invoke `SaveAllOnShutdown`; idempotence relies on `_shutdownSaved` (`ViewModels/MainWindowViewModel.cs:1934-1935`).
- **Proposal:** keep the double-call (it's a safety net) but add a unit test asserting idempotence, or centralize shutdown saving in one place.
- **Benefit:** guards against regressions if the guard changes. · **Risk:** low.

### IMP-084 — Document (or type) the reader-attach lifecycle · *architecture · low*
- **Current:** `MainWindowViewModel.AttachReaderEvents` (`ViewModels/MainWindowViewModel.cs:904-928`) subscribes 8 lambdas with no detach.
- **Proposal:** keep (GC-safe) but document the lifecycle contract, or route through a typed `IReaderHost` interface implemented once.
- **Benefit:** clarity; avoids accidental double-attach if tabs are recreated. · **Risk:** low.

### IMP-085 — Clarify the ComicInfo XML budget comment · *maintainability · none*
- **Current:** `Services/ComicInfoParser.cs:92` — `MaxCharactersInDocument = MaxXmlBytes` uses a byte budget as a character budget; harmless (bytes are already capped upstream) but misleading.
- **Proposal:** clarifying comment (or real character cap).
- **Benefit:** no future "fix" misreads the invariant. · **Risk:** none.

### IMP-086 — Scroll-mode sub-chapter progress + bookmark key wiring · *functional · medium*
- **Current:** scroll-mode position is never reported to the VM (root of BUG-001); `SetProgressRatio` snaps to chapter granularity (`ViewModels/EpubReaderViewModel.Options.cs:199-205`).
- **Proposal:** wire scroll offset → visible block index (the view already knows it from the chunk layout) and persist sub-chapter progress in scroll mode.
- **Benefit:** real scroll-mode bookmarks (BUG-001), accurate progress bar, useful bookmark previews. · **Risk:** medium — repo/schema change for sub-chapter progress.