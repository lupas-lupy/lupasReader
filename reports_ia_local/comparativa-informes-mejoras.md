# Comparativa de informes de mejoras — LupasReader

**Fecha:** 2026-12-29
**Fuentes comparadas:**
- **LOCAL** = `reports_ia_local/informe-mejoras.md` (60 mejoras: ARQ-01..07, RND-01..12, CON-01..09, UX-01..08, DAT-01..12, IAA-01..08, I18N-01..04; clasificadas por dificultad 🟢/🟡/🔴).
- **GOOGLE** = `reports/MEJORAS.MD` (36 mejoras: MEJ-ARQ-01..08, MEJ-PERF-01..10, MEJ-ROB-01..08, MEJ-UX-01..06, MEJ-CAL-01..04; clasificadas por prioridad/alta-media-baja y esfuerzo).

## Resumen ejecutivo

| Categoría | Cantidad |
|---|---:|
| Total LOCAL | 60 |
| Total GOOGLE | 36 |
| ✅ Coincidencias directas (misma propuesta) | 7 |
| 🟡 Solapamiento parcial (mismo objetivo, enfoque distinto o empaquetado) | 20 |
| 🔵 Exclusivas de LOCAL | 33 |
| 🔴 Exclusivas de GOOGLE | 14 |
| Mejoras cubiertas por al menos una fuente | ~67 de ~76 únicas |

**Observaciones clave:**
- **Diferencia de alcance:** GOOGLE excluye explícitamente la corrección de bugs (remite a su BUGS.MD), por eso sus 36 entradas son deuda técnica/arquitectura; LOCAL mezcla correcciones de bugs con mejoras (CON-*, DAT-*, IAA-*, I18N-* son mayormente fixes). Al contrastar, las entradas parciales de LOCAL suelen ser fixes que GOOGLE deja implícitos en sus bugs.
- **Convergencia fuerte** en: descomponer God ViewModels (ARQ-01 = ARQ-01G), mover SQLite/I-O de UI a background (RND-04/07 = PERF-05G), Lease/RAII para `SharedBitmap` (ARQ-03 = ROB-05G), metadatos de origen en `EpubContentBlock` / anclaje TextQuote (DAT-11 = ARQ-04G) y virtualización real del scroll EPUB (RND-09 = PERF-03G).
- **GOOGLE aporta áreas que LOCAL no cubrió:** rendimiento de SQLite (tablas satélite BLOB, `synchronous=NORMAL`, CTE recursivo), `app.manifest` (longPath/DPI), permisos de escritura en carpetas portables, orientación EXIF, dependencias del csproj (versiones flotantes/prerelease), warnings de tests y limpieza de código muerto.
- **LOCAL aporta:** pipeline de render unificado por generaciones, RAII completo de refs Skia en los 6 sitios de uso, budget de páginas y tests de concurrencia de `PageCacheManager` (parcial), pan horizontal con rueda, flujo correcto de asociación UserChoice, `PRAGMA user_version` para migraciones, escritura async WAL para anotaciones, CsWinRT para OCR, y todo el bloque de fixes CON/DAT/IAA/I18N.
- **Divergencia de criterio detectedada:** para imágenes del EPUB exportado, LOCAL (UX-07) recomienda **JPEG por defecto** (compatibilidad fixed-layout) mientras GOOGLE (UX-06G) recomienda declarar **EPUB 3.3 + WebP**. Ambas son defendibles; si se adopta 3.3+WebP, conviene mantener JPEG como opción.

---

## 1. ✅ Coincidencias directas (7)

