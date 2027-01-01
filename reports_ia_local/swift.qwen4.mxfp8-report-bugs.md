# LupasReader — Bug Report

| | |
|---|---|
| **Document** | swift.qwen4.mxfp8-report-bugs.md |
| **Date** | 2026-12-31 |
| **Scope** | `src/LupasReader` — 135 files, ~74,400 lines (100%, excluding build artifacts) |
| **Method** | Exhaustive line-by-line audit by 10 parallel module reviews; a 11-finding cross-check sample was re-verified directly against source (10 confirmed exact, 1 corrected and excluded — see §6). Every entry below cites file:line evidence. |

---

## 1. Summary

| Severity | Count | Meaning |
|---|---:|---|
| **Critical** | 0 | — |
| **High** | 1 | App fails to start / data loss on realistic legacy state |
| **Medium** | 30 | User-visible defects, races, leaks, blocking, integrity |
| **Low** | 88 | Hygiene, edge cases, bounded leaks, minor logic |
| **Info** | 7 | Design notes / intentional patterns / latent-only |
| **Total** | **126** | (1 further candidate excluded after verification) |

### By type (index of IDs)

| Type | IDs |
|---|---|
| Concurrency / races | DAT-01, DAT-02, DAT-03, MWV-08, MWV-12, ERVM-07, ERVM-10, ERVM-12, RVW-08, RVW-13, RVW-14, LEX-09, SVC-03 |
| Resource / native leaks | DAT-07, DAT-10, TRN-01, RVW-01, RVW-09, RVW-10, LEX-03, LEX-05, LEX-07, SVC-04(partial), MWV-02, MWV-11, ERVM-01, UI-07, LEX-01(lifecycle) |
| Exception handling / observability | MWV-03, MWV-06, ERVM-02, ERVM-04, LEX-04, RVW-11, RVW-12, VWB-06, OCR-06, OCR-04, TRN-03, DAT-04 |
| Logic / correctness | SVC-01, SVC-02, SVC-09, SVC-10, EPUB-C03, EPUB-C05, EPUB-C07, EPUB-C09, EPUB-C10, ERVM-03, ERVM-05, ERVM-06, RVW-03, MWV-07, MWV-13, LEX-08, DAT-05, DAT-08, DAT-09, DAT-12, OCR-05, TRN-02, TRN-05, TRN-06, EPUB-C06 |
| Performance / UI-thread blocking | MWV-05, MWV-09, RVW-06, RVW-07, LEX-02, ERVM-08, OCR-01, SVC-03, SVC-04, SVC-12, SVC-15, TRN-04, EPUB-C02, EPUB-C03, VWB-08 |
| Memory / unbounded caches | DAT-06, ERVM-09, UI-07, RVW-04, SVC-11, EPUB-C02(related) |
| Robustness / DoS | EPUB-C08, RVW-05 |
| Security (limited) | EPUB-C12, SVC-08 |
| UI / accessibility / layout | UI-01, UI-04, UI-05, UI-06, UI-08, UI-09, UI-02, VWB-01, VWB-10, VWB-03 |
| Data integrity / durability | SVC-06, SVC-07, DAT-11, DAT-12, MWV-03 |

---

## 2. High Severity

### DAT-04 — Migration can prevent the app from starting
- **Location:** `Data/AppDatabase.cs:343-352` (rebuild condition at `:318-320`)
- **Evidence:** `CREATE UNIQUE INDEX IF NOT EXISTS UX_LibraryCollections_Parent_Name ON LibraryCollections (COALESCE(ParentCollectionId, 0), Name COLLATE NOCASE);`
- **Defect/trigger:** When a legacy `LibraryCollections` table already has `ParentCollectionId` but lacks the unique index, the table rebuild is skipped; if duplicate sibling names exist (creatable while the index was absent), `CREATE UNIQUE INDEX` throws inside the migration transaction, the exception escapes the `AppDatabase` constructor, and **the app cannot start**. Verified by direct re-reading.
- **Type:** exception-handling · **Fix:** dedupe siblings before index creation, or catch the constraint failure, fall back to a non-unique index + log.

---

## 3. Medium Severity

### ViewModels

**MWV-01 — "Continue" after tab reset hits a disposed reader** · `ViewModels/MainWindowViewModel.cs:1311-1316` (trigger `:1200`) · logic · `ReturnActiveTabToLibrary` never clears `_pendingContinueReader/_pendingContinueEpub` nor closes `IsContinueDialogOpen` while `ResetToLibrary` disposes the reader; clicking Continue afterwards calls `GoToPage` on a disposed VM. **Fix:** clear pending-continue refs + dialog flag on reset; null-check in `ContinueFromSaved`.

