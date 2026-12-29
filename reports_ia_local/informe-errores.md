# Informe de Errores — LupasReader

**Fecha:** 2026-12-29
**Alcance:** `src/LupasReader` (127 archivos fuente, ~58.000 líneas: ViewModels, Views, Controls, Services, Data, Models).
**Método:** lectura completa del código fuente por subsistema (pipeline de cómic, ebook/TTS, shell/biblioteca/datos, IA/exportación). Todos los bugs citan `archivo:línea` verificado.

**Leyenda:** cada bug lleva `- [ ]` para marcar su corrección futura con `[x]`.
**Criticidad:** 🔴 Alto · 🟠 Medio · 🟡 Bajo.

## Resumen

| Temática | Alto | Medio | Bajo | Total |
|---|---:|---:|---:|---:|
| Concurrencia e hilos | 0 | 7 | 2 | 9 |
| Memoria y recursos nativos | 1 | 4 | 4 | 9 |
| Parsing y formatos | 0 | 3 | 5 | 8 |
| Navegación y anotaciones | 0 | 4 | 1 | 5 |
| Render y UX | 0 | 2 | 9 | 11 |
| Persistencia SQLite y ajustes | 0 | 3 | 3 | 6 |
| TTS y audio | 0 | 1 | 2 | 3 |
| OCR y traducción | 0 | 4 | 4 | 8 |
| Exportación | 0 | 2 | 2 | 4 |
| Windows / plataforma / atajos | 0 | 1 | 2 | 3 |
| Ciclo de vida y robustez | 0 | 1 | 7 | 8 |
| **Total** | **1** | **32** | **40** | **73** |

---

## 1. Concurrencia e hilos

- [ ] **COM-01 · Render en vuelo no se cancela al entrar en modo Webtoon** 🟠 Medio — `ViewModels/ReaderViewModel.cs:1067-1076` (+`:1570`)
  `RenderCurrentPageAsync` retorna temprano en modo Webtoon **antes** de `CancelAndDispose(ref _renderCts)`. El render previo termina después, sobreescribe `LeftBitmap`/`RightBitmap` y mantiene referencias nativas vivas. Conmutar Webtoon↔Single rápidamente deja bitmaps obsoletos consumibles por la vista.
  *Fix:* cancelar/renovar `_renderCts` antes de la rama Webtoon (línea 1067).

- [ ] **COM-06 · Fire-and-forget sin garantía de orden en renders** 🟠 Medio — `ViewModels/ReaderViewModel.cs:1071, 1570, 2712, 4115, 4158, 4198`
  Múltiples `_ = Task.Run(...)`/`_ = RenderCurrentPageAsync()` sin canal ordenado: dos `GoToPage` rápidos pueden intercalarse y el render viejo publicar último (mitigado solo por `_renderCts`, que se salta en Webtoon — COM-01).
  *Fix:* canal único de render con token de generación, o `await` en los puntos clave.

- [ ] **EKB-02 · Carrera sobre caché de búsqueda (`Dictionary` no thread-safe)** 🟠 Medio — `ViewModels/EpubReaderViewModel.Search.cs:33, 47-53, 89`
  Al teclear rápido, cada query lanza un `Task.Run` nuevo (el anterior solo se cancela, no se espera). La tarea cancelada puede seguir escribiendo en `GetChapterPlainText` (solo comprueba `ct` al inicio) mientras la nueva escribe en el mismo `Dictionary<int, List<string>>` → corrupción o `InvalidOperationException`/bucle infinito.
  *Fix:* `ConcurrentDictionary`, serializar tareas de búsqueda, o snapshot.

- [ ] **EKB-03 · `TextLayout`/controles Avalonia construidos fuera del hilo UI** 🟠 Medio — `ViewModels/EpubReaderViewModel.Tts.cs:564-572` → `Views/EpubReaderView.axaml.cs:248` → `Views/Helpers/EpubBlockRenderer.cs:106-126` → `Controls/JustifiedParagraphControl.cs:365-563`
  `PaginateBlocks` corre en `Task.Run` y `MeasurePageHeight` construye `StackPanel`/`JustifiedParagraphControl` y fuerza `Measure` → crea `TextLayout`/`Typeface` en el thread pool concurrentemente con el render en UI. Carrera sobre el font manager de Avalonia: crashes esporádicos o alturas mal medidas durante avance automático de capítulo con TTS.
  *Fix:* medir en hilo UI o precomputar métricas.

