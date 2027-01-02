# LupasReader — Improvement Proposals & Roadmap

**Model:** qwen4 (mxfp8) · **Date:** 2027-01-02 · **Scope:** `src/LupasReader` (135 files, 74,386 lines) · **Sources:** 8 module deep-analyses (78 source proposals consolidated into 77 here — two documentation nits from the core-services analysis were merged).

Each proposal is tagged with **category**, **effort** (S/M/L), **priority** (P1 = do first, P2 = near-term, P3 = planned/larger), the **findings** it resolves (IDs from `qwen4.mxfp8-report-bugs.md`), and its **source** analysis.

---

## 1. Priority roadmap (top of the backlog)

| # | Proposal | Resolves | Why first |
|---|---|---|---|
| 1 | IMP-11 Single-owner audio thread for OpenAL | EPB-01 (High) | Only High-severity concurrency defect; whole class of "works on my machine" Piper-audio bugs |
| 2 | IMP-21 Eliminate full-library reloads | VML-01 (High) | Dominant large-library UI freeze |
| 3 | IMP-39 + IMP-40 Surface & tolerate solid-archive read failures | SRC-01 | Worst *silent* failure: half-readable solid comics with no diagnostics |
| 4 | IMP-41 Per-segment error isolation in translation | SRC-05 | Loses minutes of completed translation work on one bad segment |
| 5 | IMP-1 Fail-safe startup (crash reporter before services) | BOOT-01/BOOT-17 | Every field "app won't start" report becomes diagnosable |
| 6 | IMP-18 Exception-safe suppression flags | VML-09, VME-12 | One-line-per-site fix; eliminates silent settings/effects-loss modes |
| 7 | IMP-16 Unified fire-and-forget observation + render exception safety | VMR-09, VMR-02 | Removes silently-failing features and native-memory leaks |
| 8 | IMP-24 Background the heavy open/tab-switch path | VMR-03, VMR-04 | Tab switches and comic opens stay responsive |
| 9 | IMP-49 Cancel support for the loading overlay | UIW-01 | Removes the "window input-dead" failure mode |
| 10 | IMP-10 Retire hand-rolled WinRT vtable dispatch | SRC-02 | Latent crash risk on Windows updates |

Suggested sequencing rationale: items 1-7 are small-to-medium effort with outsized reliability payoff; items 8-10 follow; the large refactors (IMP-3/4/5/8) are scheduled after the quick wins land, since they mostly *prevent recurrence* of the same bug classes.

---

## 2. Architecture & modularity

### IMP-1 — Fail-safe startup: crash reporter before anything else · P1 · Effort S · BOOT-01, BOOT-17
**Problem:** A startup failure today (corrupted DB, locked file, unforeseen legacy schema) can leave zero diagnostics — crash handlers are registered *after* `AppDatabase.Initialize()` runs, and the DDL batch is non-transactional.
**Proposal:** Move crash-handler registration (with a Trace + `crash-*.log` fallback needing no services) to the first line of `OnFrameworkInitializationCompleted`; wrap `AppDatabase` construction in try/catch that writes the report and shows a fatal dialog offering "delete DB and retry". Wrap `Initialize()` in one `BEGIN IMMEDIATE … COMMIT` (excluding `PRAGMA journal_mode`).
**Benefit:** Every field startup failure becomes diagnosable; users can self-recover.

### IMP-2 — Versioned, transactional migrations · P3 · Effort M · BOOT-16, BOOT-17
**Problem:** No `user_version`; migrations are `sqlite_master.sql` string heuristics with a fixed column list; the DDL batch isn't atomic.
**Proposal:** `PRAGMA user_version` + an ordered list of numbered migration steps, each in its own IMMEDIATE transaction; keep current sniffing as the pre-version bootstrap.
**Benefit:** Predictable upgrades, atomic schema changes, testable migration history.

### IMP-3 — Decompose ReaderViewModel · P3 · Effort L · VMR-02/05/09/13/14/22/23 (root cause)
**Problem:** 4,403 lines, ~10 feature clusters, 60+ observables, ~53 commands, 11 CTS fields; pure geometry mixed with UI state and I/O. The recurring source of VMR-class bugs.
**Proposal (incremental, behavior-preserving):** (1) split OCR+translation+OCR-TTS (~1,100 lines) and guided reading (~900 lines) into partials (the codebase already does this for EpubReaderViewModel); (2) `GuidedReadingController` owning panel LRU, detection lifecycle, speech queue, auto-TTS chain; (3) `OcrTranslationPanelModel`; (4) `WebtoonController` with visible-window policy; (5) `ThumbnailStripController`; (6) `SettingsPersistence` service unifying the three debounce pipelines with snapshot semantics; (7) move pure geometry (`ComputeDoublePageIndices`, `BuildGuidedSpeechBlocks*`, `MapCropRegionsToPage`, `MergeNearbyTextRects`) to testable statics.
**Benefit:** VM drops to ~1,200 lines of orchestration; clusters unit-testable; concurrency bugs localized.

