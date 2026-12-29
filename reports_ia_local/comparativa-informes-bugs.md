# Comparativa de informes de bugs — LupasReader

**Fecha:** 2026-12-29
**Fuentes comparadas:**
- **LOCAL** = `reports_ia_local/informe-errores.md` (72 bugs únicos: COM-01..14, EKB-01..23, IA-01..18, BIB-01..18; el bug de audio EKB-18 fusiona dos hallazgos).
- **GOOGLE** = `reports/BUGS.MD` (140 bugs: SEC-01..12, DAT-01..14, SRC-01..17, AI-01..16, EPUB-01..21, COM-01..16, LIB-01..17, SHL-01..27).

## Resumen ejecutivo

| Categoría | Cantidad |
|---|---:|
| Total LOCAL | 72 |
| Total GOOGLE | 140 |
| ✅ Coincidencias directas (mismo bug) | 19 |
| 🟡 Solapamiento parcial (misma zona/tema, distinto defecto o cobertura) | 18 |
| 🔵 Exclusivos de LOCAL (no vistos por Google) | 35 |
| 🔴 Exclusivos de GOOGLE (no vistos por LOCAL) | 104 |
| Bugs cubiertos por al menos uno de los dos | ~127 |

**Observaciones clave:**
- Ambos detectan de forma independiente el bug crítico de use-after-free en OCR ONNX (IA-01 = AI-01), la race del `Dictionary` de búsqueda EPUB (EKB-02 = EPUB-10), la paginación cross-thread del TTS (EKB-03 = EPUB-03) y la carrera del pool de sesiones ONNX (IA-02 = AI-03): alta convergencia en el código más crítico.
- GOOGLE tiene mucha más cobertura en: seguridad de descargas/IPC/plataforma (SEC), SQLite profundo (DAT), render/typografía del motor EPUB (EPUB-04..08, 13..18), UI/atajos del shell (SHL) y biblioteca/explorador (LIB).
- LOCAL tiene hallazgos que GOOGLE no vio, concentrados en: race de `SharedBitmap`, fugas de waiters/TCS en fuentes sólidas, `ComicDrawOperation.Equals`, fallbacks de anotaciones EPUB (substring), marcadores en modo scroll, caché de traducción LRU, shas de vocabulario, y varios bugs de ciclo de vida.
- GOOGLE aporta verificación funcional (probes ejecutados) y hallazgos críticos que LOCAL no vio: pérdida de páginas en EPUB-comic truncado a 12 capítulos (EPUB-02), Dispose del TTS singleton al cerrar pestaña (COM-01), efectos que borran rotación/modo de vista (COM-02), deadlock en waiters sólidos (SRC-01), crash de arranque con BD legacy (DAT-01).

---

## 1. ✅ Coincidencias directas (19)

