# LupasReader — Informe de mejoras

Análisis del código fuente (C# .NET 10 + Avalonia, MVVM, SQLite) dividido en secciones. Prioridad: 🔴 bugs/fiabilidad → 🟡 rendimiento/UX → 🟢 estilo menor. Líneas citadas según el código actual.

---

## 1. Biblioteca

### Fiabilidad
| # | Hallazgo | Mejora |
|---|----------|--------|
| 🔴 | `LibraryRepository.cs:27` — `GetAll()` tiene `LIMIT 500` silencioso: los ítems 501+ desaparecen de la biblioteca, búsqueda y backups sin aviso. | Quitar el límite o paginar; si se mantiene, avisar al usuario. |
| 🔴 | `LibraryRepository.cs:307` — `Remove()` borra Library/ItemTags/ThumbnailCache pero deja huérfanos `ComicBookmarks`, `EbookBookmarks`, `EbookHighlights`. | Añadir esos tres `DELETE` en la misma transacción. |
| 🔴 | `LibraryViewModel.cs:539` — `Cards.Clear()` descarta `Bitmap` sin `Dispose()`; con `Refresh()` completo en cada acción la fuga se acumula. | Liberar bitmaps al vaciar la colección. |
| 🔴 | `LibraryBackupService.cs:272` — `ReadBackup` sin try/catch: JSON corrupto lanza excepción (y NRE si falta `Items`) en quien llama. | Envolver en try/catch y validar `Items` nulo. |
| 🟡 | `LibraryBackupService.cs:443` — `GetAwaiter().GetResult()` sync-over-async con I/O por cada ruta: congela la ventana en importaciones grandes. | Convertir a `async` fuera del hilo UI. |
| 🟡 | `LibraryViewModel.cs:1137` — control de duplicados global en todo el árbol, pero la BD solo exige unicidad por padre: no se puede tener "Manga" en dos carpetas. | Alinear la comprobación del VM con la regla real (por padre). |
| 🟡 | `LibraryViewModel.cs:1189` — `MoveCollectionToParent` ignora el `bool` de resultado y hace `Refresh()` igualmente. | Comprobar el retorno y avisar si falló. |
| 🟡 | `LibraryViewModel.cs:417` — suscripción a `_loc.PropertyChanged` nunca se cancela. | Desuscribir explícitamente en el VM. |
| 🟡 | `LibraryBackupService.cs:116` — `Export` escribe el fichero final directamente; un fallo a mitad deja backup corrupto. | Escribir a `.tmp` y mover sobre el destino. |

### Rendimiento / UX
- `LibraryViewModel.cs:493` — cada acción (favorito, leído, mover, borrar) ejecuta `Refresh()` completo: re-lee toda la BD con blobs de portadas y re-decodifica todas. → Actualizar solo la tarjeta afectada.
- `LibraryRepository.cs:28` — `GetAll` carga `CoverBlob` de hasta 500 entradas en memoria. → Usar thumbnails reducidos (ya existe `ThumbnailCache`).
- `LibraryViewModel.cs:584` — conteo de descendientes O(colecciones × entradas) en cada rebuild. → Precomputar mapa id→descendientes y conteos.
- `LibraryViewModel.cs:1364` — selector de portada carga bytes completos de todas las entradas. → Decodificar a miniaturas pequeñas.
- `LibraryView.axaml.cs:631` — `BringItemIntoView` duplica constantes del layout que divergen del `UniformGridLayout`. → Derivar medidas del layout real.

### Menor
- Docenas de `catch { }` vacíos (`LibraryViewModel`, `LibraryView.axaml.cs:126`, `LibraryBackupService.cs:422`) ocultan fallos reales → registrar en log al menos.
- `ComicInfoParser.cs` correcto; solo falta límite de tamaño de stream.
- SQL siempre parametrizado y transacciones bien formadas; extraer la duplicación del mapeo lector entre `GetAll` y `GetByPath` (~70 líneas).

---

## 2. Explorador

### Fiabilidad
| # | Hallazgo | Mejora |
|---|----------|--------|
| 🔴 | `ExplorerViewModel.cs:983,1062,1123,1184` — `Bitmap` descartados sin `Dispose()`; fuga en directorios con miles de archivos. | Dispose al reemplazar/limpiar. |
| 🔴 | `ExplorerViewModel.cs:1044` — hasta 4 workers escriben SQLite concurrentemente (`UpsertCover`) → riesgo "database is locked". | Centralizar escrituras en una única cola escribidora. |
| 🔴 | `ExplorerViewModel.cs:864,786` — `_libraryRepo.GetAll()`, enumeración y creación de items en hilo UI → congelación en carpetas grandes. | Mover a `Task.Run` y publicar resultado. |
| 🔴 | `ExplorerRepository.cs:130,116` — comparisons case-sensitive en SQLite pero el VM compara ignorando mayúsculas → marcadores duplicados con casing distinto en Windows. | Normalizar (NOCASE o minúsculas). |
| 🟡 | `ExplorerRepository.cs:74` — `LIKE @prefix` sin escapar `%`/`_` de rutas → borra cachés de carpetas no deseadas. | Escapar comodines antes del LIKE. |
| 🟡 | `ExplorerViewModel.cs:1666,1840` — al añadir a biblioteca, `catch {}` oculta fallos parciales. | Registrar y notificar cuántos archivos fallaron. |
| 🟡 | `ExplorerViewModel.cs:348` — `Dispose()` cancela tareas y watcher, pero no desuscribe `_loc.PropertyChanged` → VM muerto retenido por el singleton de localización. | Desuscribir en Dispose. |
| 🟡 | `ExplorerViewModel.cs:707` — comprobación de permisos con enumerador sin dispose en UI. | Usar `using` o `GetFileSystemEntries(maxCount)`. |
| 🟡 | `ExplorerViewModel.cs:2053` — el watcher recarga todo el directorio ante cualquier cambio, cancelando portadas y perdiendo selección/scroll. | Aplicar cambios puntuales (añadir/quitar el ítem afectado). |

### Rendimiento / UX
- `ExplorerViewModel.cs:505` — cada pulsación de búsqueda reconstruye `Files`/`DisplayItems` enteros. → Debounce ~200 ms o filtrado incremental.
- `ExplorerViewModel.cs:360,414,864` — `GetAll()` completo en badges, acceso rápido y carga de directorio. → Cachear el mapa biblioteca e invalidar con `LibraryChanged`.
- `ExplorerViewModel.cs:1126` — previsualizaciones de carpetas en una sola tarea secuencial. → Paralelizar o priorizar visibles.
- `ExplorerView.axaml.cs:595` — Back como "subir de nivel" choca con la convención de retroceso. → Dejar Back libre.

**Bien hecho:** SQL parametrizado, cancelación de cargas correcta (cancel → dispose → null), `NaturalSortComparer` correcto, uso de `Dispatcher.UIThread.Post`.

---

## 3. Visor de cómics

### Fiabilidad
| # | Hallazgo | Mejora |
|---|----------|--------|
| 🔴 | `ReaderViewModel.cs:842,1840` — en modo webtoon, `WebtoonPageViewModel` guarda referencia al `ComicImage` original pero `ApplyUpdatedComicImageSettings` lo reemplaza por un clon → AutoLevels/AutoCrop no afecta a páginas en webtoon. | Pasar un `Func<ComicImageSettings>` o reconstruir `WebtoonPages` al cambiar esos flags. |
| 🔴 | `ReaderViewModel.cs:3720` → `MainWindowViewModel.cs:1336` — `SaveProgressNow` en `Task.Run` llama a `PersistSession` que enumera `Tabs` fuera del hilo UI → carrera real al abrir/cerrar pestañas. | Marshar al hilo UI o snapshot de `Tabs` antes de persistir. |
| 🔴 | `ReaderViewModel.cs:3292` — `ProcessOcrCropAsync` disposea `_lastOcrCrop` de inmediato mientras el OCR anterior puede seguir leyéndolo (use-after-free nativo). | Cancelar `_ocrCts` y esperar la tarea anterior antes de disponer. |
| 🔴 | `ReaderViewModel.cs:2654,3405,3306` — fire-and-forget (TTS guiado, traducción OCR) solo captura `OperationCanceledException`; cualquier otro fallo queda como excepción no observada. | `catch (Exception)` con log/HUD en cada fire-and-forget. |
| 🔴 | `ReaderView.axaml.cs:858` — `OcrOverlay_PointerReleased` es `async void` sin try/catch → una excepción derrumba el proceso. | Envolver en try/catch + HUD de error. |
| 🟡 | `ZipComicSource.cs:112`, `SharpCompressComicSource.cs:201`, `PdfComicSource.cs:126` — `Dispose` bloquea el hilo UI en `_ioLock/_renderLock.Wait()` → congelación al cerrar pestaña con copia/render en curso. | Dispose no bloqueante. |
| 🟡 | `SharpCompressComicSource.cs:147` — ventana de carrera en waiters: `GetPageBytesAsync` puede colgarse para siempre en páginas ausentes; además `_solidCache` retiene el archivo sólido entero sin evicción. | Reconsultar caché tras el await con timeout; resolver waiters en el finally. |
| 🟡 | `ReaderViewModel.cs:2402` — `DetectPanels` (integral image + flood fill) corre en hilo UI en cada avance de página en vista guiada; `_panelCache` crece sin límite. | Mover a `Task.Run` y caché LRU acotado. |
| 🟡 | `ZipComicSource.cs:30` — si `new ZipArchive` lanza (ZIP corrupto), el `FileStream` queda sin dispose. | Try/catch que disponga y relance (como `PdfComicSource`). |
| 🟡 | `ReaderViewModel.cs:170` — `EnsureLoaded` traga todo con `catch {}`: página corrupta nunca se marca ni reintenta. | Loguear y exponer estado de error por página. |
| 🟡 | `ReaderViewModel.cs:3787` — al disponer el VM, cargas en curso reciben `ObjectDisposedException` y se marcan `IsCorrupt` (falso positivo). | Cancelar cargas en Dispose o distinguir la excepción. |

### Rendimiento / UX
- `ReaderViewModel.cs:596` — cada tick del slider de efectos escribe JSON + SQLite en hilo UI. → Debounce 300–500 ms (igual que `_saveDebounceCts` del progreso).
- `ReaderViewModel.cs:1143` — `UpdateHighlights` emite N eventos PropertyChanged por cambio de página en cómics de miles de páginas. → Actualizar solo anterior y nueva.
- `SharpCompressComicSource.cs:163` — búsqueda lineal `Entries.FirstOrDefault` por lectura de página (O(n²) en sólidos grandes). → Diccionario `Key→Entry` en el constructor.
- `PageCacheManager.cs:163` — `Clamp(precacheCount, 5, 200)` ignora valores <5 del usuario. → Limitar solo el máximo.
- `ReaderViewModel.cs:1080` — `TrySaveCover` hace lectura SQLite síncrona en hilo UI. → Mover al `Task.Run` ya existente.

### Menor
- Código muerto: `ImageProcessingService.cs:494` (`ApplyBrightnessContrastInPlace`), `ComicPanelDetectorService.cs:276` (`DilateContent`), rama inalcanzable en `PageCacheManager.cs:100`, guard `PlatformNotSupportedException` inalcanzable en `ComicSourceFactory.cs:23`.
- `ReaderViewModel.cs:911` — usar el helper `CancelAndDispose` en vez de cancel+dispose manual.

**Bien hecho:** `SharedBitmap` (refcount atómico y releases correctos), locks + conexión por operación en repos, detección de formato por magic bytes, cancelación de OCR/TTS en Dispose.

---

## 4. Lector EPUB

### Fiabilidad
| # | Hallazgo | Mejora |
|---|----------|--------|
| 🔴 | `EpubReaderViewModel.cs:1379` — `ShowHud` cancela el CTS del avance del TTS y el timer de sueño: un bookmark durante la pausa detiene la narración en silencio y pierde el timer. | Quitar esas cancelaciones de `ShowHud` (pertenecen a `TtsStop`) o re-armar tras el HUD. |
| 🔴 | `EpubReaderViewModel.cs:1630` — cada tecla en la búsqueda relanza `RebuildSearchMatches`, que lee y parsea todos los capítulos en hilo UI → congelación en EPUBs grandes. | Debounce ~250 ms + escaneo en background con cancelación. |
| 🔴 | `EpubReaderViewModel.cs:495` — `_loc.PropertyChanged` nunca se desuscribe en `Dispose` → VM retenido por el singleton. | Desuscribir en Dispose. |
| 🔴 | `EpubReaderViewModel.cs:1394` — `SaveProgressNow` en hilo de fondo toca `_onSessionChanged()` (UI) y SQLite sin serializar con `Dispose`. | Publicar al hilo UI o canal único que Dispose drene. |
| 🟡 | `EpubReaderViewModel.cs:825,868` — búsqueda de diccionario fire-and-forget sin catch y sin serialización entre búsquedas concurrentes. | Try/catch + CTS por búsqueda. |
| 🟡 | `EpubHtmlParser.cs:525` — el saneado sustituye por espacio entidades válidas (`&amp;`, `&lt;`, `&gt;`...) → corrompe texto en HTML malformado. | Preservar entidades XML básicas y numéricas. |
| 🟡 | `TtsService.cs:885` — `WaitUntilDone(40)` dentro del lock `_sync` → `Pause/Resume/Stop/Speak` de UI pueden bloquearse hasta 40 ms por iteración. | Liberar el lock durante la espera. |
| 🟡 | `SherpaTtsService.cs:230` — `Dispose` no espera al pipeline de reproducción en curso → dispose del player/gate mientras sigue sonando. | Cancelar y esperar con timeout antes de dispose. |
| 🟡 | `EpubReaderViewModel.cs:1593` — `GoToBookmark` en modo scroll ignora la posición (el bookmark guarda `PageInChapter`, solo válido en paginado). | Guardar/restaurar offset de scroll por capítulo en modo scroll. |

### Rendimiento / UX
- `EpubReaderViewModel.cs:684` + `EpubReaderView.axaml.cs:857` — paginación O(B²) construyendo árboles visuales reales en hilo UI por cada candidato → congelación al cambiar fuente o redimensionar. → Cachear altura medida por bloque y usar estimador textual como heurística.
- `EpubReaderView.axaml.cs:1057` — cada render decodifica la imagen completa en hilo UI y no disposea los `Bitmap` viejos. → Cache `Bitmap` por ruta y dispose al reemplazar.
- `EpubReaderView.axaml.cs:832` — `hasChapterHighlights` recalculado dentro del bucle de bloques. → Sacarlo del bucle.
- `EpubReaderView.axaml.cs:2094` — `async void SelectionCopy_Click`: excepción del clipboard crashea la app. → Try/catch.

**Bien hecho:** parsing XML seguro (sin XXE), tracking TTS con serie+volumen correcto, COM de SAPI liberado en `finally`, `TextLayout` disposeado en todas las rutas.

---

## 5. Ajustes y ventana principal

### Fiabilidad
| # | Hallazgo | Mejora |
|---|----------|--------|
| 🔴 | `SingleInstanceService.cs:147` — `Dispose()` desposee `_cts` con el `ListenLoopAsync` vivo → `ObjectDisposedException` como excepción no observada al cerrar. | Quitar el `_cts.Dispose()` o esperar `_listenTask`. |
| 🔴 | `TabViewModel.cs:35,150` — se suscribe a `_loc.PropertyChanged` y `Dispose` nunca desuscribe → pestaña muerta retenida que aún actualiza su `Title`. | Desuscribir en Dispose. |
| 🔴 | `PlatformService.cs:418` — el portapapeles queda abierto a través del `await File.ReadAllBytesAsync` (bloquea otras apps) y `CloseClipboard` puede ejecutarse en otro hilo (Win32 exige el mismo hilo). | Copiar bytes, cerrar clipboard, luego leer el fichero. |
| 🔴 | `SettingsViewModel.cs:360` — `_suppressSave = true` sin try/finally; si `RefreshFileAssociations` o `RefreshDatabaseSize` lanzan, todos los cambios posteriores de ajustes se guardan en silencio. | Envolver en try/finally. |
| 🟡 | `SettingsViewModel.cs:1420,1462` — descargas de FFmpeg y diccionarios con `CancellationToken.None` y sin botón cancelar → descarga colgada bloquea `IsDownloading*`. | Dar CTS + cancelar como el resto. |
| 🟡 | `SingleInstanceService.cs:62` — `SendToPrimary` con `Thread.Sleep(150)` ×3 y connects de 1,5 s desde hilo UI puede congelar varios segundos al arrancar. | Async o timeouts menores. |
| 🟡 | `MainWindowViewModel.cs:664` — comprobación de "pestaña existente" no atómica: doble clic rápido abre dos lectores del mismo cómic. | Marcar la ruta como "en apertura" al pasar el check. |
| 🟡 | `MainWindow.axaml.cs:581` — atajos globales (Ctrl+W...) procesados antes de las guardas modales → con un diálogo abierto, Ctrl+W cierra la pestaña detrás. | Mover después de las guardas. |
| 🟡 | `SettingsViewModel.cs:881` — cada tick del slider escribe SQLite síncrono en hilo UI. | Debounce o guardar al soltar. |
| 🟡 | `MainWindowViewModel.cs:1336` — `PersistSession` reescribe todas las pestañas en cada operación; en ruta caliente de cambio de página es un volcado completo. | Debounce ~1 s o escritura periódica + al cerrar. |

**Bien hecho:** `ShortcutService` sólido (normalización, conflictos, resets); mutex y `AbandonedMutexException` correctos; orden `SaveProgressNow`→`Dispose` correcto.

---

## 6. Capa de datos

### Fiabilidad
| # | Hallazgo | Mejora |
|---|----------|--------|
| 🔴 | `AppDatabase.cs:33` — si la BD está corrupta/bloqueada, `Initialize()` lanza en el constructor y la app no arranca sin salida. | Capturar y ofrecer reset/backup en vez de morir en startup. |
| 🔴 | `AppDatabase.cs:26` — sin `Foreign_keys=ON` ni FKs declaradas → huérfanos acumulados (`LibraryItemTags`, `SessionTabs`, etc.). | Activar foreign_keys y declarar FKs con `ON DELETE CASCADE`. |
| 🔴 | `SettingsRepository.cs:349` — `if (v is null) continue` impide limpiar configs opcionales (`WindowX/Y`): queda el valor viejo. | Persistir null explícitamente y tratarlo en `Load`. |
| 🟡 | `AppDatabase.cs:44` — `DeleteDatabaseFiles` traga todas las excepciones: un "reset" puede fallar en silencio. | Devolver bool o propagar el fallo. |
| 🟡 | `AppDatabase.cs:85` — `wal_checkpoint(TRUNCATE)` lanza con SQLITE_BUSY si otra conexión tiene el WAL abierto. | Usar `PASSIVE` e ignorar resultado. |
| 🟡 | `EffectPresetRepository.cs:70`, `EbookAnnotationRepository.cs:83,159,239` — `ExecuteScalar` sobre lote `INSERT; SELECT` puede devolver Id 0 silenciosamente. | Separar INSERT y `last_insert_rowid()`. |
| 🟡 | `EbookAnnotationRepository.cs:141` — sin unicidad ni borrado previo al guardar highlights: re-renderizar acumula duplicados. | `UNIQUE(FilePath, ChapterIndex, BlockIndex, StartChar, EndChar)` + upsert. |
| 🟡 | `AppDatabase.cs:236` — migración decidida con `createSql.Contains("UNIQUE")` → DROP/RECREATE innecesario en tablas futuras. | Versionar con `PRAGMA user_version`. |

### Rendimiento
- Faltan índices: `EbookBookmarks(FilePath)`, `ComicBookmarks(FilePath)`, `EbookHighlights(FilePath)`, `Library(CollectionId)`, `LibraryItemTags(TagId)` → añadir en `Initialize`.
- `SessionRepository.cs:46` — cada guardado reescribe la tabla entera (DELETE+INSERT); llamado en cada cambio de página engorda el WAL. → Debounce o solo al cerrar.
- Menor: `Directory.CreateDirectory` duplicado en `AppDatabase.cs:18`; defaults inconsistentes `ExportOptions.Threads=1` vs `AppSettings.ExportThreads=0`.

**Bien hecho:** SQL siempre parametrizado, clones completos en modelos, lock + conexión breve en repos.

---

## 7. Traducción, OCR y exportación

### Fiabilidad
| # | Hallazgo | Mejora |
|---|----------|--------|
| 🔴 | `BatchExportViewModel.cs:472` — ruta `samePath`: borra el original antes de mover el temporal; si el `Move` falla se pierde el cómic fuente. | Mover primero y borrar solo si el move tuvo éxito. |
| 🔴 | `BatchExportViewModel.cs:344` — `_ = RunConversionAsync()` fire-and-forget con catch que solo captura cancelación; otra excepción tira la app. | Capturar generales y mostrarlas en el resumen. |
| 🔴 | `AudioExportService.cs:704` — `RunFfmpeg` redirige stdout sin drenarlo → deadlock si FFmpeg llena el pipe. | No redirigir o drenar async. |
| 🔴 | `OnnxTranslationService.cs:72` — `Dispose()` hace `_gate.Wait()` bloqueante y disposea el semáforo con traducciones en vuelo; flag no atómico. | `Interlocked` + no disposear con peticiones en curso. |
| 🔴 | `OnnxOcrService.cs:45,138` — `RefreshModels()`/`Dispose()` liberan sesiones ONNX que `RecognizeAsync` concurrente puede estar usando → crash nativo. | Diferir dispose hasta que no haya inferencias en vuelo. |
| 🟡 | `AudioExportService.cs:229` — Wav + `IsWholeBook` + `MergeIntoSingleFile` con un capítulo pasa FFmpeg null → error confuso. | Exigir FFmpeg siempre que aplique la fusión (o `File.Copy` para un único WAV). |
| 🟡 | `PluginDownloadService.cs:437` — extracción con `tar.exe`: stderr sin leer (deadlock) y proceso huérfano al cancelar. | Drenar stderr async y `Kill` en cancelación. |
| 🟡 | `PluginDownloadService.cs:292` — archivo truncado de sesión anterior cuenta como instalado (solo comprueba longitud >0). | Verificar tamaño esperado/hash y redescargar. |
| 🟡 | `EpubExportService.cs:104`, `CbzExportService.cs:104` — páginas que fallan en `ProcessForExport` se omiten en silencio → export incompleto sin saber qué falta. | Recolectar fallidas y reportarlas. |
| 🟡 | `OnnxTranslationService.cs:240,312` — `First(...)` lanza `InvalidOperationException` sin mensaje útil si el modelo no expone los nombres esperados. | Búsqueda con fallback y error descriptivo. |

### Rendimiento / UX
- `OnnxTranslationService.cs:147` — reporta `sb.ToString()` completo por segmento → O(n²). → Reportar solo el delta.
- `PdfExportService.cs:82` — conversión BGRA→RGB y compresión en línea; si se invoca desde UI, congela. → `Task.Run` por página.
- `LogService.cs:103` — abre/cierra el fichero por línea y sin rotación → crece sin cota. → `StreamWriter` persistente + rotación.
- `OcrTextPostProcessor.cs:127` — pasa todo a minúsculas con cultura actual (destruye nombres propios; problema de la "I" turca). → No forzar minúsculas fuera de TTS.
- `OnnxOcrService.cs:34` — enumeración de disco bajo lock consultada desde UI. → Cache + refresh en background.
- `BatchExportViewModel.cs:522` — concatena strings linealmente → O(n²). → `StringBuilder`.

**Bien hecho:** `WindowsOcrService` libera todas las referencias COM en `finally`; `PdfExportService` genera xref correctamente; descargas con patrón tmp+move.

---

## Prioridades globales (top 10)

1. **`LIMIT 500` silencioso en `GetAll()`** — pierde ítems de la biblioteca de la vista. (Biblioteca)
2. **Pérdida del cómic fuente en exportación `samePath`** — borra antes de mover. (Export)
3. **Race en `SaveProgressNow`/`PersistSession`** — toca colecciones UI desde hilo de fondo. (Visor/Main)
4. **Dispose de sesiones ONNX y gate de traducción con trabajo en vuelo** — crash nativo. (Traducción/OCR)
5. **Deadlock de FFmpeg por stdout sin drenar.** (Export audio)
6. **`ShowHud` cancela el TTS y el timer de sueño** — narración muere en silencio. (EPUB)
7. **Fugas de `Bitmap` sin Dispose** en Biblioteca, Explorador y EPUB. (Transversal)
8. **Handlers de `_loc.PropertyChanged` que nunca se desuscriben** (Tab, EPUB VM, Biblioteca, Explorador) — singleton retiene VMs muertos. (Transversal)
9. **Faltan índices en tablas de bookmarks/highlights/Library** — scans completos crecientes. (Datos)
10. **Escrituras SQLite síncronas en hilo UI** en sliders de efectos y ajustes. (Transversal)

**Patrón transversal:** los tres grandes problemas de fiabilidad son (a) fire-and-forget sin catch general, (b) recursos no administrados (Bitmap, CTS, portapapeles) disposeados demasiado pronto o nunca, y (c) trabajo pesado/síncrono en el hilo UI. Merecen una pasada específica de corrección sobre toda la base de código.