# LupasReader — Bug and Risk Catalog

## 1. Method and severity definitions

This catalog is based on the complete source review of `src/LupasReader` and an independent verification pass. It does not use the pre-existing reports in `reports_ia_local`.

- **Confirmed** means the defective behavior or missing safeguard is directly visible in the source. It does not necessarily mean the issue was reproduced at runtime.
- **Potential** means exploitation or impact depends on a crafted input, a particular model, an OS capability, or a concurrency schedule.
- **Critical** is reserved for a confirmed issue with immediate compromise, data loss, or process-wide failure under normal use. **No Critical confirmed bug was identified.**
- **High** can cause process-wide denial of service or serious native-memory risk under plausible hostile input.
- **Medium** can cause incorrect results, cross-feature interference, significant resource use, or difficult-to-diagnose failures.
- **Low** is a localized correctness, observability, performance, or maintainability issue.

The project builds successfully with 0 errors and 0 warnings. A successful build does not eliminate the runtime risks below.

## 2. Summary matrix

| Severity | Confirmed | Potential | Total |
|---|---:|---:|---:|
| Critical | 0 | 0 | 0 |
| High | 0 | 2 | 2 |
| Medium | 9 | 6 | 15 |
| Low | 13 | 5 | 18 |
| **Total** | **22** | **13** | **35** |

## 3. High-criticality findings — potential

| ID | Type | Status | Evidence | Finding, impact and recommended action |
|---|---|---|---|---|
| B-001 | Security / Availability | Potential | `Services/Epub/EpubHtmlParser.cs:602,694,763,930,998`; `Services/Epub/Fb2Parser.cs:343,364,603,642`; `Services/Epub/MarkdownBookParser.cs:465` | Recursive HTML/FB2/Markdown tree walks have no nesting-depth limit. A crafted book with deeply nested elements can exhaust the thread stack and terminate the process. Add depth budgets, iterative traversal, and malicious-book regression tests. |
| B-002 | Security / Resource exhaustion | Potential | `Services/Sources/ZipComicSource.cs:59-67`; `SharpCompressComicSource.cs:82-89`; `FolderComicSource.cs:60-65`; `PdfComicSource.cs:44-48`; `Services/Epub/EpubBook.cs:132,261` | Per-entry byte limits exist, but there is no maximum entry/page count. A malicious archive with a very large number of entries can allocate unbounded page and metadata collections during open. Add entry/page budgets and fail early with a clear error. |

## 4. Medium-criticality findings — confirmed