| LOCAL | GOOGLE | Bug | Diferencia de enfoque |
|---|---|---|---|
| COM-01 🟠 | BUG-COM-11 🟠 | Entrada en Webtoon no cancela `_renderCts` ni libera Left/RightBitmap | GOOGLE añade que `GoToPage` no cancela Auto-TTS guiado |
| COM-02 🟠 | BUG-SEC-08 🟠 | `FolderComicSource` lee sin límite (páginas) → OOM | GOOGLE incluye también `ComicInfo.xml` sin tope |
| EKB-01 🟠 | BUG-EPUB-09 🟠 | `GoToTocItem` busca target en bloques del capítulo anterior | GOOGLE añade pérdida de `#fragment` en todo el TOC (verificado) |
| EKB-02 🟠 | BUG-EPUB-10 🟠 | Carrera sobre `_searchPlainTextCache` (Dictionary) | GOOGLE añade `SetSearchProgress("")` fuera de UI en el catch |
| EKB-03 🟠 | BUG-EPUB-03 🔴 | `PaginateBlocks`/`PageHeightMeasurer` crea controles Avalonia en ThreadPool | GOOGLE lo califica crítico y añade la carrera `GoToChapter`+`StartSpeakingFromBlock` |
| EKB-07 🟠 | BUG-EPUB-20 (item 1) 🟠 | `MarkdownBookParser` lee sin límite → OOM | GOOGLE lo empaqueta con ~6 defectos de parsing MD/HTML/FB2/OPF |
| EKB-17 🟡 | BUG-AI-06 🟠 | OpenAL: finalizer accede a objeto manejado + fuga de buffers | GOOGLE propone SafeHandles dedicados |
| IA-01 🔴 | BUG-AI-01 🔴 | Use-after-free nativo en OCR ONNX al vencer timeout de 120 s | GOOGLE añade `RunOptions.Terminate` y pierde el CancellationToken |
| IA-02 🟠 | BUG-AI-03 🟠 | Race `OnnxSessionPool.Acquire` vs `Refresh()`/evicción (NRE/KFE) | Mismo defecto, misma corrección |
| IA-03 🟠 | BUG-AI-09 🟠 | Fuga de `SKBitmap` en `WindowsOcrService` si `Task.Run` se cancela | Idéntico |
| IA-06 🟠 | BUG-SRC-04 🟠 | Tareas in-flight del export PDF sobreviven a cancelación sobre fuente disposeada | GOOGLE añade linkedCts + `Task.WhenAll` |
| IA-08 🟠 | BUG-AI-16 🟠 | Tokenizer sentencepiece sin NFKC | GOOGLE añade accepts NaN/Infinity en scores |
| BIB-02 🟠 | BUG-DAT-07 🟠 | Duplicados por casing en `SaveEbookSettings`/Library | GOOGLE añade TOCTOU en TouchOpened/UpdateProgress/SaveThumbnail y filas zombi `TotalPages=0` |
| BIB-04 🟠 | BUG-SHL-15 🟠 | Asociación de archivos ignora `UserChoice` en Win10/11 | GOOGLE añade falsos positivos de "asociado" y registro vía `dotnet.exe` |
| BIB-07 🟡 | BUG-DAT-11 🟡 | `_upsertsSincePrune` sin sincronización | GOOGLE añade reset fuera de transacción |
| BIB-11 🟡 | BUG-LIB-15 🟡 | `DispatcherTimer` de búsqueda no se detiene en Dispose | GOOGLE añade falta de flag `_disposed` |
| BIB-15 🟡 | BUG-DAT-12 (item 3) 🟠 | `ReadBackup` sin tope de tamaño | GOOGLE lo empaqueta conoverwrite de portadas en merge y anotaciones duplicadas |
| BIB-16 🟡 | BUG-SEC-09 (item 1) 🟠 | Closure de bucle en progreso de descarga Piper | GOOGLE lo empaqueta con 4 defectos más de `PluginDownloadService` |
| BIB-18 🟡 | BUG-SHL-19 (2ª parte) 🟠 | `ToggleSettings` bloqueado en Explorador | GOOGLE añade que también afecta a atajos reasignados con modificadores |

## 2. 🟡 Solapamiento parcial (18) — misma zona, distinto defecto o cobertura

