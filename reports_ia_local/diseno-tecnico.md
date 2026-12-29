# Diseño Técnico — LupasReader

**Fecha:** 2026-12-29 · **Derivado de:** análisis completo de `src/LupasReader` (127 archivos, ~58.000 LOC).
**Producto:** lector de cómics, manga y ebooks de escritorio multiplataforma (Windows/macOS/Linux).

---

## 1. Stack tecnológico

| Capa | Tecnología |
|---|---|
| UI | **Avalonia 11.2.3** (Fluent theme, Skia, compiled bindings por defecto), ItemsRepeater, ColorPicker |
| MVVM | **CommunityToolkit.Mvvm 8.3.2** (`ObservableObject`, `[ObservableProperty]`, `[RelayCommand]`) |
| Runtime | **.NET 10** (`net10.0`, WinExe, nullable habilitado, unsafe) |
| Persistencia | **Microsoft.Data.Sqlite 11** (WAL, conexión por operación) |
| DI | Microsoft.Extensions.DependencyInjection (todo singleton) |
| Imagen | **SkiaSharp** + PDFtoImage (Pdfium) para PDF |
| Comprimidos | **SharpCompress 0.50** (ZIP/RAR/7Z/TAR) |
| IA | **ONNX Runtime 1.17** (OCR DBNet+CTC, traducción seq2seq), **sherpa-onnx** (TTS Piper), Microsoft.ML.Tokenizers |
| Audio | **Silk.NET.OpenAL** (OpenAL Soft), SAPI COM (Windows), ffmpeg embebido para transcodificado |
| Audio nativo Windows | Interop WinRT manual (vtables) para `Windows.Media.Ocr` |
|otros| Tmds.DBus (Linux), SQLitePCLRaw, Google.Protobuf (diccionarios StarDict) |

Empaquetado: `Assets\Tools\ffmpeg` como `EmbeddedResource`; locales JSON como Content; iconos como AvaloniaResource. Tests: `LupasReader.Tests` y `LupasReader.HeadlessTests` (vía `InternalsVisibleTo`).

## 2. Estructura del repositorio

```
src/LupasReader/
  Program.cs            Entry point [STAThread], single-instance
  App.axaml(.cs)        Boot, DI, tema, shutdown
  ViewModels/           16 VMs (ReaderViewModel 3.779 l. es el núcleo)
  Views/                12 ventanas/UserControls + Helpers (EpubBlockRenderer, drag)
  Controls/             ComicCanvasControl, WebtoonPageControl, JustifiedParagraphControl, ColorSwatchButton
  Services/             ~20 servicios + subcarpetas Epub/, Ocr/, Translation/, Sources/
  Data/                 AppDatabase + 8 repositorios
  Models/               DTOs, enums, SharedBitmap (refcount nativo)
  Assets/Locales/       es/en/it/fr/pt/ca (JSON planos)
```

## 3. Arranque y ciclo de vida

1. `Program.Main` `[STAThread]` → `SingleInstanceService.Acquire()`: mutex nombrado `Local\LupasReader_SingleInstance_{sha256(user)[..12]}` + named pipe `LupasReader_IPC_{suffix}`. Instancia secundaria envía la ruta del archivo (token `__ACTIVATE__`, payload validado por `IsAcceptablePayloadPath`, lectura con timeout 10 s) y sale.
2. `App.OnFrameworkInitializationCompleted`: flag `--reset` borra la DB; contenedor DI (todos singletons: `AppDatabase`, 9 repos, `AppSettings`, servicios, VMs); tema; purge de miniaturas huérfanas en background.
3. `MainWindow(vm, settings)`. IPC escucha en hilo aparte y postea a UI.
4. Shutdown: `ShutdownRequested` → `DisposeShutdownResources` (SaveAllOnShutdown → VM.Dispose → SingleInstance.Dispose → ServiceProvider.Dispose, cada paso con guard). `UnhandledException` se loguea (`LogService`: canal acotado 4096 DropOldest + worker asíncrono + rotación 5 MB).

