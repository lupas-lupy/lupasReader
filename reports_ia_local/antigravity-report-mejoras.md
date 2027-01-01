# Informe de Mejoras — LupasReader (`src/LupasReader`)

> **Alcance:** Propuestas derivadas exclusivamente del análisis completo de `src/LupasReader` (138 archivos, 74.386 líneas físicas).  
> **Rol:** Experto en Diseño, Arquitectura y Funcional.

---

## 1. Diagnóstico arquitectónico actual

### Fortalezas destacadas
1. **Excelente ingeniería de seguridad defensiva en varios subsistemas:** `PluginDownloadService` (`HttpsOnlyRedirectHandler`, SHA-256, anti Zip-Slip/symlinks), `ComicSourceHelpers` (límites de decodificación `DecodeBounds`), `ComicInfoParser` y parsers XML (sin XXE/DTD), `SingleInstanceService` (`PipeOptions.CurrentUserOnly`) y catálogos OCR/traducción/Piper fijados con **Commit SHA + SHA-256**.
2. **Rendering avanzado y eficiente:** uso de `ICustomDrawOperation` con Skia GPU en `ComicCanvasControl` y `WebtoonPageControl`, `TextLayout` cacheado en `JustifiedParagraphControl` y scroll por *chunks* en `EpubReaderView`.
3. **Gestión avanzada de recursos nativos en varios puntos:** *lease pooling* con conteo de referencias en `OnnxOcrService` y `SherpaTtsService`, escritura atómica `.tmp_{guid}` en exportadores CBZ/EPUB/PDF y `Channel` acotado en `LogService`.
4. **Paridad total de localización:** 6 idiomas (`ca`, `en`, `es`, `fr`, `it`, `pt`) con **786 claves idénticas**, 0 vacías, 0 duplicadas y 0 faltantes/sobrantes.

### Principales cuellos de botella estructurales
1. **Concentración extrema en *God Classes*:** 5 ViewModels concentran **14.164 líneas** (69 % de `ViewModels/`) y 5 code-behind concentran **8.704 líneas** (50 % de `Views/`):
   - `ReaderViewModel.cs`: **4.403 líneas**
   - `ExplorerViewModel.cs`: **3.213 líneas**
   - `EpubReaderViewModel.*` (5 `partial`): **3.337 líneas**
   - `EpubReaderView.axaml.cs`: **2.775 líneas**
   - `LibraryViewModel.cs`: **2.656 líneas**
   - `MainWindowViewModel.cs`: **2.005 líneas**
   - `ReaderView.axaml.cs`: **1.916 líneas**
   - `SettingsViewModel.cs`: **1.887 líneas**
   - `MainWindow.axaml.cs`: **1.675 líneas**
   - `LibraryView.axaml.cs`: **1.308 líneas**
   - `ExplorerView.axaml.cs`: **1.035 líneas**
2. **Violaciones puntuales de MVVM y DI:**
   - `ReaderViewModel` referencia directamente `Controls.ComicCanvasControl` y `Views.EpubReaderView`.
   - `EpubReaderView` actúa como *Service Locator* (`(Application.Current as App)?.Services`).
   - `BatchExportViewModel` y `MainWindowViewModel` instancian servicios concretos con `new` (`LibraryBackupService`, `EpubExportService`, `PdfExportService`, `ImageProcessingService`).
3. **Duplicación de infraestructura transversal:** cancelación segura de `CancellationTokenSource`, *debounce*, drag/resize de paneles flotantes, disposal diferido (`TryFinalizeDispose`) y patrones de descarga de plugins se repiten en múltiples archivos.
4. **Persistencia SQLite sin Unit of Work ni migraciones versionadas:** transacciones `DEFERRED` en escrituras multi-paso, ausencia de `FOREIGN KEY` y `PRAGMA user_version`, y mapeo manual de ~130 propiedades en `SettingsRepository`.

---

## 2. Propuestas de cambios de patrones de diseño

