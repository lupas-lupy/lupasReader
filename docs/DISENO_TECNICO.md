# LupasReader — Diseño técnico

> Documento derivado del código fuente en `src/LupasReader` (net10.0, Avalonia 11.2.3, CommunityToolkit.Mvvm 8.3.2).
> Las referencias de línea son aproximadas a la revisión analizada.

## 1. Visión general

LupasReader es un lector de cómics (CBZ/CBR/CB7/CBT/PDF/carpetas/EPUB-como-cómic) y de libros electrónicos (EPUB, FB2, Markdown, TXT) de escritorio. Incorpora biblioteca con colecciones, explorador de archivos con miniaturas, OCR, traducción local, diccionarios StarDict, síntesis de voz (TTS), exportación a CBZ y a audio, y efectos de imagen.

| Aspecto | Decisión |
|---|---|
| UI | Avalonia 11 (AXAML), tema Fluent, variantes Dark/Light |
| Patrón | MVVM con `CommunityToolkit.Mvvm` (source generators) |
| Binding | **Compilado** (`AvaloniaUseCompiledBindingsByDefault=true` + `x:DataType`) |
| DI | `Microsoft.Extensions.DependencyInjection` (solo contenedor raíz) |
| Persistencia | SQLite (`Microsoft.Data.Sqlite`) con repositorios propios |
| Render de cómic | SkiaSharp con `ICustomDrawOperation` |
| Ejecución | Un único `WinExe`, instancia única por usuario (Mutex + Named Pipe) |
| ML local | ONNX Runtime (OCR PaddleOCR, traducción opus-mt/NLLB), Sherpa-ONNX/Piper (TTS) |

## 2. Estructura de la solución

```
LupasReader.sln
├─ src/LupasReader/
│  ├─ Program.cs, App.axaml(.cs)      ← arranque, DI, tema, instancia única
│  ├─ Views/        *.axaml + *.axaml.cs   ← vista + code-behind
│  ├─ ViewModels/   *ViewModel.cs          ← estado y comandos
│  ├─ Controls/     controles personalizados (Skia / texto justificado)
│  ├─ Models/       POCOs, enums, settings
│  ├─ Data/         repositorios SQLite
│  ├─ Services/     lógica de dominio e infraestructura
│  │   ├─ Sources/      IComicSource + implementaciones por formato
│  │   ├─ Epub/         parsers de libros, TTS, diccionarios, audio
│  │   ├─ Ocr/          Windows OCR + ONNX
│  │   └─ Translation/  traducción ONNX
│  ├─ Styles/AppStyles.axaml
│  └─ Assets/Locales/{es,en,it,fr,pt,ca}.json
├─ tests/LupasReader.Tests/          ← xUnit (InternalsVisibleTo)
├─ dictionaries/ ocr/ voices/ translations/   ← plugins de datos descargables (*.bat)
└─ web/                               ← sitio de distribución (PHP, fuera del cliente)
```

### 2.1 Archivos principales

| Archivo | Rol |
|---|---|
| `Program.cs` | `Main`: adquiere instancia única; si es secundaria reenvía la ruta y sale; si no, `StartWithClassicDesktopLifetime`. |
| `App.axaml.cs` | Composition Root: `ConfigureServices`, tema, manejo global de excepciones, crea `MainWindow`, escucha el pipe. |
| `Views/MainWindow.axaml(.cs)` | Shell: barra de título propia, pestañas, host de vistas, overlays/diálogos, **enrutado global de teclado**, drag&drop. |
| `ViewModels/MainWindowViewModel.cs` | Orquestador: pestañas, apertura de ficheros, diálogos modales, sesión, fullscreen. |
| `ViewModels/TabViewModel.cs` | Una pestaña = Biblioteca \| Lector cómic \| Lector EPUB \| Explorador. |
| `ViewModels/ReaderViewModel.cs` (~141 KB) | Lector de cómics (páginas, zoom, OCR, vista guiada, bookmarks, efectos). |
| `ViewModels/EpubReaderViewModel.cs` | Lector de libros (paginación, TOC, búsqueda, subrayados, TTS, diccionario, traducción). |
| `Views/ReaderView.axaml(.cs)` / `EpubReaderView.axaml(.cs)` | Vistas respectivas con toolbars auto-ocultables y paneles flotantes. |
| `Controls/ComicCanvasControl.cs` | Canvas Skia: zoom/pan/lupa/vista guiada/filtros. |
| `Controls/JustifiedParagraphControl.cs` | Párrafo justificado con selección propia para EPUB. |
| `Services/LocalizationService.cs` | i18n. |
| `Services/PageCacheManager.cs` | Caché y precarga de páginas decodificadas. |
| `Data/AppDatabase.cs` | Conexión/esquema/migraciones SQLite. |

## 3. Arquitectura en capas

```mermaid
flowchart TB
  subgraph UI["Presentación (Avalonia)"]
    V["Views .axaml + code-behind"]
    C["Controls (Skia / texto)"]
    S["Styles + recursos de tema"]
  end
  subgraph VM["ViewModels (CommunityToolkit.Mvvm)"]
    MW[MainWindowViewModel]
    TAB[TabViewModel]
    RD[ReaderViewModel]
    ER[EpubReaderViewModel]
    LB[LibraryViewModel]
    EX[ExplorerViewModel]
    ST[SettingsViewModel]
  end
  subgraph SVC["Servicios"]
    SRC["IComicSource / ComicSourceFactory"]
    PC[PageCacheManager]
    IMG[ImageProcessingService]
    OCR["IOcrService (Hybrid)"]
    TR[ITranslationService]
    TTS[ITtsService]
    LOC[LocalizationService]
  end
  subgraph DATA["Datos"]
    DB[(SQLite AppDatabase)]
    REPO["Repositorios *Repository"]
  end
  V -- binding/comandos --> VM
  VM --> SVC
  VM --> REPO --> DB
  C --> V
  MW --> TAB
  TAB --> RD & ER & EX
  MW --> LB & ST
```

## 4. Arranque y ciclo de vida

