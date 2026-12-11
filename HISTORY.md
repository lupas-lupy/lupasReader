# Historial de cambios — LupasReader

Registro cronológico de funcionalidades, mejoras y correcciones realizadas en el proyecto.

---

## Historial de commits Git

### `1449937` · 2026-12-11 — *new config properties, small fixes and small improvements*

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

### `265507b` · 2026-12-10 — *added lots of features, ebook marks, notes, colorize, texto to voice...*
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

### `db5067a` · 2026-12-10 — *minor improvements, rememeber window mode, allow empty library, some dialog converted to modals*
- Convertidos a modales los diálogos de *Continuar lectura* y *Exportación completada* para bloquear la interacción con el teclado mientras están abiertos.
- Añadido botón para vaciar toda la biblioteca con confirmación previa.
- Guardado y restauración automática de posición, tamaño, estado maximizado y pantalla completa al cerrar y reabrir la aplicación.
- Al intentar abrir un archivo inexistente desde la biblioteca, muestra el error y ofrece eliminarlo de la biblioteca.

### `0dd9087` · 2026-12-10 — *Allow to close tabs with middle mouse button*
- Cierre de pestañas mediante clic con el botón central del ratón.

### `d5fae8f` · 2026-12-10 — *Allow only one instance of the app*
- Implementada instancia única mediante *named pipes* (`SingleInstanceService`): al abrir otro archivo mientras la app está abierta, se abre en la instancia existente y trae la ventana al frente.

### `e396222` · 2026-12-10 — *Added MIT license*
- Añadidos `LICENSE` (licencia MIT a nombre de Ivan Anton Albarracin) y `THIRD-PARTY-NOTICES.txt`.

### `8ee1712` · 2026-12-09 — *Updated to inform oficial web page*
- Actualización de información de la página web oficial en la documentación.

### `e3a452f` · 2026-12-09 — *Lots of small improvements*
- 4 tamaños de miniaturas en biblioteca (*Pequeño*, *Normal*, *Grande*, *Extra Grande*) con almacenamiento de portadas a resolución 2×, ajuste por defecto en Apariencia y zoom rápido con `Ctrl++`, `Ctrl+-` y `Ctrl+rueda`.
- Tecla `F1` contextual: abre Ayuda en *Acerca de* desde la biblioteca y en *Navegación* desde el lector.
- Ignorado automático de entradas inválidas en `__MACOSX` al convertir/exportar cómics a CBZ.
- Opciones de eBook convertidas en panel flotante no modal con cierre al pulsar fuera y devolución del foco al lector.
- Reordenación de subsecciones de Ajustes y mejora del campo numérico de página en la barra de progreso.
- Añadido parámetro de línea de comandos `--reset` para restablecer los datos locales como instalación limpia.

### `df4d891` · 2026-12-08 — *updated adding /web to -gitignore*
- Creada la web promocional de LupasReader en `/web` y excluida del control de versiones en `.gitignore`.

### `3c51782` · 2026-12-08 — *Fixed eBook viewer when combine images and text in page mode*
- Corregido el cálculo de altura en modo paginado de eBook cuando una página combina imágenes y texto, y ajustada la primera imagen de portada a página completa respetando márgenes.

### `e6cbab3` · 2026-12-08 — *Added new shortcuts Effects/Justified*
- Añadido atajo `E` (Efectos en cómic / Opciones en eBook) y `J` (activar/desactivar justificado en eBook).
- Miniaturas de biblioteca adaptadas manteniendo proporción con bandas negras en portadas horizontales y corregido el recorte inferior al hacer scroll en la biblioteca.

### `eccc91e` · 2026-12-08 — *added support for FB2/CBT/MD/TXT*
- Implementado soporte para libros y cómics en formatos `CBT`, `FB2` / `FB2.ZIP`, `Markdown` (`.md`) y `TXT`.
- Actualizado `README.md` con descripción, idiomas soportados, formatos, funcionalidades, stack tecnológico, atajos, ejecución/pruebas, compilación y carpeta personalizada de fuentes.

### `fdb1f4e` / `c62d86e` · 2026-12-08 — *first commit*
- Lanzamiento inicial de **LupasReader** (.NET 8 + Avalonia UI 11 + SkiaSharp + SQLite):
  - Lector de cómics (`CBZ`, `CBR`, `CB7`, `PDF` y carpetas/imágenes) con vista simple, doble página y webtoon, modo manga, autorecorte de bordes, rotación, lupa, efectos en tiempo real (niveles automáticos, brillo, contraste, nitidez), filtro nocturno y exportación/conversión a CBZ.
  - Lector `EPUB` con modo scroll y paginado, índice, temas, tipografías, justificado personalizado, selección/copiado de texto y botones de color de ancho completo.
  - Biblioteca persistente en SQLite con pestañas múltiples, caché de miniaturas y precarga de páginas.
  - Interfaz localizada en 6 idiomas (`es`, `en`, `ca`, `fr`, `it`, `pt`).
