# Informe de Mejoras — LupasReader

**Fecha:** 2026-12-29 · Derivado del análisis completo de `src/LupasReader`.
**Dificultad:** 🟢 Fácil (cambio puntual, <1 día) · 🟡 Media (refactor acotado, días) · 🔴 Alta (rediseño, semanas).
Cada mejora tiene checkbox para seguimiento. Los IDs `XXX-nn` referencian bugs del `informe-errores.md` cuando aplican.

---

## 1. Arquitectura y mantenibilidad

- [ ] **ARQ-01 · Dividir `ReaderViewModel` (3.779 l.)** 🔴 Alta — extraer a servicios inyectados: OCR/TTS guiado (~1.200 l.), Webtoon (~400 l.) y persistencia/ajustes (~300 l.). Facilita ARQ-02 y ARQ-03. Archivos: `ViewModels/ReaderViewModel.cs`.
- [ ] **ARQ-02 · Pipeline de render unificado por generaciones** 🔴 Alta (COM-01, COM-06) — reemplazar la telaraña de CTS por-feature + fire-and-forget: `GoToPage`/efectos/zoom publican una "solicitud" numerada en un canal único; un solo consumidor la procesa y publica. Archivos: `ReaderViewModel.cs`, `Controls/ComicCanvasControl.cs`.
- [ ] **ARQ-03 · RAII de referencias Skia** 🔴 Alta (COM-13) — `SharedBitmap.Acquire()` devolviendo struct scoped-ref que libera en `Dispose`, eliminando el contrato manual `TryAddRef/Release` en 6+ sitios. Archivos: `Models/SharedBitmap.cs`, `Services/PageCacheManager.cs`, `Controls/ComicCanvasControl.cs`, `Controls/WebtoonPageControl.cs`.
- [ ] **ARQ-04 · Dividir `ExplorerViewModel` (2.798 l.) y `SettingsViewModel` (1.585 l.)** 🟡 Media — extraer `SettingsPersistence` (mapeo propiedad↔repo) y `ExplorerCoverPipeline` (semáforos, caché, prioridad de viewport). Sin cambio funcional; prerequisite de RND-05 y DAT-02. Archivos: `ViewModels/ExplorerViewModel.cs`, `ViewModels/SettingsViewModel.cs`.
- [ ] **ARQ-05 · Unificar la resolución de rutas canónicas** 🔴 Alta (BIB-02, BIB-14) — `PathNormalizer` único (NFC/case) usado por LibraryRepository, LibraryBackupService y ThumbnailCacheRepository. Archivos: `Data/LibraryRepository.cs`, `Services/LibraryBackupService.cs`, `Data/ThumbnailCacheRepository.cs`.
- [ ] **ARQ-06 · Un helper compartido para "snapshot fuera de Task.Run" y "timeout por Run"** 🟡 Media — la lógica de reintentos/preprocesos ya está duplicada entre `WindowsOcrService` y `OnnxOcrService`. Archivos: `Services/Ocr/*`.
- [ ] **ARQ-07 · Tests de concurrencia para `PageCacheManager`** 🟡 Media — TryAdd colisionado, InvalidateProcessedCache vs lectura, Dispose vs precache: el conteo de refs es correcto hoy por diseño frágil. Archivos: `tests/`.

## 2. Rendimiento