- [ ] **IA-04 · Traducción: un modelo patológico bloquea el gate para siempre** 🟠 Medio — `Services/Translation/OnnxTranslationService.cs:373, 449, 224`
  `Encoder.Run`/`Decoder.Run` son síncronos **sin timeout** (a diferencia del OCR) y corren bajo `SemaphoreSlim(1)`. Un modelo corrupto que cuelgue sostiene el gate indefinidamente: todas las traducciones siguientes se bloquean y `UnloadCurrentModel` solo se pospone.
  *Fix:* reutilizar el patrón de timeout del OCR o watchdog que force-dispose las sesiones.

- [ ] **IA-05 · Agotamiento del thread pool por OCR** 🟠 Medio — `Services/Ocr/OnnxOcrService.cs:419-434` (+`:398`)
  Cada Run ORT consume **dos** thread-pool threads (Task.Run externo + interno de `TryRunWithTimeout`) y `task.Wait(timeout)` bloquea. Con páginas densas y lote multi-idioma se agota el pool; los Runs huérfanos de timeouts siguen ocupando threads (ORT CPU no es cancelable).
  *Fix:* un worker dedicado por OCR + cancelación cooperativa entre boxes.

- [ ] **IA-02 · Race en `OnnxSessionPool.Acquire` vs `Refresh()`** 🟠 Medio — `Services/Ocr/OnnxOcrService.cs:127-134 vs 163-192, 263-273`
  Los `detMiss`/`recMiss` se calculan bajo un lock y la publicación bajo un **segundo** lock. Entre ambos, un `Refresh()` (expuesto al usuario vía `HybridOcrService.cs:52`) puede desenganchar todo (`DetachAllLocked`, 290-304) → `detHolder` nulo (NRE) o `_recSessions[recPath]` inexistente (`KeyNotFoundException`).
  *Fix:* recalcular misses dentro del lock de publicación y tolerar ausencia recreando la sesión.

- [ ] **EKB-12 · `Dispose` de VM disposea `_book` con tareas de lectura potencialmente vivas** 🟡 Bajo — `ViewModels/EpubReaderViewModel.cs:1084-1130` (+ `Search.cs:99,107,163`)
  `_disposed = true` antes de `_book.Dispose()`, pero las tareas solo comprueban `_disposed` **antes** de tocar `_book` → ventana de carrera: `ObjectDisposedException`/zip cerrado a mitad de lectura (se traga silenciosamente en `Search.cs:163`).
  *Fix:* cancelar y aguardar `_pendingSearchTask`/`_chapterLoadTask` antes de disposear.

- [ ] **BIB-07 · `_upsertsSincePrune` es un `int` sin protección contra concurrencia** 🟡 Bajo — `Data/ExplorerRepository.cs:96-100`
  Incrementado desde tareas de portada en paralelo; pérdida de conteo → el prune se dispara tarde o nunca.
  *Fix:* `Interlocked.Increment`.

---

## 2. Memoria y recursos nativos

- [ ] **IA-01 · Use-after-free nativo en OCR ONNX tras timeout** 🔴 Alto — `Services/Ocr/OnnxOcrService.cs:409-434, 444-451, 199-208, 45-56`
  `TryRunWithTimeout` abandona la tarea huérfana al expirar (120 s); el `using (detLease) using (recLease)` libera los leases; si una OCR posterior evicta la sesión (`Count==1`, 199-208) → `Dispose()` nativo **mientras el Run huérfano sigue ejecutándose sobre memoria liberada** → crash intermitente/AV en OCR por lotes con timeouts. Además, si la tarea huérfana falla, el `IDisposableReadOnlyCollection` de resultados nunca se disposea.
  *Fix:* extender la vida del lease hasta que la tarea termine (disposear en `ContinueWith`), o CTS con timer y cancelación cooperativa entre boxes.

- [ ] **COM-02 · `FolderComicSource` sin límite de bytes → OOM** 🟠 Medio — `Services/Sources/FolderComicSource.cs:68-74`
  `GetPageBytesAsync` usa `File.ReadAllBytesAsync` **sin** el límite `MaxPageBytes` que sí aplican las demás fuentes. Un PNG de 2 GB en una carpeta tumba el proceso (el catch del VM no protege un OOM).
  *Fix:* comprobar `FileInfo.Length` contra el mismo límite y decodificar por streaming.

- [ ] **EKB-07 · Markdown se lee entero sin límite → OOM** 🟠 Medio — `Services/Epub/MarkdownBookParser.cs:13-14`
  `StreamReader.ReadToEnd()` sin tope, a diferencia de `TextBookParser.cs:12` (`MaxTextFileBytes` + decodificador con validación estricta). Un `.md` de GBs agota la memoria al abrir.
  *Fix:* aplicar el mismo tope y streaming por líneas.