```mermaid
sequenceDiagram
  participant P as Program.Main
  participant SI as SingleInstanceService
  participant A as App
  participant DI as ServiceProvider
  participant W as MainWindow
  P->>SI: Acquire() (Mutex Local\LupasReader_SingleInstance_hash)
  alt No es la primaria
    P->>SI: SendToPrimary(ruta) por NamedPipe
    P-->>P: return
  else Primaria
    P->>A: StartWithClassicDesktopLifetime
    A->>DI: ConfigureServices + BuildServiceProvider
    A->>A: ApplyTheme(settings.Theme)
    A->>W: new MainWindow(vm, settings)
    A->>SI: StartListening(callback)
    A->>A: vm.InitializeSessionAsync(initialFile)
  end
  SI-->>A: mensaje (ruta o __ACTIVATE__)
  A->>W: Dispatcher.UIThread.Post → BringWindowToFront + OpenComicAsync
```

Puntos relevantes:

- **Instancia única**: nombre de mutex/pipe derivado de `SHA256(Environment.UserName)[..12]`. El pipe es `NamedPipeServerStream` en bucle (`ListenLoopAsync`), un mensaje por línea; `__ACTIVATE__` = solo traer al frente. La primaria llama a `PlatformService.BringWindowToFront` (P/Invoke Win32 + `AllowSetForegroundWindow`).
- **`--reset`** (único argumento) borra la base de datos antes de crear el contenedor.
- **Excepciones globales**: `AppDomain.UnhandledException` y `TaskScheduler.UnobservedTaskException` → `LogService`.
- **Cierre**: `ShutdownRequested` y `Window.Closing` → `vm.SaveAllOnShutdown()`, guarda geometría de ventana (la *normal*, no la maximizada, vía `TrackNormalBounds`), libera instancia única y modelo de traducción.

## 5. Inyección de dependencias

`App.ConfigureServices` registra **todo como Singleton**:

- Datos: `AppDatabase`, `SettingsRepository`, `LibraryRepository`, `ThumbnailCacheRepository`, `SessionRepository`, `EbookAnnotationRepository`, `EffectPresetRepository`, `ExplorerRepository`.
- `AppSettings` se materializa con `SettingsRepository.Load()` y es **un único objeto mutable compartido** por toda la app.
- Servicios: `LogService`, `ITtsService` (`TtsServiceFactory.Create()`), `HybridOcrService` expuesto también como `IOcrService`, `ITranslationService → OnnxTranslationService`, `DictionaryService`, `LocalizationService`, `ImageProcessingService`, `ExplorerCoverService`, `CbzExportService`.
- ViewModels de larga vida: `LibraryViewModel`, `ExplorerViewModel`, `SettingsViewModel`, `HelpDialogViewModel`, `ExportDialogViewModel`, `BatchExportViewModel`, `MainWindowViewModel`.

Los ViewModels **de sesión** (`ReaderViewModel`, `EpubReaderViewModel`, `TabViewModel`, `AudioExportDialogViewModel`) **no** están en el contenedor: los crea `MainWindowViewModel` a mano pasándole dependencias, porque tienen ciclo de vida por documento/pestaña.

## 6. Patrones usados

| Patrón | Dónde |
|---|---|
| **MVVM** | Toda la UI. `ViewModelBase : ObservableObject`. |
| **Source generators MVVM** | `[ObservableProperty]` sobre campos `_x` → propiedad `X`; `[RelayCommand]` sobre métodos → `XCommand` (`IAsyncRelayCommand` si es `async Task`). Las clases son `partial`. |
| **Composition Root + DI** | `App.ConfigureServices`. |
| **Repository** | `Data/*Repository` encapsulan SQL; `SettingsRepository` es un almacén clave-valor tipado con *clamp* al cargar. |
| **Factory** | `ComicSourceFactory.Open`, `TtsServiceFactory.Create`, `OcrServiceFactory`. |
| **Strategy / Adapter** | `IComicSource` (Zip, SharpCompress, Pdf, Folder, Epub, Rar/7z/Tar). `IOcrService`, `ITranslationService`, `ITtsService`. |
| **Composite / Fallback** | `HybridOcrService` elige Windows OCR u ONNX; `CompositeTtsService` (SAPI + Piper); `NullTtsService` / `UnsupportedOcrService` como *Null Object*. |
| **Mediator por eventos** | Los VMs hijos exponen `event Action …Requested`; `MainWindowViewModel` se suscribe (ver §8.2). |
| **Callback de UI inyectado (Humble Object)** | El VM nunca abre diálogos nativos: expone `Func<Task<string?>> RequestOpenFilePathAsync`, y la ventana lo asigna (§9). |
| **Cache + Prefetch** | `PageCacheManager` (`ConcurrentDictionary`, `StartPrecache`, `EvictOutside`), `ThumbnailCacheRepository`. |
| **Observer** | `INotifyPropertyChanged`, `ObservableCollection`, eventos CLR. |
| **Template/Visual state por clases CSS** | `Classes.active="{Binding …}"` para botones de toolbar. |
| **Object Pool/Reference counting** | `SharedBitmap` para compartir `SKBitmap` entre caché y canvas. |
| **Singleton de proceso** | `SingleInstanceService`. |

## 7. UI: cómo se integra AXAML con el código

### 7.1 El trío por vista

Cada vista tiene `Foo.axaml` (árbol visual) y `Foo.axaml.cs` (`partial class Foo : Window | UserControl`). El atributo `x:Class="LupasReader.Views.Foo"` hace que el compilador XAML de Avalonia genere la otra mitad parcial con:

- el método `InitializeComponent()` (carga el AXAML desde recursos `avares://`);
- un campo por cada elemento con `x:Name` (p. ej. `TopToolbar`, `CanvasControl`, `BatchProgressPanel`, `EpubViewsHost`), accesible directamente en el code-behind.

`App` hace lo mismo con `AvaloniaXamlLoader.Load(this)` en `Initialize()`.

### 7.2 Binding compilado y `x:DataType`

```xml
<Window x:Class="LupasReader.Views.MainWindow"
        x:DataType="vm:MainWindowViewModel" ...>
  <Button Command="{Binding NewTabCommand}" ToolTip.Tip="{Binding Loc[tabs.new]}"/>
  <DataTemplate x:DataType="vm:TabViewModel"> ... </DataTemplate>
```

