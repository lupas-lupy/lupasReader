<p align="center">
  <img src="src/LupasReader/Assets/icon.png" height="128" alt="Logo">
</p>

<h1 align="center">LupasReader</h1><br/>

**LupasReader** es un lector de cómics, manga y libros electrónicos (eBooks) para escritorio, multiplataforma (**Windows**, **macOS** y **Linux**), rápido, ligero y desarrollado de forma nativa en **.NET 10** y **Avalonia UI**.

Ofrece una biblioteca local persistente en SQLite, gestión de múltiples pestañas mixtas (cómics y eBooks abiertos simultáneamente), un visor de cómics con filtros de imagen en tiempo real, lupa, Webtoon y exportación a CBZ, y un lector nativo de EPUB/FB2/MD con soporte de paginación, justificado completo de columna y tipografías personalizadas.

Web Oficial: http://reader.lupasfreeware.org

### Idiomas soportados

La interfaz detecta automáticamente el idioma del sistema y permite cambiarlo **en caliente** (sin reiniciar) desde **Ajustes → Apariencia**:

- **Español** (`es`)
- **English** (`en`)
- **Italiano** (`it`)
- **Français** (`fr`)
- **Português** (`pt`)
- **Català** (`ca`)

---

## Formatos soportados

| Formato | Descripción |
| :--- | :--- |
| **CBZ / ZIP** | Archivos comprimidos en formato ZIP con páginas de imagen y soporte de metadatos `ComicInfo.xml`. |
| **CBR / RAR** | Archivos comprimidos en formato RAR / RAR5. |
| **CB7 / 7z** | Archivos comprimidos en formato 7-Zip. |
| **CBT / TAR** | Archivos comprimidos en formato TAR (incluyendo variantes TAR comprimidas). |
| **PDF** | Documentos PDF renderizados página a página mediante `PDFtoImage`. |
| **EPUB** | Libros electrónicos **EPUB 2 y EPUB 3** con lector nativo. Si el EPUB es de solo imágenes (cómic/manga), se detecta automáticamente y se abre en el visor de cómics. |
| **FB2 / FB2.ZIP** | Libros electrónicos FictionBook 2 (sin comprimir o en `.fb2.zip`) con metadatos, portada, capítulos, estilos e ilustraciones embebidas. |
| **Markdown (MD)** | Documentos `.md` / `.markdown` con división automática por capítulos, índice, estilos de texto, listas, citas, tablas GFM, bloques/etiquetas HTML e imágenes locales. |
| **TXT** | Archivos de texto plano con detección automática de capítulos/partes y divisores. |
| **Carpetas de imágenes** | Lectura directa de directorios locales con imágenes, incluyendo soporte para `ComicInfo.xml`. |

> Imágenes compatibles dentro de cómics y carpetas: **JPG/JPEG, PNG, WebP, BMP, GIF** y formatos soportados por SkiaSharp.

---

## Funcionalidades principales

