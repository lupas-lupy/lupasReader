# Informe de Mejoras — LupasReader (`src/LupasReader`)

- **Fecha de auditoría:** 2026-12-29
- **Alcance:** 100 % de `src/LupasReader` (arquitectura, patrones, rendimiento, memoria, robustez, seguridad, UX, dependencias, build y testing).
- **Relación:** Este documento recoge **propuestas de mejora y deuda técnica** (sin repetir los errores listados en [BUGS.MD](BUGS.MD)).

---

## Resumen de Mejoras por Categoría × Prioridad

| Categoría | Alta | Media | Baja | Total |
| :--- | :---: | :---: | :---: | :---: |
| 1. Arquitectura y Patrones de Diseño | 5 | 2 | 1 | **8** |
| 2. Rendimiento y Gestión de Memoria | 6 | 4 | 0 | **10** |
| 3. Robustez, Concurrencia y Seguridad | 4 | 4 | 0 | **8** |
| 4. Mejoras Funcionales y Experiencia de Usuario (UX) | 0 | 4 | 2 | **6** |
| 5. Calidad de Código, Dependencias, Build y Testing | 1 | 2 | 1 | **4** |
| **TOTAL** | **16** | **16** | **4** | **36** |

---

## 1. Arquitectura y Patrones de Diseño

