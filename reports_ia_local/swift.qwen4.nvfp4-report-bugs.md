# LupasReader — Defect Catalog

> **Model:** swift.qwen4.nvfp4 · **Date:** 2027-01-01
> **Scope:** exclusively `src/LupasReader`. Companion documents: `…-report-tecnico.md`, `…-report-mejoras.md`, `…-report-resumen.md`.

---

## 1. Methodology and verification

- All 129 source files (~69,800 lines) were read line-by-line by subsystem; findings below cite exact `file:line` evidence.
- **Independent spot-verification:** 16 load-bearing claims (including all 5 High findings) were re-checked by the coordinating auditor against the actual source before publication — **16/16 confirmed**.
- Only defects provable from code that was read are included. Suspicions that could not be proven are quarantined in §9.
- Severity rubric (§2) is applied mechanically; "conditional" High means the mechanism is code-verified but the trigger depends on data/state that could not be observed from source alone.

## 2. Severity rubric and taxonomy

**Severity**

| Level | Criterion |
|---|---|
| **Critical** | Crash, data loss under normal use, or security exploit reachable by normal input |
| **High** | Wrong user-visible behavior, leak/race with real impact, or startup failure under plausible conditions |
| **Medium** | Degraded UX/perf on realistic inputs, edge-case correctness, silent failure modes |
| **Low** | Cosmetic, documentation drift, dead code, rare-path waste |

**Types:** `crash` · `race-condition` · `resource-leak` · `logic-error` · `data-loss` · `security` · `perf` · `ux` · `maintainability`

## 3. Summary matrix

| Subsystem | Critical | High | Medium | Low | Total |
|---|---:|---:|---:|---:|---:|
| Ebook reader (VM/view) | 0 | 1 | 2 | 5 | 8 |
| Comic / explorer | 0 | 1 | 1 | 4 | 6 |
| Shell / platform / i18n | 0 | 1 | 0 | 5 | 6 |
| Data / persistence | 0 | 1 (cond.) | 0 | 4 | 5 |
| TTS / audio | 0 | 0 | 4 | 5 | 9 |
| EPUB parsing / layout | 0 | 0 | 7 | 2 | 9 |
| OCR / translation / downloads | 0 | 0 | 5 | 7 | 12 |
| Reader VM (comic core) | 0 | 1 | 2 | 4 | 7 |
| Library / settings / backup | 0 | 0 | 3 | 6 | 9 |
| Export | 0 | 0 | 0 | 5 | 5 |
| **Total** | **0** | **5** | **24** | **47** | **76** |

No Critical findings: no crash/data-loss path under *normal* use was provable; the highest-impact defects are conditional (BUG-001, BUG-003, BUG-005).

## 4. High severity

### BUG-001 · Scroll-mode bookmarks all use key 0 → second bookmark deletes the first
**Type:** data-loss / logic-error · **Subsystem:** EPUB reader · **Verified:** yes

- `ViewModels/EpubReaderViewModel.cs:173-183` defines `CurrentScrollBlockIndex` (backing field `_currentScrollBlockIndex`, default 0). A repo-wide grep finds **only this definition** — nothing ever assigns it.
- `ViewModels/EpubReaderViewModel.Annotations.cs:60-61`: `GetCurrentBookmarkPageKey() => IsPaginatedMode ? CurrentPageInChapter : Math.Max(0, _currentScrollBlockIndex)` → always 0 in scroll mode.
- `Annotations.cs:85-99`: `ToggleBookmarkCurrentPage` finds `existing` by `(CurrentChapterIndex, key)` and **deletes it** instead of adding a second bookmark.

**Impact:** in scroll mode every bookmark of a chapter collides: adding a second deletes the first (data loss); the toolbar star lights up for any bookmark in the chapter; preview always shows block 0; navigating to a same-chapter bookmark does nothing (`GoToBookmark` requires `PageInChapter > 0`, `Annotations.cs:248`).
**Fix:** have the view report the visible/anchor block index on scroll (the chunk model already knows it), or compute the key from the scroll state.

### BUG-002 · SharedBitmap ref leak: panel-detect task cancelled before its delegate runs
**Type:** resource-leak (race) · **Subsystem:** comic reader · **Verified:** yes

- `ViewModels/ReaderViewModel.cs:2809-2810` acquires a ref (`TryAddRef`); the only `Release()` is in the delegate's `finally` (2843–2846); the task is created as `Task.Run(action, ct)` (2818, 2847) with `ct = _panelDetectCts.Token`.
- `_panelDetectCts` is cancelled by `CancelAndDispose` on every guided-page refresh (line 2791, fired from `RenderCurrentPageAsync` 1197–1202) and in `Dispose` (~4370).
- `Task.Run(action, alreadyCancelledToken)` transitions to `Canceled` **without executing the action** → the acquired ref is never released.

