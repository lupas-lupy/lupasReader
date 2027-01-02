# LupasReader — Improvement Proposals

**Scope:** same 128 files / 69,649 lines under `src/LupasReader` analysed in the technical report and the defect catalog. Each proposal gives the pattern behind the change, the concrete code anchor, and cost / benefit / risk. Defect IDs (`SH-*`, `CM-*`, `EP-*`, `AU-*`, `OC-*`, `TR-*`, `DA-*`, `LI-*`, `EX-*`, `SE-*`, `BX-*`) refer to `qwen3.8.flash.next.iq3-report-bugs.md`.

**Effort scale:** S = ≤ 1 dev-day, M = 2-5 dev-days, L = 1-2 dev-weeks, XL = refactor across subsystems (> 2 weeks).

---

## 1. Why these proposals and not others

Three structural observations shape the list:

1. **The architecture is a singleton graph with no ownership boundaries.** Every service and every ViewModel is registered as a singleton (`App.axaml.cs:204-238`), the ViewModels are rooted for the process lifetime, and disposal is either absent (`LibraryViewModel`) or unordered (`App.axaml.cs:58` vs `:167`). Almost every leak in the defect catalog (`SH-01`, `LI-01`, `EP-03`, `DA-06`) is a consequence of this one decision, so fixing it once removes a class of bugs rather than an instance.
2. **The I/O discipline is inconsistent.** The SQLite layer is fully synchronous from the repository's point of view (`LibraryRepository.cs`, `SettingsRepository.cs`) while the OCR/TTS/translation layers are correctly async. Every UI stall in the catalog (`LI-05`, `SH-13`, `EX-02`, `EP-01`, `AU-09`) comes from a synchronous path reached from the dispatcher, not from a missing feature.
3. **Caches have no policy.** Nine caches exist (`PageCacheManager` raw+processed, `ThumbnailCache` table, `ExplorerCovers` table with a prune counter, `_searchPlainTextCache`, `_sizeCache`/`_infoCache`, translation `_loaded`, OCR session pool, cover bitmaps in card VMs, `ModelLocks`) and exactly one of them has an eviction rule. The multi-GB growth findings (`CM-03`, `LI-03`, `LI-04`, `EP-02`, `DA-03`) are all the same missing policy.

So the highest-value changes are *convergence* changes: pick one policy and make every site follow it. Proposals below are ordered by that logic, not by file order.

---

## 2. Structural proposals

### IMP-01 · ViewModel ownership and disposal graph
**Anchor:** `App.axaml.cs:204-238`, `MainWindowViewModel.cs:1953`, `LibraryViewModel.cs:753-768`, `MainWindow.axaml.cs:99-289`
**Change:** introduce a short-lived scope for per-tab objects (reader VM, EPUB VM, view, comic source, TTS/player chain) resolved from a keyed factory instead of the root container; keep only `LibraryViewModel`, `ExplorerViewModel`, `SettingsViewModel`, `ShortcutService` and the data layer in the root. Give the root container an explicit ordered shutdown: `Tabs → open dialogs → per-tab VMs → services → repositories → AppDatabase`.
**Cost:** L
**Benefit:** closes `SH-01` (window + visual tree retained by singleton VM lambdas), `LI-01`, `EP-03`, `SH-05`, `EX-08`, `LI-10`, `CM-10`; makes "close a tab and free its memory" a testable behaviour rather than a hope.
**Risk:** ordering bugs during shutdown (the current code already relies on idempotent `Dispose` guards — `SingleInstanceService.cs:246-247`); dialogs that resolve services after close would start failing fast, which is the desired outcome but can look like a regression. Mitigate by adding one integration test that opens/closes 20 tabs and asserts the working-set drop.

