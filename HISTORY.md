# Historial de cambios — LupasReader

Registro cronológico de funcionalidades, mejoras y correcciones realizadas en el proyecto.

---

## 2026-12-24 — Auditoría técnica, resolución masiva de fixes, múltiples pestañas del Explorador y conversión por lotes EPUB/PDF/CBZ

- **Auditoría técnica y documentación**:
  - Añadidos `docs/TECHNICAL_DESIGN.MD` (diseño técnico completo de la aplicación) y `docs/FIX.MD` (informe de auditoría por capas y seguimiento de correcciones).
- **Resolución de fixes de estabilidad, concurrencia, memoria y seguridad (`docs/FIX.MD`)**:
  - Completados **todos** los ítems **Críticos (16/16)** y **Altos (65/65)** en todas las capas (`CORE`, `DATA`, `SRC`, `AI`, `EPUB`, `SHELL`, `LIB`, `EXPL`, `COMIC`, `BOOK` y `TEST`).
  - Completados los bloques **Medios** de **`SHELL`** (`SHELL-16`–`32`), **`EPUB`** (`EPUB-14`–`28`), **`CORE`** (`CORE-05`–`11`), **`DATA`** (`DATA-05`–`07`) y **`LIB`** (`LIB-07`–`09`):
    - `LogService` asíncrono (`Channel<LogWorkItem>`) con rotación a `.log.1` al superar 5 MB y `Flush()`; `SingleInstanceService` con `Dispose()` del `Mutex`, `onError` y backoff exponencial; callback IPC de `App.axaml.cs` protegido con `try/catch`.
    - `PlatformService`: detección de `CF_HDROP` en `ClipboardHasImage()`, validación de `size <= int.MaxValue`, `SKAlphaType.Unpremul` y decodificación de máscaras `BI_BITFIELDS` en `DibToSKBitmap`, `ArgumentList` en Linux/macOS y `Dispose()` de `Process`.
    - `PluginDownloadService`: `HttpClient` estático con `PooledConnectionLifetime`, validación de segmentos `IsSafePathSegment`, preservación de subdirectorios (`res/`) al aplanar diccionarios y exclusión de `OperationCanceledException` en descargas opcionales.
    - `ShortcutService` / `ShortcutRepository`: detección de múltiples conflictos (`FindConflicts`), validación bidireccional de intercambio (`CanSwapConflict` / `TrySwapConflict`) y persistencia transaccional (`ApplyChanges`).
    - Base de datos y repositorios: 6 índices frecuentes + `IX_ExplorerCovers_UpdatedUtc`, colación de `ExplorerBookmarks.FolderPath` adaptada al SO, poda LRU en `ExplorerCovers`, detección de ciclos en `GetSubtreeIds`, `RemoveMany` atómico y snapshots transaccionales + deduplicación en `LibraryBackupService`.
    - Biblioteca: ruta jerárquica ordenada (`GetCollectionLocationPath`), conteos directos precalculados, carga perezosa en `Task.Run` de portadas/collages de colecciones, y liberación de bitmaps/eventos en `LibraryViewModel.Dispose()` y `LibraryView`.
  - Corregida la regresión que impedía restaurar las pestañas guardadas al reabrir la aplicación (`PersistSession` durante `Dispose`).
- **Explorador**:
  - Resaltado en **verde** del campo de filtro por nombre en Biblioteca y Explorador cuando hay búsqueda activa.
  - Corregida la falta de portadas ocultas al limpiar el filtro de búsqueda en el Explorador.
  - Nuevo ajuste global `ExplorerClearFilterOnNavigate` para elegir si mantener o limpiar el filtro al entrar en una carpeta.
  - Corregido el solapamiento del divisor horizontal entre *Marcadores y accesos* y *Carpetas* (`ClipToBounds`, `ScrollViewer` unificado y `MinHeight`/`MaxHeight` dinámicos).
  - Nuevo ajuste global `ExplorerAllowMultipleTabs` para permitir abrir múltiples pestañas independientes del Explorador, con aviso de confirmación al pasar de modo múltiple a pestaña única, sincronización de marcadores y restauración de rutas por pestaña al reabrir la aplicación.
- **Exportación y conversión por lotes**:
  - Eliminado el botón *Cancelar* del pie en *Exportar cómic…* y *Conversión por lotes...* (se mantienen `✕` y `Escape`).
  - *Conversión por lotes...* ampliada para exportar a **EPUB**, **PDF** y **CBZ** (botones *Convertir a EPUB*, *Convertir a PDF* y *Convertir a CBZ*), registro con la **ruta completa** del archivo final y menú contextual actualizado a `(CBZ, PDF, EPUB)` en los 6 idiomas.
- **Tests**:
  - Separado el proyecto `LupasReader.HeadlessTests` (`Avalonia.Headless.XUnit`) de `LupasReader.Tests` (`TEST-01`), alcanzando **370/370** tests unitarios y **37/37** tests headless en verde (`LupasReader.csproj` con 0 advertencias y 0 errores).

---

## 2026-12-23 — Modo de apertura por defecto, efectos GPU en Webtoon, negrita en libros, drag & drop en Biblioteca y mejoras de fiabilidad