**MWV-02 — Tab swap: save failure blocks disposal** · `ViewModels/TabViewModel.cs:121-125` (also `:139-147, :159-165, :190-198, :209-216`) · exception-handling/resource-leak · `Reader?.SaveProgressNow(); Reader?.Dispose();` unguarded — a SQLite throw skips disposal (CTS/bitmaps/cache leak) and, in `Set*`, leaves the tab half-set. **Fix:** try/catch-log around each `SaveProgressNow` (or try/finally).

**MWV-03 — Shutdown persistence: settings save skipped if session save throws** · `ViewModels/MainWindowViewModel.cs:1948-1950` · exception-handling · `SaveAllOnShutdown` has no try/catch; `SaveTabs` failure skips `SaveAll` (verified by direct re-reading). **Fix:** independent try/catch per persistence step.

**MWV-04 — Shell VM never unsubscribes child-VM events** · `ViewModels/MainWindowViewModel.cs:219-321` vs `Dispose :1953-1997` · lifecycle/memory-leak · `Library.ComicOpenRequested`, `SettingsVm.*`, `BatchExportVm.PropertyChanged`, `Library.CardScaleChanged` subscribed without unsubscribe; post-dispose handler can hit `Tabs[0]` with cleared `Tabs` (IndexOutOfRange at `:881`). **Fix:** symmetric unsubscribe-all in `Dispose`; guard `Tabs.Count == 0`.

**MWV-05 — Comic-open DB prep runs synchronously on UI thread** · `ViewModels/MainWindowViewModel.cs:1028-1035` (cf. EPUB path `:1102`) · performance/ui-thread · `GetByPath`/`TouchOpened` block per comic open; the EPUB path already wraps identical work in `Task.Run`. **Fix:** move prep block into `Task.Run`.

**ERVM-05 — Dictionary speech bypasses the TTS state machine** · `ViewModels/EpubReaderViewModel.cs:1107-1116` · logic/concurrency · `_tts.Speak(...)` called directly without touching `IsTtsPlaying/IsTtsPaused/_ttsSpeakSerial` (verified): paused narration gets hijacked → resume calls `Resume()` on an engine with nothing paused → **stuck playing+paused with no audio**; active narration loses state sync. **Fix:** single guarded speak entry point (bump serial, reset state).

**RVW-06 — ReaderViewModel constructor does device/DB discovery on the UI thread** · `ViewModels/ReaderViewModel.cs:716-719` (+ commands at `:2195, :2867, :3611, :4034`) · performance · synchronous `DiscoverModels`, `GetVoices`, `GetAvailableEngines`, bookmark load → tab-open/startup jank proportional to devices and DB size. **Fix:** background discovery, post results to UI; cache with TTL.

**LEX-01 — Audio export survives window close** · `ViewModels/AudioExportDialogViewModel.cs:18, :541-554` · lifecycle · no `IDisposable` (verified); closing via window chrome during `IsExporting` never cancels `_cts` — TTS export keeps writing files and mutating a dead view's bindings. **Fix:** implement `IDisposable` + `Closed`-event cancellation + `_disposed` guards.

**LEX-02 — LibraryViewModel sync SQLite on UI thread in collection/tag/cover paths** · `ViewModels/LibraryViewModel.cs:917, :1078, :2284, :2434` · performance/ui-thread · only favorites migrated to `EnqueueBackgroundWrite`; collection CRUD, tag enumeration, cover BLOB writes, sync `Refresh()` still block UI; jank scales with library size. **Fix:** route through existing async infrastructure; cache tags.

### Services

**SVC-01 — EPUB export drops astral-plane characters (swapped surrogate args)** · `Services/EpubExportService.cs:369-372` · correctness/data-loss · `XmlConvert.IsXmlSurrogatePair(s[i + 1], c)` passes (low, high) instead of (high, low) (verified); emoji/CJK-ext-B in ComicInfo metadata silently dropped. **Fix:** `IsXmlSurrogatePair(c, s[i + 1])`.

**SVC-02 — File associations: apply/verify disagree on UserChoice** · `Services/FileAssociationService.cs:46-78, :99-104, :120-139` · correctness/UX · `IsExtensionAssociatedWindows` honors `UserChoice` but apply/unassociate only touch `HKCU\Software\Classes`; Windows keeps the old default app while the app reports success. **Fix:** detect foreign UserChoice, warn/guide to Settings; per-extension results.