**Impact:** one full-page SKBitmap (native memory) leaked per occurrence; accumulates on rapid panel navigation or tab close.
**Fix:** don't pass the token to `Task.Run` (the delegate already self-checks `ct`/`_disposed`), or catch `TaskCanceledException` around the queuing and release there.

### BUG-003 · One corrupt/oversized entry permanently kills a solid archive
**Type:** logic-error (robustness) · **Subsystem:** comic sources · **Verified:** yes

- `Services/Sources/SharpCompressComicSource.cs:246-254`: per-entry `ReadEntryBytes` + `StoreSolidPage` inside the outer `try`; any exception (corrupt entry, `MaxPageBytes` overflow at 201–202) escapes to the catch at 261–265, terminating the background reader.
- `finally` (266–275) sets `_bgFinished = true` and completes all pending waiters with `null` for pages never stored.
- All later requests hit the `_bgFinished` branch (389–390) and return `null` forever.

**Impact:** a single damaged page bricks every subsequent page of a solid RAR/7Z/TAR for the session.
**Fix:** wrap the per-entry read/store in try/catch; complete that page's waiter with `null` (record a tombstone) and `continue`.

### BUG-004 · File-association apply cannot override `UserChoice`, but detection reads it
**Type:** logic-error / ux · **Subsystem:** shell · **Verified:** yes

- Detection `Services/FileAssociationService.cs:99-104` honors `...\FileExts\<ext>\UserChoice` first and returns based on it.
- Apply `AssociateExtensionWindows` (120–126) writes only `Software\Classes\<ext>` — never `UserChoice`. Windows 10/11 prioritize `UserChoice`.