- **Lector de cómics y fuentes**:
  - Nuevo ajuste global para el modo de apertura por defecto (*Página simple* / *Doble página* / *Webtoon*, con *Página simple* por defecto) y persistencia del modo de vista por cómic.
  - Nuevo control GPU `WebtoonPageControl` para aplicar en Webtoon los mismos efectos de imagen y color de fondo que en página simple/doble, con recarga automática ante `AutoLevels`/`AutoCrop` y vista previa original.
  - Debounce (400 ms) con flush al guardar/cerrar para ajustes de efectos, `UpdateHighlights` O(1), `TrySaveCover` en segundo plano, detección de viñetas asíncrona con caché LRU acotada (32) y unificación de `CancelAndDispose`.
  - `Dispose()` no bloqueante en fuentes ZIP, PDF y SharpCompress; limpieza de `FileStream` en ZIP corrupto; lookup O(1) por clave y caché sólido acotado (256 MB) con corrección de carrera en waiters en `SharpCompressComicSource`.
  - Protección contra use-after-free en OCR (`_lastOcrCrop`), manejo de errores en flujos async/fire-and-forget y `OcrOverlay_PointerReleased`, estado de página corrupta en Webtoon y prevención de falsos positivos `IsCorrupt` al cerrar pestaña.
  - `PersistSession()` marshalled al hilo UI, mínimo de `PrecachePages` bajado a `0` en caché/ajustes/UI y limpieza de código muerto.
- **Lector de libros (EPUB/Markdown)**:
  - Corregido el recorte vertical en celdas de tablas Markdown y el recorte del último elemento al hacer scroll en los paneles de notas y TOC.
  - Añadida opción de texto en negrita (`SemiBold`) en configuración global y por libro.
- **Biblioteca y explorador**:
  - Drag & drop interno para mover elementos seleccionados a colecciones/raíz/breadcrumbs y borrado múltiple de colecciones con sus avisos.
  - Miniaturas virtualizadas y decodificación reducida en el selector de portadas, precomputación de índices/conteos de colecciones, medidas de `BringItemIntoView` derivadas del layout real e importación/regeneración de backups asíncrona.
  - Límite de tamaño XML (1 MiB) en `ComicInfoParser` y deduplicación de lectura SQLite en `LibraryRepository`.
  - Explorador: protección frente a `database is locked` (`busy_timeout` + lock), comparación `NOCASE` en Windows, escape de comodines en `LIKE`, notificación de fallos parciales, `FileSystemWatcher` incremental, debounce de búsqueda, caché de snapshot de biblioteca, desuscripción en `Dispose()` y previsualización de carpetas en paralelo priorizando visibles.
- **Foco y UI general**:
  - Añadido `HiddenControlFocusGuard` y restauración de foco en todas las vistas y paneles flotantes para evitar que controles ocultos (como sliders) retengan el foco al cerrarse.

---

## 2026-12-22 — Carga asíncrona del Explorador, portadas bajo demanda en Biblioteca y notificaciones toast

- **Biblioteca**: eliminada la carga de blobs de portada en `GetAll()` para cargarlos bajo demanda, escrituras atómicas en copias de seguridad y notificaciones toast (con traducciones en los 6 idiomas) al mover colecciones o actualizar portadas.
- **Explorador**: movidos `GetAll()`, la enumeración y la creación de ítems a `Task.Run` para evitar congelaciones en carpetas grandes.

---

## 2026-12-21 — Retrasos en Lectura guiada, rotación inversa (`Shift+clic`) y actualización de README

- **Lectura guiada**: añadidos retrasos configurables entre bloques TTS y al avanzar de viñeta.
- **Lector de cómics**: añadida rotación inversa de 90° (`270°`, `Rotate90Reverse`) manteniendo `Shift` al pulsar el botón de rotar.
- **Documentación**: actualizado `README.md` para .NET 10 y atajos personalizables.

---

## 2026-12-18 / 2026-12-19 — Cómic desde portapapeles, exportación de audiolibros M4B, paneo con botón central y mejoras de lectura

- **Cómic desde portapapeles**: nuevo `ClipboardComicSource` para abrir imágenes del portapapeles como cómic efímero.
- **Exportación de audiolibros**: soporte para exportación en formato **M4B** y mejoras de TTS/controles en `EpubReaderView` y `Pdf`, con nuevas traducciones.
- **Lector de cómics**: paneo vertical y paso de página en `ComicCanvasControl`, paneo con botón central del ratón (incluyendo superposición OCR), zoom con `Ctrl + Rueda` en `ReaderView` y atajo/acción para alternar la visibilidad de barras en cómic y libro.
- **Biblioteca y Explorador**: diálogo de aviso cuando ya existe una colección al añadir una carpeta, manejo seguro de cancelación/nulos en los diálogos de guardar/cargar biblioteca, y corrección de visibilidad de la nota seleccionada y del contenido en celdas de tablas Markdown.

---

## 2026-12-17 — Exportación a EPUB/PDF, progreso de portadas en el Explorador y mejoras varias

- **Exportación de cómics a EPUB y PDF**:
  - Nuevo `EpubExportService` (EPUB de maquetación fija) y `PdfExportService` (con incrustación sin pérdida de JPEG cuando es posible), integrados en `ExportDialogViewModel` / `ExportDialog.axaml` con botones *Exportar EPUB…* y *Exportar PDF…* junto a *Exportar CBZ…*.
  - El botón de exportación de la toolbar pasa a llamarse *Exportar cómic…*; añadidas pruebas en `ComicReaderTests` y textos en los 6 idiomas.
- **Progreso de creación de portadas en el Explorador**:
  - Nuevo caption alineado a la derecha en la toolbar de filtros mientras se generan portadas, con porcentaje y ocultación automática al terminar.
  - Procesos separados con textos distintos: *Creando portadas de cómics... N%* y *Creando portadas de carpetas... N%* (se muestran juntos si coinciden). Eliminado el contador antiguo de la barra de estado inferior. Traducido a es, en, ca, fr, it y pt (`explorer.coversProgress`, `explorer.foldersProgress`).