**SVC-03 — SingleInstance send blocks caller ~11 s; Dispose races listener** · `Services/SingleInstanceService.cs:82-102, :248-258` · performance/race · 6×(`Connect(1500ms)`+sleep) synchronous retry when no primary exists; `Dispose` waits 2 s then disposes `_cts` while `ListenLoopAsync` may still await. **Fix:** async send with bounded backoff off UI thread; cancel-and-observe listener task.

**SVC-04 — Log entry lost on rotation collision; Flush blocks caller** · `Services/LogService.cs:75-110, :227-250` · durability/performance · `Flush` waits on the calling thread up to 2 s (verified at `:99`); rotation `File.Move` inside the same try as the append — a locked `.1` swallows that entry. **Fix:** separate rotation try (fallback append-in-place); persistent `StreamWriter`.

**SVC-05 — Redirect handler drops/destroys POST body** · `Services/PluginDownloadService.cs:108-137` · correctness (latent) · second hop loses body (`ReferenceEquals(currentRequest, request)` false); first hop disposes the original request whose Content was transferred → disposed content sent. Latent (downloads use GET). **Fix:** snapshot body bytes, rebuild `ByteArrayContent` per hop.

**EPUB-C01 — CSS parser silently drops all non-`screen` at-rules incl. `@font-face`** · `Services/Epub/EpubCssParser.cs:287-291, :303-311` · functional/data-loss · only `@media all/screen/only screen` bodies are unwrapped; `@font-face`, `@supports`, `@page`, other `@media` discarded (verified). **Fix:** special-case `@font-face` → `EpubFontService`; unwrap conservatively or log dropped at-rules.

**OCR-01 — OCR `IsSupported` triggers synchronous recursive disk enumeration** · `Services/Ocr/OnnxOcrService.cs:366` (+ `OcrModelDiscovery.cs:86`) · performance/ui-blocking · cold-cache inventory scan on caller thread. **Fix:** pre-warm cache in background at construction; cache-only probe.

**OCR-05 — OCR detector preference: loose `Contains` match; `activeFolder` not resynced** · `Services/Ocr/OcrModelDiscovery.cs:140-149` · correctness · short prefs like `"det"` match any filename containing them; inventory can report a folder not containing the selected detector. **Fix:** exact Id/FileName equality first; sync `activeFolder`.

**TRN-01 — LlamaTokenizer never disposed** · `Services/Translation/OnnxTranslationService.cs:866-871` · resource-leak · `TokenizerWrapper` (IDisposable, native state) captured in closure, not disposed on every LlamaTokenizer-path model load. **Fix:** own it in `LoadedTranslationModel` and dispose with sessions (`:957-961`).

**TRN-02 — Translation input silently truncated at 480 tokens** · `Services/Translation/OnnxTranslationService.cs:899-900, :23` · correctness/data-loss · tail dropped with no log/flag. **Fix:** emit truncation warning.

**TRN-03 — Translation config falls back to wrong pad/eos silently; corrupt JSON throws raw** · `Services/Translation/OnnxTranslationService.cs:963-990` (+`JsonDocument.Parse` at `:975, :994, :1013`) · error-handling/correctness · missing `generation_config.json` (Optional in catalog) → `pad=1, eos=2` defaults → garbage/premature stop on Opus-MT. **Fix:** fail loudly when pad/eos unresolvable; wrap parses with descriptive errors.

### Data layer

**DAT-01 — Tag check-then-insert race → unhandled UNIQUE violation** · `Data/LibraryRepository.cs:991-1000` · concurrency · two threads tagging with the same new name both miss, both INSERT in a deferred tx. **Fix:** `INSERT ... ON CONFLICT(Name) DO NOTHING; SELECT Id`.

**DAT-02 — Explorer cover upsert race (4 parallel workers)** · `Data/ExplorerRepository.cs:57-94` · concurrency · UPDATE-then-INSERT collides on PK; cover cache entry lost (swallowed as warning). **Fix:** single `INSERT ... ON CONFLICT(FilePath) DO UPDATE`.