### IMP-4 — Decompose the three monolithic VMs · P3 · Effort L · VML-01/06 (root cause)
**Problem:** LibraryViewModel (2,656) + ExplorerViewModel (3,213) + SettingsViewModel (1,887) in single files mixing item VMs, pipelines, persistence and UI state; the two Explorer cover pipelines are ~120 near-identical lines each.
**Proposal:** Split into partial classes per concern (Cards, Collections, CoverPipeline, Watcher, Import); extract a shared `CoverWorkerPool` (priority queue + CTS + workers) used by both pipelines and the incremental loader; move item VMs to their own files.
**Benefit:** Reviewability, testability, removes duplication that keeps cover-lifecycle bugs error-prone.

### IMP-5 — VM-driven modal stack replacing FindDescendantOfType routing · P3 · Effort L · UIW-09, UIW-19
**Problem:** MainWindow walks the visual tree for 6+ dialog types and maintains two parallel if/else chains for focus restore (their asymmetry is an existing bug class); views depend on the shape of `MainWindow.DataContext`.
**Proposal:** VM exposes `CurrentModal` (enum/stack) + per-modal focus-restore descriptor; `OnKeyDown` consults one dispatcher; views raise open/close through commands only.
**Benefit:** Removes the largest UI-layer maintainability hotspot; dialogs testable; no view-to-shell coupling.

