# LupasReader — Diseño Técnico Completo

> Documento generado a partir del análisis directo del código fuente actual en `src/LupasReader` y `tests/LupasReader.Tests` (`.NET 10.0`, Avalonia `11.2.3`, `CommunityToolkit.Mvvm 8.3.2`).
> Fecha de revisión: 2026-12-23.

---

## 1. Visión General y Stack Tecnológico

**LupasReader** es una aplicación de escritorio multiplataforma (con optimizaciones específicas para Windows en portapapeles, asociaciones de archivo, WinRT OCR y SAPI TTS) para lectura de **cómics** y **libros electrónicos**, que integra biblioteca jerárquica con colecciones y etiquetas, explorador de archivos con miniaturas, OCR local, traducción neuronal offline, diccionarios StarDict, síntesis de voz (TTS), vista guiada por viñetas, exportación a CBZ/EPUB/PDF/audio (WAV/MP3/M4B) y efectos de imagen en tiempo real por GPU.

### 1.1 Formatos Soportados

| Categoría | Formatos | Lector / Pipeline |
|---|---|---|
| Cómics comprimidos | `.cbz`, `.zip`, `.cbr`, `.rar`, `.cb7`, `.7z`, `.cbt`, `.tar` | `ZipComicSource`, `RarComicSource`, `SevenZipComicSource`, `TarComicSource` |
| Cómics en carpeta / PDF | Carpetas con imágenes, `.pdf` | `FolderComicSource`, `PdfComicSource` (`PDFtoImage`) |
| Cómics desde EPUB / Portapapeles | `.epub` detectado como *comic-like*, `clipboard://` | `EpubComicSource`, `ClipboardComicSource` |
| Imágenes soportadas | `.jpg`, `.jpeg`, `.png`, `.webp`, `.gif` | `SkiaSharp` (`SKCodec` / `SKBitmap`) |
| Libros electrónicos | `.epub`, `.fb2`, `.fb2.zip`, `.md`, `.markdown`, `.txt` | `EpubBook.OpenDocument` → `EpubReaderViewModel` |
| Metadatos de cómic | `ComicInfo.xml` | `ComicInfoParser` (`XmlReader` endurecido, límite 1 MiB) |
| Exportación de cómics | CBZ, EPUB 3 (fixed-layout), PDF 1.4 | `CbzExportService`, `EpubExportService`, `PdfExportService` |
| Exportación de audiolibros | WAV, MP3, M4B (con capítulos y portada) | `AudioExportService` + FFmpeg embebido/externo |
| Diccionarios / IA local | StarDict (`.ifo`/`.idx`/`.dict.dz`), PaddleOCR ONNX, Opus-MT / NLLB-200 ONNX, Piper VITS / Sherpa-ONNX | `DictionaryService`, `OnnxOcrService`, `OnnxTranslationService`, `SherpaTtsService` |

### 1.2 Configuración de Proyecto (`src/LupasReader/LupasReader.csproj`)

| Propiedad | Valor | Propósito |
|---|---|---|
| `OutputType` | `WinExe` | Aplicación de escritorio sin consola |
| `TargetFramework` | `net10.0` | Runtime .NET 10 |
| `Nullable` / `ImplicitUsings` | `enable` | Nullability estática y usings implícitos |
| `AllowUnsafeBlocks` | `true` | Procesado rápido de píxeles, DIB portapapeles, interop WinRT COM y OpenAL |
| `BuiltInComInteropSupport` | `true` | Interop COM para SAPI (`WindowsTtsService`) |
| `AvaloniaUseCompiledBindingsByDefault` | `true` | Bindings compilados en XAML con `x:DataType` |
| `InternalsVisibleTo` | `LupasReader.Tests` | Acceso a miembros internos desde xUnit |
| `EmbeddedResource` | `Assets/Tools/ffmpeg[.exe]` | Empaquetado opcional de FFmpeg si existe en compilación |

### 1.3 Dependencias NuGet Principales

| Paquete | Versión | Uso |
|---|---|---|
| `Avalonia` / `Avalonia.Desktop` / `Avalonia.Themes.Fluent` / `Avalonia.Fonts.Inter` / `Avalonia.Controls.ColorPicker` / `Avalonia.Skia` | `11.2.3` | Framework UI, tema Fluent, render Skia |
| `Avalonia.Controls.ItemsRepeater` | `11.1.5` | Virtualización en cuadrícula/detalle del Explorador |
| `CommunityToolkit.Mvvm` | `8.3.2` | `ObservableObject`, `[ObservableProperty]`, `[RelayCommand]` |
| `Microsoft.Data.Sqlite` | `11.0.1` | Acceso SQLite directo |
| `SQLitePCLRaw.lib.e_sqlite3` | `3.53.4.1-pre1` | Motor nativo `e_sqlite3` |
| `Microsoft.Extensions.DependencyInjection` | `11.0.1` | Contenedor DI raíz (todo Singletons) |
| `SharpCompress` | `0.50.12` | Archivos RAR, 7z, TAR (estándar y sólidos) |
| `PDFtoImage` | `5.0.0` | Renderizado PDF vía PDFium |
| `Microsoft.ML.OnnxRuntime.Managed` | `1.17.1` | Inferencia ONNX para OCR y Traducción |
| `Microsoft.ML.Tokenizers` | `1.0.2` | Tokenizador SentencePiece BPE (`LlamaTokenizer`) para NLLB-200 |
| `org.k2fsa.sherpa.onnx` | `[1.12.0, 2.0.0)` | Síntesis TTS offline neuronal (Piper/VITS) |
| `Silk.NET.OpenAL` / `Silk.NET.OpenAL.Soft.Native` | `2.22.0` / `1.23.1` | Reproducción de audio PCM16 para Sherpa-ONNX |
| `Tmds.DBus.Protocol` | `0.21.3` | Integración de escritorio Linux (DBus / Avalonia) |

---

## 2. Estructura de la Solución y Arquitectura en Capas

