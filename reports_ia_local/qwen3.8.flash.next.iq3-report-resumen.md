# LupasReader — Summary of the three reports

This document indexes what each report in `reports_ia_local/` contains, how it was produced, the volumetrics of each, and the five hottest places in the code. All three reports cover **only** the sources under `src/LupasReader` (128 files, 69,649 lines) and do not reuse any pre-existing report in `reports/`.

Read order: technical report → defect catalog → improvement proposals. The proposal IDs (`IMP-*`) reference the defect IDs (`SH-*`, `LI-*`, …), so the catalog is the lookup table the other two point at.

---

## 1. `qwen3.8.flash.next.iq3-report-tecnico.md` (technical design)

| | |
|---|---|
| Size | 408 lines · ~3,500 words · 13 sections · 3 Mermaid diagrams |
| Language | English (as requested) |
| Evidence | every claim is a `file:line` reference against the current source |
| Packages | Avalonia 11.2.3 (+Skia), CommunityToolkit.Mvvm 8.3.2, Microsoft.Data.Sqlite 11.0.1, ONNX Runtime 1.17.1, Microsoft.ML.Tokenizers 1.0.2, `org.k2fsa.sherpa.onnx` `[1.12.0, 2.0.0)`, Silk.NET.OpenAL 2.22.0, SharpCompress 0.50.12, PDFtoImage 5.0.0 |

Contents:

1. **Product and runtime profile** — target framework, Avalonia version, SkSharp/Magick/ONNX/Sherpa package pins, single-window desktop app.
2. **Layered architecture** — Mermaid diagram of Models → Data → Services → ViewModels → Views/Controls, plus a subsystem inventory table with verified line counts per area.
3. **Process model, startup and shutdown** — `Program.cs` → `App.axaml.cs` boot order, single-instance mutex + IPC pipe, crash handler registration order, `DisposeShutdownResources` sequence.
4. **Dependency wiring and object lifecycle** — the full singleton list registered at `App.axaml.cs:204-238`, with a lifecycle column; the fact that no per-tab scope exists.
5. **Concurrency and threading model** — table of every gate/lock (`_loadGate(2,2)`, `_thumbGate(3)`, `_ioLock(1,1)`, `LibraryCoverDecodeGate(5)`, TTS pipeline gate), plus the worker/pool-thread ownership map and the OpenAL thread-affinity note.
6. **Persistence layer** — SQLite file layout, WAL/`busy_timeout=5000`/checkpoint/`VACUUM` behaviour (`AppDatabase.cs:86,115`), the 12-table schema, PRAGMA list, absence of `user_version` and FKs, migration-by-`ALTER` strategy.
7. **Comic subsystem** — source selection and magic sniffing, the no-on-disk-extraction posture with the cap constants (`ComicSourceHelpers.cs:14-20`), solid-archive sequential reader, page cache windows, canvas rendering pipeline, webtoon mode, guided-view panel detector stages, thumbnail pipeline.
8. **Ebook subsystem** — EPUB/FB2 parse chain, pagination and justification control, search plain-text cache, annotation repository.
9. **TTS, audio and OCR/translation engines** — Piper/Sherpa/OpenAL layering, ffmpeg export contracts (cover embedding), ONNX OCR session pool and translation decode path.
10. **UI layer, styles and localization** — view/VM pairing, control library, `AppStyles.axaml`, the localization fallback chain (`LocalizationService.cs:120-128`).
11. **Platform integration and packaging** — HKCU file associations, clipboard Win32 posture, publish/`RemoveCreatedumpFromPublish` target, conditional ffmpeg asset (`LupasReader.csproj:24-25,57-59`), `app.manifest` contents.
12. **Observability** — `LogService` policy, crash report writing, `Trace` usage in `Program`/`SingleInstanceService`.
13. **Coverage manifest** — a 128-row table (file, line count, area, how it was read) totalling **69,649 lines**: `Services` 58/24,483 · `ViewModels` 18/20,484 · `Views` 28/17,381 · `Data` 9/2,794 · `Controls` 4/3,162 · `Models` 6/678 · `Styles` 1/234 · root 4/433; `.cs` 112/62,304 · `.axaml` 15/7,285 · `.csproj` 1/60.