| LOCAL | GOOGLE | Propuesta | Nota |
|---|---|---|---|
| ARQ-01 + ARQ-04 🔴 | MEJ-ARQ-01 (Alta/Alto) | Descomponer God ViewModels (Reader 3.8k, Explorer 2.8k, Library 2.3k, Main 1.7k, Settings 1.6k) en colaboradores inyectables | GOOGLE detalla 5 colaboradores por VM; LOCAL solo Reader y Explorer/Settings. Completar con el desglose de GOOGLE |
| ARQ-03 🔴 | MEJ-ROB-05 (Media/Bajo) | `SharedBitmap`: API scoped/Lease `IDisposable` + aserción de double-release | Mismo diseño (`Acquire()/Lease`); GOOGLE añade `Debug.Assert` en underflow |
| RND-04 🟢 + RND-07 🟡 | MEJ-PERF-05 (Alta/Medio) | Eliminar SQLite/I-O/COM síncronos del hilo UI (sliders con debounce, RefreshDrives, TTS GetAudioOutputs, GetAllTags) | GOOGLE añade `GetVoices()` vía Registro y debounce de `TickFrequency` en ExportDialog |
| RND-06 🟢 | MEJ-PERF-10 (item O(n²)) | `CoverPickerRows`/`CoverPickerItems` con chunking lineal | Idéntico |
| RND-09 🔴 | MEJ-PERF-03 (Alta/Medio) | Virtualización real del modo Scroll EPUB (desmaterializar chunks fuera de viewport, estimar alturas) | GOOGLE añade `TrySplitTableToFit` incremental y pinceles inmutables |
| DAT-11 🔴 | MEJ-ARQ-04 (Alta/Medio) | Propagar `SourceBlockIndex`/`SourceCharOffset` al dividir bloques (resuelve búsqueda/anotaciones/TTS) | LOCAL lo plantea como "TextQuoteAnchor"; mismo fix estructural |
| ARQ-07 🟡 | MEJ-CAL-04 (Baja/Medio) | Ampliar suite de regresión | LOCAL: tests de concurrencia de PageCacheManager; GOOGLE: regresiones de los 140 bugs. Complementarios, misma dirección |

## 2. 🟡 Solapamiento parcial (20) — mismo objetivo, enfoque distinto

| LOCAL | GOOGLE | Relación |
|---|---|---|
| ARQ-02 🔴 (pipeline de render por generaciones) | MEJ-ARQ-05 (ComicSpreadCalculator puro) | Ambos aíslan la lógica de spreads; LOCAL va más allá con canal único de render |
| ARQ-06 🟡 (helper snapshot/timeout OCR) | MEJ-ARQ-06 (consolidar duplicación TryFinalizeDispose/RefCounted/descargas) | Misma idea de unificar patrones duplicados, distinto alcance |
| RND-01 🟢 (`ComicDrawOperation.Equals` por valor) | MEJ-PERF-02 (cachear SKImage + memoizar filtros) | Mismo problema (re-render/reconstrucción por frame); fixes complementarios — adoptar ambos |
| RND-02 🟡 (caché LRU de bitmaps EPUB) | MEJ-PERF-03 (desmaterializar chunks liberando Bitmaps) | Misma zona de memoria del renderer EPUB |
| RND-03 🟡 (PDF reader sin re-PNG ni lock global) | MEJ-PERF-06 (PdfExport con GetPixelSpan/ZLibStream) | Mismo pipeline PDF, servicios distintos (lector vs exportador) |
| RND-08 🟢 (precalentar inventario OCR) | MEJ-PERF-10 (carga perezosa de plugins) | Misma clase de I/O de discovery fuera del arranque/UI |
| RND-10 🔴 (paginación EPUB incremental) | MEJ-PERF-03 (medición incremental) | Solapunto directo en `PaginateBlocks`/`TrySplitTableToFit` |
| RND-11 🟡 (detección de viñetas sobre copia reducida + caché OCR por panel) | MEJ-PERF-08 (ArrayPool en ComicPanelDetectorService) | Misma zona; LOCAL ataca algoritmo, GOOGLE asignaciones |
| RND-12 🟢 (`UniformGridLayout` en LibraryView) | MEJ-PERF-10 (reutilizar tarjetas) + MEJ-CAL-03 (unificar fórmula de altura) | Mismo grid de biblioteca, enfoque distinto |
| UX-02 🟡 (precargar tamaños para spreads Doble) | MEJ-ARQ-05 (ComicSpreadCalculator) | GOOGLE lo resolvería estructuralmente |
| UX-03 🟢 (coherencia de atajos + test de oro) | MEJ-UX-05 (PageUp/Down pisan reasignaciones) + MEJ-CAL-04 | Mismo ámbito de teclas |
| UX-04 🟢 (toast de crash recuperado) | MEJ-ROB-04 (endurecer async void + notificar errores) | Misma estrategia de error visible |
| UX-06 🟢 (selección explícita NLLB) | MEJ-PERF-07 (caché LRU de 2 modelos OpusMt) | Misia gestión de modelos; GOOGLE ataca la recarga, LOCAL la selección |
| UX-07 🟢 (JPEG default en EPUB export) | MEJ-UX-06 (EPUB 3.3 + WebP) | **Divergencia de criterio** — ver observación clave |
| IAA-07 🔴 (motor CSS completo) | MEJ-UX-02 (mejorar selectores ≥3 niveles, `>`, px/pt, @font-face, márgenes) | Mismo `EpubCssParser`, GOOGLE más pragmático |
| DAT-06 🟢 (decodificador único + BOM/charset) | MEJ-ROB-03 (detección de encoding, BOM UTF-32, meta charset) | Misma propuesta |
| DAT-07 🟡 (FB2 lazy + tope agregado) | MEJ-ROB-03 (MaxTotalBinaryBytes = 256 MB) | Idéntico approach |
| I18N-04 🟢 (loguear excepción de precache) | MEJ-ROB-04 (log en catch vacíos) | Mismo patrón de fallos silenciosos |
| CON-05/06 (worker OCR dedicado, watchdog traducción) | MEJ-UX-03 (`RunOptions.Terminate=true` para cancelar NLLB) | GOOGLE propone el mecanismo de cancelación que LOCAL necesita |
| DAT-12 🟡 (escritura async WAL) | MEJ-PERF-01 (`synchronous=NORMAL` + satélite BLOB) | Misma dirección de rendimiento SQLite |