| LOCAL | GOOGLE | Relación |
|---|---|---|
| COM-05 (heurística panorámica con caché fría) | BUG-COM-03 (última página duplicada en Doble+Manga; solo comprueba `IsPanoramic(rightIdx)`) | Mismo código de emparejamiento de spreads, defectos distintos y complementarios |
| COM-06 (fire-and-forget sin orden de renders) | BUG-COM-10 (carrera `NextPage`/`PrevPage` leyendo `RightBitmap` asíncrono) | Misma clase de race de orden en navegación |
| COM-07 (fuga de waiters cancelados en `_solidWaiters`) | BUG-SRC-01 (deadlock permanente: TCS removido sin completar) | Mismo mecanismo de waiters; GOOGLE encuentra el fallo más grave (deadlock con `_loadGate` retenido) |
| EKB-04 (UI congelada 3 s en `GetAudioOutputs`) | BUG-AI-11 (`ObjectDisposedException` en worker STA tras timeout de `InvokeOnWorker`) | Mismo `ManualResetEventSlim` de 3 s; GOOGLE detecta la excepción diferida |
| EKB-06 (CSS: `!important` ignorado) | BUG-EPUB-12 (cascada rota shorthand/longhand, falta clamp, `rgb()` roto) | Mismo `EpubCssParser`; defectos de cascada distintos |
| EKB-08 (FB2: binarios todos a RAM; `coverId` con fragmento) | BUG-EPUB-20 (item FB2: `pendingAnchors` no se pasa a `TryAddImage`) | Mismo `Fb2Parser`; defectos distintos |
| EKB-13 (decodificación divergente EPUB vs TXT) | BUG-EPUB-20 (item MD: sin fallback CP-1252 ni `DecodeTextBytes`) | Misma familia de decodificación |
| EKB-16 (Sherpa: `Stop` fuera de `_sync`; pausa bloquea pipeline) | BUG-AI-04 (carrera Speak/EnqueuePcm16, audio obsoleto) + BUG-AI-07 (timeout global que trunca en pausas) | GOOGLE cubre la misma zona con más detalle |
| EKB-18 (MP3 título=álbum; cancelación tardía borra `.part`) | BUG-AI-13 (ffmpeg huérfano, `-nostdin`, bitrate ≤ 0) | Mismo `RunFfmpegCore`/merge, defectos distintos |
| EKB-22 (resaltado de búsqueda pinta 1ª ocurrencia) | BUG-EPUB-19 (navegación a búsqueda salta a página equivocada en párrafos partidos) | Mismo flujo de navegación a resultados |
| IA-04 (gate de traducción bloqueado por modelo colgado) | BUG-AI-12 (`_unloadRequested` pegado; modelo retenido/descargado prematuramente) | Mismo `OnnxTranslationService`/gate, defectos distintos |
| IA-14 (`UnloadCurrentModel` bloquea 3 s sin documentar) | BUG-AI-12 | Misma función, enfoque distinto |
| BIB-05 (`ExportScaleValue` sin clamp al cargar) | BUG-COM-07 (coerción TwoWay de `ScaleValue` al cambiar modo; NRE en `ExportCoreAsync`) | Misma propiedad `ScaleValue`, defectos distintos y complementarios |
| BIB-08 (snapshot de sesión marca varias tabs `IsActive`) | BUG-SHL-01 (race con pérdida de persistencia de sesión) | Mismo sistema de sesiones, defectos distintos |
| BIB-09 (`LogService.Dispose` bloquea 2 s) | BUG-SHL-08 (`Flush()` colgado por DropOldest; carrera con Dispose) | Mismo `LogService`, defectos distintos |
| BIB-10 (`UnhandledException` solo registra) | BUG-SHL-07 (pérdida de logs fatales por escritura asíncrona sin Flush) | Mismo handler; GOOGLE explica la pérdida real de traza |
| BIB-13 (índice único de migración fuera de transacción) | BUG-DAT-01 (crash de arranque con BD legacy: CREATE INDEX antes de EnsureColumnExists) | Mismo esquema de migraciones; GOOGLE verifica el crash completo |
| BIB-17 (KeyUp de lupa ignora modificadores) | BUG-SHL-10 (`Matches(allowExtraShift)` ignora Shift requerido) | Misma lógica de matching de `ShortcutService` |

## 3. 🔵 Exclusivos de LOCAL (35) — no vistos por Google

### Lector de cómics
- [ ] **COM-03** · 🟠 · La rueda no hace pan horizontal cuando el contenido es más ancho (`ComicCanvasControl.cs:735-748`)
- [ ] **COM-04** · 🟠 · `async void` en `Dispatcher.UIThread.Post` de `OnOcrTtsSpeakCompleted` (`ReaderViewModel.cs:~3996`)
- [ ] **COM-08** · 🟡 · Excepción de precache tragada sin log (`PageCacheManager.cs:280-282`)
- [ ] **COM-09** · 🟡 · `ComicDrawOperation.Equals` siempre false → re-render completo por frame (`ComicCanvasControl.cs:1104`)
- [ ] **COM-10** · 🟡 · Detección TAR solo por magia `ustar` + FileStream sin `FileShare.Delete` (`ComicSourceFactory.cs:47-94`)
- [ ] **COM-12** · 🟡 · `GetWebtoonPageBitmapAsync` no propaga CancellationToken (`ReaderViewModel.cs:4073`)
- [ ] **COM-13** · 🟡 · Ventana de race en `SharedBitmap.Bitmap` (doble lectura no atómica) (`SharedBitmap.cs:29`)
- [ ] **COM-14** · 🟡 · `TabViewModel.OnLocalizationPropertyChanged` sin guards de null (`TabViewModel.cs:67`)

