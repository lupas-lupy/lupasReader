# LupasReader — Defect Catalog

**Scope:** all 128 source files under `src/LupasReader` (69,649 lines), analysed by full reads plus cross-cutting pattern greps. Each item cites `file:line` and a verbatim snippet taken from the current source. Pre-existing audit tags (`HIG-*`, `SEC-*`, `DAT-*`, `CONC-*`, `AI-*`, `SHL-*`, `SRC-*`, `EXP-*`, `COM-*`, `PERF-*`, `EXPL-*`) mark already-fixed code, so this catalog reports only current behavior.

## 1. Severity scale and taxonomy

| Severity | Definition |
|---|---|
| **Critical** | Guaranteed crash, data loss, or remotely triggerable security fault in a normal path |
| **High** | Functional breakage, memory/resource growth, or UI stall in a common path |
| **Medium** | Defect under specific but realistic conditions |
| **Low** | Edge case, hygiene, or latent fragility |

**Types:** `concurrency`, `memory`, `unbounded-growth`, `lifecycle-leak`, `resource-leak`, `logic`, `ui-blocking`, `perf`, `culture`, `i18n`, `validation`, `security`, `error-handling`, `api-debt`, `a11y`, `duplication`.

**Headline result:** 192 findings, 0 Critical. The five highest-impact areas are §4.1 (UI-thread blocking), §4.3 (singleton lifetime/leaks), §4.5 (audio thread affinity), §4.6 (unbounded caches) and §4.2 (solid-archive re-decompression).

## 2. Defect index

| ID | Severity | Type | Location |
|---|---|---|---|
| SH-01 | High | lifecycle-leak | `Views/MainWindow.axaml.cs:99,114,193,201,209,217,232,289` |
| DA-01 | Medium | perf (N+1 / reader nesting) | `Data/LibraryRepository.cs:99-104,1036-1051` |
| AU-01 | High | concurrency | `Services/Epub/OpenAlAudioPlayer.cs:200` (`:176-177`) |
| AU-02 | High | logic | `Services/Epub/OpenAlAudioPlayer.cs:318-321,353-357` |
| CM-02 | High | perf | `Services/Sources/SharpCompressComicSource.cs:324-375` |
| CM-03 | High | unbounded-growth | `Services/PageCacheManager.cs:305-310` |
| TR-01 | Medium | perf | `Services/Translation/OnnxTranslationService.cs:368-380` |
| SH-02 | Medium | logic | `Views/MainWindow.axaml.cs:99-112,217-230` |
| SH-03 | Medium | ui-blocking | `Views/MainWindow.axaml.cs:155` + `MainWindowViewModel.cs:1944,1831` |
| SH-04 | Medium | error-handling | `ViewModels/MainWindowViewModel.cs:1831` |
| SH-05 | Medium | concurrency | `App.axaml.cs:58` vs `:167` |
| SH-06 | Medium | error-handling | `App.axaml.cs:37-40` vs `:42-53` |
| SH-07 | Medium | logic | `Program.cs:17-18` |
| SH-08 | Medium | security | `Services/PlatformService.cs:413,582` |
| SH-09 | Medium | security | `Services/PlatformService.cs:335` |
| SH-10 | Medium | logic | `Services/FileAssociationService.cs:60-70` |
| SH-11 | Medium | lifecycle | `Views/MainWindow.axaml.cs:158-162,1671-1672` |
| SH-12 | Medium | lifecycle | `Services/PlatformService.cs:113-117` |
| SH-13 | Medium | ui-blocking | `Services/ShortcutService.cs:22,364,376-378` |
| SH-14 | Medium | concurrency | `ViewModels/HelpDialogViewModel.cs:256` vs `:287` |
| SH-15 | Medium | logic | `ViewModels/HelpDialogViewModel.cs:138,331,275` |
| SH-16 | Medium | i18n | `Services/LocalizationService.cs:127` |
| SH-17 | Medium | culture | `Services/LocalizationService.cs:86-92,115` |
| SH-18 | Medium | validation | `app.manifest:1-9` |
| LI-01 | High | lifecycle-leak | `ViewModels/LibraryViewModel.cs:753-768` |
| LI-02 | High | perf | `ViewModels/LibraryViewModel.cs:1096,1114,1261-1275` |
| LI-03 | High | memory | `ViewModels/LibraryViewModel.cs:564` |
| LI-04 | High | memory | `ViewModels/LibraryViewModel.cs:1107,1117-1136` |
| LI-05 | High | ui-blocking | `ViewModels/LibraryViewModel.cs:917` (callers `:2102,2135,2297,2436,2606,2654`) |
| LI-06 | Medium | concurrency | `ViewModels/LibraryViewModel.cs:1679-1688` |
| LI-07 | Medium | concurrency | `ViewModels/LibraryViewModel.cs:2633` |
| LI-08 | Medium | perf | `ViewModels/LibraryViewModel.cs:204,350,370` |
| LI-09 | Medium | a11y | `Views/LibraryView.axaml:430,445` + code-behind keyboard model |
| LI-10 | Medium | resource-leak | `ViewModels/LibraryViewModel.cs:32,204,350,370` |
| LI-11 | Medium | unbounded-growth | `ViewModels/LibraryViewModel.cs:2470-2493` |
| LI-12 | Medium | logic | `ViewModels/LibraryViewModel.cs:151,170,182,191,199,436-440` |
| LI-13 | Medium | robustness | `Views/LibraryView.axaml.cs:198-205` |
| LI-14 | Medium | ui-blocking | `Views/LibraryView.axaml.cs:957` → `LibraryViewModel.cs:1996-2000` |
| LI-15 | Low | input | `Views/LibraryView.axaml.cs:74` |
| LI-16 | Low | hit-test | `Views/LibraryView.axaml.cs:286` |
| LI-17 | Low | logic | `ViewModels/LibraryViewModel.cs:695` |
| LI-18 | Medium | i18n | `ViewModels/LibraryViewModel.cs:117` |
| EX-01 | Medium | concurrency | `ViewModels/ExplorerViewModel.cs:3042,3051` |
| EX-02 | Medium | ui-blocking | `ViewModels/ExplorerViewModel.cs:2891-2954` |
| EX-03 | Medium | perf | `ViewModels/ExplorerViewModel.cs` context-menu SQLite (via `Views/ExplorerView.axaml.cs:602`) |
| EX-04 | Medium | persistence | `ViewModels/ExplorerViewModel.cs:3158-3170` vs `:1042-1049` |
| EX-05 | Medium | a11y | `Views/ExplorerView.axaml:212-221,272-308` |
| EX-06 | Low | resource-leak | `ViewModels/ExplorerViewModel.cs:219,3030-3031,3172-3212` |
| EX-07 | Low | logic | `ViewModels/ExplorerViewModel.cs:3043,3091` |
| EX-08 | Low | lifecycle | `ViewModels/ExplorerViewModel.cs:1357-1358,1512` |
| EX-09 | Low | perf | `ViewModels/ExplorerViewModel.cs:398,537` |
| EX-10 | Low | duplication | `Views/ExplorerView.axaml.cs:212` vs `:933` |
| EX-11 | Low | unbounded-growth | `ViewModels/ExplorerViewModel.cs:212-213,1203-1219` |
| SE-01 | Medium | persistence | `ViewModels/SettingsViewModel.cs:1082` |
| SE-02 | Medium | correctness | `ViewModels/SettingsViewModel.cs:342,358,420,495,718,728` |
| SE-03 | Medium | validation | `ViewModels/SettingsViewModel.cs:744-754` |
| SE-04 | Low | logic | `ViewModels/SettingsViewModel.cs:663-680` |
| SE-05 | Low | resource-leak | `ViewModels/SettingsViewModel.cs:1349,1601,1656,1718,1782,1848,1160-1165` |
| SE-06 | Low | concurrency | `ViewModels/SettingsViewModel.cs:540` vs `:531,385-391` |
| SE-07 | Low | logic | `Views/SettingsDrawerView.axaml:53` |
| SE-08 | Low | perf | `ViewModels/SettingsViewModel.cs:508,534` |
| SE-09 | Medium | duplication | `Views/SettingsDrawerView.axaml:977-1241` |
| SE-10 | Medium | a11y | `Views/SettingsDrawerView.axaml:27` |
| BX-01 | Medium | persistence | `ViewModels/ExportDialogViewModel.cs:173-174,181,196,229,238,245` |
| BX-02 | Medium | unbounded-growth | `ViewModels/BatchExportViewModel.cs:306-316,368-372,701-703` |
| BX-03 | Medium | i18n | `Services/PdfExportService.cs:38,40,55,176` |
| BX-04 | Low | resource-leak | `ViewModels/BatchExportViewModel.cs:520` |
| BX-05 | Low | culture | `Services/PdfExportService.cs:353,357,359` |
| BX-06 | Low | api-debt | `Views/BatchExportDialog.axaml.cs:19-24,32-34` |
| BX-07 | Low | duplication | `Views/ExportDialog.axaml:30-69` vs `BatchExportDialog.axaml:163-200` |
| BX-08 | Low | logic | `ViewModels/BatchExportViewModel.cs:711` |
| BX-09 | Low | duplication | `ViewModels/ExportDialogViewModel.cs:32` |
| ST-01 | Low | duplication | `Styles/AppStyles.axaml:64` |
| CM-01 | Medium | error-handling | `ViewModels/ReaderViewModel.cs:80-87` |
| CM-04 | Medium | ui-blocking | `ViewModels/ReaderViewModel.cs:716-718,2181-2195` |
| CM-05 | Medium | perf | `Services/Sources/ZipComicSource.cs:135-138` |
| CM-06 | Medium | error-handling | `ViewModels/ReaderViewModel.cs:3339-3343` |
| CM-07 | Medium | error-handling | `ViewModels/ReaderViewModel.cs:3093` |
| CM-08 | Low | logic | `ViewModels/ReaderViewModel.cs:1023-1028` |
| CM-09 | Low | culture | `ViewModels/ReaderViewModel.cs:1554-1558` |
| CM-10 | Low | concurrency | `ViewModels/ReaderViewModel.cs:68-69,140` |
| CM-11 | Low | unbounded-growth | `Services/PageCacheManager.cs:21-22,121,273` |
| CM-12 | Low | perf | `Views/ReaderView.axaml.cs:448-453` |
| CM-13 | Low | perf | `ViewModels/ReaderViewModel.cs:110` + `Data/ThumbnailCacheRepository.cs:17` |
| CM-14 | Low | logic | `Services/PageCacheManager.cs:306` |
| CM-15 | Low | logic | `Services/ImageProcessingService.cs:142-148` |
| CM-16 | Low | memory | `Services/CbzExportService.cs:109` |
| CM-17 | Low | logic | `Views/ReaderView.axaml.cs:864,570,551` |
| EP-01 | Medium | ui-blocking | `ViewModels/EpubReaderViewModel.cs:927` |
| EP-02 | Medium | unbounded-growth | `ViewModels/EpubReaderViewModel.Search.cs:52` |
| EP-03 | Medium | lifecycle-leak | `Views/EpubReaderView.axaml.cs:251` |
| EP-04 | Low | perf | `Views/EpubReaderView.axaml.cs:2055` |
| EP-05 | Low | perf | `ViewModels/EpubReaderViewModel.Annotations.cs:150` |
| EP-06 | Low | logic | `Views/Helpers/EpubBlockRenderer.cs:988` |
| EP-07 | Low | error-handling | `Views/EpubReaderView.axaml.cs:2275` |
| EP-08 | Low | perf | `Services/Epub/EpubBook.cs:301` |
| AU-03 | Medium | concurrency | `Services/Epub/SherpaTtsService.cs:524` |
| AU-04 | Medium | logic | `Services/Epub/SherpaTtsService.cs:477-482,559-573` |
| AU-06 | Medium | unbounded-growth | `Services/Epub/AudioExportService.cs:351,462-497` |
| AU-09 | Medium | ui-blocking | `Services/Epub/TtsService.cs:447-455,512,609-650` |
| AU-16 | Medium | perf | `ViewModels/ReaderViewModel.cs:691` + `SherpaTtsService.cs:194` |
| AU-17 | Medium | perf | `Services/Epub/SherpaTtsService.cs:112-150` |
| AU-05 | Low | resource-leak | `Services/Epub/PiperVoiceDiscovery.cs:138,259-283` |
| AU-07 | Low | logic | `Services/Epub/SherpaTtsService.cs:840-863,335-339` |
| AU-08 | Low | logic | `Services/Epub/PiperVoiceCatalog.cs:27,57` |
| AU-10 | Low | logic | `Views/AudioExportWindow.axaml.cs:29-36` |
| AU-11 | Low | security | `Services/Epub/AudioExportService.cs:94-110` |
| AU-12 | Low | validation | `Services/Epub/AudioExportService.cs` (no same-path preflight) |
| AU-13 | Low | error-handling | `Services/Epub/TtsService.cs:88-97` |
| AU-14 | Low | quality | `Services/Epub/SherpaTtsService.cs:827-838` |
| AU-15 | Low | logic | `Services/Epub/SherpaTtsService.cs:777-795` |
| OC-01 | Medium | ui-blocking | `Services/Ocr/HybridOcrService.cs:29` |
| OC-02 | Medium | concurrency | `Services/Ocr/OnnxOcrService.cs:449-467` |
| OC-03 | Medium | memory | `Services/Ocr/OnnxOcrService.cs:714,748,768,959` |
| OC-04 | Medium | error-handling | `Services/Ocr/OnnxOcrService.cs:621-646,990-996` |
| OC-05 | Medium | logic | `Services/Ocr/OcrModelDiscovery.cs:169,108-113` |
| OC-06 | Low | concurrency | `Services/Ocr/OnnxOcrService.cs:191` |
| OC-07 | Low | api-debt | `Services/Ocr/OnnxOcrService.cs:473-518` |
| OC-08 | Low | culture | `Services/Ocr/OcrModelDiscovery.cs:146` |
| OC-09 | Medium | perf | `Services/Ocr/WindowsOcrService.cs:267` |
| OC-10 | Low | error-handling | `Services/Ocr/WindowsOcrService.cs:214,222-225` |
| TR-02 | Medium | logic | `Services/Translation/OnnxTranslationService.cs:564,963-990` |
| TR-03 | Medium | perf | `Services/Translation/OnnxTranslationService.cs:481` |
| TR-04 | Low | logic | `Services/Translation/OnnxTranslationService.cs:880` |
| TR-05 | Low | logic | `Services/Translation/TranslationModelDiscovery.cs:29` |
| TR-06 | Low | validation | `Services/Translation/TranslationModelDiscovery.cs:159` |
| TR-07 | Low | resource-leak | `ViewModels/TranslationWindowViewModel.cs:162` |
| TR-08 | Low | logic | `ViewModels/TranslationWindowViewModel.cs:229` |
| TR-09 | Low | logic | `Services/Translation/OnnxTranslationService.cs:526` |
| DA-02 | Medium | concurrency | `Data/LibraryRepository.cs:998` |
| DA-03 | Medium | unbounded-growth | `Data/ThumbnailCacheRepository.cs:29-49` |
| DA-04 | Medium | logic | `Services/LibraryBackupService.cs:303-319` |
| DA-05 | Medium | logic | `Services/LibraryBackupService.cs:426` |
| DA-06 | Medium | concurrency | `Data/AppDatabase.cs:316` |
| DA-07 | Medium | logic | `Services/PluginDownloadService.cs:288-290` |
| DA-08 | Low | security | `Services/PluginDownloadService.cs:318,351` |
| DA-09 | Low | logic | `Services/PluginDownloadService.cs:60` |
| DA-10 | Low | logic | `Services/PluginDownloadService.cs:108-131` |
| DA-11 | Low | validation | `Services/PluginDownloadService.cs:710` |
| DA-12 | Low | security | `Data/AppDatabase.cs:360,369` |
| DA-13 | Low | logic | `Data/SettingsRepository.cs:201-208` vs `:375-381` |
| DA-14 | Low | concurrency | `Data/ExplorerRepository.cs:97-98` |
| DA-15 | Low | logic | `Data/AppDatabase.cs:241-243` |
| DA-16 | Low | perf | `Data/LibraryRepository.cs:778-848` |
| DA-17 | Low | error-handling | `Data/AppDatabase.cs:66-79,101-104` |
| DA-18 | Low | duplication | `Data/LibraryRepository.cs:981-1001` vs `LibraryBackupService.cs:601-686` |
| DA-19 | Medium | perf | `Data/AppDatabase.cs:81-89` (connection+PRAGMA per call) |
| DA-20 | Medium | logic | `Data/AppDatabase.cs:309,357-371` (no `PRAGMA user_version`) |
| DA-21 | Low | perf | `Data/ExplorerRepository.cs:57-94` (UPDATE-then-INSERT two round-trips) |
| DA-22 | Medium | ui-blocking | `Services/LibraryBackupService.cs:131` (whole-library `Serialize` to string) |
| DA-23 | Low | validation | `Data/AppDatabase.cs:45-50,86-87` (no FK enforcement, no `synchronous` tuning) |
| XX-01 | Medium | error-handling | 37 sites of bare `catch { }` (see §4.8) |
| XX-02 | Medium | lifecycle | 7 `async void` sites (`§4.8`) |
| XX-03 | Medium | ui-blocking | 10 sync-over-async sites (`§4.8`) |