```text
lupasReader/
├─ LupasReader.sln
├─ src/LupasReader/
│  ├─ Program.cs                     # Punto de entrada e instancia única (Mutex + Pipe IPC)
│  ├─ App.axaml(.cs)                 # Composition Root DI, temas Dark/Light, ciclo de vida
│  ├─ Styles/AppStyles.axaml         # Estilos globales de aplicación
│  ├─ Assets/Locales/{ca,en,es,fr,it,pt}.json  # 6 idiomas (798 claves cada uno)
│  ├─ Models/                        # POCOs, enums, settings, SharedBitmap, shortcuts
│  ├─ Data/                          # AppDatabase + 8 repositorios SQLite
│  ├─ Controls/                      # ComicCanvasControl, WebtoonPageControl, JustifiedParagraphControl, ColorSwatchButton
│  ├─ Services/
│  │  ├─ Sources/                    # IComicSource y 12 implementaciones/helpers
│  │  ├─ Epub/                       # Parsers (EPUB/FB2/MD/TXT), CSS, HTML, paginación, TTS, OpenAL, AudioExport, StarDict
│  │  ├─ Ocr/                        # HybridOcrService, WindowsOcrService, OnnxOcrService, postprocesado, catálogo
│  │  ├─ Translation/                # OnnxTranslationService, SentencePieceUnigramTokenizer, catálogo
│  │  └─ *.cs                        # Caché, imagen, paneles, exportación, backup, plugins, plataforma, atajos, foco, i18n, log
│  ├─ ViewModels/                    # 14 ViewModels MVVM (Main, Tab, Library, Explorer, Reader, Epub, Settings, diálogos)
│  └─ Views/                         # 12 vistas/diálogos/paneles AXAML + code-behind
├─ tests/LupasReader.Tests/          # 25 archivos de test (245 casos xUnit / Avalonia.Headless.XUnit)
├─ docs/                             # Documentación técnica y de auditoría
└─ *.bat                             # Scripts de build, publish portable y descarga de modelos/voces/diccionarios
```

### 2.1 Diagrama de Capas

```mermaid
flowchart TB
  subgraph UI["Presentación (Avalonia AXAML + Code-Behind)"]
    MWV["MainWindow (.axaml/.cs)"]
    VIEWS["LibraryView / ExplorerView / ReaderView / EpubReaderView"]
    DLGS["SettingsDrawerView / HelpDialog / ExportDialog / BatchExportDialog / AudioExportWindow / ComicEffectsPanel"]
    CTRL["Controles: ComicCanvasControl, WebtoonPageControl, JustifiedParagraphControl, ColorSwatchButton"]
  end

  subgraph VM["ViewModels (CommunityToolkit.Mvvm)"]
    MWVM["MainWindowViewModel & TabViewModel"]
    LIBVM["LibraryViewModel"]
    EXPVM["ExplorerViewModel"]
    RVM["ReaderViewModel & ComicEffectsViewModel"]
    EVM["EpubReaderViewModel & TranslationWindowViewModel"]
    CFGVM["SettingsViewModel / HelpDialogViewModel / Export VMs"]
  end

  subgraph SVC["Servicios de Dominio, IA y Audio"]
    SRC["Sources (IComicSource: Zip, SharpCompress, Pdf, Folder, Epub, Clipboard)"]
    IMG["PageCacheManager, ImageProcessingService, ComicPanelDetectorService"]
    EXP["Cbz/Epub/PdfExportService & AudioExportService (FFmpeg)"]
    EPUBS["EpubBook, Fb2/Markdown/Text Parsers, Css/Html Parser, Hyphenator, FontService, CoverRenderer"]
    AI["HybridOcrService (WinRT/ONNX) & OnnxTranslationService (Opus-MT/NLLB-200)"]
    TTS["CompositeTtsService (SAPI/Sherpa-ONNX) + OpenAlAudioPlayer + StarDictService"]
    INFRA["LocalizationService, ShortcutService, HiddenControlFocusGuard, PluginDownloadService, LibraryBackupService, LogService"]
  end

  subgraph DATA["Persistencia (SQLite)"]
    DB["AppDatabase (WAL, 14 tablas)"]
    REPOS["8 Repositorios: Settings, Library, ThumbnailCache, Session, EbookAnnotation, EffectPreset, Explorer, Shortcut"]
  end

  subgraph OS["Sistema Operativo y Motores Nativos"]
    SQL["e_sqlite3"]
    SKIA["SkiaSharp / PDFium"]
    ORT["ONNX Runtime / Sherpa-ONNX / OpenAL Soft"]
    WIN["Win32 / WinRT COM / Registry / Named Pipes / Mutex"]
  end

  UI --> VM
  CTRL --> IMG
  VM --> SVC
  VM --> DATA
  SVC --> DATA
  DATA --> SQL
  IMG --> SKIA
  SRC --> SKIA
  AI --> ORT
  TTS --> ORT
  INFRA --> WIN
  TTS --> WIN
```

---

## 3. Arranque, Inyección de Dependencias e Instancia Única

### 3.1 Secuencia de Arranque (`Program.cs` y `App.axaml.cs`)

```mermaid
sequenceDiagram
  participant OS as SO / Usuario
  participant P as Program.Main
  participant IPC as SingleInstanceService
  participant APP as App.OnFrameworkInitializationCompleted
  participant DI as ServiceProvider (28 Singletons)
  participant MW as MainWindow / MainWindowViewModel

  OS->>P: Ejecuta LupasReader.exe [ruta|--reset]
  P->>IPC: Acquire() ("Local\LupasReader_SingleInstance_<sha256_12>")
  alt Instancia secundaria
    P->>OS: AllowPrimaryInstanceForeground()
    P->>IPC: Envía ruta o "__ACTIVATE__" por Named Pipe
    P-->>OS: Sale inmediatamente
  else Instancia primaria
    P->>APP: StartWithClassicDesktopLifetime(args)
    opt args == ["--reset"]
      APP->>APP: AppDatabase.DeleteDatabaseFiles()
    end
    APP->>DI: ConfigureServices() (Data, Services, ViewModels)
    APP->>APP: Suscribe UnhandledException y UnobservedTaskException → LogService
    APP->>APP: ApplyTheme(settings.Theme)
    APP-->>APP: Task.Run(() => thumbCacheRepo.PurgeOrphansNotInLibrary())
    APP->>MW: Crea MainWindow(vm, settings) y suscribe ThemeApplyRequested
    APP->>IPC: StartListening(callback → Dispatcher.UIThread.Post → OpenComicAsync)
    APP->>MW: _ = vm.InitializeSessionAsync(initialFile)
  end
```

