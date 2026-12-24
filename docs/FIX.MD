# LupasReader — Informe de Auditoría Técnica y Mejoras (`FIX.MD`)

> Auditoría estática exhaustiva (y verificación de ejecución de tests) del código fuente actual en `src/LupasReader` y `tests/LupasReader.Tests`.
> Todos los hallazgos están verificados sobre la revisión vigente (no incluye incidencias ya resueltas) y se agrupan por capa, vista y subsistema con casillas `- [ ]` para su seguimiento y corrección progresiva.
> Fecha de auditoría: 2026-12-23.

---

## Resumen Ejecutivo y Mapa de Severidad

| Sección | Prefijo | Crítico | Alto | Medio | Bajo | Total |
|---|---|---:|---:|---:|---:|---:|
| 1. Aplicación, Bootstrap, Plataforma e Infraestructura | `CORE` | 2 | 2 | 7 | 4 | 15 |
| 2. Capa de Datos, SQLite y Backup | `DATA` | 0 | 4 | 3 | 3 | 10 |
| 3. Servicios: Fuentes de Cómic, Caché, Imagen, Paneles y Exportación | `SRC` | 2 | 6 | 13 | 5 | 26 |
| 4. Servicios: IA Local (OCR y Traducción Neuronal) | `AI` | 1 | 4 | 11 | 5 | 21 |
| 5. Servicios: Libros (EPUB/FB2/MD/TXT), StarDict y Audio/TTS | `EPUB` | 3 | 10 | 15 | 3 | 31 |
| 6. Presentación: Shell, Pestañas, Ajustes y Diálogos | `SHELL` | 3 | 12 | 17 | 4 | 36 |
| 7. Vista Biblioteca | `LIB` | 0 | 6 | 3 | 4 | 13 |
| 8. Vista Explorador | `EXPL` | 1 | 2 | 11 | 2 | 16 |
| 9. Vista Lector de Cómics | `COMIC` | 2 | 7 | 13 | 4 | 26 |
| 10. Vista Lector de Libros | `BOOK` | 1 | 12 | 11 | 4 | 28 |
| 11. Suite de Pruebas | `TEST` | 1 | 0 | 1 | 0 | 2 |
| **TOTAL** | — | **16** | **65** | **105** | **38** | **224** |

> **Notas de deduplicación:** La ausencia de `Dispose()` del `ServiceProvider` y servicios/VMs/pestañas en cierre de aplicación se consolida como ítem maestro en `CORE-04` (dejando en `AI-09` la fuga específica de `HybridOcrService.Dispose` / fallback de `ReaderViewModel`, y en `SHELL-14` el doble `SaveAllOnShutdown` + CTS activos). La colisión de índice único en `DeleteCollection` se divide entre la causa en datos (`DATA-04`) y la falta de manejo en la vista (`LIB-04`).

### Hoja de Ruta Recomendada por Prioridad

- **Oleada P0 — Estabilidad, corrupción/pérdida de datos y seguridad (`Crítico`):** `CORE-01`, `CORE-02`, `SRC-01`, `SRC-02`, `AI-01`, `EPUB-01`, `EPUB-02`, `EPUB-03`, `SHELL-01`, `SHELL-02`, `SHELL-03`, `EXPL-01`, `COMIC-01`, `COMIC-02`, `BOOK-01`, `TEST-01`.
- **Oleada P1 — Fugas graves, carreras, bloqueos UI y bugs funcionales visibles (`Alto`):** `CORE-03`–`CORE-04`, `DATA-01`–`DATA-04`, `SRC-03`–`SRC-08`, `AI-02`–`AI-05`, `EPUB-04`–`EPUB-13`, `SHELL-04`–`SHELL-15`, `LIB-01`–`LIB-06`, `EXPL-02`–`EXPL-03`, `COMIC-03`–`COMIC-09`, `BOOK-02`–`BOOK-13`.
- **Oleada P2 — Rendimiento, concurrencia, logging y robustez (`Medio`):** todos los ítems `Medio` (especialmente cachés, debounces de sliders/búsqueda, `PointerCaptureLost`, watchers y validación de formatos).
- **Oleada P3 — Limpieza, código muerto, i18n y pulido UX (`Bajo`):** código muerto, las 40 claves de locale huérfanas, bloques `catch { }` menores y ajustes de usabilidad.

---

## 1. Capa de Aplicación, Bootstrap, Plataforma e Infraestructura (`CORE`)

### Crítico

- [x] **`CORE-01`** · **Crítico** · *Bug/Implementación (Lectura fuera de límites)* — `src/LupasReader/Services/PlatformService.cs:548-568` (`DibToSKBitmap`)
  - **Detalle:** En DIBs de 24 bpp (`bitCount == 24`), `stride` usa 3 bytes/píxel, pero el bucle `unsafe` indexa siempre `src[x * 4 + 0..2]`. Lee más allá del final de cada fila y fuera del array fijado `dib`, corrompiendo imágenes o provocando `AccessViolationException`.
  - **Corrección:** Calcular `int bpp = bitCount / 8;`, indexar `src[x * bpp + 0..2]` y leer canal alfa `src[x * bpp + 3]` solo cuando `bitCount == 32`.

- [x] **`CORE-02`** · **Crítico** · *Seguridad/Validación + Concurrencia* — `src/LupasReader/Services/PluginDownloadService.cs:433-468` (`ExtractArchiveAsync`)
  - **Detalle:** (1) **ZipSlip / Path Traversal:** el fallback `SharpCompress` ejecuta `WriteToDirectory(..., ExtractFullPath = true)` sin validar rutas canónicas ni bloquear symlinks (tampoco se valida la salida de `tar.exe`). (2) **Deadlock de pipe:** `RedirectStandardError = true` (l. 446) sin leer nunca `proc.StandardError` antes de `WaitForExitAsync(ct)`. (3) **Proceso huérfano:** cancelar `ct` no llama a `proc.Kill(entireProcessTree: true)`.
  - **Corrección:** Extraer manualmente vía `OpenEntryStream()` validando que el destino esté dentro de `Path.GetFullPath(destDir)` y rechazando symlinks; drenar `StandardError.ReadToEndAsync(ct)` en paralelo con `WaitForExitAsync(ct)`; matar el árbol de procesos en `catch (OperationCanceledException)`.

### Alto

- [x] **`CORE-03`** · **Alto** · *Dispose/Handles/Fugas + Concurrencia + Bug* — `src/LupasReader/Services/PlatformService.cs:409-453` (`ReadImageFromWindowsClipboardAsync`)
  - **Detalle:** (1) Fuga de `SKBitmap` en l. 417 (`SKBitmap.Decode(raw) is not null` sin `using`). (2) Mantiene `OpenClipboard` abierto durante `await File.ReadAllBytesAsync(imgFile)` (l. 440): en Win32 `CloseClipboard()` falla si la continuación ocurre en otro hilo, bloqueando el portapapeles de todo el SO. (3) En `CF_HDROP` devuelve bytes crudos (JPG/BMP/WebP/GIF) sin convertir a PNG.
  - **Corrección:** Usar `using var check = SKBitmap.Decode(raw)` (o `SKBitmap.DecodeBounds`); cerrar el portapapeles antes del `await` de disco; convertir el archivo a PNG con `ConvertToPng(...)`.

- [x] **`CORE-04`** · **Alto** · *Dispose/Handles/Fugas* — `src/LupasReader/App.axaml.cs:34, 58-64` (`OnFrameworkInitializationCompleted`)
  - **Detalle:** `ServiceProvider` nunca se dispone al cerrar. `desktop.ShutdownRequested` solo dispone `Program.SingleInstance` e `ITranslationService`, dejando sin disponer `ITtsService` (OpenAL/COM/procesos), `HybridOcrService` (sesiones ONNX), `ExplorerViewModel`, `LibraryViewModel` y todas las pestañas abiertas en `MainWindowViewModel.Tabs` (archivos ZIP/PDF/EPUB y `PageCacheManager`).
  - **Corrección:** Tras `vm.SaveAllOnShutdown()` en cierre de aplicación, disponer todas las pestañas abiertas y ejecutar `(Services as IDisposable)?.Dispose()`.

### Medio

- [x] **`CORE-05`** · **Medio** · *Try-Catch/Error Handling + Concurrencia* — `src/LupasReader/App.axaml.cs:66-79` (`OnFrameworkInitializationCompleted` — callback IPC)
  - **Detalle:** `Dispatcher.UIThread.Post(async () => ...)` crea una lambda `async void` sin `try/catch`; cualquier excepción en `BringWindowToFront` u `OpenComicAsync` escapa sin registro local hacia `UnhandledException`.
  - **Corrección:** Envolver el cuerpo en `try { ... } catch (Exception ex) { logService.Error("SingleInstance", "...", ex); }`.

- [x] **`CORE-06`** · **Medio** · *Rendimiento + Logging + Dispose* — `src/LupasReader/Services/SingleInstanceService.cs:31-45, 111-114` (`Acquire`, `ListenLoopAsync`)
  - **Detalle:** El `catch` de `ListenLoopAsync` (l. 111) no tiene retardo ni logging: ante un fallo persistente de `NamedPipeServerStream`, el bucle entra en 100% CPU infinito. En `Acquire()`, excepciones distintas de `AbandonedMutexException` dejan el `Mutex` sin disponer.
  - **Corrección:** Añadir `await Task.Delay(250, ct)` (o backoff) + logging en `catch`; envolver `WaitOne` en `try/catch` disponiendo el `Mutex` si falla.

- [x] **`CORE-07`** · **Medio** · *Bug/Implementación + Usabilidad* — `src/LupasReader/Services/PlatformService.cs:279-293, 341, 494, 512-533`
  - **Detalle:** `ClipboardHasImage()` no comprueba `CfHDrop` (deshabilita erróneamente "Abrir imagen del portapapeles" para archivos copiados del Explorador); `IsImageExtension` (l. 341) es sensible a mayúsculas (rechaza `.PNG`/`.JPG`); `DibToSKBitmap` usa `SKAlphaType.Premul` para píxeles 32 bpp sin premultiplicar e ignora máscaras `BI_BITFIELDS`; `GetClipboardDataBytes` (l. 494) convierte `nuint` a `(int)` sin validar overflow.
  - **Corrección:** Comprobar `CfHDrop` en `ClipboardHasImage()`; usar `ext?.ToLowerInvariant()`; usar `SKAlphaType.Unpremul` y validar `size <= int.MaxValue`.