## 3. Severity × type matrix

Counts cover the 154 ID rows of §2 plus the 38-row `SH-19 … SH-56` table in §4.1 (Low shell/boot findings kept out of §2 for readability), i.e. 192 findings in total. Every other ID family is contiguous and already appears in §2.

| Type | Critical | High | Medium | Low | Total |
|---|---:|---:|---:|---:|---:|
| logic | 0 | 1 | 12 | 31 | 44 |
| perf | 0 | 2 | 9 | 12 | 23 |
| concurrency | 0 | 1 | 9 | 8 | 18 |
| ui-blocking | 0 | 1 | 10 | 0 | 11 |
| error-handling | 0 | 0 | 7 | 8 | 15 |
| duplication | 0 | 0 | 1 | 6 | 7 |
| unbounded-growth | 0 | 1 | 5 | 3 | 9 |
| resource-leak | 0 | 0 | 1 | 5 | 6 |
| validation | 0 | 0 | 2 | 8 | 10 |
| perf (N+1 / reader nesting) | 0 | 0 | 1 | 0 | 1 |
| lifecycle | 0 | 0 | 3 | 5 | 8 |
| culture | 0 | 0 | 1 | 4 | 5 |
| memory | 0 | 2 | 1 | 1 | 4 |
| security | 0 | 0 | 2 | 4 | 6 |
| i18n | 0 | 0 | 3 | 1 | 4 |
| lifecycle-leak | 0 | 2 | 1 | 0 | 3 |
| persistence | 0 | 0 | 3 | 0 | 3 |
| a11y | 0 | 0 | 3 | 0 | 3 |
| api-debt | 0 | 0 | 0 | 4 | 4 |
| robustness | 0 | 0 | 1 | 2 | 3 |
| correctness | 0 | 0 | 1 | 1 | 2 |
| quality | 0 | 0 | 0 | 1 | 1 |
| input | 0 | 0 | 0 | 1 | 1 |
| hit-test | 0 | 0 | 0 | 1 | 1 |
| **Total** | **0** | **10** | **76** | **106** | **192** |