| ID | Type | Evidence | Finding, impact and recommended action |
|---|---|---|---|
| B-003 | Concurrency / Lifecycle | `App.axaml.cs:218`; `ViewModels/MainWindowViewModel.cs:798,1058,1155`; `ViewModels/ReaderViewModel.cs:4381-4384`; `ViewModels/EpubReaderViewModel.cs:1177-1183` | One TTS service is shared by all tabs, and disposing any reader calls `Stop()` even when it does not own the service. Closing one tab can stop narration in another. Introduce a TTS arbitration layer or per-tab speech sessions and make stop/dispose ownership explicit. |
| B-004 | Error handling / Async | `ViewModels/ReaderViewModel.cs:1062-1126,1216-1220`; discarded calls at `1458,1651,1687,1863,1987,1997,2142,2607,2615,2664` | `RenderCurrentPageAsync` has unguarded preamble code and an outer catch for cancellation only, while callers discard the task. Non-cancellation exceptions can become unobserved and unlogged. Route all such calls through a common exception-observing helper or await them. |
| B-005 | Data integrity / Concurrency | `ViewModels/EpubReaderViewModel.Options.cs:46-61, especially :54`; `Data/LibraryRepository.cs:273`; `ViewModels/ReaderViewModel.cs:2503-2512` | Debounced background writes serialize live mutable settings objects while the UI can mutate them. This can produce torn JSON or lost setting updates. Capture and persist an immutable clone/snapshot instead. |
| B-006 | Correctness / Audio export | `Services/Epub/AudioExportService.cs:456-460,498-499,559` | TTS failure or a missing WAV is counted as an empty chapter. Single-file mode can report that no readable text exists, while per-file mode can return `Success=true` with zero exported files. Add distinct failed, empty, cancelled and exported outcomes. |
| B-007 | Error handling / OCR | `Services/Ocr/OnnxOcrService.cs:621-646,993-997,579-593`; `Services/Ocr/HybridOcrService.cs:78-80` | A model without an embedded or companion charset produces an empty charset. CTC output is silently dropped and the result can be unsuccessful with no error message, indistinguishable from an empty page. Validate charset availability and return a visible configuration error. |
| B-008 | Error handling / OCR contract | `Services/Ocr/OnnxOcrService.cs:415-466` | `RecognizeAsync` catches only `ObjectDisposedException`; timeout and other ONNX failures can escape instead of producing `OcrRecognitionResult` with an error. Normalize expected inference failures into the result contract while preserving cancellation semantics. |
| B-009 | Correctness / Archive entries | `Services/Sources/SharpCompressComicSource.cs:95-114,429-444` | In the non-solid SharpCompress path, duplicate entry keys remain in `Pages` but `_entriesByKey.TryAdd` retains only the first entry. Multiple pages can therefore display the same first entry's bytes. Reject duplicates explicitly or preserve positional entry identity. |
| B-010 | Performance / Dictionary | `Services/Epub/StarDictService.cs:324-328,500-529,161-166` | A plain-gzip `.dict.dz` fallback reopens and decompresses from byte zero for each definition lookup, discarding up to the entry offset and capping at 512 MB. Large dictionaries can cause repeated expensive lookups and empty results beyond the cap. Build a seek index or require dictzip. |
| B-011 | Correctness / Resource resolution | `Services/Epub/EpubBook.cs:131-137,151,167,209` | EPUB entry, manifest and href dictionaries use case-insensitive keys and overwrite collisions. ZIP paths are case-sensitive, so a crafted book can resolve the wrong resource. Detect collisions and use a case-sensitive entry map with an explicit normalization policy. |

## 5. Medium-criticality findings — potential

| ID | Type | Status | Evidence | Finding, impact and recommended action |
|---|---|---|---|---|
| B-012 | Native memory / Concurrency | Potential | `Services/Translation/OnnxTranslationService.cs:506-515,547,553-555,584` | Decoder present tensors are borrowed into `pastDecoder`, while previous results are disposed. If a model omits a `present.*` key in a later step, a stale borrowed tensor can remain and be reused after disposal. Clone tensors or assert a complete, stable output-key set. Encoder tensors are already cloned at `:543`; this finding is specific to decoder state. |
| B-013 | Correctness / Model interop | Potential | `Services/Translation/OnnxTranslationService.cs:591-595` | `ArgMaxLastPosition` reads `dims[1]` and `dims[2]` without validating rank. A decoder returning 2-D logits can cause `IndexOutOfRangeException`. Handle supported ranks explicitly and validate model outputs. |
| B-014 | Correctness / Tokenization | Potential | `Services/Translation/OnnxTranslationService.cs:1020-1035` | The tokenizer JSON array branch ignores a possible explicit ID in `entry[1]` and assigns sequential indexes. If the supported array format contains non-sequential IDs, translation IDs and language tags will be wrong. Verify the format with fixtures and use explicit IDs when present. |
| B-015 | Concurrency / Cache eviction | Potential | `Services/Sources/SharpCompressComicSource.cs:307-311,324-357,386-421` | The eviction loop skips and consumes the current page's queue tuple. A re-store/eviction race can duplicate tuples and eventually defeat eviction, allowing cache growth. Redesign tuple ownership and add a concurrent re-store test. The simpler claim that one page can exceed the byte cap is not used because the current caps are equal. |
| B-016 | Memory / UI cache | Potential | `Views/EpubReaderView.axaml.cs:278-300,720,815,886,932` | `_scrollChunkHeights` is not cleared on chapter changes and can retain old chapter block trees across navigation. Clear it on chapter/generation changes or bound it by size/generation. The separate 48 MB bitmap LRU in `EpubBlockRenderer.cs:42-45,83-95` is bounded and is not included as a bug. |
| B-017 | Native memory / Concurrency | Potential | `ViewModels/ReaderViewModel.cs:2885-2910,3086-3093`; release paths at `442-450,4388-4389` | `LeftBitmap?.Bitmap` is checked and then dereferenced repeatedly without acquiring a reference. If reassignment or disposal occurs off the UI thread, the native bitmap can be released during use. Acquire a reference/lease before the check and release it in `finally`. |