## 4. Arquitectura MVVM y navegación

- `MainWindowViewModel` (orquestador, 1.720 l.) posee `Tabs: ObservableCollection<TabViewModel>`. Un `TabViewModel` encapsula el ciclo de vida de un modo: `library://`, `explorer://`, `pending`, `reader` (cómic), `epub`.
- **Carga diferida**: al iniciar se prioriza la última pestaña activa (o la pasada por CLI/drag&drop); las demás se materializan bajo demanda al seleccionarlas.
- `ExplorerViewModel` se instancia por pestaña (`CreateNewInstance()`); los demás VM son singletons.
- **Sesiones persistentes**: snapshot de tabs en hilo UI, guardado en background con coalescing; geometría de ventana persistida en `Closing` con validación de pantalla.
- Dispatch de teclas en `MainWindow.OnKeyDown` con prioridad estricta: captura de teclas → modales → globales → contexto (reader/explorer/library) → Esc. Foco gestionado por `HiddenControlFocusGuard`.

## 5. Capa de datos

- **DB:** `%APPDATA%\LupasReader\lupas_reader.db`, WAL + `busy_timeout=5000`, **conexión por operación** (`AppDatabase.CreateConnection`) — correcto para concurrencia, costoso en frecuencia.
- **13 tablas:** Settings, Library, LibraryCollections, LibraryTags, LibraryItemTags, SessionTabs, ThumbnailCache, EbookBookmarks, ComicBookmarks, EffectPresets, EbookHighlights, ExplorerCovers, ExplorerBookmarks, Shortcuts.
- **Migraciones idempotentes** (`EnsureColumnExists`, rebuild de `LibraryCollections`, `EnsurePathIndexes` con `COLLATE NOCASE` en Windows) + `ResolveCanonicalLibraryPath` para case-insensitivity. Parámetros siempre parametrizados.
- **Repositorios:** `LibraryRepository`, `SettingsRepository`, `SessionRepository`, `ExplorerRepository`, `ShortcutRepository`, `EffectPresetRepository`, `ThumbnailCacheRepository`, `EbookAnnotationRepository`.

## 6. Biblioteca (LibraryViewModel)

Grid de filas virtualizadas (`VirtualizingStackPanel` + ItemsControl por fila), decodificación lazy de portadas con semáforos, drag&drop interno con validador precomputado, búsqueda con debounce (250 ms), ordenación (recientes/nombre/progreso), colecciones y etiquetas, favorites, picker de portadas. Acciones sobre portada: ficha de metadatos, abrir carpeta, eliminar.

## 7. Explorador (ExplorerViewModel)

- `FileSystemWatcher` + debounce con generation-guard; caché SQLite de portadas (`ExplorerCovers`) con prune por conteo de upserts; type-ahead; paneles laterales redimensionables persistidos; ruta editable + migas; 5 filtros de extensión; 4 tamaños (`Ctrl+rueda`); navegación completa por teclado; menús contextuales (abrir, añadir a biblioteca, conversión por lotes, propiedades).

## 8. Lector de cómics

### 8.1 Fuentes (`Services/Sources/`)
`ComicSourceFactory` detecta formato por extensión + magia de bytes y crea un `IComicSource` (`Pages`, `GetPageBytesAsync` crudo, `DecodePageAsync` → SKBitmap): Zip, SharpCompress (RAR/7z), Tar, Folder, Epub, Pdf, Clipboard. `SharpCompressComicSource` es el más sofisticado: reader en background que pre-decode páginas secuenciales en un buffer sólido con evicción por bytes y waiters (`TaskCompletionSource`) por página. Ninguna fuente extrae a disco (sin zip-slip). `ComicInfoParser` parsea metadatos con `DtdProcessing.Prohibit`.