---

## 4. Detailed catalog

### 4.1 Shell, boot, DI, platform (`App.axaml.cs`, `Program.cs`, `MainWindow*`, `ShortcutService`, `PlatformService`, `LocalizationService`, `LogService`, `FileAssociationService`)

**SH-01 · High · lifecycle-leak · `Views/MainWindow.axaml.cs:99,114-117,193,201,209,217,232,289` · conf: high**
```csharp
_vm.Tabs.CollectionChanged += (_, _) => SyncActiveEpubView();
```
All subscriptions are anonymous lambdas capturing `this`; grep shows zero `-=` for these VM events (only `_vm.ThemeApplyRequested -=` in `App.axaml.cs:70`). Because `MainWindowViewModel` is a singleton (`App.axaml.cs:237`), a recreated/closed window plus its whole visual tree is rooted for the process lifetime. **Fix:** store handlers in named fields and unsubscribe from a `Closed` handler.

**SH-02 · Medium · logic · `MainWindow.axaml.cs:99-112` + `:217-230` · conf: high**
```csharp
_vm.BatchExportVm.PropertyChanged += (_, e) =>
```
Subscribed twice (verified two matches only, lines 99 and 217): the centering and focus handlers both run per property change. **Fix:** single subscription.

**SH-03 · Medium · ui-blocking · `MainWindow.axaml.cs:155` · conf: med**
```csharp
try { task?.Wait(2000); } catch { }
```
Close path blocks the UI thread for up to 2 s in addition to the synchronous `SaveTabs`/`SaveAll`. **Fix:** bounded async drain with cancellation and a logged failure.

**SH-04 · Medium · error-handling · `ViewModels/MainWindowViewModel.cs:1831` · conf: high**
```csharp
catch { }
```
The session-tab snapshot is silently discarded when the drain times out — the only data-loss-shaped path in the catalog. **Fix:** `catch (Exception)` + `Warn` log + user toast.

**SH-05 · Medium · concurrency · `App.axaml.cs:58` vs `:167` · conf: high**
```csharp
_ = Task.Run(() => PurgeThumbnailCache(thumbCacheRepo, logService));
```
Never joined; `DisposeShutdownResources` reaches `(services as IDisposable)?.Dispose()` at `:167`, disposing `ThumbnailCacheRepository` mid-run. **Fix:** keep the task handle and join with a bounded timeout before container disposal.

**SH-06 · Medium · error-handling · `App.axaml.cs:37-40` before `:42-53` · conf: med**
```csharp
Services = sc.BuildServiceProvider();
```
`AppDomain.UnhandledException` is registered only after the container is built and `AppSettings`/`LogService` are resolved; a fault inside `SettingsRepository.Load()` (`:215`) escapes both the log and the crash report. **Fix:** attach handlers before container construction using a deferred logger.

**SH-07 · Medium · logic · `Program.cs:17-18` · conf: high**
```csharp
if (App.IsResetArg(args)) Trace.TraceWarning("[Program] '--reset' ignorado: ...");
```
A second instance asking for `--reset` returns silently: the IPC payload carries only a path, and the trace line is not user-visible. **Fix:** add a `__RESET__` token to the IPC protocol (`SingleInstanceService.cs:9` already defines `ActivateToken="__ACTIVATE__"`).

**SH-08 · Medium · security · `Services/PlatformService.cs:413,582` · conf: high**
```csharp
byte[] bytes = await File.ReadAllBytesAsync(imgFile);
```
Clipboard file-p paste path (`CF_HDROP`) reads a whole file into memory after a separate `File.Exists` check (TOCTOU) — unbounded memory on huge files. **Fix:** `FileInfo.Length` cap before read.

**SH-09 · Medium · security · `Services/PlatformService.cs:335` · conf: med**
```csharp
using var _ = Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
```
Arbitrary URI schemes reach `UseShellExecute` (EPUB link handling whitelists `http/https/mailto` earlier, `EpubHtmlParser.cs:1009-1015`, but this entry point does not). **Fix:** scheme whitelist (`Uri.Scheme` == http/https) before start.

**SH-10 · Medium · logic · `Services/FileAssociationService.cs:60-70` · conf: high**
```csharp
return true;
```
HKCU\Software\Classes writes are reported as success even when Windows `UserChoice` still routes the extension elsewhere. **Fix:** re-verify per extension with `IsExtensionAssociatedWindows` and aggregate.

**SH-11 · Medium · lifecycle · `MainWindow.axaml.cs:158-162,1671-1672` · conf: high** — `Deactivated` clears only the magnifier; the `PreviewOriginal` hold-key stays on when the OS swallows `KeyUp` on alt-tab. **Fix:** also call `reader.SetPreviewOriginal(false)` on `Deactivated`.

**SH-12 · Medium · lifecycle · `PlatformService.cs:113-117` · conf: low** — `win.Topmost = true;` dance without `try/finally`; an `Activate()` throw leaves the window topmost. **Fix:** restore saved `wasTopmost` in `finally`.

**SH-13 · Medium · ui-blocking · `ShortcutService.cs:22,364,376-378` · conf: high** — `Load()` runs synchronous SQLite in the constructor at DI resolve, and every rebind writes synchronously; a `SQLITE_BUSY` `SqliteException` bubbles through the `RelayCommand` into the crash path. **Fix:** try/catch at the write boundary + retry/backoff.

**SH-14 · Medium · concurrency · `HelpDialogViewModel.cs:256` vs `:287` · conf: med** — conflict detection computed from a stale snapshot; `ApplyBindingsTransaction` can zero freshly created bindings. **Fix:** re-run `FindConflicts` at commit and abort on mismatch.

**SH-15 · Medium · logic · `HelpDialogViewModel.cs:138,331,275` · conf: med**
```csharp
Loc.PropertyChanged += (_, _) => RebuildActiveTabRows();
```
A language switch while a shortcut is being captured rebuilds rows and detaches the row VM still bound to `_capturingSlot`. **Fix:** `CancelCapture()` before rebuild.

**SH-16 · Medium · i18n · `LocalizationService.cs:127` · conf: high**
```csharp
return key;
```
A missing key renders the raw dotted key with no diagnostic. **Fix:** `_log.Warn` on miss before returning.

**SH-17 · Medium · culture · `LocalizationService.cs:86-92,115` · conf: high**
```csharp
raw = raw.Replace("{" + k + "}", v?.ToString() ?? "", StringComparison.Ordinal);
```
Arguments are stringified with the ambient thread culture, so numeric values follow the OS locale, not the chosen UI language. **Fix:** invariant formatting (or set `CultureInfo.CurrentUICulture` on language change).

**SH-18 · Medium · validation · `app.manifest:1-9` · conf: med** — manifest contains only `supportedOS`; no `dpiAwareness` (`PerMonitorV2`) and no `longPathAware`. **Fix:** add both; document DPI posture.

**Group SH-19 … SH-56 (Low)** — the remaining shell/boot/keyboard defects, each verified in the same read pass (`conf` = confidence):