### 3.2 Registro del Contenedor DI (`App.axaml.cs:114-147`)

Las **28 registraciones** del contenedor raíz son **Singletons** (no se usan `Scoped` ni `Transient`):

- **Datos (10):** `AppDatabase`, `SettingsRepository`, `LibraryRepository`, `ThumbnailCacheRepository`, `SessionRepository`, `EbookAnnotationRepository`, `EffectPresetRepository`, `ExplorerRepository`, `ShortcutRepository`, `AppSettings` (factory vía `SettingsRepository.Load()`).
- **Servicios (11):** `LogService`, `ITtsService` (`TtsServiceFactory.Create()`), `HybridOcrService` + `IOcrService` (redirigido al mismo singleton), `ITranslationService` (`OnnxTranslationService`), `DictionaryService`, `LocalizationService`, `ShortcutService`, `ImageProcessingService`, `ExplorerCoverService`, `CbzExportService`, `EpubExportService`, `PdfExportService`. *(Nota: `LibraryBackupService` no está en DI; se instancia directamente en `MainWindowViewModel`.)*
- **ViewModels (7):** `LibraryViewModel`, `ExplorerViewModel`, `SettingsViewModel`, `HelpDialogViewModel`, `ExportDialogViewModel`, `BatchExportViewModel`, `MainWindowViewModel`.

### 3.3 Temas y Cierre
- `App.axaml` define `ThemeDictionaries` gemelos (`Dark` y `Light`) con **21 `SolidColorBrush`** semánticos, más `FluentTheme`, `ColorPicker` y `Styles/AppStyles.axaml`.
- En `desktop.ShutdownRequested`, se dispone `Program.SingleInstance`, se dispone `ITranslationService` y se invoca `vm.SaveAllOnShutdown()`.

---

## 4. Capa de Datos y Persistencia SQLite

### 4.1 `AppDatabase` (`src/LupasReader/Data/AppDatabase.cs`)
- **Ubicación por defecto:** `%APPDATA%/LupasReader/lupas_reader.db`.
- **Cadena de conexión:** `Mode=ReadWriteCreate; Cache=Shared`.
- **PRAGMAs:** `PRAGMA busy_timeout=5000;` en cada conexión abierta (`CreateConnection()`), y `PRAGMA journal_mode=WAL;` en `Initialize()`. `PRAGMA foreign_keys` **no** está activado; la integridad referencial se mantiene en C#.
- **Migraciones idempotentes:** `EnsureColumnExists` (basado en `PRAGMA table_info(...)`) añade columnas evolutivas a `Library` (`MetadataJson`, `EbookSettingsJson`, `IsFavorite`, `ReadingState`, `CollectionId`) y `SessionTabs` (`AddToLibrary`). `MigrateLibraryCollectionsIfNeeded` reconstruye transaccionalmente `LibraryCollections` eliminando el antiguo `UNIQUE(Name)` global para añadir `ParentCollectionId` y el índice único jerárquico.
- **Modelo de concurrencia:** cada repositorio mantiene su propio `private readonly object _lock = new();` (no existe un lock compartido entre repositorios ni con `CompactDatabase()` o `LibraryBackupService`).

### 4.2 Esquema Completo (14 Tablas + 2 Índices Explícitos)

| # | Tabla | Columnas clave | Índices / Restricciones |
|---|---|---|---|
| 1 | `Settings` | `Key TEXT PK`, `Value TEXT NOT NULL` | Clave-valor para 130 propiedades de `AppSettings` (`ViewMode` bajo `"DefaultViewMode"`) |
| 2 | `Library` | `FilePath TEXT PK`, `CurrentPage`, `TotalPages`, `CoverBlob`, `ImageSettingsJson`, `EbookSettingsJson`, `MetadataJson`, `IsFavorite`, `ReadingState`, `CollectionId`, `LastOpenedUtc` | `PK(FilePath)` |
| 3 | `LibraryCollections` | `Id INT PK AI`, `Name TEXT COLLATE NOCASE`, `ParentCollectionId INT NULL`, `CustomCoverBlob`, `CreatedUtc`, `UpdatedUtc` | `UX_LibraryCollections_Parent_Name` en `(COALESCE(ParentCollectionId, 0), Name COLLATE NOCASE)` |
| 4 | `LibraryTags` | `Id INT PK AI`, `Name TEXT UNIQUE COLLATE NOCASE` | Único insensible a mayúsculas |
| 5 | `LibraryItemTags` | `FilePath TEXT`, `TagId INT` | `PK(FilePath, TagId)` |
| 6 | `SessionTabs` | `Id INT PK AI`, `OrderIndex`, `FilePath`, `CurrentPage`, `IsActive`, `AddToLibrary` | Restauración perezosa de pestañas |
| 7 | `ThumbnailCache` | `FilePath`, `PageIndex`, `ThumbBlob` | `PK(FilePath, PageIndex)` |
| 8 | `EbookBookmarks` | `Id INT PK AI`, `FilePath`, `ChapterIndex`, `PageInChapter`, `Title`, `CreatedUtc` | Marcadores de libro |
| 9 | `ComicBookmarks` | `Id INT PK AI`, `FilePath`, `PageIndex`, `Title`, `CreatedUtc` | Marcadores de cómic |
| 10 | `EffectPresets` | `Id INT PK AI`, `Name TEXT UNIQUE COLLATE NOCASE`, `SettingsJson`, `UpdatedUtc` | Preajustes de filtros de imagen |
| 11 | `EbookHighlights` | `Id INT PK AI`, `FilePath`, `ChapterIndex`, `BlockIndex`, `StartChar`, `EndChar`, `ColorHex`, `SelectedText`, `Note`, `CreatedUtc` | Subrayados y notas de libro |
| 12 | `ExplorerCovers` | `FilePath TEXT PK`, `FolderPath`, `FileSize`, `ModifiedTicks`, `CoverBlob`, `UpdatedUtc` | `IX_ExplorerCovers_Folder(FolderPath)` |
| 13 | `ExplorerBookmarks` | `Id INT PK AI`, `FolderPath TEXT UNIQUE COLLATE NOCASE`, `Comment`, `CreatedUtc` | Carpetas favoritas |
| 14 | `Shortcuts` | `ActionId`, `Slot`, `Key`, `Modifiers` | `PK(ActionId, Slot)` |