### 8.2 Estado (`ReaderViewModel`, 3.779 l.)
Máquina de estados: `CurrentIndex`, `ViewMode` (Single/Double/Webtoon, derecha→izquierda en manga), zoom 0,25×–4×, fit (ancho/alto/original), rotación 90° por cómic/página, lupa (tecla hold `Z`), efectos por cómic con persistencia en biblioteca (debounce). Cancelación por CTS por-feature (`_renderCts`, `_ocrCts`, `_panelDetectCts`, `_guidedAutoTtsCts`) + `_lifetimeCts`; `Dispose` cancela todo y vierte guardados.

### 8.3 Caché de páginas (`PageCacheManager`)
Dos diccionarios concurrentes (bytes crudos y procesados auto-levels/auto-crop) con `SharedBitmap` (refcount atómico sobre SKBitmap nativo), semáforo que serializa decodificaciones, ventana deslizante de precache (5 atrás, N adelante) e invalidación por generación al cambiar efectos. El VM publica `LeftBitmap`/`RightBitmap` (1 ref); `ComicCanvasControl` toma refs temporales por frame en el ctor del draw-op y libera en `Dispose`, protegiendo el bitmap del compositor.

### 8.4 Render (`ComicCanvasControl`)
`Render` calcula layout/pan y encola un `ComicDrawOperation` (ICustomDrawOperation) que dibuja con Skia: pipeline de filtros (auto-niveles, brillo/contraste/nitidez/gamma/black-level/exposición/temperatura Kelvin/saturación, limpieza de grises, papel cálido, invertido), lupa y resaltado de texto guiado. **Webtoon** invierte el modelo: `WebtoonPageViewModel` carga páginas bajo demanda con generación atómica; `WebtoonPageControl` las apila; scroll sincronizado a los Hz del monitor con timers de asentamiento y offset estimado.

### 8.5 Vista guiada (paneles)
`ComicPanelDetectorService` detecta viñetas (LRU en el VM keyeado por página+modo+auto-levels+auto-crop) en `Task.Run`; OCR recorta el panel con efectos aplicados (`CropPanelBitmapWithEffects`), guarda el último crop bajo lock; TTS guiado en cola (`RunGuidedPanelAutoTtsAsync`) con OCR→speech encadenado.

## 9. Lector de ebooks

### 9.1 Parseo (`Services/Epub/`)
`EpubBook.Open/CreatePrebuilt`: zip → entryMap normalizado (sin extraer a disco) → OPF → manifest + spine + TOC (nav XHTML y NCX) → `DetectComicLike` (EPUB de imágenes se redirige al visor de cómics). `ReadChapterBlocks(i)` lazy con caché. Formatos: **EPUB 2/3** (`EpubHtmlParser` → bloques `Paragraph/Heading/Quote/Table/Image/ListItem/Divider` + spans inline; `EpubCssParser` subconjunto tag/id/class con especificidad, em/rem→px), **FB2** (`Fb2Parser`, binarios a RAM), **Markdown** (división por capítulos, tablas GFM, imágenes locales con validación de contención), **TXT** (detección de capítulos, decodificador con validación estricta).

### 9.2 Paginación y render
`PaginateBlocks` (EpubHtmlParser) hace split binario de párrafos/tablas contra un `PageHeightMeasurer` inyectado por la View (`EpubBlockRenderer.MeasurePageHeight` mide con controles Avalonia reales). VM: `RebuildPagination` con throttle 200 ms. View: modo paginado y modo scroll con chunks de 40 bloques + placeholders y corrección de offset. Render visual: `SelectableTextBlock` simple o `JustifiedParagraphControl` (composición manual con `TextLayout`: justificación completa, hyphenation rules-based para es/en/ca/fr/it/pt, small-caps, superscripts, colores CSS, highlights, tracking TTS). Selección cross-bloque con tunnel handlers + captura de puntero.