`xmlns:vm="using:LupasReader.ViewModels"` y `xmlns:v="using:LupasReader.Views"`. Con bindings compilados, un error de nombre de propiedad es error de compilación. Los `DataTemplate` deben declarar `x:DataType`.

### 7.3 Asignación del `DataContext`

No hay `ViewLocator`. Se usan tres mecanismos:

1. **Imperativo en constructor**: `MainWindow(vm, settings)` hace `DataContext = vm`.
2. **Anidado en AXAML**: `MainWindow` embebe sub-vistas y les asigna un sub-VM por binding:
   ```xml
   <v:ReaderView   DataContext="{Binding ActiveTab.Reader}" />
   <v:ExplorerView DataContext="{Binding Explorer}" />
   <v:SettingsDrawerView DataContext="{Binding SettingsVm}" />
   <v:HelpDialog   DataContext="{Binding HelpVm}" IsVisible="{Binding IsOpen}" />
   <v:LibraryView  IsVisible="{Binding !IsAnyReaderActive}" />   <!-- hereda DataContext del padre -->
   ```
3. **Creación dinámica en código** para EPUB: `MainWindow.SyncActiveEpubView()` mantiene `Dictionary<EpubReaderViewModel, EpubReaderView>`; crea una `EpubReaderView { DataContext = vm }` por cada pestaña EPUB, la añade a `EpubViewsHost` (`Panel`), muestra solo la activa (`IsVisible`) y elimina las vistas huérfanas. Así se **conserva el scroll y el estado visual** al cambiar de pestaña sin recrear el control (a diferencia del cómic, que usa un único `ReaderView` re-enlazado a `ActiveTab.Reader`).

Los code-behind reaccionan a cambios de `DataContext` con `OnDataContextChanged` (ReaderView) o `DataContextChanged += …` (EpubReaderView) para desuscribir el VM anterior y suscribirse al nuevo (`PropertyChanged`, `WebtoonPageJumpRequested`, `ContentUpdated`, `ScrollToBlockRequested`…).

### 7.4 Qué va en AXAML y qué en code-behind

| En AXAML / VM | En code-behind |
|---|---|
| Layout, estilos, visibilidad por `IsVisible="{Binding …}"` | Gestos de puntero complejos (arrastre, redimensionado, scrub) |
| Comandos de toolbar, estado activo | Teclado global (`OnKeyDown`) |
| Textos i18n vía `Loc[...]` | Diálogos de archivo (`StorageProvider`) |
| Transiciones (`DoubleTransition Opacity`) | Posicionamiento de paneles flotantes (cálculo de bounds) |
| | Foco (`Dispatcher.UIThread.Post(() => X.Focus(), DispatcherPriority.Input)`) |
| | Medidas dependientes de render (paginación EPUB, `PageHeightMeasurer`) |

### 7.5 Estilos y temas

- `App.axaml`: `RequestedThemeVariant="Dark"` y `ResourceDictionary.ThemeDictionaries` con claves `Dark`/`Light` para los mismos pinceles semánticos (`BgPrimaryBrush`, `BgToolbarBrush`, `AccentBrush`, `TextPrimaryBrush`, `TitlebarBgBrush`, …). Se consumen con `{DynamicResource …}` para reaccionar al cambio de tema.
- `App.ApplyTheme(string)` fija `RequestedThemeVariant`; la dispara `MainWindowViewModel.ThemeApplyRequested` (cadena: `SettingsVm.ThemeChanged` → `MainWindowViewModel` → `App`).
- `Styles/AppStyles.axaml` define clases reutilizables: `Button.tb-icon` (+`.active`, `:disabled`), `tb-win-btn`, `primary-btn`, `secondary-btn`, `Border.tab-pill(.active)`, `lib-card`, `thumb-card`, `kbd-badge`, `Slider.compact-slider`, `ComboBox.setting-field`, y estilo de `ToolTip`.
- Vistas concretas añaden `<Style Selector="#TopToolbar Button, #BottomBar Button, …">` locales (EpubReaderView).

## 8. Shell, pestañas y navegación

### 8.1 Composición de `MainWindow`

`Window` con `ExtendClientAreaToDecorationsHint=True`, `ExtendClientAreaChromeHints=NoChrome` y `SystemDecorations=Full`: se oculta el chrome nativo y se dibuja una **barra de título propia** (32 px) con botones Minimizar/Maximizar/Cerrar enlazados a comandos. Se mueve con `BeginMoveDrag(e)` en `PointerPressed`; doble toque alterna maximizar.

Capas del `Panel x:Name="RootPanel"` (de abajo arriba):

1. `Grid` (título · pestañas · contenido).
2. Modal de ajustes (fondo `#99000000` + `SettingsDrawerView`).
3. Diálogos modales ligeros (`Grid` con fondo semitransparente + `Border` centrado): continuar lectura, cómic anterior/siguiente, exportar, exportación por lotes, ayuda, alerta, archivo no encontrado, vaciar biblioteca.
4. **Panel flotante de progreso batch** (`ZIndex=55`).
5. Overlay de carga.
6. Overlay de filtro nocturno (`IsHitTestVisible=False`, color `#ff8c00` + opacidad enlazada).

> No se usan `Window.ShowDialog` para estos diálogos: son **overlays dentro de la misma ventana**, controlados por booleanos `IsXxxOpen` del VM. La única ventana secundaria real es `AudioExportWindow` (§11.3).

### 8.2 Pestañas

`TabViewModel` es un contenedor con modos exclusivos (`IsReaderMode`, `IsEpubMode`, `IsExplorerMode`, o ninguno = Biblioteca) y estado *pendiente* (`SetPending(path, page)`) para restaurar sesión sin cargar todas las pestañas. `SetReader/SetEpubReader/SetExplorer` liberan (`Dispose`) y guardan progreso del modo anterior. Escucha `LocalizationService.PropertyChanged` para retitular pestañas "Biblioteca/Explorador".

`MainWindowViewModel` mantiene `ObservableCollection<TabViewModel> Tabs`, `ActiveTab`, y propiedades derivadas (`IsReaderActive`, `IsEpubActive`, `IsExplorerActive`, `IsAnyReaderActive`, `ShowTabsBar`) que gobiernan la visibilidad del contenido.