**Impact:** when the user has any prior default-app choice for `.cbz`/`.epub`/etc., "apply association" has no effect, and the UI immediately reports the old ProgId ("not associated") — contradictory state. (Full fix is constrained by Windows' hash-protected `UserChoice`.)
**Fix:** make read and write paths agree; surface that `UserChoice` takes precedence and direct users to Windows Settings.

### BUG-005 · (Conditional) Collection migration can brick startup on legacy DBs with duplicate names
**Type:** logic-error · **Subsystem:** persistence · **Mechanism verified; trigger data-dependent**

- `Data/AppDatabase.cs:318-341`: the rebuild copies rows **without de-duplicating** `(COALESCE(ParentCollectionId,0), Name)`; lines 348–349 then create `CREATE UNIQUE INDEX UX_LibraryCollections_Parent_Name`.
- If a legacy DB contains two same-named collections under the same parent, index creation throws inside `Initialize()` → `AppDatabase` constructor throws → DI resolution fails → **app cannot start** (no UI recovery). The IMMEDIATE transaction guarantees rollback (DB not corrupted).

**Trigger condition:** legacy DBs created before the unique constraint existed, containing duplicate collection names. Not observable from source alone; mechanism is exact.
**Fix:** de-duplicate during the copy (rename with suffix), or catch the constraint failure and repair names before creating the index.

## 5. Medium severity

### BUG-006 · TTS paragraph advance rebuilds the entire scroll-mode chunk list (perf)
`ViewModels/EpubReaderViewModel.Tts.cs:749` fires `ContentUpdated` per spoken paragraph → `Views/EpubReaderView.axaml.cs:542-555` `RenderBlocks()` → scroll mode rebuilds **all** chunk placeholders (axaml.cs:789-821, panel cleared at 794) + scroll offset save/restore. O(chapter) UI work per paragraph; periodic jank during narration on long chapters. **Fix:** restrict full rebuilds to `VisibleBlocks` changes; TTS-only state already has a no-rebuild path (`TtsSpeechPositionChanged`).

### BUG-007 · Repeated O(N) `ExtractPlainText` scans on hot interaction paths (perf)
`Annotations.cs:148-153` scans every block per selection release (via `axaml.cs:700`); same pattern in `Search.cs:297-304` and `axaml.cs:843` (per render-window update). Each call re-allocates plain text of the whole chapter. Search has a per-chapter cache (`Search.cs:33`); annotation/scroll paths don't. **Fix:** shared per-chapter plain-text cache invalidated in `ApplyChapterBlocks`.

### BUG-008 · Nested HTML lists flattened into parent list item (logic)
`Services/Epub/EpubHtmlParser.cs:697-705` (`case "li"`) never recurses via `ExtractBlocks`; `WalkInlines` (960–998) consumes nested `ul/ol/li/p` as inlines. Nested items lose bullet/block identity; text merges into the parent; anchors attach to the parent. Common EPUB structure affected. **Fix:** stop `CollectInlines` at block boundaries; recurse nested lists.

### BUG-009 · `data:`-URI images silently dropped (logic)
`EpubHtmlParser.cs:795-798` and `EpubBook.cs:881` skip `data:` sources. Base64-embedded images (converted/Calibre books) vanish; comic-like detection also skips them, so data-URI comic EPUBs classify as text and render near-empty. **Fix:** bounded base64 decode into synthetic resources; comic-detection parity.

### BUG-010 · Malformed HTML with stray `<` loses chapter text in the regex fallback (data-loss)
`EpubHtmlParser.cs:521-555`: strict XML fails → `SanitizeHtmlToXml` (557+) rewrites entities/void tags but never escapes stray `<`/`>` in text → second parse fails → regex fallback (110–121, `TagRegex <[^>]+>`) replaces the span from `<` to the next `>` with a space, deleting the text between for the whole chapter (e.g. `5 < 10`). **Fix:** escape non-tag `<` in sanitize, or never let the last resort silently delete angle-bracket spans.

### BUG-011 · StarDict sequential-gzip fallback re-decompresses the whole dictionary per lookup (perf)
`Services/Epub/StarDictService.cs:324-328` falls back to `ReadGZipSequentialRange` (500–529) when the dictzip RA header is absent: seeks through the decompressed stream from byte 0 per word; 512 MB skip cap makes deep entries unresolvable. Seconds per lookup for 50–100 MB dictionaries. **Fix:** chunked decompression cache, or fail loudly instead of degrading to O(n).

### BUG-012 · Footnote navigation re-reads and re-parses the target chapter on every click (perf)
`Services/Epub/EpubBook.cs:531-534`: `ReadChapterHtml` (zip I/O + full decode) + `ExtractFootnoteText` (full XDocument parse, `EpubHtmlParser.cs:1076`) per click; repeated clicks repeat it. Prebuilt FB2/MD/TXT avoids this (498–528). **Fix:** bounded per-chapter parse cache.

### BUG-013 · em/rem CSS lengths resolved against hardcoded 18 px, not the user font size (logic)
`Services/Epub/EpubCssParser.cs:901-912`: `px = rem * 18.0` / `px = em * 18.0` (inverse at 928). Reader font size is user-configurable, so em-based spacing is wrong at every other size and doesn't scale. **Fix:** resolve lazily at layout time against the effective font size.

### BUG-014 · Comic-like EPUB detection reads and decodes every remaining chapter at open time (perf)
`EpubBook.cs:857-870`: phase-2 loop reads+decodes+regex-scans all chapters beyond the 12-chapter sample, though only the image entry list is needed. Large comic-like EPUBs block opening. **Fix:** bounded regex pass on raw bytes, or lazy phase 2.

### BUG-015 · WAV export silently ignores the selected sample rate when FFmpeg is absent (logic)
`Services/Epub/AudioExportService.cs:341-342`: FFmpeg guard covers Mp3/M4b only; `FinalizeWav` (654–659) falls through to a plain `File.Copy` when `ffmpegPath` is empty; `AudioExportDialogViewModel.cs:87` `NeedsFfmpeg` excludes WAV, so no warning. User picks 16/22/44.1 kHz, gets the synthesis-native rate silently. **Fix:** require FFmpeg when `WavSampleRate > 0`, or disable/mark those options.

### BUG-016 · TTS synthesis failures counted as "empty chapters" → overall success reported (logic)
`AudioExportService.cs:456-460`: `if (!ok || !File.Exists(tempWav)) { skippedEmpty++; continue; }` conflates failure with emptiness; `:559` returns `Success=true` with `ExportedCount=0`; UI shows "Done" (`AudioExportDialogViewModel.cs:537`). E.g., sherpa model-load failure (`SherpaTtsService.cs:270-271`, only sets `LastError`) masks a real failure. **Fix:** separate `failedCount`/outcome enum; `Success=false` when `exported==0 && failed>0`.

### BUG-017 · Sherpa `Speak` silently does nothing when no voices are discovered → completion-driven flows stall (logic)
`SherpaTtsService.cs:357-358`: `if (targetVoice is null) return;` — no event, no surfaced error. `CompositeTtsService` routes to sherpa whenever SAPI is unavailable (`TtsService.cs:187-218`), regardless of voice presence. Reader auto-advance waits on `SpeakCompleted` (`EpubReaderViewModel.cs:519`) → indefinite stall with no feedback. **Fix:** raise completion/failure on every early-return path; gate sherpa routing on voice presence.

### BUG-018 · SAPI worker: COM exception while polling `WaitUntilDone` ends tracking without raising `SpeakCompleted` (logic)
`Services/Epub/TtsService.cs:548-557`: `catch { _isSpeaking = false; }` — the completion event fires only in the `completed` branch (567–573). A transient COM error leaves paragraph-advance consumers hanging on that paragraph. **Fix:** treat the utterance as terminated (raise completion if generation matches) instead of swallowing.

### BUG-019 · Recognizer without dictionary counts as "ready"; OCR silently yields empty text (logic)
`Services/Ocr/OcrModelDiscovery.cs:28`: `IsReady => DetModelPath != null && RecModels.Count > 0` (no dictionary requirement). `OnnxOcrService.cs:621-645` `LoadCharset` returns empty without throwing when neither embedded dictionary nor `dictPath` exists; CTC output collapses to spaces and `OcrTextPostProcessor.CleanLine` discards everything → `Success=false` with **no error message** (`OnnxOcrService.cs:589-593`). User sees "OCR found nothing" with no diagnostic. **Fix:** require dictionary in readiness; surface a distinct error for empty charset.

### BUG-020 · Deterministic `.dl.tmp` name makes concurrent downloads of the same destination fail (logic)
`Services/PluginDownloadService.cs:618` and `:672`: `destPath + ".dl.tmp"` opened with `FileShare.None` (633, 684). Two concurrent callers on the same destination collide: second open throws `IOException`; `finally` delete can't remove the in-use temp. SHA check protects data, but the failure is hard and spurious. **Fix:** per-call GUID-suffixed temp names.

### BUG-021 · Unbounded busy-poll of the WinRT OCR operation; no overall timeout (perf)
`Services/Ocr/WindowsOcrService.cs:193-215`: `while (true)` polls `PollAsyncOperation` every 5 ms; if the engine never leaves `Started` and no cancellation arrives, the worker spins forever and the awaiting UI never completes. Each poll re-`QueryInterface`s `IAsyncInfo`. **Fix:** overall deadline (30–60 s) that cancels the op; cache the `IAsyncInfo` pointer.

### BUG-022 · Pre-existing download files skipped without checksum verification (logic/integrity)
`PluginDownloadService.cs:500-501` (OCR) and `:545-546` (translation): `File.Exists && Length > 0 → continue`. Catalogs pin SHA-256 for every file, but existing files are never verified: truncated/corrupted/misplaced files are permanently accepted and never repaired. **Fix:** verify pinned SHA on skip; re-download on mismatch.

### BUG-023 · Translation repetition guard stops only identical consecutive tokens (perf)
`Services/Translation/OnnxTranslationService.cs:567-577`: `if (nextToken == lastToken)` counter. Int8-quantized opus-mt/NLLB outputs are known to fall into alternating loops (A-B-A-B) that never trigger the guard; the segment burns up to `maxSteps` (512) decoder runs (each up to the 120 s timeout) and caches garbage. **Fix:** n-gram repetition check over the last K tokens.

### BUG-024 · Corrupt/undecodable pages re-decoded on every viewport change (perf)
`ReaderViewModel.cs:66-68`: `EnsureLoaded` guard has no `IsCorrupt` check; on failure `IsCorrupt = true` (96–101) but `ThumbnailBitmap` stays null; same at 283–287 (`WebtoonPageViewModel`). View triggers re-loads on every `EffectiveViewportChanged` (`ReaderView.axaml.cs:813-821`, 857–867). Scrolling a comic with a damaged page causes decode storms + log spam proportional to scroll events. **Fix:** treat `IsCorrupt` as terminal (retry only on settings-change/invalidate paths).

### BUG-025 · Stale `ImageInfoText` can overwrite newer info (race)
`ReaderViewModel.cs:1287-1316`: `UpdateImageInfoAsync` posts `ImageInfoText = text` (1308) with no generation check, unlike the render pipeline (`_renderGeneration` at 1066/1114/1166). Rapid navigation across uncached pages: the older page's cold decode can finish last → toolbar shows the previous page's `W×H | bits | format`. **Fix:** capture `gen`, re-check inside the posted lambda.

### BUG-026 · Destructive paths disagree: `ClearAll` leaves `SessionTabs` behind (logic)
`Data/LibraryRepository.cs:349-371` deletes 8 tables — **not** `SessionTabs`; `Services/LibraryBackupService.cs:426` (replace-import) deletes it too. After "Clear library", restored sessions reference deleted entries/collections. **Fix:** add `DELETE FROM SessionTabs;` to `ClearAll` (or agree on table set).

### BUG-027 · Synchronous SQLite writes + full synchronous rebuild on the UI thread (perf)
`ViewModels/LibraryViewModel.cs:1996-2001` (`RemovePaths` → `_libraryRepo.RemoveMany` + sync `Refresh()`), called from `Views/LibraryView.axaml.cs:957`; same shape in `ConfirmCollectionName` (2078–2102), `ConfirmTags` (2589–2606), `DeleteCollectionsNow` (2283–2297), `DeleteCollectionsWithContentsNow` (2411–2425), cover setters (2432–2444, 2510–2522), `ClearAll` (2650–2655). `Refresh()` (912–918) runs `GetAll/GetCoveredPaths/GetAllCollections` + full VM rebuild on the UI thread — freezes scale with library size. Async twins already exist (UI-01). **Fix:** convert these paths to `Task.Run` + `RefreshAsync`; retire sync variants.

### BUG-028 · Backup export has no size limit, but import rejects files > 64 MB (logic)
`LibraryBackupService.cs:303-319`: `MaxBackupFileBytes = 64 MB` enforced on read (silently → "invalid backup", `MainWindowViewModel.cs:1632-1635`); `Export` (118–132) serializes indented JSON unconditionally. A large library can produce a backup the app refuses to import — the user loses the restore path for that snapshot. **Fix:** check serialized length in `Export` (drop `WriteIndented`/compress/split) and warn.

### BUG-029 · Explorer cover-loader cross-thread plain-bool flags (race)
`ViewModels/ExplorerViewModel.cs:130-131`: `CoverQueuedOrLoaded`/`CoverLoadedOrAttempted` are plain bools written from worker-pool threads (1447) and read/written on the UI thread (1336, 1392–1393, 1476–1493) with no `volatile`/`Interlocked` — unlike the sibling `_priorityEnqueued` flag (132–135), which is correctly atomic. Stale observations can re-queue, skip, or double-count covers. **Fix:** mirror the existing atomic pattern.

## 6. Low severity

| ID | Title | Type | Evidence |
|---|---|---|---|
| BUG-030 | `SettingsRepository.Set(key, null)` persists `""` while `SaveAll` deletes the key — asymmetric null semantics | logic-error | `Data/SettingsRepository.cs:201-208` vs `375-382` |
| BUG-031 | `CreateConnection` leaks the opened connection if the busy-timeout PRAGMA throws (no try/catch after `Open()`) | resource-leak | `Data/AppDatabase.cs:81-89` |
| BUG-032 | `EscapeLikePattern` is dead code (0 callers; invites reuse of the abandoned LIKE approach) | maintainability | `Data/ExplorerRepository.cs:30-31` |
| BUG-033 | Tag dedup uses .NET `OrdinalIgnoreCase` (Unicode) vs SQLite `NOCASE` (ASCII-only) — non-ASCII case duplicates slip through | logic-error | `Data/LibraryRepository.cs:896-900` vs `Data/AppDatabase.cs:156-159` |
| BUG-034 | PDF export silently drops pages on several failure paths without logging (CBZ/EPUB log warnings for identical conditions) | logic-error | `Services/PdfExportService.cs:97-98, 105-107, 221-230` vs `CbzExportService.cs:144` |
| BUG-035 | Batch export creates the destination folder even when the item is skipped | logic-error | `ViewModels/BatchExportViewModel.cs:584` before `607-608` |
| BUG-036 | Initial progress denominator uses total source pages; services report the valid-page total (denominator jumps mid-export) | ux | `ExportDialogViewModel.cs:281` vs `CbzExportService.cs:108` |
| BUG-037 | Stale comment: `FormatIndex` documented as 0/1, code handles 0/1/2 | maintainability | `ExportDialogViewModel.cs:32` vs `91, 160` |
| BUG-038 | Queue dedupe uses `OrdinalIgnoreCase` unconditionally — distinct files differing only by case are dropped on case-sensitive filesystems | logic-error | `BatchExportViewModel.cs:309` (cf. correct Windows-gated compare at 594–596) |
| BUG-039 | Hardcoded Spanish HUD string bypasses i18n | logic-error | `EpubReaderViewModel.cs:881` (adjacent HUD is localized at 867) |
| BUG-040 | Scroll-mode search fallback ignores the case-sensitivity setting (paginated path honors it) | logic-error | `EpubReaderViewModel.Search.cs:299` vs `276` |
| BUG-041 | `_disposed` plain bool read from thread-pool tasks without `volatile` (cf. `EpubBook.cs:42` correct usage) | race-condition | `EpubReaderViewModel.cs:64`; reads at `Search.cs:99`, `Options.cs:51`, `Tts.cs:107` |
| BUG-042 | `Dispose` defers book disposal until the *search* task only; chapter-load and TTS-next-chapter tasks are neither cancelled nor awaited | race-condition | `EpubReaderViewModel.cs:1215-1226` vs `802`, `Tts.cs:508` |
| BUG-043 | Link hit-test fallback computes `(0,0)` in its own coordinate space when `TranslatePoint` fails — tests the paragraph corner instead of the click point | logic-error | `EpubReaderView.axaml.cs:1321-1322` |
| BUG-044 | Search stops at the 2,000-match cap with no truncation indication; later chapters never searched | ux | `EpubReaderViewModel.cs:58`, `Search.cs:99/111/122`, counter at `103-105` |
| BUG-045 | FB2 aggregate binary-budget check is TOCTOU (check-then-add); `GetOrAdd` factory may run twice per key | race-condition | `Services/Epub/Fb2Parser.cs:57-66` |
| BUG-046 | Cover renderer wraps text only on ASCII spaces — CJK/Thai lines never wrap, overflow the canvas | ux | `Services/Epub/EpubCoverRenderer.cs:196-219` |
| BUG-047 | `WindowsTtsService` ctor timeout path abandons `initDone` (never disposed; worker may still be in COM activation) | resource-leak | `Services/Epub/TtsService.cs:447-455` (dispose reachable only on success at 457) |
| BUG-048 | OpenAL enqueue errors (GenBuffer/AlBufferData/QueueBuffers) silently drop a sentence's audio — no log, no signal | logic-error | `Services/Epub/OpenAlAudioPlayer.cs:257-276` |
| BUG-049 | Prepared-folder mirror serves stale models when the source changes to equal/smaller size (key is path-hash only) | logic-error | `Services/Epub/PiperVoiceDiscovery.cs:261-270` |
| BUG-050 | Single-file "skip existing" reports every chapter as exported-count while telling the user it was skipped — inconsistent messaging | ux | `AudioExportService.cs:348-349` vs `AudioExportDialogViewModel.cs:537` |
| BUG-051 | Embedded ffmpeg trusted by length only after first extraction (no hash re-verification; download path does verify SHA-256) | security | `AudioExportService.cs:141-142, 169` vs `218-219` |
| BUG-052 | Dictionary install deletes the existing destination before the staged move; a failed move leaves nothing | data-loss (limited to already-broken installs) | `PluginDownloadService.cs:288-290` |
| BUG-053 | `preferredDetector` substring match (`"det"` matches every filename) picks first-sorted, not intended; inventory metadata left inconsistent | logic-error | `Services/Ocr/OcrModelDiscovery.cs:143-148` |
| BUG-054 | Archive path sanitizer checks `:` only in the first segment — NTFS ADS possible in later segments (inconsistent with `IsSafePathSegment`) | security | `PluginDownloadService.cs:710-711` vs `153` |
| BUG-055 | OCR output lowercased with `CultureInfo.CurrentCulture` (Turkish-i class hazards; culture changes change stored text) | ux | `Services/Ocr/OcrTextPostProcessor.cs:127` |
| BUG-056 | `ActiveEngine` returns `"windows"` even when no engine exists (UI lies); `_activeEngine` unsynchronized | maintainability | `Services/Ocr/HybridOcrService.cs:39-43` |
| BUG-057 | `LoadedTranslationModel.Dispose`: if `Decoder.Dispose()` throws, `Encoder` leaks | resource-leak | `OnnxTranslationService.cs:957-961` |
| BUG-058 | Mid-translation `Dispose` throws `ObjectDisposedException` instead of cancelling cleanly (VM surfaces raw error) | ux | `OnnxTranslationService.cs:275, 285` vs deferred finalization at 69–85 |
| BUG-059 | `_suppressOcrSave` not restored on exception (no try/finally, unlike all sibling paths) → OCR settings permanently un-persisted | data-loss (edge) | `ReaderViewModel.cs:3668-3671` vs `2200-2230, 2344-2374, 3612-3640` |
| BUG-060 | Ctrl+wheel zoom step 1.1/0.9 in OCR overlay vs 1.15 elsewhere; duplicated clamp logic | ux | `ReaderView.axaml.cs:1174` vs `ReaderViewModel.cs:2004/2012` |
| BUG-061 | `_loading` plain bool written from UI and pool threads, no `volatile` (contrast `_disposed` at line 33) | race-condition | `ReaderViewModel.cs:32, 68-69, 140` |
| BUG-062 | Synchronous repository calls on the UI thread in library/cover paths | perf | `ReaderViewModel.cs:4335-4336, 4285, 1361/1374` |
| BUG-063 | `MainWindowViewModel.Dispose` unsubscribes only `_loc.PropertyChanged`; ~18 constructor subscriptions never mirrored (benign today: app-lifetime singletons, but fragile) | maintainability | `MainWindowViewModel.cs:1953-1997` vs `219, 234, 251, 263` |
| BUG-064 | `DibToSKBitmap` bitfield-offset ternary is dead (both branches 40); wrong for BITMAPV4/V5 headers | maintainability | `Services/PlatformService.cs:719` |
| BUG-065 | `FloatingPanelDragHelper.UpdateDrag` can invoke `_onPositionChanged` twice per move (Clamp already fired it) | logic-error | `Views/Helpers/FloatingPanelDragHelper.cs:100-101, 119-128` |
| BUG-066 | IPC line reader reads one character per `ReadAsync` (up to 4096 calls/message) | perf | `Services/SingleInstanceService.cs:222-225` |
| BUG-067 | Secondary-instance launch can block the STA thread tens of seconds when the primary is hung (two sequential send attempts, 6 connect retries each) | perf/ux | `Program.cs:21-23`, `SingleInstanceService.cs:79, 85-99` |
| BUG-068 | `RemoveEntry` replaces `_pendingWriteTask` without awaiting the previous task (bypasses the serialization chain; `WaitForPendingWritesAsync` only exposes the last) | race-condition | `LibraryViewModel.cs:2631-2634` vs `1662-1671` |
| BUG-069 | Settings drawer open reads DB size twice (`LoadFromAppSettings` + `Toggle` both call `RefreshDatabaseSize`) | perf | `SettingsViewModel.cs:505-511, 529-535` |
| BUG-070 | Replaced CTS instances are cancelled but never disposed (finalizer-dependent) across 6 plugin flows | resource-leak | `SettingsViewModel.cs:1348-1349, 1601, 1656, 1718, 1782, 1848` |
| BUG-071 | `HelpDialogViewModel.Open()` runs a synchronous DB size query on the UI thread on every open | perf | `HelpDialogViewModel.cs:150-158` |
| BUG-072 | Every localization change triggers a synchronous SQLite tag read + full card-VM rebuild on the UI thread | perf | `LibraryViewModel.cs:741-747, 1076-1080` |
| BUG-073 | Second import/export invocation while a dialog is pending overwrites the pending state (no dialog-open guard; concurrent exports race on the same `.tmp`) | logic-error | `MainWindowViewModel.cs:1613-1648, 1589-1599`, `LibraryView.axaml:96-99`, `LibraryBackupService.cs:128-132` |
| BUG-074 | `WebtoonPageControl` draw-op `Equals` returns `false` unconditionally — scene graph can never dedupe webtoon ops (extra allocs/redraw per frame; refs stay balanced) | perf | `Controls/WebtoonPageControl.cs:156` vs `ComicCanvasControl.cs:1179-1214` |
| BUG-075 | `_suppressSync` left stuck `true` if a property setter throws in `LoadFrom`/`OnSelectedPresetIndexChanged` (no try/finally) → all subsequent effect changes silently swallowed | logic-error | `ComicEffectsViewModel.cs:125-145, 174-191` |
| BUG-076 | `PageCacheManager._sizeCache`/`_infoCache` never evicted — one entry per page touched, for the cache's lifetime | resource-leak (bounded per entry) | `Services/PageCacheManager.cs:21-22, 264-276, 341-359` |
| BUG-077 | Design comment claims `OrdinalIgnoreCase` queue-key sharing; code builds the dictionary with `StringComparer.Ordinal` (behavior correct today; documented invariant false) | maintainability | `SharpCompressComicSource.cs:22-24` vs `91` |

## 7. Cross-cutting themes

1. **Suppression flags without `try/finally`** — a recurring "flag stuck" data-loss class: BUG-059 (OCR settings), BUG-075 (effects), plus unguarded regions in `SettingsViewModel` (342–358, 420–495, 718–730). One scoped helper fixes the class (IMP-006).
2. **Silent early-return paths in event-driven APIs** — TTS completion never raised (BUG-017/018), OCR empty-charset without error (BUG-019), OpenAL drops (BUG-048), PDF page drops (BUG-034). The app has rich logging; these paths bypass it.
3. **Non-volatile cross-thread bools** — BUG-029, BUG-041, BUG-061, while sibling flags in the same classes are correctly atomic/volatile: the discipline exists, just isn't uniform.
4. **Sync SQLite on the UI thread** — BUG-027, BUG-062, BUG-071, BUG-072, plus D6-style suspicion in the data audit. Async twins exist; the remainder is inconsistent.
5. **Integrity checks applied inconsistently** — downloads verify SHA on fresh files but not on skip (BUG-022); ffmpeg download verifies but embedded extraction trusts length (BUG-051); colon checks differ between validators (BUG-054).
6. **Fire-and-forget `_ = Task.Run(...)`** without observability in many VMs (e.g., `BatchExportViewModel.cs:236, 319, 448`; `ReaderViewModel` ×7; `ExplorerViewModel` ×6) — exceptions become unobserved.

## 8. Areas verified as solid (do NOT "fix")

The following were race/leak-analyzed and found correct; refactoring them risks regressions:

- `OnnxSessionPool.Acquire` retry loop: all race/exception paths clean up (session creation outside lock, orphan disposal, eviction of unleased recognizers).
- SRC-01 shared-waiter protocol in solid archives and the `_bgFinished`/`_disposed` re-check windows (the *error containment* gap is BUG-003, not the waiter protocol).
- `PageCacheManager` gate-disposal protocol (`_activeLoaders`/`TryDisposeGate`) and refcount-2 publishing.
- Translation deferred-disposal gate-user refcount (CONC-09/AI-12).
- `SharedBitmap` refcount discipline on all traced render paths, including the same-instance cache-hit case.
- `EpubBook` hardening: bounded reads, XML settings (DTD ignore, resolver null, entity caps), path normalization.
- Migration transaction design (IMMEDIATE, index creation in the same tx) — the gap is data de-duplication (BUG-005), not atomicity.
- Atomic file writes everywhere (`.part`/`.tmp` + `File.Move`), ffmpeg `ArgumentList` invocation, download security posture (HTTPS-only redirects, SHA pinning, size caps, symlink rejection).
- `LogService` bounded channel + sequence flush; single-instance IPC validation; shortcut transactional persistence; session save coalescing gates.

## 9. Unverified suspicions (not provable from source)

| # | Suspicion | Evidence needed |
|---|---|---|
| S1 | WinRT vtable slot constants in `WindowsOcrService` (hardcoded slots, e.g. `:61`, `:246`, `:299`, `:662`) — a wrong slot calls an arbitrary function pointer (possible AV) | Compare slots against WinMD metadata or integration-test on real Windows |
| S2 | `COLLATE NOCASE` is ASCII-only → canonical-path resolution fails for non-ASCII case differences on Windows (duplicate library rows) | `SELECT 'ёлка'='ЁЛКА' COLLATE NOCASE;` + two-casing `TouchOpened` test |
| S3 | `GetOrCreateTagId` TOCTOU under concurrent writes (plain INSERT after FindTagId, deferred tx) | Two parallel `SetItemTags` with the same fresh tag |
| S4 | `CreateSoftwareBitmap` stride assumption (`RowBytes == Width*4`) | Assert stride on prepared bitmaps |
| S5 | Unigram fallback applied on BPE models if `LlamaTokenizer.Create` throws | Unit test against pinned NLLB `.bpe.model` |
| S6 | Webtoon OCR capture scale divergence with mixed-width pages (`ReaderView.axaml.cs:1256` global scale vs per-page source scales) | Test capture spanning wide + narrow page |
| S7 | Solid-mode dispose vs in-flight evicted-page extraction (blocked read keeps archive handle open) | Stress test dispose during re-extraction |
| S8 | `_onSessionChanged` invoked from background thread (`Options.cs:644-650`) — UI-safety depends on the MainWindowViewModel handler | Read handler (out of epub-audit scope) |
| S9 | `justifyLastLine` may be inverted for split paragraphs (`EpubBlockRenderer.cs:927`) | Render comparison + git intent |
| S10 | Malicious backup JSON with UNC `FilePath` values → outbound connections during cover regeneration | Source factory behavior with `\\server\share` |
| S11 | `Logits` rank assumption `[1, seq, vocab]` in `ArgMaxLastPosition` | `OutputMetadata` on catalogued models |
| S12 | Oversized-bitmap list growth in `EpubBlockRenderer` (disposed only on attach/detach clear) | Memory observation across chapter switches |

## 10. Verification notes

- Spot-verified by the coordinating auditor (exact file:line re-read): BUG-001, BUG-002, BUG-003, BUG-004, BUG-005 (mechanism), BUG-013, BUG-015, BUG-017, BUG-024, BUG-026, BUG-030, BUG-031, BUG-035, BUG-038, BUG-039, BUG-064 — **16/16 confirmed as cited**.
- The remaining entries cite line-level evidence provided by the subsystem analyses; all agents read to EOF and several re-verified their own key excerpts before reporting.
- Locale data files: no defects found (786 identical keys × 6 locales, 0 empty/duplicate).