| Área | Patrón actual | Patrón propuesto | Beneficio concreto |
| --- | --- | --- | --- |
| **Persistencia SQLite** (`Data/`) | `conn.BeginTransaction()` (`DEFERRED`) y comandos ad-hoc en cada repositorio | **Unit of Work / `ExecuteInWriteTransaction`** centralizado en `AppDatabase` (`BEGIN IMMEDIATE`) + **Migraciones versionadas** (`PRAGMA user_version`) | Elimina errores `SQLITE_BUSY` inmediatos, quita boilerplate repetitivo y evita ejecutar `sqlite_master` / `PRAGMA table_info` en cada arranque. |
| **Configuración** (`AppSettings`, `SettingsRepository`) | Objeto plano con ~140 propiedades + mapeo manual duplicado (`Load`/`SaveAll`) | **Options Pattern por secciones** (`ComicOptions`, `EbookOptions`, `TtsOptions`, `OcrOptions`, `ExplorerOptions`) o serialización JSON por sección | Evita divergencias entre `Load`/`SaveAll`/`Set` y reduce deuda al añadir ajustes. |
| **Disposal diferido** (`SharpCompress`, `Pdf`, `ZipComicSource`) | Máquina de estados `_disposed`/`_resourcesDisposed`/`TryFinalizeDispose` copiada 3 veces | **Helper/Base `DeferredDisposable`** reutilizable (o *ref-count* unificado `RefCountedLease<T>`) | Reutilizable también en `OnnxOcrService`, `SherpaTtsService`, `EpubBook` y `SharedBitmap` (eliminando duplicación y el riesgo de doble `Dispose()` en `SharedBitmap.Lease`). |
| **OpenAL** (`OpenAlAudioPlayer`) | Llamadas a OpenAL desde cualquier hilo confiando en un contexto *thread-local* | **Actor / Hilo dedicado de audio** (cola de comandos) o guardia `EnsureCurrentContextLocked()` | Garantiza afinidad de hilo en OpenAL Soft en Windows, Linux y macOS. |
| **Parsers XML/HTML/CSS** (`Services/Epub/`) | `XmlReaderSettings` repetidos sin tope de caracteres + recursión libre | **Factory compartida `SafeXmlReaderSettings`** + recorrido **iterativo con pila explícita** o `MaxNestingDepth` | Evita `StackOverflowException` y unifica endurecimiento anti-DoS. |
| **Descarga de plugins** (`SettingsViewModel`) | 5 métodos `Download*Async` (~200 líneas duplicadas) | **Template Method / Strategy (`IPluginInstaller`)** + helper `RunPluginDownloadAsync` | Centraliza CTS, progreso, cancelación segura (`CancelSafe`), verificación SHA-256 y manejo de errores. |
| **Paneles flotantes** (`MainWindow`, `ReaderView`, `EpubReaderView`) | Drag/resize manual duplicado en `MainWindow` y `ReaderView` (~300 líneas) | **Behavior / `FloatingPanelDragHelper` unificado** con suscripción automática a `PointerCaptureLost` | Elimina código duplicado y corrige paneles atascados al perder captura. |
| **Notificaciones y tareas UI** (`MainWindowViewModel`, `ExplorerView`) | `Task.Run` + CTS por toast; `async void RunExplorerAsync` | **`DispatcherTimer` único** para toast + **Command/Error Pipeline** (`FireAndForget` con `LogService`) | Reduce asignaciones y evita excepciones silenciadas. |
| **Comunicación desacoplada** (`MainWindowViewModel` ↔ hijos) | Suscripciones manuales a lambdas de `Library`, `Explorer`, `SettingsVm`, `BatchExportVm` | **Mediator / `WeakReferenceMessenger`** (incluido en `CommunityToolkit.Mvvm`) para eventos globales (tema, plugins cambiados, toasts, abrir archivo) | Elimina fugas por lambdas no desuscritas y simplifica el grafo de dependencias. |
| **Dependencias de entorno** (ViewModels) | Llamadas directas a `Dispatcher.UIThread`, `Process.Start`, `DriveInfo`, `File`, `Application.Current` | **Ports & Adapters** (`IDispatcherService`, `IShellLauncher`, `IFileSystem`, `ITranslationUrlBuilder`) | Permite tests unitarios rápidos y headless sin UI real ni disco. |

---

## 3. Mejoras de arquitectura (descomposición concreta)

### 3.1 Descomposición de `ReaderViewModel.cs` (4.403 L → 6 componentes cohesivos)
1. **`ThumbnailItemViewModel.cs`, `ChapterItemViewModel.cs`, `WebtoonPageViewModel.cs`**: extraer a archivos propios (hoy ocupan L21-L347).
2. **`ReaderViewportController`**: spread doble, Webtoon, zoom, fit, rotación, sincronización con `PageCacheManager`.
3. **`ReaderGuidedViewController`**: caché LRU de viñetas, integración con `ComicPanelDetectorService`, navegación entre paneles y estilos de resaltado.
4. **`ReaderOcrController`**: selección de región, invocación a `IOcrService`, post-procesado y mapeo geométrico.
5. **`ReaderTranslationController`**: traducción local (`ITranslationService`) y URLs externas (movidas fuera de `Views.EpubReaderView`).
6. **`ReaderTtsController`**: perfiles duales original/traducido y cola automática en modo guiado.
7. **`ReaderViewModel` (fachada delgada)**: orquesta estado de navegación, marcadores y efectos.