**DAT-03 — Read-then-write paths use deferred transactions → `SQLITE_BUSY_SNAPSHOT`** · `Data/LibraryRepository.cs:283,329,...,961`; `SessionRepository.cs:43`; `SettingsRepository.cs:360`; `ShortcutRepository.cs:81`; `ExplorerRepository.cs:55,110` · concurrency · WAL deferred upgrade is not retried by `busy_timeout` → sporadic "database is locked" (others already use IMMEDIATE). **Fix:** uniform `BEGIN IMMEDIATE` + retry on error 517/261.

**DAT-05 — SQL `NOCASE` folds ASCII only; Windows paths fold full Unicode** · `Data/AppDatabase.cs:13-16` (used at ~14 sites) · logic · non-ASCII filenames (e.g. `Cómics/ÁRBOL.cbz`) produce duplicate/missed `Library` rows. **Fix:** C#-computed case-fold key column.

**DAT-06 — ThumbnailCache unbounded (no cap/LRU)** · `Data/ThumbnailCacheRepository.cs:75-125` · performance · one BLOB row per page per book; only manual purge reclaims (ExplorerCovers is capped at 5,000 — the pattern exists). **Fix:** bounded cap + periodic prune.

**DAT-07 — `SharedBitmap.Lease` double-dispose → native use-after-free (latent)** · `Models/SharedBitmap.cs:39-45` · resource-leak · struct `Lease` has no dispose-once guard; double `Dispose()` steals a ref from another holder while Skia renders. Currently latent (`TryAcquireLease` unused). **Fix:** `Interlocked.Exchange`-clear `_owner` on first dispose.

### Views / UI

**VWB-01 — `FloatingPanelDragHelper.Cancel*` never releases pointer capture** · `Views/Helpers/FloatingPanelDragHelper.cs:139, :197` · pointer leak · `EndDrag/EndResize` release capture; cancel variants only clear flags (verified) → host stops receiving pointer events until next press-release. **Fix:** capture the control in `Begin*`, release in `Cancel*`.

**VWB-10 — No `PointerCaptureLost` reset; drag/resize flags stick** · `Views/Helpers/FloatingPanelDragHelper.cs:106-117, :141-163` (wiring e.g. `EpubReaderView.axaml.cs:2425-2432`) · state machine · external capture loss leaves `_dragging/_resizing == true` → bare mouse moves drag the panel. **Fix:** wire `PointerCaptureLost` → cancel+release; self-reset when button not pressed.

**VWB-04 — Browser translation is business logic in the view** · `Views/EpubReaderView.axaml.cs:1853-1884` · architecture/design (runtime risk low — caught) · provider URL construction + `Process.Start` in code-behind, untestable, bypasses VM command surface. **Fix:** `ITranslationLauncher` service or VM command.

**UI-01 — `BatchExportDialog` fixed `Height=640` clipped at window `MinHeight=600`** · `Views/BatchExportDialog.axaml:11` vs `Views/MainWindow.axaml:9, :221-223` · layout · header (close ✕) and footer partially unreachable at min window size (verified); `HelpDialog` shows the correct `MaxHeight`+`ScrollViewer` pattern. **Fix:** `MaxHeight` + outer `ScrollViewer`.

---

## 4. Low Severity (compact catalog)

### ViewModels — EPUB reader (ERVM)
| ID | Location | Type | Defect → Fix |
|---|---|---|---|
| ERVM-01 | `EpubReaderViewModel.cs:1215-1226` | concurrency | Dispose chains only `_pendingSearchTask`; in-flight chapter/TTS loads run against disposed book (bounded by EpubBook guards) → chain all reader tasks |
| ERVM-02 | `Annotations.cs:39-43` | exception-handling | Faulted annotation load silently ignored → log in faulted branch |
| ERVM-03 | `Annotations.cs:248` | logic | Scroll-mode bookmark at block 0 non-navigable (`> 0` vs `>= 0`, verified) → `>= 0` |
| ERVM-04 | `SettingsViewModel.cs:1177-1194` | exception-handling | `RefreshFileAssociationsAsync` fire-and-forget without catch (sibling has one) → try/catch+log |
| ERVM-06 | `Search.cs:276` vs `:299` | logic | Scroll fallback ignores `SearchCaseSensitive` (verified) → hoist comparison |
| ERVM-07 | `Options.cs:46-61` | concurrency | Debounced save serializes live UI-mutated settings (torn snapshot) → clone on UI thread (`Clone()` exists) |
| ERVM-08 | `Options.cs:30-36` + ~40 call sites | performance | Sync SQLite writes on UI thread under 5 s busy_timeout contention → route through debounce |
| ERVM-09 | `Search.cs:33,45-54` | memory | Unbounded search plain-text cache, never evicted → LRU cap or clear on close/dispose |
| ERVM-10 | `Tts.cs:623-671` | concurrency | Duplicate next-chapter loads can double-speak (guards pass before serial bump) → track in-flight load |
| ERVM-11 | `Tts.cs:462-463` | ui-thread | `OnTtsLoadingChanged` posts without `_disposed` guard (inconsistent with siblings) → add guard |
| ERVM-12 | `EpubReaderViewModel.cs:64` | concurrency | Non-volatile `_disposed` read from background (SettingsViewModel uses Interlocked int) → volatile |