### IMP-02 · Event-subscription convention (anonymous → named, symmetric)
**Anchor:** `MainWindow.axaml.cs:99,114,193,201,209,217,232,289` (zero `-=` sites), `EpubReaderView.axaml.cs:251`
**Change:** a house rule — *every* subscription in a view code-behind is a method reference (`_vm.PropertyChanged += OnVmChanged;`) with the matching `-=` in the detach/`Closed` handler; a `SubscriptionTracker` helper for the handful of VM-to-view delegates (`PageHeightMeasurer`, `ReadCurrentScrollOffset`) that clears all of them in one call.
**Cost:** S
**Benefit:** the cheap half of IMP-01; makes grep-verifiable compliance (`+=` count == `-=` count) a reviewable invariant; kills `SH-01`, `EP-03`, `SH-15`.
**Risk:** very low; only shutdown-path code changes.

### IMP-03 · Decompose the god ViewModels
**Anchor:** `ReaderViewModel.cs` (4403 lines), `ExplorerViewModel.cs` (3213), `LibraryViewModel.cs` (2656), `MainWindowViewModel.cs` (2005), `EpubReaderViewModel.cs` + 5 partials
**Change:** split along the axes the partial files already reveal. `ReaderViewModel` → `PageNavigator` (index/geometry/webtoon offset), `ThumbnailFeed`, `OcrTtsController`, `CropController`, `SessionPersister`. `ExplorerViewModel` → `DirectoryEnumerator` (the `_allFilesInDir`/`FileSystemWatcher` half, `:2873-2954,3030-3051`), `SortAndFilter`, `Recents`/`Navigation` stacks. `LibraryViewModel` → `LibraryQuery` (filter+sort+snapshot), `CoverLoader`, `CollectionEditor`. Keep the VMs as thin coordinators.
**Cost:** XL (do it as 5 independent L-sized slices, one per VM)
**Benefit:** each of the concurrency defects in this area (`EX-01`, `LI-06`, `LI-07`, `CM-10`, `SE-06`) is only fixable when the mutable state is inside a type small enough to reason about; testability (no test project exists today for these files); the file-size hotspot itself.
**Risk:** behaviour drift during moves. Mitigate by extract-only commits (no logic edits in the same commit) plus the defect catalog as a regression checklist per slice.

### IMP-04 · Single-source state for cross-VM flows (settings, shortcuts, library)
**Anchor:** `SettingsViewModel.cs:342-1082`, `ShortcutService.cs:364-378`, `LibraryViewModel.cs:1660-1688`
**Change:** one `SettingsWriter` with `using var _ = writer.SuppressFor(bulkChange)` semantics instead of the six manual `_suppressSave` pairs; one `ShortcutStore` with an immutable snapshot record type (`record ShortcutSnapshot(ImmutableArray<Binding>)`) swapped atomically into the dispatcher's fast path; one `LibraryWriteQueue` that every mutation must enter (replacing `_pendingWriteTask = …` at `:2633`).
**Cost:** M
**Benefit:** deletes `SE-02` (settings silently stop persisting after one throw), `LI-06`, `LI-07`, `SH-14`; the immutable snapshot also removes the per-keypress `if` chain (`MainWindow.axaml.cs:828-1573`).
**Risk:** medium — settings writes are the most user-visible surface; cover with a round-trip test per setting key.

### IMP-05 · Data layer: unit of work + numbered migrations
**Anchor:** `AppDatabase.cs:81-89` (connection-per-call + PRAGMs), `:309-371` (`sqlite_master` sniffing), no `user_version`, no FK
**Change:** (a) a scoped `UnitOfWork` holding one connection and one transaction for multi-statement operations, with the repository taking it as a dependency; (b) `PRAGMA user_version` stamped at first boot, then a numbered migration table (`(int Version, string Up)`) run in one immediate transaction, replacing ad-hoc `EnsureColumn`/`EnsureTable` calls; (c) indexes for the observed sort paths (`Library.LastOpenedUtc`, `ExplorerCovers` prune bookkeeping).
**Cost:** M (b) + S (a, c)
**Benefit:** removes `DA-06` (startup write lock, partial-schema risk), `D2` (schema drift), `DA-16` (N+1 cascades and unindexed sorts), `D5`; makes future schema changes an append-only, reviewable list instead of a re-scan.
**Risk:** migration bugs are the worst kind. Mitigate: run the migration set against a copy of the real library DB in a test fixture before shipping, keep `Initialize` idempotent, never remove a version row.

