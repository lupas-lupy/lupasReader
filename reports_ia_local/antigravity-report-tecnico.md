# Diseño Técnico — LupasReader (`src/LupasReader`)

> **Alcance:** Auditoría exclusiva del directorio `src/LupasReader` (excluyendo `bin/` y `obj/`).  
> **Cobertura:** 138 archivos (135 archivos de texto/código/XAML/JSON/configuración + 3 binarios: `icon.ico`, `icon.png`, `ffmpeg.exe`). **74.386 líneas físicas totales** (66.979 líneas no vacías).  
> **Rol:** Experto en Diseño Técnico.

---

## 1. Visión general de la aplicación

**LupasReader** es una aplicación de escritorio multiplataforma (`.NET 10` + `Avalonia UI 11.2.3` + `Skia`) orientada a la lectura unificada de **cómics** y **libros electrónicos (eBooks)**, con capacidades integradas de:

- **Lector de cómics y manga:** soporte para CBZ/ZIP, CBR/RAR (sólido y no sólido), CB7/7z, CBT/TAR, PDF, carpetas de imágenes, EPUB *comic-like* y portapapeles; modos de página simple, doble página (spread), Webtoon continuo y Lectura Guiada por detección automática de viñetas; lupa interactiva y pipeline de filtros de imagen en GPU (Skia).
- **Lector de eBooks:** soporte para EPUB 2/3, FictionBook 2 (`.fb2` / `.fb2.zip`), Markdown (`.md` / `.markdown`) y texto plano (`.txt`), con parser propio de HTML/CSS, separación silábica multiidioma, paginación y scroll por *chunks*, notas al pie, marcadores, subrayados multi-bloque con notas y diccionarios offline **StarDict**.
- **TTS y exportación de audiolibros:** síntesis de voz híbrida mediante **SAPI COM** (Windows) y **Sherpa-ONNX / Piper** (multiplataforma) con reproducción streaming sobre **OpenAL Soft** y exportación a **WAV/MP3/M4B** mediante `ffmpeg` embebido o descargado.
- **OCR y traducción neuronal offline:** OCR híbrido (**WinRT Windows OCR** + **PaddleOCR/RapidOCR sobre ONNX Runtime**) con post-procesado de bocadillos, y traducción local (**Opus-MT** y **NLLB-200** sobre ONNX Runtime + tokenizador SentencePiece Unigram propio + traducción puente vía inglés).
- **Biblioteca, Explorador y utilidades:** pestañas polimórficas con persistencia de sesión, biblioteca con colecciones jerárquicas y etiquetas, explorador de archivos integrado con caché de portadas y `FileSystemWatcher`, exportación individual/por lotes (CBZ/EPUB/PDF), respaldo JSON, atajos configurables, instancia única por IPC (`NamedPipe`), asociaciones de archivo en Windows y localización en 6 idiomas (`ca`, `en`, `es`, `fr`, `it`, `pt`).

### Métricas de volumen por módulo

| Módulo | Archivos | Líneas físicas | Tamaño (bytes) |
| --- | ---: | ---: | ---: |
| `(Raíz)` (`Program`, `App`, `.csproj`, `app.manifest`) | 5 | 442 | 20.927 |
| `Assets` (6 locales JSON + 2 iconos + `ffmpeg.exe`) | 9 | 4.728 | 111.397.266 |
| `Controls` | 4 | 3.162 | 117.514 |
| `Data` | 9 | 2.794 | 131.560 |
| `Models` | 6 | 678 | 24.087 |
| `Services` (core) | 17 | 7.092 | 288.770 |
| `Services\Epub` | 16 | 10.844 | 423.915 |
| `Services\Ocr` | 7 | 2.832 | 108.719 |
| `Services\Sources` | 13 | 1.738 | 65.460 |
| `Services\Translation` | 5 | 1.977 | 83.722 |
| `Styles` | 1 | 234 | 11.406 |
| `ViewModels` | 18 | 20.484 | 786.753 |
| `Views` (incl. `Views\Helpers`) | 28 | 17.381 | 830.033 |
| **Total** | **138** | **74.386** | **114.290.132** |

---

## 2. Stack tecnológico y configuración del proyecto

### `LupasReader.csproj` (`src/LupasReader/LupasReader.csproj:L1-L60`)

- **Framework y compilación:** `OutputType=WinExe`, `TargetFramework=net10.0`, `Nullable=enable`, `ImplicitUsings=enable`, `AllowUnsafeBlocks=true`, `BuiltInComInteropSupport=true`, `AvaloniaUseCompiledBindingsByDefault=true`, `Version=1.0.0`.
- **Recursos:**
  - `Assets\**` (excluyendo `Assets\Tools\**`) empaquetado como `AvaloniaResource`.
  - `Assets\Locales\*.json` copiado como `Content` (`PreserveNewest`). *(Nota: al no excluirse de `AvaloniaResource`, se empaquetan por duplicado).*
  - `Assets\Tools\ffmpeg.exe` (110.590.976 bytes) y `Assets\Tools\ffmpeg` como `EmbeddedResource` condicionales.
  - `Assets\icon.ico` (204.862 bytes) usado como `<ApplicationIcon>` y `Assets\icon.png` (354.794 bytes) como recurso visual.
