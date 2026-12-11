# Historial de cambios — LupasReader

Registro cronológico de funcionalidades, mejoras y correcciones realizadas en el proyecto.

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