### IMP-6 — Remove VM→View static dependencies · P2 · Effort S-M · VMR-22
**Problem:** `ReaderViewModel` calls `Controls.ComicCanvasControl.CreateFilteredPaintScope` and `Views.EpubReaderView.BuildTranslationUrl` — the filter pipeline has two owners that can drift (OCR crops silently differ from what's displayed), and VMs can't be tested headless.
**Proposal:** Move the filtered-paint logic into `ImageProcessingService` (it already owns autolevels/autocrop/cover encoding); move `BuildTranslationUrl` into `Services/Translation`.
**Benefit:** One filter pipeline; VMs testable without Avalonia visual types.

### IMP-7 — Model TTS playback as one explicit state machine · P2 · Effort M · VME-01, VME-02, VME-15
**Problem:** The serial (`_ttsSpeakSerial`), `_ttsAdvancePending`, `_ttsAdvanceOnResume`, `_ttsPauseDelayCts` and snapshot fields are mutated from six call sites with no single owner — the source of the whole stale-flag bug family.
**Proposal:** A `TtsPlaybackState` object with `BeginParagraph(serial)`, `Pause()`, `Resume()`, `Stop()`, `Skip(forward)` as the only mutators; event handlers just query it.
**Benefit:** Eliminates stale-flag classes; the pause/seek/skip-while-synthesizing matrix becomes testable.

### IMP-8 — Lazy chapter materialization for FB2/MD/TXT · P3 · Effort L · EPB-04
**Problem:** Whole-book eager parse; large FB2 files hold XDocument + Base64 + block model simultaneously (multi-GB working sets possible).
**Proposal:** Store per-chapter parse delegates or a parsed-section index; materialize on first `ReadChapterBlocks` with an LRU; keep FB2 binaries lazy as they already are.
**Benefit:** Constant open time and bounded RAM regardless of book size.

### IMP-9 — DI validation + lazy heavy services · P3 · Effort M · startup hardening
**Problem:** `BuildServiceProvider()` without validation; `MainWindowViewModel` ctor eagerly constructs TTS engines, OCR/translation and the whole VM graph on the UI thread.
**Proposal:** `ValidateOnBuild`/`ValidateScopes` in debug; move TTS/OCR construction behind lazy factories or background warm-up.
**Benefit:** Registration errors caught at startup; faster, less brittle cold start.

### IMP-10 — Retire hand-rolled WinRT vtable dispatch · P1 · Effort M-L · SRC-02
**Problem:** Windows OCR depends on exact unguaranteed vtable slot numbers for 8 WinRT interfaces; zero functional test coverage of the ABI assumptions.
**Proposal:** Adopt CsWinRT projections (compile-time checked), or at minimum CI integration tests exercising every slot against live objects on each OS build.
**Benefit:** Removes a latent access-violation class on future Windows builds.

---

## 3. Concurrency, resource safety & lifecycle

### IMP-11 — Single-owner audio thread for OpenAL · P1 · Effort M · EPB-01 (High)
**Problem:** `MakeContextCurrent` is called exactly once (pipeline thread); AL calls from UI/progress threads can silently no-op.
**Proposal:** Give `OpenAlAudioPlayer` a dedicated command queue consumed on the thread that called `MakeContextCurrent` (the pattern `WindowsTtsService` already uses), or re-make the context current per public method. Add `GetError` checks after critical calls and log them.
**Benefit:** Reliable pause/resume/stop/volume and word highlighting across all engines.

### IMP-12 — Harden the SharedBitmap API · P2 · Effort S · BOOT-08
**Problem:** Struct `Lease` can double-dispose when copied (refcount over-decrement → use-after-free footgun); `Bitmap` property safe only by documented contract.
**Proposal:** Sealed-class Lease with idempotent Dispose; make direct `Bitmap` access internal/lease-only so the contract is structural.
**Benefit:** Eliminates a footgun in the most safety-critical native-resource path.

### IMP-13 — UPSERT-based cover cache writes · P1 · Effort S · BOOT-04
**Problem:** `ExplorerRepository.UpsertCover` UPDATE-then-INSERT in a deferred tx races under up to 4 concurrent workers + shared singleton repo.
**Proposal:** Single `INSERT … ON CONFLICT(FilePath) DO UPDATE SET …` (optionally IMMEDIATE tx), keeping the periodic prune.
**Benefit:** Removes a class of constraint/BUSY failures; halves round-trips per cover.

### IMP-14 — Constraint-safe tag/collection writes · P2 · Effort S-M · BOOT-06, BOOT-07
**Proposal:** `INSERT … ON CONFLICT DO NOTHING` + re-SELECT for tags; IMMEDIATE transactions for `DeleteCollection` and tag ops; retry-once on SQLITE_CONSTRAINT.
**Benefit:** Removes rare unhandled-exception paths in library management.

### IMP-15 — Await pending background writes at shutdown · P2 · Effort S · VML-02, VML-15
**Problem:** `RemoveEntry` overwrites the write chain; `Dispose` never awaits `_pendingWriteTask`; 300 ms debounced slider saves can be lost on abrupt exit.
**Proposal:** Chain all background writes through one queue; best-effort synchronous flush hook on app exit.
**Benefit:** Closes the last small window where user actions can vanish.

### IMP-16 — Unify fire-and-forget + error observation · P1 · Effort M · VMR-09, VMR-02
**Problem:** 30+ `_ = Task...` sites with inconsistent exception handling; `RenderCurrentPageAsync` leaks SharedBitmap refs on non-cancellation exceptions; MainWindow already has the right helper (`FireAndForget`/`ObserveAsync`) but Reader never uses it.
**Proposal:** Inject a small `ITaskObserver` (or pass MainWindow's helper); replace every `_ =` with an observed call logging with context tags; add `catch (Exception)` + bitmap release to the render pipeline.
**Benefit:** No silently-failing features; render leaks eliminated; triage becomes possible.

### IMP-17 — Track and await all in-flight book tasks in Dispose · P2 · Effort S · VME-05
**Proposal:** Keep a composite task (`_chapterLoadTask`, `_fontsLoadTask`, `_ttsNextChapterLoadTask`, `_pendingSearchTask`) and defer `_book.Dispose()` until all complete (the ContinueWith pattern already used for search).
**Benefit:** Deterministic shutdown without relying on EpubBook's internal disposal guards.

### IMP-18 — Exception-safe suppression flags everywhere · P1 · Effort S · VML-09, VME-12
**Problem:** `_suppressSave` (SettingsViewModel) and `_suppressSync` (ComicEffectsViewModel) are set/cleared without try/finally in several places; one throw sticks the flag forever → silent loss of settings persistence / dead effects preview.
**Proposal:** Adopt the save/restore + `try { … } finally { flag = prev; }` pattern already used correctly at SettingsViewModel L1491-1504 and ComicEffectsViewModel `RefreshPresets` in every suppressed region.
**Benefit:** Eliminates silent, hard-to-diagnose data-loss modes with a one-line-per-site fix.

### IMP-19 — Snapshot settings objects before background serialization · P2 · Effort S · VME-16, VMR-05
**Problem:** Debounced saves serialize the *live mutable* `AppSettings`/`_ebookSettings` from pool threads → torn snapshots (new FontKey + old FontSize).
**Proposal:** Clone the settings subset on the UI thread when scheduling (the image-settings path already does this correctly) and persist the snapshot.
**Benefit:** DB always sees a consistent snapshot.

### IMP-20 — Disposal & dead-code hygiene · P3 · Effort S · VML-13, VML-14, VML-19, VMR-10
**Proposal:** Delete `SaveDriveLastPaths` and sync `RefreshLibraryBadges` (dead; the sync badge path would be a VML-01-class regression if wired); dispose remaining CTSs/semaphores; make Explorer tab-ownership transfer explicit; localize `ex.Message` surfaces (VML-10).
**Benefit:** Smaller surface area, no regression traps.

---

## 4. Performance

### IMP-21 — Eliminate full-library reloads · P1 · Effort L · VML-01 (High), VML-03, VML-04
**Problem:** `Refresh()` = 3 full SQLite queries + per-row `Directory.Exists` in `GetAll()` + eager card VM construction, on the UI thread, after every mutation.
**Proposal:** (a) move title resolution out of `GetAll()` (persist titles or resolve lazily in card VMs); (b) convert every mutation command to the existing `Task.Run` + `RefreshAsync` pattern; (c) apply in-place updates to existing card VMs for small mutations (favorite toggle, tag change).
**Benefit:** Removes the dominant large-library freeze; library ops feel instant at 10k+ entries.

### IMP-22 — Index the explorer file list · P2 · Effort S · VML-06, VML-07
**Proposal:** Maintain a parallel `Dictionary<string, item>` with the OS-appropriate comparer alongside `_allFilesInDir`; update both on add/remove.
**Benefit:** Watcher flush becomes O(events); safe support for very large directories; fixes case-sensitivity consistency at the same time.

### IMP-23 — Batch tag API · P2 · Effort S · VML-03
**Proposal:** Single repository method `SetItemTagsBulk(paths, add[], remove[])` in one transaction, invoked from `Task.Run`.
**Benefit:** Tag edits scale with selection size instead of tag count.

### IMP-24 — Background the heavy open path · P1 · Effort M · VMR-03, VMR-04
**Proposal:** (a) make `InitializeOcrAndTts` lazy (first OCR/TTS panel open) and move voice/output enumeration to background with a loading state; (b) route `SaveProgressNow` through the coalesced session/settings writer (the background SQLite worker for sessions already exists — reuse it); (c) load bookmarks/presets asynchronously in the ctor.
**Benefit:** Open/tab-switch stays at 60 fps with a large library DB or slow audio devices.

### IMP-25 — Webtoon window management · P2 · Effort M · VMR-07, VMR-21
**Proposal:** The view reports its visible index range to a `WebtoonController`; only visible+margin pages are (re)loaded on filter changes; eviction iterates a sorted loaded-index set instead of the full collection.
**Benefit:** Instant filter toggles in webtoon mode; smooth scrolling on 5k+ page webtoons.

### IMP-26 — Chapter block cache with invalidation · P2 · Effort S · EPB-05, EPB-28, EPB-16
**Proposal:** LRU cache (3-8 chapters) inside `EpubBook` for `ReadChapterBlocks`, keyed by href; invalidate on `Dispose`; reuse for `ResolveInternalLink`, footnote popups, search re-runs and cover generation.
**Benefit:** Faster chapter revisit, footnotes, search, covers.

### IMP-27 — Background warm-up for TTS voices/outputs · P2 · Effort S · EPB-09
**Proposal:** Prime caches on a background task at app start and after `RefreshVoices`; serve UI from cache; show a loading state.
**Benefit:** No first-open freezes (up to 3 s) in TTS settings/export dialogs.

### IMP-28 — StarDict large-dictionary support · P2 · Effort M · EPB-06
**Proposal:** Build a sparse checkpoint index on first use (decompressed offsets every ~8 MB), or prefer `.dict.dz`; warn when a huge non-dictzip dictionary is selected.
**Benefit:** Responsive lookups on big dictionaries.

### IMP-29 — Random access for evicted solid pages · P2 · Effort L (index) / M (temp cache) · SRC-03
**Proposal:** Build a rel→offset index during the background pass when the archive format permits, or add a bounded on-disk extraction cache for solid archives > N pages; at minimum cache the re-scan result for the previous page.
**Benefit:** Backward navigation in large solid archives becomes O(1) instead of full-prefix decompression per flip.

### IMP-30 — Windows OCR engine caching + fail-fast · P2 · Effort S · SRC-12
**Proposal:** Create the `OcrEngine` once per (language, pass); skip the retry ladder when engine creation failed ("engine unavailable" ≠ "no text found").
**Benefit:** No 6× latency multiplication on guaranteed-failing operations.

### IMP-31 — Cheaper translation progress · P3 · Effort S · SRC-14
**Proposal:** Report only counts during the loop; materialize `PartialText` on demand (or cap the reported tail).
**Benefit:** Removes O(n²) string allocation on long books.

### IMP-32 — Debounce settings persistence in ExportDialogViewModel + batched SetMany · P1 · Effort S · VME-04
**Proposal:** Reuse the proven `ScheduleSaveBookOptions` 300 ms debounce pattern (and/or a batched `SetMany`), or persist on dialog close/export start.
**Benefit:** Smooth slider UX; orders of magnitude fewer DB writes per drag.

### IMP-33 — Field-based equality for WebtoonDrawOperation · P1 · Effort S · UIW-03
**Proposal:** Mirror `ComicDrawOperation.Equals` (bounds, SharedBitmap refs, effect values, preview flag).
**Benefit:** Avalonia can skip re-rendering unchanged webtoon pages — cheap fix for the most-affected mode.

### IMP-34 — Cache SKImage per SharedBitmap · P2 · Effort S · UIW-17
**Proposal:** Lazily create and cache the `SKImage` inside `SharedBitmap` (disposed with the last ref); draw from cache in both canvas controls.
**Benefit:** Removes per-frame allocations during pan/zoom/webtoon scroll.

### IMP-35 — Quantized-width composition cache + off-thread table measurement · P3 · Effort L · UIW-05
**Proposal:** Quantize composition width (e.g., 4 px buckets, stretch the last fragment); pre-warm the cell-width cache during background chapter parsing.
**Benefit:** Fewer full recompositions during resize/scroll; smoother large-EPUB navigation.

### IMP-36 — Minor index coverage · P3 · Effort S
**Proposal:** Add `IX_SessionTabs_FilePath` (used by the thumbnail purge's NOT EXISTS) and a non-Windows `IX_LibraryItemTags_FilePath`.
**Benefit:** Purge/tag deletes stay index-backed as data grows.

### IMP-37 — Long-lived log stream · P3 · Effort S · SVC-06
**Proposal:** Keep the log file open between writes (reopen only on rotation/path change); cache the directory check; consider non-blocking `FlushAsync` for shutdown.
**Benefit:** Removes per-entry syscall churn; bounded shutdown blocking.

### IMP-38 — Localization fallback chain caching · P3 · Effort S · SVC-11
**Proposal:** Precompute the ordered fallback chain once per `SetLanguage`/ctor and iterate directly (no array + LINQ per lookup).
**Benefit:** Removes GC pressure proportional to UI label churn.

---

## 5. Robustness & error handling

### IMP-39 — Surface solid-archive read failures · P1 · Effort S · SRC-01
**Proposal:** Expose `LastSolidReadError` (or an event/flag) through `IComicSource`; log through `LogService` (sources currently only get `Trace`); let exports/UI report "partially readable archive".
**Benefit:** The worst silent failure in the comic path becomes visible.

### IMP-40 — Per-entry fault tolerance in the solid background reader · P1 · Effort S-M · SRC-01
**Proposal:** Wrap `ReadEntryBytes` in try/catch inside `RunSolidBackgroundReader`, complete that page's waiter with null, and continue with `MoveToNextEntry()` when SharpCompress allows recovery.
**Benefit:** One bad entry degrades one page instead of the rest of the book.

### IMP-41 — Per-segment error isolation + failure-aware cache in translation · P1 · Effort S · SRC-05, SRC-13
**Proposal:** try/catch around `TranslateSegment`; emit source text/placeholder for failed segments and continue; don't cache empty results; report failures in progress.
**Benefit:** Whole-book translation survives pathological segments; completed work is never lost.

### IMP-42 — Fail-soft open for corrupt resources · P2 · Effort S · EPB-03
**Proposal:** try/catch `InvalidDataException` in `DetectComicLike`, cover read, and open-time `ReadBytesStatic` call sites; record skipped chapters so the UI can warn.
**Benefit:** Corrupted/partially-downloaded EPUBs still open.

### IMP-43 — Harden malformed-HTML ingestion · P2 · Effort M · EPB-02, EPB-17
**Proposal:** Extend `SanitizeHtmlToXml` (bare-`&` escaping, auto-closing of `<p>`/`<li>`/`<br>`, dropping stray `<` text); add a chapter-level "parser used" flag so the UI can signal degraded rendering; cap the MD HTML-block scan.
**Benefit:** Significantly better fidelity on real-world converted EPUBs (frequently not well-formed XML).

### IMP-44 — Diagnostics for model/charset/shape mismatches · P2 · Effort S · SRC-04, SRC-11
**Proposal:** Warn when detector output dims don't match the expected probability map, when `numClasses > charset.Count + 1`, and when a recognizer has an empty charset; treat empty charset as a hard failure.
**Benefit:"** "No text found" stops being a dead end.

### IMP-45 — Dialog-target capture for adjacent/continue flows · P1 · Effort S · VMR-06, VMR-08
**Proposal:** When raising `IsAdjacentComicDialogOpen`/`IsContinueDialogOpen`, store the owning tab + reader reference; on confirm, re-validate (`Tabs.Contains`, `ReferenceEquals`) exactly as `OpenAdjacentComicAsync` already does; block tab shortcuts while a modal prompt is open (or make prompts truly modal).
**Benefit:** Eliminates wrong-tab replacement; dialogs become what they look like.

### IMP-46 — Pagination version token + TTS snapshot safety · P2 · Effort M · VME-15
**Proposal:** Increment `_paginationVersion` in `RebuildPagination`; `SpeakVisibleBlock` falls back to snapshot-based speaking instead of returning silently when the visible index is stale.
**Benefit:** Removes the silent-permanent-stall failure mode on resize during read-aloud.

### IMP-47 — Unify dictionary speech with narration bookkeeping · P2 · Effort S · VME-02
**Proposal:** Route `SpeakDictionaryWord` through the serial-incrementing path (or disable it while `IsTtsPlaying`).
**Benefit:** Read-aloud and dictionary coexist without corrupting each other.

### IMP-48 — Fix bookmark-at-top navigation · P2 · Effort S · VME-03
**Proposal:** Accept `PageInChapter >= 0` in scroll mode (navigation already handles index 0).
**Benefit:** No dead bookmarks.

### IMP-49 — Cancel support for the loading overlay · P1 · Effort S (UI) / M (plumbing) · UIW-01
**Proposal:** Escape/Cancel button → `CancelLoadingCommand` with `CancellationToken` plumbed into load operations.
**Benefit:** Removes the "input-dead until VM finishes" failure mode.

### IMP-50 — History stack recovery on failed navigation · P2 · Effort S · VML-05
**Proposal:** On `TryNavigate` failure, re-push the target (or keep a small "recently failed" list); optionally auto-advance to the next valid back entry.
**Benefit:** Navigation history stays trustworthy after external file-manager activity.

### IMP-51 — Non-destructive plugin swap · P2 · Effort S · SVC-10
**Proposal:** Rename-swap (old→temp, stage→dest, delete temp, restore on failure) and/or adopt leftover stage directories at startup.
**Benefit:** No data-loss window when updating dictionaries.

### IMP-52 — Keep session and library consistent on destructive ops · P1 · Effort S · BOOT-09
**Proposal:** On `ClearAll`/`Remove`, delete or demote (`AddToLibrary=0`) matching `SessionTabs` rows in the same transaction.
**Benefit:** Destructive library operations behave as users expect (no ghost refills).

### IMP-53 — Align settings null semantics & flush ordering · P3 · Effort S · BOOT-13
**Proposal:** `Set(null)` → DELETE row (mirroring `SaveAll`); call `FlushPendingSliderSaves()` inside `SaveAllOnShutdown` before `SaveAll` to make ordering explicit.
**Benefit:** One obvious contract for settings persistence.

### IMP-54 — Support multiple CLI file arguments · P3 · Effort S · BOOT-15
**Proposal:** Resolve all valid args and open each in a tab during session init; log ignored args otherwise.
**Benefit:** Drag-multiple-files and shell invocations work as users expect.

### IMP-55 — Progress + cancellation for library import · P2 · Effort M
**Problem:** `AddFolderToLibraryAsync` opens every archive sequentially with no progress text and no cancel — minutes of silence on large folders.
**Proposal:** Reuse the status-property pattern; add a CTS + Cancel button; report `i/N` progress.
**Benefit:** Long imports become observable and abortable.

### IMP-56 — Export robustness polish · P2 · Effort S · EPB-08, EPB-10, EPB-11
**Proposal:** Derive file layout from `ChapterIndices.Count > 1` instead of `IsWholeBook`; separate failure counters from "empty"; fix chunk positioning in `GetWavDurationMs`.
**Benefit:** Honest progress/result reporting and a safe public export API.

### IMP-57 — Sweep orphaned batch-export temp files · P3 · Effort S · VME-14
**Proposal:** Delete `*.tmp_*` older than N hours in the output folder on `Open()` (or write temps to a dedicated subfolder cleared wholesale).
**Benefit:** Clean output dirs after crashes.

### IMP-58 — Localize chapter-load HUD + surface annotation-load faults · P2 · Effort S · VME-06, VME-08
**Proposal:** Add an `epub.chapterLoadFailed` localized key (exception detail stays in the log); log `LoadAnnotations` faults and optionally notify.
**Benefit:** Consistent localization; diagnosable annotation panels.

---

## 6. Security & trust boundaries

### IMP-59 — Centralize the bounded-decode helper · P2 · Effort S · SVC-09
**Proposal:** One `ComicSourceHelpers.TryDecodeBounded(byte[])` (DecodeBounds + pixel limit + optional byte cap) used by `PlatformService.ConvertToPng`, the clipboard decodability check, and any future image entry point, so SEC-02 cannot be bypassed by a new caller.
**Benefit:** Closes the clipboard OOM vector structurally.

### IMP-60 — Provenance sidecars for plugins · P1 · Effort S · SVC-01, SVC-02
**Proposal:** Write a `.sha256` sidecar after every verified download; on "install" with an existing file, verify against the sidecar (or catalog hash) instead of trusting `length > 0`; pin SHA-256 for released dictionary versions where artifacts are tag-pinned.
**Benefit:** Integrity coverage completes; users get a "verify integrity" action for free.

### IMP-61 — Reject UNC in IPC and backup paths · P1 · Effort S · SVC-04, SVC-07
**Proposal:** A single shared guard (`IsLocalPath(path)`) used by `IsAcceptablePayloadPath`, the App IPC handler, and backup import; skip network paths in `RegenerateCoversAsync`. Optionally make the pipe name non-deterministic per launch.
**Benefit:** Closes the NTLM-leak scenario in both places.

### IMP-62 — ResolveSafeExtractPath hardening · P3 · Effort S · SVC-03
**Proposal:** Check `:` (and `IsSafePathSegment` validity) for *every* segment, not just `segments[0]`.
**Benefit:** Consistent rejection of NTFS ADS vectors.

### IMP-63 — Model integrity re-verification · P2 · Effort S-M · SRC-24
**Proposal:** Re-hash discovered OCR/translation files against catalog SHA-256 on load failure or user request ("verify integrity" action).
**Benefit:** Disk corruption/tampering detected instead of loaded.

### IMP-64 — Unify file-share and ComicInfo policies across sources · P3 · Effort S · SRC-06, SRC-07
**Proposal:** One helper for `ComicInfo.xml` lookup (root-first, then any-depth) and a single `FileShare` constant (`Read | Write | Delete`) for all sources holding handles.
**Benefit:** Consistent metadata behavior; open comics remain movable/deletable.

### IMP-65 — Highlight range normalization · P3 · Effort S · SVC-08
**Proposal:** Clamp `EndBlockIndex` in `ReadBackup` (`< BlockIndex` → `BlockIndex`; `< -1` → `-1` or drop) so the DB never receives impossible ranges.
**Benefit:** Corrupt backups can't persist broken highlights.

---

## 7. UX, accessibility & localization

### IMP-66 — Unified dialog shell component · P2 · Effort M · UIW-02, UIW-10
**Proposal:** One `DialogShell` styled control (scrim brush resource + `MaxHeight` bound to host + optional internal ScrollViewer) used by all overlay dialogs.
**Benefit:** Consistent theming; fixes min-window clipping once; one place for Escape/backdrop behavior.

### IMP-67 — Escape handling for all sub-panels and dialogs · P2 · Effort S · UIW-15
**Proposal:** `OnKeyDown` Escape handlers (or a small `EscapableOverlay` attached behavior) for BatchExportDialog panels and any view-hosted modal lacking them.
**Benefit:** Keyboard parity with the Window-based dialogs.

### IMP-68 — Theme resources for scrims, status colors, night filter · P2 · Effort S · UIW-10
**Proposal:** Add `OverlayScrimBrush`, `ErrorBrush`, `WarningBrush`, `NightFilterBrush` to both light/dark themes; replace the 12+ hardcoded literals; keep one canonical scrim alpha.
**Benefit:** Light-theme correctness and future palette work without touching views.

### IMP-69 — Bind reset tooltips to VM defaults · P3 · Effort S · UIW-11
**Proposal:** Expose `*Default` properties (or a `ResetTo` message) and bind `ToolTip.Tip` to them; verify the `_export` suffix watermark is intentional.
**Benefit:** Tooltips can never drift from actual reset values.

### IMP-70 — Localize remaining log/diagnostic strings · P2 · Effort S · UIW-12(3), VME-06
**Proposal:** English (or locale-keyed) messages for logs and HUDs: EpubReaderView.axaml.cs:1662/1869/2153, EpubBlockRenderer.cs:230/441, LibraryView.axaml.cs:200/227, EpubBook.cs:251, Fb2Parser.cs:112, CbzExportService.cs:68/106/188, OcrModelCatalog.cs:64. Also: add a user-chosen translation target (instead of UI language) and a one-time consent note for sending selected text to third-party URLs.
**Benefit:** Consistent support/triage across locales; better translation privacy posture.

### IMP-71 — Inline image ordering in paragraphs · P2 · Effort M · EPB-29
**Proposal:** Emit blocks while walking children in document order (interleave inline images as `Image` blocks between text runs).
**Benefit:** Faithful rendering of illustrated paragraphs.

---

## 8. Maintainability & hygiene

### IMP-72 — Packaging hygiene · P3 · Effort S · BOOT-10, BOOT-11, BOOT-12
**Proposal:** Condition the createdump-deletion target on Windows RIDs; move to stable `e_sqlite3` (or document the pre-release pin); align manifest identity with the assembly name and add `longPathAware` + PerMonitorV2 DPI sections.
**Benefit:** Correct crash diagnostics on all platforms; reproducible dependency graph; better Windows path/DPI behavior.

### IMP-73 — Piper preparation correctness & tests · P2 · Effort M · EPB-07, EPB-22, EPB-23
**Proposal:** Emit all phoneme entries (drop the single-rune filter); key `.prepared` dirs by content length+mtime (or hash); per-voice construction gate; unit tests for the ONNX protobuf scanner with synthetic files.
**Benefit:** Fewer "voice not loading" support cases.

### IMP-74 — Extract shared comic-export option mapping · P3 · Effort M · VME-18
**Proposal:** Single `ComicExportFormat` mapper (index ↔ name ↔ default quality ↔ scale-mode handling) shared by ExportDialogViewModel and BatchExportViewModel; fix stale comments.
**Benefit:** One place to change; comments can't drift.

### IMP-75 — Shared path comparer & disposed-guard sweep · P2 · Effort S · VML-07, VML-08
**Proposal:** Introduce `LibraryPaths.Comparer` (OrdinalIgnoreCase on Windows, Ordinal elsewhere) used by VM and repo layers; add the `_disposed` guard to Explorer's loc handler; grep for other unguarded handlers.
**Benefit:** Cross-platform correctness and uniform lifecycle safety.

### IMP-76 — ReaderViewModel small hardening batch · P2 · Effort S · VMR-01, VMR-10, VMR-13, VMR-14, VMR-15, VMR-17, VMR-18, VMR-23
- Reset corrupt banner before the webtoon branch (VMR-01).
- Clear `_guidedTtsActive` before disposing its CTS (VMR-13).
- Snapshot translation target before the block loop (VMR-14).
- Pass `LogService` to `PageCacheManager` and the OCR factory (VMR-15).
- History registration for restored tabs; null-guard `SelectTab` (VMR-17/18).
- Make Explorer ownership transfer explicit (VMR-10).
- Single source of truth for guided TTS delays (VMR-23).
**Benefit:** A pile of one-to-three-line fixes removing latent crash/leak paths.

### IMP-77 — Documentation nits (keep verified facts on record) · P3 · Effort S
- One-line comment at `EpubExportService.SanitizeXml` L372 recording that the `IsXmlSurrogatePair(low, high)` argument order is correct per the BCL — so it is not "fixed" into a real bug later.
- Simplify the dead ternary in `PlatformService.DibToSKBitmap` L719 (`headerSize == 40 ? 40 : 40` → `40`).
- Fix the `_relToQueues` comment (Ordinal vs OrdinalIgnoreCase — SRC-09) while there.

---

## 9. Summary matrix

| Category | Proposals | P1 | P2 | P3 |
|---|---|---:|---:|---:|
| Architecture & modularity | 10 (IMP-1…10) | 2 | 2 | 6 |
| Concurrency / resources / lifecycle | 10 (IMP-11…20) | 3 | 5 | 2 |
| Performance | 18 (IMP-21…38) | 4 | 7 | 7 |
| Robustness & error handling | 20 (IMP-39…58) | 4 | 12 | 4 |
| Security & trust boundaries | 7 (IMP-59…65) | 2 | 2 | 3 |
| UX / accessibility / localization | 6 (IMP-66…71) | 0 | 5 | 1 |
| Maintainability & hygiene | 6 (IMP-72…77) | 0 | 2 | 4 |
| **Total** | **77** | **15** | **35** | **27** |

**Effort distribution:** S ≈ 45 · M ≈ 20 · L ≈ 12.

**Cross-cutting themes:**
1. *Silent failure is the dominant risk class* — SRC-01, SRC-05, VME-08, VMR-02/09, VML-09, VME-12 all share the pattern "exception swallowed or unobserved → feature quietly degrades". IMP-16/18/39/40/41/44 attack it from every angle.
2. *UI-thread blocking on the mutation path* — VML-01, VMR-03/04, VME-04, EPB-09, UIW-05. IMP-21/24/32/27/35 + the existing debounce patterns are the remedy; the codebase already contains every building block needed.
3. *The big refactors (IMP-3/4/5) are prevention, not cure* — schedule them after the P1/P2 fixes so the bug classes stop regenerating while they're in flight.

---

## Appendix — Traceability: analyzed files (135 files, 74,386 lines)

All source files underlying these proposals were read completely (100% coverage, static analysis only). Full per-file line counts:

| Module area | Files | Lines |
|---|---:|---:|
| Root & project (App.axaml/.cs, app.manifest, csproj, Program.cs) | 5 | 442 |
| Assets\Locales (6 locales × 788) | 6 | 4,728 |
| Controls | 4 | 3,162 |
| Data | 9 | 2,874 |
| Models | 6 | 678 |
| Services (core) | 17 | 7,092 |
| Services\Epub | 16 | 10,844 |
| Services\Ocr | 7 | 2,832 |
| Services\Sources | 13 | 1,800 |
| Services\Translation | 5 | 1,977 |
| Styles | 1 | 234 |
| ViewModels | 18 | 20,208 |
| Views (incl. Helpers) | 28 | 17,317 |
| **Total** | **135** | **74,386** |

Per-file detail (135 entries with exact line counts) is reproduced in `qwen4.mxfp8-report-tecnico.md` Appendix A and `qwen4.mxfp8-report-bugs.md` Appendix.

*End of improvement proposals.*