- [ ] **RND-01 · Igualdad por valor en `ComicDrawOperation`** 🟢 Fácil (COM-09) — evita re-render completo (decode + filtros Skia) en cada frame. Archivo: `Controls/ComicCanvasControl.cs:1104`.
- [ ] **RND-02 · Caché LRU de bitmaps en el renderer EPUB** 🟡 Media (EKB-11) — hoy solo se cachea el tamaño de imagen; cada re-render re-decode el capítulo. Archivo: `Views/Helpers/EpubBlockRenderer.cs`.
- [ ] **RND-03 · PDF sin re-PNG ni serialización global** 🟡 Media (COM-11) — decodificar a SKBitmap directamente desde Pdfium con streams por página y caché de bytes crudos. Archivo: `Services/Sources/PdfComicSource.cs`.
- [ ] **RND-04 · Debounce de escrituras SQLite en Ajustes** 🟢 Fácil (BIB-06) — ~300 ms o volcado en cierre; elimina micro-tirones al arrastrar sliders. Archivo: `ViewModels/SettingsViewModel.cs`.
- [ ] **RND-05 · Pipeline de portadas del explorador por LRU** 🟡 Media (BIB-07) — prune por límite de filas con `Interlocked`, no por umbral de upserts. Archivos: `Data/ExplorerRepository.cs`, `ViewModels/ExplorerViewModel.cs`.
- [ ] **RND-06 · Chunking lineal de `CoverPickerRows`** 🟢 Fácil (BIB-12) — `List.Chunk` en vez de `Skip(i).Take(...)`. Archivo: `ViewModels/LibraryViewModel.cs:2408`.
- [ ] **RND-07 · Mover SQLite de hilo UI a background en operaciones de usuario** 🟡 Media (BIB-03) — envolver en `Task.Run` + fire-and-forget (patrón ya existente); carga perezosa en constructores. Archivos: `LibraryViewModel.cs`, `MainWindowViewModel.cs`, `ExplorerViewModel.cs`, `ShortcutService.cs`.
- [ ] **RND-08 · Precalentar inventario OCR en background al arrancar** 🟢 Fácil (IA-09). Archivos: `Services/Ocr/OnnxOcrService.cs`, arranque en `App.axaml.cs`.
- [ ] **RND-09 · Virtualización real del scroll EPUB** 🔴 Alta — sustituir placeholders + corrección de offset (que llama `UpdateLayout()` dentro de `ScrollChanged`) por virtualización estilo ItemsRepeater. Archivos: `Views/EpubReaderView.axaml.cs`, `ViewModels/EpubReaderViewModel.cs`.
- [ ] **RND-10 · Paginación EPUB incremental/async** 🔴 Alta — hoy cada cambio de fuente/margen repagina TODO el capítulo. Archivos: `Services/Epub/EpubHtmlParser.cs`, `EpubReaderViewModel.cs`, `EpubReaderView.axaml.cs`.
- [ ] **RND-11 · Detección de viñetas sobre copia reducida + caché de OCR por panel** 🟡 Media — detectar sobre copia ≤2048 px y cachear OCR por hash del rect+efectos. Archivos: `Services/ComicPanelDetectorService.cs`, `ReaderViewModel.cs`.
- [ ] **RND-12 · `LibraryView` con `UniformGridLayout`** 🟢 Fácil — elimina el measure doble y el código `ComputeColumnsPerRow`/`GetRealizedRowHeight`. Archivos: `Views/LibraryView.axaml(.cs)`.

## 3. Concurrencia y robustez

- [ ] **CON-01 · Cancelar `_renderCts` antes de la rama Webtoon** 🟢 Fácil (COM-01). Archivo: `ReaderViewModel.cs:1067`.
- [ ] **CON-02 · Serializar tareas de búsqueda EPUB / `ConcurrentDictionary`** 🟢 Fácil (EKB-02). Archivo: `EpubReaderViewModel.Search.cs`.
- [ ] **CON-03 · Aguardar tareas pendientes antes de `_book.Dispose()`** 🟢 Fácil (EKB-12). Archivo: `EpubReaderViewModel.cs`.
- [ ] **CON-04 · Paginación del TTS en hilo UI o métricas precomputadas** 🟡 Media (EKB-03). Archivos: `EpubReaderViewModel.Tts.cs`, `EpubReaderView.axaml.cs`.
- [ ] **CON-05 · Worker dedicado + cancelación cooperativa en OCR ONNX** 🟡 Media (IA-01, IA-05) — un worker por página, CTS con timer chequeado entre boxes; lease extendido hasta el fin de la tarea huérfana. Archivo: `Services/Ocr/OnnxOcrService.cs`.
- [ ] **CON-06 · Timeout/watchdog en `Encoder/Decoder.Run` de traducción** 🟡 Media (IA-04). Archivo: `Services/Translation/OnnxTranslationService.cs`.
- [ ] **CON-07 · Recalcular misses dentro del lock de publicación en `OnnxSessionPool`** 🟢 Fácil (IA-02). Archivo: `Services/Ocr/OnnxOcrService.cs`.
- [ ] **CON-08 · Reemplazar worker STA único de TTS por cola de comandos con replies async (TCS)** 🔴 Alta — elimina los bloqueos de UI de 3 s (`InvokeOnWorker`) y las races Dispose/worker (EPUB-04, EKB-15). Archivos: `Services/Epub/TtsService.cs`, `SherpaTtsService.cs`.
- [ ] **CON-09 · Drenar tareas in-flight del export PDF antes de propagar cancelación** 🟢 Fácil (IA-06). Archivos: `Services/PdfExportService.cs`, `BatchExportViewModel.cs`.