## 3. 🔵 Exclusivas de LOCAL (33) — no propuestas por Google

### Arquitectura
- [ ] **ARQ-05** · 🔴 · `PathNormalizer` único de rutas canónicas (NFC/case) compartido por repos/backup/thumbnails

### Rendimiento
- [ ] **RND-05** · 🟡 · Prune de portadas del explorador por LRU con `Interlocked` y límite de filas

### Concurrencia (fixes estructurales)
- [ ] **CON-01** · 🟢 · Cancelar `_renderCts` antes de la rama Webtoon
- [ ] **CON-02** · 🟢 · Serializar tareas de búsqueda EPUB / `ConcurrentDictionary`
- [ ] **CON-03** · 🟢 · Aguardar tareas pendientes antes de `_book.Dispose()`
- [ ] **CON-04** · 🟡 · Paginación del TTS en hilo UI o métricas precomputadas
- [ ] **CON-05** · 🟡 · Worker dedicado + cancelación cooperativa en OCR ONNX
- [ ] **CON-06** · 🟡 · Timeout/watchdog en `Encoder/Decoder.Run` de traducción
- [ ] **CON-07** · 🟢 · Recalcular misses dentro del lock de publicación del pool ONNX
- [ ] **CON-08** · 🔴 · Cola de comandos con replies async (TCS) para el worker STA de TTS
- [ ] **CON-09** · 🟢 · Drenar tareas in-flight del export PDF antes de propagar cancelación

### UX
- [ ] **UX-01** · 🟢 · Pan horizontal con rueda cuando el contenido es más ancho
- [ ] **UX-05** · 🔴 · Flujo correcto de asociación de archivos UserChoice en Win10/11
- [ ] **UX-08** · 🟢 · Persistir opciones del batch (KeepFolderStructure/DeleteOriginal) entre aperturas

### Datos / formatos
- [ ] **DAT-01** · 🟢 · Marcadores EPUB de scroll anclados a bloque+offset
- [ ] **DAT-02** · 🟡 · Migraciones transaccionales + `PRAGMA user_version`
- [ ] **DAT-03** · 🟢 · Purgar caché de portadas respetando rutas efímeras/antigüedad
- [ ] **DAT-04** · 🟢 · `DELETE FROM SessionTabs` en import replace + tope en `ReadBackup`
- [ ] **DAT-05** · 🟢 · Hrefs duplicados en spine, portada determinista, colapsar `..`
- [ ] **DAT-08** · 🟢 · Tope de tamaño y streaming en MarkdownBookParser
- [ ] **DAT-09** · 🟢 · Límite de bytes en FolderComicSource
- [ ] **DAT-10** · 🟡 · CSS: preservar `!important` + font-size real para em/rem

### OCR / TTS / audio
- [ ] **IAA-01** · 🟢 · NFKC en tokenizer sentencepiece
- [ ] **IAA-02** · 🟡 · CsWinRT (o golden-vtables) para Windows.Media.Ocr
- [ ] **IAA-03** · 🟢 · Catch por box en OCR
- [ ] **IAA-04** · 🟢 · `using snapshot` fuera del lambda en WindowsOcrService
- [ ] **IAA-05** · 🟢 · LRU correcto en caché de traducción + shas `en-it`/`it-en`
- [ ] **IAA-06** · 🟢 · Sherpa: `Stop` bajo `_sync` y pausa con timeout
- [ ] **IAA-08** · 🟢 · Metadatos MP3 + orden de cancelación en export audio