- **Explorador**: la fecha de modificación se muestra junto al tamaño en las tarjetas y solo es visible si *Mostrar tamaño de archivo* está activo.
- **Lector**: nuevo botón `📁` (*Abrir carpeta en el explorador interno*) en la toolbar de `ReaderView` y `EpubReaderView`.
- **Mantenimiento**: actualizado el framework a `net10.0` y paquetes; `WindowsOcrService` usa `in` en las llamadas a `QueryInterface`; carpeta `ocr/` ignorada en `.gitignore` y eliminados modelos OCR inválidos del repositorio.

---

## 2026-12-16 — Reorganización de Plugins, catálogo de voces/traducción, TTS neuronal y apertura sin biblioteca

- **Reorganización y diseño de *Ajustes → Plugins***:
  - Reestructurada la pestaña **Plugins** en `SettingsDrawerView` / `SettingsViewModel` con submenú vertical izquierdo (*Fuentes Externas*, *Exportar MP3 (FFmpeg)*, *Diccionarios*, *Voces (TTS)*, *OCR Neuronal (ONNX)* y *Traducción Neuronal (ONNX)*).
  - Ajustados márgenes, envoltorio de texto (`TextWrapping="Wrap"`) en rutas/títulos/modelos y barras de desplazamiento (`AllowAutoHide="False"`, `HorizontalScrollBarVisibility="Disabled"`) para evitar desbordamientos horizontales y solapamientos.
  - Adaptadas las vistas de **Voces (TTS)**, **OCR Neuronal (ONNX)** y **Traducción Neuronal (ONNX)** para que sus listados ocupen todo el alto disponible con margen inferior.
  - Corregida la carpeta por defecto de **Fuentes Externas** en `EpubFontService.GetPreferredFontsFolder()` para usar `<exe>\fonts` si existe o `%AppData%\LupasReader\fonts` en caso contrario.
- **Catálogos ampliados de Voces TTS y Traducción**:
  - Añadido `PiperVoiceCatalog` con 23 voces Piper comunes agrupadas por idioma (*Español*, *Inglés*, *Catalán*, *Euskera*, *Francés*, *Italiano*, *Portugués* y *Alemán*) y descarga en lote (`PluginDownloadService.DownloadPiperVoicesAsync`) con progreso y cancelación desde *Ajustes → Plugins → Voces (TTS)*.
  - Añadidos modelos de mayor calidad en `TranslationModelCatalog`: **Opus-MT ES → EN (FP32)**, **Opus-MT EN → ES (FP32)**, **NLLB-200 Distilled 600M (FP32)** y **NLLB-200 Distilled 1.3B (FP32)**, priorizando automáticamente el modelo NLLB de mayor calidad instalado en `TranslationModelDiscovery`.
- **Corrección en reproducción TTS neuronal (`SherpaTtsService`)**:
  - Serializado `RunSpeakPipeline` con `_pipelineGate` para evitar condiciones de carrera al cancelar y lanzar una nueva reproducción, y refresco automático de voces en pestañas abiertas al cambiar plugins (`PluginsChanged`).
- **Apertura de cómics y libros sin añadir automáticamente a la Biblioteca**:
  - Soporte de modo lectura sin biblioteca (`IsNotInLibrary`) con persistencia de pestaña entre sesiones (`SessionTabs.AddToLibrary`) sin registrar el elemento en `Library`.
  - Nuevo botón `➕` (`AddToLibraryCommand`) en la toolbar de `ReaderView` y `EpubReaderView` (visible solo si no está en la biblioteca) para añadirlo manualmente y ocultarse tras añadirlo.
  - Parametrización en **Ajustes → Explorador** (`AddToLibraryFromExplorer`, por defecto `false`) y **Ajustes → Otros → Biblioteca** (`AddToLibraryFromExternal`, por defecto `true`), con textos actualizados en los 6 idiomas.

---

## 2026-12-15 — Motor OCR neuronal multiplataforma (ONNX), mejoras de OCR en cómics y pestaña Plugins