### IMP-06 · Cache policy instead of nine ad-hoc caches
**Anchor:** `PageCacheManager.cs:19-22,305-310`, `ThumbnailCacheRepository.cs:29-49`, `EpubReaderViewModel.Search.cs:33,52`, `OnnxTranslationService.cs:368-380`, `PiperVoiceDiscovery.cs:138`, `LibraryViewModel.cs:564`
**Change:** one `BoundedCache<T>` with a **byte budget** (`MaxBytes` computed from an estimated entry weight, `evict-oldest`), and a single process-wide budget (`MemoryBudget`) shared by the comic page caches, cover bitmaps, translation models and OCR tensors. Add `UpdatedUtc` to `ThumbnailCache` so the table can be pruned like `ExplorerCovers`.
**Cost:** M (one shared component) + S per call site
**Benefit:** `CM-03`, `CM-11`, `LI-03`, `LI-04`, `EP-02`, `DA-03`, `DA-04`, `TR-01` all vanish with one component; the settings-driven `PrecachePages` becomes safe at its documented maximum.
**Risk:** eviction of a *needed* entry (a page currently on screen). Guard with ref-counting on page bitmaps — the `SharedBitmap` discipline already in place (`SharedBitmap.cs:47-79`) is the right mechanism; reuse it rather than adding a new lifetime type.

### IMP-07 · Async discipline rule, enforced
**Anchor:** `LibraryViewModel.cs:917`, `ShortcutService.cs:22,364`, `ExplorerViewModel.cs:2891-2954`, `TtsService.cs:447-455,512`, `HybridOcrService.cs:29`, `SherpaTtsService.cs:524,547,651`, `OnnxOcrService.cs:492-516`
**Change:** three house rules: (1) no `*.Result`, `.Wait()`, `.GetResult()` under `src/LupasReader` except in `Program`/`App` shutdown paths (enforceable with a Roslyn analyzer or an `AGENTS`-style review check); (2) every repository call reachable from a command has an `Async` twin, and the sync twin is internal-only; (3) every long operation takes a `CancellationToken` and links it to the native terminate hook (already proven at `OnnxTranslationService.cs:349,358-365`).
**Cost:** M
**Benefit:** removes `LI-05`, `SH-13`, `EX-02`, `EX-03`, `LI-08`, `EP-01` (partly), `AU-09`, `AU-16`, `OC-01`, `OC-02` (the cancellation half), `XX-03`; makes "cancel this OCR/translation" mean cancel, not "wait up to 120 s".
**Risk:** low-moderate. The `Dispatcher` re-entrancy class becomes visible once blocking calls disappear, so pair this with the busy-state fix (IMP-13).

### IMP-08 · Replace the two-state model discovery with a prewarm service
**Anchor:** `OcrModelDiscovery.cs:108-169`, `TranslationModelDiscovery.cs`, `PiperVoiceDiscovery.cs:138-283`, `SherpaTtsService.cs:112-150,194`
**Change:** one `ModelInventoryService` (singleton) that warms the file scans during idle after boot, caches the result for the process, and offers an async `GetInventoryAsync` API; the voice/model lists then feed the settings pages without re-scanning. Add the LRU lease pool that translation already lacks (`TR-01`, `AU-17`).
**Cost:** M
**Benefit:** `CM-04`, `AU-09`, `AU-16`, `AU-17`, `OC-01`, `SE-08`, `OC-05` (ranking lives in one place), and removes the double-load cold-start race (`OC-06`).
**Risk:** low. Keep the current synchronous fallback for the settings UI so behaviour cannot regress.