- [ ] **EKB-08 · FB2 decodifica todos los binarios a RAM al abrir** 🟠 Medio — `Services/Epub/Fb2Parser.cs:27-47, 54`
  Tope de 64 MB *por binario* pero sin tope agregado: un FB2 ilustrado grande deja cientos de MB residentes. Además `coverId` falla si el href trae `#fragmento` (línea 54).
  *Fix:* decodificación lazy bajo demanda + tope agregado; stripear fragmento al buscar `coverId`.

- [ ] **IA-03 · Fuga de `SKBitmap` nativo si `Task.Run` se cancela** 🟠 Medio — `Services/Ocr/WindowsOcrService.cs:124-132`
  El `using (snapshot)` está **dentro** del lambda de `Task.Run`; si `ct` ya está cancelado, el lambda no se ejecuta y el bitmap nativo nunca se disposea. El hermano ONNX lo hace bien (`OnnxOcrService.cs:391`).
  *Fix:* mover el `using` al ámbito de `RecognizeAsync`.

- [ ] **COM-07 · Fuga de waiters en `SharpCompressComicSource`** 🟡 Bajo — `Services/Sources/SharpCompressComicSource.cs:345, 365`
  Si `waiter.Task.WaitAsync(ct)` se cancela, el TCS queda registrado en `_solidWaiters` hasta que `StoreSolidPage`/`Dispose` lo limpien; cancelaciones repetidas acumulan entradas.
  *Fix:* `_solidWaiters.TryRemove(index, out _)` en `catch (OperationCanceledException)`.

- [ ] **COM-13 · Ventana de race en `SharedBitmap.Bitmap` (doble lectura no atómica)** 🟡 Bajo — `Models/SharedBitmap.cs:29`
  `Volatile.Read(_refCount)` y `Volatile.Read(_bitmap)` son dos lecturas separadas; un `Release()` concurrente puede disposear el bitmap entre ambas. Hoy dormido (todos los llamadores retienen ref), pero el contrato es frágil.
  *Fix:* documentar "solo bajo ref retenida" o API scoped-ref (`Acquire()/Dispose`).

- [ ] **EKB-15 · Fuga de `_wakeEvent` en `TtsService.Dispose`** 🟡 Bajo — `Services/Epub/TtsService.cs:792-797` (+`:399-406`)
  Si `Join(2s)` falla o se llama desde el propio worker, `_wakeEvent` no se disposea; la ruta de timeout del ctor disposea el evento con el worker potencialmente vivo.
  *Fix:* dispose diferido vía `Task.ContinueWith`/finalizer.

- [ ] **EKB-17 · OpenAL: fuga de buffers si `DeleteBuffers` falla + finalizer sin lock** 🟡 Bajo — `Services/Epub/OpenAlAudioPlayer.cs:413-443, 495-529`
  El finalizer toca campos nativos sin lock sobre `_disposed`.
  *Fix:* lock en finalizer; registrar buffers huérfanos para limpieza en `Dispose`.

---

## 3. Parsing y formatos

- [ ] **EKB-05 · Href duplicado en spine → TOC navega al capítulo equivocado** 🟠 Medio — `Services/Epub/EpubBook.cs:218`
  `hrefToChapter[href] = chIdx` guarda solo la primera ocurrencia; EPUBs con `xhtml` reutilizado en varios spine items (antologías) navegan siempre a la primera copia.
  *Fix:* `Dictionary<string, List<int>>` y elegir por contexto.

- [ ] **EKB-06 · CSS: `!important` eliminado y orden de cascada ignorado** 🟠 Medio — `Services/Epub/EpubCssParser.cs:382-384, 458-462`
  Se descarta el flag `!important` y se ordena solo por especificidad/orden de declaración: una regla posterior con menor especificidad pisa un `!important` anterior.
  *Fix:* preservar `IsImportant` como criterio primario de ordenación.

- [ ] **EKB-19 · XML sin `XmlResolver=null` ni `MaxCharactersFromEntities` explícitos** 🟠 Medio — `Services/Epub/EpubHtmlParser.cs:476`
  `TryLoadXDocument` usa `DtdProcessing.Ignore` (mitiga XXE clásico) pero sin las defensas explícitas del resto del código.
  *Fix:* `XmlResolver = null` + límite de entidades.

- [ ] **EKB-13 · Decodificación de texto divergente EPUB vs TXT** 🟡 Bajo — `Services/Epub/EpubBook.cs:393`
  `Encoding.RegisterProvider(...)` dentro de `DecodeTextBytes` (overhead repetido por capítulo/CSS) y sin la validación UTF-8 estricta/UTF-32 de `TextBookParser.DecodeTextBytes:143-173`.
  *Fix:* decodificador único compartido; registrar el provider una vez en startup.