### i18n / higiene
- [ ] **I18N-01** · 🟢 · Clave de localización correcta en preset de efectos
- [ ] **I18N-02** · 🟢 · Captura de índice local en progreso de descarga Piper
- [ ] **I18N-03** · 🟢 · Limpiar ~170 claves muertas de los 6 JSON (o generarlas en CI)

## 4. 🔴 Exclusivas de GOOGLE (14) — no propuestas por LOCAL

### Arquitectura
- [ ] **MEJ-ARQ-02** · Descomponer code-behind pesados (8.3k LOC en 5 vistas) y extraer UserControls (`ShellKeyboardRouter`, pila declarativa de modales, `WebtoonScrollController`, etc.)
- [ ] **MEJ-ARQ-03** · Desacoplar `LibraryView` de `MainWindowViewModel` (cambiar su DataContext a `LibraryViewModel`)
- [ ] **MEJ-ARQ-07** · Unificar 6 diálogos de confirmación inline en un `ConfirmDialogOverlay`
- [ ] **MEJ-ARQ-08** · Descomponer `AppSettings` (132 propiedades, ~34 duplicadas) + `SettingsRepository.SetMany` en una transacción

### Rendimiento
- [ ] **MEJ-PERF-01** · Tablas satélite para BLOBs de portadas, `PRAGMA synchronous=NORMAL`, índices NOCASE en ExplorerCovers, CTE recursivo en `GetSubtreeIds`
- [ ] **MEJ-PERF-04** · Presupuesto en bytes + deduplicación de cargas en vuelo en `PageCacheManager` (hasta 430 SKBitmap sin techo)
- [ ] **MEJ-PERF-09** · Evitar doble codificación PNG en `ExplorerCoverService`; JSON streaming y `.tmp` GUID en backup; batching de líneas en `LogService`

### Robustez / plataforma
- [ ] **MEJ-ROB-01** · `PRAGMA foreign_keys=ON` + claves foráneas declaradas en el esquema
- [ ] **MEJ-ROB-02** · Validar permisos de escritura en `GetPreferred*Folder()` (fallback a `%AppData%` en Program Files)
- [ ] **MEJ-ROB-06** · Snapshots inmutables antes de `Task.Run`, `Enum.IsDefined`, valores explícitos en enums serializados
- [ ] **MEJ-ROB-08** · `app.manifest`: `longPathAware`, `dpiAwareness=PerMonitorV2`, `trustInfo`; DPI multi-monitor en `IsPositionOnAnyScreen`

### UX funcional
- [ ] **MEJ-UX-01** · Respetar orientación EXIF (`EncodedOrigin`) al decodificar imágenes
- [ ] **MEJ-UX-04** · Paridad explorador: menú contextual del sidebar, ordenación de carpetas por fecha, `FindSiblingComic` sensible a SO + carpetas hermanas, `.tar.gz/.tar.bz2` en TarComicSource

### Calidad / build
- [ ] **MEJ-CAL-01** · Fijar dependencias: rango flotante de sherpa.onnx, prerelease de SQLitePCLRaw, ItemsRepeater desalineado, locales duplicados en el paquete
- [ ] **MEJ-CAL-02** · Limpiar 21 warnings de `LupasReader.Tests` (CS0618, CA1416, xUnit1031) para permitir `TreatWarningsAsErrors`
- [ ] **MEJ-CAL-03** · Limpieza de código muerto y duplicación menor (métodos/ramas muertas, collage 2×2 triplicado, `Process.Start` directo, fórmulas divergentes)

---

## Conclusión y recomendación de fusión

1. **Lista maestra sugerida:** tomar las 36 de GOOGLE como columna vertebral estructural (su desglose de colaboradores por VM y su bloque de rendimiento SQLite/build son superiores), e incorporar las 33 exclusivas de LOCAL — en especial el bloque CON-* (que GOOGLE deja repartido en bugs) y UX-05 (UserChoice).
2. **Adoptar ambas correcciones de render por frame:** `ComicDrawOperation.Equals` por valor (LOCAL) + caché de `SKImage`/memoización de filtros (GOOGLE) son complementarias, no alternativas.
3. **Resolver la divergencia EPUB export:** declarar `version="3.3"` cuando sea WebP (GOOGLE) **y** ofrecer JPEG como formato recomendado (LOCAL).
4. **Diferencia metodológica a tener en cuenta:** LOCAL clasifica por dificultad e incluye fixes de bugs como mejoras; GOOGLE clasifica por prioridad/esfuerzo y excluye bugs. Al fusionar, conviene una columna única de esfuerzo y otra de prioridad.