### 9.3 Anotaciones y búsqueda
Highlights/marcadores persistidos en SQLite (`EbookAnnotationRepository`) anclados a índice de bloque del capítulo (mapa por referencia) + offsets de chars. Búsqueda: debounce 250 ms, `Task.Run`, caché de texto plano por capítulo, navegación por `ReferenceEquals` o texto. Diccionario: `StarDictService` (.ifo/.idx[.gz]/.dict[.dz], random-access dictzip). Fuentes: `EpubFontService` (portable `<exe>/fonts` + `%AppData%`, carga en background).

## 10. TTS y audio

`TtsServiceFactory` → `CompositeTtsService` con dos implementaciones:
- **WindowsTtsService**: SAPI COM en hilo **STA dedicado**, comandos vía `InvokeOnWorker` (timeout 3 s).
- **SherpaTtsService**: sherpa-onnx con `SherpaModelLeasePool` refcounted; pipeline producer/consumer con `Channel` bounded=2; voces Piper descubiertas/descargadas (`PiperVoiceDiscovery/Catalog`, SHA pineado).
Reproducción: `OpenAlAudioPlayer` (OpenAL Soft, cola máx 4 buffers). VM (`EpubReaderViewModel.Tts`, 709 l.): speak por párrafo con serial anti-eventos tardíos, avance automático de página/capítulo en background, sleep timer, tracking palabra/línea vía `SpeechProgress` → Dispatcher → `JPC.SetTtsProgress`. Exportación a audio: `AudioExportService` (WAV por capítulo → ffmpeg con SHA-256 pineado y escritura atómica `.part`→move; MP3/M4B con capítulos FFMETADATA1).

## 11. OCR (`Services/Ocr/`)

`OcrServiceFactory.Create` siempre produce `HybridOcrService`, que resuelve motor por disponibilidad: **Windows WinRT** (`WindowsOcrService`: interop COM manual con vtables, `RoInitialize` MTA por thread, snapshot fuera de UI, reintentos con escalado/inversión/engrosado, preproceso Skia) o **ONNX** (respaldo). ONNX: `OnnxSessionPool<InferenceSession>` con sesiones reference-counted (lease), cache 1 detector + 2 recognizers con LRU. Pipeline: DBNet con normalización ImageNet → flood-fill de boxes → orden de lectura por bandas → rec CTC greedy → `OcrTextPostProcessor` (limpieza, de-hifenación, salto de párrafo por geometría, extracción de bocadillo). Descubrimiento de modelos en `<exe>\ocr` y `%AppData%\LupasReader\ocr`; catálogo con SHA-256 pineado; descarga con techos anti-DoS y bloqueo de zip-slip/symlinks (`PluginDownloadService`).

## 12. Traducción (`Services/Translation/`)

`OnnxTranslationService` (única implementación): **un modelo cargado a la vez** bajo `SemaphoreSlim` gate, referencia-contada por usuarios para dispose diferido, unload posponible. Caché LRU de 256 segmentos. Segmentación en líneas/oraciones ≤320 chars con cortes CJK/superficie. Decodificación seq2seq: encoder → decoder autoregresivo greedy con KV-cache (`use_cache_branch`, doble buffering cero-copia), límite de pasos y parada por repetición. Tokenizadores: `LlamaTokenizer` (Microsoft.ML.Tokenizers) con fallback a `SentencePieceUnigramTokenizer` propio (protobuf + Viterbi). Catálogo: 12 pares Opus-MT Int8/FP32 + NLLB-200 600M/1.3B, SHAs pineados por commit; puentes EN (`ComputeEnglishBridges`). UI: `TranslationWindowViewModel` cancela la traducción previa y marsella vía `Dispatcher.Post`.

## 13. Exportación

