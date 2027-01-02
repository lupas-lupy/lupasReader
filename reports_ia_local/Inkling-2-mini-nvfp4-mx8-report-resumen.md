# LupasReader — Summary Report

| | |
|---|---|
| **Document** | Summary of all four reports |
| **App** | LupasReader (`src/LupasReader`) |
| **Date** | 2027-01-01 |
| **Scope** | `src/LupasReader` only — static analysis, no builds run |

This report is a brief overview of the other three documents in `reports_ia_local/`.
Read the detailed files for evidence; this file is intentionally a map, not a repeat.

---

## The four reports

### 1. Technical design
**File:** `Inkling-2-mini-nvfp4-mx8-report-tecnico.md`

- **Purpose & capabilities** — .NET 10 / Avalonia 11.2.3 desktop reader: comics/manga (CBZ/CBR/CB7/CBT/PDF/EPUB/folder), native eBook reader (EPUB 2/3, FB2, Markdown, TXT), SQLite library, mixed tabs, local AI (OCR/TTS/translation), exports, localization, shell (single instance, CLI, crash reports).
- **Stack** — Avalonia 11.2.3, CommunityToolkit.Mvvm 8.3.2, SkiaSharp, SharpCompress, PDFtoImage, ONNX Runtime + sherpa-onnx, Silk.NET.OpenAL, Microsoft.Data.Sqlite, bundled FFmpeg (~110 MB embedded).
- **Architecture** — MVVM + singleton-only DI, static `ComicSourceFactory`/`PlatformService`, `SharedBitmap` refcount wrapper, custom `ICustomDrawOperation` pipeline.
- **Data** — 11 SQLite tables, ad-hoc migrations, synchronous repositories (`LibraryRepository` 959 lines is the heavyweight).
- **Startup** — single instance → DI → theme/crash wiring → session restore → IPC listen loop.
- **Hotspots** — god classes: `ReaderViewModel` (3,910), `ExplorerViewModel` (2,866), `LibraryViewModel` (2,356), `SettingsViewModel` (1,663), `MainWindowViewModel` (1,786).

### 2. Improvements
**File:** `Inkling-2-mini-nvfp4-mx8-report-mejoras.md`

- **Architecture & patterns** — split mega view models (P1), remove view-layer DI (P1), lazy VM materialization, `IComicSourceFactory` injection, shared export pipeline, export-options panel control, modal dialogs, typed settings groups, RAII bitmap leases.
- **Technical & robustness** — EPUB parser depth cap (P1), schema version guard, translation fallback fail-loud (P1), volatile ActiveEngine, async TTS pipelines, transaction consistency, log swallowed exceptions, centralized constants.
- **Performance** — LRU thumbnail cache, PDF page cache, solid-stream cache, EpubComicSource sync path, thumbnail TTL sweep.
- **Functional** — accessibility (modal windows, keyboard-first), tab reordering, export toasts, whole-book search, metadata card enrichment, startup purge.
- **UX & polish** — typed command parameters, dead-code removal, `x:DataType` consistency, localized brand strings, style tokens.
- **Security & privacy** — single catalog for downloads, file-association confirmation, ffmpeg download consent.

### 3. Bugs
**File:** `Inkling-2-mini-nvfp4-mx8-report-bugs.md`

- **Critical:** none found.
- **High (4):** unbounded EPUB parser recursion; silent BPE→Unigram translation fallback; view-layer DI access; `SettingsRepository.SaveAll` manual mirror (silent data loss).
- **Medium (16):** non-transactional canonical path reads; dead OCR test-path code; plain-string `ActiveEngine`; blocking TTS waits; un-rolled-back SAPI side effects; DI misuse in OCR/library/batch; solid-stream re-open per evicted page; PDF per-page rendering; non-LRU cache eviction; no schema-version guard; metadata fallback gap; RoInitialize swallow; duplicated export XAML; hardcoded catalog strings; orphan purge before UI init.
- **Low (20):** dead code (`EscapeLikePattern`, `MathHelpers`), 50+ trailing blank lines, SharedBitmap CAS loop, unlocalized help strings, unlocalized XAML catalog names, hardcoded brand strings, dead `IsDefault` clause, O(n) IsInstalled, string-typed commands, magic strings in XAML, etc.
- Every finding is labeled **✓** (verified directly this run) or **◈** (survey-verified, not fully re-read here).

### 4. Summary (this file)
**File:** `Inkling-2-mini-nvfp4-mx8-report-resumen.md`

- A 2-page map of the other three reports. No findings are repeated; see the detailed reports for evidence.

---

## Headline stats

| Metric | Value |
|---|---|
| Source files (`src/LupasReader`, excluding `bin/`, `obj/`) | 134 |
| Total lines (C#/XAML/JSON, incl. 6 locale files × 788) | ~74,400 |
| C# files | ~85 |
| XAML files (`.axaml` + styles) | 15 |
| JSON locale files | 6 (786 keys each, identical coverage) |
| Test projects (not in `src/`) | `LupasReader.Tests` (102), `LupasReader.HeadlessTests` (18) |
| God classes (> 1,500 lines, C#) | 6 |
| Top files (lines) | ReaderViewModel 3,910 · ExplorerViewModel 2,866 · EpubReaderView.axaml.cs 2,470 · LibraryViewModel 2,356 · MainWindowViewModel 1,786 |
| Singleton-only DI graph | yes — all ViewModels/services registered as singletons |
| Tests for critical flows | partially (guided view, panel detection, webtoon layout not visibly covered) |

## What this analysis explicitly does NOT claim

- No runtime profile, benchmark, or build was performed.
- No security audit beyond the already-defended SEC-04/05/06/07 / `DtdProcessing.Prohibit` /
  sha-256 pins visible in the code.
- Line numbers reflect the tree at the date of this analysis; they may drift after edits.
- Findings are judgement, not measurement; severity levels are editorial.
- Existing reports in `reports_ia_local/` (from other tools) were **not** read or reused.

## Recommended next steps

1. Address the four High findings first (parser cap, translation fallback, view-layer DI, SaveAll mirror).
2. Split the mega view models following the `EpubReaderViewModel` partial-class pattern.
3. Adopt modal dialogs and `x:DataType` consistently.
4. Add a `user_version` schema guard.
5. Re-run this analysis after fixes to track drift.