| ID | Sev | Type | Location | Snippet | Fix |
|---|---|---|---|---|---|
| SH-19 | Low | unbounded-growth | `App.axaml.cs:247` | `Path.Combine(logDirectory, $"crash-{DateTime.UtcNow:yyyyMMdd-HHmmss}.log")` | keep newest N, prune rest |
| SH-20 | Low | lifecycle | `Program.cs:14` + `App.axaml.cs:83,166` | `if (_disposed) return;` | single owner, drop explicit dispose |
| SH-21 | Low | concurrency | `SingleInstanceService.cs:249,257` | `_listenTask?.Wait(TimeSpan.FromSeconds(2))` | dispose CTS only after join |
| SH-22 | Low | perf | `SingleInstanceService.cs:85-98` + `Program.cs:22` | `Thread.Sleep(Math.Min(500, 150 * (attempt + 1)))` | one deadline budget, not per-attempt |
| SH-23 | Low | error-handling | `SingleInstanceService.cs:95-99,163,169,179` | `catch { }` | log at least once per catch |
| SH-24 | Low | concurrency | `SingleInstanceService.cs:75` | `if (!IsPrimaryInstance || _listenTask is not null)` | `Interlocked.CompareExchange` on assignment |
| SH-25 | Low | security | `SingleInstanceService.cs:190,201-205` | `catch (IOException) { return true; }` | document fail-open trade-off (ACL is sole defense) |
| SH-26 | Low | logic | `SingleInstanceService.cs:41` | `$"Local\\LupasReader_SingleInstance_{suffix}"` | `Global\` + ACL, or document intent |
| SH-27 | Low | logic | `ShortcutService.cs:238` vs `MainWindow.axaml.cs:828-1573` | `(def.Scope & targetDef.Scope) != 0` | enforce `Scope` in the dispatcher |
| SH-28 | Low | logic | `MainWindow.axaml.cs:1388` | `e.Key == Key.Left && e.KeyModifiers == KeyModifiers.Alt && _vm.IsEpubActive` | register as a real `ShortcutAction` |
| SH-29 | Low | duplication | `MainWindow.axaml.cs:165-188` vs `:834-846` | `if (e.Handled) return;` | keep the tunnel copy only |
| SH-30 | Low | robustness | `MainWindow.axaml.cs:18,37-40` (deref `:834,1667`) | `_vm = null!;` | uniform `if (_vm is null) return;` |
| SH-31 | Low | lifecycle | `MainWindow.axaml.cs:743` (loop `:758-761`) | `private async void OnDrop(object? sender, DragEventArgs e)` | capture local `_vm`, guard after each await |
| SH-32 | Low | error-handling | `MainWindowViewModel.cs:561,566,922` | `_ = (value.Explorer ?? Explorer).RefreshLibraryBadgesAsync();` | route through `FireAndForget` |
| SH-33 | Low | lifecycle | `TabViewModel.cs:116,136,156,187` | `public void SetReader(ReaderViewModel reader)` | `_disposed` guard, dispose incoming reader |
| SH-34 | Low | lifecycle | `MainWindowViewModel.cs:1985` vs `:1968` | `tab.Dispose();` | ordering only (process exit path) |
| SH-35 | Low | logic | `ColorSwatchButton.cs:62-67,102-106` | `_syncing = true;` | `try/finally` around syncing regions |
| SH-36 | Low | logic | `ColorSwatchButton.cs:113` | `_hexLabel.Text = $"#{col.R:X2}{col.G:X2}{col.B:X2}";` | clamp `alpha = 255` on set (two-way value loses it) |
| SH-37 | Low | perf | `ColorSwatchButton.cs:112` | `_swatchBorder.Background = new SolidColorBrush(col);` | reuse one brush, mutate color |
| SH-38 | Low | api-debt | `MainWindow.axaml.cs:792` | `internal void DispatchKeyDownForTest(KeyEventArgs e) => OnKeyDown(e);` | wrap in `#if DEBUG` |
| SH-39 | Low | concurrency | `MainWindow.axaml.cs:1669,1671` | `_vm.Shortcuts.Matches(ShortcutAction.Magnifier, e)` | remember last-pressed hold id across rebind |
| SH-40 | Low | validation | `SingleInstanceService.cs:149-150,209-211` + `App.axaml.cs:100-102` | `Directory.Exists(path) \|\| (File.Exists(path) && …)` | acceptable TOCTOU, already handled at open |
| SH-41 | Low | robustness | `SingleInstanceService.cs:67-71,250-255` | `new Mutex(initiallyOwned: false)` | track real ownership before release |
| SH-42 | Low | perf | `MainWindowViewModel.cs:415-425` + `MainWindow.axaml.cs:828-1573` | `public bool HasAnyCustomShortcuts { get; }` | cache flag; table-driven dispatch |
| SH-43 | Low | culture | `LogService.cs:161` | culture-dependent timestamp formatting | `CultureInfo.InvariantCulture` |
| SH-44 | Low | error-handling | `LogService.cs:33-38` | `DropOldest` eviction | surface a "dropped N lines" counter |
| SH-45 | Low | concurrency | `LogService.cs:112-131,243` | `DeleteLog` + appends | cancel the writer before delete (stale-append race) |
| SH-46 | Low | logic | `ShortcutService.cs:157,166,171,235,282,355,371` | `GetDefinition(...)` lookups | `TryGetValue` + one labeled error path |
| SH-47 | Low | validation | `ShortcutService.cs:144` + `ShortcutRepository.cs:30` | tolerant numeric `Enum.TryParse` | strict parse, log rejected rows |
| SH-48 | Low | logic | `ShortcutService.cs:149-151,321` | dead rows kept forever | delete rows without definitions |
| SH-49 | Low | logic | `ShortcutService.cs:173-174` + `ShortcutModels.cs:89` | `Win+X` stripped to a bare `X` | keep the `Win` modifier |
| SH-50 | Low | validation | `ShortcutService.cs:11,132` | `_activeBindings` mutated on the UI thread, read by dispatcher | document the UI-thread contract or snapshot |
| SH-51 | Low | i18n | `HelpDialogViewModel.cs:95,104,364,392-393` | hardcoded `Esc` / `0 MB` / `Alt + F4` strings | resource keys |
| SH-52 | Low | api-debt | `PlatformService.cs:719,690-692` + `ShortcutService.cs:216-227,343-347` | dead code/test hooks | delete or gate behind `DEBUG` |
| SH-53 | Low | logic | `FileAssociationService.cs:129-139` | unassociate leaves residue keys | remove created subkeys |
| SH-54 | Low | validation | `PlatformService.cs:836-837` | `OpenFolder` creates arbitrary directories | require an existing directory |
| SH-55 | Low | correctness | `PlatformService.cs:624` | UTF-8 decode of ANSI `CF_HDROP` payloads | use the ANSI/`W` API consistently |
| SH-56 | Low | error-handling | `PlatformService.cs:353,530` | clipboard open without retry | retry loop with bounded attempts |


### 4.2 Comic reading subsystem

**CM-01 · Medium · error-handling · `ViewModels/ReaderViewModel.cs:80-87` · conf: med-high**
```csharp
var cachedBytes = _thumbCache.GetThumbnail(_source.FilePath, Index);
if (cachedBytes is { Length: > 0 }) { using var cachedMs = new MemoryStream(cachedBytes); var cachedBmp = new Bitmap(cachedMs);
```
The disk-cache read sits outside `_gate.WaitAsync` (`:90`); a truncated BLOB throws into `:124` and marks `IsCorrupt` — the bad row is never deleted and the full decode fallback (`:92-114`) is unreachable, so the thumbnail stays broken for the life of the library row. **Fix:** catch → delete row → fall through to the gated decode; route disk reads through the same gate.

**CM-02 · High · perf · `Services/Sources/SharpCompressComicSource.cs:324-375` · conf: high**
```csharp
using var scope = OpenSequentialReaderScope();
var reader = scope.Reader;
while (!ct.IsCancellationRequested && !_disposed && reader.MoveToNextEntry())
```
Every eviction from the 256 MB solid cache (`:307-320`) routes `GetPageBytesAsync` (`:386-387`) to a full re-decompression from entry 0 to reach one page; webtoon fast-scroll over a large `.cbr` is near-quadratic and serialized by `_ioLock(1,1)`. **Fix:** drain several evicted indices in one rescan pass, or size the solid cache from the archive's uncompressed estimate. Secondary: ordinal match of `RelativePath` (`:327,353`) can hit a duplicate path entry first (conf: low).

**CM-03 · High · unbounded-growth · `Services/PageCacheManager.cs:305-310` · conf: high**
```csharp
int ahead = Math.Clamp(precacheCount, 0, 200);
int behind = 5;
```
Both the raw and processed dictionaries (`:19-20`) hold decoded bitmaps; with `PrecachePages = 200` and 3000×2000 pages, up to ~210+210 Bgra8888 bitmaps (multiple GB). **Fix:** byte-budget eviction accounting, or clamp to ≤40.

**CM-04 · Medium · ui-blocking · `ReaderViewModel.cs:716-718,2181,2195,2185` · conf: med-high** — the constructor calls `InitializeOcrAndTts()` (recursive model-directory scan + `GetVoices()`) and `BuildChaptersAndThumbnails()` synchronously on the UI thread, once per opened tab. **Fix:** cache `DiscoverModels()` process-wide; marshal voice enumeration off-thread.

**CM-05 · Medium · perf · `ZipComicSource.cs:135-138` · conf: med-high**
```csharp
var bytes = await GetPageBytesAsync(index, ct).ConfigureAwait(false);
return bytes is null ? null : ComicSourceHelpers.IdentifyImage(bytes);
```
A dimensions-only query fully decompresses the page (same in `SharpCompressComicSource.cs:467-471`), and for solid sources even wakes the background reader waiters. **Fix:** header-only bounds via the first ≤64 KB of the entry + existing `_infoCache`.

**CM-06 · Medium · error-handling · `ReaderViewModel.cs:3339-3343` · conf: med-high**
```csharp
_guidedTtsActive = true;
IsOcrTtsPlaying = true;
...
_ocrTts.Speak(PrepareTextForOcrTts(block.Text), voiceId, rate, volume, pitch, audioId);
```
A throw from `Speak` leaves `IsOcrTtsPlaying = true` and the auto-advance chain (`:4142`) never resumes. **Fix:** wrap the call and reset flags in `catch`.

**CM-07 · Medium · error-handling · `ReaderViewModel.cs:3093` (method at `:3084`) · conf: med-high** — `CropPanelBitmapWithEffects` runs before the `try` at `:3100`, while the task is dropped by callers (`:2535,2544,2859`); `LeftBitmap.Bitmap` is read twice (`:3086,3093`) and can go null mid-call. **Fix:** move inside `try`, snapshot the bitmap into a local.

**CM-08 · Low · logic · `ReaderViewModel.cs:1023-1028` · conf: high**
```csharp
public void SetWindowVisualState(bool isFullscreen, bool barsHidden) { IsFullscreen = isFullscreen; BarsHidden = false;
```
The `barsHidden` argument is discarded — a misleading API that force-unhides the toolbars. **Fix:** use the parameter or drop it.

**CM-09 · Low · culture · `ReaderViewModel.cs:1554-1558` · conf: high**
```csharp
if (int.TryParse(text, out int pageNum)) GoToPage(pageNum - 1);
```
Locale-dependent thousands separators: `1.000` is 1000 under de-NEutral conventions but 1 under others; go-to-page is non-deterministic per locale. **Fix:** `NumberStyles.Integer` + `CultureInfo.InvariantCulture`.