- **Motor OCR neuronal multiplataforma (`ONNX Runtime`) y selector híbrido**:
  - Integrado `Microsoft.ML.OnnxRuntime.Managed` (`1.17.1`) reutilizando las librerías nativas de `onnxruntime` ya incluidas para Windows, macOS y Linux.
  - Implementado `OcrModelDiscovery` para detectar modelos PaddleOCR / RapidOCR en `ocr\` junto al ejecutable o en `%AppData%\LupasReader\ocr\`.
  - Implementado `OnnxOcrService` con detección de regiones de texto (DBNet por componentes conectados y *unclipping*), recorte normalizado a 48 px de altura, inferencia de reconocimiento y decodificación CTC *greedy* (`DecodeCtcGreedy`) compatible con diccionarios embebidos o archivos `.txt`.
  - Implementado `HybridOcrService`: si no hay modelos ONNX en `ocr\`, mantiene el comportamiento nativo de Windows OCR; si hay modelos disponibles, permite elegir entre **Windows (Sistema)** y **ONNX (Neuronal)** en el diálogo de OCR, en las opciones de Lectura guiada y en *Ajustes → Plugins*, persistiendo `OcrEngine` en SQLite.
  - Añadido `downloadOcrModels.bat` para descargar en `ocr\` (o `%APPDATA%\LupasReader\ocr\` con `-appdata`) el detector `ch_PP-OCRv4_det_infer.onnx` y los modelos de reconocimiento en inglés (`en_PP-OCRv3_rec_infer.onnx`), español (`spanish_rec_v19.onnx`) y multilingüe (`ch_PP-OCRv4_rec_infer.onnx`) junto con sus diccionarios.
  - Corregida la dependencia circular de `HybridOcrService` / `IOcrService` en el contenedor DI de `App.axaml.cs`.
- **Mejoras de reconocimiento OCR en globos de diálogo**:
  - Añadido aislamiento limpio del interior del globo mediante doble *Flood Fill* (`OcrTextPostProcessor.ExtractCleanBubbleBitmap`) y recuperación de líneas superior/inferior omitidas (`ExtractMissedInkStrip` acotado al rango de búsqueda).
  - Añadidos reintentos automáticos en `WindowsOcrService` para tiras cortas mediante ajuste de relación de aspecto vertical, reducción ligera de escala y engrosamiento morfológico de tinta oscura (`ApplyInkThickening`).
- **Nueva pestaña *Plugins* en Ajustes generales**:
  - Ubicada justo antes de *Otros*, con estado, rutas externas, apertura de carpeta, enlaces de descarga y descargas integradas (`PluginDownloadService`) para **Fuentes Externas**, **Exportar MP3 (FFmpeg)**, **Diccionarios (StarDict)**, **Voces (Piper TTS)** y **OCR Neuronal (ONNX)**.

---

## 2026-12-14 — Diccionario StarDict integrado, barra de selección flotante y utilidades

- **Diccionario offline integrado (StarDict)**:
  - Implementado `StarDictService` en C# puro compatible con `.ifo` + `.idx[.gz]` + `.dict[.dz]` y sinónimos (`.syn`), con búsqueda exacta, por variantes y sin diacríticos, descubierto automáticamente en `dictionaries\` junto al ejecutable o en `%AppData%\LupasReader\dictionaries\`.
  - Panel flotante **movible** con buscador, pronunciación por TTS (`🔊`), botones de **recargar diccionarios (`↻`)** y **abrir carpeta (`📁`)**, y formateo legible de acepciones numeradas (`1 - ...`), etiquetas `<dl>`/`<dd>` y líneas en blanco entre definiciones, sinónimos y etimología.
  - Añadido `downloadDictionaries.bat` para descargar diccionarios **FreeDict** (`eng-spa`, `spa-eng`), **WikDict** (`wikdict-en-es`, `wikdict-es-en`) y **Wiktionary** (`wikt-es`, `wikt-en`, con soporte `.tar.zst` y `-all`), junto con sus avisos de licencia en `THIRD-PARTY-NOTICES.txt`.
- **Barra flotante de selección**:
  - `SelectionToolbar` aislada de `ReadingHost` y posicionada dinámicamente centrada sobre la selección (justo encima o debajo según el espacio disponible), preservando la selección al pulsar en el fondo de la barra o en el botón de diccionario y cerrándose automáticamente al usar cualquier opción del menú contextual.
- **Utilidades**:
  - Añadido `downloadFFmpeg.bat` para descargar `ffmpeg.exe` en `src\LupasReader\Assets\Tools\` y excluido el binario en `.gitignore`.

---

## 2026-12-14 — TTS neuronal offline (`sherpa-onnx`/Piper), exportación de audio, tablas/HTML en Markdown y mejoras de navegación

- **TTS neuronal offline multiplataforma (`sherpa-onnx` + OpenAL Soft)**:
  - Integrado `SherpaTtsService` (`org.k2fsa.sherpa.onnx` 1.12.x y `Silk.NET.OpenAL`) junto con `CompositeTtsService` para convivir con las voces del sistema Windows (SAPI/OneCore).
  - Detección automática de modelos en `voices\<idioma>\<voz>\` junto al ejecutable o en `%AppData%\LupasReader\voices\`, generando automáticamente `tokens.txt` y metadatos ONNX en modelos crudos de Piper y localizando `espeak-ng-data`.
  - Desplegable de voces unificado con distintivo (`Piper` / `Sistema`), botones de **recargar voces (`↻`)** y **abrir carpeta de voces (`📁`)**, indicador de carga del modelo y desactivación automática del tono en voces Piper.
  - Añadido `downloadVoices.bat` para descargar voces de `rhasspy/piper-voices` (`es_ES`, `es_MX`, `es_AR`, `en_US`, `en_GB`, `it_IT`, `fr_FR`, `pt_BR`, `ca_ES`, `-all`, `-q x_low|low|medium|high`, `-voice`, `-appdata`) y `espeak-ng-data` (`-espeak`).
- **Exportación de audio (Capítulo y Libro)**:
  - Nuevo botón de guardar en el reproductor TTS con menú **Exportar capítulo...** y **Exportar libro...**.
  - Ventana modal `AudioExportWindow` con formato **MP3** (`64`/`128`/`192`/`320 kbps`) o **WAV PCM**, selección de archivo o carpeta de destino, rango de capítulos, unión en un solo archivo, omisión de existentes en libro, metadatos ID3 + portada en MP3 y progreso modal (1 barra por capítulo o 2 barras en libro: capítulo actual + total).
  - Compatible con voces **Piper** y **Windows SAPI**, usando `ffmpeg.exe` embebido en Windows.
- **Comportamiento y resaltado en lectura TTS**:
  - La lectura en voz alta continúa sonando sin pausarse al cambiar de página, capítulo, marcador o resultado de búsqueda; si el párrafo activo no pertenece a la página visible, no se resalta ningún párrafo en pantalla.
  - Ajustado el `Border` de resaltado del párrafo activo TTS con margen negativo para no desplazar ni recortar el texto ni su selección.
- **Visor Markdown (`.md`) con tablas y HTML**:
  - Soporte para **tablas Markdown (GFM)** con cabecera, filas alternas, alineación por columna (`:---`, `:---:`, `---:`), formato inline y selección/búsqueda/TTS (además de `<table>` en EPUB).
  - Soporte para **bloques HTML** (`<table>`, `<div>`, `<p>`, `<h1>`–`<h6>`, `<ul>`/`<ol>`, `<blockquote>`, `<img>`, `<hr>`) y etiquetas/entidades HTML inline dentro de `.md`, manteniendo intacto el texto literal en backticks.
- **Pestañas y Biblioteca**:
  - Al abrir un cómic o libro (inicio con archivo, Drag & Drop, segunda instancia, Biblioteca, Explorador o diálogos Abrir), siempre se activa su pestaña si ya estaba abierta o se abre una nueva sin reutilizar ni cerrar Biblioteca, Explorador ni otras pestañas activas.
  - En las portadas de **Biblioteca**, añadido el botón **Abrir en el explorador** (`🗂`) antes de *Abrir ubicación* y *Eliminar*, mostrando los tres botones únicamente al situar el cursor sobre la portada.

---

## 2026-12-13 — Mejoras de interfaz, navegación por teclado y persistencia de sesión del Explorador

- **Explorador (diseño, navegación y sesión)**:
  - Barra de herramientas reubicada directamente sobre la vista de archivos, botón de **Ajustes (`⚙`)** al final de la barra, opción persistente **"Mostrar tamaño"** en las tarjetas y margen inferior en la cuadrícula para evitar portadas cortadas.
  - Panel lateral izquierdo unificado (carpetas arriba con entrada **`<Subir un nivel>`** fuera de la raíz, y marcadores/accesos rápidos debajo), redimensionable libremente en anchura y colapsable con **`T`**.
  - Vista de **directorios grandes en fila completa** cuando no hay archivos visibles, con filtro de búsqueda por nombre aplicado en tiempo real (sin afectar al panel lateral).
  - Ordenación natural estilo Windows en `NaturalSortComparer` colocando carpetas con `_` y símbolos antes que números y letras.
  - Navegación completa por teclado (`↑`/`↓`/`←`/`→`, `RePág`/`AvPág`, `Inicio`/`Fin`, `Ctrl+Inicio`/`Ctrl+Fin`, `Enter`, selección múltiple con `Shift` y tecla Menú `Apps`/`Shift+F10`) y botones laterales del ratón (`Atrás` / `Adelante`).
  - **Persistencia de sesión**: si la pestaña del Explorador estaba abierta al cerrar la aplicación, se restaura automáticamente en la carpeta en la que se encontraba (o en *Descargas* con aviso si la ruta no es accesible).
- **Mantenimiento de caché y lector de eBooks**:
  - Unificado el botón de **Ajustes → Otros** a **"Vaciar caché de miniaturas y portadas"**, eliminando todas las imágenes cacheadas (librería y explorador) y ejecutando compactación automática (`VACUUM`).
  - Mejorada la visibilidad del **resaltado del párrafo activo en TTS** en modo eBook con mayor contraste y barra lateral de acento.

---

## 2026-12-13 — Explorador de archivos integrado en pestaña propia

- **Nueva pestaña Explorador (atajo `L` y botón `🗂` en la Biblioteca)**:
  - **Barra de herramientas dedicada**: selector de discos/unidades, navegación (`Atrás`, `Adelante`, `Subir`, `Raíz`, `Actualizar`), botón y atajo **`T`** para mostrar/ocultar el panel lateral izquierdo, ruta con migas de pan clicables y modo editable, 5 filtros de extensión (solo cómics, cómics + comprimidos, cómics + PDF + eBooks `epub`/`fb2`/`fb2.zip`, todos + comprimidos + PDF + eBooks, y solo PDF + eBooks), ordenación (*Nombre*, *Fecha*, *Tamaño*), buscador rápido por nombre, selector de los 4 tamaños de miniatura (también con `Ctrl + Rueda` / `Ctrl + +` / `Ctrl + −`), marcadores (`★` / `🔖`) y botón de **Ajustes (`⚙`)** al final de la barra.
  - **Panel lateral izquierdo unificado y redimensionable**: combina la lista de carpetas arriba (con selección al hacer clic, doble clic para navegar y menú contextual para *"Marcar carpeta"* o *"Mostrar en el Explorador"*) y el bloque colapsable de accesos rápidos y marcadores debajo (separados por un `GridSplitter` horizontal), redimensionable libremente en anchura y persistido en la configuración; a la derecha se muestra la cuadrícula de miniaturas con portadas extraídas en segundo plano y caché persistente en `ExplorerCovers`.
  - **Selección múltiple y menú contextual**: `Ctrl` / `Shift` + clic y `Ctrl+A`, con acciones para *Abrir* (reutilizando pestañas ya abiertas), *Añadir a la biblioteca*, *Enviar a conversión por lotes (CBZ)*, *Mostrar en el Explorador*, *Copiar ruta* y *Propiedades*, además de insignias `✔` y barra de progreso cuando el archivo está en la biblioteca.
  - **Panel lateral izquierdo de marcadores y accesos rápidos**: columna colapsable con accesos directos (*Escritorio*, *Documentos*, *Descargas*, carpetas de biblioteca) y marcadores de carpeta con comentario opcional en `ExplorerBookmarks`; al abrir un marcador inaccesible pregunta si eliminarlo junto con las portadas cacheadas de esa carpeta.
  - **Actualización en vivo y barra de estado**: `FileSystemWatcher` para refrescar cambios en el directorio actual y barra inferior con resumen de carpetas, archivos, selección y progreso de portadas.
- **Ajustes**:
  - Nueva pestaña **Explorador** para elegir si al cambiar de unidad se va a la raíz o se recuerda la última carpeta visitada en ese disco.
  - En **Otros**, renombrado el botón existente a *"Vaciar caché de miniaturas de páginas de cómics"* y añadido debajo *"Vaciar caché de portadas del explorador"*.

---

## 2026-12-11 — Scroll suave en Webtoon, formato JPG en exportación y mejoras en conversión por lotes

- **Modo Webtoon (scroll suave, zoom y teclado)**:
  - Desplazamiento continuo sincronizado con la tasa de refresco del monitor (VSync) mediante `TopLevel.RequestAnimationFrame`.
  - Navegación con las teclas de cursor **`↑` / `↓`** para desplazamiento suave, **`RePág` / `AvPág`** para avanzar o retroceder **`2/3`** de la altura de la página en curso y **`Inicio` / `Fin`** para saltar a la primera o última página.
  - **Zoom manual en Webtoon**: escalado mediante `LayoutTransformControl` (`+`, `−`, `0`, botones de la barra y `Ctrl + Rueda`), con barra de desplazamiento horizontal automática al ampliar y conservación independiente del nivel de zoom al alternar entre página simple/doble y modo Webtoon.
  - Actualizada la pestaña de *Navegación* y *Vista y Zoom* (incluyendo doble clic para zoom `2×`) en la ventana de **Ayuda y atajos**.
- **Formato JPG en exportación a CBZ**:
  - Añadida la opción **JPG** (junto a WebP y PNG) tanto en la exportación individual como en la conversión múltiple y en los ajustes por defecto.
- **Conversión múltiple a CBZ**:
  - La ventana de progreso se abre centrada sobre la aplicación, admite **redimensionado horizontal y vertical** e incluye un **registro multilínea** seleccionable y copiable con el resultado de cada archivo (convertido, omitido o error).
  - Vaciado automático de la cola al finalizar sin errores, validación/creación de la carpeta de destino al iniciar y selector de carpeta inicializado en la ruta escrita en el campo.
  - Corregido el recálculo de estado de archivos existentes y la etiqueta *"Carpeta de destino"* en el diálogo de lote.
- **Acerca de**:
  - Añadido enlace web pulsable (`https://reader.lupasfreeware.org/`) debajo del nombre de la aplicación en *Ajustes → Acerca de*.

