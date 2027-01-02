# LupasReader — Audit Summary

> **Model:** swift.qwen4.nvfp4 · **Date:** 2027-01-01
> **Scope:** exclusively `src/LupasReader`. No source file was modified.

## Provenance

Four reports produced from a line-by-line reading of the entire `src/LupasReader` code base: **129 source files + 6 locale JSONs, ~69,858 lines read to EOF**, executed by 10 parallel subsystem agents (one per subsystem) plus cross-cutting scans by the coordinating auditor (threading, locks, cancellation, SQL, event wiring). Independent spot-verification: **16/16 load-bearing claims** (including all five High-severity findings) re-checked against exact `file:line` evidence before publication. Line counts are LF-based; the subsystem briefs' estimates were stale, and every agent confirmed actual EOF lengths.

## The documents

1. **`swift.qwen4.nvfp4-report-tecnico.md`** — Technical design of the application: product profile, technology stack, layered architecture with Mermaid diagrams (layers, startup/shutdown sequence, comic pipeline), process model, DI wiring and object lifecycle, concurrency/threading model, persistence layer, subsystem chapters (comic, ebook, speech/OCR/translation, shell/library/export), UI layer and styling, observability, code metrics and hotspots, and the 140-file-equivalent coverage manifest (129 files + structural locale analysis).
2. **`swift.qwen4.nvfp4-report-bugs.md`** — Defect catalog: objective severity rubric, type taxonomy, summary matrix, full file:line evidence + impact + fix for the High and Medium findings, Low-severity table, cross-cutting themes, a list of areas verified **solid** (do not "fix"), 12 quarantined unverified suspicions, and verification notes. **76 findings: 0 Critical, 5 High, 24 Medium, 47 Low.**
3. **`swift.qwen4.nvfp4-report-mejoras.md`** — **86 improvement proposals (IMP-001 … IMP-086)** in eight themes: structural decomposition, patterns & helpers, sources/rendering/caching, concurrency/cancellation/disposal, downloads & ML engine hygiene, UI-thread hygiene & performance, observability/error surfacing/UX, misc hardening. Each entry: current state with `file:line`, proposal, benefit, risk/effort; BUG cross-references where an entry generalizes a cataloged defect.
4. This summary.

## Headline numbers

| Metric | Value |
|---|---|
| Source analyzed | 129 files · ~62,400 C# lines + ~9,500 XAML lines |
| Bugs | 76 (0 Critical · 5 High · 24 Medium · 47 Low) |
| Improvements | 86 |
| Spot-verification | 16/16 confirmed |
| Biggest files | `ReaderViewModel.cs` 4,404 · `ExplorerViewModel.cs` 3,213 · `EpubReaderView.axaml.cs` 2,775 · `LibraryViewModel.cs` 2,656 · `MainWindowViewModel.cs` 2,006 |
| Cross-cutting counts | 122 `Task.Run` · 79 `lock` · ~148 `Dispatcher.UIThread` sites · 27 unsafe regions · 351 event `+=` vs 74 `-=` (mostly benign: app-lifetime singletons) · 8 `async void` |

## The five High-severity bugs (one line each)

- **BUG-001** EPUB scroll-mode bookmarks all use key 0 → adding a second bookmark deletes the first (data loss).
- **BUG-002** `SharedBitmap` ref leak when the panel-detect `Task.Run(action, ct)` is cancelled before the delegate runs (leak per occurrence).
- **BUG-003** One corrupt/oversized entry permanently kills the remainder of a solid archive (all later pages return null).
- **BUG-004** File-association apply cannot override Windows `UserChoice`, while detection reads it → contradictory UI state.
- **BUG-005** (conditional) Collection migration creates a UNIQUE index without de-duplicating legacy rows → startup brick on affected legacy DBs.

## Reading order & caveats

- Suggested order: técnico → bugs → mejoras → resumen.
- Every finding cites verifiable `file:line` evidence; the bugs report §9 suspicions are **not** confirmed defects and must not be treated as such.
- Tests (`tests/`) are outside the information scope; they were referenced only as supporting evidence (e.g., test-only hooks in production files).
- The "solid areas" list in the bugs report (§8) marks code that was race/leak-analyzed and found correct — refactoring it risks regressions.