- **Target de publicación:** `RemoveCreatedumpFromPublish` elimina `createdump.exe` tras `Publish`.
- **`InternalsVisibleTo`:** `LupasReader.Tests` y `LupasReader.HeadlessTests`.

### Dependencias NuGet

| Paquete | Versión | Uso principal |
| --- | --- | --- |
| `Avalonia` / `Desktop` / `Themes.Fluent` / `Fonts.Inter` / `Controls.ColorPicker` / `Skia` | `11.2.3` | UI multiplataforma, Fluent theme, rendering Skia GPU |
| `Avalonia.Controls.ItemsRepeater` | `11.1.5` | Listas virtualizadas en `ExplorerView` |
| `CommunityToolkit.Mvvm` | `8.3.2` | `ObservableObject`, `[ObservableProperty]`, `[RelayCommand]` |
| `Microsoft.Data.Sqlite` | `11.0.1` | Persistencia SQLite (modo WAL) |
| `SQLitePCLRaw.lib.e_sqlite3` | `3.53.4.1-pre1` | Motor nativo SQLite *(prerelease)* |
| `Microsoft.Extensions.DependencyInjection` | `11.0.1` | Contenedor IoC/DI |
| `Microsoft.ML.OnnxRuntime.Managed` | `1.17.1` | Inferencia OCR y traducción local |
| `Microsoft.ML.Tokenizers` | `1.0.2` | Tokenización BPE (`LlamaTokenizer`) |
| `org.k2fsa.sherpa.onnx` | `[1.12.0, 2.0.0)` | Síntesis TTS neuronal Piper *(rango flotante)* |
| `Silk.NET.OpenAL` / `Silk.NET.OpenAL.Soft.Native` | `2.22.0` / `1.23.1` | Reproducción streaming PCM16 multiplataforma |
| `PDFtoImage` | `5.0.0` | Renderizado de páginas PDF vía PDFium |
| `SharpCompress` | `0.50.12` | Extracción RAR/7z/TAR y tar en descargas |
| `Tmds.DBus.Protocol` | `0.21.3` | Protocolo D-Bus en Linux |

### Arranque y ciclo de vida (`Program.cs`, `App.axaml`, `App.axaml.cs`, `app.manifest`)

- **`Program.cs:L1-L36`:** punto de entrada `[STAThread]`. Adquiere `SingleInstanceService.Acquire()`. Si existe otra instancia, cede foco (`PlatformService.AllowPrimaryInstanceForeground()`), resuelve el argumento de archivo y lo reenvía vía `NamedPipe` (reintento con `timeoutMs: 2500`). Si es primaria, arranca Avalonia con `UsePlatformDetect().WithInterFont().LogToTrace()`.
- **`App.axaml:L1-L75`:** define `ThemeDictionaries` (`Dark` y `Light`, 23 `SolidColorBrush` por tema), carga `FluentTheme`, `ColorPicker` y `Styles/AppStyles.axaml`.
- **`App.axaml.cs:L1-L262`:**
  1. Procesa `--reset` (`AppDatabase.DeleteDatabaseFiles()`).
  2. Construye `ServiceProvider` en `ConfigureServices` (`L206-L240`).
  3. Resuelve `AppSettings` y `LogService` y registra handlers globales (`UnhandledException`, `UnobservedTaskException`).
  4. Aplica tema, dispara `PurgeThumbnailCache` en `Task.Run`, instancia `MainWindow(vm, settings)`.
  5. Engancha `ShutdownRequested` → `DisposeShutdownResources` (desuscribe eventos, limpia `Services`, llama `vm?.Dispose()`, dispone `ServiceProvider` y `SingleInstance`).
  6. Inicia `ObserveInitializeSessionAsync()` y la escucha IPC esperando `initSessionTask`.

---

## 3. Arquitectura general

La aplicación sigue una arquitectura **MVVM en capas** con **Inyección de Dependencias** (`Microsoft.Extensions.DependencyInjection`) y renderizado custom acelerado por GPU (**Skia**). En la práctica, existe un **acoplamiento concentrado** en varios ViewModels de gran tamaño (*God Classes*: `ReaderViewModel`, `ExplorerViewModel`, `LibraryViewModel`, `MainWindowViewModel`, `SettingsViewModel`) y en code-behind extenso en las vistas principales (`EpubReaderView.axaml.cs`, `ReaderView.axaml.cs`, `MainWindow.axaml.cs`, `LibraryView.axaml.cs`, `ExplorerView.axaml.cs`).