Interacción de pestañas **en code-behind**: `Tab_PointerPressed` (clic izq. = seleccionar y comenzar arrastre; central = cerrar; ignora si el origen está dentro de un `Button`), `Tabs_PointerMoved` (reordenación comparando con `Bounds.Center` de cada contenedor → `vm.MoveTab`), `Tabs_PointerReleased/CaptureLost` y captura del puntero sobre `TabsItemsControl`.

### 8.3 Comunicación VM↔VM: eventos

`MainWindowViewModel` cablea en su constructor eventos de los hijos (ejemplos reales):

```csharp
Library.ComicOpenRequested   += fp => _ = OpenComicAsync(fp);
Explorer.FileOpenRequested   += fp => _ = OpenComicAsync(fp, openInNewTabIfReading: true, ...);
Explorer.SettingsRequested   += () => SettingsVm.Toggle();
SettingsVm.ThemeChanged      += theme => ...;       // → ThemeApplyRequested
reader.ExportRequested       += ...;  reader.SettingsRequested += () => SettingsVm.Toggle();
reader.BoundaryReached       += delta => HandleComicBoundary(reader, delta);
epubVm.HelpRequested         += () => HelpVm.Open();
```

Los lectores no conocen al shell: solo declaran `event Action …Requested`. Así los botones de toolbar (`RequestSettingsCommand`, `RequestHelpCommand`, `RequestFullscreenCommand`) son comandos que disparan un evento.

### 8.4 Sesión

`SessionRepository` + `MainWindowViewModel.PersistSession()` guardan `SessionTabEntry` (ruta, página, tipo). `InitializeSessionAsync(initialFile)` restaura pestañas como *pending* y abre la activa; un fichero pasado por CLI o por pipe se abre prioritariamente.

## 9. Captura de eventos

Hay cuatro niveles, de general a local.

### 9.1 Eventos de ventana (MainWindow)

- `Closing`, `Deactivated` (desactiva la lupa), `PositionChanged`/`SizeChanged` (tracking de bounds), `PropertyChanged` del VM para dar foco a botones de diálogo.
- **Drag & Drop**: `DragDrop.AllowDrop="True"` en AXAML y `AddHandler(DragDrop.DragOverEvent/DropEvent, …)`; filtra `DataFormats.Files`, rechaza si el diálogo batch está abierto, y abre cada fichero soportado (`ComicSourceHelpers.IsSupportedComicFile`) en pestaña nueva.

### 9.2 Teclado: despachador global

`MainWindow.OnKeyDown` (override) es el **único punto de entrada de atajos**. Estructura:

```mermaid
flowchart TD
  K[KeyDown] --> H{"e.Handled?"}
  H -- sí --> X[fin]
  H -- no --> G["Atajos con Ctrl: O, T, W, Tab, ←/→, C, F, D, +/−"]
  G --> L{"IsLoading?"}
  L -- sí --> Z["Handled=true (bloquea)"]
  L -- no --> M["Diálogos modales abiertos:\nAlert, Continuar, Adyacente, Missing,\nClearLibrary, Export, Batch, Help...\n(Tab/←/→ mueven foco · Enter/Espacio = pulsar · Esc = cancelar)"]
  M --> T{"Foco en TextBox?"}
  T -- sí --> X
  T -- no --> S["Globales: F11, F1, S, L, F5"]
  S --> E["Delegación: ExplorerView.HandleExplorerKeyDown\nLibraryView.HandleLibraryKeyDown"]
  E --> R["Contextual lector (switch):\nEsc en cascada, H, ↑↓ PgUp/PgDn, ←→ Espacio,\nHome/End, T, M, D, F, W, A, E, J, R, I, O, ±, 0, Z, C, G"]
```

Claves de diseño:

- **Prioridad por capas**: primero modales, luego texto, luego vista activa. Los modales capturan siempre (`e.Handled = true`) para que no “se cuelen” atajos hacia la vista de detrás.
- **Mismo atajo, distinta semántica según contexto**: `T` = miniaturas (cómic) / TOC (EPUB) / sidebar (explorador); `+`/`−` = zoom (cómic) / tamaño de fuente (EPUB) / escala de tarjetas (Ctrl en explorador/biblioteca); `E` = efectos (cómic) / opciones (EPUB).
- **Manga**: `Right/Left` se invierten por `reader.MangaMode`.
- **Escape en cascada**: scrub de progreso → selección OCR → lupa → ayuda → ajustes → metadatos → opciones guiadas → efectos → miniaturas → búsqueda EPUB → TTS → opciones EPUB → salir de pantalla completa → volver a biblioteca.
- **Atajos mantenidos (hold)**: `Z` (lupa) y `O` (original sin filtros) se activan en `OnKeyDown` y se desactivan en `OnKeyUp`.
- `OnTextInput` se usa para el **type-ahead** del explorador (`HandleExplorerTextInput`), ignorado si hay un `TextBox` con foco.
- Localmente: `BookmarkInputBox_KeyDown`, `SearchBox_KeyDown`, `DictionaryQuery_KeyDown`, `PresetNameBox_KeyDown` (Enter/Esc de cuadros específicos), `ThumbsScroll_KeyDown`.

### 9.3 Puntero

| Control | Eventos | Qué hace |
|---|---|---|
| `ComicCanvasControl` | `OnPointerPressed/Moved/Released/CaptureLost/WheelChanged` | Pan, zoom en cursor (`ZoomAtPoint`), selección OCR, ajuste lupa. Notifica al exterior con `event Action` (`PageTurnRequested`, `ZoomChanged`, `MagnifierSizeChanged`, `MagnifierZoomChanged`, `EffectiveScaleChanged`). |
| `ReaderView` | `AddHandler(PointerMovedEvent, …, Tunnel, handledEventsToo:true)` | Muestra/oculta barras y cursor. |
| `ReaderView` | `WebtoonScroll` wheel (Tunnel) | Scroll suave con `TopLevel.RequestAnimationFrame` (`SmoothScrollWebtoonBy`). |
| `ReaderView` | `ProgressTrack_*` | Scrub de la barra de progreso con captura de puntero. |
| `EpubReaderView` | `ReadingHost.AddHandler(PointerPressedEvent, …, Tunnel)` | Si el origen no es texto seleccionable, da foco al host (para que el teclado funcione). |
| `JustifiedParagraphControl` | `OnPointerPressed/Moved/Released` | Selección de texto propia. |
| `MainWindow` | `Titlebar_*`, `Tab*`, `BatchProgress*` | Mover ventana, reordenar pestañas, mover/redimensionar panel flotante. |