- [ ] **EKB-14 · Fallback de portada no determinista** 🟡 Bajo — `Services/Epub/EpubBook.cs:194-197`
  Elige el primer item con "cover" en el nombre iterando `manifest.Values` (orden de diccionario no garantizado).
  *Fix:* ordenar por `properties` del manifest (`cover-image`) y luego por nombre estable.

- [ ] **EKB-20 · `NormalizePath` no colapsa `..`** 🟡 Bajo — `Services/Epub/EpubBook.cs:830-831`
  Entradas zip con segmentos `..` nunca matchean el manifest → imágenes perdidas silenciosamente.
  *Fix:* colapsar `.`/`..` al normalizar.

- [ ] **COM-10 · Detección TAR frágil + archivo bloqueado mientras está abierto** 🟡 Bajo — `Services/Sources/ComicSourceFactory.cs:47-94`
  TAR solo se detecta por magia `ustar` en offset 257 (legacy GNU/v7 caen a "desconocido"); el probe abre `FileStream` sin `FileShare.Delete`, bloqueando el borrado.
  *Fix:* fallback por extensión `.tar`; abrir con `FileShare.ReadWrite | FileShare.Delete`.

- [ ] **IA-18 · Catálogo de traducción: shas de vocab `en-it`/`it-en` rompen el patrón por par** 🟡 Bajo — `Services/Translation/TranslationModelCatalog.cs:194 vs 186`
  Los demás pares comparten vocab; este par no. O el sha está mal (la verificación fallará en download) o Xenova distribuye vocabs distintos: validar contra HF.
  *Fix:* verificar y corregir shas.

---

## 4. Navegación y anotaciones (ebook)

- [ ] **EKB-01 · TOC usa bloques del capítulo anterior al navegar** 🟠 Medio — `ViewModels/EpubReaderViewModel.cs:658-666, 691-729`
  `GoToTocItem` llama `GoToChapter` (carga asíncrona) e **inmediatamente** ejecuta `FindTocTargetBlockIndex` sobre `_chapterBlocks` aún del capítulo anterior; si el título coincide por casualidad, navega a un índice erróneo. Además `GoToChapter` se ejecuta dos veces (659 y `Search.cs:203`).
  *Fix:* `await AwaitChapterLoadAsync()` antes de buscar el target; evitar el doble `GoToChapter`.

- [ ] **EKB-09 · Marcadores en modo scroll: solo uno por capítulo y "quitar" borra el equivocado** 🟠 Medio — `ViewModels/EpubReaderViewModel.cs:834` + `EpubReaderViewModel.Annotations.cs:34-39, 56-81`
  En scroll `CurrentPageInChapter = 0` siempre, por lo que *cualquier* marcador del capítulo cuenta como "existente": marcar la pág. 200 **borra** el de la pág. 5.
  *Fix:* anclar marcadores de scroll al índice de bloque/offset (como los highlights).

- [ ] **EKB-10 · Fallback de `GetChapterBlockIndex` por substring → subrayado en párrafo equivocado** 🟠 Medio — `ViewModels/EpubReaderViewModel.Annotations.cs:94-107`
  Si el mapa por referencia falla, busca el primer bloque cuyo texto `Contains` el texto visible ("Fin." matchea el primer bloque que lo contenga).
  *Fix:* exigir unicidad (como `ResolveUniqueBlockIndexByText:114-125`).

- [ ] **COM-05 · Heurística panorámica con datos incompletos en modo Doble** 🟠 Medio — `ViewModels/ReaderViewModel.cs:1213-1217` (+`:1084-1105`)
  `IsPanoramic` consulta `_cache.TryGetSize`, que solo se llena tras decodificar: en la primera visita en modo Doble el emparejamiento de spreads se decide con datos ausentes → pares incorrectos hasta calentar la caché.
  *Fix:* resolver tamaños vía `PageCacheManager.GetPageInfoAsync` antes de decidir, o persistir tamaños.

- [ ] **EKB-22 · Resaltado de búsqueda fallback pinta la primera ocurrencia** 🟡 Bajo — `Views/Helpers/EpubBlockRenderer.cs:935-941`
  Si el anclaje por offset falla, usa `IndexOf(SelectedText)` y pinta la primera coincidencia del bloque, que puede no ser la seleccionada.
  *Fix:* descontar ocurrencias previas o desistir.

---

## 5. Render y UX