### Biblioteca local y pestañas múltiples
- **Base de datos local (SQLite)**: almacena tu colección con portadas cacheadas (decodificadas en segundo plano), barra de progreso por obra, último acceso, búsqueda en tiempo real y ordenación (recientes, nombre o progreso).
- **Acceso rápido en portada (al pasar el cursor)**: tooltip con la ruta completa de cada obra y botones flotantes sobre la portada para ver la ficha de metadatos (`ℹ`, en cómics y eBooks con información), **abrir su carpeta en el Explorador (`🗂`)**, abrir la ubicación en el sistema (`📁`) o eliminar de la biblioteca (`✕`).
- **Pestañas mixtas, carga diferida, apertura sin biblioteca y sesión persistente**: abre varios cómics, eBooks y la pestaña del Explorador a la vez en pestañas independientes sin reutilizar ni cerrar pestañas activas (ni Biblioteca ni Explorador); al iniciar se prioriza la última pestaña activa (o el archivo abierto por CLI/Drag & Drop) y las demás pestañas se cargan bajo demanda al seleccionarlas. Los cómics y libros abiertos desde el Explorador (o externamente si se desactiva en *Ajustes → Otros → Biblioteca*) pueden leerse con pestaña persistente entre sesiones sin añadirse automáticamente a la biblioteca, e incorporan un botón `➕` en la barra superior del visor para añadirlos bajo demanda en cualquier momento.
- **Explorador de archivos integrado (`L`)**: pestaña dedicada con panel lateral izquierdo unificado y redimensionable (carpetas arriba con `<Subir un nivel>`, selección y menú contextual *Marcar carpeta*; accesos rápidos y marcadores debajo, colapsable con `T`), barra de herramientas sobre la vista derecha (unidades, historial `Alt+←`/`→`/`↑`, `F5`, botones laterales del ratón, ruta en migas de pan clicables o editable, 5 filtros de extensión, buscador por nombre, 4 tamaños con `Ctrl + Rueda`, opción *"Mostrar tamaño"* y acceso a *Ajustes*), vista de directorios grandes filtrable cuando no hay archivos, navegación completa por teclado (flechas, `Shift`, `RePág`/`AvPág`, `Inicio`/`Fin`, `Enter`, tecla Menú `Apps`), carga en segundo plano de portadas cacheadas en SQLite y selección múltiple con menú contextual (*Abrir*, *Añadir a biblioteca*, *Enviar a conversión por lotes*, *Copiar ruta*, *Propiedades*).
- **Mantenimiento en *Ajustes → Otros***: consulta el tamaño de la base de datos en disco, compacta la base de datos (`VACUUM`) y vacía todas las miniaturas y portadas cacheadas (librería y explorador) con compactación automática.

### Lector de Cómics
- **Modos de lectura**: página simple, doble página (con opción de desfase de portada y detección automática de páginas panorámicas), **Webtoon** (scroll vertical continuo sincronizado a los Hz del monitor) y modo **Manga** (lectura de derecha a izquierda).
- **Zoom y encuadre**: zoom libre (`0,25×` a `4×`), doble clic para alternar zoom `2×` / restablecer, modos de ajuste (Ancho, Alto, Tamaño original), desplazamiento libre (*pan*), rotación de 90° persistente por cómic (`R`) o por página individual (`Shift+R`), **lupa en tiempo real** manteniendo pulsada la tecla `Z` y ocultación automática del cursor en pantalla completa.
- **Panel flotante no modal de Efectos** (`E` o desde el icono de efectos en la barra superior, distribuido en 2 columnas sin scroll):
  - **Presets de efectos**: guarda, carga y elimina combinaciones completas de ajustes y filtros.
  - **Niveles automáticos** y **Autorecorte de bordes** por cómic.
  - Deslizadores en tiempo real de **Brillo**, **Contraste**, **Nitidez**, **Gamma**, **Exposición** (Nivel de negro y Exposición EV), **Temperatura de color** (origen y destino en Kelvin) y **Saturación**, con botón de reinicio individual (`↺`).
  - **Filtros rápidos**: *Tono cálido / papel*, *Grises + limpiar fondo* e *Invertir colores*, además de comparativa rápida con la imagen original manteniendo pulsada la tecla **`O`**.
  - Selector de **color de fondo personalizado** para el lector y botón para restablecer los valores por defecto.
  - Se cierra automáticamente al pulsar fuera de la ventana o con `Esc`.