### 4.3 Repositorios y Persistencia de Configuración
- **`SettingsRepository`**: mapea 1:1 las 130 propiedades de `AppSettings`. El modo de apertura por defecto de cómics nuevos se persiste bajo la clave dedicada `"DefaultViewMode"` (evitando colisión con claves heredadas `"ViewMode"`). `PrecachePages` admite rango `0..200`.
- **`LibraryRepository`**: mapeo reutilizado entre `GetAll()` (ligero, sin `CoverBlob`) y `GetByPath()`. Soporta operaciones CRUD de obras, colecciones jerárquicas, etiquetas, estados de lectura, `GetCoveredPaths()`, `DeleteCollection` y `DeleteCollectionWithContents`.
- **`ThumbnailCacheRepository`**: almacena JPEG `310×438` (q80) para tiras de miniaturas de cómic y ofrece `PurgeOrphansNotInLibrary()`.
- **`EbookAnnotationRepository`**: gestiona `EbookBookmarks`, `ComicBookmarks` y `EbookHighlights`.
- **`ExplorerRepository`**: caché de portadas indexada por `(FilePath, FileSize, ModifiedTicks)` con escape de comodines `%`/`_` en borrados por prefijo `LIKE`, más `ExplorerBookmarks`.
- **`SessionRepository`**, **`EffectPresetRepository`**, **`ShortcutRepository`**: persistencia atómica de pestañas, presets de imagen y atajos personalizados.

---

## 5. Shell, Pestañas, Enrutado de Teclado y Gestión de Foco

### 5.1 Shell (`MainWindow.axaml/.cs`, `MainWindowViewModel`, `TabViewModel`)
- **Chrome propio:** `ExtendClientAreaToDecorationsHint="True"`, `ExtendClientAreaChromeHints="NoChrome"`, barra de título de 32 px (`Row 0`) con arrastre (`BeginMoveDrag`), doble clic para maximizar y botones minimizar/maximizar/cerrar. `OffScreenMargin` ajusta `RootPanel.Margin` al maximizar.
- **Pestañas (`TabViewModel`):** 5 estados mutuamente excluyentes:
  1. `Library` (por defecto)
  2. `Pending` (`PendingPath` / `explorer://...` — restauración perezosa)
  3. `Reader` (`ReaderViewModel` — cómics)
  4. `EpubReader` (`EpubReaderViewModel` — libros)
  5. `Explorer` (referencia al singleton `ExplorerViewModel`)
- **Alojamiento de vistas (`Row 2`):**
  - `LibraryView`, `ReaderView` y `ExplorerView` son instancias únicas compartidas alternadas mediante `IsVisible`.
  - `EpubReaderView` se **cachea por pestaña** en `MainWindow._epubViews` (`Dictionary<EpubReaderViewModel, EpubReaderView>`) dentro de `EpubViewsHost`, preservando el DOM/scroll entre cambios de pestaña y limpiándose al cerrar.
- **Ciclo de sesión:** `InitializeSessionAsync` crea pestañas en estado `Pending`; solo la activa se materializa de inmediato (`MaterializePendingTabAsync`, protegida por `_materializingTabs`). Las pestañas inactivas se materializan al activarlas (`ActivateTab`). Los cómics de portapapeles (`clipboard://`) se excluyen de biblioteca y sesión.
- **Drag & Drop del SO:** registrado en `MainWindow` (`DragOverEvent` / `DropEvent`), abre archivos o carpetas vía `OpenComicAsync(..., openInNewTabIfReading: true)`.
- **Orden de overlays/modales (`RootPanel`):** `Grid` principal → Toast global → Diálogo Importar Biblioteca → `SettingsDrawerView` + Backdrop → Diálogo Continuar → Diálogo Cómic Adyacente → `ExportDialog` → `BatchExportDialog` → `BatchProgressPanel` (no modal, `ZIndex="55"`, arrastrable/redimensionable) → `HelpDialog` → Alerta → Archivo faltante → Limpiar Biblioteca → Overlay de carga → Filtro nocturno (`#ff8c00`, `IsHitTestVisible="False"`).

### 5.2 Atajos de Teclado (`ShortcutService`)
- **46 acciones** repartidas en **5 categorías** (`Navigation`, `View & Zoom`, `Image`, `General`, `Library / Explorer`) con ámbitos `[Flags] ShortcutScope`.
- Detección de conflictos sensible al ámbito (`FindConflict`, `ReplaceConflict`, `SwapConflict`).
- Editor interactivo alojado en **`HelpDialog` / `HelpDialogViewModel`** (pestañas 0–4) con captura en vivo, banner de conflicto y restablecimiento por acción o global.

### 5.3 Protección Global de Foco (`HiddenControlFocusGuard`)
- Registra un class handler sobre `Visual.IsVisibleProperty.Changed`.
- Cuando cualquier panel flotante/modal/visual se oculta y `FocusManager.GetFocusedElement()` deja de ser `IsEffectivelyVisible`, ejecuta `ClearFocus()` síncronamente y programa la restauración de foco a prioridad `DispatcherPriority.Input` mediante `ConditionalWeakTable<TopLevel, Action>`.
- `MainWindow.FocusActiveView()` devuelve el foco en orden de prioridad al modal global visible o a la vista principal activa (`ReaderView.FocusReadingSurface()`, `EpubReaderView.FocusReadingSurface()`, `ExplorerView`, `LibraryView`).
- **Caso Webtoon:** `ReaderView.FocusReadingSurface()` enfoca el propio `ReaderView` (no `WebtoonScroll`) para que `ScrollViewer` no intercepte las teclas de navegación antes del scroll suavizado de `MainWindow.OnKeyDown`.
- `MainWindow` mantiene además una red de seguridad en `Tunnel` sobre `KeyDownEvent` (`IsFocusTrappedInHiddenControl`).