- [ ] **COM-03 · La rueda no hace pan horizontal cuando el contenido es más ancho** 🟠 Medio — `Controls/ComicCanvasControl.cs:735-748`
  El pan con rueda solo existe vertical y solo si `contentH > Bounds.Height` (738). Con panorámicas/zoom alto en "Ajustar ancho", la rueda cae directo a `PageTurnRequested` y cambia de página con la imagen recortada.
  *Fix:* si `contentW > Bounds.Width`, pan horizontal con rueda (o Shift+rueda) antes de pasar página.

- [ ] **IA-09 · `GetInventory()` síncrono bajo lock en hilo UI** 🟠 Medio — `Services/Ocr/OnnxOcrService.cs:339-349` + `HybridOcrService.cs:29`
  Enumeración de directorios en el primer uso, invocada desde propiedades leídas en UI (`IsSupported`): el primer OCR/apertura de Ajustes puede colgar la UI (discos de red, carpetas grandes).
  *Fix:* precalentar inventario en background al arrancar.

- [ ] **EKB-04 · Bloqueo de UI hasta 3 s al abrir el lector y en cada `Speak`** 🟠 Medio — `Services/Epub/TtsService.cs:191-197, 465` (+`EpubReaderViewModel.cs:491`, `Tts.cs:333`)
  `CompositeTtsService.Speak` y el ctor del VM llaman `_system.GetAudioOutputs()` de forma síncrona, que atraviesa `InvokeOnWorker` (timeout 3 s) hacia el worker STA: congelación de hasta 3 s si el worker está ocupado.
  *Fix:* cachear salidas de audio con invalidación asíncrona.

- [ ] **COM-09 · `ComicDrawOperation.Equals` siempre `false` → re-render completo por frame** 🟡 Bajo — `Controls/ComicCanvasControl.cs:1104`
  Fuerza a Avalonia a desechar y recrear el draw-op en cada pasada: decode de `SKImage.FromBitmap` + filtros Skia en cada frame aunque nada haya cambiado.
  *Fix:* igualdad por valor sobre los campos que afectan el dibujo.

- [ ] **COM-11 · PDF: serialización global + re-codificación PNG calidad 100** 🟡 Bajo — `Services/Sources/PdfComicSource.cs:84-93`
  `_pdfStream.Position = 0` bajo lock global dentro de `Task.Run`: toda decodificación serializa; además re-codifica a PNG 100 en cada miss de caché.
  *Fix:* copiar el stream/página bajo lock y decodificar fuera; mantener bytes crudos.

- [ ] **EKB-11 · Cada re-render decodifica todas las imágenes del capítulo** 🟡 Bajo — `Views/Helpers/EpubBlockRenderer.cs:339-346` (+`EpubReaderView.axaml.cs:594-665`)
  Solo el *tamaño* se cachea (`_imageSizeCache`), no el bitmap; cada `ContentUpdated` (resaltado, búsqueda, resize) re-lee y re-decode todo.
  *Fix:* caché LRU de `Bitmap` por path con límite de memoria.

- [ ] **EKB-21 · StarDict: primera búsqueda paga índice folded O(n) síncrono** 🟡 Bajo — `Services/Epub/StarDictService.cs:276-300`
  `EnsureFoldedIndex` recorre todo el índice en el primer miss (invocado en background, así que solo latencia puntual).
  *Fix:* construcción lazy incremental o en background al cargar el diccionario.

- [ ] **BIB-06 · Sliders de Ajustes escriben SQLite en cada tick** 🟡 Bajo — `ViewModels/SettingsViewModel.cs:852-877`
  Cada `OnXxxChanged` hace `Set(...)` síncrono: arrastrar un slider dispara decenas de escrituras + fsync WAL en hilo UI.
  *Fix:* debounce ~300 ms o volcado en `Close()`/shutdown.

- [ ] **BIB-12 · `CoverPickerRows` con `Skip(i).Take(...)` → O(n²)** 🟡 Bajo — `ViewModels/LibraryViewModel.cs:2408-2409`
  Con cientos de portadas el picker tarda en abrir.
  *Fix:* `List.Chunk` o bucle único.

- [ ] **IA-15 · Selección implícita del modelo NLLB (siempre el más pesado instalado)** 🟡 Bajo — `Services/Translation/TranslationModelDiscovery.cs:28-29`
  `Models.LastOrDefault(...)`: con int8 + fp32 + 1.3B instalados, el target es silenciosamente el más pesado (orden de catálogo, no preferencia del usuario).
  *Fix:* preferir `IsDefault`/int8 o exponer selección.