### Motor EPUB
- [ ] **EKB-05** · 🟠 · Href duplicado en spine → TOC navega siempre a la primera copia (`EpubBook.cs:218`)
- [ ] **EKB-09** · 🟠 · Marcadores en modo scroll: solo uno por capítulo; "quitar" borra el equivocado (`Annotations.cs:34-81`)
- [ ] **EKB-10** · 🟠 · Fallback de bloque por substring → subrayado en párrafo equivocado (`Annotations.cs:94-107`)
- [ ] **EKB-11** · 🟡 · Cada re-render decodifica todas las imágenes del capítulo (solo se cachea el tamaño) (`EpubBlockRenderer.cs:339-346`)
- [ ] **EKB-12** · 🟡 · `Dispose` de VM disposea `_book` con tareas de lectura vivas (`EpubReaderViewModel.cs:1084-1130`)
- [ ] **EKB-14** · 🟡 · Fallback de portada no determinista (`manifest.Values`) (`EpubBook.cs:194-197`)
- [ ] **EKB-15** · 🟡 · Fuga de `_wakeEvent` en `TtsService.Dispose` (`TtsService.cs:792-797`)
- [ ] **EKB-19** · 🟠 · XML sin `XmlResolver=null`/`MaxCharactersFromEntities` (`EpubHtmlParser.cs:476`)
- [ ] **EKB-20** · 🟡 · `NormalizePath` no colapsa `..` → imágenes perdidas (`EpubBook.cs:830`)
- [ ] **EKB-21** · 🟡 · StarDict: primera búsqueda paga índice folded O(n) (`StarDictService.cs:276-300`)
- [ ] **EKB-23** · 🟡 · SQLite síncrono en hilo UI para anotaciones (`EbookAnnotationRepository.cs`)

### OCR / Traducción / Export
- [ ] **IA-05** · 🟠 · Agotamiento del thread pool por OCR (2 threads por Run + wait bloqueante)
- [ ] **IA-07** · 🟠 · Interop WinRT con vtables manuales hardcodeadas sin verificación (`WindowsOcrService.cs`)
- [ ] **IA-09** · 🟠 · `GetInventory()` de OCR síncrono bajo lock en hilo UI
- [ ] **IA-10** · 🟡 · Un fallo en un box tumba toda la página de OCR (sin try/catch por box)
- [ ] **IA-12** · 🟡 · `samePath` con `OrdinalIgnoreCase` en todos los SO (`BatchExportViewModel.cs:574`)
- [ ] **IA-13** · 🟡 · `BatchExportViewModel.Dispose` no disposea `_cts`
- [ ] **IA-15** · 🟡 · Selección implícita del NLLB más pesado instalado
- [ ] **IA-16** · 🟡 · Caché de traducción con LRU impreciso (no reordena al acertar clave)
- [ ] **IA-17** · 🟡 · Clave de localización incorrecta en botón de preset (`ComicEffectsPanel.axaml:243`)
- [ ] **IA-18** · 🟡 · Shas de vocab `en-it`/`it-en` rompen el patrón por par

### Biblioteca / Shell / Datos
- [ ] **BIB-01** · 🟠 · Purge de huérfanos al inicio borra caché de portadas de pestañas efímeras
- [ ] **BIB-03** · 🟠 · SQLite síncrono en hilo UI en operaciones de usuario (favorite, remove, bookmarks, ctors)
- [ ] **BIB-06** · 🟡 · Sliders de Ajustes escriben SQLite en cada tick (sin debounce)
- [ ] **BIB-12** · 🟡 · `CoverPickerRows` con `Skip(i).Take(...)` → O(n²)
- [ ] **BIB-14** · 🟡 · Import `replace:true` no limpia `SessionTabs` → rutas fantasma