```mermaid
flowchart TD
    subgraph UI["Capa de Presentación (Views & Controls)"]
        MW["MainWindow"]
        LV["LibraryView"]
        EV["ExplorerView"]
        RV["ReaderView + ComicCanvasControl / WebtoonPageControl"]
        EPV["EpubReaderView + JustifiedParagraphControl / EpubBlockRenderer"]
        SD["SettingsDrawerView / Diálogos / AudioExport / Help"]
    end

    subgraph VM["Capa ViewModel (CommunityToolkit.Mvvm)"]
        MWVM["MainWindowViewModel"]
        LVM["LibraryViewModel"]
        EVM["ExplorerViewModel"]
        RVM["ReaderViewModel"]
        EPVM["EpubReaderViewModel (5 partials)"]
        SVM["SettingsViewModel + Dialog VMs"]
    end

    subgraph SRV["Capa de Servicios"]
        SRC["Sources (IComicSource / Factory / PDF / SharpCompress / ZIP / Folder)"]
        IMG["ImageProcessing / ComicPanelDetector / PageCacheManager"]
        EPUB["Epub / FB2 / MD / TXT / CSS / HTML / Hyphenator / StarDict"]
        TTS["TtsService / SherpaTts / OpenAlAudioPlayer / AudioExport + FFmpeg"]
        AI["Ocr (Hybrid / Windows / ONNX) + Translation (ONNX / SentencePiece)"]
        SYS["Platform / SingleInstance / FileAssociation / Shortcut / Log / Localization / PluginDownload"]
        EXP["Export (CBZ / EPUB / PDF) + LibraryBackup"]
    end

    subgraph DATA["Capa de Datos y Modelos"]
        DB["AppDatabase (SQLite WAL)"]
        REPOS["8 Repositorios"]
        MOD["Models (SharedBitmap, AppSettings, ComicModels, ShortcutModels)"]
    end

    MW --> MWVM
    LV --> LVM
    EV --> EVM
    RV --> RVM
    EPV --> EPVM
    SD --> SVM

    MWVM --> LVM & EVM & RVM & EPVM & SVM
    RVM --> SRC & IMG & AI & TTS & REPOS
    EPVM --> EPUB & TTS & AI & REPOS
    LVM --> REPOS & MOD
    EVM --> SRC & IMG & REPOS
    SVM --> SYS & REPOS & AI & TTS
    MWVM --> EXP & SYS & REPOS
    REPOS --> DB
    SRV --> MOD
```

---

## 4. Diseño del contenedor DI (`App.axaml.cs:L206-L240`)

Todos los **30 registros** del contenedor son **`Singleton`** (0 `Transient`, 0 `Scoped`):

| Categoría | Servicios registrados como `Singleton` |
| --- | --- |
| **Persistencia (9)** | `AppDatabase`, `SettingsRepository`, `LibraryRepository`, `ThumbnailCacheRepository`, `SessionRepository`, `EbookAnnotationRepository`, `EffectPresetRepository`, `ExplorerRepository`, `ShortcutRepository` |
| **Configuración y Log (2)** | `AppSettings` (vía `SettingsRepository.Load()`), `LogService` |
| **TTS, OCR, Traducción y Diccionario (5)** | `ITtsService` (vía `TtsServiceFactory.Create`), `HybridOcrService`, `IOcrService` (forwarding a `HybridOcrService`), `ITranslationService` → `OnnxTranslationService`, `DictionaryService` |
| **Infraestructura y UI (3)** | `LocalizationService`, `ShortcutService`, `ImageProcessingService` |
| **Portadas y Exportación (4)** | `ExplorerCoverService`, `CbzExportService`, `EpubExportService`, `PdfExportService` |
| **ViewModels (7)** | `LibraryViewModel`, `ExplorerViewModel`, `SettingsViewModel`, `HelpDialogViewModel`, `ExportDialogViewModel`, `BatchExportViewModel`, `MainWindowViewModel` |

> **Observación:** Las pestañas dinámicas (`TabViewModel`, `ReaderViewModel`, `EpubReaderViewModel` y exploradores extra) se instancian manualmente desde `MainWindowViewModel` y se liberan al cerrar cada pestaña. `LibraryBackupService` se instancia directamente dentro de `MainWindowViewModel` sin pasar por DI.

---

## 5. Modelo de dominio y capa de persistencia SQLite

### Modelos (`src/LupasReader/Models/`)
- **`Enums.cs` (71 líneas):** 10 enums (`ViewMode`, `FitMode`, `ContinueBehavior`, `EndOfComicBehavior`, `ThumbSizePreset`, `LibrarySortMode`, `LibraryReadingState`, `EpubReadingMode`, `EpubTheme`, `EpubFontFamily`).
- **`ComicModels.cs` (22 líneas):** records `ComicPage`, `ChapterInfo`, `ImageMetadataInfo`.
- **`ComicMetadata.cs` (34 líneas):** `ComicMetadata` (`Title`, `Series`, `Number`, `Writer`, `Penciller`, `Publisher`, `Year`, `Summary`).
- **`SettingsAndLibraryModels.cs` (361 líneas):** `ComicImageSettings`, `EbookReaderSettings`, `AppSettings` (~140 propiedades planas), `LibraryCollection`, `LibraryEntry`, `SessionTabEntry`, `ExportOptions`.
- **`SharedBitmap.cs` (80 líneas):** envoltorio *ref-counted* atómico (`Interlocked`) sobre `SKBitmap` nativo con `readonly struct Lease : IDisposable`.
- **`ShortcutModels.cs` (110 líneas):** `ShortcutCategory`, `ShortcutScope` (`[Flags]`), `ShortcutAction` (46 acciones), `ShortcutBinding`, `ShortcutDefinition`, `ShortcutConflict`.