- [ ] **BIB-18 · `ToggleSettings` en explorador solo funciona si Ajustes/Ayuda ya están abiertos** 🟡 Bajo — `Views/MainWindow.axaml.cs:1230-1235`
  En explorador, `S` no abre ajustes a menos que ya estén abiertos: la tecla configurada "no funciona" en el contexto más común.
  *Fix:* confirmar intención; si no, permitir apertura.

---

## 6. Persistencia SQLite y ajustes

- [ ] **BIB-01 · Purge de huérfanos al inicio borra caché de portadas de pestañas efímeras** 🟠 Medio — `Data/ThumbnailCacheRepository.cs:60-84` + `App.axaml.cs:47`
  El purge en background elimina filas cuyo FilePath no está en `Library`: las obras con `AddToLibrary=false` pierden su caché en cada lanzamiento y reconstruyen miniaturas abriendo el archivo completo.
  *Fix:* purgar solo por antigüedad, o registrar rutas efímeras activas.

- [ ] **BIB-02 · `SaveEbookSettings` puede duplicar filas en `Library` (variantes de mayúsculas)** 🟠 Medio — `Data/LibraryRepository.cs:250-277`
  El UPDATE usa `COLLATE NOCASE` pero el fallback `INSERT ... ON CONFLICT(FilePath)` resuelve contra la PK case-sensitive: obras duplicadas con estados de lectura independientes.
  *Fix:* `ResolveCanonicalLibraryPath` antes del fallback, o `INSERT ... WHERE NOT EXISTS (... COLLATE NOCASE)`.

- [ ] **BIB-03 · SQLite síncrono en hilo UI en operaciones de usuario** 🟠 Medio — `LibraryViewModel.cs:1610, 2549, 2003-2016, 2207, 2505-2514`; `MainWindowViewModel.cs:991,998`; `ExplorerViewModel.cs:390-391`; `ShortcutService.cs:22,141`
  Cada llamada abre conexión (`busy_timeout=5000`) en hilo UI: una contención (backup, `VACUUM`) congela la UI hasta 5 s.
  *Fix:* `Task.Run` + fire-and-forget (patrón ya usado en `LibraryView.axaml.cs:859`); carga perezosa en ctors.

- [ ] **BIB-13 · Índice único de migración creado fuera de la transición** 🟡 Bajo — `Data/AppDatabase.cs:330-335`
  Si el proceso muere entre el commit de la migración y la creación del índice, queda esquema inconsistente.
  *Fix:* mover `CREATE UNIQUE INDEX IF NOT EXISTS` dentro de la transacción.

- [ ] **BIB-08 · Snapshot de sesión marca varias pestañas de biblioteca como `IsActive`** 🟡 Bajo — `ViewModels/MainWindowViewModel.cs:1799-1814`
  `anyLibraryActive` se calcula una vez y se aplica a todas las tab biblioteca; al restaurar, la última fila gana → puede perderse la pestaña activa real.
  *Fix:* `IsActive = (tab == activeTabSnapshot)` por índice.

- [ ] **BIB-05 · `ExportScaleValue` se carga sin clamp** 🟡 Bajo — `Data/SettingsRepository.cs:68`
  El resto de setters numéricos se clampen al cargar; este no: un JSON corrupto con `99999` se propaga a la exportación.
  *Fix:* clamp en Load idéntico al de los vecinos.

---

## 7. TTS y audio

- [ ] **EKB-16 · Sherpa: `Stop` fuera del candado y pipeline bloqueado en pausa indefinida** 🟡 Bajo — `Services/Epub/SherpaTtsService.cs:365-366, 538`
  `_player.Stop()/SetVolume()` fuera de `_sync`; `WaitUntilDrained(ct)` bloquea el hilo del pipeline mientras el usuario pausa indefinidamente.
  *Fix:* mover bajo `_sync`; pausar con timeout.

- [ ] **EKB-18 · Exportación audio: metadatos MP3 incorrectos + cancelación tardía borra archivo completo** 🟡 Bajo — `Services/Epub/AudioExportService.cs:548-549, 918-935`
  (a) `MergeToMp3` pasa el álbum como título. (b) En `RunFfmpegCore`, si `ct` se cancela justo cuando ffmpeg terminó, `ct.ThrowIfCancellationRequested()` (932) lanza dentro del writer atómico y **borra el `.part` aunque el archivo esté completo**.
  *Fix:* título = capítulo; comprobar código de salida antes de relanzar la cancelación.

- [ ] **IA-14 · `UnloadCurrentModel` bloquea al llamante hasta 3 s sin documentarlo** 🟡 Bajo — `Services/Translation/OnnxTranslationService.cs:116` + `ITranslationService.cs:26`
  Hoy se invoca desde `Task.Run` (`ReaderViewModel.cs:3771`), pero el contrato de la interfaz no lo dice.
  *Fix:* hacer async o documentar.