---

## 2026-12-11 — Presets de efectos, conversión múltiple a CBZ y conservación de `ComicInfo.xml`

- **Presets de efectos**:
  - Nueva tabla `EffectPresets` en SQLite y componente reutilizable `ComicEffectsPanel` compartido entre el visor de cómic y la conversión múltiple.
  - Añadido selector **Cargar Preset** (1ª opción) y botón **Guardar Preset** (2ª opción, además de eliminar preset) para guardar y reutilizar combinaciones completas de filtros de imagen.
- **Conversión múltiple a CBZ (por lotes)**:
  - Nuevo botón `📦` en la barra de la **Biblioteca** que abre la ventana modal de cola de conversión.
  - Soporte exclusivo de **Drag & Drop** de múltiples archivos (cómics y PDF) y carpetas desde el Explorador (preguntando si incluir subcarpetas de forma recursiva y mostrando rutas relativas a la carpeta arrastrada), además de botones para añadir archivos, añadir carpeta y vaciar cola.
  - Configuración compartida de **Efectos** (con presets y resumen de filtros activos), **Opciones de exportación** (WebP/PNG, calidad, escalado e hilos), carpeta de destino y sufijo cargados desde Ajustes, mantenimiento opcional de estructura de carpetas (activado por defecto), gestión de archivos existentes (*Omitir* / *Sobrescribir*) y opción de eliminar el original tras convertir con éxito (liberando el archivo antes de borrar y usando temporal si origen y destino coinciden).
  - **Progreso en segundo plano**: al pulsar *Convertir*, la ventana de configuración se cierra y muestra un panel flotante no modal, centrado inicialmente y movible, con barra de progreso global, barra del cómic actual y cancelación segura para poder seguir leyendo mientras convierte.
