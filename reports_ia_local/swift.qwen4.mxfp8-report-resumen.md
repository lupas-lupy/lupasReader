# LupasReader — Audit Summary

| | |
|---|---|
| **Document** | swift.qwen4.mxfp8-report-resumen.md |
| **Date** | 2026-12-31 |
| **Purpose** | Concise summary of the three audit reports in this folder and of the overall conclusions |

---

## 1. The Audit Campaign

- **Target:** `src/LupasReader` — LupasReader v1.0.0, an Avalonia 11.2.3 / .NET 10 desktop comic (CBZ/ZIP/RAR/7Z/TAR/PDF/folder) and ebook (EPUB/FB2/Markdown/TXT) reader with offline TTS, OCR, and machine translation.
- **Coverage:** 100% of the source tree — 135 source/config files, ~74,400 lines (excluding `bin/`/`obj/`).
- **Method:** 10 parallel line-by-line module audits (EPUB reader VMs; XAML/controls/locales; library/explorer VMs; EPUB format services; core services + sources; view code-behind; ReaderViewModel; shell/tab VMs; OCR + translation; data + models), followed by direct spot-verification of 11 representative claims against the source: **10 confirmed exactly, 1 disproven and excluded** (the claimed comic-wheel "dead zone" — the code intentionally pans wide content horizontally).
- **Language:** all reports in English, as requested.

## 2. Report 1 — Technical Design (`swift.qwen4.mxfp8-report-tecnico.md`)

Describes how the application is built:

- **Stack:** Avalonia 11.2.3, CommunityToolkit.Mvvm, Microsoft.Extensions.DependencyInjection (single composition root, all-singleton registrations), Microsoft.Data.Sqlite (WAL, pooled connections), ONNX Runtime + sherpa-onnx + WinRT OCR, Silk.NET.OpenAL, SharpCompress, PDFtoImage.
- **Architecture:** strict MVVM — Views/Controls → ViewModels → Services → Data/Models; per-document objects owned and disposed by tab VMs; UI-thread affinity with generation counters, per-purpose cancellation, and lease pools for native engines.
- **Key designs documented:** comic-open→render pipeline (mermaid sequence), EPUB in-memory ZIP + hand-written parse/justification pipeline, TTS/OCR/translation engine lifecycles, 11-table SQLite schema and caching layers, native-resource management (SharedBitmap CAS refcount, sherpa lease pool, SAPI COM release), and the security posture for treating user files as untrusted input.
- **Verdict:** well-architected and heavily hardened — the codebase carries 60+ inline audit-fix marker families, all verified present and behaviorally correct. Principal structural risks: five god-files (>2,000 lines each), incomplete off-UI-thread migration in some paths, and scattered duplication of small concurrency idioms.

## 3. Report 2 — Bug Catalog (`swift.qwen4.mxfp8-report-bugs.md`)

**126 cataloged findings** (every entry cites file:line evidence), plus 1 candidate excluded after verification:

| Severity | Count | Highlights |
|---|---:|---|
| Critical | 0 | — |
| **High** | **1** | **DAT-04** — legacy-library migration can throw while creating the unique collections index, preventing the app from starting |
| Medium | 30 | Swapped surrogate args silently dropping emoji/CJK-ext-B from EPUB export metadata (SVC-01); "Continue" after tab reset hitting a disposed reader (MWV-01); shutdown persistence skipping settings on session-save failure (MWV-03); shell VM never unsubscribing child events (MWV-04); dictionary TTS bypassing the playback state machine → stuck pause (ERVM-05); CSS parser silently dropping `@font-face` (EPUB-C01); check-then-insert SQLite races and deferred-transaction `SQLITE_BUSY_SNAPSHOT` (DAT-01/02/03); ASCII-only SQL `NOCASE` breaking non-ASCII path matching (DAT-05); pointer-capture leaks in the drag helper (VWB-01/10); undisposed LlamaTokenizer (TRN-01); silent 480-token translation truncation (TRN-02) |
| Low | 88 | Hygiene, bounded leaks, edge-case logic, dead code, minor performance |
| Info | 7 | Intentional patterns recorded so they are not "fixed" |

Cross-cutting patterns identified: check-then-write races, cancel-without-dispose CTS swaps, suppress-flags without try/finally, sync DB/enumeration on the UI thread, unbounded caches, and duplicated pointer-capture state machines. No critical defects; native-resource and security-critical surfaces (zip-slip, downloads, bounded reads) verified genuinely solid.

## 4. Report 3 — Improvement Proposals (`swift.qwen4.mxfp8-report-mejoras.md`)

**85 proposals** across 9 domains, organized around **9 cross-cutting consolidation themes** (shared CTS-slot helper, OptionSaveCoordinator, unified drag/capture state machine, standardized fire-and-forget logging, off-thread migration pass, cache-bounding discipline, UPSERT + BEGIN IMMEDIATE standardization, guarded open-file pipeline, exception-safe lifecycle swaps) — each theme eliminates a whole bug class rather than one instance.

A phased roadmap is included:
1. **Quick wins (S effort):** migration robustness (DB-5) + UPSERTs (DB-2) + lifecycle guards + TTS entry point + parser depth cap + micro correctness fixes.
2. **High-impact consolidation (M):** full DB transaction standardization, open-file pipeline, off-thread pass, drag-helper unification, `@font-face` support, parallel library import, theming/accessibility.
3. **Structural (L):** OptionSaveCoordinator extraction, god-file splitting guided by the existing partial-class precedent, regression tests on extracted pure helpers.

## 5. Overall Conclusions

1. **Maturity:** LupasReader is a well-engineered, defensively coded application. Multiple prior hardening passes are visible and intact; the residual defects are gaps *around* those fixes, not regressions of them.
2. **Risk profile:** no critical issues; one high-severity startup-risk migration path; the medium tier is dominated by lifecycle/race/leak completions rather than design flaws.
3. **Best first moves:** DB-5 + DB-2 (guarantee the app starts on legacy databases and remove the SQLite race class), then the small lifecycle guards (VM-S3/S4/S5, VM-L1/L3) and the TTS state-machine fix (VM-E1) — all low-effort, user-visible.
4. **Strategic direction:** finish the in-progress hardening (off-thread migration, cache bounding, unsubscription), extract the four duplicated idiom helpers, and split the five god-files along the existing partial-class seams.

## 6. Limitations

Static analysis only — no runtime execution, no load/repro of races, and no telemetry to rank real-world frequency of the medium/low findings. Line numbers refer to the working tree as of 2026-12-31. Latent findings (no current production trigger path) are flagged as such in the bugs report.