**Patrón de arrastre (se repite en todo el proyecto):**

```csharp
PointerPressed: _dragging = true; _startPointer = e.GetPosition(root);
                _startOffset = (transform.X, transform.Y); e.Pointer.Capture(sender); e.Handled = true;
PointerMoved  : if(!_dragging) return; delta = e.GetPosition(root) - _startPointer;
                SetClamped(_startOffset + delta);
PointerReleased: _dragging = false; e.Pointer.Capture(null);
```

La captura de puntero garantiza recibir `Moved/Released` aunque el cursor salga del encabezado.

### 9.4 Comandos y bindings

`[RelayCommand]` + `Command="{Binding XCommand}"`. Parámetros por `CommandParameter` (p. ej. `SetFitModeCommand` con `"FitWidth"`). El teclado también invoca comandos directamente: `epub.OpenSearchCommand.Execute(null)`, `reader.SetViewModeCommand.Execute("Webtoon")`.

### 9.5 Hilos

Trabajo pesado: `Task.Run`/`async`; vuelta a UI con `Dispatcher.UIThread.Post(...)` (p. ej. `ShowAlert`, callbacks de `IProgress<TranslationProgress>`, pipe de instancia única). `DispatcherTimer` para ocultar barras, cursor, temporizador de sueño del TTS.

## 10. Multi-idioma (i18n)

### 10.1 Recursos

`Assets/Locales/{es,en,it,fr,pt,ca}.json`: diccionarios planos `clave → texto`, con claves jerárquicas por punto (`toolbar.fitWidth`, `hud.zoom`, `err.open`, `epub.bookmarkAdded`…).

Doble despliegue en el `.csproj`:

```xml
<AvaloniaResource Include="Assets\**" Exclude="Assets\Tools\**" />        <!-- avares://LupasReader/Assets/Locales/xx.json -->
<Content Include="Assets\Locales\*.json"><CopyToOutputDirectory>PreserveNewest</...></Content>  <!-- copia en disco -->
```

### 10.2 `LocalizationService`

- Singleton que implementa `INotifyPropertyChanged`.
- Constantes: `BaseLang = "es"` (idioma fuente), `FallbackLang = "en"`.
- `LoadAllLocales()` carga **todos** los idiomas a memoria en el constructor: primero `AssetLoader` (`avares://`), si falla (tests unitarios sin Avalonia) lee de `AppContext.BaseDirectory/Assets/Locales`. Un JSON dañado se ignora.
- `CurrentSetting` (`auto`|código) vs `CurrentLanguage` (efectivo). `ResolveLanguage`: si el ajuste es válido, lo usa; si es `auto`, toma `CultureInfo.CurrentUICulture` (parte base); si no está soportado → `en`.
- **Búsqueda con cascada**: `CurrentLanguage → en → es → la propia clave` (una clave ausente se ve como texto de la clave, útil para depurar).
- `Translate(key, ("name", value)…)` sustituye marcadores `{name}` y `StripSmallHtml` elimina `<small|strong|b|i>`.
- Indexador `this[string key]` para uso corto: `_loc["tabs.library"]`.

### 10.3 Cambio de idioma en caliente

```mermaid
sequenceDiagram
  participant U as Usuario (ComboBox)
  participant S as SettingsViewModel
  participant L as LocalizationService
  participant UI as Bindings Loc[...]
  participant T as TabViewModel/MainWindowVM
  U->>S: LanguageIndex = n
  S->>S: guarda AppSettings.Language + SettingsRepository.Set
  S->>L: SetLanguage(code)
  L-->>UI: PropertyChanged("Item"), "Item[]", "" , "CurrentLanguage"
  UI->>UI: re-evalúa todos los {Binding Loc[...]}
  L-->>T: PropertyChanged → Title/WindowTitle recalculados
  L-->>S: RebuildLanguageChoices()
```

El notificar `"Item[]"` (y `""`) es el truco que hace que **todos** los bindings de indexador se refresquen sin reiniciar.

### 10.4 Uso desde la UI

Cada VM de vista expone `public LocalizationService Loc => _loc;` y el AXAML lo enlaza:

```xml
<Button ToolTip.Tip="{Binding Loc[toolbar.fitWidth]}" Content="↔"/>
<TextBlock Text="{Binding Loc[batch.progressTitle]}"/>
```

Textos con parámetros o dinámicos se calculan en el VM (`ContinuePromptText = _loc.Translate("continue.prompt", ("page", n))`) y se re-calculan cuando corresponde. Para el code-behind: `_vm.Loc["file.open"]` (títulos de selectores de archivos).

> **Limitación conocida**: los textos construidos una sola vez en VM (p. ej. `MissingFilePromptText`) no se actualizan solos si el idioma cambia con el diálogo abierto; las propiedades `Loc[...]` en AXAML sí.

### 10.5 Cómo añadir un idioma

1. Copiar `en.json` → `xx.json` y traducir.
2. Añadir `new("xx", "Nombre nativo")` a `LocalizationService.SupportedLanguages`.
3. (Aparece automáticamente en el desplegable: `SettingsViewModel.RebuildLanguageChoices`.)

El idioma de texto del libro (TTS, OCR, diccionarios, traducción) es independiente del de la interfaz.

## 11. Toolbars, barras y paneles

### 11.1 Toolbars de lector

**Estructura (ReaderView):** `Grid RowDefinitions="Auto,*,Auto"` → `TopToolbar` (fila 0, `ZIndex=30`), `MainReaderArea` (fila 1), `BottomBar` (fila 2). Toolbar superior en `Grid ColumnDefinitions="*,Auto,*"`: izquierda (navegación), centro (grupos *Ajuste*, *Modo de vista*, *Opciones rápidas*, *Zoom/efectos/OCR*) y derecha (info de imagen, añadir a biblioteca, exportar, nocturno, ajustes, ayuda, pantalla completa). Cada grupo es un `Border` redondeado con `StackPanel` horizontal de `Button.tb-icon`.