### MEJ-ARQ-01 · Descomponer los *God ViewModels* de la aplicación
- **Prioridad:** Alta | **Esfuerzo:** Alto
- **Archivos:** `ViewModels/ReaderViewModel.cs` (4 259 LOC), `ViewModels/ExplorerViewModel.cs` (3 141 LOC), `ViewModels/LibraryViewModel.cs` (2 559 LOC), `ViewModels/MainWindowViewModel.cs` (1 936 LOC), `ViewModels/SettingsViewModel.cs` (1 797 LOC)
- **Situación actual:** Cinco ViewModels concentran más de 13 600 líneas de código (el ~23 % de todo C#) mezclando presentación, I/O de disco, SQLite, concurrencia, `FileSystemWatcher`, pipelines de imagen/IA y máquinas de estado de modales.
- **Propuesta concreta:** Extraer colaboradores cohesivos e inyectables:
  - Desde `ReaderViewModel`: `ComicSpreadCalculator`, `ComicOcrTranslationViewModel`, `GuidedViewViewModel`, `ComicSidePanelViewModel`, `WebtoonSessionViewModel`.
  - Desde `ExplorerViewModel`: `ExplorerNavigationController`, `ExplorerDirectoryWatcher`, `ExplorerCoverPipeline`, `ExplorerLibraryImportService`, `ExplorerSelectionController`.
  - Desde `LibraryViewModel`: `LibraryCollectionTree` (inmutable), `LibraryQueryEngine`, `LibraryDialogsViewModel`, `LibrarySelectionController`, `LibraryDragDropCoordinator`.
  - Desde `MainWindowViewModel`: `SessionPersistenceCoordinator`, `DocumentTabCoordinator`, `LibraryBackupCoordinator`.
  - Desde `SettingsViewModel`: sub-ViewModels por sección (`Appearance`, `Comic`, `Ebook`, `Explorer`, `SystemDb`, `Plugins`).
- **Beneficio esperado:** Reduce drásticamente regresiones por acoplamiento, habilita pruebas unitarias aisladas sin Dispatcher y acota el radio de cambio de cada característica.

### MEJ-ARQ-02 · Descomponer el *code-behind* pesado y extraer `UserControl`s
- **Prioridad:** Alta | **Esfuerzo:** Medio
- **Archivos:** `Views/EpubReaderView.axaml.cs` (2 597 LOC), `Views/ReaderView.axaml.cs` (1 850 LOC), `Views/MainWindow.axaml.cs` (1 604 LOC), `Views/LibraryView.axaml.cs` (1 289 LOC), `Views/ExplorerView.axaml.cs` (1 021 LOC)
- **Situación actual:** Los code-behind suman 8 361 LOC con lógica de enrutamiento de teclado, drag & drop, virtualización, menús contextuales y gestión manual de paneles flotantes.
- **Propuesta concreta:**
  - `EpubReaderView`: extraer `CrossBlockSelectionCoordinator`, `ScrollChunkViewportController`, `EpubTextContextMenuController`.
  - `ReaderView`: extraer `WebtoonScrollController`, `OcrCaptureController` y los `UserControl`s `OcrResultDialogView`, `GuidedOptionsOverlay`, `GuidedPanelTextOverlay`, `ComicMetadataModal`, `ReaderSidePanel`.
  - `MainWindow`: extraer `ShellKeyboardRouter` + pila declarativa de modales como fuente única de verdad para z-order, foco inicial, `Tab` y `Escape`.
  - `LibraryView` / `ExplorerView`: extraer `LibraryDragDropController`, `LibraryContextMenuBuilder` y `ExplorerContextMenuBuilder`.
- **Beneficio esperado:** Elimina divergencias entre el árbol visual y el manejo de eventos (como `BUG-SHL-03`, `BUG-SHL-04` y `BUG-SHL-21`).

### MEJ-ARQ-03 · Desacoplar `LibraryView` de `MainWindowViewModel`
- **Prioridad:** Alta | **Esfuerzo:** Medio
- **Archivos:** `Views/LibraryView.axaml`, `Views/LibraryView.axaml.cs`
- **Situación actual:** `LibraryView.axaml` declara `x:DataType="vm:MainWindowViewModel"` y usa bindings frágiles `$parent[UserControl].((vm:MainWindowViewModel)DataContext).Library...`, mientras `ExplorerView` sí enlaza directamente a `ExplorerViewModel`.
- **Propuesta concreta:** Cambiar el `DataContext` de `LibraryView` a `LibraryViewModel` y exponer comandos de cabecera (`OpenFileDialog`, `OpenExplorerTab`) por delegación o eventos.
- **Beneficio esperado:** Simplifica los bindings compilados de Avalonia, reduce acoplamiento y permite instanciar/testear `LibraryView` de forma independiente.

### MEJ-ARQ-04 · Añadir metadatos de origen inmutables (`SourceBlockIndex`, `SourceCharOffset`) en `EpubContentBlock`
- **Prioridad:** Alta | **Esfuerzo:** Medio
- **Archivos:** `Services/Epub/EpubHtmlParser.cs`, `Views/Helpers/EpubBlockRenderer.cs`, `ViewModels/EpubReaderViewModel.Annotations.cs`, `ViewModels/EpubReaderViewModel.Search.cs`
- **Situación actual:** Cuando `PaginateBlocks` divide un párrafo en clones `head`/`tail`, se pierde el vínculo con el bloque original; el resto del motor recurre a `ReferenceEquals` y búsquedas `Contains` O(N).
- **Propuesta concreta:** Propagar `int SourceBlockIndex = -1` e `int SourceCharOffset = 0` en `EpubContentBlock` al dividir bloques.
- **Beneficio esperado:** Mapeo exacto 1:1 entre Scroll y Paginado para búsqueda, resaltados, anotaciones y tracking TTS (resuelve estructuralmente `BUG-EPUB-19`).

### MEJ-ARQ-05 · Separar `ComicImageEffects` de `ComicReaderPreferences` y crear `ComicSpreadCalculator` puro
- **Prioridad:** Alta | **Esfuerzo:** Medio
- **Archivos:** `Models/SettingsAndLibraryModels.cs`, `ViewModels/ComicEffectsViewModel.cs`, `ViewModels/ReaderViewModel.cs`
- **Situación actual:** `ComicImageSettings` mezcla filtros visuales editables en el panel de efectos con preferencias estructurales por cómic (`ViewMode`, `Rotation`, `PageRotations`, `ThumbColumns`, `WebtoonZoom`, delays guiados). La lógica de spreads vive repartida entre `RenderCurrentPageAsync`, `NextPage` y `PrevPage`.
- **Propuesta concreta:** Dividir en `ComicImageEffects` y `ComicReaderPreferences`, y encapsular el cálculo `(LeftIndex, RightIndex, NextIndex, PrevIndex)` en un `ComicSpreadCalculator` puro sin estado mutable.
- **Beneficio esperado:** Erradica de raíz la pérdida de rotación/modo por efectos (`BUG-COM-02`), la duplicación de última página RTL (`BUG-COM-03`) y los saltos asíncronos (`BUG-COM-10`).

### MEJ-ARQ-06 · Consolidar duplicación entre fuentes de cómic, exportadores, ref-counting ONNX y descargas de plugins
- **Prioridad:** Media | **Esfuerzo:** Medio
- **Archivos:** `Services/Sources/{Zip,Pdf,SharpCompress}ComicSource.cs`, `Services/{Cbz,Epub,Pdf}ExportService.cs`, `Services/ComicInfoParser.cs`, `Services/Ocr/OnnxOcrService.cs`, `Services/Epub/SherpaTtsService.cs`, `ViewModels/SettingsViewModel.cs`
- **Situación actual:** Se repite el patrón `TryFinalizeDispose` en 3 fuentes, el patrón `tmpPath` + `File.Move` + filtrado `__MACOSX` en 3 exportadores, `RefCountedSession<T>` vs `SherpaRefCountedModel<T>`, y 5 métodos casi idénticos de descarga de plugins en `SettingsViewModel`.
- **Propuesta concreta:**
  - Unificar `TryFinalizeDispose` en una clase base o implementar `IAsyncDisposable`.
  - Integrar `LanguageIso` y `RightToLeft` en `ComicInfoParser.Parse` (evita doble parseo XML en `EpubExportService`) y extraer helper común de exportación.
  - Extraer `RefCountedResource<T>` / `ResourceLease<T>` compartido con `Dispose` idempotente (`Interlocked.Exchange`).
  - Extraer `RunPluginDownloadAsync(...)` en `SettingsViewModel` garantizando `await RefreshPluginsInfoAsync()` + `PluginsChanged`.
- **Beneficio esperado:** Menos código duplicado y aplicación uniforme de correcciones de concurrencia y seguridad.

### MEJ-ARQ-07 · Unificar 6 diálogos de confirmación inline en un único `ConfirmDialogOverlay`
- **Prioridad:** Media | **Esfuerzo:** Bajo
- **Archivos:** `Views/MainWindow.axaml`, `Views/MainWindow.axaml.cs`
- **Situación actual:** Existen 6 bloques casi idénticos en `MainWindow.axaml` (L136-199, L337-413) y 6 bloques repetidos de navegación `Tab`/`Left`/`Right`/`Enter`/`Space`/`Escape` en `MainWindow.axaml.cs` (L806-935, L1057-1075).
- **Propuesta concreta:** Consolidarlos en un único control `ConfirmDialogOverlay` parametrizado por título, mensaje, etiquetas y callbacks.
- **Beneficio esperado:** Comportamiento consistente de teclado y foco en todos los diálogos de confirmación.

### MEJ-ARQ-08 · Descomponer `AppSettings` (132 propiedades) y añadir `SettingsRepository.SetMany`
- **Prioridad:** Baja | **Esfuerzo:** Medio
- **Archivos:** `Models/SettingsAndLibraryModels.cs`, `Data/SettingsRepository.cs`
- **Situación actual:** `AppSettings` concentra 132 propiedades planas (incluidas ~34 duplicadas frente a `EbookReaderSettings` y `ComicImageSettings`) sincronizadas manualmente en 3 sitios (`AppSettings`, `Load()`, `SaveAll()`). Callers como `EpubReaderViewModel.Options.cs` ejecutan 4 `_settingsRepo.Set(...)` seguidos (4 transacciones).
- **Propuesta concreta:** Agrupar por subsecciones o descriptor declarativo de claves, añadir `SetMany(...)` en una sola transacción y hacer que `Set(key, null)` elimine la clave igual que `SaveAll()`.
- **Beneficio esperado:** Reduce riesgo de olvidar persistir nuevas opciones y elimina transacciones redundantes.

---

## 2. Rendimiento y Gestión de Memoria

### MEJ-PERF-01 · Tablas satélite SQLite para BLOBs de portadas, `PRAGMA synchronous = NORMAL`, índices y CTE recursivo
- **Prioridad:** Alta | **Esfuerzo:** Medio
- **Archivos:** `Data/AppDatabase.cs`, `Data/LibraryRepository.cs`, `Data/ShortcutRepository.cs`
- **Situación actual:** En SQLite, `CoverBlob` y `CustomCoverBlob` están declaradas **antes** de metadatos consultados en `GetAll()`/`GetAllCollections()`, obligando a recorrer páginas de overflow JPEG incluso en `SELECT` "ligeros". `GetSubtreeIds` usa un BFS iterativo N+1. En Windows faltan índices `COLLATE NOCASE` en `ExplorerCovers.FolderPath` y existen índices `BINARY` duplicados sin uso.
- **Propuesta concreta:**
  1. Separar portadas a `LibraryCovers` / `LibraryCollectionCovers` (o mover las columnas BLOB al final).
  2. Activar `PRAGMA synchronous = NORMAL;` en `CreateConnection()` (seguro en WAL mode y mucho más rápido).
  3. Añadir `IX_ExplorerCovers_Folder_NoCase` en Windows y retirar los 3 índices `BINARY` duplicados.
  4. Sustituir el BFS de `GetSubtreeIds` por un CTE recursivo `WITH RECURSIVE subtree(...)` y reutilizar `SqliteCommand` + parámetros fuera de bucles `foreach` en métodos batch.
- **Beneficio esperado:** Listados de biblioteca y eliminaciones de caché órdenes de magnitud más rápidos en colecciones grandes.

### MEJ-PERF-02 · Cachear `SKImage` por `SharedBitmap` y memoizar `SKColorFilter`/`SKImageFilter` en visor
- **Prioridad:** Alta | **Esfuerzo:** Medio
- **Archivos:** `Controls/ComicCanvasControl.cs:1142-1235`, `Controls/WebtoonPageControl.cs:154-186`
- **Situación actual:** `DrawBitmapWithSampling` llama `SKImage.FromPixels(pixmap)` en cada `Render` (copia completa del buffer de píxeles 60 veces/segundo durante pan, lupa, animación guiada o scroll Webtoon). Los filtros Skia y la matriz de convolución 3×3 también se reconstruyen en cada frame.
- **Propuesta concreta:** Cachear un `SKImage` inmutable en `SharedBitmap` (liberado al llegar `refCount` a 0) y memoizar el `FilteredPaint` por tupla de efectos / `EffectsRevision`.
- **Beneficio esperado:** Fluidez real a 60 FPS en páginas 4K y menor presión sobre GC/memoria nativa.

### MEJ-PERF-03 · Ventana virtual real en `EpubReaderView`, `TrySplitTableToFit` incremental y pinceles inmutables
- **Prioridad:** Alta | **Esfuerzo:** Medio
- **Archivos:** `Views/EpubReaderView.axaml.cs`, `Views/Helpers/EpubBlockRenderer.cs`, `Services/Epub/EpubHtmlParser.cs:370-377`
- **Situación actual:** En modo Scroll, se miden todos los chunks eagerly al abrir el capítulo y se recrean controles/layouts al desplazar; `TrySplitTableToFit` re-mide `existingBlocks` en cada iteración binaria; `EpubBlockRenderer` instancia `new SolidColorBrush(...)` por cada bloque/celda.
- **Propuesta concreta:** Estimar alturas iniciales con `EstimateBlockHeight`, desmaterializar chunks fuera de `viewport ± 2*buffer` liberando sus `Bitmap`s/`TextLayout`s, usar medición incremental en `TrySplitTableToFit` y cachear `ImmutableSolidColorBrush`.
- **Beneficio esperado:** Apertura instantánea y RAM acotada incluso en capítulos enormes con imágenes.

### MEJ-PERF-04 · Presupuesto máximo en bytes y deduplicación de cargas en vuelo en `PageCacheManager`
- **Prioridad:** Alta | **Esfuerzo:** Medio
- **Archivos:** `Services/PageCacheManager.cs:16-20, 66-206, 255-261`
- **Situación actual:** `StartPrecache` permite hasta `ahead = 200` (+5 atrás +10 margen = hasta 430 `SKBitmap` raw+procesados) sin límite en bytes. Los 2 permisos de `_loadGate` pueden decodificar simultáneamente la misma página (UI + precache).
- **Propuesta concreta:** Añadir un techo en bytes (p. ej. 512 MB–1 GB adaptativo) con expulsión LRU/por distancia al `currentIndex`, y un mapa de tareas en vuelo por `(index, autoLevels, autoCrop)`.
- **Beneficio esperado:** Previene OOM en cómics 4K/Webtoon y evita trabajo duplicado de CPU.

### MEJ-PERF-05 · Eliminar I/O y SQLite síncronos en el hilo UI
- **Prioridad:** Alta | **Esfuerzo:** Medio
- **Archivos:** `ViewModels/ExplorerViewModel.cs`, `ViewModels/LibraryViewModel.cs`, `Services/Epub/TtsService.cs`, `Views/ReaderView.axaml.cs:1730-1778`, `ViewModels/HelpDialogViewModel.cs`, `ViewModels/SettingsViewModel.cs`
- **Situación actual:** `ExplorerViewModel` llama `RefreshDrives()` síncrono en constructor (`DriveInfo.IsReady` cuelga con unidades de red desconectadas) y `Directory.Exists` en hilo UI; `LibraryViewModel` ejecuta varias mutaciones SQLite y `GetAllTags()` en UI; `CompositeTtsService.Speak()` enumera salidas COM (hasta 3 s) y OpenAL en el hilo llamador; `ReaderView.ExportCurrentPageAsync` codifica PNG/WebP 4K en UI; `HelpDialogViewModel.Open()` llama `GetDatabaseSizeMb()` en UI.
- **Propuesta concreta:** Mover toda consulta a disco/SQLite/COM/codificación a `Task.Run`, cachear dispositivos de audio con TTL, usar escritor debounced para `On*ScaleIndexChanged` y `ExportDialog` sliders (`TickFrequency="1"`), y en `WindowsTtsService.GetVoices()` leer del Registro antes de instanciar COM `SpObjectToken`.
- **Beneficio esperado:** Interfaz siempre reactiva incluso con NAS lentos o bibliotecas grandes.

### MEJ-PERF-06 · Optimizar `PdfExportService` usando `ReadOnlySpan<byte>` y `ZLibStream` nativo
- **Prioridad:** Alta | **Esfuerzo:** Bajo
- **Archivos:** `Services/PdfExportService.cs:97-99, 206-285`; `Services/EpubExportService.cs:112-126`
- **Situación actual:** `Marshal.Copy` duplica ~96 MB por página 4K×6K, el buffer RGB añade ~72 MB, `DeflateZlib` implementa zlib/Adler32 manualmente y luego se re-invoca `SKBitmap.DecodeBounds` sobre el resultado recién codificado.
- **Propuesta concreta:** Leer `bgra.GetPixelSpan()`, comprimir filas RGB en streaming con `System.IO.Compression.ZLibStream` (nativo en `.NET 10`) y devolver `(byte[] Bytes, int Width, int Height)` desde `ProcessForExport`.
- **Beneficio esperado:** Reducción drástica de asignaciones LOH y mayor velocidad al exportar PDFs/EPUBs.

### MEJ-PERF-07 · Caché LRU de 2 modelos `OpusMt` en traducción puente
- **Prioridad:** Media | **Esfuerzo:** Medio
- **Archivos:** `Services/Translation/OnnxTranslationService.cs:145-189, 233, 301-312`
- **Situación actual:** Retiene máximo 1 modelo cargado, provocando descarga y recarga completa de 2 sesiones ONNX desde disco en cada párrafo/bocadillo en modo puente (p. ej. FR→EN→ES).
- **Propuesta concreta:** Permitir hasta 2 modelos en caché cuando ambos sean `OpusMt` (~180 MB Int8), manteniendo límite 1 para modelos `NLLB`.
- **Beneficio esperado:** Elimina segundos de latencia repetitiva por párrafo en traducciones puente.

### MEJ-PERF-08 · Reducir asignaciones LOH/GC e I/O en OCR, detección de viñetas y StarDict
- **Prioridad:** Media | **Esfuerzo:** Bajo
- **Archivos:** `Services/Ocr/OnnxOcrService.cs:568, 859`, `Services/Ocr/OcrTextPostProcessor.cs:190, 225, 243`, `Services/ComicPanelDetectorService.cs:320-385, 472-526`, `Services/Epub/StarDictService.cs:214, 289-321, 405-457`
- **Propuesta concreta:** Leer `DenseTensor<float>.Buffer.Span` en lugar de `ToArray()` en `OnnxOcrService`; unificar los 3 `bool[]` de `ExtractCleanBubbleBitmap` en un `byte[]` con bitflags desde `ArrayPool<byte>.Shared`; reutilizar buffers vía `ArrayPool<T>` en `ComicPanelDetectorService` (~16 MB por detección); añadir fast-path fuera de lock, `RandomAccess.Read` y caché de 1–2 chunks dictzip en `StarDictService`.
- **Beneficio esperado:** Menos pausas de GC y consultas de diccionario más veloces.

### MEJ-PERF-09 · Evitar doble codificación PNG en `ExplorerCoverService` y streaming JSON / batching en `LibraryBackupService` y `LogService`
- **Prioridad:** Media | **Esfuerzo:** Bajo
- **Archivos:** `Services/ExplorerCoverService.cs:102-141`, `Services/LibraryBackupService.cs:116-137, 301-320`, `Services/LogService.cs:149-188`
- **Situación actual:** `ExplorerCoverService` decodifica un PDF a PNG y lo re-decodifica para hacer thumbnail JPEG `540×720` (y no normaliza portadas EPUB). `LibraryBackupService` carga todo el JSON en RAM (`File.ReadAllText`) con nombre `.tmp` fijo y doble parseo. `LogService` abre/cierra el archivo por cada línea individual.
- **Propuesta concreta:** Usar `DecodePageAsync(0, ct)` directo en `ExplorerCoverService` (y evitar escanear archivos sólidos completos solo por la portada); usar `FileStream` + `JsonSerializer.Serialize`/`Deserialize` en streaming con `.tmp` basado en GUID y `Flush(true)`; agrupar líneas consecutivas disponibles en `LogService` con `StringBuilder` (y `Trace.TraceWarning` ante errores de disco).
- **Beneficio esperado:** Menor pico de RAM en backups grandes, extracción de portadas PDF más rápida y menor desgaste de E/S en logs.

### MEJ-PERF-10 · Reutilizar tarjetas en `LibraryViewModel`, filtrar doble notificación de `LocalizationService` y carga perezosa de Plugins
- **Prioridad:** Media | **Esfuerzo:** Bajo
- **Archivos:** `ViewModels/LibraryViewModel.cs:985-1155, 2398`, `ViewModels/SettingsViewModel.cs:342, 471, 528`, `ViewModels/HelpDialogViewModel.cs:125`, `ViewModels/TabViewModel.cs:68`, `ViewModels/MainWindowViewModel.cs:1929`, `Controls/ColorSwatchButton.cs:109-116`
- **Situación actual:** Mutaciones menores en Biblioteca destruyen y re-decodifican todas las portadas; `CoverPickerItems.Skip(i).Take(...)` es O(n²); `LibraryCollectionCardViewModel.LoadCustomCoverAsync` no usa `LibraryCoverDecodeGate`; cambiar idioma dispara dos `PropertyChanged` (`"Item[]"` y `"CurrentLanguage"`) reconstruyendo listas dos veces; abrir Ajustes escanea todos los plugins en disco aunque se abra en Apariencia; `ColorSwatchButton` instancia un `SolidColorBrush` por cambio.
- **Propuesta concreta:** Reutilizar/cachear `Bitmap`s en `LibraryViewModel`, corregir el bucle O(n²), filtrar por `e.PropertyName == "Item[]"`, diferir `RefreshPluginsInfo()` hasta seleccionar la pestaña Plugins y mutar un único `SolidColorBrush` en `ColorSwatchButton`.
- **Beneficio esperado:** Menos parpadeo en Biblioteca y apertura más ágil de Ajustes.

---

## 3. Robustez, Concurrencia y Seguridad

### MEJ-ROB-01 · Activar `PRAGMA foreign_keys = ON` y declarar claves foráneas en el esquema SQLite
- **Prioridad:** Alta | **Esfuerzo:** Alto
- **Archivos:** `Data/AppDatabase.cs:78-86, 125-225`, `Data/LibraryRepository.cs`
- **Situación actual:** Toda la integridad referencial depende de código C# manual (origen de `BUG-DAT-05`, `BUG-DAT-09` y `BUG-DAT-10`).
- **Propuesta concreta:** Declarar `REFERENCES LibraryCollections(Id)` y `REFERENCES LibraryTags(Id) ON DELETE CASCADE` (en migración controlada) y activar `PRAGMA foreign_keys = ON;` en `CreateConnection()`.
- **Beneficio esperado:** Garantías estructurales a nivel de motor frente a huérfanos y ciclos.

### MEJ-ROB-02 · Validar permisos de escritura en `GetPreferred*Folder()` (carpetas portables vs `%AppData%`)
- **Prioridad:** Alta | **Esfuerzo:** Bajo
- **Archivos:** `Services/Ocr/OcrModelDiscovery.cs:42-52`, `Services/Translation/TranslationModelDiscovery.cs:41-51`, `Services/Epub/PiperVoiceDiscovery.cs:37-47`, `Services/Epub/StarDictService.cs:636-646`
- **Situación actual:** Si existe `<exe>\ocr`, `\translations`, `\voices` o `\dictionaries`, se devuelve sin comprobar permisos de escritura. En `C:\Program Files`, las descargas fallan con `UnauthorizedAccessException`.
- **Propuesta concreta:** Centralizar en un helper que compruebe escritura real y caiga a `%AppData%\LupasReader\...` si el directorio del ejecutable es de solo lectura.
- **Beneficio esperado:** Descargas fiables en instalaciones tradicionales bajo `Program Files`.

### MEJ-ROB-03 · Endurecer parsers eBook: límite agregado en `Fb2Parser`, HTML5 robusto y detección de encoding
- **Prioridad:** Alta | **Esfuerzo:** Medio
- **Archivos:** `Services/Epub/Fb2Parser.cs`, `Services/Epub/EpubHtmlParser.cs`, `Services/Epub/EpubBook.cs`, `Services/Epub/MarkdownBookParser.cs`
- **Situación actual:** `Fb2Parser` aplica `MaxBinaryBytes = 64 MB` por elemento individual (múltiples `<binary>` permiten bombas de memoria). En `EpubHtmlParser.SanitizeHtmlToXml`, un solo `&` sin escapar o atributo booleano puede degradar todo un capítulo a texto plano. `DecodeTextBytes` no comprueba BOM UTF-32 antes de UTF-16 ni lee `<meta charset>`/`@charset`.
- **Propuesta concreta:** Añadir `MaxTotalBinaryBytes = 256 MB` en `Fb2Parser`; mejorar sanitización (o evaluar AngleSharp); comprobar BOM UTF-32 y `<meta charset>`/`@charset`.
- **Beneficio esperado:** Mayor resistencia ante archivos maliciosos y mejor fidelidad con EPUBs del mundo real.

### MEJ-ROB-04 · Endurecer manejo de excepciones en `async void` y mutaciones SQLite de `LibraryViewModel`
- **Prioridad:** Alta | **Esfuerzo:** Bajo
- **Archivos:** `Views/ExplorerView.axaml.cs:569` (`RunExplorerAsync`), `Views/LibraryView.axaml.cs:145-202`, `ViewModels/LibraryViewModel.cs:1996-2040, 2333-2365, 2412-2540`
- **Situación actual:** `RunExplorerAsync` traga excepciones con `catch { }` vacío. Varias mutaciones de `LibraryViewModel` invocan `_libraryRepo` sin `try/catch` ni toast, y `ConfirmCollectionName` ignora el booleano de `MoveCollection`.
- **Propuesta concreta:** Loguear y notificar errores en `RunExplorerAsync` (con guarda de reentrancia); envolver escrituras de `LibraryViewModel` con manejo de error consistente y comprobar el retorno de `MoveCollection`.
- **Beneficio esperado:** Desaparecen fallos silenciosos y cierres inesperados ante errores de BD o disco.

### MEJ-ROB-05 · Endurecer `SharedBitmap` con `Lease : IDisposable` y aserciones de doble liberación
- **Prioridad:** Media | **Esfuerzo:** Bajo
- **Archivos:** `Models/SharedBitmap.cs`
- **Situación actual:** La propiedad `Bitmap` permite lecturas sin poseer refcount (ventana TOCTOU) y `Release()` silencia un underflow (`if (current <= 0) return;`).
- **Propuesta concreta:** Exponer `readonly struct Lease : IDisposable` vía `TryAcquireLease(out Lease)` y añadir `Debug.Assert(current > 0)` en `Release()`.
- **Beneficio esperado:** Detecta fugas y *use-after-free* tempranamente en desarrollo y tests.

### MEJ-ROB-06 · Snapshots inmutables de ajustes/filtros, validación `Enum.IsDefined` y valores explícitos en `Enums.cs`
- **Prioridad:** Media | **Esfuerzo:** Bajo
- **Archivos:** `ViewModels/ReaderViewModel.cs:2380-2427, 4069-4094`, `Data/SettingsRepository.cs:33-81`, `Data/ShortcutRepository.cs:29`, `Models/Enums.cs`, `ViewModels/AudioExportDialogViewModel.cs:407-418, 530-544`
- **Situación actual:** `SaveOcrSettings` pasa `_settings` mutable a `Task.Run`; `GetCurrentPageBitmapForActionAsync` lee filtros tras entrar en `Task.Run` (y no aplica `AutoLevels`/`AutoCrop` en fallback); `Enum.TryParse` acepta enteros arbitrarios fuera de rango; varios enums serializados como entero en JSON no declaran valores numéricos explícitos; `CancelOrClose` en `AudioExportDialogViewModel` no protege `ObjectDisposedException`.
- **Propuesta concreta:** Clonar snapshot antes de `Task.Run`, validar `Enum.IsDefined`, asignar valores `= 0, = 1, ...` en `Enums.cs` y proteger `Cancel()`/`_book.Chapters.Count == 0`.
- **Beneficio esperado:** Elimina carreras sutiles y corrupción silenciosa si se reordenan enums.

### MEJ-ROB-07 · Detección temprana de exportación in-place, retiro de `RunFfmpeg(string)` legacy y sanitización de `ExportFileSuffix`
- **Prioridad:** Media | **Esfuerzo:** Bajo
- **Archivos:** `Services/{Cbz,Epub,Pdf}ExportService.cs`, `Services/Epub/AudioExportService.cs:325, 419, 895-910`, `ViewModels/SettingsViewModel.cs:1022`, `ViewModels/BatchExportViewModel.cs:535`
- **Situación actual:** En Windows, exportar sobre el mismo archivo abierto falla solo al final (`File.Move`). `AudioExportService` mantiene una sobrecarga `RunFfmpeg(string)` basada en `Arguments` crudo. `ExportFileSuffix` no se valida en `SettingsViewModel`. `BatchExportViewModel` calcula `samePath` ignorando case-sensitivity por SO.
- **Propuesta concreta:** Rechazar temprano `OutputPath == source.FilePath`, migrar tests y eliminar `RunFfmpeg(string)`, validar `ExportFileSuffix` contra `Path.GetInvalidFileNameChars()`, usar `pathCmp` por SO en `samePath` y prohibir `IsWholeBook == false && !MergeIntoSingleFile` con múltiples capítulos.
- **Beneficio esperado:** Menor superficie de error/inyección y feedback inmediato al usuario.

### MEJ-ROB-08 · Declarar `longPathAware`, `dpiAwareness` y `trustInfo` en `app.manifest` y validar DPI multi-monitor
- **Prioridad:** Media | **Esfuerzo:** Bajo
- **Archivos:** `app.manifest`, `Views/MainWindow.axaml.cs:54-60`, `ViewModels/MainWindowViewModel.cs:1694, 1703`
- **Situación actual:** `app.manifest` no habilita rutas >260 caracteres ni `PerMonitorV2`. `MainWindow` compara tamaño lógico contra pantallas físicas en `IsPositionOnAnyScreen`. `ShowAlert`/`ShowToast` no revalidan `_disposed` dentro del `Post`.
- **Propuesta concreta:** Añadir `<longPathAware>true</longPathAware>`, `<dpiAwareness>PerMonitorV2</dpiAwareness>` y `<trustInfo>`, escalar por `RenderScaling` en `IsPositionOnAnyScreen` y guardar `if (_disposed) return;` en `ShowAlert`/`ShowToast`.
- **Beneficio esperado:** Soporte fiable para bibliotecas con rutas profundas en Windows y monitores con DPI mixto.

---

## 4. Mejoras Funcionales y Experiencia de Usuario (UX)

### MEJ-UX-01 · Respetar orientación EXIF (`EncodedOrigin`) al decodificar imágenes
- **Prioridad:** Media | **Esfuerzo:** Bajo
- **Archivos:** `Services/Sources/ComicSourceHelpers.cs:201-218`, `Services/ImageProcessingService.cs:223-233`
- **Situación actual:** `SKBitmap.Decode(bytes)` ignora `EncodedOrigin` en JPEG/WebP.
- **Propuesta concreta:** Usar `SKCodec.Create` para validar dimensiones en un solo paso y aplicar la transformación EXIF cuando `EncodedOrigin != TopLeft`.
- **Beneficio esperado:** Escaneos y fotos con rotación EXIF se muestran correctamente sin girar manualmente.

### MEJ-UX-02 · Enriquecer renderizado eBook: imágenes SVG, `@font-face`, márgenes CSS y agrupación de callouts
- **Prioridad:** Media | **Esfuerzo:** Medio
- **Archivos:** `Views/Helpers/EpubBlockRenderer.cs`, `Services/Epub/EpubCssParser.cs`, `Services/Epub/EpubCoverRenderer.cs`, `Services/Epub/EpubFontService.cs`
- **Situación actual:** `new Bitmap(ms)` falla con `.svg`; `Margin*Px` se parsean pero se descartan; faltan selectores CSS ≥3 niveles, `>` real, `px`/`pt` en `font-size`, `#RGBA`/`#RRGGBBAA` y fuentes embebidas `@font-face`; `GetPreferredFontsFolder()` crea directorios como efecto secundario en lectura; `AddToLibrary` llama `GetOrRenderCoverBytes()` síncronamente en UI.
- **Propuesta concreta:** Soportar SVG (p. ej. `Svg.Skia`), aplicar márgenes y mejorar selector CSS, agrupar `<div class="callout">` multi-párrafo, soportar extracción temporal de `@font-face` y generar portada de librería en background.
- **Beneficio esperado:** Fidelidad visual mucho mayor en EPUBs técnicos y editoriales modernos.

### MEJ-UX-03 · Mejoras funcionales en IA, Audio y Diccionario
- **Prioridad:** Media | **Esfuerzo:** Medio
- **Archivos:** `Services/Translation/OnnxTranslationService.cs:354, 407`, `Services/Epub/SherpaTtsService.cs:581-606, 849-872`, `Services/Epub/AudioExportService.cs:581-588`, `Services/Epub/StarDictService.cs:354-403, 611-614`
- **Situación actual:** Cancelar traducción NLLB 1.3B espera a que termine el paso nativo actual; `RunProgressLoop` de Sherpa hace polling cada 45 ms incluso pausado y parte en abreviaturas (`Dr.`, `Sr.`, `etc.`); portadas WebP/GIF se descartan en MP3/M4B; StarDict conserva texto de `<style>`/`<script>`, no omite tipo `'r'`, altera `10km` al inicio de línea y no soporta `.syn`.
- **Propuesta concreta:** Enlazar `CancellationToken` a `RunOptions.Terminate = true`, suspender polling en pausa y filtrar abreviaturas, transcodificar WebP/GIF a JPEG vía SkiaSharp para audio, y limpiar parser StarDict + soporte opcional `.syn`.
- **Beneficio esperado:** Cancelación instantánea, mejor prosodia, ahorro de CPU y definiciones más limpias.

### MEJ-UX-04 · Paridad y usabilidad en Explorador, Biblioteca y fuentes de archivo
- **Prioridad:** Media | **Esfuerzo:** Bajo
- **Archivos:** `Views/ExplorerView.axaml:142-151`, `ViewModels/ExplorerViewModel.cs:717-735, 1264-1282`, `Services/Sources/ComicSourceHelpers.cs:101-125`, `Services/Sources/TarComicSource.cs`
- **Situación actual:** El menú contextual del sidebar de carpetas en Explorador solo tiene 2 opciones; ordenar por Fecha en Vista Detalle no ordena carpetas; `FindSiblingComic` usa `OrdinalIgnoreCase` en Linux y no soporta carpetas hermanas de imágenes; `TarComicSource` no enumera imágenes dentro de `.tar.gz`/`.tar.bz2`.
- **Propuesta concreta:** Equiparar menú contextual del sidebar, aplicar ordenación a `FilteredFolders`, usar comparación sensible a SO y soporte de carpetas hermanas en `FindSiblingComic`, y soportar tar comprimidos.
- **Beneficio esperado:** Flujo de navegación consistente en Windows, Linux y macOS.

### MEJ-UX-05 · Coherencia de modales, descargas en curso y controles de lectura
- **Prioridad:** Baja | **Esfuerzo:** Bajo
- **Archivos:** `Views/MainWindow.axaml.cs:675, 1297-1305`, `ViewModels/SettingsViewModel.cs:472`, `Views/HelpDialog.axaml`, `Views/ComicEffectsPanel.axaml`, `Views/ReaderView.axaml:413`, `ViewModels/ReaderViewModel.cs`
- **Situación actual:** Cerrar Ajustes por backdrop durante una descarga de plugin ocurre en silencio; `LogStatusMessage`/`FileAssocStatusMessage` no se limpian al reabrir; `HelpDialog` no cierra al hacer clic en backdrop; `AutoCrop` sigue habilitado en Webtoon; `GuidedViewAdvanceDelayMs` no se deshabilita cuando `!GuidedViewAutoTts`; `JumpToPageText` no restaura texto inválido; `PageUp`/`PageDown` en Webtoon pisan atajos reasignados.
- **Propuesta concreta:** Avisar/toast si hay descarga activa, limpiar mensajes de estado al abrir, permitir cierre por backdrop en `HelpDialog` cuando no esté capturando, deshabilitar `AutoCrop` en Webtoon y `GuidedViewAdvanceDelayMs` sin Auto-TTS, restaurar `PageInputText` inválido y respetar reasignaciones de `PageUp`/`PageDown`.
- **Beneficio esperado:** Experiencia más pulida y predecible en todos los paneles.

### MEJ-UX-06 · Exportación EPUB 3.3 / WebP y validación de `ComicEffects` / `NextComic` en EPUB
- **Prioridad:** Baja | **Esfuerzo:** Bajo
- **Archivos:** `Services/EpubExportService.cs:40, 180, 327`, `Services/ShortcutService.cs`
- **Situación actual:** `EpubExportService` emite `version="3.0"` incluso al incrustar imágenes `image/webp` (que recién son Core Media Type en EPUB 3.3); `NextComic`/`PrevComic` figuran en `ShortcutScope.Readers` aunque solo funcionan en `ReaderViewModel` y no en `EpubReaderViewModel`.
- **Propuesta concreta:** Emitir `version="3.3"` cuando `Format == "webp"` (o avisar sobre compatibilidad) e implementar/documentar `NextComic`/`PrevComic` en `EpubReaderViewModel`.
- **Beneficio esperado:** Mayor compatibilidad con lectores electrónicos y consistencia con la ayuda de atajos.

---

## 5. Calidad de Código, Dependencias, Build y Testing

### MEJ-CAL-01 · Fijar dependencias deterministas y estables en `LupasReader.csproj`
- **Prioridad:** Alta | **Esfuerzo:** Bajo
- **Archivos:** `src/LupasReader/LupasReader.csproj:20-23, 30-36, 43, 46`
- **Situación actual:** `org.k2fsa.sherpa.onnx` usa un rango flotante `[1.12.0, 2.0.0)` (builds no reproducibles / riesgo de ABI); `SQLitePCLRaw.lib.e_sqlite3` usa una versión *prerelease* `3.53.4.1-pre1`; `Avalonia.Controls.ItemsRepeater` `11.1.5` está desalineado respecto a `Avalonia` `11.2.3`; `Assets\Locales\*.json` se empaquetan duplicados (`AvaloniaResource` + `Content`).
- **Propuesta concreta:** Fijar versión exacta de `sherpa.onnx`, pasar `SQLitePCLRaw.lib.e_sqlite3` a versión estable, revisar alineación de `ItemsRepeater` y evitar la doble copia de `Locales/*.json` en Release.
- **Beneficio esperado:** Builds deterministas y menor tamaño de distribución / superficie de riesgo.

### MEJ-CAL-02 · Limpiar las 21 advertencias de compilación en `LupasReader.Tests`
- **Prioridad:** Media | **Esfuerzo:** Bajo
- **Archivos:** `tests/LupasReader.Tests/ComicReaderTests.cs`, `tests/LupasReader.Tests/TtsAndAudioExportFixesTests.cs`, `tests/LupasReader.Tests/CoreAndOcrSecurityFixesTests.cs`
- **Situación actual:** Aunque `src/LupasReader` compila con `0` warnings, `LupasReader.Tests` presenta `21` advertencias: 3 `CS0618` (`Conversion.ToImage` obsoleto, usar `System.Index`), 17 `CA1416` (guardas `OperatingSystem.IsWindows()` en tests de `WindowsTtsService`/`WindowsOcrService`/`PDFtoImage`), y 1 `xUnit1031` (operación bloqueante en test en vez de `async`/`await`).
- **Propuesta concreta:** Actualizar llamadas obsoletas, añadir guardas de plataforma `[Fact]`/`OperatingSystem.IsWindows()` y convertir el test bloqueante a `async Task`.
- **Beneficio esperado:** Solución completa con `0` errores y `0` advertencias (permite activar `TreatWarningsAsErrors` en CI).

### MEJ-CAL-03 · Limpieza de código muerto y duplicación menor en C# y AXAML
- **Prioridad:** Media | **Esfuerzo:** Bajo
- **Archivos:** `ViewModels/ExplorerViewModel.cs:3083-3095`, `Views/ExplorerView.axaml.cs:224, 929`, `Views/LibraryView.axaml`, `Views/ExplorerView.axaml`, `Views/EpubReaderView.axaml.cs:260-278`, `ViewModels/ReaderViewModel.cs:1068-1073`, `Views/MainWindow.axaml.cs:1231, 1277-1278`, `Views/HelpDialog.axaml.cs:14-24`, `Models/SettingsAndLibraryModels.cs:1`, `Services/Epub/EpubBook.cs`
- **Situación actual:** Existen métodos/ramas muertas (`SaveDriveLastPaths`, `DisposeParagraphLayouts`, parámetro `barsHidden` en `SetWindowVisualState`, condiciones inalcanzables en `MainWindow.OnKeyDown`), `using` sin uso, fórmula divergente de altura de tarjeta en `ExplorerView.axaml.cs` (`58/42` vs `68/52`), collage 2×2 triplicado en XAML, `Process.Start` directo en `HelpDialog.axaml.cs` (en vez de `PlatformService.OpenUrl`) y comparación de rutas inconsistente en `LibraryViewModel` (`OrdinalIgnoreCase` vs `PathComparer`).
- **Propuesta concreta:** Eliminar código muerto, extraer el collage 2×2 a un `UserControl`/`ControlTheme`, unificar `GetEstimatedCardHeight` y usar `PathComparer` y `PlatformService.OpenUrl`.
- **Beneficio esperado:** Código base más limpio, legible y consistente entre plataformas.

### MEJ-CAL-04 · Ampliar la suite de regresión para los bugs críticos/altos detectados
- **Prioridad:** Baja | **Esfuerzo:** Medio
- **Archivos:** `tests/LupasReader.Tests/`, `tests/LupasReader.HeadlessTests/`
- **Situación actual:** La suite existente es sólida (`564` pruebas en verde), pero no cubría escenarios como migración de BD legacy sin `CollectionId`, `CompactDatabase()` midiendo el `-wal` posterior, manga EPUB >12 páginas, `LibraryBackupService` con resaltados multi-bloque, `ReaderViewModel.Dispose()` con `ITtsService` compartido, `ComicEffects` conservando rotación/vista, `NaturalSortComparer` con dígitos Unicode, `EpubHyphenator` con puntuación, ni `DeleteCoversInFolder("")`.
- **Propuesta concreta:** Incorporar pruebas automatizadas de regresión (análogas a los 17 *probes* ejecutados en esta auditoría) junto con cada lote de correcciones.
- **Beneficio esperado:** Garantiza que ninguno de los 140 errores detectados vuelva a reaparecer en refactorizaciones futuras.