---

## 3. Subsystem proposals

### IMP-09 · Comic sources: stop re-decompressing solid archives
**Anchor:** `SharpCompressComicSource.cs:307-375,386-387,467-471`, `ZipComicSource.cs:135-138`
**Change:** (a) when the solid sequential reader evicts entries, drain **all** currently-needed indices in one pass instead of one; (b) size the solid cache from the archive's total uncompressed size (available from the RAR header) instead of a fixed 256 MB; (c) answer dimension-only queries from the entry's first ≤64 KB header (`SKCodec` bounds, then `_infoCache`) instead of decompressing the page.
**Cost:** M
**Benefit:** `CM-02` (near-quadratic scroll on large `.cbr`), `CM-05`; the webtoon fast-scroll path becomes linear, which is what that mode needs.
**Risk:** medium — the solid-reader state machine is the subtlest code in the comic path (`:278-287,417-423`). Keep the existing waiter protocol untouched and change only the eviction batch and the sizing input.

### IMP-10 · Thumbnail cache read/write symmetry
**Anchor:** `ReaderViewModel.cs:80-114,110`, `ThumbnailCacheRepository.cs:17,29-49`
**Change:** route the disk-cache read through the same `_thumbLoadGate`, and on a decode failure delete the row and fall through to the full decode path; move saves onto a single writer task instead of holding one of 3 permits.
**Cost:** S
**Benefit:** `CM-01` (a corrupt row is self-healing instead of permanently poisoning a library row), `CM-13`; makes the SQLite write path single-threaded by construction.
**Risk:** very low.

### IMP-11 · Library view: diff-patch + cover cache + async snapshot
**Anchor:** `LibraryViewModel.cs:1096,1114-1115,1138-1140,1261-1275,564,917,1107,1117-1136`
**Change:** replace `DisplayItems.Clear()` + rebuild with a keyed diff (add/remove/move by path, reuse existing card VMs), a per-path bounded cover LRU decoded at the render width (not 600 px), and `ApplyRefreshSnapshotAsync` on every mutation path; keep selection across refreshes.
**Cost:** L
**Benefit:** `LI-02`, `LI-03`, `LI-04`, `LI-05`, `LI-08` — search-as-you-type stops restarting image decodes, selection survives, and typing stops blocking the UI. This is the single largest UX improvement in the list.
**Risk:** medium-high; collection views and sorting comparators interact with the diff. Land it behind one flag and verify with a 5 000-item fixture.

### IMP-12 · EPUB pagination off the dispatcher
**Anchor:** `EpubReaderViewModel.cs:927-979`, `EpubReaderView.axaml.cs:251`, `EpubBlockRenderer.cs:175-195`
**Change:** compute pagination with `TextLayout` measurements on a worker thread (no control realization), cache per-block heights keyed by (font, width, scale), and keep the existing throttle/coalescing (`:949-979`); the measurer delegate is then a pure measurement function, not a visual-tree call.
**Cost:** L
**Benefit:** `EP-01`, `EP-04`, `EP-05`, `EP-08` — resize and settings changes stop freezing; re-anchoring stops re-deriving plain text per block.
**Risk:** high — text metrics differ subtly between control-based and layout-based measurement. Mitigate with a comparison harness that diffs page boundaries against the current algorithm on a corpus of sample EPUBs before switching over.