## 4. UX / Interacción

- [ ] **UX-01 · Pan horizontal con rueda cuando `contentW > Bounds.Width`** 🟢 Fácil (COM-03). Archivo: `Controls/ComicCanvasControl.cs:735-748`.
- [ ] **UX-02 · Precargar tamaños de página para emparejar spreads en modo Doble** 🟡 Media (COM-05). Archivos: `ReaderViewModel.cs`, `PageCacheManager.cs`.
- [ ] **UX-03 · Coherencia de atajos: KeyUp con modificadores + `ToggleSettings` en explorador** 🟢 Fácil (BIB-17, BIB-18) + test de oro del dispatcher de teclas. Archivos: `Views/MainWindow.axaml.cs`, `Services/ShortcutService.cs`.
- [ ] **UX-04 · Toast "datos recuperados de crash"** 🟢 Fácil (BIB-10) — manejar `UnhandledException` con `e.Handled=true` + toast para errores recuperables. Archivo: `App.axaml.cs`.
- [ ] **UX-05 · Flujo correcto de asociación de archivos en Windows 10/11** 🔴 Alta (BIB-04) — UserChoice (hash) o UI guiada al panel de Windows; hoy el checkbox miente en Win11. Archivos: `Services/FileAssociationService.cs`, `SettingsViewModel.cs`.
- [ ] **UX-06 · Selección explícita de modelo NLLB** 🟢 Fácil (IA-15). Archivo: `Services/Translation/TranslationModelDiscovery.cs`.
- [ ] **UX-07 · EPUB export: JPEG como formato por defecto** 🟢 Fácil — WebP no lo soportan Apple Books ni varios lectores fixed-layout. Archivos: `Services/EpubExportService.cs`, `ExportDialogViewModel.cs`.
- [ ] **UX-08 · Persistir opciones del batch entre aperturas** 🟢 Fácil — `KeepFolderStructure`/`DeleteOriginal` se resetean siempre. Archivo: `BatchExportViewModel.cs:151-152`.

## 5. Correctitud de datos y formatos

- [ ] **DAT-01 · Anclar marcadores EPUB de scroll a bloque+offset** 🟢 Fácil (EKB-09). Archivos: `EpubReaderViewModel.Annotations.cs`, `EbookAnnotationRepository.cs`.
- [ ] **DAT-02 · Transaccionalidad total de migraciones + `PRAGMA user_version`** 🟡 Media (BIB-13) — en vez de heurísticas `EnsureColumnExists`. Archivo: `Data/AppDatabase.cs`.
- [ ] **DAT-03 · Purgar caché de portadas respetando rutas efímeras / antigüedad** 🟢 Fácil (BIB-01). Archivos: `Data/ThumbnailCacheRepository.cs`, `App.axaml.cs`.
- [ ] **DAT-04 · `DELETE FROM SessionTabs` en import replace + tope de tamaño en `ReadBackup`** 🟢 Fácil (BIB-14, BIB-15). Archivo: `Services/LibraryBackupService.cs`.
- [ ] **DAT-05 · Hrefs duplicados en spine con lista + portada determinista + colapsar `..`** 🟢 Fácil (EKB-05, EKB-14, EKB-20). Archivo: `Services/Epub/EpubBook.cs`.
- [ ] **DAT-06 · Decodificador de texto único compartido EPUB/TXT** 🟢 Fácil (EKB-13); provider registrado en startup. Archivos: `EpubBook.cs`, `TextBookParser.cs`.
- [ ] **DAT-07 · FB2: decodificación lazy de binarios + tope agregado** 🟡 Media (EKB-08). Archivo: `Services/Epub/Fb2Parser.cs`.
- [ ] **DAT-08 · Tope de tamaño y streaming en MarkdownBookParser** 🟢 Fácil (EKB-07). Archivo: `Services/Epub/MarkdownBookParser.cs`.
- [ ] **DAT-09 · Límite de bytes en `FolderComicSource`** 🟢 Fácil (COM-02). Archivo: `Services/Sources/FolderComicSource.cs`.
- [ ] **DAT-10 · CSS: preservar `!important` + font-size real para em/rem** 🟡 Media (EKB-06). Archivo: `Services/Epub/EpubCssParser.cs`.
- [ ] **DAT-11 · Anclaje de anotaciones por "TextQuoteAnchor" (texto+offsets normalizados)** 🔴 Alta — robustece highlights ante repaginación/re-parseo en vez de índices de bloque crudos. Archivos: `EbookAnnotationRepository.cs`, `EpubReaderViewModel.Annotations.cs`, `EpubBlockRenderer.cs`.
- [ ] **DAT-12 · Escritura async (WAL + background writer) para anotaciones y progreso** 🟡 Media. Archivos: `EbookAnnotationRepository.cs`, `LibraryRepository.cs`.