---

## 8. OCR y traducción

- [ ] **IA-07 · Interop WinRT con vtables manuales y slots hardcodeados** 🟠 Medio — `Services/Ocr/WindowsOcrService.cs:61, 68-69, 80-81, 250, 278, 296-303, 498-511, …`
  Offsets inconsistentes entre interfaces sugieren derivación empírica no verificable. Un slot erróneo = llamada a garbage → AV enmascarado por `catch (Exception)` genérico (226-229); `GetAvailableLanguages` (61-81) ni tiene catch: un AV ahí sube hasta la UI.
  *Fix:* proyección CsWinRT o test de golden-vtables contra el winmd.

- [ ] **IA-08 · Tokenizer sentencepiece sin NFKC → traducciones degradadas silenciosamente** 🟠 Medio — `Services/Translation/SentencePieceUnigramTokenizer.cs:126-150`
  `Normalize` solo colapsa espacios y antepone `▁`; los `.spm` de Opus-MT usan regla `nmt_nfkc`. Texto con diacríticos compuestos se tokeniza distinto a entrenamiento → pieces `<unk>`/segmentación peor.
  *Fix:* `text.Normalize(NormalizationForm.FormKC)`.

- [ ] **IA-10 · Un fallo en un box tumba toda la página de OCR** 🟡 Bajo — `Services/Ocr/OnnxOcrService.cs:468-483`
  Sin try/catch por box: un `TimeoutException` en `RecognizeBox` (474) descarta las boxes ya reconocidas.
  *Fix:* catch por box → continuar con las restantes.

- [ ] **IA-16 · Caché de traducción con LRU impreciso** 🟡 Bajo — `Services/Translation/OnnxTranslationService.cs:331-348`
  `AddToCache` con clave existente actualiza el valor pero no reordena `_cacheOrder`: la clave se evicta prematuramente.
  *Fix:* re-encolar al acertar clave (`LinkedList` + dictionary).

---

## 9. Exportación

- [ ] **IA-06 · PDF export: tareas in-flight sobreviven a la cancelación y usan la fuente disposeada** 🟠 Medio — `Services/PdfExportService.cs:79-136` + `ViewModels/BatchExportViewModel.cs:583-610`
  Al cancelar/fallar a mitad de bucle, las tareas `StartPageTask` aún en `inFlight` siguen llamando `source.GetPageBytesAsync` después de que el llamante disposea el `IComicSource` → excepciones en tareas no observadas.
  *Fix:* drenar/cancelar `inFlight` antes de salir del catch.

- [ ] **IA-12 · `samePath` compara con `OrdinalIgnoreCase` en todos los SO** 🟡 Bajo — `ViewModels/BatchExportViewModel.cs:574-577`
  En Linux/macOS `A.cbz` vs `a.cbz` se consideran la misma ruta → `CommitConvertedFile` omite borrar el original y sobreescribe un archivo distinto.
  *Fix:* usar el comparador condicional de plataforma (como en 566-569).

---

## 10. Windows / plataforma / atajos

- [ ] **BIB-04 · Asociación de archivos sin claves `UserChoice` (Win10/11)** 🟠 Medio — `Services/FileAssociationService.cs:13-18, 109-115`
  Escribe solo `HKCU\Software\Classes` (ProgID + comando). El selector "Abrir con" prioriza `...\Explorer\FileExts\.zip\UserChoice` (hash ProtectedUserChoice): la asociación puede quedar eclipsada; .zip/.rar compiten con WinRAR/7-Zip.
  *Fix:* flujo correcto UserChoice o UI guiada al panel de Windows; escribir también `OpenWithProgids`.

- [ ] **BIB-17 · `OnKeyUp` desactiva la lupa ignorando modificadores** 🟡 Bajo — `Views/MainWindow.axaml.cs:1593-1603` + `Services/ShortcutService.cs:209-220`
  `MatchesKey` solo compara `Key`: con lupa reasignada a `Z+Ctrl`, pulsar `Z` sola desactiva la lupa de otra pestaña.
  *Fix:* usar `Matches(action, e)` completo en KeyUp.

- [ ] **IA-17 · Etiqueta incorrecta en botón de preset de efectos** 🟡 Bajo — `Views/ComicEffectsPanel.axaml:243`
  Usa `Loc[epub.saveNote]` (clave de anotaciones EPUB) en vez de `effects.savePreset`.
  *Fix:* clave propia.

---