---

## 6. Subsistema Biblioteca (`LibraryViewModel` y `LibraryView`)

- **Binding:** `LibraryView.axaml` usa `x:DataType="vm:MainWindowViewModel"` (accede a `Library.*` para datos y a comandos globales de backup/tema/ajustes directamente en `MainWindowViewModel`).
- **Virtualización:** `ScrollViewer` → `ItemsControl` con `VirtualizingStackPanel` enlazado a `DisplayRows` (`ObservableCollection<List<ViewModelBase>>`), re-agrupado por `ColumnsPerRow` calculado dinámicamente en `ComputeColumnsPerRow(...)`.
- **Índices precomputados de colecciones (`RebuildCollectionIndexes`):**
  - `_collectionsById`, `_childCollectionsByParent` (orden natural), `_rootCollections`,
  - `_descendantCollectionIds` (BFS con guarda contra ciclos),
  - `_subtreeItemCounts` (recorrido ascendente con guarda de ciclos),
  - `_coveredEntryPathsByCollection` (entradas directas con portada).
- **Filtros y ordenación:** búsqueda textual (sin debounce) sobre título, ruta, etiquetas, ancestros y `ComicMetadata`; orden por Reciente / Título natural / Progreso; filtro por estado (`Todos`, `No leído`, `Leyendo`, `Leído`), favoritos y etiqueta.
- **Portadas y selector:**
  - `LibraryCardViewModel`: decodificación lazy a ancho `600` en `Task.Run`; `Uniform` en apaisadas y `UniformToFill` en verticales.
  - `LibraryCollectionCardViewModel`: portada personalizada (`600 px`) o collage 2×2 automático (`260 px` × 4) priorizando subcolecciones directas, obras directas y descendientes.
  - `LibraryCoverPickerItemViewModel`: carga lazy con `SemaphoreSlim(4, 4)` a ancho `210 px` en filas virtualizadas de 3 columnas.
- **Multiselección y borrado múltiple:** `Ctrl`/`Shift` clic y teclado; el menú contextual se suprime en selecciones mixtas (obras + colecciones). El borrado múltiple no destructivo calcula el padre efectivo resultante y borra de mayor a menor profundidad; el borrado con contenido deduplica selecciones anidadas (`FilterTopLevelSelectedCollections`) y usa confirmación en **2 pasos**.
- **Drag-and-drop interno:** implementado con captura de puntero (umbral `7 px`), badge fantasma en `DragOverlayCanvas`, hit-testing por `GetVisualsAt`, auto-scroll en bordes (`DispatcherTimer` 25 ms, zona `44 px`, paso `14 px`) y prevención de ciclos.
- **Navegación por teclado (`BringItemIntoView`):** fast-paths para primero, ya materializado y último; para filas intermedias virtualizadas deriva la altura real de fila mediante `ComputeEstimatedRowHeight(...)` y refina con segunda pasada en `DispatcherPriority.Loaded`.
- **Metadatos y backup:** modal de metadatos en modo solo lectura; edición de etiquetas, favoritos, estado y nombre/portada de colección. Backup/restore JSON v1 delegado a `MainWindowViewModel` → `LibraryBackupService` (exportación atómica `.tmp` + `File.Move`, importación transaccional en modo fusión o reemplazo y regeneración asíncrona de portadas).

---

## 7. Subsistema Explorador (`ExplorerViewModel` y `ExplorerView`)

- **Navegación y vistas duales:** pilas `_backStack`/`_forwardStack`, recuerdo de última carpeta por unidad (`ExplorerDrivePathsJson`), barra de ruta editable y accesos directos (`Desktop`, `Documents`, `Downloads` + hasta 3 carpetas de la biblioteca). Alterna entre:
  - **Cuadrícula (`IsDetailView == false`):** `ItemsRepeater` con `UniformGridLayout`.
  - **Detalle (`IsDetailView == true`):** `ItemsRepeater` con `StackLayout`, 8 escalas (`0.75..4.0`), columnas redimensionables sincronizadas horizontalmente con cabecera y vista previa en carpeta desde escala índice 4.
- **Caché de pertenencia a biblioteca:** `_cachedLibraryMap` (`OrdinalIgnoreCase` bajo `_libraryCacheLock`) invalidado en `Library.LibraryRefreshed` y tras añadir desde el Explorador.
- **Enumeración y watcher incremental:**
  - `LoadDirectoryContents` y `LoadDirectoryFiles` usan contadores monótonos (`_folderLoadGen`, `_fileLoadGen`) para descartar resultados obsoletos.
  - `FileSystemWatcher` (`IncludeSubdirectories = false`) suscrito a `Created`, `Deleted`, `Renamed`, `Error` con cola `ConcurrentQueue` y debounce de `350 ms` (`DispatcherTimer`); si supera `50` eventos o hay `Error`, recarga completa.
- **Búsqueda, filtros y ordenación:** búsqueda debounced (`180 ms`) sobre `Files` y `FilteredFolders`; 5 filtros de extensión delegados a `ExplorerCoverService.IsFilterMatch`; orden natural por nombre, fecha o tamaño.
- **Workers paralelos priorizados por viewport:**
  - Portadas de archivo: fase 1 consulta SQLite (`GetCover`); fase 2 levanta `Clamp(ProcessorCount/2, 2, 4)` workers drenando `_priorityQueue` (alimentada por `EffectiveViewportChanged`) antes que `fallbackQueue`.
  - Previsualizaciones 2×2 de carpetas: `Min(Clamp(ProcessorCount/2, 2, 3), folders.Count)` workers priorizados por viewport decodificando hasta 4 archivos a ancho `260 px`.
  - Escrituras SQLite serializadas mediante `lock (_lock)` en `ExplorerRepository.UpsertCover`.