### Persistencia SQLite (`src/LupasReader/Data/`)

- **Ruta por defecto:** `%AppData%\LupasReader\lupas_reader.db` (`AppDatabase.cs:L55-L61`).
- **Configuración:** `PRAGMA journal_mode=WAL;` en `Initialize()`, `PRAGMA busy_timeout=5000;` en cada `CreateConnection()`. No se activa `PRAGMA foreign_keys=ON;` ni `PRAGMA user_version`.
- **Migraciones:** ad-hoc en cada arranque (`CREATE TABLE IF NOT EXISTS`, 7 llamadas `EnsureColumnExists`, `MigrateLibraryCollectionsIfNeeded` inspeccionando `sqlite_master` y `EnsurePathIndexes`).

```mermaid
erDiagram
    LibraryCollections {
        int Id PK
        text Name
        int ParentCollectionId "logical FK -> self"
        blob CustomCoverBlob
        text CreatedUtc
        text UpdatedUtc
    }
    Library {
        text FilePath PK
        int CurrentPage
        int TotalPages
        blob CoverBlob
        text ImageSettingsJson
        text EbookSettingsJson
        text MetadataJson
        int IsFavorite
        int ReadingState
        int CollectionId "logical FK"
        text LastOpenedUtc
    }
    LibraryTags {
        int Id PK
        text Name UK
    }
    LibraryItemTags {
        text FilePath PK "logical FK"
        int TagId PK "logical FK"
    }
    SessionTabs {
        int Id PK
        int OrderIndex
        text FilePath
        int CurrentPage
        int IsActive
        int AddToLibrary
    }
    ThumbnailCache {
        text FilePath PK
        int PageIndex PK
        blob ThumbBlob
    }
    EbookBookmarks {
        int Id PK
        text FilePath
        int ChapterIndex
        int PageInChapter
        text Title
        text CreatedUtc
    }
    ComicBookmarks {
        int Id PK
        text FilePath
        int PageIndex
        text Title
        text CreatedUtc
    }
    EbookHighlights {
        int Id PK
        text FilePath
        int ChapterIndex
        int BlockIndex
        int EndBlockIndex
        int StartChar
        int EndChar
        text ColorHex
        text SelectedText
        text Note
        text CreatedUtc
    }
    Settings {
        text Key PK
        text Value
    }
    EffectPresets {
        int Id PK
        text Name UK
        text SettingsJson
        text UpdatedUtc
    }
    ExplorerCovers {
        text FilePath PK
        text FolderPath
        int FileSize
        int ModifiedTicks
        blob CoverBlob
        text UpdatedUtc
    }
    ExplorerBookmarks {
        int Id PK
        text FolderPath UK
        text Comment
        text CreatedUtc
    }
    Shortcuts {
        text ActionId PK
        int Slot PK
        text Key
        int Modifiers
    }

    LibraryCollections ||--o{ LibraryCollections : "ParentCollectionId (lógica)"
    LibraryCollections ||--o{ Library : "CollectionId (lógica)"
    Library ||--o{ LibraryItemTags : "FilePath (lógica)"
    LibraryTags ||--o{ LibraryItemTags : "TagId (lógica)"
    Library ||--o{ ThumbnailCache : "FilePath (lógica)"
    Library ||--o{ EbookBookmarks : "FilePath (lógica)"
    Library ||--o{ ComicBookmarks : "FilePath (lógica)"
    Library ||--o{ EbookHighlights : "FilePath (lógica)"
```

> **Nota de integridad:** Ninguna relación está declarada como `FOREIGN KEY` física en SQLite; la integridad referencial se mantiene exclusivamente en C#. En Windows se crean índices adicionales `COLLATE NOCASE` para rutas de archivo.