- [x] **`CORE-08`** · **Medio** · *Bug/Implementación + Seguridad + Rendimiento* — `src/LupasReader/Services/PluginDownloadService.cs:40, 68, 97-110, 200-210, 231-254, 345`
  - **Detalle:** (1) `catch when (file.Optional)` (l. 345) traga `OperationCanceledException`. (2) Al aplanar diccionarios (l. 97-110), `Directory.Delete(sub, true)` borra subdirectorios como `res/`. (3) Crea un nuevo `HttpClient` por llamada/voz (riesgo de agotamiento de sockets). (4) `Path.Combine(targetRoot, id)` se ejecuta antes de validar `id` y `voiceId` no rechaza `..`, `/` ni `\`.
  - **Corrección:** Filtrar `when (file.Optional && ex is not OperationCanceledException)`; mover subcarpetas antes de borrar `sub`; reutilizar un `HttpClient` estático con `PooledConnectionLifetime`; validar `id`/`voiceId` antes de `Path.Combine`.

- [x] **`CORE-09`** · **Medio** · *Bug/Implementación* — `src/LupasReader/Services/ShortcutService.cs:222-266` (`FindConflict`, `ReplaceConflict`, `SwapConflict`)
  - **Detalle:** `FindConflict` solo devuelve el primer conflicto (acciones `Global` pueden colisionar con varias vistas a la vez); `SwapConflict` no valida si `oldTarget` genera un nuevo conflicto en el ámbito contrario; ambos realizan 2 escrituras SQLite separadas sin transacción.
  - **Corrección:** Devolver lista `FindConflicts`, validar conflictos antes del swap y persistir ambos cambios en una única transacción en `ShortcutRepository`.

- [x] **`CORE-10`** · **Medio** · *Rendimiento + Concurrencia + Fiabilidad* — `src/LupasReader/Services/LogService.cs:84-110` (`Write`)
  - **Detalle:** Ejecuta `Directory.CreateDirectory` + `File.AppendAllText` de forma síncrona bajo `lock` en el hilo llamador (frecuentemente UI) y carece de rotación o límite de tamaño.
  - **Corrección:** Añadir rotación simple (p. ej. 5–10 MB → `.log.1`) y cola asíncrona en segundo plano (`Channel<string>`) con flush al cerrar.

- [x] **`CORE-11`** · **Medio** · *Dispose/Handles/Fugas + Bug (Linux/macOS)* — `src/LupasReader/Services/PlatformService.cs:108-144, 259-267, 603-612` (`ShowInFolder`, `OpenUrl`, `OpenFolder`)
  - **Detalle:** Los `Process.Start(...)` no disponen el objeto `Process` devuelto (fuga de handles). En Linux/macOS se arman argumentos con comillas manuales en vez de `ArgumentList`, fallando en rutas con comillas dobles.
  - **Corrección:** Usar `using var p = Process.Start(psi);` y poblar `psi.ArgumentList.Add(...)`.

### Bajo

- [ ] **`CORE-12`** · **Bajo** · *Usabilidad/Fiabilidad + Try-Catch* — `src/LupasReader/App.axaml.cs:100-112` (`ResolveInitialFileArg`)
  - **Detalle:** Exige `args.Length == 1` (descarta rutas si hay varios argumentos o flags) y silencia errores con `catch { }`.
  - **Corrección:** Buscar el primer argumento de archivo/carpeta válido (o soportar varios) y registrar errores de ruta.

- [ ] **`CORE-13`** · **Bajo** · *Bug/Implementación + Logging* — `src/LupasReader/Services/FileAssociationService.cs:13-18, 60-63, 92-95`
  - **Detalle:** `AllSupportedExtensions` omite `.markdown` (soportado por `ComicSourceHelpers`) y los `catch` silencian errores del registro sin log.
  - **Corrección:** Añadir `.markdown` si procede y registrar fallos en `LogService`.

- [ ] **`CORE-14`** · **Bajo** · *Código muerto + Rendimiento + Logging* — `src/LupasReader/Services/LocalizationService.cs:71-74, 82-86, 130` & `Assets/Locales/*.json`
  - **Detalle:** Existen **40 claves huérfanas** en los 6 idiomas (240 entradas muertas; ver Anexo B). `SetLanguage` emite 4 `PropertyChanged` redundantes (`"Item"`, `"Item[]"`, `""`, `"CurrentLanguage"`). `StripSmallHtml` no usa `[GeneratedRegex]`. `LoadAllLocales` silencia errores de parseo JSON.
  - **Corrección:** Limpiar las 40 claves muertas, usar `[GeneratedRegex]`, notificar solo `"Item[]"` + `nameof(CurrentLanguage)` y registrar fallos de carga de locale.

- [ ] **`CORE-15`** · **Bajo** · *Código muerto + i18n + Logging* — `ShortcutService.cs:281`, `App.axaml.cs:2`, `LogService.cs:1, 61, 74`, `PluginDownloadService.cs:49-50`
  - **Detalle:** `ShortcutService.ResetSlot` sin llamadas; `using Avalonia.Controls;` sin uso en `App.axaml.cs`; `using System.Diagnostics;` y 2 `catch { }` vacíos en `LogService.cs`; cadena `"Descargando FFmpeg..."` hardcodeada en español en `PluginDownloadService`.
  - **Corrección:** Eliminar `using`/métodos muertos, revisar catches de `LogService` y localizar mensajes de descarga.

---

## 2. Capa de Datos, SQLite y Backup (`DATA`)

### Alto

- [x] **`DATA-01`** · **Alto** · *Concurrencia/Thread UI (SQLite locking)* — `src/LupasReader/Data/AppDatabase.cs:29, 97` + repositorios + `App.axaml.cs:46-49`
  - **Detalle:** `Cache = SqliteCacheMode.Shared` (obsoleto) junto con `WAL` produce bloqueos de tabla (`SQLITE_LOCKED`) que **`PRAGMA busy_timeout=5000` NO reintenta**. Cada repositorio tiene su propio `object _lock` independiente (y `CompactDatabase()`/`LibraryBackupService` no usan ninguno). Además, `App.axaml.cs` ejecuta `PurgeOrphansNotInLibrary()` (incluye `VACUUM;` exclusivo) al arranque en paralelo con lecturas de UI.
  - **Corrección:** Cambiar a `Cache = SqliteCacheMode.Default`, usar un lock de escritura compartido en `AppDatabase` para DDL/`VACUUM`/importación y evitar `VACUUM` automático al arranque.

- [x] **`DATA-02`** · **Alto** · *Bug/Implementación + Rendimiento (Collation inconsistente)* — `LibraryRepository.cs:51-53, 152, 177, 209, 225, 262, 306, 728`, `ThumbnailCacheRepository.cs:22, 57, 72`, `EbookAnnotationRepository.cs:48, 108, 198`
  - **Detalle:** Las PK `FilePath` usan `BINARY`, pero en Windows varias consultas usan `COLLATE NOCASE` mientras otras no: (1) `TouchOpened`, `UpdateProgress` y fallback de `SaveEbookSettings` usan `ON CONFLICT(FilePath)` (sensible a mayúsculas) pudiendo crear filas duplicadas con distinto casing. (2) `UpdateCover*`, borrados de `ThumbnailCache` y todo `ThumbnailCacheRepository`/`EbookAnnotationRepository` comparan sin `COLLATE NOCASE`. (3) `COLLATE NOCASE` sobre índices `BINARY` fuerza **full table scans**.
  - **Corrección:** Normalizar canónicamente rutas antes de insertar/consultar en Windows (o `ResolveCanonicalPath`) y alinear la colación de índices y consultas en todos los repositorios.

- [x] **`DATA-03`** · **Alto** · *Seguridad/Validación + Bug (Pérdida de datos / NRE)* — `src/LupasReader/Services/LibraryBackupService.cs:326-342, 404, 491` (`ReadBackup`, `Import`)
  - **Detalle:** `LibraryBackupData.Version` inicia a `1` y `ReadBackup` solo comprueba `data.Version > BackupVersion`: un JSON arbitrario como `{}` se acepta como backup válido y, en modo Reemplazar (`replace: true`), **borra toda la biblioteca**. Tampoco rechaza `Version <= 0` ni limpia elementos `null` o nombres vacíos en `data.Collections` (causando `NullReferenceException` en líneas 404 y 491).
  - **Corrección:** Validar explícitamente con `JsonDocument` la presencia de `Version` en `[1..BackupVersion]` y `Items`/`Collections`; filtrar `data.Collections.RemoveAll(c => c is null || string.IsNullOrWhiteSpace(c.Name))`.

- [x] **`DATA-04`** · **Alto** · *Bug/Implementación* — `src/LupasReader/Data/LibraryRepository.cs:606-652` (`DeleteCollection`)
  - **Detalle:** Al eliminar una colección padre, `UPDATE LibraryCollections SET ParentCollectionId = $pid WHERE ParentCollectionId = $id;` viola el índice único `UX_LibraryCollections_Parent_Name` si una subcolección comparte nombre (nocase) con otra existente en `$pid`, lanzando `SqliteException` no capturada (ver también `LIB-04`).
  - **Corrección:** Detectar colisiones de nombre antes de reparentar dentro de la transacción y renombrar automáticamente (p. ej. `"Nombre (2)"`) o fusionar la subcolección.

### Medio

- [x] **`DATA-05`** · **Medio** · *Concurrencia + Bug/Implementación* — `src/LupasReader/Services/LibraryBackupService.cs:138-281, 362-450` (`BuildBackupData`, `Import`)
  - **Detalle:** `BuildBackupData()` realiza 6 `SELECT` sin transacción de lectura (riesgo de snapshot inconsistente). Ni `BuildBackupData()` ni `Import()` coordinan locks con los repositorios. En `Import(..., replace: false)`, los elementos recién insertados no se añaden a `existingPaths`, duplicando marcadores/resaltados si el JSON trae rutas repetidas o con distinto casing.
  - **Corrección:** Envolver `BuildBackupData()` en una transacción de lectura, usar el lock compartido de `AppDatabase` y actualizar `existingPaths[item.FilePath] = item.FilePath` tras insertar.

- [x] **`DATA-06`** · **Medio** · *Rendimiento + Fiabilidad* — `src/LupasReader/Data/AppDatabase.cs:99-216`
  - **Detalle:** (1) Faltan 6 índices frecuentes: `EbookBookmarks(FilePath)`, `ComicBookmarks(FilePath)`, `EbookHighlights(FilePath)`, `Library(CollectionId)`, `LibraryCollections(ParentCollectionId)` y `LibraryItemTags(TagId)`. (2) `ExplorerCovers` crece sin límite ni política LRU. (3) `ExplorerBookmarks.FolderPath` fuerza `UNIQUE COLLATE NOCASE` incluso en Linux/macOS.
  - **Corrección:** Añadir los 6 índices con `CREATE INDEX IF NOT EXISTS`; añadir cuota/limpieza LRU por `UpdatedUtc` para `ExplorerCovers`; adaptar colación de `ExplorerBookmarks` según SO.

- [x] **`DATA-07`** · **Medio** · *Fiabilidad + Rendimiento* — `src/LupasReader/Data/LibraryRepository.cs:326-332, 753-772` (`RemoveMany`, `GetSubtreeIds`)
  - **Detalle:** `GetSubtreeIds` carece de `HashSet<long> visited` para prevenir bucles infinitos/OOM ante ciclos en `ParentCollectionId`. `RemoveMany` abre una conexión y transacción por cada ruta en lugar de agrupar todos los borrados en una sola.
  - **Corrección:** Añadir detección de ciclos en `GetSubtreeIds` y ejecutar `RemoveMany` en un único `lock` + conexión + transacción.

### Bajo

- [ ] **`DATA-08`** · **Bajo** · *Bug/Implementación* — `src/LupasReader/Data/LibraryRepository.cs:422` (`SetReadingStates`)
  - **Detalle:** Marcar como `Read` asigna `CurrentPage = TotalPages` aunque `CurrentPage` es 0-indexado (`0..TotalPages - 1`), dejando un valor fuera de rango (+1).
  - **Corrección:** Usar `CASE WHEN TotalPages > 0 THEN TotalPages - 1 ELSE CurrentPage END`.

- [ ] **`DATA-09`** · **Bajo** · *Bug/Implementación* — `src/LupasReader/Data/SettingsRepository.cs:61, 115-116, 356` (`Load`, `SaveAll`)
  - **Detalle:** `SaveAll` omite valores `null` (p. ej. `WindowX`/`WindowY` no se borran al volver a `null`); `ExportFormat` compara sensible a mayúsculas; `ExplorerSidebarWidth`/`ExplorerBookmarksHeight` carecen de cota superior y los `double.TryParse` no descartan `NaN`/`Infinity`.
  - **Corrección:** Eliminar clave cuando `v is null`, comparar `ExportFormat` en minúsculas y validar `double.IsFinite(d)` + cota superior.

- [ ] **`DATA-10`** · **Bajo** · *Código muerto + Logging* — `AppDatabase.cs:18, 54, 79`, `EffectPresetRepository.cs:116`, `LibraryRepository.cs:145, 405, 674`, `ThumbnailCacheRepository.cs:51`, `LibraryBackupService.cs:320`
  - **Detalle:** `Directory.CreateDirectory` duplicado en `AppDatabase.cs:18`; métodos públicos sin uso (`LibraryRepository.SetReadingState`, `LibraryRepository.GetCollectionSubtreeCounts`, `ThumbnailCacheRepository.DeleteForComic`); 5 bloques `catch` silenciosos sin log que pueden ocultar JSON corrupto o fallos de borrado.
  - **Corrección:** Eliminar duplicados y métodos sin uso; añadir logging en los `catch`.

---

## 3. Servicios: Fuentes de Cómic, Caché, Imagen, Paneles y Exportación (`SRC`)

### Crítico

- [x] **`SRC-01`** · **Crítico** · *Seguridad/Validación (XXE / XML Bomb)* — `src/LupasReader/Services/EpubExportService.cs:147-155` (`ExportAsync`)
  - **Detalle:** Re-parsea `comicInfoBytes` con `XDocument.Load(xmlStream)` sin prohibir DTD ni limitar tamaño (a diferencia de `ComicInfoParser`), además de silenciar errores con `catch { }`.
  - **Corrección:** Extraer `LanguageISO` y `Manga` mediante `ComicInfoParser` (con `DtdProcessing.Prohibit`, `XmlResolver = null` y límite 1 MiB) y registrar fallos.

- [x] **`SRC-02`** · **Crítico** · *Bug/Implementación + Try-Catch* — `src/LupasReader/Services/Sources/SevenZipComicSource.cs:13-14`, `SharpCompressComicSource.cs:109-138, 188-189`
  - **Detalle:** `SevenZipComicSource.OpenSequentialReader` llama a `ReaderFactory.OpenReader(stream)`. En `SharpCompress 0.50.12`, `ReaderFactory` **no soporta 7z** y lanza `InvalidOperationException`. Como los `.7z`/`.cb7` por defecto son sólidos, `RunSolidBackgroundReader` falla siempre en la entrada 0, el `catch` silencioso (l. 134) lo oculta y todas las páginas resuelven a `null`.
  - **Corrección:** Sobrescribir la extracción sólida en `SevenZipComicSource` usando `SevenZipArchive.ExtractAllEntries()` (que devuelve un `IReader` válido para 7z sólidos) y registrar errores en `RunSolidBackgroundReader`.

### Alto

- [x] **`SRC-03`** · **Alto** · *Concurrencia + Dispose (Use-After-Free `SharedBitmap`)* — `src/LupasReader/Services/PageCacheManager.cs:58-67, 101-111` (`GetPageBitmapAsync`)
  - **Detalle:** `TryAddRef()` se llama **después** de publicar el bitmap en `_rawBitmaps`/`_processedBitmaps` vía `TryAdd`, e ignora su `bool` de retorno. Si `EvictOutside`, `InvalidateProcessedCache` o `Dispose` liberan la entrada en esa ventana, se entrega un `SKBitmap` ya destruido (y el `Release()` posterior deja `_refCount == -1`).
  - **Corrección:** Adquirir la referencia para el llamador (`initialRefCount: 2` o `TryAddRef()` previo) **antes** de `TryAdd`; si `TryAdd` falla, liberar dos veces. Verificar siempre el retorno de `TryAddRef()`.

- [x] **`SRC-04`** · **Alto** · *Dispose/Handles/Fugas + Concurrencia* — `src/LupasReader/Services/PageCacheManager.cs:48-58, 119, 210-228` (`GetPageBitmapAsync`, `Dispose`)
  - **Detalle:** `Dispose()` dispone `_loadGate` de inmediato sin esperar tareas activas (`ObjectDisposedException` en `WaitAsync`/`Release`). Además, `GetPageBitmapAsync` no re-comprueba `_disposed` tras los `await`, pudiendo insertar nuevos `SharedBitmap` después del `Clear()` de `Dispose()` (fuga nativa permanente).
  - **Corrección:** Comprobar `Volatile.Read(ref _disposed)` tras cada `await` y antes de `TryAdd` (liberando el bitmap si ya está disposed), y no disponer `_loadGate` mientras existan llamadores activos.

- [x] **`SRC-05`** · **Alto** · *Bug/Implementación* — `src/LupasReader/Services/ImageProcessingService.cs:218-224`, `CbzExportService.cs:106`, `EpubExportService.cs:109`, `PdfExportService.cs:96`
  - **Detalle:** `ProcessForExport` solo aplica `filters.Rotation` (global) e ignora por completo `filters.PageRotations` (rotación individual por página); ningún exportador pasa la rotación de página.
  - **Corrección:** Añadir parámetro `int extraRotation = 0` a `ProcessForExport` y sumar `PageRotations[pageIndex]` en los 3 exportadores.

- [x] **`SRC-06`** · **Alto** · *Bug/Implementación* — `src/LupasReader/Services/Sources/EpubComicSource.cs:31-37` vs `Models/ComicModels.cs:3-9`
  - **Detalle:** `EpubComicSource` intercambia los argumentos `RelativePath` y `Folder` al construir `ComicPage`: `Folder` recibe la ruta completa única de cada imagen y `BuildChapters` genera **1 capítulo por página** en mangas EPUB.
  - **Corrección:** Intercambiar argumentos 3 y 4 a `(i, ComicSourceHelpers.GetFileName(rel), rel, ComicSourceHelpers.GetFolder(rel), _entries[i])`.

- [x] **`SRC-07`** · **Alto** · *Dispose/Handles/Fugas* — `src/LupasReader/Services/Sources/SharpCompressComicSource.cs:43-102`, `RarComicSource.cs:10`, `SevenZipComicSource.cs:10`, `TarComicSource.cs:10`
  - **Detalle:** El constructor no tiene `try/catch`: si falla al enumerar/ordenar entradas de un archivo corrupto, fuga `_archive`, `_ioLock` y `_bgCts` manteniendo el bloqueo del archivo en el SO. En archivos sólidos, `_archive` se mantiene abierto innecesariamente toda la sesión aunque las lecturas usen nuevos `FileStream`.
  - **Corrección:** Envolver el constructor en `try/catch` liberando recursos antes de relanzar; disponer `_archive` en sólidos tras indexar metadatos/entradas (salvo si se reutiliza para 7z).

- [x] **`SRC-08`** · **Alto** · *Bug/Implementación* — `src/LupasReader/Services/ComicPanelDetectorService.cs:53-77, 427` (`DetectPanels`, `SplitBridgedRecursive`)
  - **Detalle:** Cuando las viñetas sin bordes hacen fallar `FloodFillGutters`, el fallback `SplitByProjectionValleys` usa correctamente `isContent`. Sin embargo, la línea 77 vuelve a ejecutar `SplitBridgedComponents` usando la `panelMask` **fallida**, recortando o destruyendo las viñetas recuperadas.
  - **Corrección:** Usar `activeMask = usedFallback ? isContent : panelMask` (u omitir `SplitBridgedComponents` tras el fallback).

### Medio

- [ ] **`SRC-09`** · **Medio** · *Concurrencia + Dispose* — `src/LupasReader/Services/PageCacheManager.cs:42-43, 86-111, 145-187`
  - **Detalle:** `_processedBitmaps` se indexa solo por `int index` (sin generación), permitiendo insertar procesados obsoletos tras `InvalidateProcessedCache()`; si `ApplyAutoCrop` lanza, `step1` (`ApplyAutoLevels`) no se dispone; `_precacheCts` se manipula sin lock y el `Task.Run` de precarga solo captura `OperationCanceledException`.
  - **Corrección:** Añadir contador `_processedGeneration`, proteger `step1` con `try/catch { step1?.Dispose(); throw; }`, sincronizar `_precacheCts` con lock y capturar excepciones no fatales en precarga.

- [ ] **`SRC-10`** · **Medio** · *Rendimiento + Bug* — `src/LupasReader/Services/PdfExportService.cs:82-125, 164-216` (`ExportAsync`, `BuildImagePayload`)
  - **Detalle:** Ignora `options.Threads` (exportación secuencial). Con WebP (defecto), codifica a WebP con pérdida y acto seguido re-decodifica a BGRA/RGB para comprimir con zlib (pérdida de calidad + doble CPU + 3 copias RAM). Además `new byte[(long)bgra.RowBytes * h]` (l. 184) puede desbordar porque solo se comprueba `w * h * 3 <= int.MaxValue`.
  - **Corrección:** Paralelizar procesado respetando `options.Threads` (escribiendo PDF en orden), añadir método directo `ProcessForExportBitmap` sin recodificar y validar `(long)bgra.RowBytes * h <= int.MaxValue`.

- [ ] **`SRC-11`** · **Medio** · *Bug/Implementación* — `src/LupasReader/Services/ExplorerCoverService.cs:29-32, 48-93, 113-116`
  - **Detalle:** `EbookExtensions` omite `.md`, `.markdown` y `.txt`, ocultándolos en todos los filtros del Explorador y clasificándolos como `Comic`. Si `EncodeCoverBytes` devuelve `null` sobre una portada corrupta, no hace fallback a `book.GetOrRenderCoverBytes()`.
  - **Corrección:** Incluir `.md`, `.markdown`, `.txt` (o reusar `ComicSourceHelpers.IsEbookFile`) y añadir fallback a `GetOrRenderCoverBytes()`.

- [ ] **`SRC-12`** · **Medio** · *Bug/Implementación* — `src/LupasReader/Services/ComicInfoParser.cs:74, 89` (`ParseValidatedStream`)
  - **Detalle:** Línea 89 devuelve `null` si faltan `Title`, `Series`, `Writer` y `Summary`, descartando `ComicInfo.xml` válidos que solo tengan `Penciller`, `Publisher`, `Year` o `Number`. Línea 74 parsea `Year` sin `CultureInfo.InvariantCulture`.
  - **Corrección:** Retornar `meta.HasMeaningfulInfo() ? meta : null;` y usar `CultureInfo.InvariantCulture`.

- [ ] **`SRC-13`** · **Medio** · *Bug/Implementación* — `src/LupasReader/Services/ImageProcessingService.cs:15-56, 159-189, 196, 278-280`
  - **Detalle:** `ApplyAutoLevels` copia píxeles `Premul` a destino `Unpremul` sin des-premultiplicar; `CreateCoverJpeg`, `CreateThumbnail` y `ProcessForExport` no validan `Width/Height > 0` ni valores `null` de `Copy`, `SKImage.FromBitmap` o `Encode`.
  - **Corrección:** Respetar `AlphaType`, validar dimensiones `> 0` y comprobar retornos nulos.

- [ ] **`SRC-14`** · **Medio** · *Try-Catch + Logging + Seguridad* — `CbzExportService.cs:52-55, 71, 79-85, 108-113, 130-137`, `EpubExportService.cs:71, 109-127, 174-182`, `PdfExportService.cs:75, 98-101, 144-152`
  - **Detalle:** Los 3 exportadores escriben directo sobre `options.OutputPath` y hacen `File.Delete(options.OutputPath)` en `catch` (destruyen el archivo previo si el usuario sobrescribía y falla/cancela); silencian excepciones por página sin `LogService`; `EpubExportService` no valida `bounds.Width/Height > 0`; `CbzExportService` no sanea `/` ni `..` en entradas ZIP.
  - **Corrección:** Escribir a `.tmp` y renombrar atómicamente; inyectar `LogService` para registrar páginas omitidas; validar bounds en EPUB y sanear rutas relativas en CBZ.

- [ ] **`SRC-15`** · **Medio** · *Bug/Implementación* — `ZipComicSource.cs:56`, `SharpCompressComicSource.cs:71`, `FolderComicSource.cs:37`
  - **Detalle:** No filtran `ComicSourceHelpers.IsMacOsMetadataPath(...)`, cargando archivos `__MACOSX/._*.jpg` como páginas corruptas y creando un capítulo `__MACOSX`.
  - **Corrección:** Añadir `&& !ComicSourceHelpers.IsMacOsMetadataPath(...)` en los 3 filtros.

- [ ] **`SRC-16`** · **Medio** · *Bug/Implementación* — `src/LupasReader/Services/Sources/SharpCompressComicSource.cs:49-68, 109-128`
  - **Detalle:** En archivos sólidos RAR/7z se salta `ComicInfo.xml` en el constructor y `RunSolidBackgroundReader` solo procesa imágenes, dejando `Metadata` siempre a `null`.
  - **Corrección:** Capturar `ComicInfo.xml` durante el barrido en `RunSolidBackgroundReader` y publicarlo de forma thread-safe.

- [ ] **`SRC-17`** · **Medio** · *Rendimiento + Fiabilidad* — `src/LupasReader/Services/Sources/SharpCompressComicSource.cs:110, 122, 170-217`, `ZipComicSource.cs:31`
  - **Detalle:** `ExtractEvictedSolidPageAsync` no vuelve a guardar la página extraída en caché (cada lectura re-descomprime desde byte 0); `CopyTo(ms)` síncrono ignora `ct`; `FileShare.Read` falla si otro proceso abre el archivo con escritura compartida.
  - **Corrección:** Re-cachear vía `StoreSolidPage`, usar copia cancelable con `ct` y abrir con `FileShare.ReadWrite`.

- [ ] **`SRC-18`** · **Medio** · *Rendimiento* — `src/LupasReader/Services/Sources/PdfComicSource.cs:130-135` (`GetPageInfoAsync`)
  - **Detalle:** Llama a `DecodePageAsync` (render PDFium completo a 144 DPI) solo para leer ancho/alto, pese a tener `_pageSizes[index]` ya cacheado en memoria.
  - **Corrección:** Calcular dimensiones directamente desde `_pageSizes[index]` y el helper de DPI en O(1).

- [ ] **`SRC-19`** · **Medio** · *Fiabilidad* — `src/LupasReader/Services/Sources/FolderComicSource.cs:36`
  - **Detalle:** `Directory.EnumerateFiles(..., SearchOption.AllDirectories)` lanza `UnauthorizedAccessException` si una sola subcarpeta no es accesible, abortando toda la apertura.
  - **Corrección:** Usar `new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }`.

- [ ] **`SRC-20`** · **Medio** · *Concurrencia + Rendimiento* — `src/LupasReader/Services/Sources/EpubComicSource.cs:14, 43-56`
  - **Detalle:** `GetPageBytesAsync` lee síncronamente y devuelve `Task.FromResult`, por lo que tanto descompresión ZIP como `SKBitmap.Decode` corren en el hilo llamador. `_disposed` no es `volatile`.
  - **Corrección:** Ejecutar en `Task.Run(..., ct)` y marcar `_disposed` como `volatile`.

- [ ] **`SRC-21`** · **Medio** · *Bug/Implementación* — `src/LupasReader/Services/ComicPanelDetectorService.cs:7, 19-21, 41-43, 84-85` (`DetectPanels`)
  - **Detalle:** Escalar `Math.Max(W, H)` a `1200 px` aplasta tiras Webtoon altas (p. ej. `800×15000` → `64×1200`), haciendo que `minH` descarte viñetas reales y `padX/padY`/`radius` pierdan sentido.
  - **Corrección:** Detectar ratios verticales extremos (`Height > Width * 2.5`) y analizar por ventanas solapadas o proyección horizontal por ancho.

### Bajo

- [ ] **`SRC-22`** · **Bajo** · *Rendimiento + Bug* — `src/LupasReader/Services/Sources/ZipComicSource.cs:99` (`GetPageBytesAsync`)
  - **Detalle:** `_archive.GetEntry(entryKey)` escanea O(N) por lectura y falla si existen nombres duplicados.
  - **Corrección:** Mantener un array `ZipArchiveEntry[] _pageEntries` paralelo a `Pages`.

- [ ] **`SRC-23`** · **Bajo** · *Fiabilidad* — `src/LupasReader/Services/Sources/PdfComicSource.cs:125-127` (`GetPageBytesAsync`)
  - **Detalle:** Faltan comprobaciones de `null` tras `SKImage.FromBitmap(bmp)` y `image.Encode(...)`.
  - **Corrección:** Retornar `null` si `image` o `data` son `null`.

- [ ] **`SRC-24`** · **Bajo** · *Rendimiento + Validación* — `src/LupasReader/Services/Sources/ClipboardComicSource.cs:23, 41-49, 56-63`
  - **Detalle:** `GetPageInfoAsync` decodifica el bitmap completo en vez de usar `ComicSourceHelpers.IdentifyImage`; `IdentifyFormat` duplica detección y omite WebP/GIF; el ctor no valida `imageBytes` nulo.
  - **Corrección:** Reutilizar `IdentifyImage`, eliminar `IdentifyFormat` y añadir `ArgumentNullException.ThrowIfNull(imageBytes)`.

- [ ] **`SRC-25`** · **Bajo** · *Logging + Fiabilidad* — `ComicSourceFactory.cs:53, 91`, `ComicSourceHelpers.cs:55, 95, 157`, `ZipComicSource.cs:51, 169`, `SharpCompressComicSource.cs:64, 134, 372`, `FolderComicSource.cs:33`
  - **Detalle:** `fs.Read(header)` en `ComicSourceFactory.cs:53` puede leer menos de 264 bytes sobre red/SMB rompiendo detección TAR; múltiples `catch { }` silenciosos sin trazas.
  - **Corrección:** Usar `fs.ReadAtLeast(header, header.Length, throwOnEndOfStream: false)` y registrar excepciones relevantes.

- [ ] **`SRC-26`** · **Bajo** · *Validación + i18n* — `Models/SharedBitmap.cs:18, 24, 37-45`, `Services/EpubExportService.cs:200, 220`
  - **Detalle:** `SharedBitmap` carece de `ArgumentNullException.ThrowIfNull(bitmap)`, lectura volátil de `_bitmap` y diagnóstico/guarda contra doble `Release()` (underflow). `EpubExportService` hardcodea `"Página {number}"` en español.
  - **Corrección:** Endurecer `SharedBitmap` y localizar etiquetas de página/TOC en `EpubExportService`.

---

## 4. Servicios: IA Local — OCR y Traducción Neuronal (`AI`)

### Crítico

- [x] **`AI-01`** · **Crítico** · *Concurrencia + Dispose (Use-After-Free `InferenceSession`)* — `src/LupasReader/Services/Ocr/OnnxOcrService.cs:44-56, 92-131, 133-155, 494`
  - **Detalle:** `EnsureSessions` suelta `_sync` antes de ejecutar `detSession.Run` / `recSession.Run`. Si `RefreshModels()` o `Dispose()` corren concurrentemente, disponen los `InferenceSession` nativos en mitad de `OrtRun` → `ObjectDisposedException` o `AccessViolationException` en `onnxruntime.dll`.
  - **Corrección:** Proteger el ciclo de vida de sesiones con `ReaderWriterLockSlim` (o bundle con refcount) manteniendo el bloqueo de lectura durante toda la inferencia y comprobando `_disposed` antes de crear sesiones.

### Alto

- [x] **`AI-02`** · **Alto** · *Bug/Implementación (Crash `ArgumentException`)* — `src/LupasReader/Services/Ocr/OnnxOcrService.cs:360-369` (`ExtractBoxesFromProbMap`)
  - **Detalle:** El comparador de `List<SKRectI>.Sort` no es transitivo (compara `Left` si hay solapamiento vertical `> 45%` y `cy` en caso contrario), produciendo ciclos `A > B > C > A` y lanzando `ArgumentException` con `> 16` cajas escalonadas.
  - **Corrección:** Agrupar cajas por bandas horizontales primero y ordenar bandas por Y y cajas dentro de cada banda por `Left`.

- [x] **`AI-03`** · **Alto** · *Concurrencia + Dispose* — `src/LupasReader/Services/Translation/OnnxTranslationService.cs:30, 57-84, 128-167`
  - **Detalle:** `_disposed` no es volátil ni atómico; `TranslateWithSingleModelAsync` no re-comprueba `_disposed` tras adquirir `_gate`, permitiendo cargar sesiones de hasta 7.5 GB en `_loaded` tras `Dispose()` (nunca liberadas) y lanzar `ObjectDisposedException` en `_gate.Release()`; `UnloadCurrentModel()` no comprueba `_disposed` y usa `_gate.Wait()` bloqueante.
  - **Corrección:** Usar `Interlocked.Exchange` para `_disposed`, re-comprobar `_disposed` tras adquirir `_gate` (y en `UnloadCurrentModel`), y no disponer `_gate` mientras haya waiters en vuelo.

- [x] **`AI-04`** · **Alto** · *Concurrencia/Thread UI + Rendimiento* — `src/LupasReader/Services/Ocr/WindowsOcrService.cs:99-197`, `ReaderViewModel.cs:2797, 2982, 3666`
  - **Detalle:** A diferencia de `OnnxOcrService`, `WindowsOcrService.RecognizeAsync` ejecuta `PrepareBitmapForOcr` (Mitchell hasta 2600 px, convolución 3×3, engrosamiento CPU) y activación WinRT COM **en el hilo UI STA**, para luego reanudar el polling y `Marshal.Release` en hilos MTA tras `await Task.Delay(5, ct).ConfigureAwait(false)`.
  - **Corrección:** Hacer `using var snapshot = bitmap.Copy();` y ejecutar toda la canalización dentro de `Task.Run(..., ct)` en un hilo MTA.

- [x] **`AI-05`** · **Alto** · *Bug/Implementación + Fiabilidad* — `src/LupasReader/Services/Translation/TranslationModelDiscovery.cs:90-128` (`TryValidateModelFolder`)
  - **Detalle:** No valida archivos externos requeridos `.onnx_data` (como los ~7.5 GB de `Nllb13BFiles`) ni que los archivos obligatorios tengan `Length > 0`. Descargas incompletas se marcan instaladas y rompen ONNX Runtime al cargar.
  - **Corrección:** Verificar cada entrada no opcional de `descriptor.Files` comprobando existencia y `FileInfo.Length > 0`.

### Medio

- [ ] **`AI-06`** · **Medio** · *Bug/Implementación* — `src/LupasReader/Services/Ocr/WindowsOcrService.cs:110, 266-269, 514, 593-597`
  - **Detalle:** El pase `retryAspect` usa escalado anisotrópico (`2.0 × 2.5`), pero `PrepareBitmapForOcr` solo devuelve `scaleX`, inflando coordenadas Y/Height un **+25%** en los `OcrTextRegion` resultantes.
  - **Corrección:** Devolver `out double scaleX, out double scaleY` y desescalar cada eje por separado.

- [ ] **`AI-07`** · **Medio** · *Dispose/Handles/Fugas + Rendimiento* — `src/LupasReader/Services/Ocr/WindowsOcrService.cs:166-197, 628-633`
  - **Detalle:** Al cancelar `ct`, nunca invoca `IAsyncInfo::Cancel()` (slot 9) dejando el motor OCR consumiendo CPU/RAM en segundo plano. `EnsureRoInitialized()` llama `RoInitialize` en cada pase sin guarda `[ThreadStatic]`, filtrando refcounts WinRT por hilo.
  - **Corrección:** Consultar `IAsyncInfo` y llamar `Cancel()` al detectar cancelación; usar `[ThreadStatic] private static bool t_roInitialized;`.

- [ ] **`AI-08`** · **Medio** · *Dispose/Handles/Fugas* — `OnnxOcrService.cs:148-150, 158-165`, `OnnxTranslationService.cs:572-579`
  - **Detalle:** `SessionOptions` (handle nativo `OrtSessionOptions*`) se crea sin `using` en ambos servicios. En `OnnxOcrService.cs:148-150`, si `LoadCharset` lanza excepción, el `InferenceSession` recién creado se fuga.
  - **Corrección:** Usar `using var opts = new SessionOptions { ... };` y disponer `session` en `catch` si falla `LoadCharset`.

- [ ] **`AI-09`** · **Medio** · *Dispose/Handles/Fugas* — `HybridOcrService.cs:81`, `IOcrService.cs:23`, `ReaderViewModel.cs:716, 4171-4187`
  - **Detalle:** `HybridOcrService.Dispose()` solo dispone `_onnx` e ignora `(_windows as IDisposable)?.Dispose()`. Además, cuando `ReaderViewModel` usa el fallback `OcrServiceFactory.Create()`, nunca dispone esa instancia propia.
  - **Corrección:** Disponer también `_windows` en `HybridOcrService.Dispose()` y rastrear propiedad `_ownsOcrService` en `ReaderViewModel`.

- [ ] **`AI-10`** · **Medio** · *Rendimiento* — `src/LupasReader/Services/Ocr/OnnxOcrService.cs:109-125, 387` (`RecognizeBox`)
  - **Detalle:** Llama `SKImage.FromBitmap(source)` en cada caja de texto (20–60 por página); al ser `source` mutable, Skia copia el bitmap completo de la página en cada iteración.
  - **Corrección:** Llamar `snapshot.SetImmutable()` o crear un único `using var sourceImage = SKImage.FromBitmap(bitmap)` fuera del bucle.

- [ ] **`AI-11`** · **Medio** · *Bug/Implementación* — `OcrModelDiscovery.cs:78-87, 111-118`, `OnnxOcrService.cs:197-220` (`GetDetRank`, `SelectRecModel`)
  - **Detalle:** `det-v5` (móvil, rango `4`) siempre gana a `det-server` (110 MB, rango `3`), volviendo inalcanzable al detector server. `SelectRecModel` prioriza `"en"` antes que `"latin"`/`"multi"`, eligiendo inglés puro para idiomas europeos como `fr`, `it`, `de`, `pt`, `ca`.
  - **Corrección:** Permitir selector/preferencia de detector y priorizar `"latin"` antes de `"en"` para lenguas latinas.

- [ ] **`AI-12`** · **Medio** · *Seguridad/Validación* — `OcrTextPostProcessor.cs:195, 297, 323-348`, `ComicPanelDetectorService.cs:121`, `WindowsOcrService.cs:401, 445, 479`, `OnnxOcrService.cs:264, 407`
  - **Detalle:** Múltiples accesos `unsafe` desreferencian `GetPixels().ToPointer()` sin comprobar `IntPtr.Zero`. El método público `ExtractMissedInkStrip` asume `Bgra8888` sin validar `cleanBubble.ColorType`. `WindowsOcrService.cs:445` castea `ByteCount` a `uint` antes de comprobar `<= 0`.
  - **Corrección:** Validar `ptr != null`, comprobar/convertir a `SKColorType.Bgra8888` y validar `ByteCount > 0` antes del cast.

- [ ] **`AI-13`** · **Medio** · *Bug/Implementación + Concurrencia* — `src/LupasReader/Services/Translation/OnnxTranslationService.cs:86-112` (`TranslateBridgeAsync`)
  - **Detalle:** `total = segments.Count * 2` asume el mismo número de segmentos en el salto 2 (`CompletedSegments` puede superar el 100%). Además `new Progress<T>` re-publica vía `SynchronizationContext`, pudiendo desordenar actualizaciones.
  - **Corrección:** Recalcular `total = hop1Segments.Count + hop2Segments.Count` y usar un adaptador síncrono `IProgress<TranslationProgress>`.

- [ ] **`AI-14`** · **Medio** · *Bug/Implementación* — `src/LupasReader/Services/Translation/OnnxTranslationService.cs:444, 660` (`SplitIntoSegments`, `EncodeInput`)
  - **Detalle:** Solo divide oraciones por puntuación ASCII seguida de espacio/EOF; párrafos largos en japonés/chino (`。`, `！`, `？`, `；`) nunca se parten y se truncan silenciosamente a `480` tokens.
  - **Corrección:** Reconocer puntuación final CJK sin requerir espacio posterior y añadir corte duro de respaldo (~320 chars).

- [ ] **`AI-15`** · **Medio** · *Rendimiento* — `src/LupasReader/Services/Translation/OnnxTranslationService.cs:312-327` (`TranslateSegment`)
  - **Detalle:** Clona todos los tensores `present.*.decoder.*` en nuevos `float[]` en cada paso (hasta 512), generando cientos de MB de churn/LOH por segmento en NLLB-200.
  - **Corrección:** Conservar el resultado del paso previo vivo hasta terminar el siguiente paso (reutilizando buffers) o usar `ArrayPool<float>`.

- [ ] **`AI-16`** · **Medio** · *Seguridad/Validación + Fiabilidad* — `src/LupasReader/Services/Translation/SentencePieceUnigramTokenizer.cs:44-48, 163-174, 193-228`
  - **Detalle:** `ReadVarint` no controla `shift >= 64`. `Load`, `ParseSentencePiece` y `SkipField` castean a `int len` sin comprobar límites ni negatividad (un `len < 0` en `SkipField` produce **bucle infinito**).
  - **Corrección:** Lanzar `InvalidDataException` si `shift >= 64` o si `ulong len` excede los bytes restantes.

### Bajo

- [ ] **`AI-17`** · **Bajo** · *Código muerto* — `src/LupasReader/Services/Ocr/IOcrService.cs:38-46` (`UnsupportedOcrService`)
  - **Detalle:** Clase sin ninguna referencia en `src/` ni `tests/`.
  - **Corrección:** Eliminarla.

- [ ] **`AI-18`** · **Bajo** · *Bug/Implementación* — `src/LupasReader/Services/Ocr/OcrModelCatalog.cs:111-129` (`IsInstalled`)
  - **Detalle:** `IsInstalled` no es recursivo, mientras `OcrModelDiscovery.DiscoverModels` sí busca en subcarpetas.
  - **Corrección:** Unificar la estrategia de búsqueda.

- [ ] **`AI-19`** · **Bajo** · *Rendimiento + Bug* — `src/LupasReader/Services/Translation/SentencePieceUnigramTokenizer.cs:81-82, 97-113` (`EncodeToPieces`)
  - **Detalle:** `normalized.Substring(i, len)` asigna un string por cada transición DP; el fallback de 1 `char` parte pares sustitutos UTF-16 (emojis/CJK suplementario).
  - **Corrección:** Usar `_scores.GetAlternateLookup<ReadOnlySpan<char>>()` y avanzar de 2 en 2 ante `char.IsHighSurrogate`.

- [ ] **`AI-20`** · **Bajo** · *Código muerto + Rendimiento* — `src/LupasReader/Services/Translation/TranslationModelCatalog.cs:48, 59` (`OpusMtFiles`, `OpusMtFp32Files`)
  - **Detalle:** Descarga `target.spm` (~800 KB por par) como obligatorio, pero nunca se lee (la decodificación usa `vocab.json`).
  - **Corrección:** Marcar como `Optional: true` o eliminarlo del catálogo.

- [ ] **`AI-21`** · **Bajo** · *Logging + Try-Catch* — `WindowsOcrService.cs:91`, `OcrModelDiscovery.cs:65-67`, `OnnxTranslationService.cs:640`
  - **Detalle:** Capturas vacías que ocultan errores de E/S o subcarpetas inaccesibles (en `OcrModelDiscovery`, una subcarpeta ilegible salta todo `ocr/`; en `LoadSubwordEncoder`, captura hasta `FileNotFoundException`).
  - **Corrección:** Usar `EnumerationOptions { IgnoreInaccessible = true }`, acotar excepciones capturadas y añadir logging.

---

## 5. Servicios: Libros (EPUB/FB2/MD/TXT), Tipografía, StarDict y Audio/TTS (`EPUB`)

### Crítico

- [x] **`EPUB-01`** · **Crítico** · *Concurrencia + Dispose (Use-After-Free nativo `OfflineTts`)* — `src/LupasReader/Services/Epub/SherpaTtsService.cs:84-174, 230-245, 326-360, 467-524, 556-561`
  - **Detalle:** (1) Al cancelar `ct` en `RunSpeakPipeline`, `WaitToReadAsync(ct)` lanza y salta `producer.Wait()` (l. 336), soltando `_pipelineGate` mientras el `producer` sigue dentro de C++ `tts.Generate(...)`; un cambio de voz inmediato descarga y libera el puntero nativo `SherpaOnnxOfflineTts*` bajo el hilo en ejecución. (2) `Dispose()` libera `OfflineTts` y `_pipelineGate` sin esperar a `producer` ni a `SynthesizeParagraphsToWav`. (3) `Speak` y `SynthesizeParagraphsToWav` compiten en `EnsureModelLoaded`.
  - **Corrección:** Proteger `UnloadModelLocked()` con ambos locks (o leasing con refcount sobre `OfflineTts`), esperar siempre al `producer` en `finally` antes de soltar `_pipelineGate`, y no disponer `_pipelineGate` con tareas activas.

- [x] **`EPUB-02`** · **Crítico** · *Concurrencia/Fiabilidad (Deadlock FFmpeg)* — `src/LupasReader/Services/Epub/AudioExportService.cs:695-719` (`RunFfmpeg`)
  - **Detalle:** Redirige tanto `StandardOutput` como `StandardError` (l. 703–704), pero solo lee `StandardError.ReadToEnd()` sin drenar `StandardOutput`. Si FFmpeg supera el buffer (~4 KB), el proceso queda colgado indefinidamente. Además falta `ct.ThrowIfCancellationRequested()` antes de `Process.Start`.
  - **Corrección:** Poner `RedirectStandardOutput = false` (o leer stdout en paralelo) y comprobar `ct` antes de lanzar `ffmpeg`.

- [x] **`EPUB-03`** · **Crítico** · *Concurrencia/Thread UI (Deadlock STA COM + lock)* — `src/LupasReader/Services/Epub/TtsService.cs:291-300, 784-815, 879-919` (`WindowsTtsService`)
  - **Detalle:** `SAPI.SpVoice` se crea en el hilo STA de UI (desde DI). `WaitForCompletionLoop` (MTA) llama `_voice.WaitUntilDone(40)` y `_voice.Status` **reteniendo `lock (_sync)`**. Si la UI entra simultáneamente a `Stop()`/`Pause()`/`Speak()`/`Dispose()`, se bloquea en `_sync` sin bombear mensajes COM → deadlock clásico STA-lock.
  - **Corrección:** Aislar `SAPI.SpVoice` en un hilo dedicado con cola de comandos (o crearlo en MTA) y no retener `_sync` durante `WaitUntilDone(...)`.

### Alto

- [x] **`EPUB-04`** · **Alto** · *Seguridad/Validación (Path Traversal / SMB SSRF)* — `src/LupasReader/Services/Epub/MarkdownBookParser.cs:616-631` (`ResolveLocalImage`)
  - **Detalle:** Acepta rutas absolutas (`C:\...`), `../../...` y UNC (`\\atacante\share\img.png`) pasando directo a `File.ReadAllBytes(...)`, sin filtro de extensión ni tope de tamaño (exposición de NTLM en Windows y lectura arbitraria de archivos locales).
  - **Corrección:** Rechazar rutas absolutas/UNC, canonicalizar y verificar que empiecen por `baseDirWithSep`, validar extensión de imagen y limitar tamaño máximo (p. ej. 50 MB).

- [x] **`EPUB-05`** · **Alto** · *Bug/Implementación (Corrupción de texto)* — `src/LupasReader/Services/Epub/EpubHtmlParser.cs:64-84, 522-536, 1120-1123` (`SanitizeHtmlToXml`)
  - **Detalle:** El mapa `HtmlNamedEntities` (18 entradas) omite las entidades XML base (`amp`, `lt`, `gt`, `quot`, `apos`) y todos los acentos latinos (`&aacute;`, `&ntilde;`, `&iquest;`, etc.): cualquier capítulo que entre en sanitización convierte esas entidades en espacios (`Espa&ntilde;a` → `Espa a`). Además `VoidTagRegex` omite `col`, `wbr`, `input`, `source`, degradando tablas HTML a texto plano.
  - **Corrección:** Preservar las 5 entidades XML, decodificar el resto vía `WebUtility.HtmlDecode` y emitir `&#x...;`; ampliar `VoidTagRegex` con los void tags de HTML5.

- [x] **`EPUB-06`** · **Alto** · *Bug/Implementación (Crash sin FFmpeg)* — `src/LupasReader/Services/Epub/AudioExportService.cs:231-233, 371-391` (`ExportInternal`)
  - **Detalle:** Al exportar un libro de 1 solo capítulo como WAV fusionado sin FFmpeg, la validación de línea 232 pasa (`ChapterIndices.Count == 1`), pero la línea 390 invoca `MergeToWav(ffmpegPath!, ...)` con `ffmpegPath == null`.
  - **Corrección:** Usar `FinalizeWav(...)` cuando `format == Wav && mergedChapters.Count == 1`, o exigir FFmpeg en esa rama.

- [x] **`EPUB-07`** · **Alto** · *Seguridad/Validación + Fiabilidad (DTD DoS / Zip-bomb)* — `EpubBook.cs:646-669`, `Fb2Parser.cs:142-157`, `StarDictService.cs:196-243, 260-265, 301, 355`
  - **Detalle:** `EpubBook.ReadXml` usa `XDocument.Load` sin `DtdProcessing.Ignore` (riesgo Billion Laughs y fallo silencioso de TOC en archivos con `<!DOCTYPE>`). Los tres servicios descomprimen entradas ZIP/GZip sin límite de tamaño (`CopyTo`) y castean `entry.Length` a `int`; `StarDictDictionary` confía en `WordCount` y `entry.Size` para reservar memoria (riesgo OOM).
  - **Corrección:** Usar `XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, MaxCharactersFromEntities = 1024 }` en `EpubBook.ReadXml` y añadir copia acotada con límites máximos en los tres servicios.

- [x] **`EPUB-08`** · **Alto** · *Dispose/Handles/Fugas + Bug* — `src/LupasReader/Services/Epub/EpubCoverRenderer.cs:78, 161-162` (`RenderFirstPageCover`)
  - **Detalle:** Línea 78 crea `SKImage.FromBitmap(imgBmp)` inline sin disponerlo (fuga nativa por portada generada). Línea 161 llama `Encode(...).ToArray()` sin comprobar `null`.
  - **Corrección:** Usar `using var img = SKImage.FromBitmap(imgBmp);` y retornar `data?.ToArray()`.

- [x] **`EPUB-09`** · **Alto** · *Concurrencia + Fiabilidad + Seguridad* — `src/LupasReader/Services/Epub/PiperVoiceDiscovery.cs:125-197, 265-315, 338-377`
  - **Detalle:** `EnsureSherpaReady` modifica `.onnx` in-place sin lock (corrupción si se ejecuta concurrentemente y crash `UnauthorizedAccessException` en carpetas de solo lectura como `Program Files`). `NeedsTokensRegeneration` devuelve `false` para `tokens.txt` de 0 bytes. `HasPiperCommentMetadata` usa un único `fs.Read` y retorna `false` ante E/S fallida (provocando anexados duplicados).
  - **Corrección:** Serializar por ruta, escribir `tokens.txt` vía `.tmp` + `File.Move`, tratar `tokens.txt` vacío como inválido, preparar copias en `%AppData%` si el directorio es read-only y fallar en cerrado ante errores de lectura.

- [x] **`EPUB-10`** · **Alto** · *Dispose/Handles/Fugas + Fiabilidad* — `src/LupasReader/Services/Epub/TtsService.cs:591-705` (`SynthesizeParagraphsToWavFile`)
  - **Detalle:** Si `exportVoice.Speak` lanza, se omite `fileStream.Close()` y `AudioOutputStream` nunca se limpia a `null`. Además `Speak` es síncrono (no cancelable en párrafos largos) y carece del fallback por `DisplayName`.
  - **Corrección:** Limpiar `AudioOutputStream = null` y cerrar `fileStream` en `finally`; usar `SvsFlagsAsync` + polling con `ct`; reutilizar la resolución de voz.

- [x] **`EPUB-11`** · **Alto** · *Bug/Implementación* — `TtsService.cs:143-150`, `OpenAlAudioPlayer.cs:29-44`
  - **Detalle:** `CompositeTtsService.GetAudioOutputs()` solo devuelve IDs de Registro SAPI en Windows: al elegir voz Piper/Sherpa, `OpenAlAudioPlayer` recibe esa ruta de registro y falla silenciosamente al dispositivo por defecto. Además `OpenAlAudioPlayer.GetOutputDevices()` lee un `string` simple cortando en el primer `\0` (devuelve máximo 1 dispositivo).
  - **Corrección:** Enumerar `ALC_ALL_DEVICES_SPECIFIER` (0x1013) recorriendo el buffer UTF-8 terminado en `\0\0` y resolver dispositivos según el motor activo o por nombre amigable.

- [x] **`EPUB-12`** · **Alto** · *Seguridad/Validación + Fiabilidad* — `src/LupasReader/Services/Epub/AudioExportService.cs:59-60, 155-204` (`DownloadWindowsFfmpegAsync`)
  - **Detalle:** Descarga y ejecuta `ffmpeg.exe` desde una URL mutable (`gyan.dev`) sin verificación SHA-256 ni Authenticode, y extrae directamente sobre `targetExe` (binario truncado si falla/cancela).
  - **Corrección:** Fijar versión + verificar SHA-256/firma y extraer a `.tmp` antes de `File.Move(..., overwrite: true)`.

- [x] **`EPUB-13`** · **Alto** · *Bug/Implementación* — `src/LupasReader/Services/Epub/MarkdownBookParser.cs:460` (`ConsumeHtmlBlock`)
  - **Detalle:** Pasa `"md://html"` como `chapterHref` a `EpubHtmlParser.Parse`, haciendo que `ResolveRelativePath` convierta `<img src="images/fig1.png">` en `"md:/images/fig1.png"` (inexistente en disco).
  - **Corrección:** Pasar `""` en lugar de `"md://html"`.

### Medio

- [x] **`EPUB-14`** · **Medio** · *Bug/Implementación* — `src/LupasReader/Services/Epub/EpubHtmlParser.cs:348-360` (`TrySplitParagraphToFit`)
  - **Detalle:** Al dividir un párrafo entre páginas omite copiar `AnchorIds = block.AnchorIds` en `head`, rompiendo saltos TOC y notas al pie.
  - **Corrección:** Incluir `AnchorIds = block.AnchorIds`.

- [x] **`EPUB-15`** · **Medio** · *Bug/Implementación + Fiabilidad* — `EpubBook.cs:162, 434`, `EpubHtmlParser.cs:909, 915`
  - **Detalle:** Doble `Uri.UnescapeDataString` (corrompe rutas con `%2520`) y falta de captura de `UriFormatException` ante `%` literales en hrefs malformados.
  - **Corrección:** Eliminar el unescape redundante en `EpubBook.cs:162` y usar un helper `SafeUnescapeDataString`.

- [x] **`EPUB-16`** · **Medio** · *Bug/Implementación* — `src/LupasReader/Services/Epub/EpubCssParser.cs:555-599, 703-715, 726`
  - **Detalle:** `RgbRegex` ignora el 4º canal alfa (`rgba(0,0,0,0)` se vuelve negro opaco `#000000`); `TryParseBorderShorthand` rompe `rgb(200, 200, 200)` al hacer split por espacios; `TryParseBoxLengths` rechaza toda la declaración si incluye `auto`.
  - **Corrección:** Parsear alfa opcional (ignorar transparentes), tokenizar respetando paréntesis y aceptar `auto` como `0` en `TryParseBoxLengths`.

- [x] **`EPUB-17`** · **Medio** · *Bug/Implementación* — `src/LupasReader/Services/Epub/EpubCssParser.cs:209-243` (`StripAtRules`)
  - **Detalle:** Cualquier `@` dentro de strings/URLs (`content: "a@b.com"`) borra CSS hasta el siguiente `;`/`{}`; además descarta bloques `@media screen` / `@media all`.
  - **Corrección:** Rastrear comillas y desenvolver bloques `@media screen`/`all`.

- [x] **`EPUB-18`** · **Medio** · *Dispose + Bug + Fiabilidad* — `src/LupasReader/Services/Epub/OpenAlAudioPlayer.cs:83, 124-130, 178-192, 209, 263, 282-292`
  - **Detalle:** No verifica `_source == 0` ni `buf == 0`/`GetError()`; `Resume()` no reclama buffers procesados (reproduce audio ya oído); `stackalloc uint[queued]` sin cota; `CloseDeviceLocked` salta `CloseDevice` si `DestroyContext` lanza; sin finalizer.
  - **Corrección:** Verificar handles/errores, reclamar buffers en `Resume()`, usar `ArrayPool<uint>` si `> 64`, aislar `DestroyContext`/`CloseDevice` y añadir finalizer.

- [x] **`EPUB-19`** · **Medio** · *Bug + Rendimiento* — `src/LupasReader/Services/Epub/StarDictService.cs:140-149, 260-265, 277-299`
  - **Detalle:** `FormatEntryBytes` no separa campos en `sametypesequence` multicampo (deja `\0` y HTML crudo); el fallback diacrítico hace escaneo O(N) con `FormD`/`FormC` por cada palabra ausente; `ReadDefinition` usa un único `fs.Read`.
  - **Corrección:** Parsear campos por `sametypesequence`, indexar claves sin diacríticos y leer en bucle hasta `entry.Size`.

- [x] **`EPUB-20`** · **Medio** · *Bug + Fiabilidad* — `src/LupasReader/Services/Epub/EpubFontService.cs:51-64` (`LoadFonts`)
  - **Detalle:** Calcula `folderUri` una sola vez para la raíz pero enumera subdirectorios (las fuentes en subcarpetas no resuelven); `Directory.EnumerateFiles` carece de `try/catch` ante `UnauthorizedAccessException`.
  - **Corrección:** Calcular `Uri` desde `Path.GetDirectoryName(file)!` y usar `EnumerationOptions { IgnoreInaccessible = true, RecurseSubdirectories = true }`.

- [x] **`EPUB-21`** · **Medio** · *Bug/Implementación* — `src/LupasReader/Services/Epub/EpubHtmlParser.cs:664, 747-783` (`ParseHtmlTableRows`)
  - **Detalle:** Llama `CollectInlines(cellEl)` sin `stylesheet`, `ancestors` ni `chapterHref` (pierde estilos y enlaces en tablas) y `Descendants("tr")` aplana tablas anidadas.
  - **Corrección:** Pasar contexto completo y seleccionar solo `tr` directos de `table/thead/tbody/tfoot`.

- [x] **`EPUB-22`** · **Medio** · *Concurrencia + Bug + Fiabilidad* — `src/LupasReader/Services/Epub/AudioExportService.cs:108-145, 340-430, 552-571, 688-693`
  - **Detalle:** Carrera al extraer FFmpeg embebido (`FileShare.None` sin lock); `GetWavDurationMs` corta con chunks de 0 bytes (`nextChunkPos == fs.Position`); deja archivos parciales tras error/cancelación; `AppendMetadata` concatena `Arguments` sin `ArgumentList` ni limpiar `\r\n`.
  - **Corrección:** Extraer FFmpeg a `.tmp` + rename bajo lock; comparar `nextChunkPos < chunkDataStart`; escribir salida a `.part`; usar `ProcessStartInfo.ArgumentList`.

- [x] **`EPUB-23`** · **Medio** · *Bug/Implementación* — `src/LupasReader/Services/Epub/MarkdownBookParser.cs:48-75, 448-456, 511-535, 580-601, 654`
  - **Detalle:** Descarta URLs de `[texto](url)` y `<a href>` (`LinkHref` siempre `null`); imágenes inline se renderizan como `!` + subrayado; `_..._` pone cursiva dentro de `snake_case`; un tag HTML sin cerrar traga todo el resto del documento; intro pre-H1 duplica título de Capítulo 1.
  - **Corrección:** Conservar `LinkHref`, exigir límites de palabra para `_`, detener `ConsumeHtmlBlock` en línea en blanco y usar `fallbackTitle` en intro pre-H1.

- [x] **`EPUB-24`** · **Medio** · *Bug/Implementación* — `Fb2Parser.cs:127-138, 287-391, 420-446`, `EpubBook.cs:79-103, 389-417`
  - **Detalle:** `Fb2Parser` ignora `<lang>` (siempre silabea en inglés), `id`/`AnchorIds`, `<a l:href>`, `<table>` y metadatos de `<poem>`; `CreatePrebuilt` no acepta `language` y `ResolveInternalLink` devuelve `""` en libros prebuilt.
  - **Corrección:** Añadir `language` a `CreatePrebuilt`, parsear los atributos/elementos faltantes y soportar resolución de anclas por bloques en prebuilt.

- [x] **`EPUB-25`** · **Medio** · *Bug/Implementación + Fiabilidad* — `src/LupasReader/Services/Epub/TextBookParser.cs:14-15` (`Open`)
  - **Detalle:** Fuerza UTF-8 sin fallback ANSI/Latin-1, reemplazando acentos/eñes de `.txt` en Windows-1252 por `U+FFFD`.
  - **Corrección:** Probar UTF-8 estricto (`throwOnInvalidBytes: true`) tras BOM y caer a Windows-1252 / Latin-1 ante `DecoderFallbackException`.

- [x] **`EPUB-26`** · **Medio** · *Bug/Implementación* — `src/LupasReader/Services/Epub/PiperVoiceCatalog.cs:63-82` (`IsInstalled`)
  - **Detalle:** Solo busca ruta canónica anidada mientras `PiperVoiceDiscovery.DiscoverVoices` es recursivo (voces colocadas manualmente figuran como no instaladas).
  - **Corrección:** Comprobar también de forma recursiva o delegar en `DiscoverVoices()`.

- [x] **`EPUB-27`** · **Medio** · *Concurrencia + Bug* — `TtsService.cs:89, 128, 451`, `SherpaTtsService.cs:27, 36, 593-611`, `EpubBook.cs:40`
  - **Detalle:** Campos compartidos (`_active`, `_speakGeneration`, `LastError`, `_disposed`) no volátiles ni bloqueados; `WriteWavHeader` castea `long` a `(int)` (overflow en 2 GB); `WindowsTtsService.Speak` omite `StripInvalidXmlChars`; `CompositeTtsService.SupportsPitch` comprueba `_system is not null` en vez de `IsSupported`.
  - **Corrección:** Marcar `volatile`, escribir `uint` con guarda en `WriteWavHeader`, sanitizar XML de control en `Speak` y comprobar `IsSupported`.

- [x] **`EPUB-28`** · **Medio** · *Rendimiento* — `EpubBook.cs:255, 582-624` (`DetectComicLike`), `EpubHtmlParser.cs:195-261` (`PaginateBlocks`)
  - **Detalle:** `DetectComicLike` descomprime y analiza todos los capítulos del EPUB al abrir (incluso para una sola miniatura); `PaginateBlocks` recrea un `Queue` copiando todo el resto en cada split (5 puntos, O(N²)).
  - **Corrección:** Salir temprano en `DetectComicLike` al superar umbral de texto (y permitir modo lazy para portadas); sustituir `Queue` por `Stack` o `LinkedList`.

### Bajo

- [ ] **`EPUB-29`** · **Bajo** · *Logging + Try-Catch* — Todos los 16 archivos de `src/LupasReader/Services/Epub/`
  - **Detalle:** Ninguno utiliza `LogService`; hay decenas de `catch { }` silenciosos (incluyendo `SherpaTtsService.cs:317`, que traga errores de síntesis sin siquiera rellenar `LastError`).
  - **Corrección:** Pasar `LogService?` opcional y registrar excepciones no canceladas (además de rellenar `LastError` en `SherpaTtsService`).

- [ ] **`EPUB-30`** · **Bajo** · *Código muerto + Dependencia invertida* — `EpubHtmlParser.cs:1061`, `StarDictService.cs:31, 56, 535`, `Fb2Parser.cs:287-291`, `TextBookParser.cs:84`, `SherpaTtsService.cs:227`, `AudioExportService.cs:457`, `PiperVoiceDiscovery.cs:37`
  - **Detalle:** `SplitInlinesAtCharIndex` sin uso en producción; campo `_ifoPath` sin leer; parámetros `subToc`/`chapterIndex` sin usar; ternario redundante en `TextBookParser`; `_player.Stop()` duplicado; `AudioExportService` depende de `ViewModels.EpubReaderViewModel.ExtractPlainText`; `Directory.CreateDirectory` sin `try/catch` en `GetPreferred*Folder()`.
  - **Corrección:** Eliminar miembros muertos, mover `ExtractPlainText` a `EpubHtmlParser` y proteger `Directory.CreateDirectory`.

- [ ] **`EPUB-31`** · **Bajo** · *Bug/Implementación* — `src/LupasReader/Services/Epub/EpubHyphenator.cs:17-21, 286-292`
  - **Detalle:** Trata `"rr"` y `"ll"` como inseparables en todos los idiomas romances (incorrecto en `it`/`fr`/`pt`), `'y'` siempre como vocal (rompe español `proyecto`) y omite `'œ'`/`'æ'`.
  - **Corrección:** Delimitar dígrafos por idioma, tratar `'y'` intervocálica como consonante e incluir ligaduras francesas.

---

## 6. Presentación: Shell, Pestañas, Ajustes y Diálogos (`SHELL`)

### Crítico

- [x] **`SHELL-01`** · **Crítico** · *Bug/Implementación* — `ExportDialog.axaml:20-21, 86-94`, `MainWindow.axaml.cs:843-848`, `ExportDialogViewModel.cs:294-303`
  - **Detalle:** `ExportDialogViewModel.CancelOrClose()` soporta cancelación, pero en `ExportDialog.axaml` el botón `✕` se deshabilita con `IsExporting`, no hay botón Cancelar en el pie y `Escape` se ignora mientras `IsExporting` es `true`. Una vez iniciada la exportación, no se puede cancelar.
  - **Corrección:** Añadir botón Cancelar/Cerrar en el pie ligado a `CancelOrCloseCommand` y permitir `Escape` para cancelar durante `IsExporting`.

- [x] **`SHELL-02`** · **Crítico** · *Bug/Implementación* — `src/LupasReader/Views/MainWindow.axaml.cs:224-227, 704-756, 960-1259` (`OnKeyDown`)
  - **Detalle:** Atajos globales (`Ctrl+W`, `OpenFile`, `NewTab`, `NextComic`, etc.) se ejecutan **antes** de comprobar `IsLoading`, modales o foco en `TextBox` (`Ctrl+W` en `IsContinueDialogOpen` dispone `_pendingContinueReader` causando llamada sobre VM disposed). `IsImportLibraryDialogOpen` carece de guarda de teclado y foco inicial. `SettingsVm.IsOpen` y `HelpVm.IsOpen` no bloquean las teclas del lector detrás del modal (l. 1031–1259).
  - **Corrección:** Reordenar `OnKeyDown` en orden estricto: captura de atajo → `IsLoading` → modales bloqueantes (incluyendo `IsImportLibraryDialogOpen`, `SettingsVm`, `HelpVm`) → guarda `TextBox` → atajos globales/vista; limpiar `_pendingContinue*` al cerrar pestaña.

- [x] **`SHELL-03`** · **Crítico** · *Bug/Implementación (Pérdida de datos)* — `src/LupasReader/ViewModels/BatchExportViewModel.cs:438-445, 472-476` (`RunConversionAsync`)
  - **Detalle:** (1) `if (!samePath && File.Exists(destPath) && !overwriteExisting)` ignora "Omitir existentes" cuando el destino coincide con el origen. (2) Ejecuta `File.Delete(item.SourcePath)` **antes** de `File.Move(tempPath, destPath, true)`: si `File.Move` falla, el archivo original se pierde permanentemente.
  - **Corrección:** Respetar `!overwriteExisting` también cuando `samePath`; reemplazar directamente con `File.Move(tempPath, destPath, overwrite: true)` (o `File.Replace` con backup).

### Alto

- [x] **`SHELL-04`** · **Alto** · *Dispose/Handles/Fugas* — `src/LupasReader/ViewModels/TabViewModel.cs:35-48, 150-158`
  - **Detalle:** Suscribe una lambda anónima al singleton `_loc.PropertyChanged` sin desuscribir en `Dispose()` (y no anula `Explorer`), reteniendo cada pestaña cerrada durante toda la vida del proceso.
  - **Corrección:** Usar método con nombre, desuscribir en `Dispose()` y poner `Explorer = null;`.

- [x] **`SHELL-05`** · **Alto** · *Dispose/Handles/Fugas* — `src/LupasReader/Views/ComicEffectsPanel.axaml.cs:13-24`
  - **Detalle:** `DataContextChanged` añade `vm.PropertyChanged` anónimo sin desuscribir el VM anterior; al alternar pestañas en el `ReaderView` compartido se multiplican los handlers y quedan enraizados todos los `ComicEffectsViewModel`.
  - **Corrección:** Guardar `_attachedVm`, desuscribir al cambiar `DataContext` y en `DetachedFromVisualTree`.

- [x] **`SHELL-06`** · **Alto** · *Try-Catch/Error Handling* — `src/LupasReader/Views/MainWindow.axaml.cs:666-682` (`OnDrop`)
  - **Detalle:** `async void OnDrop` carece de `try/catch`; cualquier fallo al leer archivos soltados o abrir cómic derrumba el proceso.
  - **Corrección:** Envolver todo el cuerpo en `try/catch` con `_vm.Log.Error(...)` y alerta al usuario.

- [x] **`SHELL-07`** · **Alto** · *Bug/Implementación* — `src/LupasReader/Views/MainWindow.axaml.cs:747-756, 972-976`
  - **Detalle:** `TabViewModel.IsAnyReaderMode` incluye `IsExplorerMode`, haciendo `IsAnyReaderActive == true` en Explorador: por ello `CardScaleUp`/`CardScaleDown` (l. 747) es **inalcanzable** en Explorador y `F1` (l. 975) abre la pestaña 0 (Navegación) en vez de la 4 (Biblioteca/Explorador).
  - **Corrección:** Comprobar `!_vm.IsReaderActive && !_vm.IsEpubActive` (o introducir `IsDocumentReaderActive`).

- [x] **`SHELL-08`** · **Alto** · *Bug/Implementación* — `src/LupasReader/ViewModels/TabViewModel.cs:80-108` (`SetReader`, `SetEpubReader`)
  - **Detalle:** Disponen el `Reader`/`EpubReader` anterior sin llamar antes a `SaveProgressNow()` (y `Dispose()` cancela `_saveDebounceCts`), perdiendo el progreso pendiente al pasar al cómic/libro adyacente.
  - **Corrección:** Llamar `Reader?.SaveProgressNow();` y `EpubReader?.SaveProgressNow();` antes de `Dispose()`.

- [x] **`SHELL-09`** · **Alto** · *Try-Catch/Error Handling* — `AudioExportDialogViewModel.cs:433-453`, `AudioExportWindow.axaml.cs:29-36`
  - **Detalle:** `StartExportAsync` no envuelve `AudioExportService.ExportAsync` en `try/catch/finally` (y `Directory.CreateDirectory` en `AudioExportService.cs:234` está fuera de su `try`). Si lanza, `IsExporting` queda `true` para siempre y `OnWindowClosing` bloquea el cierre de la ventana modal.
  - **Corrección:** Envolver en `try/catch/finally` restableciendo `IsExporting = false`, disponiendo `_cts` y mostrando `HasError`.

- [x] **`SHELL-10`** · **Alto** · *Try-Catch/Error Handling + Validación* — `src/LupasReader/ViewModels/BatchExportViewModel.cs:344, 365, 426-447, 512-519`
  - **Detalle:** `Directory.CreateDirectory(destDir)` y `Path.GetFullPath(destPath)` están fuera del `try/catch` por ítem; `FileSuffix` no valida caracteres inválidos de archivo; el `catch` externo solo captura `OperationCanceledException` en un `_ = RunConversionAsync()` sin observar.
  - **Corrección:** Validar `FileSuffix`, mover creación/resolución dentro del `try` por ítem y añadir `catch (Exception ex)` externo con log y estado de error.

- [x] **`SHELL-11`** · **Alto** · *Concurrencia/Thread UI* — `src/LupasReader/ViewModels/BatchExportViewModel.cs:238-241, 294-298, 429, 450, 474-481`
  - **Detalle:** Ejecuta `ComicSourceFactory.Open`, `Directory.CreateDirectory`, `File.Move` (copia completa entre volúmenes) y enumeración recursiva de carpetas síncronamente en el hilo UI, congelando la lectura aunque `BatchProgressPanel` sea no modal.
  - **Corrección:** Descargar estas operaciones a `Task.Run(..., ct)`.

- [x] **`SHELL-12`** · **Alto** · *Concurrencia/Thread UI* — `src/LupasReader/ViewModels/SettingsViewModel.cs:496-507, 1167-1172, 1252-1415`
  - **Detalle:** Abrir Ajustes o la pestaña Plugins ejecuta síncronamente en UI lecturas de Registro, enumeración de fuentes, `FfmpegHelper.FindFfmpegPath()`, parseo `.ifo` de StarDict, descubrimiento de voces Piper, modelos OCR y modelos de traducción.
  - **Corrección:** Ejecutar el descubrimiento en `Task.Run` y actualizar propiedades/colecciones en `Dispatcher.UIThread`.

- [x] **`SHELL-13`** · **Alto** · *Concurrencia + Dispose* — `src/LupasReader/ViewModels/TranslationWindowViewModel.cs:37-41, 135, 168-225`
  - **Detalle:** Una cancelación previa al lanzar nueva traducción deja que la tarea vieja sobrescriba `StatusText`, `ProgressValue` y ponga `IsTranslating = false` mientras la nueva sigue corriendo. `_cts` no se dispone en `finally` y la clase no implementa `IDisposable`.
  - **Corrección:** Comprobar `ReferenceEquals(_cts, localCts)` en callbacks/`catch`/`finally`, disponer `localCts` en `finally` e implementar `IDisposable`.

- [x] **`SHELL-14`** · **Alto** · *Dispose/Handles/Fugas + Rendimiento* — `MainWindowViewModel.cs:71, 1421-1431`, `MainWindow.axaml.cs:114-128`, `App.axaml.cs:60-65`
  - **Detalle:** `SaveAllOnShutdown()` se ejecuta 2 veces en cierre normal (`MainWindow.Closing` y `App.ShutdownRequested`) duplicando escrituras SQLite. `_toastCts`, `BatchExportVm._cts`, `ExportVm._cts` y los CTS de descarga de `SettingsVm` no se cancelan/disponen al salir.
  - **Corrección:** Añadir guarda idempotente `_shutdownSaved` y cancelar/disponer todos los CTS activos en el cierre.

- [x] **`SHELL-15`** · **Alto** · *Concurrencia + Compatibilidad SO* — `AudioExportDialogViewModel.cs:87, 338-365`, `AudioExportWindow.axaml:115-118`, `AudioExportWindow.axaml.cs:29-36`
  - **Detalle:** `DownloadFfmpegAsync` usa un `cts` local no cancelable por `CancelOrClose` ni bloqueado en `OnWindowClosing`. El botón de descarga de FFmpeg (Windows `ffmpeg.exe`) se muestra también en Linux/macOS.
  - **Corrección:** Guardar `_ffmpegDownloadCts` cancelable y ocultar el botón cuando `!OperatingSystem.IsWindows()`.

### Medio

- [x] **`SHELL-16`** · **Medio** · *Código muerto* — `src/LupasReader/ViewModels/SettingsViewModel.cs:97, 125, 129-135, 222-223, 236, 261-262, 290, 450-472, 585-635, 642-644`
  - **Detalle:** Restos de la antigua pestaña "Cómic actual" migrada a `ComicEffectsPanel`: `HasActiveComic`, `IsComicTabSelected`, `Comic*`, `ApplyComicSetting`, `ResetComicImage`, dependencia `_libraryRepo`, casos en `ResetSlider`, `HasOcrModels` y eventos `ThumbLayoutChanged`/`ReaderSettingsChanged` sin suscriptores.
  - **Corrección:** Eliminar todos estos miembros y la dependencia `_libraryRepo`.

- [x] **`SHELL-17`** · **Medio** · *Usabilidad/Fiabilidad* — `src/LupasReader/Views/MainWindow.axaml:215-225, 333-413`
  - **Detalle:** `BatchProgressPanel` usa `ZIndex="55"`, flotando por encima de `HelpDialog`, alertas, `IsLoading` y el filtro nocturno (`ZIndex="0"`).
  - **Corrección:** Quitar `ZIndex="55"` o establecer jerarquía explícita de capas.

- [x] **`SHELL-18`** · **Medio** · *Try-Catch/Error Handling* — `src/LupasReader/ViewModels/SettingsViewModel.cs:1175-1220` (`CompactDatabaseAsync`, `ClearThumbnailCacheAsync`)
  - **Detalle:** Usan `try { ... } finally { IsDatabaseBusy = false; }` sin `catch`: fallos de `VACUUM` o borrado de caché no se loguean ni se muestran en `DatabaseStatusMessage`.
  - **Corrección:** Añadir `catch (Exception ex)` con `_logService.Error(...)` y feedback en `DatabaseStatusMessage`.

- [x] **`SHELL-19`** · **Medio** · *Logging faltante* — `SettingsViewModel.cs:1445-1676`, `ExportDialogViewModel.cs:282-286`, `BatchExportViewModel.cs:496-503`, `TranslationWindowViewModel.cs:217-220`
  - **Detalle:** Capturan excepciones de descargas/exportación/traducción sin registrarlas en `LogService`.
  - **Corrección:** Invocar `_logService.Error(...)` en todos los `catch` (inyectando `LogService` donde falte).

- [x] **`SHELL-20`** · **Medio** · *Dispose + Fiabilidad* — `src/LupasReader/ViewModels/SettingsViewModel.cs:1439, 1474, 1527-1552`
  - **Detalle:** `DownloadSelectedVoicesAsync` nunca dispone ni anula `_voicesDownloadCts` en `finally`. `DownloadFfmpegAsync` y `DownloadDictionariesCoreAsync` pasan `CancellationToken.None` sin permitir cancelación.
  - **Corrección:** Disponer/anular `_voicesDownloadCts` en `finally` y añadir cancelación a FFmpeg/diccionarios.

- [x] **`SHELL-21`** · **Medio** · *Bug/Implementación* — `MainWindowViewModel.cs:212-216, 1037-1044`, `SettingsViewModel.cs:685, 700, 707, 734, 830, 839, 848`
  - **Detalle:** Cambios de tema, fondo, filtro nocturno, modo manga, tamaño de miniatura y lupa solo se propagan a la pestaña activa, dejando desactualizadas otras pestañas de cómic abiertas.
  - **Corrección:** Difundir cambios globales a todas las `Tabs` con `Reader != null` (o refrescar en `RefreshActiveTabView`).

- [x] **`SHELL-22`** · **Medio** · *Bug/Implementación* — `src/LupasReader/ViewModels/MainWindowViewModel.cs:1081-1094` (`ReturnActiveTabToLibrary`)
  - **Detalle:** No notifica `WindowTitle` (deja el título del cómic anterior) ni desuscribe `_observedEpubVm` al volver desde un libro.
  - **Corrección:** Invocar `RefreshActiveTabView()`.

- [x] **`SHELL-23`** · **Medio** · *Concurrencia/Thread UI* — `src/LupasReader/ViewModels/MainWindowViewModel.cs:252-279, 642, 817-825, 894-903, 995, 1418`
  - **Detalle:** `OpenEpubInTab` ejecuta `GetOrRenderCoverBytes()` y 3 escrituras SQLite en UI; `InitializeSessionAsync` ejecuta `File.Exists`/`Directory.Exists` síncrono (lento en rutas UNC offline); `FindSiblingComic` enumera disco en UI; `MoveTab` ejecuta `PersistSession()` en cada píxel de arrastre.
  - **Corrección:** Mover E/S a `Task.Run` y persistir orden de pestañas al soltar el arrastre (o con debounce).

- [x] **`SHELL-24`** · **Medio** · *Try-Catch/Error Handling* — `MainWindowViewModel.cs:186, 196, 367, 400, 407, 854, 1003`, `MainWindow.axaml.cs:108, 696, 710, 730, 736, 743`
  - **Detalle:** Múltiples tareas fire-and-forget (`_ = ...`) de portapapeles, diálogos, apertura y materialización pueden fallar sin observación ni feedback.
  - **Corrección:** Canalizarlas por un helper `FireAndForget(Task, string context)` que loguee errores y alerte cuando proceda.

- [x] **`SHELL-25`** · **Medio** · *Concurrencia/Thread UI* — `src/LupasReader/ViewModels/MainWindowViewModel.cs:760-809` (`OpenComicInTabAsync`)
  - **Detalle:** Usa un booleano `IsLoading` simple sin contador: dos aperturas solapadas (p. ej. IPC + archivo local) hacen que la primera oculte el overlay mientras la segunda sigue cargando.
  - **Corrección:** Usar contador `_loadingCount` dentro de `try/finally`.

- [x] **`SHELL-26`** · **Medio** · *Usabilidad/Fiabilidad* — `src/LupasReader/Views/MainWindow.axaml.cs:54-60`
  - **Detalle:** Restaura `WindowX`/`WindowY` sin comprobar si intersectan `Screens.All`: desconectar un monitor secundario deja la ventana fuera de pantalla.
  - **Corrección:** Validar posición contra `Screens.All` y caer a `CenterScreen` si queda fuera.

- [x] **`SHELL-27`** · **Medio** · *Bug/Implementación* — `src/LupasReader/ViewModels/SettingsViewModel.cs:1418-1425` (`RefreshExternalFonts`)
  - **Detalle:** `EpubFonts.Clear()` sin `_suppressSave` resetea `SelectedIndex` a `-1` y no re-selecciona `_settings.EpubFontKey`.
  - **Corrección:** Envolver en `_suppressSave` y restaurar `EpubFontChoiceIndex` vía `EpubFontService.FindFontIndex`.

- [x] **`SHELL-28`** · **Medio** · *Usabilidad + Código muerto* — `AudioExportDialogViewModel.cs:76, 86, 192, 216`, `AudioExportWindow.axaml:151-154`
  - **Detalle:** `HasError` no está enlazado en XAML (los errores se ven con color normal). `ShowSingleProgressOnly` es código muerto.
  - **Corrección:** Enlazar estilo de error a `HasError` y eliminar `ShowSingleProgressOnly`.

- [x] **`SHELL-29`** · **Medio** · *Usabilidad/Fiabilidad* — `MainWindow.axaml:235-237, 307-327`, `MainWindow.axaml.cs:1264-1325`
  - **Detalle:** Los tiradores de arrastre y redimensionado de `BatchProgressPanel` capturan puntero sin suscribir `PointerCaptureLost`, pudiendo dejar el estado pegado en `true`.
  - **Corrección:** Añadir handlers `PointerCaptureLost` que limpien `_isDraggingBatchProgress`/`_isResizingBatchProgress`.

- [x] **`SHELL-30`** · **Medio** · *Dispose + Rendimiento* — `src/LupasReader/ViewModels/ExportDialogViewModel.cs:19, 152-161, 273, 294-303`
  - **Detalle:** Singleton retiene `_source` tras cerrar (manteniendo vivos cómics cerrados); `OnFormatIndexChanged` escribe `ExportQuality` por duplicado en BD.
  - **Corrección:** Anular `_source = null` al cerrar/terminar y evitar la escritura duplicada.

- [x] **`SHELL-31`** · **Medio** · *Concurrencia/Thread UI* — `src/LupasReader/ViewModels/MainWindowViewModel.cs:1319-1341` (`ShowToast`)
  - **Detalle:** El `Dispatcher.UIThread.Post(() => IsToastVisible = false)` no re-comprueba si `_toastCts` sigue siendo el actual: un toast antiguo puede ocultar al instante uno nuevo.
  - **Corrección:** Validar `ReferenceEquals(_toastCts, cts) && !ct.IsCancellationRequested` dentro del callback.

- [x] **`SHELL-32`** · **Medio** · *Bug/Implementación* — `src/LupasReader/Controls/ColorSwatchButton.cs:54-89`
  - **Detalle:** No inicializa `_colorView.Color = SelectedColor` en el constructor; si el valor inicial coincide con `Colors.White`, el selector abre con un color erróneo.
  - **Corrección:** Sincronizar `_colorView.Color` con `_syncing = true` en el constructor.

### Bajo

- [ ] **`SHELL-33`** · **Bajo** · *Bug/Implementación* — `src/LupasReader/Views/HelpDialog.axaml:150`
  - **Detalle:** Hardcodea `"1.0.0 (.NET 8)"` pese a que el proyecto compila en `.NET 10`.
  - **Corrección:** Exponer `VersionText` dinámico con `Assembly.GetName().Version` y `RuntimeInformation.FrameworkDescription`.

- [ ] **`SHELL-34`** · **Bajo** · *Código muerto + Usabilidad* — `MainWindowViewModel.cs:55-56, 1074-1079`, `MainWindow.axaml:38-39`, `BatchExportViewModel.cs:18-19, 36`
  - **Detalle:** `IsMaximized` nunca se actualiza ni enlaza (el botón maximizar muestra siempre `"☐"`); `BarsHidden`/`ToggleBarsVisibility()` muertos (y fijaba `false`); `_presetRepo` en `BatchExportViewModel` sin leer; `IsCompleted`/`HasError` de `BatchExportItemViewModel` sin enlazar.
  - **Corrección:** Enlazar `IsMaximized`/`IsCompleted`/`HasError` o eliminar código muerto.

- [ ] **`SHELL-35`** · **Bajo** · *i18n + Consistencia UX* — `SettingsDrawerView.axaml:1156`, `AudioExportDialogViewModel.cs:118, 130, 169, 307, 317`, `SettingsViewModel.cs:1003`, `BatchExportViewModel.cs:86, 543`, `MainWindow.axaml.cs:1106-1141`, `TtsSettingsWindow.axaml:19`
  - **Detalle:** `"Español (HF)"` y textos de `AudioExportDialogViewModel` sin localizar; calidad JPG `78` vs `85` y `ScaleMax 4000/2000` vs `8000/2160` inconsistentes entre diálogos; ramas muertas `PageUp`/`PageDown` en `MainWindow` sin comprobar `KeyModifiers.None`; `TtsSettingsWindow` muestra controles de reproducción que no aplican a exportación de audio.
  - **Corrección:** Localizar textos, alinear valores por defecto, limpiar ramas de teclas y ocultar opciones irrelevantes en modo exportación.

- [ ] **`SHELL-36`** · **Bajo** · *Try-Catch/Error Handling* — `src/LupasReader/ViewModels/ComicEffectsViewModel.cs:193-214`
  - **Detalle:** `_presetRepo.Save`/`Delete` sin `try/catch` ni log.
  - **Corrección:** Envolver en `try/catch` con logging y restaurar estado modal de forma segura.

---

## 7. Vista Biblioteca (`LIB`)

### Alto

- [x] **`LIB-01`** · **Alto** · *Bug/Implementación + Dispose* — `src/LupasReader/ViewModels/LibraryViewModel.cs:815-861, 1001` (`RebuildDisplayItems`)
  - **Detalle:** Al quedar la biblioteca vacía, limpia `Cards`/`DisplayItems` y programa el `Dispose()` de sus bitmaps, pero hace `return;` en l. 859 sin limpiar `DisplayRows`. La vista sigue reteniendo y pintando las tarjetas anteriores con bitmaps liberados.
  - **Corrección:** Llamar a `DisplayRows.Clear();` antes del `return;` en el bloque `if (IsEmpty)`.

- [x] **`LIB-02`** · **Alto** · *Bug/Implementación + Usabilidad* — `src/LupasReader/ViewModels/LibraryViewModel.cs:2020-2095` (`BeginManageTags`, `ConfirmTags`)
  - **Detalle:** Al editar etiquetas de varias obras, `IsChecked` es `bool` (no tri-estado): las etiquetas presentes solo en parte de la selección empiezan en `false` y, al guardar, se **eliminan silenciosamente** de todas las obras (`RemoveTagFromItems`).
  - **Corrección:** Usar `bool? IsChecked` con `IsThreeState="True"` en `LibraryView.axaml:674` y no modificar las etiquetas en estado `null` (indeterminado).

- [x] **`LIB-03`** · **Alto** · *Bug/Implementación + Usabilidad* — `src/LupasReader/ViewModels/LibraryViewModel.cs:1233-1258` (`SelectByDelta`)
  - **Detalle:** Calcula siempre desde `_anchorIndex + delta` sin un cursor `_focusedIndex` independiente; al mantener `Shift` y pulsar Flechas repetidamente, la selección nunca avanza más allá de 1 paso.
  - **Corrección:** Mantener `_focusedIndex` actualizado en cada movimiento y calcular `current` desde `_focusedIndex` al extender.

- [x] **`LIB-04`** · **Alto** · *Try-Catch/Error Handling* — `src/LupasReader/ViewModels/LibraryViewModel.cs:1782-1797` (`DeleteCollectionsNow`)
  - **Detalle:** Llama a `_libraryRepo.DeleteCollection(id)` sin `try/catch`; si dos subcolecciones colisionan en nombre al promocionarse (ver `DATA-04`), la `SqliteException` derriba el hilo UI.
  - **Corrección:** Resolver colisión en `DATA-04` y envolver `DeleteCollectionsNow` en `try/catch` con log y toast de error.

- [x] **`LIB-05`** · **Alto** · *Usabilidad/Fiabilidad* — `src/LupasReader/Views/LibraryView.axaml.cs:861-900` (`HandleLibraryKeyDown`)
  - **Detalle:** Omite guardas para los 2 modales destructivos (`IsDeleteWithItemsDialogOpen` e `IsDeleteWithItemsFinalDialogOpen`): `Escape` no los cierra y las teclas de la biblioteca (`Enter`, `Backspace`, `Ctrl+A`, flechas) operan detrás.
  - **Corrección:** Interceptar `Escape` y devolver `true` bloqueando el resto de teclas en ambos modales (y en `IsMetadataOpen`).

- [x] **`LIB-06`** · **Alto** · *Try-Catch + Concurrencia/Thread UI* — `src/LupasReader/Views/LibraryView.axaml.cs:134-175` (`OnPickCollectionCoverFileRequested`)
  - **Detalle:** `OpenFilePickerAsync`, `TryGetLocalPath` y `File.Exists` están fuera del `try/catch` en un `async void`; `DecodeBitmap` y `CreateCoverJpeg` corren síncronamente en UI; tras los `await`, `_attachedLibraryVm` se usa sin comprobar `null` y un `localPath` nulo sale en silencio.
  - **Corrección:** Envolver todo en `try/catch`, capturar `libVm` antes del `await`, mover E/S + decode + encode a `Task.Run` y mostrar toast si `localPath` es nulo.

### Medio

- [x] **`LIB-07`** · **Medio** · *Bug/Implementación* — `src/LupasReader/ViewModels/LibraryViewModel.cs:1619-1632` (`GetCollectionLocationPath`)
  - **Detalle:** Construye la ruta de ancestros de abajo arriba sin llamar a `Reverse()` (muestra `"Biblioteca / Subcarpeta / Padre"` invertido) y recrea `ToDictionary` teniendo `_collectionsById`.
  - **Corrección:** Acumular ancestros usando `_collectionsById`, invertir y anteponer la raíz.

- [x] **`LIB-08`** · **Medio** · *Dispose/Handles/Fugas* — `LibraryViewModel.cs:597-601`, `LibraryView.axaml.cs:52-83`
  - **Detalle:** `LibraryViewModel.Dispose()` no desconecta ni libera los `Bitmap` de `DisplayItems`. `LibraryView` no desuscribe eventos del singleton `LibraryViewModel` en `DetachedFromVisualTree`.
  - **Corrección:** Liberar bitmaps de `DisplayItems` en `Dispose()` y gestionar suscripción/desuscripción en `Attached`/`DetachedFromVisualTree`.

- [x] **`LIB-09`** · **Medio** · *Rendimiento + Concurrencia/Thread UI* — `LibraryViewModel.cs:671-690, 906-924, 1050-1108, 1713, 1824`
  - **Detalle:** `RebuildDisplayItems` ejecuta hasta 4 lecturas BLOB SQLite síncronas por colección visible (`ResolveAutoPreviewCovers`) y `LibraryCollectionCardViewModel` decodifica ansiosamente fuera del viewport; `RequestDeleteCollections*` consulta SQLite pese a tener `_subtreeItemCounts` precalculado.
  - **Corrección:** Cargar portadas de colecciones en modo lazy dentro de `Task.Run` y reutilizar `_subtreeItemCounts`.

### Bajo

- [ ] **`LIB-10`** · **Bajo** · *Rendimiento + Concurrencia* — `src/LupasReader/ViewModels/LibraryViewModel.cs:224-273, 423-448`
  - **Detalle:** `_detached` no es `volatile` en `LibraryCardViewModel`/`LibraryCollectionCardViewModel`, no se comprueba antes de leer SQLite en `Task.Run` y `LibraryCardViewModel` carece de `SemaphoreSlim` para limitar decodificaciones simultáneas.
  - **Corrección:** Marcar `volatile`, abortar temprano si está detached y añadir `SemaphoreSlim` compartido (4–6).

- [ ] **`LIB-11`** · **Bajo** · *Usabilidad + Bug* — `src/LupasReader/ViewModels/LibraryViewModel.cs:1489, 1594-1596, 1914-1924, 1960-1985`
  - **Detalle:** `ConfirmCollectionName` ignora el retorno de `RenameCollection`; `MoveSelectionToCollection` oculta fallos parciales (`else if (failedCols > 0)`); `BeginPickCoverFromItem` no avisa cuando ninguna obra tiene portada; `IsInsideSubtree` no protege contra ciclos ni usa `_collectionsById`.
  - **Corrección:** Verificar retorno, informar fallos parciales, mostrar toast/limpiar `_pickingCoverCollectionId` y reutilizar `GetDescendantCollectionIds`.

- [ ] **`LIB-12`** · **Bajo** · *i18n* — `src/LupasReader/Views/LibraryView.axaml.cs:146`
  - **Detalle:** `FilePickerFileType("Images")` hardcodeado en inglés.
  - **Corrección:** Localizar la etiqueta.

- [ ] **`LIB-13`** · **Bajo** · *Código muerto* — `src/LupasReader/ViewModels/LibraryViewModel.cs:275-280, 291, 295, 454-455, 545, 828, 992`
  - **Detalle:** `LibraryViewModel.Cards` se puebla/limpia sin leerse nunca; comandos sin uso en `LibraryCollectionCardViewModel` (`OpenCommand`, `RenameCommand`, `DeleteCommand`, `PickCoverFromItemCommand`, `ResetCoverToAutoCommand`); propiedades/comandos sin uso en `LibraryCardViewModel` (`ProgressFraction`, `IsRead`, `CopyPathCommand`, `SendToBatchExportCommand`).
  - **Corrección:** Eliminar miembros muertos para evitar asignaciones y notificaciones innecesarias.

---

## 8. Vista Explorador (`EXPL`)

### Crítico

- [x] **`EXPL-01`** · **Crítico** · *Dispose + Concurrencia (Use-After-Dispose `Bitmap`)* — `src/LupasReader/ViewModels/ExplorerViewModel.cs:864-922, 963-1019` (`LoadDirectoryContents`, `LoadDirectoryFiles`)
  - **Detalle:** Programa `DisposeBitmapsDelayed(...)` (`DispatcherPriority.Background`) sobre las portadas/collages anteriores **sin limpiar `DisplayItems`/`FilteredFolders` ni anular `CoverImage`/`PreviewCovers`**. En carpetas grandes o de red, el `Dispose()` corre mientras `ItemsRepeater` sigue renderizando esos bitmaps → `ObjectDisposedException` / crash Skia.
  - **Corrección:** Desconectar referencias en UI antes de programar el dispose (limpiar `DisplayItems`/`FilteredFolders` y poner bitmaps a `null`), o posponer `DisposeBitmapsDelayed` hasta después de reemplazar `DisplayItems`.

### Alto

- [x] **`EXPL-02`** · **Alto** · *Bug/Implementación* — `src/LupasReader/ViewModels/ExplorerViewModel.cs:698-707, 719-726` (`SelectFolder`, `OpenSelectedFolder`)
  - **Detalle:** `SelectFolder` asigna `FocusedFolderIndex = Folders.IndexOf(folder)` (incluye `".."` en índice 0 y sin filtro de búsqueda), mientras `OpenSelectedFolder` indexa `FilteredFolders[FocusedFolderIndex]`. Pulsar `Enter` abre la carpeta siguiente (o una totalmente distinta con búsqueda activa).
  - **Corrección:** Asignar `FocusedFolderIndex = FilteredFolders.IndexOf(folder);` y resolver preferentemente desde `DisplayItems[FocusedDisplayIndex]`.

- [x] **`EXPL-03`** · **Alto** · *Usabilidad/Fiabilidad* — `src/LupasReader/Views/ExplorerView.axaml.cs:599-622` (`HandleExplorerKeyDown`)
  - **Detalle:** Devuelve `false` en `IsBookmarkDialogOpen`, `IsMissingBookmarkDialogOpen` e `IsPropertiesDialogOpen`: `Escape` no los cierra (sale de fullscreen si está activo) y atajos globales (`Ctrl+A`, `Backspace`, `Alt+Right`) se filtran detrás del modal (también en `IsCollectionExistsDialogOpen` e `IsNewCollectionDialogOpen` fuera del `TextBox`).
  - **Corrección:** Cerrar los 5 modales con `Escape` y consumir (`return true; e.Handled = true;`) las teclas mientras estén abiertos.

### Medio

- [ ] **`EXPL-04`** · **Medio** · *Bug/Implementación* — `src/LupasReader/ViewModels/ExplorerViewModel.cs:581-609, 1021-1053, 1065-1075`
  - **Detalle:** `StartBackgroundCoverLoading` solo itera `Files` (filtrada) y solo se llama en `LoadDirectoryFiles`: si se navega/refresca con búsqueda activa y luego se borra `SearchQuery`, los archivos recién mostrados nunca cargan portada.
  - **Corrección:** Relanzar carga para ítems sin portada en `ApplyFileFilterAndSort` (o encolar sobre `_allFilesInDir`).

- [ ] **`EXPL-05`** · **Medio** · *Bug/Implementación* — `src/LupasReader/ViewModels/ExplorerViewModel.cs:1927-1988` (`ConfirmNewCollectionDialogAsync`, `AddFolderToCollectionInternalAsync`)
  - **Detalle:** Comprueba duplicados globalmente ignorando `parentCollectionId` (en contra de la jerarquía real); `ConfirmNewCollectionDialogAsync` reutiliza silenciosamente colecciones raíz existentes con el mismo nombre.
  - **Corrección:** Filtrar duplicados por `c.ParentCollectionId == parentCollectionId` y avisar/confirmar también al crear colección raíz.

- [ ] **`EXPL-06`** · **Medio** · *Bug/Implementación* — `src/LupasReader/ViewModels/ExplorerViewModel.cs:1858-1884, 2040-2060, 2131-2156`
  - **Detalle:** Si un archivo/archivo comprimido devuelve `totalPages == 0`, no se inserta en SQLite, pero `AddFilesToLibraryAsync`/`AddFolderToLibraryAsync` marcan igualmente `item.IsInLibrary = true` (badge falso).
  - **Corrección:** Retornar `Task<bool>` en `AddComicToLibraryAsync` y marcar/contabilizar solo cuando sea `true`.

- [ ] **`EXPL-07`** · **Medio** · *Concurrencia + Dispose* — `src/LupasReader/ViewModels/ExplorerViewModel.cs:1084-1215, 1266-1395, 1397-1419`
  - **Detalle:** `CancelCoverLoading` y `CancelFolderPreviewsLoading` disponen `cts` inmediatamente en UI mientras los workers siguen usando `ct` (riesgo `ObjectDisposedException` en tareas externas sin `try/catch`).
  - **Corrección:** En `Cancel*` solo cancelar y desasociar el campo; disponer `cts` en el `finally` tras `await Task.WhenAll(...)`.

- [ ] **`EXPL-08`** · **Medio** · *Dispose/Handles/Fugas* — `src/LupasReader/Views/ExplorerView.axaml.cs:74-95`
  - **Detalle:** No desuscribe eventos del singleton `ExplorerViewModel` en `DetachedFromVisualTree`, reteniendo la vista si se separa sin limpiar `DataContext`.
  - **Corrección:** Desuscribir en `DetachedFromVisualTree` y re-suscribir en `AttachedToVisualTree`.

- [ ] **`EXPL-09`** · **Medio** · *Concurrencia/Thread UI + Rendimiento* — `src/LupasReader/ViewModels/ExplorerViewModel.cs:446-509, 790-807, 2010-2100`
  - **Detalle:** `TryNavigate` (`Directory.Exists`/`.Any()`), `RefreshDrives` (`DriveInfo.IsReady`), `RefreshQuickAccess` (`Directory.Exists` por carpeta de biblioteca) y `AddFolderToLibraryAsync` ejecutan E/S síncrona y SQLite en el hilo UI (congelación de 15–30 s en unidades de red caídas).
  - **Corrección:** Mover comprobaciones de disco y SQLite a `Task.Run` y publicar resultados en `Dispatcher.UIThread`.

- [ ] **`EXPL-10`** · **Medio** · *Bug + Concurrencia* — `src/LupasReader/ViewModels/ExplorerViewModel.cs:2259-2290, 2461-2536`
  - **Detalle:** `SetupWatcher` solicita `NotifyFilters.LastWrite | NotifyFilters.Size` pero no se suscribe a `_watcher.Changed` (copias grandes se quedan en 0 bytes sin actualizar portada). `LoadSingleIncrementalCoverAsync` se dispara sin tope de concurrencia y con `CancellationToken.None`.
  - **Corrección:** Suscribirse a `Changed` (deduplicando en el lote de 350 ms), vincular `_coverCts` y acotar concurrencia con `SemaphoreSlim`.

- [ ] **`EXPL-11`** · **Medio** · *Try-Catch/Error Handling* — `ExplorerView.axaml.cs:368, 377, 433`, `ExplorerViewModel.cs:1889, 1973-1985`
  - **Detalle:** Tareas fire-and-forget desde menús contextuales llaman `GetAllCollections`, `CreateCollection` y `SetItemsCollection` fuera de `try/catch`; fallos SQLite quedan sin observar ni notificar.
  - **Corrección:** Envolver en `try/catch` completo con `_log?.Error(...)` y `AlertRequested?.Invoke(...)`.

- [ ] **`EXPL-12`** · **Medio** · *Bug/Implementación* — `src/LupasReader/ViewModels/ExplorerViewModel.cs:1631-1648` (`GoBack`, `GoForward`)
  - **Detalle:** Empujan `CurrentPath` a la pila opuesta antes de verificar el éxito de `TryNavigate`, corrompiendo el historial y el estado `CanGoBack`/`CanGoForward` si la carpeta destino desapareció.
  - **Corrección:** Actualizar la pila opuesta solo si `TryNavigate` devuelve `true` y llamar siempre a `UpdateNavCanExecute()`.

- [ ] **`EXPL-13`** · **Medio** · *Rendimiento* — `ExplorerViewModel.cs:924-943, 1255-1285`, `ExplorerView.axaml.cs:100-154`
  - **Detalle:** Cada tecla en `SearchQuery` borra y vuelve a decodificar todos los collages de carpetas. `ScheduleExplorerGridRefresh` ejecuta `RefreshExplorerGridLayout()` dos veces instanciando un `new UniformGridLayout` en cada una.
  - **Corrección:** Reutilizar `PreviewCovers` ya cargados cuando no cambió `FilterIndex` ni `CurrentPath`; mutar propiedades del `UniformGridLayout` existente en vez de reinstanciarlo.

- [ ] **`EXPL-14`** · **Medio** · *Logging + Try-Catch* — `src/LupasReader/ViewModels/ExplorerViewModel.cs:906, 1003, 1098, 1221, 2285, 2418, 2457, 2588, 2598`
  - **Detalle:** 9 bloques `catch { }` silenciosos ocultan errores de enumeración, caché SQLite, decode de portadas, `FileSystemWatcher` y serialización de rutas por unidad.
  - **Corrección:** Registrar con `_log?.Warn`/`Debug` según severidad.

### Bajo

- [ ] **`EXPL-15`** · **Bajo** · *Usabilidad + i18n* — `ExplorerView.axaml:135-143`, `ExplorerViewModel.cs:377-381, 2224, 2233`, `ExplorerView.axaml.cs:143 vs 797`
  - **Detalle:** `"bytes"` hardcodeado; menú contextual se abre también en la entrada padre `".."`; cambiar idioma no refresca el texto `".."` en `Folders[0]`; `ScrollDisplayCardIntoView` usa constantes de altura distintas a `RefreshExplorerGridLayout` sin segunda pasada `Loaded`.
  - **Corrección:** Localizar `"bytes"`, ocultar menú contextual en `IsParentEntry`, refrescar `Folders[0]` en `_onLocChanged` y unificar cálculo de altura con segunda pasada `BringIntoView()`.

- [ ] **`EXPL-16`** · **Bajo** · *Código muerto + Rendimiento* — `src/LupasReader/ViewModels/ExplorerViewModel.cs:117, 127, 273, 274, 709-716, 1046-1208, 1418`
  - **Detalle:** `IsLoadingCover` (genera 2 `Dispatcher.UIThread.Post` por portada), `PriorityScore`, `IsLoadingCovers`, `HasFiles` y `MoveFolderSelection` nunca se leen ni enlazan.
  - **Corrección:** Eliminarlos (o enlazarlos si se desea indicador visual).

---

## 9. Vista Lector de Cómics (`COMIC`)

### Crítico

- [x] **`COMIC-01`** · **Crítico** · *Dispose/Handles/Fugas (Fuga nativa `SKImageFilter` por frame)* — `Controls/ComicCanvasControl.cs:800, 976, 1000-1065`, `Controls/WebtoonPageControl.cs:150`, `ReaderViewModel.cs:2923`, `ReaderView.axaml.cs:1010`
  - **Detalle:** `CreateFilteredPaint` asigna `paint.ImageFilter = SKImageFilter.CreateMatrixConvolution(...)` cuando `sharp > 0`. En SkiaSharp, `SKPaint.Dispose()` **no libera `SKImageFilter`** y ningún llamador lo rastrea ni dispone, fugando un objeto nativo C++ por página en cada frame (60 FPS).
  - **Corrección:** Devolver un wrapper `IDisposable` (`FilteredPaintScope` con `SKPaint`, `SKColorFilter` y `SKImageFilter?`) o `out SKImageFilter?` y disponerlo en todos los `finally`.

- [x] **`COMIC-02`** · **Crítico** · *Dispose/Handles/Fugas + Concurrencia* — `src/LupasReader/ViewModels/ReaderViewModel.cs:22-145, 4161-4199` (`ThumbnailItemViewModel`, `Dispose`)
  - **Detalle:** `ThumbnailItemViewModel` crea bitmaps de `310×438` (~540 KB nativos cada uno), no implementa `IDisposable` y `ReaderViewModel.Dispose()` nunca los dispone ni limpia `Thumbnails` (~160 MB fugados por cómic de 300 páginas). Además, entre comprobar `!_lifetimeToken.IsCancellationRequested` y ejecutar el callback UI hay carrera TOCTOU.
  - **Corrección:** Implementar `IDisposable` en `ThumbnailItemViewModel`, re-comprobar cancelación dentro de `Dispatcher.UIThread.Post` (disponiendo `bmp` si cancelado) y disponer/limpiar `Thumbnails` en `ReaderViewModel.Dispose()`.

### Alto

- [x] **`COMIC-03`** · **Alto** · *Rendimiento + Dispose (RAM ilimitada en Webtoon)* — `ReaderViewModel.cs:159-288, 998-1005`, `ReaderView.axaml.cs:669-678`
  - **Detalle:** `WebtoonPageViewModel` adquiere referencias `SharedBitmap` al entrar en viewport y nunca las libera al salir, anulando la evicción de `PageCacheManager` (un Webtoon de 200 páginas retiene ~3 GB nativos).
  - **Corrección:** Añadir `Unload()` en `WebtoonPageViewModel` y liberar páginas fuera de una ventana deslizante alrededor de `CurrentIndex`.

- [x] **`COMIC-04`** · **Alto** · *Bug/Implementación + Usabilidad* — `ReaderView.axaml.cs:669-678`, `ReaderViewModel.cs:440`
  - **Detalle:** `WebtoonPage_ViewportChanged` asigna `_vm.CurrentIndex = page.Index;` pero no existe `OnCurrentIndexChanged`, dejando congelados durante el scroll Webtoon la barra de progreso, el contador de página, miniatura/capítulo activo, estrella de marcador, info de imagen, precarga y guardado de progreso.
  - **Corrección:** Añadir `NotifyWebtoonCurrentPage(int index)` que actualice todos los estados, precarga y `ScheduleSaveProgress()`.

- [x] **`COMIC-05`** · **Alto** · *Bug/Implementación* — `src/LupasReader/Views/ReaderView.axaml.cs:972-990, 1011` (`CaptureWebtoonRegionAsync`)
  - **Detalle:** Combina `topLeft` transformado por `ZoomFactor` con `img.Bounds.Size` sin escalar, desalineando el recorte OCR Webtoon siempre que `ZoomFactor != 1.0`. Línea 1011 lee `CanvasControl.PreviewOriginal` (oculto) en vez de `_vm.IsPreviewOriginal`.
  - **Corrección:** Transformar también `bottomRight` con `TranslatePoint` para crear `new Rect(topLeft.Value, bottomRight.Value)` y usar `_vm.IsPreviewOriginal`.

- [x] **`COMIC-06`** · **Alto** · *Bug/Implementación* — `src/LupasReader/ViewModels/ReaderViewModel.cs:3904-3931` (`ToggleOcrTtsPlay`)
  - **Detalle:** Para leer `OcrResultText` (original), elige perfil de voz según `_guidedQueueIsTranslated`, leyendo texto original con la voz traducida si previamente se usó Vista Guiada con traducción.
  - **Corrección:** Usar siempre `GetOriginalOcrTtsParams()` en `ToggleOcrTtsPlay()`.

- [x] **`COMIC-07`** · **Alto** · *Rendimiento* — `src/LupasReader/Controls/WebtoonPageControl.cs:167` (`WebtoonDrawOperation.Render`)
  - **Detalle:** Llama directamente `SKImage.FromBitmap(bmp)` en cada frame de scroll (60 FPS) copiando píxeles completos de cada página visible, en vez del zero-copy `PeekPixels()` de `ComicCanvasControl`.
  - **Corrección:** Compartir `DrawBitmapWithSampling` o marcar los `SKBitmap` cacheados como inmutables (`SetImmutable()`).

- [x] **`COMIC-08`** · **Alto** · *Try-Catch/Error Handling + Concurrencia* — `ReaderView.axaml.cs:1077-1085, 1424-1442`, `ReaderViewModel.cs:3979-4019`
  - **Detalle:** Los 3 handlers `async void` de portapapeles (`OcrCopyBtn_Click`, `GuidedPanelCopyOriginal_Click`, `GuidedPanelCopyTranslated_Click`) y el delegado `async () => ...` de `OnOcrTtsSpeakCompleted` carecen de `try/catch` global (`COMException` en portapapeles o errores TTS/navegación derriban el proceso).
  - **Corrección:** Envolver todos en `try/catch` con `_logService?.Warn(...)` y HUD de error cuando corresponda.

- [x] **`COMIC-09`** · **Alto** · *Dispose/Handles/Fugas* — `src/LupasReader/Views/ReaderView.axaml.cs:76-91, 118-131, 149-171, 256, 1322, 1325`
  - **Detalle:** `_topHideTimer`, `_bottomHideTimer` y `_cursorHideTimer` nunca se detienen en `OnDetachedFromVisualTree`; los eventos de `_vm` no se desuscriben en detach; `new Cursor(None/Wait)` crea handles nativos repetidamente en vez de reutilizar instancias estáticas.
  - **Corrección:** Detener timers y desuscribir en `OnDetachedFromVisualTree` (re-suscribir en attach) y cachear `static readonly Cursor`.

### Medio

- [ ] **`COMIC-10`** · **Medio** · *Concurrencia + Dispose* — `src/LupasReader/Controls/ComicCanvasControl.cs:947-951` (`ComicDrawOperation.Dispose`)
  - **Detalle:** No es idempotente: doble `Dispose()` decrementa dos veces `SharedBitmap._refCount` liberando prematuramente el bitmap.
  - **Corrección:** Liberar con `Interlocked.Exchange(ref _leftRef, null)?.Release()` (igual que `WebtoonDrawOperation`).

- [ ] **`COMIC-11`** · **Medio** · *Dispose/Handles/Fugas* — `src/LupasReader/Controls/ComicCanvasControl.cs:323, 544-572`
  - **Detalle:** `_guidedAnimTimer` (16 ms) no se detiene en `OnDetachedFromVisualTree`.
  - **Corrección:** Sobrescribir `OnDetachedFromVisualTree` y llamar `_guidedAnimTimer?.Stop()`.

- [ ] **`COMIC-12`** · **Medio** · *Bug/Implementación* — `src/LupasReader/ViewModels/ReaderViewModel.cs:1381-1415` (`NextPage`, `PrevPage`)
  - **Detalle:** En modo doble página avanza/retrocede 2 páginas incluso cuando solo se muestra 1 por `DoubleCoverOffset` o por página panorámica siguiente/anterior, saltándose páginas.
  - **Corrección:** En `NextPage()`, usar `step = (ViewMode == ViewMode.Double && RightBitmap is not null) ? 2 : 1`; en `PrevPage()`, retroceder 1 si `CurrentIndex - 1` es panorámica o portada aislada.

- [ ] **`COMIC-13`** · **Medio** · *Bug/Implementación* — `src/LupasReader/ViewModels/ReaderViewModel.cs:562, 1459-1525, 2471-2542`
  - **Detalle:** `CanChangeFitOrZoom` no se notifica en `SetViewMode` ni `SyncFromSettings` (y al salir de Vista Guiada hacia Webtoon notifica antes de restaurar `ViewMode`), dejando botones de ajuste habilitados en Webtoon.
  - **Corrección:** Notificar `CanChangeFitOrZoom` en `OnViewModeChanged` / `SyncFromSettings` y tras restaurar `ViewMode`.

- [ ] **`COMIC-14`** · **Medio** · *Concurrencia/Thread UI* — `src/LupasReader/ViewModels/ReaderViewModel.cs:166, 201-288` (`WebtoonPageViewModel.EnsureLoaded`)
  - **Detalle:** `_loading` es un `bool` simple compartido: invalidar/recargar mientras hay una carga en curso hace que la nueva aborta y la vieja descarte su bitmap, dejando la página en blanco permanentemente.
  - **Corrección:** Rastrear `int _loadingGeneration` (o CTS por página).

- [ ] **`COMIC-15`** · **Medio** · *Concurrencia/Thread UI* — `src/LupasReader/ViewModels/ReaderViewModel.cs:3076-3080, 3691-3694`
  - **Detalle:** `RunOcrOnCurrentCropAsync` y `RunGuidedPanelAutoTtsAsync` ponen `IsOcrScanning`/`IsGuidedPanelTextLoading = false` en `finally` sin comprobar `!ct.IsCancellationRequested`, ocultando el estado ocupado de una nueva operación lanzada tras cancelar.
  - **Corrección:** Proteger con `if (!ct.IsCancellationRequested)`.

- [ ] **`COMIC-16`** · **Medio** · *Bug + Usabilidad* — `ComicCanvasControl.cs:590-621, 649-698`, `ReaderView.axaml.cs:322-336`
  - **Detalle:** En Vista Guiada el arrastre mueve `_panX`/`_panY` ignorados por `_animPanX`/`_animPanY`; la rueda no avanza viñetas; doble tap muta `ZoomFactor` a 200% y muestra toast pese a estar deshabilitado el zoom manual.
  - **Corrección:** Ignorar doble tap en Vista Guiada, desactivar pan no guiado y enrutar rueda a `NextPanel`/`PrevPanel`.

- [ ] **`COMIC-17`** · **Medio** · *Bug + Usabilidad* — `src/LupasReader/Views/ReaderView.axaml.cs:862-877, 931-952`
  - **Detalle:** Durante selección OCR en Webtoon, arrastrar con botón central mueve `CanvasControl` (oculto) en vez de `WebtoonScroll`, y `Ctrl+Wheel`/rueda fallan si `CanvasControl.Bounds.Width == 0`.
  - **Corrección:** Bifurcar por `_vm.IsWebtoonMode` para desplazar `WebtoonScroll` y llamar `_vm.ZoomIn()`/`ZoomOut()`.

- [ ] **`COMIC-18`** · **Medio** · *Usabilidad/Fiabilidad* — `src/LupasReader/Views/ReaderView.axaml.cs:640, 830, 1112, 1233, 1258, 1350, 1376`
  - **Detalle:** 7 controles de arrastre/redimensionado capturan puntero sin `PointerCaptureLost` (pueden quedarse bloqueados tras Alt+Tab/UAC).
  - **Corrección:** Suscribir `PointerCaptureLost` en los 7 para resetear flags y ocultar `OcrSelectionRect`.

- [ ] **`COMIC-19`** · **Medio** · *Concurrencia/Thread UI + Rendimiento* — `src/LupasReader/ViewModels/ReaderViewModel.cs:738-743, 2345-2406, 2446-2468, 3574-3577`
  - **Detalle:** Cada tick de sliders OCR/TTS/Vista Guiada ejecuta `_settingsRepo.SaveAll(_settings)` síncrono en UI. El constructor escanea modelos de traducción y enumera voces/salidas SAPI síncronamente en UI.
  - **Corrección:** Aplicar debounce (~300 ms con flush en `Dispose()`) a `SaveOcrSettings()`.

- [ ] **`COMIC-20`** · **Medio** · *Try-Catch + Logging* — `ReaderViewModel.cs:1272-1297, 2862-2866, 3791-3795, 4022-4036, 4063-4077`, `ReaderView.axaml.cs:1452-1467, 1483-1538`
  - **Detalle:** `catch { }` vacíos en `EnsureCoverIfMissingAsync` y `OpenOcrTranslation`; `GetByPath` fuera de `try`; `ScheduleSaveProgress` solo captura `OperationCanceledException`; falta `_logService?.Warn` en traducciones; `ExportCurrentPageAsync`/`CopyCurrentPageToClipboardAsync` fire-and-forget sin `try/catch`.
  - **Corrección:** Loguear todas las excepciones y mostrar HUD de error al fallar exportar/copiar página.

- [ ] **`COMIC-21`** · **Medio** · *Dispose/Handles/Fugas* — `ReaderView.axaml.cs:1005-1044`, `ComicCanvasControl.cs:795-823`, `ReaderViewModel.cs:2917-2948`
  - **Detalle:** `new SKBitmap(...)` (hasta 256 MB) no se dispone en ruta de excepción antes de `return result;`.
  - **Corrección:** Envolver en `try { ... return result; } catch { result.Dispose(); throw; }`.

- [ ] **`COMIC-22`** · **Medio** · *Concurrencia/Thread UI + Rendimiento* — `src/LupasReader/ViewModels/ReaderViewModel.cs:4039-4061` (`GetCurrentPageBitmapForActionAsync`)
  - **Detalle:** Ejecuta `CropPanelBitmapWithEffects` a resolución completa en hilo UI y sin `TryAddRef()`/`Release()` sobre `LeftBitmap`.
  - **Corrección:** Adquirir ref de `SharedBitmap`, ejecutar en `Task.Run` y liberar en `finally`.

### Bajo

- [ ] **`COMIC-23`** · **Bajo** · *Bug/Implementación* — `src/LupasReader/Controls/ComicCanvasControl.cs:398, 710-726`
  - **Detalle:** `ClampPan()` se ejecuta tras capturar `panX`/`panY` (desfase de 1 frame) y también ante cambios de propiedades no geométricas.
  - **Corrección:** Llamar `ClampPan()` antes de capturar `panX`/`panY` y filtrar propiedades.

- [ ] **`COMIC-24`** · **Bajo** · *Bug + Rendimiento* — `src/LupasReader/ViewModels/ReaderViewModel.cs:1057, 1186`
  - **Detalle:** `StartPrecache` recibe `AutoLevels`/`AutoCrop` sin descontar `!IsPreviewOriginal`, procesando páginas en vano.
  - **Corrección:** Pasar `AutoLevels && !IsPreviewOriginal` y `AutoCrop && !IsPreviewOriginal`.

- [ ] **`COMIC-25`** · **Bajo** · *Concurrencia/Thread UI* — `src/LupasReader/ViewModels/ReaderViewModel.cs:1020-1036` (`ShowHud`)
  - **Detalle:** El callback `Dispatcher.UIThread.Post` no re-comprueba `ct.IsCancellationRequested`, pudiendo ocultar un toast más reciente.
  - **Corrección:** Comprobar `if (!ct.IsCancellationRequested)` dentro del lambda.

- [ ] **`COMIC-26`** · **Bajo** · *Código muerto* — `ReaderViewModel.cs:290-368, 478-500, 516-520, 564, 1422-1427, 1732-1746, 1874-1939`, `ReaderView.axaml.cs:39, 589`
  - **Detalle:** Restos legacy tras migrar a `ComicEffectsViewModel` y `WebtoonPageControl`: `CreateWriteableBitmap` y helpers `CopySkBitmapToBuffer`/`CopyRawPixels`, labels/background duplicados de efectos, `ResetEffectSlider`, `CanUseAutoCrop`, `SetProgressRatio` y evento `NightToggleRequested`.
  - **Corrección:** Eliminarlos (y retirar/migrar el test obsoleto `CopySkBitmapToBuffer`).

---

## 10. Vista Lector de Libros (`BOOK`)

### Crítico

- [x] **`BOOK-01`** · **Crítico** · *Bug/Implementación + Dispose* — `src/LupasReader/ViewModels/EpubReaderViewModel.cs:1393-1413, 1440-1460` (`ShowHud`, `Dispose`)
  - **Detalle:** Error de copy-paste en `ShowHud()` (l. 1400–1402): ejecuta `_ttsPauseDelayCts?.Cancel(); _ttsPauseDelayCts?.Dispose(); _ttsSleepTimer?.Stop();` cada vez que se muestra cualquier toast HUD, deteniendo el temporizador de sueño/pausa TTS y dejando `_ttsPauseDelayCts` disposed pero no nulo → `ObjectDisposedException` en `Dispose()`.
  - **Corrección:** Borrar las líneas 1400–1402 de `ShowHud()`, usar `CancelTtsPauseDelay()` en `Dispose()` y comprobar `if (_disposed) return;` en `ShowHud`.

### Alto

- [x] **`BOOK-02`** · **Alto** · *Dispose/Handles/Fugas* — `src/LupasReader/ViewModels/EpubReaderViewModel.cs:500-510, 1440-1460`
  - **Detalle:** Nunca desuscribe `_loc.PropertyChanged` (lambda anónima sobre singleton) ni `_ttsSleepTimer.Tick` en `Dispose()`, reteniendo cada `EpubReaderViewModel` y su `EpubBook` completo en memoria para siempre.
  - **Corrección:** Usar manejadores con nombre y desuscribir ambos en `Dispose()`.

- [x] **`BOOK-03`** · **Alto** · *Dispose/Handles/Fugas + Rendimiento* — `EpubReaderView.axaml.cs:893-905` (`MeasurePageHeight`), `JustifiedParagraphControl.cs:17, 1010-1028`
  - **Detalle:** `PaginateBlocks` llama decenas/cientos de veces a `MeasurePageHeight`, creando `JustifiedParagraphControl`s temporales que nunca se adjuntan al árbol visual, por lo que `OnDetachedFromVisualTree` nunca dispara ni libera miles de `TextLayout` nativos.
  - **Corrección:** Implementar `IDisposable` en `JustifiedParagraphControl` y disponer todos los controles creados dentro del `finally` de `MeasurePageHeight`.

- [x] **`BOOK-04`** · **Alto** · *Dispose/Handles/Fugas* — `src/LupasReader/Views/EpubReaderView.axaml.cs:462-463, 1092-1126` (`RenderBlocks`)
  - **Detalle:** Cada `RenderBlocks()` limpia paneles y crea nuevos `Bitmap` para imágenes visibles sin disponer nunca los anteriores.
  - **Corrección:** Rastrear en `List<Bitmap> _renderedBitmaps` y disponer/limpiar en cada `RenderBlocks()`, `AttachVm(null)` y `DetachedFromVisualTree`.

- [x] **`BOOK-05`** · **Alto** · *Dispose/Handles/Fugas + Rendimiento* — `src/LupasReader/Controls/JustifiedParagraphControl.cs:295, 823, 833`
  - **Detalle:** Crea un `new Cursor(Hand/Ibeam)` nativo en cada constructor y **en cada evento `PointerMoved`** sobre párrafos con enlaces sin disponer el anterior.
  - **Corrección:** Cachear dos `static readonly Cursor` (`IbeamCursor` y `HandCursor`) y asignar solo si difiere.

- [x] **`BOOK-06`** · **Alto** · *Concurrencia/Thread UI + Rendimiento* — `src/LupasReader/ViewModels/EpubReaderViewModel.cs:1651-1701` (`OnSearchQueryChanged`, `RebuildSearchMatches`)
  - **Detalle:** En cada pulsación de tecla escanea síncronamente **todo el libro** (descompresión ZIP + parseo HTML/CSS de todos los capítulos) en el hilo UI, sin debounce ni cancelación, añadiendo ítems uno a uno a `ObservableCollection`.
  - **Corrección:** Aplicar debounce (~250 ms) con CTS, escanear en `Task.Run` (con tope razonable p. ej. 2.000) y publicar en lote.

- [x] **`BOOK-07`** · **Alto** · *Bug/Implementación* — `src/LupasReader/Views/EpubReaderView.axaml:164` (`TocTree`)
  - **Detalle:** `FontWeight="{Binding IsActive, Converter={x:Static ObjectConverters.IsNotNull}}"` convierte un `bool` no nulo a `bool` en una propiedad `FontWeight`: error de conversión en cada nodo e impide resaltar en negrita el capítulo activo.
  - **Corrección:** Usar `Classes.active="{Binding IsActive}"` con estilo `FontWeight="Bold"` o un conversor propio.

- [x] **`BOOK-08`** · **Alto** · *Bug/Implementación + Usabilidad* — `EpubReaderView.axaml:434-446`, `EpubReaderViewModel.cs:1866-1884`
  - **Detalle:** Al pausar TTS, `IsTtsPlaying` sigue siendo `true`, por lo que el botón Play/Pause sigue mostrando el icono de Pausa (`||`).
  - **Corrección:** Añadir `IsTtsActivelySpeaking => IsTtsPlaying && !IsTtsPaused` y enlazar ambos iconos a esa propiedad.

- [x] **`BOOK-09`** · **Alto** · *Concurrencia + Try-Catch* — `src/LupasReader/ViewModels/EpubReaderViewModel.cs:2459-2462, 2506-2536` (`SpeakReadingBlock`, `OnTtsSpeakCompleted`)
  - **Detalle:** `OnTtsSpeakCompleted` no valida `_ttsSpeakSerial` (un evento tardío puede saltar el nuevo párrafo); `_ttsAdvancePending = true` se asigna después de `_tts.Speak(...)`; el delegado `async () => ...` carece de `try/catch` exterior.
  - **Corrección:** Asignar `_ttsAdvancePending = true` antes de `Speak`, validar `_ttsSpeakSerial` antes y después del delay y envolver en `try/catch` con log y `TtsStop()`.

- [x] **`BOOK-10`** · **Alto** · *Bug + Rendimiento + Usabilidad* — `EpubReaderView.axaml:21-28, 308`, `EpubReaderView.axaml.cs:179-184, 1761-1845, 2652-2672`
  - **Detalle:** En fullscreen, `TopToolbar` y `BottomBar` siguen ocupando filas `Auto,*,Auto`: mostrarlos/ocultarlos con el ratón cambia el `Height` de `ReadingHost` y dispara `RebuildPagination` completo dos veces por hover. Además `ApplyBarsLayoutMode()` se llama fuera del `Dispatcher.UIThread.Post`.
  - **Corrección:** En fullscreen posicionar barras como overlays (`Grid.RowSpan="3"`, `Opacity`/`IsHitTestVisible` sin alterar `Height`) y mover `ApplyBarsLayoutMode()` dentro del `Post`.

- [x] **`BOOK-11`** · **Alto** · *Bug/Implementación* — `src/LupasReader/ViewModels/EpubReaderViewModel.cs:1946-1954, 2306-2315` (`AdvanceTtsFromCurrent`, `TtsPrevParagraph`)
  - **Detalle:** Si la paginación se reduce durante lectura TTS (resize/zoom), `_paginatedPages[p]` lanza `ArgumentOutOfRangeException`. `TtsPrevParagraph` indexa `VisibleBlocks[i]` sin comprobar límites en capítulos/páginas vacíos.
  - **Corrección:** Clamping/re-resolución de página en `AdvanceTtsFromCurrent` y guarda `VisibleBlocks.Count == 0` + `Math.Clamp` en `TtsPrevParagraph`.

- [x] **`BOOK-12`** · **Alto** · *Try-Catch/Error Handling + Logging* — `EpubReaderView.axaml.cs:654-658, 755-760, 2154-2160, 2336-2367`, `EpubReaderViewModel.cs:824, 833, 873-894, 1415-1431`
  - **Detalle:** Múltiples `async void` de portapapeles y tareas fire-and-forget (`ExecuteDictionaryLookupAsync`, `OpenAudioExportDialogAsync`, `ScheduleSaveProgress`) sin `try/catch` completo ni logging.
  - **Corrección:** Envolver en `try/catch` con logging/feedback y cambiar `TranslationWindowViewModel.CopyToClipboardRequested` a `Func<string, Task>?`.

- [x] **`BOOK-13`** · **Alto** · *Bug/Implementación + Usabilidad* — `src/LupasReader/Controls/JustifiedParagraphControl.cs:797-880`
  - **Detalle:** No llama `e.Pointer.Capture(this)` al iniciar selección: si se suelta el ratón fuera del párrafo, `_isSelecting` queda pegado a `true` y la barra de selección nunca aparece.
  - **Corrección:** Capturar en `OnPointerPressed`, liberar en `OnPointerReleased` y finalizar en `OnPointerCaptureLost`.

### Medio

- [ ] **`BOOK-14`** · **Medio** · *Rendimiento + Concurrencia/Thread UI* — `EpubReaderViewModel.cs:674-714, 911-915, 1072-1365, 1984-2060, 2354-2365`, `EpubReaderView.axaml.cs:114-121, 697`
  - **Detalle:** Sliders de tipografía/márgenes guardan SQLite y repaginan en UI en cada tick; sliders TTS re-sintetizan en cada tick; `ReadingHost.SizeChanged` repagina sin debounce (y re-renderiza innecesariamente en Scroll); abrir menú contextual escanea disco síncronamente vía `TranslationModelDiscovery.DiscoverModels()`.
  - **Corrección:** Debounce en persistencia (~300 ms), resize (~100 ms) y respeak TTS (~250 ms); cachear o descubrir modelos en background.

- [ ] **`BOOK-15`** · **Medio** · *Bug/Implementación* — `EpubReaderView.axaml.cs:1616-1623`, `EpubReaderViewModel.cs:1806`, `JustifiedParagraphControl.cs:582-605`
  - **Detalle:** `CollectBlockHighlights` calcula índices usando `ExtractPlainText` (con `.Trim()`), mientras el render usa texto sin recortar, desplazando resaltados y búsqueda cuando hay espacios iniciales.
  - **Corrección:** Usar el mismo texto sin recortar en el cálculo de rangos.

- [ ] **`BOOK-16`** · **Medio** · *Bug/Implementación* — `EpubReaderView.axaml.cs:2218-2222`, `EpubReaderViewModel.cs:2407-2416`
  - **Detalle:** `TryFindSelectionForTts` no resta `jpc.PrefixLength` (p. ej. `"• "` en listas), omitiendo caracteres al leer desde selección.
  - **Corrección:** Pasar `Math.Max(0, jpc.SelectionStart - jpc.PrefixLength)`.

- [ ] **`BOOK-17`** · **Medio** · *Código muerto + Rendimiento* — `src/LupasReader/Views/EpubReaderView.axaml.cs:835-875` (`PopulateBlocksPanel`)
  - **Detalle:** `visibleIdx` se calcula en O(N²) y nunca se lee; `GetChapterBlockIndex` hace búsqueda lineal por bloque (O(N²)); `vm.Highlights.Any(...)` se evalúa dentro del bucle.
  - **Corrección:** Eliminar `visibleIdx`, extraer `hasChapterHighlights` fuera del bucle y usar índice/mapa O(1).

- [ ] **`BOOK-18`** · **Medio** · *Dispose + Rendimiento* — `src/LupasReader/Views/EpubReaderView.axaml.cs:100, 462-472, 498, 518, 646`
  - **Detalle:** `DetachedFromVisualTree` no detiene `_topHideTimer`/`_bottomHideTimer` ni limpia referencias a controles activos; `RenderBlocks` no limpia `_activeSelectionControl`; crea un `ContextMenu` nuevo por cada párrafo en vez de compartir uno.
  - **Corrección:** Detener timers, anular referencias en detach/`RenderBlocks` y reutilizar un único `ContextMenu`.

- [ ] **`BOOK-19`** · **Medio** · *Bug/Implementación* — `src/LupasReader/Views/EpubReaderView.axaml.cs:518-545, 570-585`
  - **Detalle:** `stb.Text?.Length ?? int.MaxValue` falla con `SelectableTextBlock` poblado por `Inlines` (`stb.Text` es `null`). Iniciar selección en `SelectableTextBlock` no limpia selecciones previas en otros controles.
  - **Corrección:** Calcular longitud desde `stb.Inlines` y limpiar selecciones ajenas en `PointerPressed`.

- [ ] **`BOOK-20`** · **Medio** · *Bug + Usabilidad* — `src/LupasReader/ViewModels/EpubReaderViewModel.cs:284-311, 336-380, 674-714`
  - **Detalle:** `JumpBack` y `NavigateToInternalTarget` no llaman `ScheduleSaveProgress()`; `LoadChapter` no cierra `IsFootnotePopupOpen` dejando popups antiguos abiertos.
  - **Corrección:** Guardar progreso al cambiar capítulo y poner `IsFootnotePopupOpen = false` en `LoadChapter`.

- [ ] **`BOOK-21`** · **Medio** · *Usabilidad/Fiabilidad* — `MainWindow.axaml.cs:1030-1037`, `EpubReaderView.axaml.cs:2110-2122`
  - **Detalle:** `Escape` no cierra Metadatos, Diccionario ni Traducción; pulsar `Escape` dentro de `SearchBox` cierra `TranslationPanel` en vez de `SearchBox`.
  - **Corrección:** Centralizar `TryCloseTransientOverlay()` por orden Z en `EpubReaderView` y hacer que `SearchBox` se cierre directamente.

- [ ] **`BOOK-22`** · **Medio** · *Logging + Try-Catch* — `EpubReaderViewModel.cs:856, 1868, 2251-2252`, `EpubReaderView.axaml.cs:787, 939, 1126, 1998`
  - **Detalle:** 7 bloques `catch { }` silenciosos en apertura de carpetas/URLs, decodificación de imágenes y disposición TTS.
  - **Corrección:** Registrar vía `LogService` y mostrar HUD en lanzamientos externos fallidos.

- [ ] **`BOOK-23`** · **Medio** · *Rendimiento* — `src/LupasReader/Controls/JustifiedParagraphControl.cs:582-625, 959`
  - **Detalle:** Asigna `new SolidColorBrush(...)` mutable en cada frame de `Render()` durante *dim-read* TTS y por cada span con estilo en `BuildTextAndStyleOverrides`.
  - **Corrección:** Cachear `ImmutableSolidColorBrush` y `FontFamily` monospace estático.

- [ ] **`BOOK-24`** · **Medio** · *Deuda arquitectónica (Mantenibilidad)* — `EpubReaderView.axaml.cs` (2.673 líneas), `EpubReaderViewModel.cs` (2.537 líneas)
  - **Detalle:** Clases monolíticas que mezclan renderizado, tablas, paginación, TTS, búsqueda, anotaciones, diccionario y 4 copias de drag/resize de paneles flotantes.
  - **Corrección:** Extraer `EpubBlockRenderer`, `FloatingPanelDragHelper`, `EpubTtsController`, `EpubSearchController` y `EpubAnnotationsController`.

### Bajo

- [ ] **`BOOK-25`** · **Bajo** · *Código muerto* — `src/LupasReader/ViewModels/EpubReaderViewModel.cs:954, 957, 1495-1512, 1968, 2227-2231`
  - **Detalle:** `DecreaseColumnWidth`, `IncreaseColumnWidth`, `PauseTtsIfSpeaking` sin llamadas; parámetro `restartIfPlaying` inerte en `ConfigureSleepTimer`; notificaciones `OnPropertyChanged` duplicadas.
  - **Corrección:** Eliminar miembros inertes y duplicados.

- [ ] **`BOOK-26`** · **Bajo** · *Bug + Usabilidad* — `src/LupasReader/Controls/JustifiedParagraphControl.cs:596-601`
  - **Detalle:** SmallCaps convierte `_fullText` con `ToUpperInvariant()`, alterando las mayúsculas copiadas al portapapeles y guardadas en subrayados.
  - **Corrección:** Preservar el casing original en `_fullText` y transformar solo el texto visual pasado a `CreateWordLayout`.

- [ ] **`BOOK-27`** · **Bajo** · *Usabilidad + i18n* — `JustifiedParagraphControl.cs:797`, `EpubReaderView.axaml:786-798`
  - **Detalle:** Falta selección por doble clic (palabra) y triple clic (párrafo) en `JustifiedParagraphControl`. El diálogo de metadatos de libros reutiliza claves de cómic (`comic.metaWriter`, `comic.metaPenciller`).
  - **Corrección:** Añadir soporte `ClickCount == 2/3` y claves `epub.meta*` apropiadas.

- [ ] **`BOOK-28`** · **Bajo** · *Usabilidad* — `src/LupasReader/Controls/JustifiedParagraphControl.cs:225, 903-909`
  - **Detalle:** El marcador lateral TTS se dibuja en `X = -13`, recortándose cuando `MarginLeft < 14` o dentro de contenedores con clip.
  - **Corrección:** Reservar margen mínimo o dibujar el indicador dentro del área visible.

---

## 11. Suite de Pruebas (`TEST`)

### Crítico

- [x] **`TEST-01`** · **Crítico** · *Concurrencia + Fiabilidad (27 / 245 tests fallando)* — `tests/LupasReader.Tests/TableLayoutTests.cs:17-27`, `EpubReaderViewModel.cs:221-224`, `ComicReaderTests.cs:2820, 2886, 2947`
  - **Detalle:** Al ejecutar `dotnet test --no-build` fallan **27 de 245 tests**:
    1. **14+ tests** (`InvalidOperationException: Call from invalid thread`): `[assembly: AvaloniaTestApplication(typeof(TableLayoutTestAppBuilder))]` inicializa `Dispatcher.UIThread` global en el hilo headless mientras los `[Fact]` concurrentes construyen `SolidColorBrush` en `EpubReaderViewModel` desde hilos worker.
    2. **5 `TableLayoutTests`** (`SqliteException: no such table: SessionTabs / LibraryItemTags`): jobs publicados en `Dispatcher.UIThread` por otros tests se ejecutan durante `ResetForUnitTests()` tras borrar las BDs temporales.
    3. **Contaminación de producción:** `TableLayoutTestAppBuilder` arranca el `App` real, abriendo `%AppData%\LupasReader\lupas_reader.db` y lanzando `PurgeOrphansNotInLibrary()`.
    4. **Fixtures ausentes:** `samples/sample.png` y `samples/ocr.png` no existen en el repo (`ComicReaderTests.cs:2820, 2886, 2947`), más 3 fallos de timing/aserción (`GuidedView`, `TypeAheadSelect`, `AddSelectedToLibraryInCollectionAsync`).
  - **Corrección:** Crear un `TestApplication` mínimo sin `AppDatabase` ni tareas de fondo; separar tests headless Avalonia en proyecto aparte (o desactivar paralelización / usar `ImmutableSolidColorBrush` en `EpubReaderViewModel`); generar imágenes sintéticas en los tests OCR/sample en lugar de depender de archivos ausentes.

### Medio

- [ ] **`TEST-02`** · **Medio** · *Fiabilidad (Brechas de cobertura)* — `tests/LupasReader.Tests/`
  - **Detalle:** Sin cobertura unitaria/headless para: `JustifiedParagraphControl` (composición, hit-testing, selección, silabeo, TTS), `EbookAnnotationRepository` (CRUD), orquestación TTS en `EpubReaderViewModel` (`AdvanceTtsFromCurrent`, pausa, sleep timer, `OnTtsSpeakCompleted`), `Fb2Parser`, `TextBookParser`, integración `DictionaryService` y paneles/barra de selección de `EpubReaderView`.
  - **Corrección:** Añadir tests específicos prioritariamente junto a cada corrección P0/P1.

---

## Anexo Transversal

### A. Resumen Consolidado de Código Muerto por Capa

| Capa / Archivo | Elementos sin uso |
|---|---|
| `Data/` | `AppDatabase.cs:18` (`Directory.CreateDirectory` dup.), `LibraryRepository.SetReadingState`, `LibraryRepository.GetCollectionSubtreeCounts`, `ThumbnailCacheRepository.DeleteForComic` |
| `Services/` | `ShortcutService.ResetSlot`, `App.axaml.cs:2` (`using`), `LogService.cs:1` (`using`), `UnsupportedOcrService`, `TranslationModelCatalog` (`target.spm`), `EpubHtmlParser.SplitInlinesAtCharIndex`, `StarDictDictionary._ifoPath`, `Fb2Parser.ParseElementBlocks` (`subToc`, `chapterIndex`), `TextBookParser.cs:84` ternario, `SherpaTtsService.cs:227` `_player.Stop()` dup. |
| `ViewModels/SettingsViewModel` | `HasActiveComic`, `IsComicTabSelected`, `Comic*`, `ApplyComicSetting`, `ResetComicImage`, `_libraryRepo`, `HasOcrModels`, `ThumbLayoutChanged`, `ReaderSettingsChanged` |
| `ViewModels/MainWindow & BatchExport & AudioExport` | `IsMaximized`, `BarsHidden`, `ToggleBarsVisibility`, `BatchExportViewModel._presetRepo`, `IsCompleted`, `HasError` (sin enlazar), `ShowSingleProgressOnly` |
| `LibraryViewModel` | `Cards`, `LibraryCollectionCardViewModel.{Open,Rename,Delete,PickCoverFromItem,ResetCoverToAuto}Command`, `LibraryCardViewModel.{ProgressFraction,IsRead,CopyPathCommand,SendToBatchExportCommand}` |
| `ExplorerViewModel` | `IsLoadingCover`, `PriorityScore`, `IsLoadingCovers`, `HasFiles`, `MoveFolderSelection` |
| `ReaderViewModel & ReaderView` | `CreateWriteableBitmap`, `CopySkBitmapToBuffer`/`CopyRawPixels` (solo 1 test), labels/background duplicados de efectos, `ResetEffectSlider`, `CanUseAutoCrop`, `SetProgressRatio`, `NightToggleRequested` |
| `EpubReaderViewModel & EpubReaderView` | `DecreaseColumnWidth`, `IncreaseColumnWidth`, `PauseTtsIfSpeaking`, parámetro `restartIfPlaying`, variable `visibleIdx` en `PopulateBlocksPanel` |

### B. Las 40 Claves de Localización Huérfanas (`src/LupasReader/Assets/Locales/*.json`)

Presentes en los 6 idiomas (`ca`, `en`, `es`, `fr`, `it`, `pt`) sin ninguna referencia en `.cs` ni `.axaml` (240 entradas muertas):

`bg.customHex`, `dialog.filterAll`, `epub.columnNarrower`, `epub.columnWider`, `epub.fontMono`, `epub.fontSans`, `epub.fontSerif`, `epub.highlightLightBrown`, `epub.resetTypography`, `err.imageProcessing`, `err.unknown`, `err.unsupported`, `err.workerExit`, `guided.panelLabel`, `hud.barsHidden`, `hud.barsShown`, `library.tagsAssigned`, `library.tagsExisting`, `menu.devtools`, `menu.file`, `menu.fullscreen`, `menu.quit`, `menu.view`, `plugins.downloadOcrModels`, `plugins.downloadVoiceEn`, `plugins.downloadVoiceEs`, `plugins.sectionTitle`, `sc.webtoonArrows`, `settings.dbClearExplorerCache`, `settings.dbExplorerCacheCleared`, `settings.secImageDefault`, `settings.secInterface`, `settings.secPreload`, `settings.secReading`, `settings.tabComic`, `settings.tabGlobal`, `tabs.close`, `thumbs.cols`, `translation.sourceLang`, `translation.targetLang`.

### C. Panorama de `catch { }` Vacíos y `async void`

El barrido estático inicial detectó **147 bloques `catch` vacíos** (incluyendo cancelaciones/disposes esperables y limpiezas best-effort de temporales) y **7 métodos `async void`** en todo `src/LupasReader`. Los **más críticos sin logging/protección** están detallados en `CORE-05`, `CORE-15`, `DATA-10`, `SRC-14`, `SRC-25`, `AI-21`, `EPUB-29`, `SHELL-06`, `SHELL-18`, `SHELL-19`, `LIB-04`, `LIB-06`, `EXPL-11`, `EXPL-14`, `COMIC-08`, `COMIC-20`, `BOOK-12` y `BOOK-22`.