**CM-10 … CM-17 · Low** (all conf. med-high): plain-bool `_loading` race (`:68-69,140`); `_sizeCache`/`_infoCache` never evicted (`PageCacheManager.cs:21-22,121,273`); duplicated `NotifyWebtoonCurrentPage` emission per programmatic jump (`ReaderView.axaml.cs:448-453`); thumbnail SQLite write holding a gate permit + connection-per-query (`ReaderViewModel.cs:110`, `ThumbnailCacheRepository.cs:17`); `behind = 5` ignoring `PrecachePages = 0` (`PageCacheManager.cs:306`); auto-crop estimating background from three corners (`ImageProcessingService.cs:142-148`); export parallelism multiplying page-sized allocations (`CbzExportService.cs:109`); magic thresholds coupled to the XAML margins in webtoon offset math (`ReaderView.axaml.cs:864,570,551`).

### 4.3 Library / Explorer / Settings / Export ViewModels

**LI-01 · High · lifecycle-leak · `LibraryViewModel.cs:753-768` · conf: high** — `Dispose()` exists but is never called (grep: no `Library…Dispose` anywhere; `MainWindowViewModel.cs:1953` disposes other VMs only), so `_searchDebounce` stays registered, realized cover bitmaps stay alive, and `_loc.PropertyChanged` (`:747`) stays subscribed. **Fix:** dispose it from `MainWindowViewModel.Dispose`.

**LI-02 · High · perf · `LibraryViewModel.cs:1096,1114-1115,1261-1275,904-907` · conf: high**
```csharp
DisplayItems.Clear();
```
Every 180 ms search tick or filter change re-allocates all card VMs and re-realizes visible cards (decode restart), and resets selection (`:1138-1140`). **Fix:** diff-patch + per-path bitmap cache.

**LI-03 · High · memory · `LibraryViewModel.cs:564` · conf: high**
```csharp
var bitmap = Bitmap.DecodeToWidth(ms, 600);
```
600 px decodes into ≤476 px slots (260/210 px in the picker/collage, `:326,378,31`) with no shared cache. **Fix:** decode at render size + bounded LRU.

**LI-04 · High · memory · `LibraryViewModel.cs:1107,1117-1136` · conf: med** — deferred-disposal closures at `DispatcherPriority.Background` capture whole old card lists; consecutive rebuilds before idle spike peak memory, and a disposed VM would double-dispose the same bitmaps. **Fix:** single drain queue.

**LI-05 · High · ui-blocking · `LibraryViewModel.cs:917` · conf: high**
```csharp
ApplyRefreshSnapshot(_libraryRepo.GetAll(), _libraryRepo.GetCoveredPaths(), _libraryRepo.GetAllCollections());
```
Rename/delete/tag/move confirmations all take this synchronous path (`:2102,2135,2297,2436,2606,2654`), with no loading indicator (`:926`). **Fix:** route to the `…Async` twins at `:1721,1736,1751,1874`.

**LI-06 · Medium · concurrency · `LibraryViewModel.cs:1679-1688` + `:1662-1670` · conf: med** — favorite write is enqueued while `RebuildDisplayItems()` runs immediately, so a concurrent `RefreshAsync` snapshot (`:949`) can flip the star back. **Fix:** await the write chain before refresh.

**LI-07 · Medium · concurrency · `LibraryViewModel.cs:2633` · conf: med** — `_pendingWriteTask = RemoveEntryAsync(filePath);` replaces the serialized chain built at `:1665`, so `WaitForPendingWritesAsync` (`:1660`) no longer covers all writes. **Fix:** enqueue every mutation.

**EX-01 · Medium · concurrency · `ExplorerViewModel.cs:3042,3051` · conf: high**
```csharp
if (_disposed || ct.IsCancellationRequested || !_allFilesInDir.Contains(item)) return;
```
A plain `List<T>` (`:216`) is read from pool threads while the UI mutates it (`:1224,1283,2873,2949`); membership checks are also O(n). **Fix:** path→item dictionary or a generation token.

**SE-02 · Medium · correctness · `SettingsViewModel.cs:342,358,420,495,718,728` · conf: high** — `_suppressSave` is set/unset without `try/finally` at those sites (correct pairs exist at `:627-635,1046-1060`); any throw leaves it true and every later settings edit stops persisting for the session. **Fix:** `IDisposable` suppress-scope helper.

**BX-02 · Medium · unbounded-growth · `BatchExportViewModel.cs:306-316,368-372,701-703` · conf: high**
```csharp
ProgressLogText = ... ProgressLogText + Environment.NewLine + line;
```
Whole-log string concatenation is quadratic, and the queue `ItemsControl` is non-virtualizing (`BatchExportDialog.axaml:64-89`). **Fix:** capped ring log + virtualization.

**LI-08 · Medium · throughput · `LibraryViewModel.cs:204,350,370` · conf: high**
```csharp
internal static readonly SemaphoreSlim LibraryCoverDecodeGate = new(5, 5);
```
A *static* gate caps cover decoding process-wide, so Explorer and Library scroll contention serializes through it, and file I/O is performed while holding a permit. **Fix:** split I/O and decode into separate pools; size from the processor count; dispose with the owning VM.

**LI-11 · Medium · unbounded-growth · `LibraryViewModel.cs:2478` (block `:2470-2493`) · conf: med**
```csharp
CoverPickerItems.Add(new LibraryCoverPickerItemViewModel(
```
The cover picker materializes one VM **and one decode** per subtree entry, so a 10 000-item collection opens a picker with 10 000 items at once. **Fix:** paged window (e.g. 60 items) with load-more.

**LI-12 · Medium · logic · `LibraryViewModel.cs:151,170,182,191,199,436-440` · conf: med**
```csharp
EnsureCoversRequested();
```
Called from bound property getters: bindings/layout can start decodes, and getters mutate state. **Fix:** expose a realization event (DataLoader/`Loaded`) and keep getters pure.

**LI-13 · Medium · robustness · `Views/LibraryView.axaml.cs:202` (block `:198-205`) · conf: med**
```csharp
byte[] raw = File.ReadAllBytes(localPath);
```
`async void` drop handler; the earlier `FileInfo` length check is TOCTOU and there is no streaming cap. **Fix:** stream-read with a hard cap inside `FireAndForget`. (Cross-ref XX-02, SH-39.)

**LI-14 · Medium · ui-blocking · `Views/LibraryView.axaml.cs:957` · conf: high**
```csharp
removeItem.Click += (_, _) => lib.RemovePaths(paths);
```
Context-menu removal takes the synchronous DB path while every sibling menu item uses the async one. **Fix:** call `RemovePathsAsync` (`LibraryViewModel.cs:2636`).

**LI-15 · Low · input · `Views/LibraryView.axaml.cs:74` · conf: med**
```csharp
vm.Library.GoUp();
```
Mouse button-4/5 tunnel (handledEventsToo) navigates the library even while a modal dialog is open. **Fix:** gate on `IsAnyModalOpen`.

**LI-16 · Low · hit-test · `Views/LibraryView.axaml.cs:286` · conf: med**
```csharp
if (e.Source is Visual v && v.FindAncestorOfType<Border>() is { Classes: var cls } && cls.Contains("lib-card"))
```
`FindAncestorOfType<Border>()` returns the innermost border, so a nested border inside a card fails the `lib-card` check. **Fix:** walk until `lib-card` or an `ItemsControl` boundary.

**LI-17 · Low · logic · `LibraryViewModel.cs:695` · conf: med**
```csharp
partial void OnColumnsPerRowChanged(int value) => RebuildDisplayRows();
```
Setting the same value again skips the hook and leaves rows stale. **Fix:** call `RebuildDisplayRows()` explicitly after assignment instead of relying on the change hook.

**LI-18 · Medium · i18n · `LibraryViewModel.cs:117` · conf: high**
```csharp
_log?.Warn("LibraryCover", $"No se pudo decodificar la portada de '{Title}'", ex);
```
Spanish-only log text, and `ex.Message` from the decoder reaches the UI status line untranslated. **Fix:** log keys; localize user-visible strings (cross-ref BX-03, SE-02).

**EX-02 · Medium · ui-blocking · `ExplorerViewModel.cs:2954` (method `:2891-2954`) · conf: med**
```csharp
libMap ??= GetLibrarySnapshot().Map;
```
The `FileSystemWatcher` debounced flush runs directory enumeration **and** a SQLite snapshot on the dispatcher thread. **Fix:** run the batch on a worker and publish deltas.

**EX-03 · Medium · perf · `Views/ExplorerView.axaml.cs:602` · conf: high**
```csharp
var collections = vm.GetLibraryCollections();
```
Context-menu construction performs a synchronous DB read and captures a stale busy snapshot into the item's closure. **Fix:** cache the collection list; drive enabling through `CanExecute`.

**EX-04 · Medium · logic · `ExplorerViewModel.cs:3158` vs `:1042-1049` · conf: high**
```csharp
private void SaveDriveLastPaths()
```
Dead helper while a second inline copy of the same write runs, so the two paths can diverge (last-path persistence for drives). **Fix:** call the helper, delete the inline copy.

**EX-05 · Medium · a11y · `Views/ExplorerView.axaml:212-221,272-308` · conf: high**
Grid/tree lack keyboard navigation and AccessKeys for the column headers and context commands. **Fix:** add navigation + `AccessKey`/`HotKey` (cross-ref SE-10, LI-09).

**EX-06 · Low · resource-leak · `ExplorerViewModel.cs:219,3030-3031,3172-3212` · conf: high**
```csharp
private readonly SemaphoreSlim _incrementalCoverSemaphore = new(Math.Clamp(Environment.ProcessorCount / 2, 2, 4));
```
The incremental CTS and this semaphore are cancelled but never disposed. **Fix:** dispose both in `Dispose()`.

**EX-07 · Low · logic · `ExplorerViewModel.cs:3091` · conf: high**
```csharp
item.CoverLoadedOrAttempted = true;
```
Set in a `finally` after a cancelled extraction, so the cover is permanently marked "attempted" and never retried. **Fix:** set only after a successful extraction.