### IMP-13 · Busy-state and cancellation UX (app-wide)
**Anchor:** `LibraryViewModel.cs:926` (no indicator on sync refresh), `MainWindow.axaml.cs:155`, `AudioExportWindow.axaml.cs:29-36`, `EpubReaderViewModel.Tts.cs:811-855`, `SherpaTtsService.cs:559-573`, `ReaderViewModel.cs:3339-3343`
**Change:** a small `AsyncCommandBase` that sets a busy flag, disables re-entry, reports progress, and guarantees a terminal completion event; TTS/OCR contract `Speak`/`Recognize` always emit completion (success, cancellation or failure) — the auto-advance chain must not be able to hang.
**Cost:** M
**Benefit:** `AU-04`, `CM-06`, `CM-07`, `EP-07`, `LI-05`, `SH-03`, `AU-10`; removes an entire class of "stuck spinner / stuck TTS / stuck auto-scroll" reports.
**Risk:** low; the contract change is additive.

### IMP-14 · Audio export pipeline: bounded and streaming
**Anchor:** `AudioExportService.cs:351,462-497,832-876,945-971`, `SherpaTtsService.cs:335-339,840-863`
**Change:** delete each chapter WAV immediately after its concat step, prefer a stream/segment concat (AAC-in-ADTS or per-segment M4A concat) over keeping full WAVs, preflight the estimated output size (>4 GiB → RF64 or segmented output), and probe `ffmpeg -version` before executing a PATH-resolved binary.
**Cost:** M
**Benefit:** `AU-06` (multi-GB temp for whole-book exports), `AU-07` (hours of synthesis discarded), `AU-11`, `AU-12`; the current `-c:v copy` cover embedding is correct and stays as-is.
**Risk:** medium for the concat change; keep the existing merge path as a fallback switch.

### IMP-15 · ONNX runtime resource reuse
**Anchor:** `OnnxOcrService.cs:714,748,768,959`, `OnnxTranslationService.cs:481,526,564,963-990`, `WindowsOcrService.cs:267,214-225`
**Change:** pool `DenseTensor<float>` backing buffers per input shape, reuse the preprocessing canvas per session, cache the WinRT `OcrEngine` per language tag, slice logits to the last position when no cache is available, read `forced_bos_token_id` from model config and push it, and add a `no_repeat_ngram_size` guard instead of only the 12-repeat heuristic.
**Cost:** M
**Benefit:** `OC-03` (≈15 MB into the LOH per OCR call), `OC-09`, `TR-02`, `TR-03`, `TR-04`; the LOH pressure is the main GC reason for stutter during OCR-driven page turns.
**Risk:** medium for the decode changes — validate output quality against a corpus (the same corpus used by IMP-12) before merging; keep tensor pooling behind a per-instance switch since shapes vary.

### IMP-16 · Installer/upgrade atomicity for plugins and dictionaries
**Anchor:** `PluginDownloadService.cs:288-290,656,689,710,318-351,60`
**Change:** rename-aside → stage-in → delete-aside only on success; reject NTFS alternate-data-stream entries and reserved device names in extraction; cap JSON bodies through the existing bounded-copy helper; add a stall watchdog on streamed bodies; carry method+content+headers correctly on redirect hops or reject non-GET redirects.
**Cost:** S
**Benefit:** `DA-07`, `DA-08`, `DA-09`, `DA-10`, `DA-11`; the app never ships without a working dictionary install after a failed update.
**Risk:** very low; the SHA-256 pinning and HTTPS enforcement already in place are unchanged.

### IMP-17 · Backup/restore contract consistency
**Anchor:** `LibraryBackupService.cs:118-140,303-319,426,601-686`, `LibraryRepository.cs:981-1001`
**Change:** share the 64 MiB cap in both directions (or drop it and stream), write with `Utf8JsonWriter` to a stream instead of `Serialize` to a string, stop deleting `SessionTabs` during restore, and extract the tag/import/export helpers into one shared service so repository and backup service use the same code.
**Cost:** S-M
**Benefit:** `DA-04` (export produces an unimportable file), `DA-05`, `DA-18`, plus a smaller export peak-memory profile.
**Risk:** very low; add an export→import round-trip test as the acceptance criterion.