### 3.2 Descomposición de `EpubReaderViewModel.*` (3.337 L → composición real)
Los 5 archivos `partial` comparten todos los campos privados de una sola clase. Se recomienda migrar a **composición**:
- `EpubTtsController` (cola, sleep timer, suscripciones `ITtsService`, progreso).
- `EpubSearchController` (debounce, `_searchPlainTextCache`, navegación de resultados).
- `EpubAnnotationsController` (CRUD marcadores/resaltados y anclaje por texto).
- `EpubDictionaryController` (StarDict y estado del panel).
- `EpubPaginationCoordinator` (medición, throttle y sincronización de `VisibleBlocks`).
- `EpubJumpHistoryService` (pila `_jumpHistory` y popover de notas al pie).

### 3.3 Descomposición de `ExplorerViewModel.cs` (3.213 L → 5 componentes)
- `ExplorerNavigationService` (historial back/forward, breadcrumbs, rutas por unidad, `RefreshDrivesAsync`, `RefreshQuickAccessAsync`).
- `ExplorerWatcherCoordinator` (`FileSystemWatcher`, debounce 350 ms, coalescing y filtrado fuera del hilo UI).
- `ExplorerCoverLoader` (colas prioritarias, CTS, carga paralela/incremental con validación de generación).
- `ExplorerLibraryImporter` (añadir archivos/carpetas a biblioteca y diálogos de colección).
- `ExplorerBookmarksViewModel` (lista y modales de marcadores).

### 3.4 Descomposición de `LibraryViewModel.cs` (2.656 L → 4 componentes)
- `LibraryIndex` (snapshot inmutable con diccionarios de colecciones, descendientes, conteos y `MatchesSearch`, testeable sin Avalonia).
- `LibrarySelectionController` (multi-selección, teclado y `LibraryDropValidator`).
- `LibraryCollectionDialogsViewModel` (CRUD colecciones, borrado 2 pasos, selector de portada).
- `LibraryTagsDialogViewModel` (gestión tri-estado individual/lote).

### 3.5 Descomposición de `MainWindowViewModel.cs` (2.005 L) y `SettingsViewModel.cs` (1.887 L)
- `MainWindowViewModel`: extraer `TabSessionCoordinator`, `DocumentOpenCoordinator` y `ExplorerHostManager`.
- `SettingsViewModel`: extraer `PluginsSettingsViewModel` y `SystemMaintenanceViewModel`.

### 3.6 Modularización física de code-behind y solución
- Modularizar `MainWindow.OnKeyDown` (~750 L) en un despachador de atajos declarativo y un helper genérico para navegación de modales.
- Unificar `BatchProgressPanel` (`MainWindow`) y los 3 paneles flotantes de `ReaderView` usando `FloatingPanelDragHelper`.
- A medio plazo, considerar dividir `src/LupasReader` en proyectos más pequeños o carpetas con límites de dependencia claros: `LupasReader.Core` (modelos + contratos), `LupasReader.Data` (SQLite), `LupasReader.Engines` (Sources/Epub/Ocr/Translation/Tts) y `LupasReader.App` (Avalonia UI/VMs).

---

## 4. Mejoras técnicas (rendimiento, memoria, seguridad, DX)