**EX-08 · Low · lifecycle · `ExplorerViewModel.cs:1357-1358,1512` · conf: med**
```csharp
// Do NOT pass ct to the outer Task.Run so finally { cts.Dispose(); } always runs
```
The comment documents the residual race: a posted UI callback can read a disposed token. **Fix:** central cancel/dispose ordering helper used by all enumeration sites.

**EX-09 · Low · perf · `ExplorerViewModel.cs:398` → `:537` · conf: med**
```csharp
RefreshDrives();
```
Constructor-time synchronous `DriveInfo.GetDrives()` — startup latency proportional to flaky/removable drives. **Fix:** `RefreshDrivesAsync` in the constructor.

**EX-10 · Low · duplication · `Views/ExplorerView.axaml.cs:212` vs `:933` · conf: high**
```csharp
double estCardHeight = _vm.CoverHeight + (_vm.ShowFileSize ? 58.0 : 42.0);
```
The second site uses `68.0`/`52.0`, so keyboard row math drifts from scroll math. **Fix:** one `EstimatedCardHeight` helper.

**EX-11 · Low · unbounded-growth · `ExplorerViewModel.cs:212-213,1203-1219` · conf: med**
```csharp
private readonly Stack<string> _backStack = new();
```
Navigation history uncapped; each navigation also rebuilds `DisplayItems` by copy. **Fix:** cap history depth; diff-based updates (cross-ref LI-02).

**SE-01 · Medium · persistence · `SettingsViewModel.cs:1082` · conf: high**
```csharp
_settingsRepo.Set(nameof(AppSettings.ExportThreads), clamped);
```
A synchronous DB write on every slider tick, while every sibling slider uses `ScheduleDebouncedSettingSave`. **Fix:** debounce like its neighbours.

**SE-02 · Medium · correctness · `SettingsViewModel.cs:420,495` (also `:342,358,718,728` · correct pairs at `:627-635,1046-1060`) · conf: high**
```csharp
_suppressSave = true;
```
Six suppress sites without `try/finally`; any throw inside those handlers leaves `_suppressSave = true` for the session, so settings stop persisting silently. **Fix:** an `IDisposable` suppress-scope helper used by all sites.

**SE-03 · Medium · validation · `SettingsViewModel.cs:752` (compare `:845-848`) · conf: med**
```csharp
partial void OnDefaultBrightnessChanged(int value) { if (!_suppressSave) { _settings.Brightness = value; ScheduleDebouncedSettingSave(nameof(AppSettings.Brightness), value); } }
```
No clamp (the Magnifier/Zoom handlers clamp), so a corrupt DB value survives, is re-saved, and reaches the reader. **Fix:** clamp in the handler.

**SE-04 · Low · logic · `SettingsViewModel.cs:663-680` · conf: high**
```csharp
case nameof(NightFilterIntensity): NightFilterIntensity = 30; break;
```
A `switch` of reset-to-default keys with no `default:` case, so a renamed property makes "restore defaults" silently no-op. **Fix:** key→reset delegate dictionary + log unknown keys.

**SE-05 · Low · resource-leak · `SettingsViewModel.cs:1349,1601,1656,1718,1782,1848` · conf: high**
```csharp
Interlocked.Exchange(ref _pluginsRefreshCts, localCts)?.Cancel();
```
Six download/refresh operations cancel the previous CTS but never dispose it. **Fix:** a swap helper that cancels *and* disposes.

**SE-06 · Low · concurrency · `SettingsViewModel.cs:540` vs `:531,385-391` · conf: med** — `Close()` does not flush pending debounced slider saves, so closing and reopening within 300 ms shows a stale DB value. **Fix:** `FlushPendingSliderSaves()` inside `Close()`.

**SE-07 · Low · logic · `Views/SettingsDrawerView.axaml:53` · conf: med**
```xml
IsVisible="{Binding IsFileAssocSupported}"
```
The tab *button* is hidden on unsupported platforms while `SelectedTabIndex=5` can still be restored, landing on an invisible tab. **Fix:** clamp tab index when a tab is collapsed.

**SE-08 · Low · logic · `SettingsViewModel.cs:1012` · conf: med**
```csharp
ExportQuality = value switch { 1 => 80, 2 => 85, _ => 78 };
```
Changing the format index silently overwrites the user's custom quality and writes two settings rows. **Fix:** coalesce writes, only reset when the value is a default.

**SE-09 · Medium · duplication · `Views/SettingsDrawerView.axaml:977-1241` · conf: high**
```xml
<Grid IsVisible="{Binding IsPluginsSubVoices}" Margin="20,14,20,16" RowDefinitions="Auto,*">
```
Three near-identical panels (voices / OCR / translation) ≈ 450 lines, with XAML↔VM index maps duplicated per panel. **Fix:** `SettingRow` + `CatalogSection` templated controls.

**SE-10 · Medium · a11y · `Views/SettingsDrawerView.axaml:27` · conf: high**
```xml
<Button Grid.Column="1" Classes="tb-icon" Command="{Binding CloseCommand}" Content="?" />
```
Glyph-only buttons with no automation name, no AccessKeys, and no `Esc` close for the drawer. **Fix:** `AccessKey`/`Name`, `TabControl` semantics, `Esc` handling (cross-ref EX-05, LI-09).

**BX-01 · Medium · persistence · `ExportDialogViewModel.cs:173-174,181,196,229,238,245` · conf: high**
```csharp
_settingsRepo.Set(nameof(AppSettings.ExportQuality), value);
```
Every dialog field change writes SQLite immediately (slider ticks and typed characters included). **Fix:** mark dirty, persist on close/export start.

**BX-08 · Low · logic · `BatchExportViewModel.cs:711` · conf: med**
```csharp
partial void OnFormatIndexChanged(int value) => Quality = value == 1 ? 80 : (value == 2 ? 85 : 78);
```
Batch-dialog handlers persist nothing while the single-export dialog does (`:1082` and `:1012`), so the two dialogs drift apart. **Fix:** mirror the debounced persistence.

**BX-09 · Low · duplication · `ExportDialogViewModel.cs:32` · conf: high**
```csharp
// 0=webp, 1=png
```
Comment says `1=png` while the mapping elsewhere is `2=jpg` (`:91,160,287`); the same options UI is duplicated in `ExportDialog.axaml:30-69` and `BatchExportDialog.axaml:163-200`. **Fix:** one shared `ExportOptionsPanel`, corrected comments.

**ST-01 · Low · duplication · `Styles/AppStyles.axaml:64` · conf: med**
```xml
<Setter Property="Foreground" Value="#ffffff" />
```
`Button.tb-icon.active` re-sets `Foreground` that another selector already owns; library-card state setters are split across scopes. **Fix:** merge selectors and co-locate state styles.

BX-02 (log concatenation + non-virtualizing queue), BX-03 (Spanish exception strings — `PdfExportService.cs:38,40,55,176`: `throw new ArgumentException("Ruta de salida inválida.", nameof(options);`), BX-04 (undisposed swapped CTS at `BatchExportViewModel.cs:520`), BX-05 (culture-fragile xref tokens `PdfExportService.cs:353,357,359` — `$"{offsets[obj]:D10} 00000 n \n"`), BX-06 (obsolete drag API behind `#pragma warning disable CS0618` at `BatchExportDialog.axaml.cs:19-24`), BX-07 (duplicated export-options markup) are detailed in §2 with their locations.


### 4.4 EPUB / FB2

**EP-01 · Medium · ui-blocking · `EpubReaderViewModel.cs:927` · conf: high**
```csharp
_paginatedPages = EpubHtmlParser.PaginateBlocks(...);
```
Pagination rebuild is synchronous and the page-height measurer builds real controls on the dispatcher thread (`EpubReaderView.axaml.cs:251` → `EpubBlockRenderer.cs:175-195`): one freeze per settings change/resize. **Fix:** `TextLayout`-based off-thread pagination + per-block height cache.

**EP-02 · Medium · unbounded-growth · `EpubReaderViewModel.Search.cs:52` · conf: high**
```csharp
_searchPlainTextCache[chapterIndex] = plain;
```
Whole-book plain text is retained for the VM lifetime (declaration `:33`, only three references in the file — no clear). **Fix:** LRU-cap and clear on search close.

**EP-03 · Medium · lifecycle-leak · `EpubReaderView.axaml.cs:251` · conf: med**
```csharp
_vm.PageHeightMeasurer = blocks => _blockRenderer.MeasurePageHeight(blocks, _vm);
```
The VM holds a closure over the view; `VM.Dispose` (`:1170-1227`) never nulls `PageHeightMeasurer`/`ReadCurrentScrollOffset`, so a VM outliving the view pins the visual tree. **Fix:** `AttachVm(null)` on detach + null the delegates in `Dispose`.

**EP-04 … EP-08 · Low** (conf. high): `GetVisualDescendants()` scans on every reading-area click (`:2055,2063-2066,2394,2604`); highlight re-anchoring re-derives plain text per block (`EpubReaderViewModel.Annotations.cs:150`); index/char-offset anchors drift across parser changes, recovered only by `SelectedText` (`EpubBlockRenderer.cs:988,1012-1016,1057-1092`); `_ = _vm.FindNext();` swallows pre-`try` failures (`EpubReaderView.axaml.cs:2275`); chapter HTML reparsed on every visit with no cancellation (`EpubBook.cs:301`).

### 4.5 TTS, audio, OpenAL