---

## 2. `qwen3.8.flash.next.iq3-report-bugs.md` (defect catalog)

| | |
|---|---|
| Size | 807 lines · ~8,500 words · 6 sections |
| Findings | **192** — 0 Critical · 10 High · 76 Medium · 106 Low |
| Detail level | 109 fully evidenced entries (verbatim snippet + impact + fix + confidence), 192 indexed rows |
| Structure | §1 scale & taxonomy · §2 defect index (154 rows) · §3 severity × type matrix · §4 detailed catalog by subsystem · §5 disproved claims · §6 verified-hardened |

Family breakdown (ID prefix = subsystem): `SH` 56 (shell/boot/DI/keyboard/platform) · `DA` 23 (data & persistence) · `CM` 17 (comic) · `AU` 17 (TTS/audio) · `LI` 18 (library) · `EX` 11 (explorer) · `OC` 10 (OCR) · `SE` 10 (settings) · `TR` 9 (translation) · `BX` 9 (export/batch) · `EP` 8 (EPUB/FB2) · `XX` 3 (cross-cutting counts) · `ST` 1 (styles).

Type top counts: `logic` 44 · `perf` 23 (2 High) · `concurrency` 18 (1 High) · `ui-blocking` 11 (1 High) · `error-handling` 15 · `validation` 10 · `unbounded-growth` 9 (1 High) · `lifecycle` 8 · `resource-leak` 6 · `security` 6 · `duplication` 7 · `memory` 4 (2 High) · `lifecycle-leak` 3 (2 High) · `i18n` 4 · `a11y` 3 · `culture` 5 · `api-debt` 4 · `robustness` 3 · `persistence` 3 · `correctness` 2 · `quality`/`input`/`hit-test` 1 each.

Three claims that the catalog records as **disproved by experiment** (§5): PNG-cover M4B/MP3 embedding with `-c:v copy` (run against the bundled `Assets/Tools/ffmpeg.exe`, both outputs valid), "the translation model is loaded twice per bridge" (the single-model path reuses it), and "nested `SqliteDataReader` in `GetByPath` throws" (measured with `Microsoft.Data.Sqlite` 11.0.1 — the outer reader keeps its position, so that item became a Low perf/fragility note `DA-01`).

§6 lists the areas that were audited and found hardened (XXE/DTD, zip-slip & zip-bomb caps, link-scheme whitelist, parameterized SQL, SHA-256 pinned downloads, clipboard `GlobalFree` ownership, `SharedBitmap` ref-counting, ordinal natural sorting, invariant settings round-trips) — those are deliberately *not* in the defect list, so the catalog should not be read as "everything wrong with this code".

---

## 3. `qwen3.8.flash.next.iq3-report-mejoras.md` (improvement proposals)

| | |
|---|---|
| Size | 254 lines · ~3,600 words · 6 sections |
| Proposals | **26** (`IMP-01 … IMP-26`): 6 structural, 20 subsystem-level |
| Per proposal | anchor lines, change description, **cost** (S/M/L/XL), **benefit** (linked defect IDs), **risk** + mitigation |
| Roadmap | 6 phases (0 hygiene → 5 structural decomposition) with effort and payoff table |

Structure: §1 why these proposals (three structural observations: singleton graph with no ownership boundaries, inconsistent I/O discipline, nine caches with one eviction rule) · §2 structural proposals (ownership/disposal graph, subscription convention, god-VM decomposition, single-source state, unit of work + numbered migrations, shared bounded cache policy, async discipline rule, prewarm service) · §3 subsystem proposals (solid archives, thumbnail cache symmetry, library diff-patch, off-thread EPUB pagination, busy-state contract, audio export pipeline, ONNX resource reuse, atomic plugin install, backup contract, shortcut table dispatch, globalization, manifest/DPI, layout-derived constants, startup prewarm, test seams, logging discipline, accessibility, security posture) · §4 explicit non-changes (verified-hard code that must not be "fixed") · §5 phase summary · §6 measurement plan with 7 counters/metrics and their instrumentation.

---

## 4. Hotspots (highest concentration of findings)