**Repositorios (8 + `AppDatabase`):**
- `AppDatabase` (372 L): fábrica de conexiones, DDL/migraciones, `CompactDatabase`, `DeleteDatabaseFiles`.
- `LibraryRepository` (1.053 L): biblioteca, colecciones jerárquicas, etiquetas (sin N+1 en `GetAll()` vía `LoadAllItemTagsMap`), favoritos y estados.
- `SettingsRepository` (392 L): mapeo clave-valor de `AppSettings` con `InvariantCulture`.
- `ExplorerRepository` (282 L): caché de portadas (poda por lote cada 64 *upserts*, tope 5.000) y marcadores de carpeta.
- `EbookAnnotationRepository` (245 L): marcadores de ebook/cómic y subrayados multi-bloque.
- `ThumbnailCacheRepository` (126 L): caché de miniaturas por página y purga de huérfanos.
- `EffectPresetRepository` (123 L): presets de filtros en JSON (`RETURNING Id, Name`).
- `ShortcutRepository` (122 L): overrides de atajos con `ApplyChanges` transaccional.
- `SessionRepository` (79 L): persistencia de `SessionTabs`.

---

## 6. Diseño detallado por subsistema

### 6.1 Motor de lectura de cómics y fuentes (`Services/Sources/`, `Controls/`, `Views/ReaderView*`)
- **`ComicSourceFactory` + `IComicSource`:** selección por directorio, `.epub`, *magic bytes* (ZIP/RAR/7z/PDF/TAR ustar y v7 legacy) o extensión.
- **Implementaciones:**
  - `ZipComicSource`: lectura O(1) con `ZipArchive` y `_ioLock`.
  - `SharpCompressComicSource` (base de `RarComicSource`, `SevenZipComicSource`, `TarComicSource`): modo no sólido bajo demanda y modo sólido con streaming en background, caché acotada a `256 MB`, cola de ocurrencias para duplicados y re-extracción de páginas expulsadas.
  - `PdfComicSource`: renderizado bajo demanda vía `PDFtoImage` (PDFium) con DPI adaptativo (`<= 2800 px` en lado mayor).
  - `FolderComicSource`, `EpubComicSource` (adapta `EpubBook.ComicImageEntries`), `ClipboardComicSource` (`clipboard://{guid}`).
- **Seguridad de entrada (`ComicSourceHelpers`):** `MaxPageBytes = 256 MB`, `MaxImageDimension = 20000`, `MaxDecodedPixels = 100 MP`, filtrado de metadatos macOS y validación `DecodeBounds` antes de decodificar.
- **Caché (`PageCacheManager`):** caché en RAM de `SharedBitmap` con *ref-counting*, `SemaphoreSlim(2, 2)`, precarga deslizante (`ahead` + 5 atrás) y liberación diferida del gate mediante `_activeLoaders`.
- **Procesado y detección de viñetas:**
  - `ImageProcessingService`: `ApplyAutoLevels`, `ApplyAutoCrop`, `BuildColorFilter`, `ApplyConvolveSharp`, generación de portadas/miniaturas y exportación.
  - `ComicPanelDetectorService` (967 L): pipeline Skia (escala de grises `unsafe`, polaridad de *gutter*, imagen integral, umbral adaptativo + Sobel, flood-fill BFS, CCL, fallback por valles, división de puentes, fusión por solapamiento y `SortReadingOrder` normal/manga), más camino dedicado para tiras Webtoon.
- **Rendering GPU (`ComicCanvasControl` 1.470 L, `WebtoonPageControl` 188 L):** `ICustomDrawOperation` con `ISkiaSharpApiLeaseFeature`, `FilteredPaintScope` para filtros/convolución, lupa, animación de viñetas a 16 ms y captura OCR a resolución nativa (tope 4096 px).

### 6.2 Motor de eBooks (`Services/Epub/`, `Controls/JustifiedParagraphControl`, `Views/Helpers/EpubBlockRenderer`)
- **`EpubBook` (1.007 L):** fábrica unificada `OpenDocument` (`.epub`, `.fb2`, `.fb2.zip`, `.md`, `.markdown`, `.txt`). Maneja `container.xml`, OPF, manifest, spine, TOC (`nav`/`ncx`), detección *comic-like* en 2 fases, decodificación de texto con BOM/XML/UTF-8 estricto/Windows-1252 y resolución de enlaces/notas al pie.
- **Parsers alternativos:** `Fb2Parser` (674 L, decodificación *lazy* de binarios Base64), `MarkdownBookParser` (750 L, GFM parcial con validación de rutas de imágenes locales) y `TextBookParser` (164 L, tope 100 MiB).
- **Motor HTML/CSS y paginación:**
  - `EpubCssParser` (1.092 L): especificidad, `!important`, shorthands y `EpubContrastHelper` (WCAG) para adaptación a tema oscuro/claro.
  - `EpubHtmlParser` (1.225 L): sanitización XHTML, tablas, imágenes, notas al pie y `PaginateBlocks` con partición binaria de párrafos/tablas y soporte CJK.
  - `EpubHyphenator` (346 L): separación silábica pura en C# (`es`, `ca`, `fr`, `it`, `pt`, `en`).
  - `EpubFontService` (147 L): presets, fuentes portables `.ttf`/`.otf` (`SKTypeface.FromFile`) y fuentes de sistema.
  - `EpubCoverRenderer` (223 L): renderiza la primera página legible como portada JPEG cuando falta portada.