### IMP-18 · Shortcuts: table-driven dispatch and one scope model
**Anchor:** `ShortcutService.cs:138-355`, `MainWindow.axaml.cs:828-1573,165-188,1388`
**Change:** generate the dispatch table from `ShortcutDefinitions` (replacing the ~700-line handler chain), enforce `Scope` inside the dispatcher (not only in conflict detection), register `Alt+Left` as a real action, delete the dead bubble-down copy, add `try/finally` around capture state, strict enum parsing for persisted modifiers (`Enum.TryParse` numeric-tolerant at `:144`), and prune dead rows on `Load`.
**Cost:** M
**Benefit:** `SH-14`, `SH-15`, and ~25 of the Low shell items; every shortcut bug reported becomes a data edit rather than a code edit.
**Risk:** medium — keyboard handling regressions are user-visible; drive from the existing conflict UI as a test surface.

### IMP-19 · Localization and globalization correctness
**Anchor:** `LocalizationService.cs:86-92,115,127`, `LocalizationService` fallback chain `:120-128`, `SettingsViewModel.cs` Spanish exception strings, `PdfExportService.cs:353-359`, `LocalizationService.cs:161` log timestamps, `ReaderViewModel.cs:1556`, `OcrTextPostProcessor.cs:127`
**Change:** log on key miss, format arguments with `CultureInfo.InvariantCulture` (or align `CurrentUICulture` with the chosen language), keep `ToString` overloads for numeric UI values, and add a startup self-check that asserts every key referenced in XAML/VMs exists in the primary culture file (the reflection JSON load at `:71` already gives the key set). Replace `ex.Message` surfaces with resource keys, and format PDF xref tokens invariantly (they already are, but the culture-fragile `:D10` shape deserves an explicit invariant guard).
**Cost:** S
**Benefit:** `SH-16`, `SH-17`, `CM-09`, `BX-03`, `BX-05`, `OC-08`; and a missing translation becomes a visible diagnostic instead of a raw dotted key in the UI.
**Risk:** negligible; the self-check can start as a warning-level diagnostic.

### IMP-20 · Manifest and packaging posture
**Anchor:** `app.manifest:1-9`, `LupasReader.csproj:24-25,57-59`
**Change:** add `<dpiAwareness>PerMonitorV2</dpiAwareness>` and `<longPathAware>true</longPathAware>`; document the ffmpeg asset copy rule rather than relying on the conditional `Assets/Tools/ffmpeg.exe` item; keep the `RemoveCreatedumpFromPublish` target.
**Cost:** S
**Benefit:** `SH-18`; correct bitmap scaling on mixed-DPI setups and >260-char path support, which comic/audiobook libraries often need.
**Risk:** low but real — PerMonitorV2 changes measured sizes in code paths that hardcode pixel constants (`ReaderView.axaml.cs:864,570,551`), so pair with IMP-21.