- **Conservación de `ComicInfo.xml`**: las exportaciones y conversiones a CBZ ahora copian también `ComicInfo.xml` cuando está presente en el cómic origen (carpetas, ZIP/CBZ, RAR/CBR, 7z/CB7 y TAR/CBT).

---

## 2026-12-11 — Mejoras en lectura de cómics, documentación y página web

### Visor de Cómics
- **Control de Gamma, Exposición, Temperatura, Saturación y filtros rápidos** (en el panel flotante de *Efectos* del cómic actual, ampliado a **640 px en 2 columnas** sin scroll):
  - Deslizadores en tiempo real de **Gamma** (`0.30` a `2.50`, corregido el ciclo de vida del filtro en SkiaSharp), **Exposición** (Nivel de negro `-0.20..+0.25` y Exposición `-3.0..+3.0 EV`), **Temperatura de color** (Temperatura original y deseada en Kelvin `2000–12000 K`) y **Saturación** (`0%–200%`).
  - Filtros rápidos: **Tono cálido / papel**, **Grises + limpiar fondo** e **Invertir colores**.
- **Comparativa rápida ("Original")**: manteniendo pulsada la tecla **`O`** se muestran temporalmente las páginas sin filtros para comparar con la imagen original.
- **Exportación a CBZ con todos los efectos**: `ProcessForExport` comparte el pipeline de filtros SkiaSharp del visor e incluye también autorecorte de bordes, rotación y todos los nuevos ajustes; el diálogo de exportación muestra dinámicamente solo los filtros activos/modificados en formato multilínea sin necesidad de scroll.
- **Inmersión y navegación**:
  - **Botón de pasar página con clic** (`👆`) en la barra superior de cómic para activar o desactivar el cambio de página al pulsar en los laterales.
  - **Ocultación automática del cursor** en pantalla completa tras `2,5 s` de inactividad.
  - **Desplazamiento suave (*smooth scrolling*)** con la rueda del ratón en modo **Webtoon**.
  - **Zoom rápido con doble clic**: alterna entre encaje normal y `2.0×` centrado en el punto pulsado.
  - **Rotación persistente**: `R` guarda la rotación por cómic y **`Shift+R`** guarda la rotación solo para la página actual.