- **Diccionarios offline (`StarDictService` 779 L):** `.ifo`/`.idx`/`.dict`/`.dict.dz` (`dictzip` aleatorio + fallback GZip), búsqueda binaria e índice *folded* sin diacríticos.
- **Rendering UI:** `JustifiedParagraphControl` (1.387 L, `TextLayout` por fragmento, silabación visual sin alterar texto copiable, versalitas, resaltado TTS en tiempo real) y `EpubBlockRenderer` (1.192 L, caché LRU de bitmaps de 48 MB, tablas y cajas CSS). `EpubReaderView` implementa scroll por *chunks* (`ScrollChunkSize = 40`) y selección libre multipárrafo 2D.

### 6.3 Pipeline de TTS y exportación de audio
- **`TtsService` (`CompositeTtsService`):** abstrae `WindowsTtsService` (SAPI COM en hilo dedicado `STA` con mapeo XML→texto) y `SherpaTtsService` (Sherpa-ONNX offline con `SherpaModelLeasePool` ref-counted, `Channel` acotado y serialización de `Generate()`).
- **`PiperVoiceCatalog` (23 voces) & `PiperVoiceDiscovery`:** descubre voces en `<exe>/voices` y `%AppData%/LupasReader/voices`, preparándolas en `.prepared/<hash>` con `tokens.txt` y metadatos `comment=piper` en protobuf.
- **`OpenAlAudioPlayer` (577 L, `unsafe`):** streaming PCM16 con cola de hasta 4 buffers, estimación de posición y pausa con gracia de 30 s.
- **`AudioExportService` (972 L):** exportación a WAV/MP3/M4B (con capítulos y portada) usando `ffmpeg` embebido o descargado en Windows con SHA-256 y verificación de cabecera PE (`MZ`).

### 6.4 Pipeline de OCR y Traducción Local
- **`Services/Ocr/`:** `HybridOcrService` coordina `WindowsOcrService` (WinRT COM/vtable directa en `combase.dll`, multi-pase con engrosamiento de tinta e inversión) y `OnnxOcrService` (PaddleOCR/RapidOCR con `OnnxSessionPool`, DBNet + `DecodeCtcGreedy` + timeout de 120 s vía `RunOptions.Terminate`). `OcrModelCatalog` cataloga 8 modelos con Commit SHA y SHA-256. `OcrTextPostProcessor` limpia texto y aísla bocadillos con doble flood-fill.
- **`Services/Translation/`:** `OnnxTranslationService` (1.069 L) soporta 13 modelos **Opus-MT** y 3 **NLLB-200** (`TranslationModelCatalog`, 16 idiomas FLORES-200) con caché LRU de 256 segmentos, KV-cache de doble buffer, puente vía inglés y `SentencePieceUnigramTokenizer` propio (protobuf Viterbi DP).

### 6.5 Biblioteca, Explorador, Exportación, Seguridad y Servicios OS
- **Exportación:** `CbzExportService`, `EpubExportService` (EPUB 3 *fixed-layout*) y `PdfExportService` (escritor PDF 1.4 determinista) con escritura atómica `.tmp_{guid}`. `BatchExportViewModel` gestiona cola y borrado opcional del original.
- **Respaldo:** `LibraryBackupService` (exportación/importación JSON, tope 64 MB).
- **Descargas de plugins (`PluginDownloadService` 882 L):** `HttpsOnlyRedirectHandler` (rechaza downgrade a HTTP, elimina `Authorization` cross-host), topes de tamaño, verificación SHA-256 y extracción segura anti Zip-Slip/symlinks (`ExtractZipSafelyAsync`, `ExtractTarManagedAsync`).
- **Servicios de plataforma:** `SingleInstanceService` (`Mutex` + `NamedPipe` `CurrentUserOnly`), `FileAssociationService` (Registro `HKCU` en Windows), `PlatformService` (P/Invoke Win32 portapapeles/ventanas/shell), `ShortcutService` (46 acciones), `LocalizationService` (6 JSON con 786 claves idénticas cada uno), `LogService` (`Channel` acotado de 4.096 elementos y rotación 5 MB), `HiddenControlFocusGuard`.

---

## 7. Diagramas de secuencia de flujos críticos

### 7.1 Carga y renderizado de página de cómic

```mermaid
sequenceDiagram
    participant U as Usuario / ReaderView
    participant RVM as ReaderViewModel
    participant PC as PageCacheManager
    participant SRC as IComicSource
    participant IMG as ImageProcessingService
    participant CC as ComicCanvasControl (Skia)

    U->>RVM: Navegar a página N
    RVM->>PC: GetRawPageAsync(N) / GetProcessedPageAsync(N)
    PC->>PC: Verifica caché RAM (SharedBitmap)
    alt Cache miss
        PC->>SRC: ReadPageBytesAsync(N) (SemaphoreSlim 2)
        SRC-->>PC: byte[]
        PC->>IMG: DecodeBounds + DecodeBitmap
        IMG-->>PC: SKBitmap
        PC->>PC: Envuelve en SharedBitmap (refCount=1)
    end
    PC-->>RVM: SharedBitmap (TryAddRef)
    RVM->>CC: Actualiza LeftBitmap / RightBitmap (libera anterior)
    CC->>CC: Render() -> ComicDrawOperation (TryAcquireLease)
    CC->>CC: Aplica FilteredPaintScope + DrawBitmapWithSampling
    CC-->>U: Frame renderizado GPU
    RVM->>PC: Precarga ventana deslizante (ahead + 5 atrás)
```