### Rendimiento y memoria
1. **`LogService.cs:L218`:** reemplazar `File.AppendAllText` por un `StreamWriter` persistente con flush por lote (evita abrir/cerrar archivo por cada línea de log).
2. **`PdfExportService.cs:L213-L265`:** operar sobre `bgra.GetPixelSpan()` y escribir al `DeflateStream` fila a fila (elimina triple copia en RAM en páginas grandes/Webtoons). Sustituir drenado estricto FIFO por `Task.WhenAny` hasta `threads` para evitar *head-of-line blocking*.
3. **`OnnxTranslationService.cs:L972-L1007` & `LibraryBackupService.cs:L302-L327`:** parsear JSON desde `FileStream` (`JsonDocument.Parse(fs)`) en vez de `File.ReadAllText`, evitando asignaciones en el **LOH** (hasta ~34 MB UTF-16 para `tokenizer.json` de NLLB-200 y ~128 MB para backups de 64 MB).
4. **`ComicCanvasControl.cs:L1318-L1334` & `ReaderView.axaml.cs:L1354-L1358`:** cachear `SKImage` por `SharedBitmap` (o reutilizar `PeekPixels()` antes de `SKImage.FromBitmap`) para evitar overhead por frame a 60 fps.
5. **`EpubBlockRenderer.cs` & `ColorSwatchButton.cs`:** reutilizar `ImmutableSolidColorBrush` cacheados por `Color` y acotar `JustifiedParagraphControl.BrushCache`.
6. **`EpubReaderView.axaml.cs:L1574-L1580`:** rastrear los controles con selección activa en vez de ejecutar `RootGrid.GetVisualDescendants()` en cada clic.
7. **`SettingsDrawerView.axaml`:** cargar pestañas/subpestañas bajo demanda (`ContentControl` + `DataTemplate`) en lugar de mantener 7 pestañas y 14 subpestañas ocultas en el árbol visual. Virtualizar `Folders` en `ExplorerView.axaml:L122`.
8. **`Data/LibraryRepository.cs`:** usar CTE `WITH RECURSIVE` en `GetSubtreeIds`, reutilizar `SqliteCommand` preparados en operaciones por lote (`RemoveMany`, `SetFavorites`, `SetReadingStates`, `SetItemsCollection`, `ShortcutRepository.ApplyChanges`) e incluir `GetAllTags()` dentro de `Task.Run` de `LibraryViewModel.RefreshAsync()`.
9. **`ExplorerCoverService.cs:L100-L121`:** si un EPUB es *comic-like* sin portada declarada, leer `ComicImageEntries[0]` antes de cerrar `EpubBook` (evita doble apertura).
10. **`StarDictService.cs:L326-L343`:** mantener un `FileStream` reutilizable bajo lock para consultas rápidas consecutivas en `dictzip`.

### Observabilidad, seguridad y build
11. **Reducir los 251 bloques `catch` vacíos/triviales:** priorizar los ~90 `catch { }` desnudos en `TtsService`, `OpenAlAudioPlayer`, `SherpaTtsService`, `PluginDownloadService`, `AudioExportService`, `MainWindow`, `ExplorerView`, `LibraryView`, `SettingsViewModel` y `EpubBlockRenderer` para registrar excepciones inesperadas con `LogService`.
12. **Hardening de red y URLs:**
    - Allowlist `http`/`https` en `PlatformService.OpenUrl` y `ReaderViewModel.OpenOcrTranslation`; `http`/`https`/`mailto` en `EpubReaderView.HandleLinkClicked`.
    - `HttpClient` compartido y tope de tamaño (`MaxFfmpegZipBytes`) en `AudioExportService.DownloadWindowsFfmpegAsync`.
    - Re-verificar SHA-256 en archivos existentes dentro de `PluginDownloadService.DownloadOcrModelsAsync` / `DownloadTranslationModelsAsync`.
13. **Higiene de `LupasReader.csproj`:**
    - Fijar versión exacta de `org.k2fsa.sherpa.onnx` (eliminar rango flotante `[1.12.0, 2.0.0)`).
    - Pasar `SQLitePCLRaw.lib.e_sqlite3` de `3.53.4.1-pre1` a versión estable.
    - Excluir `Assets\Locales\**` de `AvaloniaResource` (o quitar `<Content>`) para eliminar doble empaquetado.
    - Evaluar actualización de `Microsoft.ML.OnnxRuntime.Managed` (`1.17.1`).
14. **Migración de Drag&Drop Avalonia:** reemplazar la API obsoleta `e.Data` (`CS0618`) por `e.DataTransfer` en `MainWindow.axaml.cs` y `BatchExportDialog.axaml.cs`.
15. **Estandarización de logs internos:** unificar idioma (español o inglés) en mensajes de `Trace`/`LogService`.

---

## 5. Mejoras funcionales