**Estado activo:** `Classes.active="{Binding IsFitWidth}"` conmuta la clase CSS `.active`. **Habilitación** con `IsEnabled="{Binding CanChangeFitOrZoom}"`; **visibilidad** con `IsVisible` (p. ej. el desplegable de vista guiada solo si `IsGuidedViewActive`). **Tooltips** localizados.

**Auto-ocultación (ReaderView y EpubReaderView):**

```mermaid
stateDiagram-v2
  [*] --> Visible: ShowBars=true (modo normal)
  Visible --> Oculta: ShowBars=false (tecla H / fullscreen)
  Oculta --> Revelada: puntero en zona de borde (16 px)
  Revelada --> Pendiente: puntero sale de la zona
  Pendiente --> Oculta: tick de 500 ms (DispatcherTimer)
  Pendiente --> Revelada: puntero vuelve
```

- `ApplyBarsLayoutMode()` mueve `MainReaderArea` entre `Row=1` y `Row=0,RowSpan=3` (las barras flotan sobre el contenido) y cambia `Opacity`/`IsHitTestVisible`. La transición de opacidad es `DoubleTransition 150 ms` declarada en AXAML.
- `OnRootPointerMoved` (Tunnel + `handledEventsToo`) detecta la proximidad a los bordes (`EdgeRevealZonePx = 16`) y arranca/para `_topHideTimer`/`_bottomHideTimer`.
- `ShouldKeepBarsVisible()` impide ocultar mientras se hace *scrub*, se edita la página, hay efectos abiertos o los ajustes están abiertos (consulta `MainWindow.DataContext` vía `FindAncestorOfType<MainWindow>`).
- En pantalla completa también se oculta el **cursor** (`_cursorHideTimer`, 2,5 s) salvo con paneles abiertos.
- La barra de título y pestañas se ocultan con `IsVisible="{Binding !IsFullscreen}"` / `ShowTabsBar`.

### 11.2 Toolbar flotante de selección (EPUB)

`SelectionToolbar` (`ZIndex=35`) es un `Border` dentro del host de lectura con `RenderTransform = TranslateTransform`. Se muestra al seleccionar texto en un `SelectableTextBlock` o `JustifiedParagraphControl`:

1. `ShowSelectionToolbarNear(control)` guarda el control activo y lo hace visible.
2. `UpdateSelectionToolbarPosition()` obtiene los límites de la selección (`GetSelectionBoundsInControl`), los traslada a coordenadas de `ReadingHost` con `TranslatePoint`, centra la barra sobre la selección, la coloca **encima** (o debajo si no cabe) y la **acota** (`Math.Clamp`) con margen 12 px.
3. Se reposiciona en `ChapterScroll.ScrollChanged`.
4. Acciones: copiar, resaltar con color (`HighlightColor_Click`), nota (`SelectionNote_Click` → `NoteModalOverlay`), diccionario (`SelectionDictionary_Click` → `vm.LookupWord`), traducir, TTS desde aquí.
5. Los `ContextMenu` del texto se crean por código (`CreateTextContextMenu`).

### 11.3 Ventanas flotantes / paneles

Son **paneles internos (no ventanas del SO)**: `Border` con `ZIndex` alto, `HorizontalAlignment=Left`, `VerticalAlignment=Top`, y `RenderTransform = TranslateTransform(x,y)` que se modifica al arrastrar. Se pueden ver en:

| Panel | Vista | Movible | Redimensionable |
|---|---|---|---|
| Progreso de conversión batch | `MainWindow` (`BatchProgressPanel`, Z 55) | Sí (cabecera, cursor `SizeAll`) | Sí (asas `H`/`V`/`HV` vía `Tag`) |
| Diccionario | `EpubReaderView` (`DictionaryPanel`) | Sí | — |
| Traducción local | `EpubReaderView` (`TranslationPanel`) | Sí | Sí (`E`, `S`, `SE`) |
| Reproductor TTS y ajustes TTS | `EpubReaderView` (`TtsPlayerPanel`, `TtsSettingsPanel`) | Sí | — |
| Diálogo OCR, texto de panel guiado, opciones de vista guiada | `ReaderView` (`OcrDialogPanel`, `GuidedPanelTextPanel`, `GuidedOptionsPanel`) | Sí | Parcial (altura) |
| Efectos de imagen, metadatos, marcadores | `ReaderView`/`EpubReaderView`/`LibraryView` | No (modales con backdrop `Pressed` para cerrar) | — |

**Algoritmo común** (ver ejemplo `TranslationPanel`):

- Posición: `TranslateTransform` guardado como campo; **primer posicionado** (`_xxxPositioned == false`) centra o ancla (`PositionOrClamp…Panel`) y luego respeta la posición del usuario.
- `SetClamped…Position(x,y)`: `Math.Clamp` entre `margin=12` y `root − panel − margin`, usando `Bounds` del panel o un tamaño por defecto si aún es 0.
- Se **re-acota** en `RootGrid.SizeChanged` para que no quede fuera tras redimensionar la ventana.
- Redimensionado: asas con `Tag="E|S|SE"`; calcula `Width/Height` dentro de `[Min…, root − offset − margin]`.
- `e.Source.FindAncestorOfType<Button>()` se usa para no iniciar arrastre al pulsar un botón del encabezado.
- Cierre limpio: `CloseTranslationPanel_Click` cancela la traducción (`CancellationTokenSource`) antes de ocultar; `DetachedFromVisualTree` también cancela.
- Visibilidad sincronizada con VM (`IsVisible="{Binding IsOpen}"`) o manual en code-behind.

**Ventana del SO real**: `AudioExportWindow` (`Window`). Se abre desde `EpubReaderView.OpenAudioExportDialogAsync`: crea el VM con `_vm.CreateAudioExportViewModel(...)`, `new AudioExportWindow { DataContext = vm }` y `await win.ShowDialog(owner)` (o `Show()` si no hay propietario). En `OnDataContextChanged` conecta `vm.RequestClose = Close` y `vm.BrowsePathAsync` (selector de archivo/carpeta). `Closing` se cancela si hay exportación en curso y se invoca `CancelOrCloseCommand`.

### 11.4 Modales por overlay