- **Type-ahead:** selección incremental acento- e insensible a mayúsculas (`CompareOptions.IgnoreCase | IgnoreNonSpace`) con timeout `900 ms` y ciclado por carácter repetido.

---

## 8. Lector de Cómics (`ReaderViewModel`, `ReaderView`, `ComicCanvasControl`, `WebtoonPageControl`)

### 8.1 Fuentes de Cómic (`Services/Sources/`)
- **`IComicSource : IDisposable`:** `FilePath`, `Pages`, `Chapters`, `Metadata`, `IsSolidStream`, `ComicInfoRelativePath`, `GetComicInfoXmlBytes()`, `GetPageBytesAsync`, `DecodePageAsync`, `GetPageInfoAsync`.
- **`ComicSourceFactory`:** detecta carpetas → `.epub` (*comic-like*) → magic bytes (ZIP, RAR, 7z, PDF, TAR en offset 257) → fallback por extensión.
- **`ZipComicSource`:** `FileStream` + `ZipArchive` serializado con `SemaphoreSlim _ioLock(1, 1)` y `TryFinalizeDispose()` no bloqueante (`_ioLock.Wait(0)`).
- **`SharpCompressComicSource` (`Rar`/`7z`/`Tar`):** diccionario O(1) `_entriesByKey` para no sólidos; para sólidos lanza lector secuencial en segundo plano que alimenta `_solidCache` (tope FIFO 256 MB) con `_solidWaiters` (`_bgFinished` + `WaitAsync(ct)`) y re-extracción en páginas evictadas. `TryFinalizeDispose()` no bloqueante.
- **`PdfComicSource`:** `FileStream` abierto + `PDFtoImage` (`leaveOpen: true`), DPI 144 acotado a máx `2800 px` (mín 72 DPI) bajo `_renderLock`, con `TryFinalizeDispose()` no bloqueante.
- **`FolderComicSource`, `EpubComicSource`, `ClipboardComicSource`:** lectura de carpetas recursiva con `NaturalSortComparer`, wrapper sobre `EpubBook.ComicImageEntries` y fuente efímera en memoria `clipboard://`.

### 8.2 Caché de Páginas y Procesado de Imagen
- **`SharedBitmap`:** wrapper con conteo de referencias atómico (`Interlocked`, `_refCount` inicial 1 en caché; consumidores adquieren `+1` con `TryAddRef()` y liberan con `Release()`).
- **`PageCacheManager`:** diccionarios `_rawBitmaps` y `_processedBitmaps` (`AutoLevels`/`AutoCrop`) con semáforo de decodificación de 2 ranuras. `StartPrecache` evicta fuera de `[current - 10, current + ahead + 5]` (`ahead` en `0..200`), espera `250 ms` y decodifica delante y 5 detrás.
- **`ImageProcessingService`:**
  - Tiempo real: `ApplyAutoLevels` (recorte histograma 0.5% por canal), `ApplyAutoCrop` (muestreo de fondo en 3 esquinas, umbral 15), `BuildColorFilter` (brillo/contraste, nivel de negro/exposición, LUT gamma, temperatura Kelvin, saturación, escala de grises limpia, papel cálido, inversión).
  - Miniaturas/portadas: `CreateCoverJpeg` (`540×720`), `CreateThumbnail` (`310×438` JPEG q80 en `ThumbnailCacheRepository`).
  - Exportación: `ProcessForExport` (decode → BGRA8888 → AutoLevels → AutoCrop → rotación global → resize CatmullRom → `SKColorFilter` → convolución 3×3 nitidez → WebP/PNG/JPG).

### 8.3 Pipeline de Renderizado GPU y Modos de Lectura
- **`ComicCanvasControl` (`ICustomDrawOperation`):** adquiere refs de `SharedBitmap` en `ComicDrawOperation`, renderiza vía `ISkiaSharpApiLeaseFeature` con `CreateFilteredPaintStatic` (reutilizado por `WebtoonPageControl`) y `DrawBitmapWithSampling` (zero-copy `PeekPixels()` → `SKImage.FromPixels`). Soporta zoom (`0.25..4.0` × escala base), pan con arrastre y clamp, clic para pasar página (35%/35%, invertido en manga), doble tap `1×`/`2×`, lupa circular (tamaño `220..660 px`, zoom `1.5×..8.0×`) y overlay OCR.
- **`WebtoonPageControl` (`ICustomDrawOperation`):** renderiza cada página Webtoon en Skia GPU con el mismo `CreateFilteredPaintStatic` que Simple/Doble, refrescado en vivo vía `WebtoonEffectsRevision`. `WebtoonScroll.Background` enlazado a `ReaderBgColor`. Scroll suavizado por decaimiento exponencial en `TopLevel.RequestAnimationFrame`.
- **Modos (`ViewMode`):** `Single`, `Double` (panorámicas `width/height > 1.45` solas, `DoubleCoverOffset`, `MangaMode` RTL) y `Webtoon`. El modo por defecto global proviene de `DefaultViewMode` (`Single`) y cada cómic persiste su propio `ComicImage.ViewMode` (preservado incluso en `ResetComicEffects`).
- **Vista Guiada (`ComicPanelDetectorService`):**
  - Detección en `Task.Run` (pin de `SharedBitmap` + `_panelDetectCts`) cacheada en LRU de **32 entradas** `(Page, Manga, AutoLevels, AutoCrop)`.
  - Algoritmo: downsample a `1200 px` → luma BT.601 → polaridad de canalón por mediana de bordes → imagen integral → máscara adaptativa (Sobel + umbral global + media local) → BFS flood-fill de canalones → CCL → fallback por valles de proyección → split de componentes puenteadas → merge de solapamientos (`>= 72%`) → orden jerárquico guillotina (LTR/RTL).
  - Animación de encuadre `180 ms` cubic ease-out (`DispatcherTimer` 16 ms), OCR de 2 pasadas con limpieza de bocadillos, traducción opcional y Auto-TTS secuencial con resaltado de cajas de texto.