1. **`Services/Epub/OpenAlAudioPlayer.cs` — OpenAL context thread affinity.** `MakeContextCurrent` is reached only through `EnsureOpen` (`:200`, early-return at `:176-177`) while `Pause`/`Resume`/`Stop` (`:364,377,396`) call `_al.*` from the caller's thread and the Sherpa pipeline binds the context on a pool thread (`SherpaTtsService.cs:394 → :483`). Result: silent no-op pause/volume/stop (`AU-01`) plus the 30 s pause-grace path (`AU-02`). One fix (rebind at every public entry) removes a whole audio bug cluster.
2. **`Services/Sources/SharpCompressComicSource.cs` + `Services/PageCacheManager.cs` — solid archive cost and cache growth.** Every eviction from the 256 MB solid cache routes a page request through a full re-decompression from entry 0 (`:324-375`, `:386-387`), while the raw+processed page caches are unbounded with `precacheCount` allowed up to 200 (`:305-310`). This is the main latency and memory risk for large `.cbr`/`.cb7` webtoons (`CM-02`, `CM-03`, `CM-05`, `CM-11`).
3. **`ViewModels/LibraryViewModel.cs` — refresh, rebuild and lifetime.** Singleton that is never disposed (`:753-768`), full `DisplayItems.Clear()` rebuild on every filter/search tick (`:1114`), 600 px cover decodes with no shared cache (`:564`), deferred-dispose closures (`:1107-1136`), and the synchronous refresh path called from six mutation sites (`:917`). Five High findings in one file (`LI-01 … LI-05`, plus `LI-08`, `LI-11`, `LI-12`).
4. **UI-thread SQLite everywhere (data layer shape).** Because the repositories are synchronous and there is no unit of work (`AppDatabase.cs:81-89`, `DA-19`), short DB work lands on the dispatcher in `LibraryViewModel.cs:917`, `ShortcutService.cs:22,364`, `ExplorerViewModel.cs:2891-2954` / `Views/ExplorerView.axaml.cs:602`, `SettingsViewModel.cs:1082`, `ExportDialogViewModel.cs:173-245` and `LibraryBackupService.cs:131`. `IMP-05` + `IMP-07` address all of them.
5. **`Views/MainWindow.axaml.cs` + `App.axaml.cs` — lifetime and shutdown ordering.** Anonymous VM lambdas never unsubscribed (`:99-289`) against a singleton VM root (`App.axaml.cs:237`), an unjoined purge task (`:58`) disposed at `:167`, crash handlers registered after the container build (`:37-40` vs `:42-53`), and a duplicated `BatchExportVm.PropertyChanged` subscription (`:99` and `:217`). `SH-01 … SH-06`, `SH-11`, `SH-12`, `LI-01`.

---

## 5. How the analysis was performed (and how much is covered)

- **Coverage:** all 128 source files were read; the manifest in the technical report §13 lists every file with its line count, so coverage is verifiable rather than claimed. Line counts were taken with `[IO.File]::ReadAllLines` (not `Measure-Object`), which is why the manifest is authoritative.
- **Method:** eight parallel deep reads (comic, ebook, TTS/audio, OCR/translation, data/persistence, shell+boot+DI, library/explorer/settings/export, and a comic retry pass) plus cross-cutting pattern greps over the whole tree (`async void`: 7 sites; sync-over-async: 10 sites; bare `catch {}`: 37 files — all tabulated in catalog §4.8).
- **Empirical checks:** two defects were tested rather than argued — the ffmpeg cover-embedding contract (run with the bundled `src/LupasReader/Assets/Tools/ffmpeg.exe`) and the nested `SqliteDataReader` behaviour (throwaway `Microsoft.Data.Sqlite` console test). One High-severity claim was thereby demoted and one was removed entirely, which is why §5 of the catalog exists.
- **Audit markers:** pre-existing tags in the source (`HIG-*`, `SEC-*`, `DAT-*`, `CONC-*`, `AI-*`, `SHL-*`, `SRC-*`, `EXP-*`, `COM-*`, `PERF-*`, `EXPL-*`) denote already-applied fixes, so the catalog reflects current behavior only; those marked sites were re-read and reported as fixed or not, never assumed.