Patrón: `Grid Background="#99000000" IsVisible="{Binding IsXxxOpen}"` conteniendo un `Border` centrado. El VM tiene `IsXxxOpen`, texto y dos comandos (confirmar/cancelar). `MainWindow` coloca el foco (`Focus()` por `Dispatcher.UIThread.Post` en prioridad `Input`) en el botón seguro cuando la propiedad pasa a `true`, y el despachador de teclado gestiona Tab/Enter/Esc (ver §9.2). Los backdrops de ajustes/efectos/metadatos cierran con `PointerPressed`.

### 11.5 Menús contextuales y flyouts

- En XAML: `<Border.ContextMenu>` (ExplorerView), `<Button.Flyout><MenuFlyout>` (EpubReaderView).
- Por código: `LibraryView.BuildItemContextMenu/BuildCollectionContextMenu` crean `ContextMenu { ItemsSource = items }` en `ContextRequested`, tras comprobar `CanShowContextMenuForSelection()`; el contenido depende del tipo y selección múltiple.

### 11.6 Cuadros de diálogo del sistema

`MainWindow` expone `PickComicFileAsync`, `PickComicFolderAsync`, `PickSaveCbzFileAsync`, `PickExportFolderAsync`, `PickLogFileAsync`, `PickMultipleComicFilesAsync` basados en `StorageProvider`, y los **asigna a delegados de los VMs** en `WireWindowEvents`. Esto mantiene a los VMs testables y sin dependencia de `TopLevel`. Portapapeles igual: `vm.CopyTextToClipboard`.

## 12. Controles personalizados

### 12.1 `ComicCanvasControl` (SkiaSharp)

- `Control` con `StyledProperty` para bitmap izquierdo/derecho (`SharedBitmap`), modo de ajuste, zoom, rotación, brillo, contraste, nitidez, etc. `OnPropertyChanged` invalida el render.
- `Render` crea un `ComicDrawOperation : ICustomDrawOperation` que usa `ISkiaSharpApiLeaseFeature` para dibujar directamente con Skia (`DrawPages`, `CreateFilteredPaint` con `SKColorFilter`, muestreo según escala).
- Funciones: pan con límites (`ClampPan`), zoom anclado al cursor, **lupa** (`DrawMagnifier`), selección rectangular para OCR (`CaptureRegionAtOriginalResolution` re-extrae a resolución original), **vista guiada** por viñetas con animación (`ComputeGuidedTarget`, `StepGuidedAnimation`) y resaltado de texto detectado.
- Se comunica por eventos CLR hacia `ReaderView`, que los traduce en cambios del VM.
- `SharedBitmap` evita copiar/liberar un `SKBitmap` aún en uso por el hilo de render.

### 12.2 `JustifiedParagraphControl`

Dibuja párrafos justificados con `TextLayout` y `TextRunProperties` por spans (negrita, cursiva, enlaces, resaltados), gestiona su propia selección por puntero y expone `GetSelectionBounds()` para colocar la toolbar flotante.

### 12.3 `ColorSwatchButton`

Botón de muestra de color para temas/subrayados.

## 13. Servicios y flujos de dominio

### 13.1 Apertura de cómic

```mermaid
sequenceDiagram
  participant U as UI/Teclado/Pipe/Drop
  participant MW as MainWindowViewModel
  participant F as ComicSourceFactory
  participant R as ReaderViewModel
  participant C as PageCacheManager
  U->>MW: OpenComicAsync(path)
  MW->>MW: ¿existe? (si no: diálogo "quitar de biblioteca")
  MW->>MW: IsLoading + LoadingMessage
  MW->>F: Open(path) (Task.Run)
  F-->>MW: IComicSource (Zip/Rar/7z/Tar/Pdf/Folder/Epub)
  MW->>R: new ReaderViewModel(source, settings, loc, ...)
  R->>C: new PageCacheManager(source, imgProc)
  MW->>MW: tab.SetReader(R), eventos, ¿"continuar donde lo dejaste"?
  R->>C: StartPrecache(index, N)
```

`ComicSourceFactory.DetectArchiveFormat` identifica el contenedor por firma (no solo extensión). `NaturalSortComparer` ordena las páginas de forma natural. `ComicInfoParser` lee `ComicInfo.xml`.

### 13.2 `PageCacheManager`

Cachea tamaños y bitmaps ya procesados (auto-niveles/auto-recorte), invalida el procesado al cambiar filtros, precarga alrededor de la página actual y expulsa fuera de la ventana (`EvictOutside`). Las páginas del modo webtoon (`WebtoonPageViewModel`) cargan perezosamente al entrar en el viewport (`EffectiveViewportChanged`).

### 13.3 Lector de libros

`EpubBook`, `Fb2Parser`, `MarkdownBookParser`, `TextBookParser` → `EpubHtmlParser` produce bloques (`EpubContentBlock`/`EpubInlineSpan`); `EpubReaderViewModel` pagina (usa `PageHeightMeasurer`, función que inyecta la vista para medir con el layout real), gestiona TOC (`EpubTocItem`), búsqueda, anotaciones (`EbookAnnotationRepository`), fuentes embebidas (`EpubFontService`).

### 13.4 TTS y audio

`ITtsService` con `CompositeTtsService` (Windows SAPI por COM + Piper vía Sherpa-ONNX). `PiperVoiceDiscovery/Catalog` localizan voces en `voices/`. `OpenAlAudioPlayer` (Silk.NET.OpenAL) reproduce; `AudioExportService` exporta capítulo/libro (FFmpeg embebido). El resaltado de la frase en curso se pinta con `TtsHighlightBrush`.

### 13.5 OCR y traducción

`HybridOcrService` → `WindowsOcrService` (WinRT) u `OnnxOcrService` (PaddleOCR). `OcrTextPostProcessor` limpia texto. Descubrimiento de modelos por carpeta (`OcrModelDiscovery`, `TranslationModelDiscovery`) y catálogos descargables (`PluginDownloadService`, `*.bat`). `OnnxTranslationService` (+ `SentencePieceUnigramTokenizer`) soporta opus-mt directo, **puentes** (A→EN→B) y NLLB; informa progreso por segmentos con `IProgress<TranslationProgress>`.

### 13.6 Diccionario

`StarDictService`/`DictionaryService` leen `.ifo/.idx/.dict(.dz)/.syn` de `dictionaries/`.