### 7.2 Lectura eBook y narración TTS (Sherpa-ONNX + OpenAL)

```mermaid
sequenceDiagram
    participant U as Usuario / EpubReaderView
    participant EPVM as EpubReaderViewModel
    participant BOOK as EpubBook / EpubHtmlParser
    participant TTS as SherpaTtsService
    participant AL as OpenAlAudioPlayer

    U->>EPVM: Abrir libro / Play TTS
    EPVM->>BOOK: ReadChapterBlocks(chapterIndex)
    BOOK-->>EPVM: List<EpubContentBlock>
    EPVM->>EPVM: PaginateBlocks / Render en chunks (40)
    EPVM->>TTS: SpeakAsync(paragraphs, voice, rate, ct)
    TTS->>TTS: Acquire SherpaModelLease (ref-counted)
    TTS->>TTS: Productor: Generate() -> Channel acotado
    TTS->>AL: Consumidor: EnqueuePcm16(samples, sampleRate, tag)
    AL->>AL: Cola máx. 4 buffers OpenAL Soft
    TTS-->>EPVM: SpeechProgressChanged (índice párrafo/palabra)
    EPVM-->>U: Resalta línea/palabra en JustifiedParagraphControl
```

### 7.3 OCR y traducción local en bocadillo de cómic

```mermaid
sequenceDiagram
    participant U as Usuario / ReaderView
    participant CC as ComicCanvasControl
    participant RVM as ReaderViewModel
    participant OCR as HybridOcrService (WinRT / ONNX)
    participant POST as OcrTextPostProcessor
    participant TR as OnnxTranslationService

    U->>CC: Selecciona región OCR
    CC->>CC: CaptureRegionAtOriginalResolutionAsync (<= 4096 px)
    CC-->>RVM: SKBitmap recorte
    RVM->>OCR: RecognizeAsync(crop, lang, ct)
    OCR-->>RVM: OcrRecognitionResult (texto + regiones)
    RVM->>POST: CleanLine / JoinLines / FormatScannedBubbleText
    POST-->>RVM: Texto original limpio
    U->>RVM: Traducir texto OCR
    RVM->>TR: TranslateAsync(request, ct)
    TR->>TR: Caché LRU (256) / SentencePiece / KV-cache
    TR-->>RVM: Texto traducido (directo o puente EN)
    RVM-->>U: Muestra resultado + opción TTS
```

---

## 8. Modelo de concurrencia, caché y recursos nativos

- **Hilo UI (Avalonia):** los ViewModels coordinan mutaciones con `Dispatcher.UIThread.Post` y timers (`DispatcherTimer`). Existen puntos donde se delega implícitamente al `SynchronizationContext` o se realiza I/O síncrono en el hilo UI (ver informe de bugs).
- **Cachés en memoria:**
  - `PageCacheManager`: `SharedBitmap` con conteo de referencias atómico + `SemaphoreSlim(2, 2)`.
  - `EpubBlockRenderer`: LRU de bitmaps de imagen (`48 MB`).
  - `SharpCompressComicSource`: caché de páginas sólidas (`256 MB`).
  - `OnnxTranslationService`: LRU de 256 segmentos traducidos.
  - `OnnxSessionPool`: 1 detector + hasta 2 reconocedores OCR en RAM.
- **Recursos nativos y `unsafe`:** 23 bloques/métodos `unsafe` distribuidos en `ComicPanelDetectorService` (escala de grises), `OpenAlAudioPlayer` (bindings OpenAL), `OcrTextPostProcessor` (flood-fill de bocadillos), `OnnxOcrService` (pre/post-procesado de tensores), `WindowsOcrService` (COM/WinRT vtable directa) y `PlatformService` (DIB/DIBV5/PNG/`CF_HDROP`).
- **Patrones de sincronización:** `Interlocked`/`Volatile` en `SharedBitmap`, `RefCountedSession`, `SherpaRefCountedModel`, `LogService`; `SemaphoreSlim` en `PageCacheManager`, `OnnxTranslationService`, `ThumbnailItemViewModel`, `LibraryViewModel` y `ExplorerViewModel`; `Channel` acotado en `LogService` y `SherpaTtsService`; `Mutex` + `NamedPipe` en `SingleInstanceService`.

---

## 9. Inventario completo de módulos y archivos (`src/LupasReader`)