## 6. Low-criticality findings — confirmed

| ID | Type | Evidence | Finding, impact and recommended action |
|---|---|---|---|
| B-018 | Correctness / CBZ paths | `Services/CbzExportService.cs:41-43` | Every output path segment is truncated at its first colon. A name such as `page:1.jpg` loses its extension and can collapse distinct names. Replace invalid characters with a safe deterministic mapping rather than truncating the whole segment. |
| B-019 | Observability / Logging | `Services/LogService.cs:33-38` | The bounded log channel uses `DropOldest`; more than 4,096 queued entries silently discard older records. Use backpressure or an explicit overflow policy and surface dropped-entry counts. |
| B-020 | Observability / Startup | `App.axaml.cs:31-53,240-260` | Database reset, service-provider construction and initial service resolution happen before crash handlers are attached. Crash-report writing also swallows all errors. Attach guarded handlers earlier and log fallback failures. |
| B-021 | Data integrity / Cleanup | `Data/LibraryRepository.cs:280-370`; `Data/AppDatabase.cs:169-176,229-236` | Library removal methods do not delete `SessionTabs` or `ExplorerCovers`, and the schema has no cascading foreign keys. Stale rows can remain and pin thumbnail cleanup. Add transactional related-row cleanup or explicit foreign-key cascades. |
| B-022 | Data normalization / Settings | `Data/SettingsRepository.cs:61-65` | Any stored export format other than `png` or `jpg` is silently converted to `webp`, including a valid-looking `jpeg` value. Accept supported aliases explicitly or reject invalid values with a diagnostic. |
| B-023 | Performance / Database | `Data/ThumbnailCacheRepository.cs:95-124` | `ClearAll` runs `VACUUM` even when no rows were deleted, unlike the conditional purge path. This can cause unnecessary database rewriting and locking. Vacuum only when `deleted > 0`. |
| B-024 | Correctness / Window layout | `Views/MainWindow.axaml.cs:815` | `Math.Clamp(height, 40, 40)` always returns 40, so the height argument is ignored. The current minimum window height masks the practical effect, but the expression is degenerate and should be replaced with an explicit title-strip calculation. |
| B-025 | Correctness / Markdown parsing | `Services/Epub/MarkdownBookParser.cs:142-154,518-559,561-642,733-734` | Comment handling is limited to line-start comments and inline tokenization is flat. Inline comments can leak into output and nested emphasis can be styled incorrectly. Use complete inline comment handling and stack-based nested-inline parsing. |
| B-026 | Correctness / Link handling | `Services/Epub/EpubHtmlParser.cs:1009-1035` | Only HTTP, HTTPS and mailto are treated as external. Other URI schemes can be resolved as relative internal paths, causing broken navigation. Recognize URI schemes explicitly and define an external-link policy. |
| B-027 | Correctness / Cover rendering | `Services/Epub/EpubCoverRenderer.cs:195-219` | An overlong first word is not broken at character level and can overflow the cover layout. Add character-level wrapping for words that exceed the available width. |
| B-028 | Performance / Rendering | `Controls/WebtoonPageControl.cs:156` | `WebtoonDrawOperation.Equals` always returns `false`, preventing scene-graph reuse and causing avoidable draw-operation churn. Implement value equality or document and measure the intentional behavior. |
| B-029 | Localization / Ebook titles | `Services/Epub/EpubBook.cs:246-252`; `Services/Epub/TextBookParser.cs:162-163` | Fallback chapter titles are hardcoded and the TXT heading recognizer supports a limited language set. Books without matching metadata can receive inconsistent titles or chapter detection. Move fallback text into resources and broaden/test language handling. |
| B-030 | Error handling / UI | `Views/HelpDialog.axaml.cs:14-23` | The website-link handler catches and ignores every exception, hiding failures from the user and logs. Log the failure and show a non-blocking error message. |