## 6. OCR / Traducción / TTS

- [ ] **IAA-01 · NFKC en `SentencePieceUnigramTokenizer.Normalize`** 🟢 Fácil (IA-08). Archivo: `Services/Translation/SentencePieceUnigramTokenizer.cs`.
- [ ] **IAA-02 · CsWinRT (o test golden-vtables) para Windows.Media.Ocr** 🟡 Media (IA-07). Archivos: `Services/Ocr/WindowsOcrService.cs`, tests.
- [ ] **IAA-03 · Catch por box en OCR (no tumbar la página entera)** 🟢 Fácil (IA-10). Archivo: `Services/Ocr/OnnxOcrService.cs`.
- [ ] **IAA-04 · Mover `using snapshot` fuera del lambda en `WindowsOcrService`** 🟢 Fácil (IA-03).
- [ ] **IAA-05 · LRU correcto en caché de traducción + verificar shas `en-it`/`it-en`** 🟢 Fácil (IA-16, IA-18). Archivos: `OnnxTranslationService.cs`, `TranslationModelCatalog.cs`.
- [ ] **IAA-06 · TTS: `Stop` bajo `_sync` y pausa con timeout en Sherpa** 🟢 Fácil (EKB-16). Archivos: `SherpaTtsService.cs`.
- [ ] **IAA-07 · Motor CSS completo (combinadores, herencia, `@media`, cascade con important)** 🔴 Alta — hoy es un subconjunto tag/id/class. Archivo: `Services/Epub/EpubCssParser.cs`.
- [ ] **IAA-08 · Fix metadatos MP3 y orden de cancelación en export audio** 🟢 Fácil (EKB-18). Archivo: `Services/Epub/AudioExportService.cs`.

## 7. i18n / Higiene

- [ ] **I18N-01 · Clave correcta en botón de preset de efectos** 🟢 Fácil (IA-17). Archivo: `Views/ComicEffectsPanel.axaml:243`.
- [ ] **I18N-02 · Capturar índice local en lambda de progreso de descarga Piper** 🟢 Fácil (BIB-16). Archivo: `Services/PluginDownloadService.cs:317`.
- [ ] **I18N-03 · Limpiar ~170 claves muertas de los 6 JSON (o generarlas desde `ShortcutService.Definitions` en CI)** 🟢 Fácil — revisar primero las `sc.*` consumidas dinámicamente. Archivos: `Assets/Locales/*.json`.
- [ ] **I18N-04 · Loguear excepciones del precache** 🟢 Fácil (COM-08). Archivo: `Services/PageCacheManager.cs:280`.

---

## Roadmap sugerido

| Fase | Contenido |
|---|---|
| **1 — Quick wins (1-2 días)** | CON-01/02/03/07/09, UX-01/06/07/08, DAT-03/04/05/06/08/09, IAA-01/03/04/05/06/08, I18N-01/02/04, RND-01/04/06/08 |
| **2 — Concurrencia y datos (1 semana)** | CON-04/05/06, DAT-01/02/07/10, RND-02/03/05/07, UX-02/03/04, ARQ-07 |
| **3 — Rediseños (2-4 semanas)** | ARQ-01/02/03/05, CON-08, RND-09/10/11, UX-05, DAT-11/12, IAA-02/07, ARQ-04/06 |