## 11. Ciclo de vida y robustez

- [ ] **COM-04 · `async void` en `Dispatcher.UIThread.Post`** 🟠 Medio — `ViewModels/ReaderViewModel.cs:~3996-4057`
  `OnOcrTtsSpeakCompleted` postea una lambda `async void`: cualquier excepción fuera del try/catch interno termina el proceso sin observador.
  *Fix:* lambda síncrona que lance `_ = Task.Run(async ...)` con catch-all.

- [ ] **COM-08 · Excepción de precache tragada sin log** 🟡 Bajo — `Services/PageCacheManager.cs:280-282`
  `catch (Exception) { }`: errores de decodificación/disco desaparecen sin rastro.
  *Fix:* loguear como `Warn` vía `LogService`.

- [ ] **COM-12 · Cancelación no propagada en webtoon** 🟡 Bajo — `ViewModels/ReaderViewModel.cs:4073-4074`
  `GetWebtoonPageBitmapAsync` no acepta ni propaga `CancellationToken` pese a que `PageCacheManager.GetPageBitmapAsync` lo admite (`PageCacheManager.cs:69`).
  *Fix:* añadir y pasar `ct`.

- [ ] **COM-14 · `TabViewModel.OnLocalizationPropertyChanged` sin guards de null** 🟡 Bajo — `ViewModels/TabViewModel.cs:67` (+`:36, :201`)
  El handler puede disparar con `Reader`/`Explorer` ya liberados por el ciclo de vida del tab.
  *Fix:* null-checks al inicio.

- [ ] **BIB-09 · `LogService.Dispose` bloquea al llamante hasta 2 s** 🟡 Bajo — `Services/LogService.cs:200`
  Llamado desde `DisposeShutdownResources` en hilo UI: si el worker está atragantado, la ventana de cierre se congela.
  *Fix:* timeout corto + log final.

- [ ] **BIB-10 · `UnhandledException` solo registra; el proceso muere igual** 🟡 Bajo — `App.axaml.cs:39-40`
  *Fix:* decisión explícita: `e.Handled = true` + toast para errores recuperables, o diálogo de crash-report.

- [ ] **BIB-11 · `DispatcherTimer` de debounce de búsqueda nunca se dispensa** 🟡 Bajo — `ViewModels/LibraryViewModel.cs:820-850`
  Queda despierto tras `Dispose()`.
  *Fix:* `Stop()` en `LibraryViewModel.Dispose`.

- [ ] **BIB-14 · Import `replace:true` no limpia `SessionTabs`** 🟡 Bajo — `Services/LibraryBackupService.cs:386-396`
  Deja pestañas apuntando a archivos borrados → "archivo no encontrado" con rutas fantasma al reiniciar.
  *Fix:* añadir `DELETE FROM SessionTabs;`.

- [ ] **BIB-15 · `ReadBackup` lee el JSON completo sin tope de tamaño** 🟡 Bajo — `Services/LibraryBackupService.cs:301-308`
  Un respaldo de varios GB → OOM sin diagnóstico (el resto de descargas sí tiene techos).
  *Fix:* rechazar `FileInfo.Length > ~200 MB`.

- [ ] **IA-13 · `BatchExportViewModel.Dispose` cancela `_cts` pero no lo disposea** 🟡 Bajo — `ViewModels/BatchExportViewModel.cs:456-461`
  A diferencia del patrón correcto en `RunConversionAsync:664-665`.
  *Fix:* `Interlocked.Exchange(ref _cts, null)?.Dispose()`.

- [ ] **BIB-16 · Progreso de descarga Piper muestra índice equivocado (closure de bucle)** 🟡 Bajo — `Services/PluginDownloadService.cs:317-323`
  La lambda captura la variable de bucle compartida `i`; el callback encola y se ejecuta cuando `i` ya avanzó (`[3/6]` instala la voz 1).
  *Fix:* capturar `int idx = i;` local (como `prefix` en `:369`).

---

## Verificaciones sin hallazgos (descartados)

- Sin inyección SQL: parámetros siempre parametrizados en todos los repositorios.
- Sin zip-slip explotable: ninguna fuente extrae EPUB/CBZ a disco; el único path a disco (`MarkdownBookParser.ResolveLocalImage`) valida contención (`MarkdownBookParser.cs:672-682`).
- Conteo de refs de `SharedBitmap` balanceado en todas las rutas de `PageCacheManager` (incluida colisión `TryAdd`).
- i18n: 618 claves referenciadas existen en los 6 locales; fallback clave-propia aceptable.
- `ComicInfoParser` usa `DtdProcessing.Prohibit`.