### IMP-21 · Replace magic pixel constants with layout-derived values
**Anchor:** `ReaderView.axaml.cs:864,570,551`, `EpubBlockRenderer.cs:988`, `ColorSwatchButton.cs:113`
**Change:** read gap/margin/viewport thresholds from the layout source (a shared constant set or the panel's computed values), and make anchor identity (highlight index/char offsets) a stable ordinal + text hash pair.
**Cost:** S-M
**Benefit:** `CM-17`, `EP-06`, `SE-07`, `CM-15`; removes the DPI and font-scale sensitivity that makes webtoon offsets and annotation anchors drift.
**Risk:** low.

### IMP-22 · Startup: prewarm and lazy-resolve
**Anchor:** `App.axaml.cs:42-58`, `MainWindow.axaml.cs:37-40`, `MainWindowViewModel.cs:415-425`, `Program.cs:17-18`
**Change:** resolve heavy services lazily (OCR inventory, TTS factory, model discovery, thumbnail purge) and run the cheap ones on a post-shown idle tick; register crash handlers before the container is built with a deferred logger; make `--reset` on a second instance actually work via a `__RESET__` IPC token.
**Cost:** S
**Benefit:** `SH-06`, `SH-07`, `CM-04`, `AU-16`, `SE-08` and a measurable cold-start reduction (the two biggest UI-thread consumers at boot are voice enumeration and recursive model scans).
**Risk:** very low; keep an explicit `await Prewwarm()` gate for the features that need the inventory, so first-use is still correct.

### IMP-23 · Test seams and targeted test coverage
**Anchor:** `MainWindow.axaml.cs:792`, `OnnxOcrService.cs:473-518`, `LibraryRepository.cs:822`, no test project in the tree
**Change:** delete or gate test-only hooks behind `#if DEBUG` (`DispatchKeyDownForTest`, `TryRunWithTimeout`, `GetSubtreeIdsForTest`), then add three cheap suites against pure code: (1) natural sort + library query semantics, (2) EPUB/HTML parser and CSS parser corpus tests, (3) backup/export round-trip + migration tests. The ffmpeg argument contracts are already known (`-c:v copy` cover embedding) and can be pinned by a subprocess test.
**Cost:** M
**Benefit:** gives the regression floor needed for IMP-03/05/11/12; the parsers and the library query layer are the highest-value pure functions in the app.
**Risk:** none, plus a small CI addition.

### IMP-24 · Logging and diagnostics discipline
**Anchor:** 37 files with bare `catch {}` (heaviest: `TtsService.cs` 35, `ReaderViewModel.cs` 16, `SharpCompressComicSource.cs` 12, `SettingsViewModel.cs` 12), `LogService.cs:33-38,112-131,161`, `App.axaml.cs:247`
**Change:** a single `Swallow(logger, ex, "why")` helper so every intentional swallow is explicit and greppable; crash logs capped (keep newest N) and invariant-culture timestamps; surface the TTS/OCR fallback state (`NullTtsService`, `_discovered[0]` voice) in a diagnostics page rather than only in logs.
**Cost:** S
**Benefit:** `XX-01`, `SH-19` cluster, `AU-13`, `AU-15`; the next bug report becomes a log line instead of a guess.
**Risk:** negligible; keep log volume bounded by the existing `DropOldest` policy and add a visible "messages dropped" counter.

### IMP-25 · Accessibility pass on the three list surfaces
**Anchor:** `Views/ExplorerView.axaml:212-221,272-308`, `Views/LibraryView.axaml:430,445`, keyboard model in `LibraryView.axaml.cs`
**Change:** keyboard navigation and focus semantics for the Explorer tree/grid and the library card grid, plus `AccessKey`/`Name` on interactive `TemplateRef`s; ensure the hidden-control focus guard (`HiddenControlFocusGuard`) does not add per-visibility cost.
**Cost:** M
**Benefit:** `EX-05`, `LI-09`, `LI-13`; keyboard-only and screen-reader use of the two primary surfaces.
**Risk:** low.

### IMP-26 · Security posture hardening (keep what works, close the gaps)
**Anchor:** `PlatformService.cs:413,582,335`, `PluginDownloadService.cs:710`, `AppDatabase.cs:360,369`
**Change:** `FileInfo.Length` cap before `ReadAllBytesAsync` in the clipboard paste path; scheme whitelist before `UseShellExecute` (the EPUB link path already has it at `EpubHtmlParser.cs:1009-1015`); reject colon-bearing path segments and reserved names in extraction; whitelist DDL identifiers instead than interpolated `{table}`/`{column}`.
**Cost:** S
**Benefit:** `SH-08`, `SH-09`, `DA-11`, `DA-12`; keeps the already-verified protections (XXE, zip-slip, zip-bomb, parameterized SQL, `GlobalFree` discipline) as a baseline with no new exposure.
**Risk:** none.

---

## 4. Explicit non-changes

Stable, verified-hard code — changing it would add risk without benefit:

- XXE/DTD handling (`EpubBook.cs:908-913`, `Fb2Parser.cs:224-229`, `EpubHtmlParser.cs:525-545`, `ComicInfoParser.cs:86-97`)
- extraction and archive size caps (`PluginDownloadService.cs:697-734,812-872`, `ComicSourceHelpers.cs:14-20,164-225`, `EpubBook.cs:899-900`)
- the PNG-cover M4B/MP3 embedding with `-c:v copy` (empirically correct — see `qwen3.8.flash.next.iq3-report-bugs.md` §5)
- parameterized SQL and the `BEGIN IMMEDIATE` upsert protocols (`AppDatabase.cs:13-16`, `LibraryRepository.cs`)
- `SharedBitmap` lifetime discipline (`SharedBitmap.cs:47-79`) — reuse it in IMP-06 rather than adding a new lifetime type
- the ffmpeg invocation pattern (`ArgumentList`, `-nostdin`, tree-kill on cancel, `AudioExportService.cs:945-971`)
- the lock ordering in the TTS stack (`SherpaTtsService.cs:137-149`) — no ABBA cycle today; extend, do not restructure

---

## 5. Phase summary

| Phase | Proposals | Effort | Main payoff |
|---|---|---|---|
| 0 — hygiene (week 1) | IMP-02, IMP-10, IMP-19, IMP-20, IMP-23 seam cleanup, IMP-24, IMP-26 | S | removes leaks/leak-class, culture bugs, manifest gaps; makes swallow sites auditable |
| 1 — I/O discipline (2-4 weeks) | IMP-07, IMP-13, IMP-08, IMP-04 | M | kills every UI-thread stall in the catalog and the stuck-TTS class |
| 2 — ownership + caches (1-2 months) | IMP-01, IMP-06, IMP-16, IMP-17, IMP-18 | L | unbounded growth and lifetime bugs resolved by policy; atomic installs |
| 3 — data layer (parallel with 2) | IMP-05 | M | migrations, indexes, startup lock, N+1 cascade fixes |
| 4 — performance refactors (later) | IMP-09, IMP-11, IMP-12, IMP-15 | L-XL | scroll/library/pagination/OCR performance; requires the Phase-3 test floor |
| 5 — structural decomposition | IMP-03 | XL | maintainability; do after 1-3 so the bug catalog is empty of blocking defects |

Two notes: the data layer (Phase 3) is deliberately parallel rather than sequential because IMP-05 and IMP-07 touch the same files, and IMP-03 is last on purpose — decomposing the ViewModels before removing the UI-thread coupling would just move the bad calls to new files.

---

## 6. Measurement plan

Each phase needs an objective check, otherwise the refactor is judged by taste:

| Metric | Today | Instrument |
|---|---|---|
| UI-thread blocks >100 ms | suspected in 5 paths (`LI-05`, `SH-13`, `EX-02`, `EP-01`, `AU-09`) | `Stopwatch` + `Dispatcher.Post` sentinel logging in debug builds |
| Working set after opening 10 comic tabs | unbounded (`CM-03`, `LI-03`) | `Environment.WorkingSet` + `GC.GetTotalMemory` logged at tab-open/close boundaries |
| Cold start (process → first frame usable) | model scan + voice scan on UI thread | single trace line pair in `Program`/`App` (already using `Trace`) |
| Page-turn latency on solid `.cbr` | near-quadratic (`CM-02`) | counter: solid rescan count + bytes read per session (log at idle) |
| Library search rebuild count | full rebuild per 180 ms tick (`LI-02`) | counter: card VM instances created per second |
| TTS auto-advance stall | possible infinite (`AU-04`) | assert a `SpeakCompleted` per `Speak` call in debug builds |
| Leak check | window/VM retained (`SH-01`, `LI-01`) | open/close 20 tabs and assert working set does not grow |

The cheap counters are the point: they turn the defect catalog into a before/after measurement without introducing a profiler as a requirement.