- **Marcadores y metadatos**:
  - **Marcadores de página en Cómics** (`Ctrl+D` y botón `★` en la barra superior), con diálogo modal para añadir texto descriptivo opcional (`Página n` o `Página n texto`), persistidos en SQLite (`ComicBookmarks`) y accesibles desde la pestaña *Marcadores* del panel lateral.
  - **Ficha de metadatos (`ComicInfo.xml`)**: botón `ℹ` y atajo **`I`** para visualizar título, serie, número, año, guion, dibujo, editorial y sinopsis.

### Documentación y Web
- Actualizados `README.md` y `web/index.php` con las novedades del lector de eBooks (lectura por voz en Windows, marcadores, subrayados, notas, búsqueda y traducción contextual).

---

## 2026-12-11 — Mejoras en lectura por voz (TTS), traducción, índice y ajustes de miniaturas

### Lectura en voz alta (TTS)
- **Voces modernas de Windows (OneCore + SAPI5)**: migrado `WindowsTtsService` en `TtsService.cs` de `System.Speech` a automatización COM (`SAPI.SpVoice` / `SAPI.SpObjectToken`) enumerando `Speech_OneCore\Voices\Tokens` y `Speech\Voices\Tokens` (`HKLM` y `HKCU`), permitiendo usar todas las voces instaladas en Windows (Pablo, Laura, Helena, David, etc.) y eliminando la dependencia `System.Speech` del `.csproj`.
- **Agrupación por idioma y eliminación de duplicados**: lectura del atributo `Language` de cada voz para agruparlas y filtrarlas por idioma (`TtsLanguages`), y normalización de nombres para evitar voces duplicadas con el sufijo `Desktop`.
- **Nuevas opciones en configuración de Voz**:
  - Selector de dispositivo de salida de audio (`TtsAudioOutputs`).
  - Pausa configurable entre párrafos (`0` a `1000 ms`, pasos de `100 ms`).
  - Avance automático de capítulo (`TtsAutoAdvanceChapter`).
  - Temporizador de apagado (*Sleep timer*: Desactivado, 15, 30, 60, 90, 120, 180, 240 minutos o al terminar el capítulo actual).
  - Resaltado opcional del párrafo activo (`TtsHighlightParagraph`, activado por defecto).
  - Seguimiento automático en modo scroll (`TtsAutoScroll`, evitando además que el re-renderizado devuelva el scroll al inicio del capítulo).
- **Interfaz del reproductor y diálogo de Voz**:
  - Panel de configuración ampliado a **580 px en 2 columnas** para visualizar todas las opciones a la vez sin desplazamiento vertical.
  - Sustituidos los iconos pequeños Unicode del reproductor flotante por iconos vectoriales (`PathIcon`) más grandes y nítidos, con icono dinámico Play/Pausa.

### Selección de texto, menú contextual y traducción en eBooks
- **Traducir selección desde el menú contextual**: sustituido el menú por defecto en `SelectableTextBlock` y `JustifiedParagraphControl` por un menú con **Copiar selección** y el submenú **Traducir** (*Google Translate*, *DeepL* y *Bing Translator*), que abre el navegador del sistema con el texto seleccionado y el idioma actual de la aplicación como destino.
- **Persistencia de selección al usar la barra de herramientas**: añadido `Focusable="False"` a los botones de las barras de eBook y preservación/restauración de la selección activa al re-renderizar la misma página/capítulo (p. ej. al abrir Notas, Índice o alternar subrayados), reseteándose únicamente al hacer clic sobre la propia selección, sobre la página (en modo paginado y scroll) o al cambiar de página/capítulo.
- **Activación automática de subrayados**: al aplicar un color o nota sobre una selección mientras *Mostrar/ocultar subrayados y notas* está desactivado, se activa automáticamente.

### Índice (TOC), pestañas y barras de herramientas
- **Cambio instantáneo entre pestañas de eBook con índice abierto**: caché de instancias `EpubReaderView` por pestaña (`EpubViewsHost` en `MainWindow`) para evitar destruir y reconstruir el `TreeView` del índice en cada cambio de pestaña.
- **Ancho del panel del índice**: eliminado el tope fijo de `500 px` (ampliado a `160–1600 px` según el ancho de ventana).
- **Navegación a subelementos del índice**: `EpubHtmlParser` conserva los atributos `id` / `name` (`AnchorIds`) de secciones, encabezados, párrafos y anclas; `GoToTocItem` navega a la página exacta en modo paginado o hace scroll al bloque correspondiente en modo scroll (con respaldo por título del subelemento).
- **Barra superior de eBook**:
  - Añadida `FontSizeLabel` dedicada con ancho fijo (`26 px`) para evitar que desaparezca ocasionalmente el tamaño del texto.
  - Reordenados los controles centrales: *Leer en voz alta* → *Opciones de eBook* → *Justificar* → *Tamaño de texto* → *Ancho de columna* → *Buscar* → *Pasar página con clic*, centrados entre el título del capítulo y los botones alineados a la derecha (*Filtro nocturno*, *Ajustes*, *Ayuda*, *Pantalla completa*).
- **Barra superior de Cómic**: movido el botón **Rotar 90°** (`↻`) justo después de **Auto-recortes** (`✂`).

### Ajustes → Cómic → Miniaturas
- Creada la nueva subsección **Miniaturas** entre **Efectos** y **Lupa**, moviendo allí las opciones de caché y tamaño de miniaturas desde **Precarga** (que conserva únicamente *Páginas a cachear*).
- Añadida la opción global **Mostrar carpetas con imágenes** (`ShowThumbFolders`, desactivada por defecto) con actualización en tiempo real sobre las pestañas abiertas y persistencia en SQLite.

---

## 2026-12-10 — Búsqueda, marcadores, notas, lectura por voz inicial y ajustes de sistema