Patrón común: archivo temporal `.tmp_<guid>` + `File.Move(overwrite)` al final.
- **CBZ** (`CbzExportService`): ZipArchive sin compresión, `Parallel.ForEachAsync` con escritura serializada bajo lock, dedup de nombres, `ComicInfo.xml` preservado.
- **EPUB** (`EpubExportService`): EPUB 3 fixed-layout; `mimetype` primero; XHTML por página; nav+OPF generados con `XElement`; RTL vía `page-progression-direction`.
- **PDF** (`PdfExportService`): escritor PDF 1.4 mínimo a mano — JPG `/DCTDecode`, PNG/WebP → RGB Flate con zlib+Adler32 propios, xref con objetos libres, ventana deslizante de tareas.
- **Batch** (`BatchExportViewModel`): cola con conversión CBZ/EPUB/PDF por lotes, efectos compartidos (`ComicEffectsViewModel`), borrado opcional de originales con confirmación.
- **Audio** (`AudioExportDialogViewModel` + `AudioExportService`): rangos de capítulos, merge M4B, skip existentes, detección async de ffmpeg.

## 14. Efectos de imagen

`ComicEffectsViewModel` = fachada MVVM sobre `ComicImageSettings` (brillo, contraste, nitidez, gamma, black-level, exposición EV, temperatura Kelvin origen/destino, saturación, filtros binarios, fondo) con presets en `EffectPresetRepository` y flags `_suppressSync`/`_suppressPresetApply` anti-recirculación. `ComicEffectsPanel.axaml` es el UserControl compartido entre lector (panel flotante no modal, tecla `E`) y exportación por lotes. Auto-niveles y autorecorte de bordes por cómic.

## 15. Ajustes, atajos, i18n y servicios transversales

- **SettingsViewModel** (1.585 l.): cada propiedad espejada a `SettingsRepository` (SQLite) con cambios en caliente (idioma, tema).
- **ShortcutService**: catálogo estático de 44 acciones (slots, scope por flags, `IsHoldKey` para lupa/preview), overrides en tabla Shortcuts, detección de conflictos con reemplazo transaccional.
- **LocalizationService**: 6 JSON planos, cambio en caliente, fallback clave-propia, strip de `<small>/<strong>` en traducciones.
- **LibraryBackupService**: JSON v1 atómico (.tmp+Move), portadas en blob, import combine/replace con remapeo de colecciones y tolerancia a ciclos.
- **PlatformService/FileAssociationService**: registro de asociaciones (HKCU en Windows), apertura de carpetas, verbos de shell.
- **HiddenControlFocusGuard**: foco de controles ocultos.

## 16. Modelo de hilos (resumen)

| Tarea | Hilo |
|---|---|
| Bindings, layout, render Avalonia | UI |
| Decodificación imágenes/PDF, OCR, traducción, detección de paneles, parseo EPUB/FB2 | Task.Run (thread pool) |
| SAPI COM | STA dedicado |
| OpenAL, ORT native | workers propios |
| SQLite | conexión por operación, desde UI o background |
| Logging | worker asíncrono con canal acotado |

Marshalling siempre por `Dispatcher.UIThread.Post`. Cancelación por `CancellationTokenSource` por-feature + `_lifetimeCts` global.

## 17. Patrones de diseño y fragilidades conocidas

**Patrones:** MVVM estricto con compiled bindings; factory+strategy para fuentes y motores OCR/TTS; pool reference-counted para sesiones ONNX; refcount manual (`SharedBitmap`) para memoria nativa Skia; escritura atómica tmp+move en todas las salidas a disco; SHA pinning en todas las descargas; generación-guard en pipelines asíncronos; debounce/coalescing en persistencia.

**Fragilidades estructurales** (ver `informe-errores.md` e `informe-mejoras.md`):
1. `ReaderViewModel` (3.779 l.) y `ExplorerViewModel` (2.798 l.) son dioses; extraer OCR/TTS, Webtoon, portadas y persistencia a servicios.
2. Orquestación de render fire-and-forget sin canal ordenado → races en conmutación de modos.
3. Refcount manual de bitmaps con contrato frágil (doble lectura no atómica en `SharedBitmap.Bitmap`).
4. Interop WinRT con vtables hardcoded sin verificación.
5. Depuración de dependencias View→VM vía delegates (`PageHeightMeasurer`) invocados fuera de UI.
6. SQLite síncrono desde UI en muchos puntos de usuario.