### ViewModels — Library/Explorer/dialogs (LEX)
| ID | Location | Type | Defect → Fix |
|---|---|---|---|
| LEX-03 | `ExplorerViewModel.cs:3027-3032, :1755-1760` | resource-leak | `_incrementalCoverCts` cancelled, never disposed (verified) → EXPL-07 pattern |
| LEX-04 | `ExplorerViewModel.cs:1240-1245` | exception-handling | `GetLibrarySnapshot()` outside the task's try → unobserved fault; move inside |
| LEX-05 | `BatchExportViewModel.cs:513-520` | resource-leak | CTS swap cancels without disposing → shared CTS-slot helper |
| LEX-06 | `BatchExportViewModel.cs:610, :658-667` | robustness | Crash orphans `.tmp_{guid}` files in output dirs → sweep on dialog open |
| LEX-07 | `AudioExportDialogViewModel.cs:390-391, :484-485` | resource-leak | Same CTS swap pattern → shared helper |
| LEX-08 | `TranslationWindowViewModel.cs:86, :122-125` | logic | Stale `SelectedTarget` after `Targets.Clear()` (`??=` doesn't null) → validate membership |
| LEX-09 | `ExportDialogViewModel.cs:275, :322-324` | concurrency | Completion path mutates shared state unguarded → session-token with `ReferenceEquals` |
| LEX-10 | `ComicEffectsViewModel.cs:127-144, :176-191` | robustness | `_suppressSync` without try/finally (preset path has it) → wrap; stuck flag kills live preview |
| LEX-11 | `HelpDialogViewModel.cs:137-138` | event hygiene | Singleton subscriptions without unsubscribe path (bounded today) → named field + IDisposable |

### ViewModels — Comic reader (RVW)
| ID | Location | Type | Defect → Fix |
|---|---|---|---|
| RVW-01 | `ReaderViewModel.cs:697` (verified, no `-=` anywhere) | resource-leak | `Effects` events never unsubscribed, Effects never disposed → unsubscribe+dispose |
| RVW-02 | `ReaderViewModel.cs:738-758, :2114-2134, :2152-2190` | exception-handling | `_suppressEffectsSync` without try/finally → stuck flag disables persistence |
| RVW-03 | `ReaderViewModel.cs:1075-1084` | logic | Webtoon branch returns before corrupt-page state reset → stale banner |
| RVW-04 | `ReaderViewModel.cs:2050-2051` | memory | `PageRotations` dict grows unbounded → prune on navigation/close |
| RVW-05 | `ReaderViewModel.cs:3027-3028` | robustness | `Math.Clamp(min>max)` on degenerate panel → ArgumentException; early-return on 0-size |
| RVW-07 | `ReaderViewModel.cs:2195, :2867, :3611, :4034` | performance | Discovery re-runs per settings-panel open → cache with TTL, off-thread |
| RVW-08 | `ReaderViewModel.cs:4241-4242` | concurrency | Effect params read off UI thread inside crop task → snapshot on UI thread |
| RVW-09 | `ReaderViewModel.cs:156-168, :180-187` | resource-leak | Posted bitmap set/dispose may never run at shutdown → dispose synchronously when `_disposed` |
| RVW-10 | `ReaderViewModel.cs:547` | resource-leak | `_panelDetector` never disposed (verify IDisposable) → dispose in `Dispose` |
| RVW-11 | `ReaderViewModel.cs:1111` | exception-handling | `catch { }` around page-size probe → log at debug |
| RVW-12 | `ReaderViewModel.cs:3758-3790` | exception-handling | OCR run pre-try region unguarded, fire-and-forget → wrap body, reset flag in finally |
| RVW-13 | `ReaderViewModel.cs:32-69, :140` | concurrency | `_loading` plain bool cross-thread → volatile/Interlocked |
| RVW-14 | `ReaderViewModel.cs:3886` | concurrency | Model unload uncancellable (`ct` not passed) → pass ct / check `_disposed` |
| RVW-15 | `ReaderViewModel.cs:946` | other | Post without `_disposed` check keeps VM alive briefly → guard inside lambda |

### ViewModels — Shell/tabs (MWV)
| ID | Location | Type | Defect → Fix |
|---|---|---|---|
| MWV-06 | `MainWindowViewModel.cs:604` (+10 sites) | exception-handling | `_ = RefreshAsync()` unobserved; `ApplyRefreshSnapshot` outside internal try → route via `FireAndForget` |
| MWV-07 | `MainWindowViewModel.cs:480-482` | logic | Restored tabs missing from `_tabHistory` → MRU close picks wrong successor |
| MWV-08 | `MainWindowViewModel.cs:1744-1747` | concurrency | CTS disposed immediately after Cancel races in-flight delay → cancel-only or generation counter |
| MWV-09 | `MainWindowViewModel.cs:1831` | ui-thread | Shutdown `task?.Wait(2000)` blocks UI up to 2 s → async save-all |
| MWV-10 | `MainWindowViewModel.cs:1968` (sub `:546`) | memory-leak | `_observedEpubVm` nulled without `-=` → delegate survives until GC |
| MWV-11 | `MainWindowViewModel.cs:999-1064` | resource-leak | No try/catch between source open and attach → leaked file handles on failure |
| MWV-12 | `MainWindowViewModel.cs:844` | concurrency | Adjacent-open bypasses `_openingTabsByPath` dedupe → concurrent opens of same tab |
| MWV-13 | `MainWindowViewModel.cs:1260` | logic | `addToLibrary` derived from current tab, not prompting tab → capture source tab |

### Data layer (DAT)
| ID | Location | Type | Defect → Fix |
|---|---|---|---|
| DAT-08 | `LibraryRepository.cs:452-453, :517-518` | logic | `TryParse` result ignored → year-0001 dates; use UtcNow fallback |
| DAT-09 | `LibraryRepository.cs:377-382` | logic | 1-page comic always computed Unread (guard order) → test last-page first |
| DAT-10 | `AppDatabase.cs:81-89` | resource-leak | Failed `Open()` leaks connection handle → try/catch-dispose-rethrow |
| DAT-11 | `AppDatabase.cs:119-268, :307-316` | robustness | Migration in ~10 implicit txs, no `user_version`, `sqlite_master` read before BEGIN → one IMMEDIATE tx + version stamp |
| DAT-12 | `LibraryRepository.cs:280-318, :320-347, :768-820` | logic | Deleted books re-surface via SessionTabs + retained thumbnails → delete SessionTabs rows on removal |
| DAT-13 | `ExplorerRepository.cs:30-31` | dead code | `EscapeLikePattern` unused → delete |

### Services (SVC)
| ID | Location | Type | Defect → Fix |
|---|---|---|---|
| SVC-06 | `PluginDownloadService.cs:288-290` | durability | Dictionary update deletes old install **before** move (verified) → rename-swap-restore |
| SVC-07 | `PluginDownloadService.cs:500-501, :545-546` | integrity | Existing model files skipped without hash check → verify when SHA known, re-download on mismatch |
| SVC-08 | `PluginDownloadService.cs:706-710` | security (limited) | Colon check on first path segment only → NTFS ADS in later segments; check all segments |
| SVC-09 | `ZipComicSource.cs:40-42` | consistency | ComicInfo matched only at archive root vs any-depth in SharpCompress path → shared finder |
| SVC-10 | `SharpCompressComicSource.cs:227-229` | consistency | ComicInfo state set before parse can fail → assign after success |
| SVC-11 | `PageCacheManager.cs:21-22, :341-359` | memory | `_sizeCache`/`_infoCache` never evicted (bounded per book) → window with bitmaps |
| SVC-12 | `PdfComicSource.cs:109-118` | performance | PDF export render→PNG→re-encode round trip → pass decoded bitmaps |
| SVC-13 | `PlatformService.cs:719` | dead code | `headerSize == 40 ? 40 : 40` identical branches → implement V5 header or remove |
| SVC-14 | `PlatformService.cs:344` | robustness | Clipboard format id cached as 0 on registration failure → don't cache failures |
| SVC-15 | `LocalizationService.cs:120-128` | performance | Allocation per `Translate` call (`Distinct()` chain) → cache resolved chain |

### EPUB services (EPUB-C)
| ID | Location | Type | Defect → Fix |
|---|---|---|---|
| EPUB-C02 | `EpubBook.cs:293-304` | performance | Fallback path re-reads/re-parses chapter per call → memoize |
| EPUB-C03 | `EpubBook.cs:508-521` | logic/perf | Cross-chapter anchor fallback scans all chapters, first-match wins → precomputed anchor index |
| EPUB-C04 | `EpubBook.cs:330-348` | concurrency (benign) | CSS cache check-then-act duplicate work → `ConcurrentDictionary.GetOrAdd` |
| EPUB-C05 | `EpubHtmlParser.cs:566-568` | data loss | Undecodable entities replaced by space (words can fuse) → keep verbatim or U+FFFD |
| EPUB-C06 | `EpubHtmlParser.cs:647→:719→:818` | logic (benign) | `table` element duplicated in `ancestors` → drop second Add |
| EPUB-C07 | `EpubHtmlParser.cs:1130-1141` | edge logic | Trailing `←/↑/▲` stripped from legitimate text → require preceding whitespace |
| EPUB-C08 | `EpubHtmlParser.cs:602, :694, :763`; `Fb2Parser.cs:343, :364` | robustness/DoS | Unbounded recursion → StackOverflow on deeply nested markup; depth cap (e.g. 64) |
| EPUB-C09 | `Fb2Parser.cs:656-661` | edge case | File named exactly `.fb2.zip` → empty title; fallback name |
| EPUB-C10 | `MarkdownBookParser.cs:463-465` | functional | Raw HTML blocks parsed with empty `chapterHref` → relative img/link unresolved; pass base dir |
| EPUB-C12 | `MarkdownBookParser.cs:657-713` | security (limited) | Symlink inside baseDir escapes lexical prefix check → resolve link target, re-check |

### OCR / Translation (OCR/TRN)
| ID | Location | Type | Defect → Fix |
|---|---|---|---|
| OCR-02 | `OnnxOcrService.cs:385-391` | correctness | `ct` honored only at task start; discovery I/O uncancellable → thread ct into discovery |
| OCR-03 | `OnnxOcrService.cs:488-495, :507-514` | robustness (latent) | Timeout path disposes result only `if IDisposable`; `task.Wait` blocks pool thread; no prod callers → constrain generic |
| OCR-04 | `OcrModelDiscovery.cs:47-52` | error-handling | Preferred folder returned even when `CreateDirectory` threw → return null/fallback |
| OCR-06 | `WindowsOcrService.cs:222-225` | observability | Catch-all returns message without stack/log despite `_log` available → log + HRESULT |
| TRN-04 | `OnnxTranslationService.cs:291, :307` | performance | `sb.ToString()` per segment → O(n²) copying; report counts only |
| TRN-05 | `OnnxTranslationService.cs:567-577` | edge logic | Hard break after 12 identical tokens cuts legitimate repetitive content → raise threshold + marker |
| TRN-06 | `TranslationModelDiscovery.cs:139-140` | validation | Skips **every** `.onnx` file in required-file check → skip only resolved encoder/decoder |

### Views / UI (VWB/UI)
| ID | Location | Type | Defect → Fix |
|---|---|---|---|
| VWB-02 | `MainWindow.axaml.cs:37-40, :1664-1667` | null-safety (latent) | `OnKeyUp` derefs `_vm` unguarded; parameterless ctor leaves it null → guard or remove ctor |
| VWB-03 | `EpubReaderView.axaml.cs:2406` | fragile coupling | Hardcoded list-item prefix length `2` → expose rendered prefix on block model |
| VWB-05 | `EpubReaderView.axaml.cs:2316` | async void | `SelectionCopy_Click` async void (guarded today) → `FireAndForget` helper |
| VWB-06 | `ExplorerView.axaml.cs:583-593` | exception-handling | Empty catch swallows unexpected faults → Trace-level log |
| VWB-07 | `LibraryView.axaml.cs:637-659` | event/timer leak | `_autoScrollTimer` stopped but never disposed/unsubscribed (bounded) → dispose on detach |
| VWB-08 | `MainWindow.axaml.cs:828+` | performance | Visual tree re-walked per key event → cache active view |
| UI-02 | 34 sites across 9 XAML files | theming | Modal scrim hexes hardcoded in 4 alphas; no `OverlayBrush` resource → theme-aware resource |
| UI-04 | `ExplorerView.axaml:778-786` | functional | Folder rows show dead `—` placeholder in Size column → compute async or hide |
| UI-05 | `EpubReaderView.axaml:300-309` | maintainability | Highlight hex duplicated in `Background`+`Tag`; no accessible name → shared swatch model |
| UI-06 | `AudioExportWindow.axaml:7-9`; `TtsSettingsWindow.axaml:8-10` | layout | `SizeToContent=Height`+`CanResize=False`, no ScrollViewer → bottom controls unreachable on short screens |
| UI-07 | `JustifiedParagraphControl.cs:23-30, :103` | memory | Static unbounded `BrushCache` (inline HTML colors arbitrary); SelectionBrush not theme-aware → LRU cap + theme |
| UI-08 | `MainWindow.axaml:38,42,92`; `EpubReaderView.axaml:311-316,192,216-217`; etc. | accessibility | Glyph/emoji-only buttons lack `AutomationProperties.Name` → localized names |
| UI-09 | `AppStyles.axaml:4-22` | accessibility | `tb-win-btn` missing `:focus-visible` style → add |

---

## 5. Informational / Intentional

| ID | Location | Note |
|---|---|---|
| UI-10 | `ColorSwatchButton.cs:15-19, :68-70, :112` | White default seeds ColorView pre-binding; new brush per update (GC churn on drag) |
| UI-11 | `EpubReaderView.axaml:193,219`; `ExplorerView.axaml:779,789,803`; `LibraryView.axaml:403,411` | `$parent[UserControl]` cast chains fragile under re-nesting; prefer named-element bindings |
| UI-12 | `app.manifest:1-9` | No `<dpiAwareness>` declared; mixed-DPI correctness relies on Avalonia runtime; test canvas across DPI switches |
| VWB-09 | `BatchExportDialog.axaml.cs` | Static DragOver/Drop handlers never removed — intentional, leak-free; do not "fix" |
| EPUB-C11 | `MarkdownBookParser.cs:283` | GFM table leniency (header cell count ≠ separator) — deliberate |
| EPUB-C13 | `TextBookParser.cs:18`; `Fb2Parser.cs:241` | `Encoding.RegisterProvider` per Open (idempotent; EpubBook uses once-registration) |
| EPUB-C14 | `OpenAlAudioPlayer.cs:301-321` | Queue-full + paused >30 s drops buffers (CONC-10) — documented trade-off |

---

## 6. Excluded / Corrected Finding

**UI-03 (excluded after verification):** the audit claimed a wheel dead-zone in `ComicCanvasControl.ComputeWheelAction` mapping `deltaY` to `PanVertical` when content is wide-but-short. Direct re-reading shows lines 731-732 return **`PanHorizontal`** (applied to `_panX` at `:793-797` with a valid clamp), i.e. intentional horizontal pan, not a dead zone. The finding is reclassified as a UX observation (vertical wheel pans wide content horizontally instead of turning pages) and moved to the improvements report.

---

## 7. Cross-Cutting Patterns

1. **Check-then-write races** (DAT-01/02, EPUB-C04, MWV-12) — solvable with UPSERT statements / dedupe maps instead of locks.
2. **Cancel-without-dispose CTS swaps** (LEX-03/05/07, MWV-08) — one shared CTS-slot helper removes the class.
3. **Suppress-flag without try/finally** (RVW-02, LEX-10) — silent state blackouts after any handler exception.
4. **Sync DB/enumeration on UI thread** (LEX-02, MWV-05, RVW-06/07, ERVM-08, OCR-01, SVC-15) — incomplete off-thread migration.
5. **Fire-and-forget with unguarded pre-try regions** (LEX-04, RVW-12, MWV-06, ERVM-04).
6. **Unbounded caches** (DAT-06, ERVM-09, UI-07, RVW-04, SVC-11) — eviction discipline exists in some layers (ExplorerCovers, renderer LRU) but not others.
7. **Pointer-capture lifecycle** (VWB-01/10) — three duplicated drag implementations, two defective cancel paths.

---

## 8. Limitations

- Static analysis only: no runtime execution, no repro of races under load; trigger scenarios are inferred from code paths.
- Line numbers refer to the working tree as of 2026-12-31.
- Latent findings (OCR-03, DAT-07, VWB-02, SVC-05) have no current production trigger path; they are cataloged because they will activate on refactor.
- Behavior of third-party native code (sherpa-onnx, OpenAL Soft, WinRT OCR, PDFtoImage) is taken as documented.