- **eBook — Búsqueda y anotaciones**:
  - Búsqueda en todo el libro (`Ctrl+F`) con contador de resultados, navegación anterior/siguiente y sensibilidad a mayúsculas/minúsculas.
  - Marcadores de página (`Ctrl+D`), subrayado en múltiples colores (incluyendo rojo claro), notas sobre texto (diálogo modal) y botón para mostrar/ocultar subrayados y notas.
- **eBook — Lectura en voz alta (TTS) e interacción**:
  - Reproductor flotante movible desde la barra de título y panel de configuración autoajustado a los márgenes de pantalla.
  - Inicio de lectura desde el texto seleccionado y pausa automática al cambiar de página manualmente.
  - Botón en toolbar para habilitar o deshabilitar el paso de página con clic del ratón; primer clic sobre la página con selección activa deselecciona antes de pasar página.
- **Ajustes y Sistema**:
  - Nueva subsección **Ajustes → Cómic → Convertir** con valores por defecto globales para exportación a CBZ (formato, calidad, escalado, hilos, carpeta de destino y sufijo).
  - Nueva pestaña **Sistema** en Ajustes con gestión de asociación de archivos en Windows.
  - Opciones de **Logs** en **Otros** (ruta, tamaño actual y borrado).
  - Corregido bug en la navegación de subsecciones de Ajustes al pasar de *Convertir* a *eBook*.

---

## 2026-12-10 — Diálogos modales, gestión de biblioteca y restauración de ventana

- Convertidos a modales los diálogos de *Continuar lectura* y *Exportación completada* para bloquear la interacción con el teclado mientras están abiertos.
- Añadido botón para vaciar toda la biblioteca con confirmación previa.
- Guardado y restauración automática de posición, tamaño, estado maximizado y pantalla completa al cerrar y reabrir la aplicación.
- Al intentar abrir un archivo inexistente desde la biblioteca, muestra el error y ofrece eliminarlo de la biblioteca.

---

## 2026-12-10 — Cierre de pestañas con el botón central del ratón

- Cierre de pestañas mediante clic con el botón central del ratón.

---

## 2026-12-10 — Instancia única de la aplicación

- Implementada instancia única mediante *named pipes* (`SingleInstanceService`): al abrir otro archivo mientras la app está abierta, se abre en la instancia existente y trae la ventana al frente.

---

## 2026-12-10 — Licencia MIT y avisos de terceros

- Añadidos `LICENSE` (licencia MIT a nombre de Ivan Anton Albarracin) y `THIRD-PARTY-NOTICES.txt`.

---

## 2026-12-09 — Referencia a la web oficial

- Actualización de información de la página web oficial en la documentación.

---

## 2026-12-09 — Miniaturas de biblioteca, ayuda contextual y mejoras de interfaz

- 4 tamaños de miniaturas en biblioteca (*Pequeño*, *Normal*, *Grande*, *Extra Grande*) con almacenamiento de portadas a resolución 2×, ajuste por defecto en Apariencia y zoom rápido con `Ctrl++`, `Ctrl+-` y `Ctrl+rueda`.
- Tecla `F1` contextual: abre Ayuda en *Acerca de* desde la biblioteca y en *Navegación* desde el lector.
- Ignorado automático de entradas inválidas en `__MACOSX` al convertir/exportar cómics a CBZ.
- Opciones de eBook convertidas en panel flotante no modal con cierre al pulsar fuera y devolución del foco al lector.
- Reordenación de subsecciones de Ajustes y mejora del campo numérico de página en la barra de progreso.
- Añadido parámetro de línea de comandos `--reset` para restablecer los datos locales como instalación limpia.

---

## 2026-12-08 — Web promocional

- Creada la web promocional de LupasReader en `/web` y excluida del control de versiones en `.gitignore`.

---

## 2026-12-08 — Paginación de imágenes combinadas con texto en eBook

- Corregido el cálculo de altura en modo paginado de eBook cuando una página combina imágenes y texto, y ajustada la primera imagen de portada a página completa respetando márgenes.

---

## 2026-12-08 — Atajos rápidos (`E` y `J`) y mejoras visuales en biblioteca

- Añadido atajo `E` (Efectos en cómic / Opciones en eBook) y `J` (activar/desactivar justificado en eBook).
- Miniaturas de biblioteca adaptadas manteniendo proporción con bandas negras en portadas horizontales y corregido el recorte inferior al hacer scroll en la biblioteca.

---

## 2026-12-08 — Soporte de formatos CBT, FB2, Markdown y TXT

- Implementado soporte para libros y cómics en formatos `CBT`, `FB2` / `FB2.ZIP`, `Markdown` (`.md`) y `TXT`.
- Actualizado `README.md` con descripción, idiomas soportados, formatos, funcionalidades, stack tecnológico, atajos, ejecución/pruebas, compilación y carpeta personalizada de fuentes.

---

## 2026-12-08 — Lanzamiento inicial de LupasReader

- Lanzamiento inicial de **LupasReader** (.NET 8 + Avalonia UI 11 + SkiaSharp + SQLite):
  - Lector de cómics (`CBZ`, `CBR`, `CB7`, `PDF` y carpetas/imágenes) con vista simple, doble página y webtoon, modo manga, autorecorte de bordes, rotación, lupa, efectos en tiempo real (niveles automáticos, brillo, contraste, nitidez), filtro nocturno y exportación/conversión a CBZ.
  - Lector `EPUB` con modo scroll y paginado, índice, temas, tipografías, justificado personalizado, selección/copiado de texto y botones de color de ancho completo.
  - Biblioteca persistente en SQLite con pestañas múltiples, caché de miniaturas y precarga de páginas.
  - Interfaz localizada en 6 idiomas (`es`, `en`, `ca`, `fr`, `it`, `pt`).