- **Persistencia:** progreso con debounce `500 ms` (`ScheduleSaveProgress` → `SaveProgressNow`), ajustes de imagen con debounce `400 ms` (flush inmediato en `SaveProgressNow`/`Dispose`). `UpdateHighlights()` opera en O(1) rastreando índices anteriores y búsqueda binaria para capítulos.

---

## 9. Lector de Libros Electrónicos (`EpubReaderViewModel`, `EpubReaderView`, `JustifiedParagraphControl`)

### 9.1 Parsers y Modelo Interno de Bloques
`EpubBook.OpenDocument` despacha a:
- **`EpubBook.Open` (`.epub`):** ZIP + `_entryMap`, `container.xml` → OPF (`metadata`, `manifest`, `spine`), portada por prioridad (`cover-image` → `meta cover` → nombre → primera imagen), TOC por prioridad (`nav` EPUB 3 → `toc.ncx` EPUB 2 → spine), detección `DetectComicLike`, caché de texto CSS y lectura bajo demanda por capítulo.
- **`Fb2Parser` (`.fb2`, `.fb2.zip`):** XML con fallback `CodePages` (p. ej. `windows-1251`), decodificación de `<binary>` Base64 y secciones anidadas como capítulos/TOC.
- **`MarkdownBookParser` (`.md`, `.markdown`):** comentarios HTML, bloques HTML (delegados a `EpubHtmlParser`), código cercado, encabezados ATX/Setext, divisores, imágenes, citas, listas, tablas GFM (alineación y `\|`) e inlines; división por H1 (≥2), H2 (≥2) o capítulo único.
- **`TextBookParser` (`.txt`):** detección de encabezados (`Capítulo`/`Chapter`/`Parte`/`Prólogo`/`Epílogo`, etc.) o partición en bloques de 80 párrafos.

Modelo unificado: `EpubContentBlock(Kind, Inlines, ImagePath, AltText, ContinuesOnNextPage, AnchorIds, TableRows, ContinuesFromPreviousPage, Style)` y `EpubInlineSpan(Text, Bold, Italic, Code, Underline, ColorHex, BackgroundHex, Strikethrough, SmallCaps, FontScale, LinkHref, IsFootnoteRef, IsSuperscript)`.

### 9.2 CSS, HTML, Paginación, Silabeo y Portadas
- **`EpubCssParser` + `EpubContrastHelper`:** selectores simples y de 2 partes (descendiente/hijo), especificidad `(id:100, class:10, tag:1)`, herencia de cajas de contenedor, unidades `px/pt/em/rem/%`, colores nombrados/hex/`rgb(a)` y adaptación de contraste WCAG 2.1 (ratio mínimo `3.5`).
- **`EpubHtmlParser`:** parseo XHTML (`DtdProcessing.Ignore`) con fallback `SanitizeHtmlToXml` y regex; detección/extracción de notas al pie. **`PaginateBlocks`** usa medición real de UI (`EpubReaderView.MeasurePageHeight`), búsqueda binaria para dividir párrafos y tablas (repitiendo cabecera) y prevención de viudas/huérfanas.
- **`EpubHyphenator`:** caché por idioma (`es`, `ca`, `fr`, `it`, `pt`, `en`), patrones estilo Liang para inglés y silabación vocálica/consonántica para lenguas romances.
- **`EpubFontService` / `EpubCoverRenderer`:** 3 presets (`serif`/`sans`/`mono`), fuentes portables `.ttf`/`.otf` en `<exe>/fonts` y `%AppData%/LupasReader/fonts`, fuentes del sistema y renderizado de portada `540×720` JPEG (q88) con Skia.

### 9.3 Renderizado, Tablas, Tipografía e Interactividad
- **`JustifiedParagraphControl` (`1.029` líneas):** control Avalonia basado en `TextLayout` (Skia/HarfBuzz). Compone palabras individuales con estilos `ValueSpan<TextRunProperties>`, superíndices, guiones visuales de silabeo, justificación con tope por espacio (`0.4 * width`), hit-testing, resaltado de búsqueda/notas/selección, enlaces clicables y **rastreador TTS animado** (`140 ms` ease-out cubic, marca lateral y atenuación de texto leído).
- **Agrupación selectiva:** cuando no hay justificación, sangría, CSS editorial, enlaces, búsqueda, resaltados ni TTS activo, se agrupa texto consecutivo en un `SelectableTextBlock` para selección entre párrafos.
- **Tablas (`BuildTableControl` + `ComputeTableColumnWidths` + `TableCellTextBlock`):** reparto de anchos proporcional a `sqrt(maxLen)` preservando ≥60% para columnas anchas; `TableCellTextBlock` añade `+2 px` horizontal, `+1 px` de altura techo y `PositiveInfinity` en `ArrangeOverride` para evitar recorte vertical por redondeo DPI (`1.0×..2.0×`).
- **Tipografía global y por libro:** modo `Scroll`/`Paginated`, temas (`Dark`/`Light`/`Sepia`/`Custom`), fuente, **negrita global (`SemiBold` en cuerpo, `Bold` en H3/cabeceras de tabla)**, justificación, tamaño `12–36`, interlineado `1.2–2.4`, ancho de columna, márgenes, espaciado entre párrafos, sangría de primera línea, silabeo, viudas/huérfanas y respeto de CSS editorial.
- **Funciones interactivas:** panel lateral redimensionable (TOC jerárquico + Marcadores/Subrayados con padding inferior de scroll), búsqueda `Ctrl+F`, popup de notas al pie con pila de saltos (`_jumpHistory`, `XButton1`), menú contextual con traducción local ONNX (`TranslationPanel` / `TranslationWindowViewModel`) y web, diccionario StarDict y reproductor/ajustes TTS con temporizador de sueño y lectura en segundo plano.

---

## 10. Subsistemas de IA Local, Audio/TTS, Exportación e Infraestructura