Total: **138 archivos** (135 de texto/código + 3 binarios):

- **Raíz (5):** `App.axaml`, `App.axaml.cs`, `app.manifest`, `LupasReader.csproj`, `Program.cs`.
- **Assets (9):** `icon.ico` *(binario)*, `icon.png` *(binario)*, `Tools/ffmpeg.exe` *(binario)*, `Locales/{ca,en,es,fr,it,pt}.json` *(786 claves cada uno)*.
- **Styles (1):** `AppStyles.axaml`.
- **Models (6):** `ComicMetadata.cs`, `ComicModels.cs`, `Enums.cs`, `SettingsAndLibraryModels.cs`, `SharedBitmap.cs`, `ShortcutModels.cs`.
- **Data (9):** `AppDatabase.cs`, `EbookAnnotationRepository.cs`, `EffectPresetRepository.cs`, `ExplorerRepository.cs`, `LibraryRepository.cs`, `SessionRepository.cs`, `SettingsRepository.cs`, `ShortcutRepository.cs`, `ThumbnailCacheRepository.cs`.
- **Controls (4):** `ColorSwatchButton.cs`, `ComicCanvasControl.cs`, `JustifiedParagraphControl.cs`, `WebtoonPageControl.cs`.
- **Services (17):** `CbzExportService.cs`, `ComicInfoParser.cs`, `ComicPanelDetectorService.cs`, `EpubExportService.cs`, `ExplorerCoverService.cs`, `FileAssociationService.cs`, `HiddenControlFocusGuard.cs`, `ImageProcessingService.cs`, `LibraryBackupService.cs`, `LocalizationService.cs`, `LogService.cs`, `PageCacheManager.cs`, `PdfExportService.cs`, `PlatformService.cs`, `PluginDownloadService.cs`, `ShortcutService.cs`, `SingleInstanceService.cs`.
- **Services/Sources (13):** `ClipboardComicSource.cs`, `ComicSourceFactory.cs`, `ComicSourceHelpers.cs`, `EpubComicSource.cs`, `FolderComicSource.cs`, `IComicSource.cs`, `NaturalSortComparer.cs`, `PdfComicSource.cs`, `RarComicSource.cs`, `SevenZipComicSource.cs`, `SharpCompressComicSource.cs`, `TarComicSource.cs`, `ZipComicSource.cs`.
- **Services/Epub (16):** `AudioExportService.cs`, `EpubBook.cs`, `EpubCoverRenderer.cs`, `EpubCssParser.cs`, `EpubFontService.cs`, `EpubHtmlParser.cs`, `EpubHyphenator.cs`, `Fb2Parser.cs`, `MarkdownBookParser.cs`, `OpenAlAudioPlayer.cs`, `PiperVoiceCatalog.cs`, `PiperVoiceDiscovery.cs`, `SherpaTtsService.cs`, `StarDictService.cs`, `TextBookParser.cs`, `TtsService.cs`.
- **Services/Ocr (7):** `HybridOcrService.cs`, `IOcrService.cs`, `OcrModelCatalog.cs`, `OcrModelDiscovery.cs`, `OcrTextPostProcessor.cs`, `OnnxOcrService.cs`, `WindowsOcrService.cs`.
- **Services/Translation (5):** `ITranslationService.cs`, `OnnxTranslationService.cs`, `SentencePieceUnigramTokenizer.cs`, `TranslationModelCatalog.cs`, `TranslationModelDiscovery.cs`.
- **ViewModels (18):** `AudioExportDialogViewModel.cs`, `BatchExportViewModel.cs`, `ComicEffectsViewModel.cs`, `EpubReaderViewModel.cs`, `EpubReaderViewModel.Annotations.cs`, `EpubReaderViewModel.Options.cs`, `EpubReaderViewModel.Search.cs`, `EpubReaderViewModel.Tts.cs`, `ExplorerViewModel.cs`, `ExportDialogViewModel.cs`, `HelpDialogViewModel.cs`, `LibraryViewModel.cs`, `MainWindowViewModel.cs`, `ReaderViewModel.cs`, `SettingsViewModel.cs`, `TabViewModel.cs`, `TranslationWindowViewModel.cs`, `ViewModelBase.cs`.
- **Views (28):** `AudioExportWindow.{axaml,cs}`, `BatchExportDialog.{axaml,cs}`, `ComicEffectsPanel.{axaml,cs}`, `EpubReaderView.{axaml,cs}`, `ExplorerView.{axaml,cs}`, `ExportDialog.{axaml,cs}`, `HelpDialog.{axaml,cs}`, `LibraryView.{axaml,cs}`, `MainWindow.{axaml,cs}`, `ReaderView.{axaml,cs}`, `SettingsDrawerView.{axaml,cs}`, `TtsSettingsContent.{axaml,cs}`, `TtsSettingsWindow.{axaml,cs}`, `Helpers/EpubBlockRenderer.cs`, `Helpers/FloatingPanelDragHelper.cs`.