**AU-01 · High · concurrency · `OpenAlAudioPlayer.cs:200` (early return `:176-177`) · conf: high (mechanism), med (impact)**
```csharp
if (_context == null || !_alc.MakeContextCurrent(_context))
```
`MakeContextCurrent` is called only inside `EnsureOpen` (grep: the only other site is the unbind at `:542`), while `Pause`/`Resume`/`Stop` (`:364,377,396`) call `_al.*` under `_sync` from the caller's thread; the Sherpa pipeline binds the context on a pool thread (`SherpaTtsService.cs:394 → :483`) and `TtsService.Pause()` is a direct pass-through (`TtsService.cs:265`). Calls issued without a current context degrade into silent no-ops (pause/stop/volume). **Fix:** `EnsureContextCurrentLocked()` at every public entry.

**AU-02 · High · logic · `OpenAlAudioPlayer.cs:318-321,353-357` · conf: high** — `ShouldAbortDrainWhilePaused` + `PauseGraceMs` (30 s): pausing longer than the grace window breaks the drain without stopping the source, so playback can continue after the VM reports completion. **Fix:** stop the source when the grace expires; re-arm on resume.

**AU-03 · Medium · concurrency · `SherpaTtsService.cs:524` · conf: high** — the blocking channel write ignores `playCts` while `Stop()` unqueues, so the producer refills the queue: stop-to-silence latency is one sentence and can emit garbage. **Fix:** generation check inside `Enqueue`, cancel the writer between sentences.

**AU-04 · Medium · logic · `SherpaTtsService.cs:477-482,559-573` · conf: high** — `SpeakCompleted` is skipped when model loading throws or the sentence list is empty, stalling the VM's auto-advance (`EpubReaderViewModel.Tts.cs:811-855`) forever on a failing paragraph. **Fix:** contract — `Speak` always terminates with a completion event.

**AU-06 · Medium · unbounded-growth · `AudioExportService.cs:351,462-466,483-497` · conf: high** — per-chapter WAVs are retained in `%TEMP%\LupasReader_AudioExport_<guid>` until the merge; a whole-book export writes multi-GB with no preflight. **Fix:** per-chapter delete when not merge-bound; concat AAC instead of WAV.

**AU-07 · Low · logic · `SherpaTtsService.cs:840-863,335-339` · conf: high** — verified: the RIFF header is rewritten after the full synthesis, so a >4 GiB book fails only after the whole (possibly hours-long) synthesis, leaving a headerless file.
```csharp
if (dataLength < 0 || dataLength > uint.MaxValue - 36L) throw new ArgumentOutOfRangeException(nameof(dataLength), "WAV data length exceeds 4 GiB RIFF limit.");
```
**Fix:** preflight size estimate, or RF64/w64 output.

**AU-09 · Medium · ui-blocking · `TtsService.cs:447-455,512` (`initDone.Wait`, `InvokeOnWorker`), `:609-650` + `ReaderViewModel.cs:691` · conf: high** — voice enumeration (registry + COM) and worker init block the UI on reader open / first speak. **Fix:** async init + cached voice list.

**AU-16 · Medium · perf · `ReaderViewModel.cs:691` + `SherpaTtsService.cs:194` · conf: high** — `TtsServiceFactory.Create` per reader session: full recursive voice scan plus a new OpenAL/ffmpeg stack per opened book, on the UI thread. **Fix:** app-level singleton service + cached discovery.

**AU-17 · Medium · perf · `SherpaTtsService.cs:112-150` · conf: low** — the model lease pool holds one slot, so voice A/B switching reloads ~60 MB each time. **Fix:** 2-3 entry LRU.

**AU-05, AU-08, AU-10 … AU-15 · Low**: static `ModelLocks`/`.prepared` mirror never evicted (`PiperVoiceDiscovery.cs:138,259-283`); two `IsDefault: true` catalog entries (`PiperVoiceCatalog.cs:27,57`); cancel-then-veto close dance (`AudioExportWindow.axaml.cs:29-36`); unverified PATH `ffmpeg` probe (`AudioExportService.cs:94-110`); missing same-path preflight; silent `NullTtsService` fallback (`TtsService.cs:88-97`); hard clamp in `FloatToPcm16Bytes` distorting >100 % exports (`SherpaTtsService.cs:827-838`); `_discovered[0]` voice fallback without logging (`:777-795`).

### 4.6 OCR and translation

**OC-02 · Medium · concurrency · `OnnxOcrService.cs:449-467` · conf: high**
```csharp
using var reg = timeoutCts.Token.Register(() => { try { runOptions.Terminate = true; } catch { } });
```
Only a 120 s timeout terminates the `Run`; the caller's `ct` is never linked, so cancelling an OCR pass waits up to 120 s (the translation path already implements the correct pattern at `OnnxTranslationService.cs:349,358-365`). `ct.ThrowIfCancellationRequested` exists only between phases (`:526,563,744`). **Fix:** link `ct` into `Terminate` and map to `OperationCanceledException`.

**TR-01 · Medium · perf · `OnnxTranslationService.cs:368-380` · conf: high (scoped)**
```csharp
_loaded?.Dispose(); _loaded = null; _loaded = LoadedTranslationModel.Load(modelInfo, _log);
```
Single-slot model cache keyed by `FolderPath`: an Opus-MT bridge (X→en, then en→Y) uses two different model folders, so each bridge hop pays a full model load and alternating language pairs reload per request. Verified that the single-model NLLB path does **not** reload (`:370-374`). **Fix:** LRU pool of loaded models, mirroring the OCR session pool (`OnnxOcrService.cs:93-333`).

**OC-03 · Medium · memory · `OnnxOcrService.cs:714,748,768,959` · conf: high** — fresh `DenseTensor<float>([1,3,h,w])` per call (~15 MB into the LOH), up to six preprocessing passes. **Fix:** pooled backing buffers + per-instance canvas reuse.

**OC-04 · Medium · error-handling · `OnnxOcrService.cs:621-646,990-996` · conf: high** — a missing `dict.txt` yields an empty charset and silently returns nothing, with no `ErrorMessage`. **Fix:** labeled error when the charset is empty.

**OC-05 · Medium · logic · `OcrModelDiscovery.cs:169,108-113` · conf: high** — a 110 MB server detector outranks the catalog default `det-v5`. **Fix:** exclude the server variant from default ranking.

**TR-02 · Medium · logic · `OnnxTranslationService.cs:564` + config read `:963-990` · conf: med** — `forced_bos_token_id` is never read or injected (grep: zero hits), so early EOS acceptance degrades output for models that require it. **Fix:** parse and push the forced BOS.

**TR-03 · Medium · perf · `OnnxTranslationService.cs:481` · conf: high**
```csharp
: generated.ToArray();
```
The no-cache branch re-feeds the whole sequence each step, so logits grow `[1, seq, vocab]` per token. **Fix:** cap re-feed length / slice last position.

**TR-09 · Low · logic · `OnnxTranslationService.cs:526` · conf: high**
```csharp
nextToken = ArgMaxLastPosition(logitsTensor);
```
Greedy decoding only; the sole repetition guard is the 12-repeat heuristic, which can loop out of style. **Fix:** `no_repeat_ngram_size` guard, optional beam path.

**OC-01, OC-09, LI-… · Medium**: first `IsSupported` read triggers a recursive model scan synchronously (`HybridOcrService.cs:29 → OnnxOcrService.cs:366`); Windows OCR recreates the `OcrEngine` per pass (`WindowsOcrService.cs:267`).

**OC-06, OC-07, OC-08, TR-04 … TR-09 · Low**: cold-start double-load race (`OnnxOcrService.cs:191`); test-only `TryRunWithTimeout` reintroducing a blocked thread (`:473-518,488`); culture-lowercase in post-processing and substring model match (`OcrTextPostProcessor.cs:127`, `OcrModelDiscovery.cs:146`); Unigram fallback on an NLLB BPE model (`OnnxTranslationService.cs:880`); dead `IsDefault` clause in discovery (`TranslationModelDiscovery.cs:29-32`); non-empty-file-only integrity check (`:159`); undisposed CTS in the translation window (`TranslationWindowViewModel.cs:162`); hop-1 partial text shown as if it were the translation (`:229` + `OnnxTranslationService.cs:212-230`).

### 4.7 Data and persistence

**DA-01 · Medium · perf (N+1 / reader nesting) · `LibraryRepository.cs:99-104` + `:1036-1051` · conf: high (verified behavior)**
```csharp
using var reader = cmd.ExecuteReader();
if (!reader.Read()) return null;
var storedPath = reader.GetString(0);
var tags = LoadItemTags(conn, storedPath);
```
A second reader is opened on the same connection while the first is still positioned. **Corrected severity:** the earlier claim that this throws is disproved — with `Microsoft.Data.Sqlite` 11.0.1 a second command reads fine and the outer reader keeps its position (measured: `outer row1=/a/b/7 row2AfterNested=/c/d/9 next=False`). The remaining cost is one extra round-trip per lookup (N+1) plus provider-dependent fragility if the code is ever ported to a MARS-less provider. **Fix:** one JOIN with `group_concat`, or read the columns into locals and dispose the reader first.

**DA-03 · Medium · unbounded-growth · `ThumbnailCacheRepository.cs:29-49` · conf: high** — `ThumbnailCache` BLOBs have no cap or timestamp column (`AppDatabase.cs:178-183`), unlike `ExplorerCovers`, which has a pruning counter; only orphan purging exists (`:75-105`). **Fix:** add `UpdatedUtc` + LRU prune mirroring `ExplorerRepository.PruneExcessCoversCore`.