## 4. 🔴 Exclusivos de GOOGLE (104) — no vistos por LOCAL

### Seguridad, archivos y plataforma (11)
- [ ] **SEC-01** · 🔴 · Zip Slip en `TryExtractWithWindowsTarAsync`: validación saltada si `-tf` falla; TOCTOU symlinks; sin límites
- [ ] **SEC-02** · 🟠 · Desbordamiento int en `CopyBitmapToWindowsClipboard` (imagen ≥2 GB → corrupción nativa)
- [ ] **SEC-03** · 🟠 · Inyección de argumentos a `explorer.exe` en `ShowInFolder` (rutas con `\` o `"`)
- [ ] **SEC-04** · 🟠 · IPC sin `PipeOptions.CurrentUserOnly`, fail-open en Unix, DoS por errores de cliente
- [ ] **SEC-05** · 🟠 · Downgrade HTTPS→HTTP en redirecciones; `tag` de GitHub sin escapar
- [ ] **SEC-06** · 🟠 · `PdfComicSource.ComputeRenderDpi`: piso de 72 DPI anula el techo de 2800 px → OOM
- [ ] **SEC-07** · 🟠 · `MemoryStream` preasignado con `Entry.Size` spoofeable (RAR/7z/TAR → ~5 GB LOH)
- [ ] **SEC-10** · 🟠 · `SingleInstanceService.Dispose` libera `_cts` sin esperar listener; `ReadLineAsync` sin límite
- [ ] **SEC-11** · 🟠 · `SanitizeZipEntryPath` no sanea unidades (`C:`), colons, controles
- [ ] **SEC-12** · 🟠 · Portapapeles: solo publica "PNG" (roto en Linux/macOS); detección UTF-16 fallida para CJK; DIB `biClrUsed` ignorado

### SQLite y backups (10)
- [ ] **DAT-02** · 🟠 · `wal_checkpoint(TRUNCATE)` antes de `VACUUM` → WAL no se compacta (verificado)
- [ ] **DAT-03** · 🟠 · Backup descarta `EndBlockIndex` → resaltados multi-bloque truncados al importar (verificado)
- [ ] **DAT-04** · 🟠 · `DeleteCoversInFolder("")` borra toda la tabla; LIKE case-insensitive en Linux
- [ ] **DAT-05** · 🟠 · `MoveCollection` crea huérfanos (padre inexistente), sin transacción, traga errores SQL
- [ ] **DAT-06** · 🟠 · `GetAll()` hace 2.000 syscalls `Directory.Exists` con reader abierto (NAS/SMB lento)
- [ ] **DAT-08** · 🟠 · `SettingsRepository.Load()` parsea enteros con cultura actual → falla en 57 culturas ICU
- [ ] **DAT-09** · 🟡 · Etiquetas huérfanas tras Remove/RemoveMany/DeleteCollectionWithContents
- [ ] **DAT-10** · 🟡 · `CreateCollection`: `HasCustomCover=false` en existentes, TOCTOU, padre sin validar
- [ ] **DAT-13** · 🟡 · `EffectPresetRepository.Save` devuelve casing divergente en ON CONFLICT
- [ ] **DAT-14** · 🟡 · `UpsertBookmark` sin validación de ruta vacía ni RETURNING

### Fuentes, imagen y exportación (13)
- [ ] **SRC-02** · 🟠 · `StoreSolidPage` no resta tamaño previo ni sincroniza con Dispose → caché inflada
- [ ] **SRC-03** · 🟠 · Rutas que difieren solo en casing → páginas perdidas (`null` permanente) en sólidos
- [ ] **SRC-05** · 🟠 · OPF EPUB 3 inválido: `opf:role` y `xmlns:opf` (verificado)
- [ ] **SRC-06** · 🟠 · CBZ exportado con 0 páginas sobrescribe el destino (verificado)
- [ ] **SRC-07** · 🟡 · EPUB export: `height:100%` roto por div; caracteres de control XML sin filtrar
- [ ] **SRC-08** · 🟡 · PDF export supera 14400 pt en webtons largos (fuera de estándar PDF 1.4)
- [ ] **SRC-09** · 🟡 · `NaturalSortComparer` ordena mal dígitos Unicode de ancho completo (verificado)
- [ ] **SRC-10** · 🟡 · `ApplyAutoCrop`: IndexOutOfRange si `Copy(Bgra8888)` falla; retornos null
- [ ] **SRC-11** · 🟡 · Convolución viola premultiplicación; JPEG sin componer sobre blanco
- [ ] **SRC-12** · 🟡 · `FolderComicSource` falla en raíces (`C:\`, `/`); ComicInfo case-sensitive en Linux
- [ ] **SRC-13** · 🟡 · `ComicInfo.xml` con separador `\` no se detecta en Linux/macOS
- [ ] **SRC-14** · 🟡 · `ComicInfoParser` acepta años centinela (`-1`, `0`) → OPF con `<dc:date>-1`
- [ ] **SRC-15** · 🟡 · `RenderGrayscale` no limpia a blanco → paneles oscuros con márgenes transparentes
- [ ] **SRC-16** · 🟡 · `WaitForMetadataAsync` traga la cancelación del llamador
- [ ] **SRC-17** · 🟡 · `PageCacheManager`: processed sin flags autoLevels/autoCrop; `IsDisposed` inconsistente

### IA: OCR / TTS / audio / diccionario (8)
- [ ] **AI-02** · 🟠 · Fuga de `InferenceSession` nativa en `Acquire` ante carrera con Dispose
- [ ] **AI-05** · 🟠 · `Dispose()` prematuro de `_playCts` en Sherpa → ODE y LastError sucio
- [ ] **AI-08** · 🟡 · Lectura fuera de límites en `ParseNullTerminatedDeviceList` (entornos sin audio)
- [ ] **AI-10** · 🟡 · SAPI sin `SVSFIsNotXML`; borrado de pares sustitutos (emojis/CJK suplementario)
- [ ] **AI-14** · 🟡 · Caché `.prepared` de Piper no atómica; cast `ulong→int` inseguro
- [ ] **AI-15** · 🟡 · StarDict fallback sin diacríticos ignora puntuación y flexionadas

### Motor EPUB (14)
- [ ] **EPUB-01** · 🔴 · Mutación cross-thread de `AvailableFonts`; fuente guardada ignorada al abrir
- [ ] **EPUB-02** · 🔴 · EPUB-cómic truncado a 12 capítulos: páginas perdidas silenciosamente (verificado; crítico en tomos grandes)
- [ ] **EPUB-04** · 🔴 · Virtualización scroll rota: placeholder duplicado, `Children.Clear()` por tick, medición eager
- [ ] **EPUB-05** · 🟠 · `ClickToTurnPage` no funciona al hacer clic sobre texto en modo paginado
- [ ] **EPUB-06** · 🟠 · `_cellWidthCache` colisiona en clave `""` → columnas de tabla colapsadas
- [ ] **EPUB-07** · 🟠 · Selección/resaltado en tablas afecta a todas las celdas a la vez
- [ ] **EPUB-08** · 🟠 · Texto CJK y URLs largas en una sola línea recortada; sin corte de emergencia
- [ ] **EPUB-11** · 🟠 · Resaltados de búsqueda permanecen tras cerrar Ctrl+F
- [ ] **EPUB-13** · 🟡 · Medición inexacta en `TrySplitParagraphToFit`; Quote/ListItem no se dividen
- [ ] **EPUB-14** · 🟡 · `_pendingPostChapterLoad` en capítulo equivocado; `_repaginateTimer` corrompe Scroll
- [ ] **EPUB-15** · 🟡 · Superíndices no se elevan; clics en márgenes activan enlaces
- [ ] **EPUB-16** · 🟡 · Selección/resaltado invisibles en RTL; guion sin estilo
- [ ] **EPUB-17** · 🟡 · Hyphenator falla con puntuación; aplica reglas inglesas a idiomas desconocidos (verificado)
- [ ] **EPUB-18** · 🟡 · Máquina de estados TTS rota (prev en bloque 0, pausa en retardo, cambio a Scroll/idioma)
- [ ] **EPUB-21** · 🟡 · Botón Volver sobre TOC; render en pestaña desacoplada; carrera en diccionario

### Lector de cómics (12)
- [ ] **COM-01(G)** · 🔴 · `ReaderViewModel.Dispose` disposea el `ITtsService` singleton → mata el TTS de toda la app (verificado)
- [ ] **COM-02(G)** · 🟠 · Cualquier efecto en ComicEffectsPanel borra rotación, ViewMode, WebtoonZoom y delays (verificado)
- [ ] **COM-04(G)** · 🟠 · Lectura Guiada usa perfil de voz del idioma original para texto traducido
- [ ] **COM-05(G)** · 🟠 · Banderas OCR/Traducción/Guiada atascadas en true; carrera Unload/Translate
- [ ] **COM-06(G)** · 🟠 · Scrub de ProgressBar destruye el binding OneWay (Avalonia 11) → barra muere
- [ ] **COM-08(G)** · 🟡 · Transiciones Guiada↔Doble/Webtoon inconsistentes (cámara descentrada, teclas secuestradas)
- [ ] **COM-09(G)** · 🟡 · Capturas OCR >4096 px truncadas; fuga de SKBitmap en PointerReleased
- [ ] **COM-12(G)** · 🟡 · AudioExport: ruta `.m4b` residual crea un directorio al exportar MP3
- [ ] **COM-13(G)** · 🟡 · Batch: títulos `.tmp_<guid>` en PDF/EPUB; borrado tras cancelación; carrera en Items
- [ ] **COM-14(G)** · 🟡 · Rueda invertida en Manga; ZoomAtPoint anulado en OCR; lupa congelada; animación pausada
- [ ] **COM-15(G)** · 🟡 · Paneles flotantes sin clamping; settle timer webtoon; cursor oculto sobre modales
- [ ] **COM-16(G)** · 🟡 · Fuga de suscripciones a `LocalizationService.PropertyChanged` en VMs IDisposable

### Biblioteca y explorador (16)
- [ ] **LIB-01** · 🔴 · Mutación cross-thread de ObservableCollection y `ConfigureAwait(false)` al añadir a biblioteca
- [ ] **LIB-02** · 🟠 · Carrera de cancelación deja tarjetas sin portada permanentemente
- [ ] **LIB-03** · 🟠 · `IsLibraryLoading` atascado si Refresh() interrumpe a RefreshAsync()
- [ ] **LIB-04** · 🟠 · `LibraryScroll` intercepta clics del botón "Inicio" en estado vacío
- [ ] **LIB-05** · 🟠 · 6 defectos de ciclo de vida FileSystemWatcher/carga incremental en Explorer
- [ ] **LIB-06** · 🟠 · Data race leyendo diccionarios mutables desde ThreadPool (collages 2×2)
- [ ] **LIB-07** · 🟡 · Selector de tamaño de tarjetas no persiste ni notifica CardScaleChanged
- [ ] **LIB-08** · 🟡 · DriveComboBox queda en blanco tras Refrescar
- [ ] **LIB-09** · 🟡 · Zoom en Vista Detalle sobrescribe permanentemente el ancho de columna
- [ ] **LIB-10** · 🟡 · Fuga de suscripciones de vistas si DataContextChanged desconectadas
- [ ] **LIB-11** · 🟡 · Borrar colección con subcolecciones (sin ítems directos) no pide confirmación
- [ ] **LIB-12** · 🟡 · 4 defectos de Drag & Drop (validación, clic derecho, refresh, toast duplicado)
- [ ] **LIB-13** · 🟡 · Selección mixta Ctrl+A y contador de carpetas obsoleto
- [ ] **LIB-14** · 🟡 · Duplicados ilimitados en colas de prioridad de portadas al hacer scroll
- [ ] **LIB-16** · 🟡 · Breadcrumb raíz vacío en Linux/macOS; progreso "Leídos" inconsistente
- [ ] **LIB-17** · 🟡 · Symlink roto aborta enumeración; doble snapshot; splitter; scroll no reseteado

### Shell, atajos, arranque y estilos (22)
- [ ] **SHL-02** · 🟠 · Captura de atajos no puede usar Space/Enter/Tab/flechas/PgUp/PgDn/Home/End
- [ ] **SHL-03** · 🟠 · Escribir 's' en un TextBox de Ajustes cierra el cajón
- [ ] **SHL-04** · 🟠 · Modales sin captura inicial de foco ni Tab-cycle
- [ ] **SHL-05** · 🟠 · Recarga en vivo de plugins desincronizada (lectores abiertos con inventario viejo)
- [ ] **SHL-06** · 🟠 · Barra de pestañas: ScrollViewer dentro de StackPanel horizontal nunca scrollea
- [ ] **SHL-09** · 🟠 · `TrySwapConflict` valida el binding equivocado (sobrecarga incorrecta)
- [ ] **SHL-11** · 🟡 · Atajos: memoria vs SQLite desincronizados; sin validar bindings prohibidos
- [ ] **SHL-12** · 🟡 · Texto blanco sobre blanco en botones de captura (tema claro)
- [ ] **SHL-13** · 🟡 · `Translate`: StripSmallHtml post-interpolación corrompe nombres de usuario
- [ ] **SHL-14** · 🟡 · Carrera IPC vs inicialización de sesión; fuga de handlers estáticos
- [ ] **SHL-16** · 🟡 · `OpenAdjacentComicAsync`: sobrescritura tras await, duplicado EPUB, IsNotInLibrary ignorado
- [ ] **SHL-17** · 🟡 · `IsLoading`/`_loadingCount` desincronizados en backup/import; drag&drop sin guards
- [ ] **SHL-18** · 🟡 · `IsFullscreen` desincronizado al salir del SO de pantalla completa
- [ ] **SHL-20** · 🟡 · Fugas y estados retenidos en ciclo de vida de pestañas; doble clic duplica pestañas
- [ ] **SHL-21** · 🟡 · Prioridad invertida del diálogo "Siguiente cómic" frente a overlays del lector
- [ ] **SHL-22** · 🟡 · Portapapeles de Windows bloqueado durante decodificación; pérdida de Maximizado
- [ ] **SHL-23** · 🟡 · `HiddenControlFocusGuard` restaura foco con TopLevel oculto
- [ ] **SHL-24** · 🟡 · Estilos: `:focus` + cambio de BorderThickness → salto de layout y foco pegajoso
- [ ] **SHL-25** · 🟡 · `Program.cs`: archivo perdido si `SendToPrimary` falla en arranque lento
- [ ] **SHL-26** · 🟡 · `EpubMaxWidth` limitado a 2400 en UI (backend admite 4000); modales >MinHeight
- [ ] **SHL-27** · 🟡 · I/O de Registro repetitivo con Ajustes cerrado al cambiar zoom/miniaturas

---

## Conclusión

- **Convergencia alta en lo crítico**: los dos análisis coinciden en los bugs más graves de OCR ONNX, concurrencia EPUB y persistencia con casing.
- **GOOGLE es más exhaustivo** (140 vs 72): cobertura muito mayor en seguridad (descargas/IPC/portapapeles), SQLite profundo, typografía/render EPUB, UI de shell/atajos y explorador. Además verificó funcionalmente 17 puntos con probes.
- **LOCAL aporta 35 hallazgos exclusivos**, útiles como complemento: races de `SharedBitmap`/draw-ops, waiters TCS, anclaje de anotaciones por substring, marcadores en scroll, LRU de traducción, shas de vocabulario y varios bugs de ciclo de vida.
- **Acción recomendada**: tomar GOOGLE como lista maestro (140), Incorporatedar los 35 exclusivos de LOCAL y usar las 18 entradas parciales para no perder matices (p. ej. COM-05+COM-03(G) son complementarios en el mismo código de spreads).