- **Marcadores y ficha `ComicInfo.xml`**: añade marcadores en cualquier página con descripción opcional (`Ctrl+D`), activa o desactiva el paso de página con clic desde la barra superior y consulta la ficha de metadatos `ComicInfo.xml` con `I`.
- **Barra de progreso interactiva (*scrubbing*)**: haz clic o arrastra sobre la barra inferior para previsualizar el número de página y capítulo; haz clic derecho o pulsa `Esc` para cancelar y volver a la página inicial.
- **Panel lateral de miniaturas y capítulos**: carga diferida, caché opcional en disco (SQLite) configurable según número mínimo de páginas, opción de mostrar u ocultar subcarpetas internas, 3 tamaños de miniatura (*Pequeño*, *Normal*, *Grande*), redimensionado fluido con ajuste automático por columnas (guardado por cómic) y paginación por teclado (`RePág`, `AvPág`, `Inicio`, `Fin`).
- **Navegación entre cómics de la misma carpeta**: avanza o retrocede al cómic adyacente con `Ctrl+→` / `Ctrl+←`, y configura qué hacer al llegar al principio o al final de un cómic (*Preguntar*, *Automático* o *No hacer nada*).
- **Lectura guiada por viñetas (Smart Panel / Guided View, `G`)**: detección automática de viñetas/paneles en páginas de cómic y manga mediante SkiaSharp (`ComicPanelDetectorService`) con zoom y encuadre suave viñeta a viñeta, lectura en voz alta secuencial bloque a bloque (OCR + TTS), opción de conversión a minúsculas antes de leer, resaltado personalizable (color, grosor y fondo con transparencia) sobre el bloque de texto activo y panel de opciones movible.
- **OCR en cómic y manga (`C` / selección rectangular)**: captura a resolución original con los filtros activos aplicados y reconocimiento mediante **motor dual**: **Windows OCR** nativo o **motor neuronal multiplataforma ONNX** (`OnnxOcrService` con modelos PaddleOCR / RapidOCR en `ocr\`, descargables con `downloadOcrModels.bat` o desde *Ajustes → Plugins*). Incluye diálogo movible con selector de motor (cuando hay modelos ONNX), selector de idioma, copia, envío a traductores web y lectura en voz alta (TTS) con configuración de voz propia.
- **Menú contextual en página simple**: clic derecho sobre la imagen para exportar o copiar al portapapeles tanto la imagen con filtros aplicados como la imagen original sin filtros.
- **Exportación individual y conversión múltiple a CBZ**: convierte y exporta uno o varios cómics en cola (con soporte de **Drag & Drop** de archivos y carpetas) a `.cbz` con compresión **WebP**, **PNG** o **JPG**, aplicando efectos, autorecorte y rotación, conservando `ComicInfo.xml`, con progreso en segundo plano, escalado opcional, procesamiento multihilo y cancelación segura mediante **SkiaSharp**.

### Lector nativo de eBooks (EPUB, FB2, MD, TXT)
- **Motor EPUB 2 y EPUB 3 sin dependencias externas**: lectura de metadatos, portada, *spine* y tabla de contenidos jerárquica (`nav.xhtml` / `toc.ncx`), además de apertura automática en el visor de cómics cuando un EPUB contiene únicamente imágenes. Compatible también con **FB2 / FB2.ZIP**, **Markdown** y **TXT**.
- **Índice lateral (TOC)**: panel lateral redimensionable libremente con árbol jerárquico de capítulos y subsecciones (navegación precisa por anclas HTML `#fragment` y respaldo por título) y resaltado del capítulo activo.
- **Dos modos de lectura**:
  - **Scroll continuo por capítulo**, respetando los cuatro márgenes configurados.
  - **Modo paginado**, con cálculo exacto de altura por página sin cortes de línea, paso de página opcional pulsando en los laterales izquierdo/derecho (activable/desactivable desde la barra superior), selección de texto arrastrando con el ratón y copia al portapapeles con `Ctrl+C` / `Ctrl+Insert`.
- **Marcadores, subrayados y notas**:
  - **Marcadores de página** (`Ctrl+D`) y acceso rápido desde la pestaña lateral *Marcadores y Notas*.
  - **Subrayado multicolor** (amarillo, verde, azul, rosa y rojo claro) y **notas sobre el texto** desde la barra flotante de selección, con botón en la barra superior para **mostrar u ocultar subrayados y notas** al instante, además de botón de **ficha de metadatos (`ℹ`)** cuando el libro contiene información editorial.
- **Búsqueda y traducción**:
  - **Búsqueda en todo el libro** (`Ctrl+F`) con contador de coincidencias, navegación anterior/siguiente y opción de coincidencia de mayúsculas/minúsculas.
  - **Traducción rápida en menú contextual**: clic derecho sobre cualquier selección para copiar o **traducir** en el navegador del sistema con **Google Translate**, **DeepL** o **Bing Translator**.
- **Diccionario offline integrado (StarDict)**:
  - Consulta definiciones, traducciones y sinónimos desde la barra superior (`📖`), la barra flotante de selección o el menú contextual, con panel flotante movible y pronunciación por TTS (`🔊`).
  - Lee diccionarios en formato **StarDict** (`.ifo` + `.idx`/`.idx.gz` + `.dict`/`.dict.dz` + `.syn`) ubicados en `dictionaries\` junto al ejecutable o en `%AppData%\LupasReader\dictionaries\`.
  - Incluye el script **`downloadDictionaries.bat`** en la raíz del repositorio para descargar automáticamente diccionarios **FreeDict** (`eng-spa`, `spa-eng`), **WikDict** (`wikdict-en-es`, `wikdict-es-en`) y **Wiktionary** (`wikt-es`, `wikt-en`, con `-all`, `-appdata` y `-o <carpeta>`).
- **Lectura en voz alta (TTS: Sistema Windows + Piper / `sherpa-onnx` offline)**:
  - **Reproductor flotante movible** con controles de párrafo anterior/siguiente, reproducir/pausar, detener e inicio desde el texto seleccionado. La lectura continúa sin pausarse al cambiar de página o capítulo (y oculta el resaltado si el párrafo activo no está en la página visible).
  - **Motor dual (Sistema + Neuronal offline)**: compatible con voces de Windows (**OneCore** y **SAPI5** clásicas) y con voces neuronales offline multiplataforma (**Piper / `sherpa-onnx`** reproducidas vía **OpenAL Soft**). Las voces Piper se detectan automáticamente en `voices\<idioma>\<voz>\` (junto al ejecutable o en `%AppData%\LupasReader\voices\`) y se preparan en su primer uso junto con `espeak-ng-data`. Incluye un catálogo integrado con **23 voces comunes agrupadas por idioma** descargables desde *Ajustes → Plugins → Voces (TTS)*, además del script `downloadVoices.bat` para descargar voces (`es_ES`, `es_MX`, `es_AR`, `en_US`, `en_GB`, `it_IT`, `fr_FR`, `pt_BR`, `ca_ES`, `-all`, `-q x_low|low|medium|high`) y `espeak-ng-data` (`-espeak`).
  - **Panel de configuración de voz**: selección de **idioma**, **voz** (con distintivo `Piper` / `Sistema`, botón de recargar `↻` y acceso rápido a la carpeta `voices`), **dispositivo de salida de audio**, **velocidad**, **tono (*pitch*, en voces del sistema)**, **volumen**, **pausa entre párrafos** (`0–1000 ms`), **temporizador de apagado** (15, 30, 60, 90, 120, 180, 240 min o fin del capítulo actual), resaltado del párrafo activo, avance automático de capítulo y seguimiento automático en modo scroll.
  - **Exportación de audio (Capítulo y Libro)**: botón de guardar en el reproductor TTS para exportar el capítulo actual o un rango/libro completo (en archivos separados o unido en un solo archivo) a **MP3** (`64`–`320 kbps`, con metadatos ID3 y portada) o **WAV PCM**, usando `ffmpeg` (embebido en Windows) y ventana modal de progreso.
- **Justificado real de columna completa**: alinea todos los párrafos al mismo ancho horizontal manteniendo la última línea alineada a la izquierda (o justificada cuando el párrafo continúa en la página siguiente).
- **Personalización completa** (desde el botón `Aa`, la barra superior y *Ajustes → eBook*):
  - **Temas**: *Oscuro*, *Claro*, *Sepia* y *Personalizado* (con selector de color completo para fondo y texto).
  - **Tipografía, tamaño e interlineado**: incremento/reducción rápida (`A−` / `A+`), ajuste de interlineado, botón de justificado y **slider de ancho de columna** en la barra superior (`480 px` hasta el máximo de la ventana menos márgenes).
  - **Márgenes independientes**: control separado de margen superior, inferior, izquierdo y derecho.
- **Fuentes del sistema y fuentes personalizadas (carpeta `fonts/`)**:
  - Incluye perfiles predefinidos (*Serif*, *Sans-serif*, *Monoespaciada*) y detecta automáticamente todas las fuentes instaladas en el sistema.
  - **Fuentes portables y de usuario**: puedes colocar tus archivos **`.ttf`** o **`.otf`** en una carpeta **`fonts`** junto al ejecutable (`LupasReader.exe`) o, si no existe, en **`%AppData%\LupasReader\fonts\`**. LupasReader los descubrirá y cargará automáticamente para que puedas seleccionarlos al leer tus EPUB (compatible también con versiones portables o *standalone*).

### Ajustes e interfaz inmersiva
- **Ventana de Ajustes organizada por pestañas**: *Apariencia*, *Cómic* (con submenú vertical: *Lectura*, *Efectos*, *Miniaturas*, *Lupa*, *Precarga*, *Convertir*), *eBook* (con submenú vertical: *Lectura*, *Página*), *Explorador* (comportamiento por unidad y adición automática a la biblioteca), *Sistema* (asociación de archivos en Windows), **Plugins** (con submenú vertical para *Fuentes Externas*, *Exportar MP3 (FFmpeg)*, *Diccionarios*, *Voces TTS*, *OCR Neuronal ONNX* y *Traducción Neuronal ONNX* con modelos Opus-MT Int8/FP32 y NLLB-200 600M/1.3B) y *Otros* (*Biblioteca*, base de datos y logs).
- **Experiencia de uso**: barra de título personalizada dinámica según la vista activa (*Biblioteca*, ruta del *Explorador*, título de *Cómic* o *Libro [Capítulo]*), tema claro/oscuro, filtro nocturno global, pantalla completa (`F11`) con aparición automática de las barras superior e inferior al acercar el ratón (permaneciendo siempre visibles en modo ventana), **Drag & Drop** de archivos o carpetas y apertura directa desde línea de comandos.
- **Atajos personalizables**: desde el diálogo de Ayuda (`F1`) puedes reasignar cualquier atajo pulsando su insignia y capturando la nueva combinación, con detección de conflictos, aviso al solapar una acción existente, distintivo de atajos modificados y **restauración individual o de todos los atajos a sus valores por defecto**. Las asignaciones se guardan en la base de datos SQLite y se aplican en caliente a todos los visores.

---

## Stack tecnológico

| Tecnología | Uso |
| :--- | :--- |
| **.NET 10.0 (C#)** | Plataforma y lenguaje principal de la aplicación. |
| **Avalonia UI 11.2.3** | Framework de interfaz multiplataforma (`Avalonia`, `Avalonia.Desktop`, `Avalonia.Themes.Fluent`, `Avalonia.Fonts.Inter`, `Avalonia.Controls.ColorPicker`, `Avalonia.Controls.ItemsRepeater`, `Avalonia.Skia`). |
| **CommunityToolkit.Mvvm 8.3.2** | Arquitectura MVVM, comandos y propiedades observables. |
| **SkiaSharp** *(vía `Avalonia.Skia`)* | Decodificación y renderizado de imágenes, brillo/contraste/nitidez, niveles automáticos, autorecorte de bordes, lupa y exportación a CBZ. |
| **SharpCompress 0.50.12** | Lectura de archivos comprimidos CBZ/ZIP, CBR/RAR y CB7/7z. |
| **PDFtoImage 5.0.0** | Renderizado de páginas desde documentos PDF. |
| **Motor EPUB nativo** | Análisis y renderizado propio de EPUB 2 / EPUB 3 con `System.IO.Compression` y `System.Xml.Linq`. |
| **Microsoft.Data.Sqlite 11.0.1** | Persistencia de la biblioteca, progreso de lectura, sesión, atajos personalizados y caché de miniaturas. |
| **SQLitePCLRaw.lib.e_sqlite3 3.53.4.1-pre1** | Binario nativo de SQLite incluido en la compilación. |
| **Microsoft.Extensions.DependencyInjection 11.0.1** | Contenedor de inyección de dependencias. |
| **Microsoft.ML.Tokenizers 1.0.2** | Tokenizador SentencePiece unigram para los modelos de traducción neuronal ONNX. |
| **Tmds.DBus.Protocol 0.21.3** | Integración con el escritorio Linux (asociación de archivos y notificaciones). |
| **sherpa-onnx (`org.k2fsa.sherpa.onnx` 1.12.x)** | Síntesis de voz neuronal offline (modelos Piper/VITS) multiplataforma. |
| **ONNX Runtime (`Microsoft.ML.OnnxRuntime.Managed` 1.17.1) + Windows OCR** | Motor OCR híbrido: reconocimiento neuronal offline multiplataforma (PaddleOCR/RapidOCR) y OCR nativo de Windows (`Windows.Media.Ocr`). |
| **Silk.NET.OpenAL 2.22.0 + OpenAL Soft (`Silk.NET.OpenAL.Soft.Native` 1.23.1)** | Reproducción de audio PCM multiplataforma para el motor TTS neuronal. |
| **FFmpeg** | Codificación a MP3 con metadatos ID3/portada y unión de capítulos en exportación de audio. |
| **xUnit 2.9.2** | Suite de pruebas unitarias (11 archivos: lector de cómics, explorador, EPUB, PDF, atajos, TTS, audio, StarDict, traducción y tablas Markdown). |

---

## Atajos de teclado y ratón

> Las tablas siguientes muestran los **atajos por defecto**. Todos ellos son reasignables desde el diálogo de Ayuda (`F1`), y las modificaciones se persisten entre sesiones.

### Generales y pestañas
| Atajo | Acción |
| :--- | :--- |
| `Ctrl + O` | Abrir archivo (cómic, PDF o EPUB) |
| `L` | Abrir / activar pestaña del Explorador de archivos |
| `Ctrl + T` | Nueva pestaña (biblioteca) |
| `Ctrl + W` | Cerrar pestaña actual |
| `Ctrl + Tab` / `Ctrl + Shift + Tab` | Siguiente / anterior pestaña |
| `F11` | Alternar pantalla completa |
| `H` | Mostrar / ocultar barras en modo ventana |
| `S` | Abrir / cerrar Ajustes |
| `F1` | Abrir / cerrar Ayuda (incluye la personalización de atajos) |
| `Esc` | Cancelar *scrubbing*, cerrar lupa / ayuda / ajustes / efectos / miniaturas, salir de pantalla completa o volver a la biblioteca |

### Navegación
| Atajo | Acción |
| :--- | :--- |
| `→` / `AvPág` / `Espacio` | Página o paso siguiente *(invertido en modo Manga)* |
| `←` / `RePág` / `Retroceso` | Página o paso anterior *(invertido en modo Manga)* |
| `↑` / `↓` *(en Webtoon)* | Desplazamiento suave arriba / abajo |
| `RePág` / `AvPág` *(en Webtoon)* | Desplazar `2/3` de la página actual arriba / abajo |
| `Inicio` / `Fin` | Primera / última página (en cómic) o primer / último capítulo (en EPUB) |
| `Ctrl + →` / `Ctrl + ←` | Abrir cómic siguiente / anterior en la misma carpeta |
| `T` | Mostrar / ocultar panel de miniaturas (cómic) o índice TOC (EPUB) |

### Visor de Cómics
| Atajo | Acción |
| :--- | :--- |
| `D` | Cambiar modo de vista (Simple / Doble / Webtoon) |
| `W` | Activar modo Webtoon |
| `M` | Activar / desactivar modo Manga (derecha a izquierda) |
| `F` | Ciclar ajuste de página (Ancho / Alto / Original) |
| `A` | Activar / desactivar niveles automáticos |
| `E` | Abrir / cerrar panel flotante de efectos |
| `R` / `Shift + R` | Rotar cómic 90° / rotar página actual 90° |
| `Ctrl + D` | Añadir o editar marcador en la página actual |
| `I` | Mostrar ficha de metadatos `ComicInfo.xml` |
| `G` | Activar / desactivar Lectura guiada por viñetas |
| `C` | Activar selección rectangular de OCR |
| `+` / `−` / `0` | Aumentar zoom / reducir zoom / restablecer zoom |
| `Doble clic` | Alternar zoom `2×` / restablecer zoom |
| Mantener `O` | Comparar temporalmente con la imagen original sin filtros |
| Mantener `Z` | Activar lupa en tiempo real sobre el puntero |
| `RePág` / `AvPág` / `Inicio` / `Fin` *(en miniaturas)* | Paginar el panel lateral de miniaturas cuando tiene el foco |

### Lector de eBooks (EPUB)
| Atajo | Acción |
| :--- | :--- |
| `E` | Abrir / cerrar panel de opciones del eBook (`Aa`) |
| `J` | Activar / desactivar texto justificado |
| `Ctrl + F` | Buscar texto en el libro (insensible a mayúsculas/minúsculas por defecto) |
| `Ctrl + D` | Marcar / desmarcar la página actual |
| `+` / `−` | Aumentar / reducir tamaño de fuente |
| `Ctrl + C` / `Ctrl + Insert` | Copiar el texto seleccionado al portapapeles |
| Clic izquierdo en borde izquierdo / derecho | Página anterior / siguiente *(en modo paginado)* |
| Arrastrar con el ratón | Seleccionar texto *(en modo paginado)* |

### Ratón y archivos
- **Rueda del ratón / arrastrar**: desplazamiento o zoom sobre el visor según el modo activo.
- **Barra de progreso inferior**: clic o arrastre para saltar con vista previa; **clic derecho** o `Esc` cancela y vuelve a la posición anterior.
- **Arrastrar y soltar (*Drag & Drop*)**: suelta archivos o carpetas compatibles sobre la ventana para abrirlos directamente.

---

## Ejecutar en modo desarrollo y pruebas

### Requisitos previos
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)

### Restaurar y ejecutar
```bash
dotnet restore
dotnet run --project src/LupasReader/LupasReader.csproj
```

En Windows también puedes ejecutar directamente el script **`runApp.bat`** de la raíz del repositorio.

También puedes abrir un cómic o eBook directamente desde línea de comandos, o restablecer todos los datos locales (ajustes, biblioteca y caché) con `--reset`:
```bash
dotnet run --project src/LupasReader/LupasReader.csproj -- "ruta/al/archivo.cbz"
dotnet run --project src/LupasReader/LupasReader.csproj -- "ruta/al/libro.epub"
dotnet run --project src/LupasReader/LupasReader.csproj -- --reset
```

### Ejecutar las pruebas unitarias
```bash
dotnet test
```

---

## Compilar para distribución

### Scripts rápidos en Windows
El repositorio incluye tres scripts `.bat` en la raíz para generar compilaciones en `Release` para `win-x64`:
- **`buildApp.bat`**: genera versión dependiente del runtime de .NET 10 en `publish/win-x64-framework`.
- **`buildPortable.bat`**: genera versión **portable autocontenida** (no requiere .NET instalado) en `publish/win-x64-portable`.
- **`buildAppStandAlone.bat`**: genera un **ejecutable único autocontenido** en `publish/win-x64-standalone`.

### Comandos manuales con `dotnet publish`

**Windows (x64, autocontenido):**
```bash
dotnet publish src/LupasReader/LupasReader.csproj -c Release -r win-x64 --self-contained true -o publish/win-x64-portable
```

**Windows (x64, archivo único):**
```bash
dotnet publish src/LupasReader/LupasReader.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o publish/win-x64-standalone
```

**Linux (x64, autocontenido):**
```bash
dotnet publish src/LupasReader/LupasReader.csproj -c Release -r linux-x64 --self-contained true -o publish/linux-x64
```

**macOS (Apple Silicon / Intel):**
```bash
dotnet publish src/LupasReader/LupasReader.csproj -c Release -r osx-arm64 --self-contained true -o publish/osx-arm64
```

> **Consejo para distribución portable**: si quieres incluir tipografías personalizadas para EPUB junto con tu compilación, crea una carpeta `fonts/` al lado del ejecutable (`LupasReader.exe`) y copia dentro los archivos `.ttf` o `.otf`.