## 7. Low-criticality findings — potential

| ID | Type | Status | Evidence | Finding, impact and recommended action |
|---|---|---|---|---|
| B-031 | Security / IPC identity | Potential | `Services/SingleInstanceService.cs:19,185-207` | Identity-check failures return `true`, relying entirely on the `CurrentUserOnly` transport ACL. If a runtime does not provide the assumed guarantee, an unauthorized connection could be accepted. Verify the platform guarantee and fail closed when identity cannot be established. |
| B-032 | Correctness / IPC retry | Potential | `Program.cs:22`; `Services/SingleInstanceService.cs:79-101` | The secondary process calls `SendToPrimary` twice even though the inner method already retries six times. A partial-write retry can duplicate a request and the nested retries can delay process exit. Use one call with a clear acknowledgement/idempotency policy. |
| B-033 | Concurrency / IPC initialization | Potential | `App.axaml.cs:86-114, especially :97` | The IPC callback awaits session initialization without a timeout. If initialization hangs, subsequent open requests can queue behind it. Add cancellation/timeout and a visible error path. |
| B-034 | Correctness / WAV output | Potential | `Services/Epub/SherpaTtsService.cs:250-258,289-290,335-339` | The public stream-based synthesis method writes a placeholder header but rewrites it only for seekable streams. A non-seekable caller receives an invalid WAV header. Buffer to a seekable stream or require and document seekability. The current file-based caller uses a `FileStream`. |
| B-035 | Correctness / EPUB limits | Potential | `Services/Epub/EpubBook.cs:828,862,899-900,924-941` | A chapter/resource exceeding the 100 MB read cap throws during comic-like detection and can prevent the whole book from opening. Skip or report the offending chapter while allowing the remaining book to load. |

## 8. Candidates explicitly excluded from this catalog

The verification pass rejected several first-pass hypotheses to avoid false positives:

- Double disposal of `SingleInstanceService` is guarded by `_disposed` and is idempotent (`Services/SingleInstanceService.cs:244-258`).
- `HelpDialogViewModel` event subscriptions do not constitute a current leak because the view model and publishers are application singletons (`App.axaml.cs:223-234`).
- Session snapshot collapsing applies only to identical library tabs; explorer and pending tabs are saved individually (`ViewModels/TabViewModel.cs:27`; `MainWindowViewModel.cs:1843-1913`).
- The EPUB paragraph prefix/selection path is internally consistent and was not reported as a selection bug.
- `ReadBounded` enforces its byte ceiling before writing the exceeding chunk; only bounded transient memory amplification remains (`Services/Sources/ComicSourceHelpers.cs:164-203`).
- The EPUB bitmap cache has a 48 MB LRU bound; only the separate chunk-height/metadata caches are flagged.
- The `DefaultViewMode` key is used consistently, and the background thumbnail purge uses fresh SQLite connections with WAL/busy-timeout handling.

## 9. Recommended triage order

1. Address B-001 and B-002 before accepting untrusted books or archives.
2. Address B-003, B-004, B-005, B-012 and B-017 to stabilize ownership, asynchronous errors and native/state consistency.
3. Address B-006 through B-011 to correct user-visible export, OCR, archive and resource-resolution behavior.
4. Address the low-severity items through focused regression tests and incremental cleanup, preserving the existing security controls.