### 10.1 OCR (`Services/Ocr/`)
- **`HybridOcrService`:** enruta entre `WindowsOcrService` y `OnnxOcrService` con fallback automático.
- **`WindowsOcrService`:** interop WinRT COM directo por vtable (`combase.dll`, `OcrEngine`, `SoftwareBitmap`, `IBufferByteAccess`) con polling `5 ms`, escalado adaptativo/Mitchell, contraste, nitidez y reintentos (tiras pequeñas + inversión).
- **`OnnxOcrService`:** PaddleOCR/RapidOCR con detector DBNet (`detSession` cacheado, umbral `0.30`, BFS CCL, unclip) + reconocedores CTC greedy (`recSessions` por ruta, altura `48 px`).
- **`OcrTextPostProcessor`:** limpieza de líneas, dehyphenation, unión de párrafos y aislamiento de bocadillos por doble flood-fill.

### 10.2 Traducción Neuronal (`Services/Translation/`)
- **`OnnxTranslationService`:** mantiene un único modelo cargado (Encoder + Decoder, `_gate` de 1 ranura) y caché FIFO de `256` segmentos. Segmentación por líneas/puntuación (`>320` chars), soporte de **Opus-MT** directo, **bridge vía inglés** (`src→en→tgt`) y **NLLB-200** (16 idiomas), decodificación greedy (máx 512 pasos, guarda de repetición 12) con KV-cache cuando el decoder expone `use_cache_branch`.
- **Tokenización:** `LlamaTokenizer.Create` para `sentencepiece.bpe.model` (NLLB-200) con fallback a `SentencePieceUnigramTokenizer` (parser protobuf minimalista + DP Viterbi para `source.spm`).
- **Catálogo (`TranslationModelCatalog`):** 14 modelos Opus-MT y 3 NLLB-200 (`600M Int8/FP32`, `1.3B FP32` con `.onnx_data`).

### 10.3 TTS, Audio y Exportación de Audiolibros (`Services/Epub/`)
- **`CompositeTtsService` (`TtsServiceFactory`):** combina `WindowsTtsService` (COM tardío sobre `SAPI.SpVoice` / tokens OneCore+Desktop con `<pitch>` XML y mapa de offsets) y `SherpaTtsService` (Piper/VITS CPU 2 hilos en pipeline productor-consumidor vía `Channel` acotado de capacidad 2 → `OpenAlAudioPlayer`).
- **`OpenAlAudioPlayer`:** `Silk.NET.OpenAL` (`Mono16`, máx 4 buffers en cola, `AL_SAMPLE_OFFSET` para sincronización de palabra).
- **`PiperVoiceDiscovery` / `PiperVoiceCatalog`:** descubrimiento recursivo de `*.onnx`, catálogo de 23 voces en 8 idiomas, generación de `tokens.txt` y parcheo de `metadata_props` protobuf en modelos Piper.
- **`AudioExportService`:** `FfmpegHelper` (embebido, local o `PATH`, descarga en Windows desde `gyan.dev`), exportación por capítulo o libro único en WAV, MP3 (`libmp3lame` + ID3v2.3 + portada) o M4B (AAC + `faststart` + capítulos `;FFMETADATA1` + portada `attached_pic`).

### 10.4 Exportación de Cómics, Backup, Plugins, Plataforma e i18n
- **Exportadores:** `CbzExportService` (paralelo, `NoCompression`, preserva estructura y `ComicInfo.xml`), `EpubExportService` (fixed-layout EPUB 3 paralelo con soporte RTL manga), `PdfExportService` (escritor PDF 1.4 propio, `/DCTDecode` para JPG y zlib `/FlateDecode` RGB para otros).
- **Diálogos:** `ExportDialogViewModel`, `BatchExportViewModel` (con `BatchProgressPanel` no modal), `AudioExportDialogViewModel`, `TtsSettingsContent` (reutilizado inline en `EpubReaderView` y en `TtsSettingsWindow`), `ComicEffectsViewModel` (`ComicEffectsPanel` reutilizado en `ReaderView` y `BatchExportDialog`).
- **`PluginDownloadService`:** descarga HTTP de FFmpeg, diccionarios StarDict, voces Piper + `espeak-ng-data.tar.bz2`, modelos OCR y traducción.
- **`LocalizationService`:** 6 idiomas (`es`, `en`, `ca`, `fr`, `it`, `pt`) con **paridad exacta de 798 claves**, 0 duplicados y cadena de fallback `actual → en → es → clave`.
- **`PlatformService` / `FileAssociationService` / `LogService`:** P/Invoke Win32 (foco, portapapeles DIB/PNG/`CF_HDROP`, `SHChangeNotify`), asociaciones HKCU en Windows (`LupasReader.Document`) y log en archivo.

---

## 11. Suite de Pruebas (`tests/LupasReader.Tests`)

- **Framework:** `net10.0`, `xUnit 2.9.2`, `Avalonia.Headless.XUnit 11.2.3`, `SQLitePCLRaw.lib.e_sqlite3 3.53.4.1-pre1`.
- **Volumen:** **25 archivos de test, 245 casos** (218 pasando y 27 fallando en la ejecución completa actual; ver detalle en `docs/FIX.MD` → `TEST-01`).
- **Distribución:**
  - *Cómic/fiabilidad/fuentes:* `ComicReaderReliabilityTests` (11), `PdfComicSourceTests`, `ComicInfoAndRepositoryTests`.
  - *Biblioteca y Explorador:* `LibraryBackupServiceTests`, `LibraryCollectionIndexTests`, `LibraryCoverPickerTests`, `LibraryDragDropTests`, `LibraryMultiCollectionDeleteTests`, `LibraryViewLayoutTests`, `ExplorerTests`, `ExplorerReliabilityTests`, `ExplorerPerformanceAndWatcherTests`.
  - *Ebook/tipografía/audio/traducción:* `EpubTypographyTests`, `EpubFootnotesAndLinksTests`, `EbookBoldTextTests`, `EpubSidePanelScrollTests` (`[AvaloniaFact]`), `TableLayoutTests` (`[AvaloniaFact]`/`[AvaloniaTheory]`), `MarkdownTableTests`, `StarDictTests`, `TtsTrackingTests`, `AudioExportM4bTests`, `TranslationTests`.
  - *Shell/UI:* `HiddenFocusGuardTests` (`[AvaloniaFact]`), `ShortcutTests`, y tests integrados en `ComicReaderTests` (`3.165` líneas).