1. **Calidad de traducción neuronal (`OnnxTranslationService`):** añadir detección de ciclos de n-gramas (2–8) y penalización de repetición en decoding greedy, más opción de *beam search* ligero (`beamSize = 2..4`).
2. **Catálogo de idiomas NLLB extensible (`TranslationModelCatalog`):** pasar de 16 idiomas predefinidos a búsqueda/selección sobre los 200 códigos FLORES-200.
3. **Preservación de mayúsculas y puntuación expresiva en OCR (`OcrTextPostProcessor`):** hacer opcional el `.ToLower(...)` forzado en `FormatScannedBubbleText` (y usar cultura adecuada al idioma del cómic); no descartar bocadillos expresivos como `"?!"`, `"..."`, `"!"` o `"?"`.
4. **Mayor nitidez en líneas largas de OCR (`OnnxOcrService.RecognizeBox`):** subir el tope de ancho de `640 px` a `1280–1600 px` (o dividir líneas muy anchas).
5. **Validación visual de integridad de plugins:** añadir botón/acción de "Verificar integridad (SHA-256)" en la pestaña Plugins reutilizando los hashes ya definidos en los catálogos OCR, Traducción y Piper.
6. **Feedback de errores en UI:** mostrar notificación visible (`ShowHud` / inline) cuando falle `OpenAudioExportDialogAsync`, cuando el usuario confirme un diálogo de colección con nombre vacío, o cuando falle `WebsiteLink_Click`.
7. **Paridad de UX y accesibilidad:**
   - Añadir `AutomationProperties.Name` en botones de solo icono y `ToggleSwitch` en todas las vistas (`ExplorerView`, `LibraryView`, `SettingsDrawerView`, `MainWindow`, `ReaderView`, `EpubReaderView`, `HelpDialog`, `TtsSettingsContent`).
   - Ocultado automático del cursor en pantalla completa en `EpubReaderView` (paridad con `ReaderView`).
   - Diferenciar y corregir los textos duplicados `addToLibraryFromExplorer` y `addToLibraryFromExternal` en los 6 archivos de localización.
   - Eliminar etiquetas HTML residuales en 11 claves de localización y parametrizar rutas específicas de Windows (`dictionaries\`, `downloadDictionaries.bat`, `voices\`).

---

## 6. Hoja de ruta priorizada

| Fase | Horizonte | Elementos clave | Impacto | Esfuerzo | Riesgo |
| --- | --- | --- | :---: | :---: | :---: |
| **Fase 1: Quick Wins** | 1–2 semanas | Seguridad `OpenUrl`/`HandleLinkClicked`; `SharedBitmap.Lease` seguro; `PointerCaptureLost` en `EpubReaderView`; `CancelSafe` en CTS (`SettingsViewModel`, `AudioExportDialogViewModel`); `AudioExportWindow` desuscripción; `RunExplorerAsync` con log; `PRAGMA` / `BEGIN IMMEDIATE` en `AppDatabase`; fijar `sherpa.onnx` y quitar doble empaquetado de locales; corregir claves `addToLibraryFrom*`. | Muy Alto | Bajo | Bajo |
| **Fase 2: Estabilidad y Rendimiento** | 3–6 semanas | Contexto OpenAL thread-safe; timeout en `WindowsOcrService`; invalidación `.prepared` en Piper; límites de profundidad XML/HTML/CSS/FB2 + `matchTimeout` en regex; `JsonDocument.Parse(FileStream)`; `StreamWriter` persistente en `LogService`; SHA-256 en archivos existentes de `PluginDownloadService`; mover I/O síncrono fuera del hilo UI; virtualizar `Folders` y `SettingsDrawerView`. | Alto | Medio | Bajo-Medio |
| **Fase 3: Calidad de IA y Funcional** | 4–6 semanas | Detección de ciclos n-gramas en `OnnxTranslationService`; validación de forma de tensores ONNX; `eos_token_id` array; `FormatScannedBubbleText` opcional y puntuación `?!`; `MaxWidth` OCR; accesibilidad (`AutomationProperties.Name`); migración `DataTransfer`. | Medio-Alto | Medio | Bajo |
| **Fase 4: Refactorización Estructural** | 2–4 meses | Descomposición de `ReaderViewModel`, `ExplorerViewModel`, `EpubReaderViewModel.*`, `LibraryViewModel`, `MainWindowViewModel` y `SettingsViewModel`; migraciones SQLite con `PRAGMA user_version` + FKs; *Options Pattern* para `AppSettings`; `WeakReferenceMessenger`; puertos `IDispatcherService`/`IFileSystem`/`IShellLauncher`; modularización de `MainWindow.OnKeyDown`. | Muy Alto | Alto | Medio |