**DA-04 · Medium · logic · `LibraryBackupService.cs:303-305,314-319` vs `:118-140` · conf: high** — export writes an unbounded JSON file (base64 covers included), while import rejects anything above 64 MiB, so a library can be exported into a file it cannot re-import. **Fix:** validate serialized size at export time or share the cap.

**DA-05 · Medium · logic · `LibraryBackupService.cs:426` · conf: high** — `"DELETE FROM SessionTabs;"` during restore wipes the open-tab session; `ClearAll` does not. **Fix:** parameterize or drop the DELETE.

**DA-06 · Medium · concurrency · `AppDatabase.cs:316` · conf: med** — a `Serializable` (immediate) transaction on every startup makes a second instance wait and then fail on `SQLITE_BUSY`; a crash mid-`Initialize` can leave a partial schema. **Fix:** single immediate transaction plus early-return when nothing needs migrating.

**DA-07 · Medium · logic · `PluginDownloadService.cs:288-290` · conf: high**
```csharp
Directory.Move(stageDir, dest);
```
The old dictionary directory is deleted before the move; a failed move or an archive lacking `.ifo` leaves no working install. **Fix:** rename-aside → move-in → delete-aside only on success.

**DA-02, DA-08 … DA-18 · Low/Medium**: `LibraryTags` INSERT race vs `UNIQUE` under deferred transactions (`LibraryRepository.cs:998`); uncapped JSON responses (`PluginDownloadService.cs:318,351`); `HttpClient.Timeout` covering headers only (`:60`); redirect re-send dropping content/headers (latent, `:108-131`); NTFS alternate-data-stream and reserved-name entries surviving the extraction filter (`:710`); interpolated DDL identifiers (`AppDatabase.cs:360,369`); `Settings` null/"" asymmetry (`SettingsRepository.cs:201-208` vs `:375-381`); `ExplorerCovers` prune-counter race (`ExplorerRepository.cs:97-98`); legacy `UNIQUE` collation drift (`AppDatabase.cs:241-243`); N+1 cascade deletes and unindexed `LastOpenedUtc` sorts (`LibraryRepository.cs:778-848`); uncoordinated `-wal`/`-shm` deletion (`AppDatabase.cs:66-79`); duplicated tag helpers between repository and backup service (`:981-1001` vs `LibraryBackupService.cs:601-686`).

**DA-19 · Medium · perf · `AppDatabase.cs:81-89` · conf: high**
```csharp
public SqliteConnection CreateConnection()
```
Every repository call opens a fresh connection and re-applies the PRAGMA set (`:45-50,86-87`); there is no unit of work, so multi-statement flows re-enter the connection each time. **Fix:** one owned long-lived connection or a per-operation unit of work over the transaction plumbing.

**DA-20 · Medium · logic · `AppDatabase.cs:309,357-371` · conf: high**
```csharp
cmd.CommandText = "SELECT sql FROM sqlite_master WHERE type='table' AND name='LibraryCollections';";
```
Schema existence is detected by sniffing `sqlite_master` text, and there is no `PRAGMA user_version` stamp, so migrations cannot be ordered, skipped or rolled back. **Fix:** numbered transactional migrations stamped in `user_version`.

**DA-21 · Low · perf · `ExplorerRepository.cs:57-94` · conf: med** — the cover upsert runs `UPDATE` then `INSERT` (two round-trips) where `:227-232` already uses `INSERT … ON CONFLICT DO UPDATE … RETURNING`. **Fix:** use the same upsert shape.

**DA-22 · Medium · ui-blocking · `LibraryBackupService.cs:131` · conf: high**
```csharp
File.WriteAllText(tmpPath, JsonSerializer.Serialize(data, options));
```
The whole library object is materialized as one string, so a large export freezes the calling thread and spikes memory (paired with `DA-04`). **Fix:** `Utf8JsonWriter` straight to a `FileStream` with the size cap checked during writing.

**DA-23 · Low · validation · `AppDatabase.cs:45-50,86-87` · conf: med** — no `PRAGMA foreign_keys` anywhere in the schema path (the cascade logic is therefore hand-written in `LibraryRepository.cs:778-848`), and `synchronous` is left at the WAL default. **Fix:** FK enforcement is a larger refactor (it requires the delete order to change); a `synchronous=NORMAL` decision should be documented rather than left implicit.

### 4.8 Cross-cutting patterns (measured, all files)

**XX-01 · Medium · error-handling — 37 files contain bare `catch {}`** (counts per file): `TtsService.cs` 35, `SherpaTtsService.cs` 10, `OpenAlAudioPlayer.cs` 10, `AudioExportService.cs` 9, `PluginDownloadService.cs` 9, `SettingsViewModel.cs` 12, `ReaderViewModel.cs` 16, `SharpCompressComicSource.cs` 12, `PlatformService.cs` 8, `ExplorerViewModel.cs` 8, `MainWindowViewModel.cs` 8, `EpubReaderViewModel*.cs` 14, `OnnxOcrService.cs` 8, `ZipComicSource.cs` 7, `SingleInstanceService.cs` 5, `ThumbnailCache`/`Cbx`/`EpubExport`/`LogService`/`PdfExport` 1-4 each, `App.axaml.cs` 3, others ≤3. Most are intentional teardown hedges, but the ones on state-transition paths (SH-04, CM-06, EP-07, AU-13) hide real failures. **Fix:** log-or-comment discipline; a `Swallow` helper with a comment at each site.

**XX-02 · Medium · lifecycle — 7 `async void` handlers**: `Views/EpubReaderView.axaml.cs:2316`, `Views/LibraryView.axaml.cs:162`, `Views/MainWindow.axaml.cs:743`, `Views/ReaderView.axaml.cs:1092,1369,1765,1784`. Exceptions inside them reach only `TaskScheduler.UnobservedTaskException`; the MainWindow drop handler also dereferences `_vm` after awaits (SH-39). **Fix:** `async Task` + `FireAndForget`-style wrapper with logging.

**XX-03 · Medium · ui-blocking — 10 sync-over-async sites**: `SherpaTtsService.cs:524,547,651` (`GetAwaiter().GetResult()` ×3 per speak), `TtsService.cs:513` (`tcs.Task.Result`), `AudioExportService.cs:961`, `OnnxOcrService.cs:492,497,511,516` (`task.Wait`/`task.Result`), `EpubReaderViewModel.Annotations.cs:43` (`t.Result`). None run on the UI thread today, but two block a pool thread per active speak and the `task.Wait(timeout)` path in OCR is documented as test-only (OC-07). **Fix:** async channel writes; delete the test-only blocking helper.

---

## 5. Claims disproved during verification

| Claim (source) | Evidence |
|---|---|
| "PNG cover embedded into M4B/MP3 with `-c:v copy` produces invalid files" | Executed the bundled `src/LupasReader/Assets/Tools/ffmpeg.exe` with the exact argument lists from `AudioExportService.cs:832-847` and `:859-876`: M4B exit 0 (9,832 bytes) and MP3 exit 0 (8,716 bytes); without `-c:v copy` ffmpeg re-encodes to h264 and the MP4 muxer rejects it — the flag is required, not a defect |
| "Translation loads the model twice per bridge" | `OnnxTranslationService.cs:370-374` reuses `_loaded` when `FolderPath` matches; single-model (NLLB) bridges reuse one load; reload only happens across different model folders (→ scoped to TR-01) |
| "Nested `SqliteDataReader` in `GetByPath` throws on every hit" | Measured with `Microsoft.Data.Sqlite` 11.0.1: second command reads succeed and the outer reader keeps its row position (`NESTED-READER OK … outer row1=/a/b/7 row2AfterNested=/c/d/9`) → downgraded to DA-01 (perf/fragility) |

## 6. Verified-hardened areas (do not "fix")

- **Path traversal / zip bombs:** extraction sandboxing and per-entry + total caps (`PluginDownloadService.cs:697-734,812-815,828,854-872`); archive reads bounded to 256 MB with pixel caps (`ComicSourceHelpers.cs:14-20,164-204`); EPUB entry caps 32/100 MB (`EpubBook.cs:899-900`) and no extraction at all (entry map only, `:131-137`).
- **XXE:** `DtdProcessing.Ignore` + `XmlResolver = null` + `MaxCharactersFromEntities` (`EpubBook.cs:908-913`, `Fb2Parser.cs:224-229`, `EpubHtmlParser.cs:525-533,540-545`); ComicInfo XML capped at 1 MB with DTDs prohibited (`ComicInfoParser.cs:86-97`).
- **Shell execution:** ffmpeg via `ArgumentList` only, `-nostdin`, process-tree kill on cancel (`AudioExportService.cs:945-971`); link-scheme whitelist before shell-open (`EpubHtmlParser.cs:1009-1015`).
- **SQL:** every value bound through parameters; interpolated strings only carry OS-derived collation constants (`AppDatabase.cs:13-16`) or literal `switch` SQL.
- **Supply chain:** SHA-256 pinning for ffmpeg/voices/models at download time (`PluginDownloadService.cs:572-591`), HTTPS enforced before/after redirects (`:162-179`), `MZ` probe for the binary.
- **Clipboard Win32:** `GlobalFree` on every failure branch, ownership transfer on `SetClipboardData` success, integer guards before pointer math (`PlatformService.cs:241-328`).
- **Bitmap lifetime:** ref-counted `SharedBitmap` with dispose-at-zero and lease-clone safety for long inference calls (`SharedBitmap.cs:47-79`, `OnnxOcrService.cs:473-490`, draw ops at `ComicCanvasControl.cs:1140-1141,1174-1175`).
- **Sorting/round-trips:** ordinal `NaturalSortComparer` for all filename sorts; invariant-culture settings writes (`SettingsRepository.cs:204-207`).