### 13.7 Cómic efímero del portapapeles

`ClipboardComicSource` (`Services/Sources/`) implementa `IComicSource` con una única página decodificada en memoria y ruta virtual `clipboard://{guid}`. `PlatformService.GetClipboardImagePngAsync` lee la imagen: en Windows por Win32 (formato registrado `PNG` → `CF_DIBV5`/`CF_DIB` con conversión de DIB en `DibToSKBitmap` → `CF_HDROP` para archivos de imagen copiados) y, como alternativa, formatos de imagen vía `IClipboard`. Entradas: **Ctrl+V / Shift+Ins en la Biblioteca** (`HandleLibraryKeyDown`) y el item del flyout del botón «+» (`OpenClipboardComicCommand`, habilitado dinámicamente en `MenuFlyout.Opening` vía `RefreshClipboardImageStateAsync`). `MainWindowViewModel.OpenClipboardInTabAsync` crea el `ReaderViewModel` con `isFromClipboard: true` e `isNotInLibrary: true` directamente, sin overlay de progreso. En ese modo se ocultan ➕ añadir a biblioteca (`ShowAddToLibraryButton`), ★ marcapáginas y 📁 abrir carpeta, se bloquea la navegación a cómic adyacente (`HandleComicBoundary`/`OpenAdjacentComicAsync`) y la pestaña se excluye del guardado de sesión (`PersistSession`). Sin ✕ de metadatos: no hay `ComicInfo.xml` y `HasMetadata` es false.

## 14. Persistencia (SQLite)

`AppDatabase` crea la conexión (`CreateConnection`), el esquema (`Initialize`) y migraciones incrementales (`EnsureColumnExists`, `MigrateLibraryCollectionsIfNeeded`). Repositorios:

| Repositorio | Contenido |
|---|---|
| `SettingsRepository` | Tabla `Settings(Key, Value)`; `Load()` mapea a `AppSettings` con `TryParse` + `Clamp`; `Set(key, value)` por propiedad. |
| `LibraryRepository` | Entradas, colecciones, etiquetas, progreso, favoritos. |
| `ThumbnailCacheRepository` | Miniaturas; purga huérfanos al arrancar (en `Task.Run`). |
| `SessionRepository` | Pestañas abiertas. |
| `EbookAnnotationRepository` | Marcadores, subrayados, notas. |
| `EffectPresetRepository` | Presets de efectos de imagen. |
| `ExplorerRepository` | Marcadores/colecciones del explorador. |

Concurrencia: `SettingsRepository` usa un `lock`; cada operación abre/cierra su propia conexión.

## 15. Pruebas

`tests/LupasReader.Tests` (xUnit, acceso a `internal` por `InternalsVisibleTo`): `ComicReaderTests`, `ExplorerTests`, `MarkdownTableTests`, `StarDictTests`, `TranslationTests`. `LocalizationService` soporta carga desde disco para que sea testeable sin Avalonia; `SingleInstanceService.CreateServerForTest` permite probar el pipe.

## 16. Empaquetado y operación

`buildApp.bat`, `buildAppStandAlone.bat`, `buildPortable.bat` (carpeta `publish/win-x64-portable`); `download*.bat` obtienen los modelos/voces/diccionarios opcionales. Ajustes y datos en SQLite (ruta vía `AppDatabase.GetDefaultDatabasePath`); log con `LogService`. El manifiesto (`app.manifest`) y `BuiltInComInteropSupport` son necesarios para COM (SAPI) y WinRT.

## 17. Observaciones de diseño

**Fortalezas**
- Separación clara VM/servicios; los VMs no tocan diálogos nativos ni `TopLevel` (callbacks inyectados).
- i18n en caliente muy simple y robusta (cascada de *fallback*).
- Auto-hide, arrastre y acotado de paneles consistentes.
- Estrategias intercambiables para formatos, OCR y TTS.

**Puntos a vigilar**
- Ficheros muy grandes (`ReaderViewModel` ≈ 141 KB, `EpubReaderView.axaml.cs`, `MainWindow.axaml.cs` con ~1 200 líneas y un `OnKeyDown` monolítico): candidatos a dividir (p. ej. un `KeyBindingService`/mapa de atajos por contexto, y un comportamiento reutilizable `DraggablePanelBehavior`).
- La lógica de arrastre/acotado de paneles está **duplicada** (batch, diccionario, traducción, TTS, OCR, guiada): extraer a un `Behavior`/helper común.
- `AppSettings` compartido y mutable sin notificación: la sincronización entre VMs depende de eventos manuales (`LibraryCardScaleChanged`, `LoadFromAppSettings`).
- Dependencias Win32/COM/WinRT (`PlatformService`, SAPI, Windows OCR) limitan la portabilidad; existen *Null Objects* para degradar.
- Textos precomputados en VMs no siguen automáticamente el cambio de idioma.
- No hay `ViewLocator`; añadir un nuevo modo de pestaña requiere tocar `TabViewModel`, `MainWindow.axaml` y `MainWindowViewModel`.

## 18. Guía rápida para extender

| Tarea | Pasos |
|---|---|
| Nuevo atajo | `MainWindow.OnKeyDown` (switch contextual) + añadirlo al panel de ayuda (`HelpDialog.axaml` + claves `help.*`) |
| Nuevo botón de toolbar | `Button.tb-icon` en `ReaderView.axaml`; `[RelayCommand]` en VM; `ToolTip.Tip="{Binding Loc[...]}"` + clave en los 6 JSON |
| Nuevo formato de cómic | Implementar `IComicSource`; registrarlo en `ComicSourceFactory.Open/DetectArchiveFormat`; extensión en `ComicSourceHelpers.IsSupportedComicFile` |
| Nuevo panel flotante | `Border` con `ZIndex`, `RenderTransform=TranslateTransform`, copiar el patrón de arrastre + clamp (§9.3 / §11.3) |
| Nuevo diálogo modal | Overlay `Grid` en `MainWindow.axaml` + `IsXxxOpen` + comandos en `MainWindowViewModel` + rama en `OnKeyDown` |
| Nuevo servicio | Interfaz + implementación; `services.AddSingleton` en `App.ConfigureServices` |
| Nuevo idioma | Ver §10.5 |
