# Informe de Errores — LupasReader (`src/LupasReader`)

- **Fecha de auditoría:** 2026-12-29
- **Alcance:** 100 % de `src/LupasReader` (138 archivos; 59 067 LOC C#, 7 268 LOC AXAML).
- **Línea base:** Compilación limpia (`0` errores, `0` warnings en `src/LupasReader`, `21` warnings en `LupasReader.Tests`), `564/564` pruebas existentes en verde (`499` unitarias + `65` headless UI).
- **Verificación funcional:** Arranque y cierre real de `LupasReader.exe` (correcto, `ExitCode: 0`) + 17 *probes* automatizados en entorno aislado.
  - Se **descartó un falso positivo** detectado inicialmente en análisis estático (`ImageProcessingService` usando `SKAlphaType.Unpremul` como destino de `SKCanvas`), tras confirmar en ejecución que el backend raster de SkiaSharp en `Avalonia.Skia 11.2.3` dibuja correctamente sobre `Unpremul` (`ALL_ZERO=False`).
- **Uso:** Cada incidencia incluye casilla `[ ]` para ir marcando las correcciones (`[x]`).

### Leyenda

- **Criticidad:**
  - **Crítico:** Crash en arranque/runtime, corrupción de memoria nativa (*use-after-free* / *buffer overflow*), vulnerabilidad grave (Zip Slip), deadlock permanente, pérdida silenciosa de datos o rotura total de funcionalidad principal.
  - **Alto:** Corrupción de estado/datos persistidos, fugas nativas, *race conditions* reproducibles, inyección de argumentos, OOM ante archivos válidos/especiales o funcionalidad central inutilizable.
  - **Medio:** Fallos funcionales en flujos secundarios, edge cases de portabilidad/cultura/renderizado, fugas de eventos o inconsistencias de UI/estado.
  - **Bajo:** Defectos menores de UX, validación cosmética, fugas menores en caminos poco frecuentes o inconsistencias leves.
- **Verificación:**
  - `Verificado funcionalmente` — Reproducido en tiempo real contra `LupasReader.dll`.
  - `Confirmado por análisis estático` — Verificado directamente sobre líneas exactas del código fuente (con escenario reproducible descrito).

---

## Resumen de Errores por Temática × Criticidad

| Temática | Crítico | Alto | Medio | Bajo | Total |
| :--- | :---: | :---: | :---: | :---: | :---: |
| 1. Seguridad y Robustez de Archivos, Plataforma e IPC | 1 | 7 | 4 | 0 | **12** |
| 2. Persistencia, SQLite y Copias de Seguridad | 1 | 6 | 5 | 2 | **14** |
| 3. Fuentes de Cómics, Procesado de Imagen y Exportación | 1 | 4 | 8 | 4 | **17** |
| 4. IA Local: OCR, Traducción, TTS, Audio y Diccionarios | 1 | 5 | 8 | 2 | **16** |
| 5. Motor EPUB / eBooks | 4 | 7 | 9 | 1 | **21** |
| 6. Lector de Cómics, Efectos y Diálogos de Exportación | 1 | 6 | 7 | 2 | **16** |
| 7. Biblioteca y Explorador de Archivos | 1 | 5 | 8 | 3 | **17** |
| 8. Shell Principal, Pestañas, Ajustes, Atajos, Arranque y Estilos/Localización | 1 | 8 | 13 | 5 | **27** |
| **TOTAL** | **11** | **48** | **62** | **19** | **140** |

---

## 1. Seguridad y Robustez de Archivos, Plataforma e IPC

- [ ] **BUG-SEC-01** · [Crítico] · [Confirmado por análisis estático] — Zip Slip, bypass de validación y extracción sin límite en `TryExtractWithWindowsTarAsync`
  - **Ubicación:** `src/LupasReader/Services/PluginDownloadService.cs:685-787` (esp. L699-730)
  - **Descripción y causa raíz:** En Windows, cualquier archivo no-`.zip` (`.tar.bz2`, `.tar.gz`, `.tar.xz`, `.tar.zst`) se extrae con `tar.exe` presentando tres fallos encadenados: (1) `if (listExit == 0)` en L700 salta toda la validación de rutas y procede a ejecutar `tar.exe -xf` si `-tf` devuelve código distinto de 0; (2) `-tf` no inspecciona destinos de symlinks ni *hardlinks*, y `ValidateNoEscapingReparsePoints` se ejecuta **después** de `-xf` (TOCTOU symlink-then-write; además los *hardlinks* no tienen `FileAttributes.ReparsePoint`); (3) no aplica `MaxExtractEntryBytes` ni tope acumulado.
  - **Escenario de fallo:** Un mirror comprometido o MITM en la descarga de diccionarios dinámicos (FreeDict/Wiktionary, sin SHA-256 fijado) sirve un `.tar.zst` con un symlink `a -> ../../Roaming/Microsoft/Windows/Start Menu/Programs/Startup` seguido de `a/run.cmd`; `tar.exe -xf` escribe `run.cmd` fuera de `destDir`.
  - **Corrección:** Si `listExit != 0`, abortar inmediatamente. Reemplazar `tar.exe` por descompresión gestionada en streaming con `System.Formats.Tar.TarReader` aplicando límites por entrada y acumulado, sin crear symlinks ni hardlinks.

- [ ] **BUG-SEC-02** · [Alto] · [Confirmado por análisis estático] — Desbordamiento de entero con signo y de búfer nativo en `CopyBitmapToWindowsClipboard`
  - **Ubicación:** `src/LupasReader/Services/PlatformService.cs:196-246` (esp. L207-212)
  - **Descripción y causa raíz:** `int stride = w * 4; int pixelBytes = stride * h; nuint totalBytes = (nuint)(headerSize + pixelBytes);` se calculan en `int` de 32 bits sin comprobación de desbordamiento (`unchecked`).
  - **Escenario de fallo:** Copiar una imagen de altísima resolución cuya representación BGRA32 alcance o supere 2 GB hace que `pixelBytes` o `headerSize + pixelBytes` desborde a un valor negativo o pequeño positivo; `GlobalAlloc` reserva pocos bytes y `Buffer.MemoryCopy` corrompe memoria nativa (`AccessViolationException`).
  - **Corrección:** Calcular `stride`, `pixelBytes` y `total` en `long` y rechazar si `pixelBytes <= 0 || total > int.MaxValue`.

- [ ] **BUG-SEC-03** · [Alto] · [Confirmado por análisis estático] — Inyección de argumentos y entrecomillado roto en `PlatformService.ShowInFolder` (Windows)
  - **Ubicación:** `src/LupasReader/Services/PlatformService.cs:116, 135-141`
  - **Descripción y causa raíz:** La rama Windows interpola `filePath` directamente en `ProcessStartInfo.Arguments` con `UseShellExecute = true` (`$"\"{filePath}\""` y `$"/select,\"{filePath}\""`), en lugar de usar la API nativa de Shell o `ArgumentList`.
  - **Escenario de fallo:** Un directorio terminado en `\` (p. ej. `C:\`) escapa la comilla de cierre; una ruta importada desde un backup JSON que contenga `"` permite inyectar argumentos arbitrarios a `explorer.exe`.
  - **Corrección:** Usar P/Invoke a `SHOpenFolderAndSelectItems` para archivos y `UseShellExecute = false` + `ArgumentList` (con `Path.GetFullPath`) para carpetas.

- [ ] **BUG-SEC-04** · [Alto] · [Confirmado por análisis estático] — IPC `SingleInstanceService` sin `PipeOptions.CurrentUserOnly`, *fail-open* en Unix y DoS por backoff
  - **Ubicación:** `src/LupasReader/Services/SingleInstanceService.cs:33, 82, 105-118, 150-157, 169-182`
  - **Descripción y causa raíz:** (1) Ni servidor ni cliente especifican `PipeOptions.CurrentUserOnly`, y el nombre del pipe es determinista (`SHA256(UserName)[..12]`). (2) `IsSameUserConnection` captura `PlatformNotSupportedException` de `GetImpersonationUserName()` en Linux/macOS devolviendo `true` (*fail-open*). (3) Errores de cliente (`UnauthorizedAccessException`, `TimeoutException`, `InvalidDataException`) incrementan `consecutiveErrors` y suspenden el servidor hasta 4 s con el pipe cerrado.
  - **Escenario de fallo:** En Linux multiusuario, otro usuario local conecta al socket UDS del usuario víctima y le obliga a abrir archivos/enfocar la ventana; en Windows, conexiones repetidas no autorizadas provocan DoS del IPC.
  - **Corrección:** Pasar `PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly` en ambos extremos y separar errores de validación de cliente de fallos de infraestructura del servidor.

- [ ] **BUG-SEC-05** · [Alto] · [Confirmado por análisis estático] — Downgrade silencioso HTTPS → HTTP en redirecciones y `tag` sin sanitizar en `PluginDownloadService`
  - **Ubicación:** `src/LupasReader/Services/PluginDownloadService.cs:50-59, 74-80, 220-231, 482-487, 535-540`
  - **Descripción y causa raíz:** `RequireHttps(url)` solo valida la URL inicial, pero `SocketsHttpHandler` mantiene `AllowAutoRedirect = true` (que sigue redirecciones `302` de `https://` a `http://`) y nunca se comprueba `resp.RequestMessage?.RequestUri?.Scheme`. Además, `tag` de la API de GitHub se interpola sin `Uri.EscapeDataString` ni validación en la URL de Hugging Face (L220-230).
  - **Escenario de fallo:** Un mirror HTTPS redirige a HTTP y el diccionario (sin SHA-256) se descarga en texto plano; un `tag` con `..`, `?` o `#` altera la ruta de descarga.
  - **Corrección:** Verificar `RequireHttps(resp.RequestMessage?.RequestUri?.AbsoluteUri ?? url)` tras cada `GetAsync` (o deshabilitar auto-redirect y validar salto a salto). Validar y escapar `tag`.

- [ ] **BUG-SEC-06** · [Alto] · [Confirmado por análisis estático] — `PdfComicSource.ComputeRenderDpi` omite límite de píxeles por piso de 72 DPI → OOM
  - **Ubicación:** `src/LupasReader/Services/Sources/PdfComicSource.cs:85-89, 113-128`
  - **Descripción y causa raíz:** `Math.Max(72, (int)Math.Floor(2800f / maxDim * 72f))` (L124) anula el techo de `2800 px` para páginas mayores de `2800 pt`. Además, `DecodePageAsync` nunca comprueba `ComicSourceHelpers.IsWithinPixelLimits`.
  - **Escenario de fallo:** Un PDF válido de gran formato o malicioso (`/MediaBox [0 0 25000 25000]`) se renderiza a 72 DPI consumiendo ~2,5 GB por una sola página y causando OOM.
  - **Corrección:** Eliminar el piso de 72 DPI o especificar `Width`/`Height` explícitos en `RenderOptions` acotados a `2800 px` y validados contra `IsWithinPixelLimits`.

- [ ] **BUG-SEC-07** · [Alto] · [Confirmado por análisis estático] — Preasignación de `MemoryStream` con `Size` spoofeable en `SharpCompressComicSource` y `ReadBounded`
  - **Ubicación:** `src/LupasReader/Services/Sources/SharpCompressComicSource.cs:166-172`; `src/LupasReader/Services/Sources/ComicSourceHelpers.cs:165-199`
  - **Descripción y causa raíz:** `ReadEntryBytes` inicializa `new MemoryStream(initCap)` con `reader.Entry.Size` hasta `maxBytes` (256 MB) sin techo seguro de capacidad inicial; `ComicSourceHelpers.ReadBounded/ReadBoundedAsync` hace lo mismo con `src.Length` en streams seekable (además de ignorar `src.Position`).
  - **Escenario de fallo:** Un archivo RAR/7z/TAR de pocos KB con 20 entradas declarando `Size = 268_435_455` provoca 20 asignaciones consecutivas de 256 MB en el LOH (~5 GB), disparando GC extremo o OOM.
  - **Corrección:** Acotar `initCap` a `Math.Clamp(declaredSize, 4096, 4 * 1024 * 1024)` y en streams seekable usar `Math.Max(0, src.Length - src.Position)`.

- [ ] **BUG-SEC-08** · [Alto] · [Confirmado por análisis estático] — `FolderComicSource` lee `ComicInfo.xml` y páginas sin límite de tamaño
  - **Ubicación:** `src/LupasReader/Services/Sources/FolderComicSource.cs:31, 73`
  - **Descripción y causa raíz:** Usa `File.ReadAllBytes` y `File.ReadAllBytesAsync` directamente sin aplicar `ComicInfoParser.MaxXmlBytes` (1 MB) ni `ComicSourceHelpers.MaxPageBytes` (256 MB).
  - **Escenario de fallo:** Abrir una carpeta con un `ComicInfo.xml` o imagen de 1,5 GB lo carga completo en RAM antes de cualquier validación, provocando OOM.
  - **Corrección:** Abrir `FileStream` y leer mediante `ComicSourceHelpers.ReadBounded` / `ReadBoundedAsync`.

- [ ] **BUG-SEC-09** · [Medio] · [Confirmado por análisis estático] — Múltiples defectos de robustez en `PluginDownloadService` (captura de bucle, extracción parcial, bomba multi-entrada y pérdida en aplanado)
  - **Ubicación:** `src/LupasReader/Services/PluginDownloadService.cs:82-120, 143-176, 317-327, 610-633, 660-683, 789-811`
  - **Descripción y causa raíz:** (1) `Progress<string>` captura la variable de bucle mutable `i` (L317-323), mostrando índices erróneos (`[3/2]`). (2) Los diccionarios se extraen directamente sobre `dest`: si falla tras extraer `.ifo`, futuros intentos ven `.ifo` y omiten la descarga permanentemente. (3) `FlattenSingleNestedDictionaryFolder` borra `dest/foo` tras mover archivos desde `dest/foo/foo` a `dest/foo`. (4) `ExtractZipSafelyAsync` y `ExtractWithSharpCompressAsync` solo limitan por entrada, sin presupuesto acumulado total ni tope de entradas. (5) Al cancelar `RunProcessAsync`, `stdOutTask`/`stdErrTask` no se observan (`UnobservedTaskException`).
  - **Escenario de fallo:** Cancelar la descarga de un diccionario a mitad de extracción deja una instalación corrupta permanente; un ZIP pequeño con 500 entradas de 1 GB agota el disco.
  - **Corrección:** Copiar `int index = i + 1;` localmente; extraer a directorio temporal hermano y hacer `Directory.Move` atómico; llevar contador global `totalExtractedBytes` y límite de entradas; mover `sub` a nombre temporal antes de aplanar.

- [ ] **BUG-SEC-10** · [Medio] · [Confirmado por análisis estático] — `SingleInstanceService`: `Dispose()` libera `_cts` sin esperar a `_listenTask` y `ReadLineAsync` sin límite
  - **Ubicación:** `src/LupasReader/Services/SingleInstanceService.cs:126-128, 194-207`
  - **Descripción y causa raíz:** `_cts.Dispose()` se invoca inmediatamente tras `_cts.Cancel()` mientras `ListenLoopAsync` puede estar en `CreateLinkedTokenSource(ct)` (`ObjectDisposedException`). Además, `reader.ReadLineAsync` no limita longitud de línea.
  - **Escenario de fallo:** Cerrar la app mientras entra una conexión IPC dispara `ObjectDisposedException`; un cliente que envíe datos sin `\n` durante 10 s provoca asignación ilimitada en memoria.
  - **Corrección:** Esperar `_listenTask?.Wait(500)` antes de `_cts.Dispose()` y leer la línea con búfer acotado (p. ej. máx. 8 KB).

- [ ] **BUG-SEC-11** · [Medio] · [Confirmado por análisis estático] — `CbzExportService.SanitizeZipEntryPath` no sanea letras de unidad (`C:`), colons ni caracteres de control
  - **Ubicación:** `src/LupasReader/Services/CbzExportService.cs:17-33`
  - **Descripción y causa raíz:** Solo filtra segmentos `""`, `"."` y `".."`, preservando segmentos con `:`, streams alternativos NTFS (`page.jpg:stream`), `\0` y controles `\x00-\x1F`.
  - **Escenario de fallo:** Un archivo fuente con entrada `C:/Users/Public/pwn.jpg` produce una entrada homónima en el CBZ exportado (vector de Zip Slip para extractores simples en Windows y nombres no extraíbles en NTFS).
  - **Corrección:** Rechazar/sanear `Path.GetInvalidFileNameChars()`, segmentos con `:` o terminados en `.` y caracteres de control.

- [ ] **BUG-SEC-12** · [Medio] · [Confirmado por análisis estático] — Incompatibilidades multiplataforma y de formato binario en portapapeles (`PlatformService`)
  - **Ubicación:** `src/LupasReader/Services/PlatformService.cs:185, 377-396, 525-535, 599-606`
  - **Descripción y causa raíz:** (1) `CopyImageToClipboardAsync` solo publica `"PNG"` y omite `"image/png"`, rompiendo el pegado en Linux (X11/Wayland) y macOS. (2) `ParseFileNames` comprueba `raw[1] == 0` para detectar UTF-16LE, fallando con rutas CJK/cirílicas/griegas. (3) `CF_HDROP` con `fWide == 0` (ANSI `CP_ACP`) se decodifica como UTF-8. (4) `DibToSKBitmap` ignora `biClrUsed` en DIB de 24/32 bpp (tiene código muerto `bitCount <= 8`).
  - **Escenario de fallo:** Copiar una página en Linux y pegarla en GIMP/Firefox produce portapapeles vacío; pegar en Windows un DIB 32 bpp con `biClrUsed > 0` desplaza/corrompe la imagen.
  - **Corrección:** Publicar también `"image/png"`; usar `clipboard.GetDataAsync(DataFormats.Files)` de Avalonia; aplicar `clrUsed * 4` también cuando `bitCount` es 24/32.

---

## 2. Persistencia, SQLite y Copias de Seguridad

- [ ] **BUG-DAT-01** · [Crítico] · [Verificado funcionalmente] — Crash en arranque al migrar bases de datos previas (`IX_Library_CollectionId` / `ParentCollectionId`) y pérdida de índice
  - **Ubicación:** `src/LupasReader/Data/AppDatabase.cs:125-148, 255-266, 292-341`
  - **Descripción y causa raíz:** El lote SQL inicial ejecuta `CREATE INDEX IF NOT EXISTS IX_Library_CollectionId ON Library (CollectionId)` (L137) y `CREATE INDEX IF NOT EXISTS IX_LibraryCollections_ParentCollectionId` (L148) **antes** de que se ejecuten `EnsureColumnExists` (L262) y `MigrateLibraryCollectionsIfNeeded` (L265). Además, la migración recrea `LibraryCollections` (L324-325) sin recrear `IX_LibraryCollections_ParentCollectionId`.
  - **Evidencia funcional:** *Probe 2* — Al abrir una BD legacy con tabla `Library` sin `CollectionId`, el fallo de `CREATE INDEX` aborta el resto del lote DDL (dejando 11 tablas sin crear) y lanza `SqliteException: SQLite Error 1: 'no such table: SessionTabs'` en `AppDatabase.cs:265` (`EnsureColumnExists`), impidiendo arrancar la aplicación.
  - **Corrección:** Mover todos los `CREATE INDEX` sobre columnas migradas a una fase posterior a `EnsureColumnExists` y `MigrateLibraryCollectionsIfNeeded`.

- [ ] **BUG-DAT-02** · [Alto] · [Verificado funcionalmente] — `CompactDatabase()` y `ThumbnailCacheRepository.ClearAll()` ejecutan `wal_checkpoint(TRUNCATE)` **antes** de `VACUUM`
  - **Ubicación:** `src/LupasReader/Data/AppDatabase.cs:90-113`; `src/LupasReader/Data/ThumbnailCacheRepository.cs:76-80, 95-99`
  - **Descripción y causa raíz:** En modo WAL, `VACUUM` vuelca toda la BD compactada al archivo `-wal`. Al no ejecutar un `PRAGMA wal_checkpoint(TRUNCATE);` **después** de `VACUUM`, el `-wal` queda con tamaño similar a la BD completa. Lo mismo ocurre en `PurgeOrphansNotInLibrary(vacuum: true)`. Además, `SettingsViewModel` L1186-1188 ejecuta dos `VACUUM` seguidos al vaciar caché.
  - **Evidencia funcional:** *Probe 3* — Con 10 portadas de 120 KB, `CompactDatabase()` aumentó el tamaño total reportado de **`1,79 MB`** (WAL `1 837 552 B`) a **`2,68 MB`** (DB `1 384 448 B` + WAL `1 392 592 B`).
  - **Corrección:** Ejecutar `VACUUM; PRAGMA wal_checkpoint(TRUNCATE);` en los tres puntos y eliminar el `VACUUM` redundante de `ClearAll()`.

- [ ] **BUG-DAT-03** · [Alto] · [Verificado funcionalmente] — `LibraryBackupService` descarta silenciosamente `EndBlockIndex` en resaltados multi-bloque
  - **Ubicación:** `src/LupasReader/Services/LibraryBackupService.cs:68-78, 268-288, 689-709`
  - **Descripción y causa raíz:** `LibraryBackupHighlight` omite `EndBlockIndex`, y tanto `SELECT` (`BuildBackupData`) como `INSERT` (`InsertAnnotations`) lo ignoran, dejando que SQLite rellene `-1`.
  - **Evidencia funcional:** *Probe 5* — Tras exportar e importar con `replace: true` un resaltado multi-bloque `(BlockIndex=2..EndBlockIndex=5)`, se restauró como `(2..2)`, truncando/corrompiendo el subrayado.
  - **Corrección:** Añadir `public int EndBlockIndex { get; set; } = -1;` a `LibraryBackupHighlight` e incluirlo en el `SELECT` y el `INSERT`.

- [ ] **BUG-DAT-04** · [Alto] · [Verificado funcionalmente] — `ExplorerRepository.DeleteCoversInFolder` borra toda la tabla con ruta vacía y es insensible a mayúsculas en Linux
  - **Ubicación:** `src/LupasReader/Data/ExplorerRepository.cs:147-166, 260-268`
  - **Descripción y causa raíz:** `NormalizeFolder("")` devuelve `""` sin guarda; el método genera `prefix = "/%"` (Linux) o `"\\\\%"` (Windows). Además, `LIKE` en SQLite es case-insensitive por defecto para ASCII incluso en Linux (donde el filesystem es case-sensitive).
  - **Evidencia funcional:** *Probe 17* — En Windows, `DeleteCoversInFolder("")` eliminó la entrada UNC `\\nas\comics\a.cbz` (`deleted=1`). En Linux borraría **todas** las portadas cacheadas absolutas (`/%`) y colisionaría rutas como `/home/u/Comics` vs `/home/u/comics`.
  - **Corrección:** Retornar `0` si `string.IsNullOrEmpty(normalized)`. En Linux usar comparación case-sensitive (`GLOB` escapado o rango `>= prefixStart AND < prefixEnd`).

- [ ] **BUG-DAT-05** · [Alto] · [Verificado funcionalmente] — `LibraryRepository.MoveCollection` permite colecciones huérfanas, carece de transacción y traga errores SQLite
  - **Ubicación:** `src/LupasReader/Data/LibraryRepository.cs:533-575, 577-596`
  - **Descripción y causa raíz:** No comprueba `parentMap.ContainsKey(newParentCollectionId.Value)`, ejecuta `SELECT` y `UPDATE` fuera de transacción (TOCTOU permitiendo ciclos concurrentes), y su `catch (SqliteException)` (igual en `RenameCollection`) devuelve `false` ocultando `SQLITE_BUSY`/`SQLITE_IOERR`/`SQLITE_CORRUPT`.
  - **Evidencia funcional:** *Probe 7* — `MoveCollection(col.Id, 999999)` devolvió `moved=True` y dejó `ParentCollectionId=999999`, desapareciendo la colección (y su subárbol) de la jerarquía visible.
  - **Corrección:** Envolver lectura + validación + `UPDATE` en `BEGIN IMMEDIATE`, verificar existencia del padre y filtrar el `catch` a `ex.SqliteErrorCode == 19` (logueando el resto).

- [ ] **BUG-DAT-06** · [Alto] · [Confirmado por análisis estático] — `LibraryRepository.GetAll()` duplica llamadas síncronas `Directory.Exists()` con el reader SQLite abierto
  - **Ubicación:** `src/LupasReader/Data/LibraryRepository.cs:29-55, 99-131` (L45, L49-52, L119)
  - **Descripción y causa raíz:** Al mover `ComputeTitle` fuera del bucle (L51-52) se olvidó desactivarlo en `ReadLibraryEntry` (L119) y no se cerró `conn` antes de la segunda pasada.
  - **Escenario de fallo:** En una biblioteca de 1 000 cómics (especialmente en unidades NAS/SMB), realiza 2 000 syscalls `Directory.Exists`, la mitad con el `SqliteDataReader` abierto.
  - **Corrección:** Añadir parámetro `bool computeTitle = true` (pasando `false` en `GetAll()`), cerrar `conn` antes de calcular títulos (o persistir `IsDirectory` en `Library`).

- [ ] **BUG-DAT-07** · [Alto] · [Confirmado por análisis estático] — Carrera TOCTOU en ruta canónica permite duplicados por casing en Windows y filas zombi en `SaveEbookSettings`
  - **Ubicación:** `src/LupasReader/Data/LibraryRepository.cs:163-206, 250-279`; `src/LupasReader/Data/ThumbnailCacheRepository.cs:28-59`; `src/LupasReader/Data/AppDatabase.cs:126, 173`
  - **Descripción y causa raíz:** `TouchOpened`, `UpdateProgress` y `SaveThumbnail` llaman a `ResolveCanonicalLibraryPath` **fuera de transacción** sobre PKs `BINARY`. `SaveEbookSettings` además hace `INSERT` con `TotalPages=0` si el `UPDATE` afecta 0 filas (reinsertando libros borrados durante el debounce de 300 ms). `ResolveCanonicalThumbnailPath` (L50-56) cae a consultar `ThumbnailCache` cuando encuentra coincidencia exacta en `Library`.
  - **Escenario de fallo:** Dos hilos actualizando `C:\Comics\A.cbz` y `c:\comics\a.cbz` crean dos filas duplicadas en `Library`; borrar un EPUB tras cambiar una opción reinserta una fila rota con `TotalPages=0`.
  - **Corrección:** Envolver resolución + upsert en `BEGIN IMMEDIATE`, eliminar el fallback `INSERT` en `SaveEbookSettings` y corregir la condición de `ResolveCanonicalThumbnailPath`.

- [ ] **BUG-DAT-08** · [Medio] · [Verificado funcionalmente] — `SettingsRepository.Load()` parsea enteros con `CultureInfo.CurrentCulture` (falla en 57 culturas ICU)
  - **Ubicación:** `src/LupasReader/Data/SettingsRepository.cs:31-170` (esp. `WindowX`, `WindowY`, `TtsRate`, `TtsPitch`, `OcrTts*`)
  - **Descripción y causa raíz:** `Set()`/`SaveAll()` serializan enteros con `CultureInfo.InvariantCulture` (guion ASCII `'-'`), pero `Load()` usa >30 llamadas a `int.TryParse(v, out ...)` sin `InvariantCulture`.
  - **Evidencia funcional:** *Probe 6* — En `.NET 10`, `int.TryParse("-1920", out _)` falla en **57 culturas ICU** (p. ej. `ar` y variantes regionales; nota: en `sv-SE` sí parsea con `-` ASCII en esta build, pero resetea valores negativos en esas 57 culturas).
  - **Corrección:** Introducir `TryGetInt(string v, out int r) => int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out r);` y usarlo en todo `Load()`.

- [ ] **BUG-DAT-09** · [Medio] · [Confirmado por análisis estático] — `Remove`, `RemoveMany` y `DeleteCollectionWithContents` dejan etiquetas huérfanas en `LibraryTags`
  - **Ubicación:** `src/LupasReader/Data/LibraryRepository.cs:281-344, 718-770`
  - **Descripción y causa raíz:** A diferencia de `SetItemTags` (L863) y `RemoveTagFromItems` (L908), estas tres rutas borran de `LibraryItemTags` sin llamar a `CleanupOrphanTags(conn, tx)`.
  - **Escenario de fallo:** Al eliminar el último cómic con `"manga"` y luego etiquetar otro como `"Manga"`, `FindTagId` (`COLLATE NOCASE`) reutiliza el `Id` huérfano imponiendo el casing antiguo `"manga"`.
  - **Corrección:** Invocar `CleanupOrphanTags(conn, tx)` antes de `tx.Commit()` en los tres métodos.

- [ ] **BUG-DAT-10** · [Medio] · [Confirmado por análisis estático] — `LibraryRepository.CreateCollection`: `HasCustomCover` incorrecto, carrera TOCTOU y sin validar `parentCollectionId`
  - **Ubicación:** `src/LupasReader/Data/LibraryRepository.cs:475-531` (L499-507)
  - **Descripción y causa raíz:** Al retornar una colección ya existente carga `CustomCoverBytes` pero deja `HasCustomCover = false`; ejecuta check-then-insert fuera de transacción (choca contra `UX_LibraryCollections_Parent_Name`); no valida que `parentCollectionId` exista.
  - **Escenario de fallo:** Re-invocar `CreateCollection` sobre una colección con portada custom devuelve `HasCustomCover == false`, ocultando la portada en la UI.
  - **Corrección:** Envolver en `BEGIN IMMEDIATE`, validar existencia de `parentCollectionId` y asignar `HasCustomCover = !r.IsDBNull(2)`.

- [ ] **BUG-DAT-11** · [Medio] · [Confirmado por análisis estático] — Carrera de datos en `ExplorerRepository._upsertsSincePrune`
  - **Ubicación:** `src/LupasReader/Data/ExplorerRepository.cs:18, 96-100`
  - **Descripción y causa raíz:** `++_upsertsSincePrune` y su reset ocurren sin sincronización entre workers paralelos de portadas y antes de `tx.Commit()`.
  - **Escenario de fallo:** Varios hilos disparan podas `PruneExcessCoversCore` simultáneas o resetean el contador aunque la transacción falle.
  - **Corrección:** Mover tras `tx.Commit()` usando `Interlocked.Increment` + `Interlocked.CompareExchange`.

- [ ] **BUG-DAT-12** · [Medio] · [Confirmado por análisis estático] — `LibraryBackupService`: sobrescritura de portadas en *merge*, duplicación de anotaciones y validación insuficiente
  - **Ubicación:** `src/LupasReader/Services/LibraryBackupService.cs:301-355, 448-462, 487, 655-709`
  - **Descripción y causa raíz:** (1) En modo `replace: false`, `UPDATE LibraryCollections SET CustomCoverBlob = ...` se ejecuta incondicionalmente sobre colecciones reutilizadas. (2) Se duplican anotaciones de archivos que no están en `Library`. (3) `ReadBackup` lee todo con `File.ReadAllText`, parsea dos veces y no valida `ColorHex`, rangos ni tamaño de `CustomCoverBytes`.
  - **Escenario de fallo:** Combinar un backup antiguo (`replace: false`) reemplaza las portadas actuales de colecciones existentes con las del backup.
  - **Corrección:** En modo *merge*, actualizar `CustomCoverBlob` solo si la colección es nueva o `IS NULL`; validar `ColorHex`, enteros negativos y límites de tamaño; usar streaming JSON.

- [ ] **BUG-DAT-13** · [Bajo] · [Confirmado por análisis estático] — `EffectPresetRepository.Save()` devuelve casing divergente en `ON CONFLICT`
  - **Ubicación:** `src/LupasReader/Data/EffectPresetRepository.cs:49-74`
  - **Descripción y causa raíz:** `ON CONFLICT(Name) DO UPDATE` conserva el `Name` antiguo en SQLite pero retorna `trimmed`.
  - **Escenario de fallo:** Guardar `"manga"` sobre `"Manga"` muestra `"manga"` en la UI hasta recargar, momento en que vuelve a `"Manga"`.
  - **Corrección:** Usar `ON CONFLICT(Name) DO UPDATE SET Name = excluded.Name, ... RETURNING Id, Name;`.

- [ ] **BUG-DAT-14** · [Bajo] · [Confirmado por análisis estático] — `ExplorerRepository.UpsertBookmark` sin validación de ruta vacía ni `RETURNING`
  - **Ubicación:** `src/LupasReader/Data/ExplorerRepository.cs:211-230`
  - **Descripción y causa raíz:** Permite insertar `FolderPath = ""`, separa `INSERT` y `SELECT` fuera de transacción y no verifica el retorno `bool` de `r.Read()`.
  - **Escenario de fallo:** Un borrado concurrente entre `INSERT` y `SELECT` lanza `InvalidOperationException`.
  - **Corrección:** Añadir `ArgumentException.ThrowIfNullOrWhiteSpace(folderPath)` y usar `INSERT ... RETURNING ...` comprobando `r.Read()`.

---

## 3. Fuentes de Cómics, Procesado de Imagen y Exportación

- [ ] **BUG-SRC-01** · [Crítico] · [Confirmado por análisis estático] — Deadlock permanente en `SharpCompressComicSource.GetPageBytesAsync` para archivos sólidos
  - **Ubicación:** `src/LupasReader/Services/Sources/SharpCompressComicSource.cs:221-223, 327-360`
  - **Descripción y causa raíz:** Varios llamadores concurrentes comparten un `TaskCompletionSource<byte[]?>` en `_solidWaiters[index]`. Si el hilo A acierta en `_solidCache.TryGetValue` (L341), `_evictedSolidPages` (L346) o `_bgFinished || _disposed` (L351), ejecuta `_solidWaiters.TryRemove(index, out _)` **sin completar** el `TCS` eliminado.
  - **Escenario de fallo:** El hilo 2 espera `await waiter.Task.WaitAsync(ct)` con `CancellationToken.None`; `StoreSolidPage`, `_bgFinished` y `Dispose()` ya no encuentran el `TCS`. El hilo 2 queda bloqueado para siempre (y retiene un permiso de `_loadGate` en `PageCacheManager`).
  - **Corrección:** Completar siempre `removedTcs.TrySetResult(cached)` (o `null`) al extraer de `_solidWaiters` y usar `TryRemove(new KeyValuePair<...>(index, waiter))`.

- [ ] **BUG-SRC-02** · [Alto] · [Confirmado por análisis estático] — Corrupción de contabilidad de caché y fuga post-`Dispose` en `SharpCompressComicSource.StoreSolidPage`
  - **Ubicación:** `src/LupasReader/Services/Sources/SharpCompressComicSource.cs:239-258, 452-490`
  - **Descripción y causa raíz:** Sobrescribir `_solidCache[pageIndex] = bytes` suma `bytes.Length` sin restar el tamaño previo ni evitar entradas duplicadas en `_solidCacheOrder`. Además, `StoreSolidPage` no sincroniza con `TryFinalizeDispose()`, pudiendo reinsertar un `byte[]` tras limpiar `_solidCache` en `Dispose()`.
  - **Escenario de fallo:** `_solidCacheBytes` queda inflado permanentemente provocando expulsiones constantes; cerrar una pestaña durante lectura sólida retiene buffers en memoria.
  - **Corrección:** Sincronizar caché y `TryFinalizeDispose` con un lock ligero dedicado y restar el tamaño previo al sobrescribir una clave existente.

- [ ] **BUG-SRC-03** · [Alto] · [Confirmado por análisis estático] — Páginas perdidas (`null` permanente) en `SharpCompressComicSource` ante rutas que difieren solo en mayúsculas o duplicadas
  - **Ubicación:** `src/LupasReader/Services/Sources/SharpCompressComicSource.cs:86-100, 216, 277`
  - **Descripción y causa raíz:** `_relToIndex` usa `StringComparer.OrdinalIgnoreCase` y sobrescribe `_relToIndex[rel] = i;` (L98). En no-sólidos, `_entriesByKey.TryAdd` descarta duplicados.
  - **Escenario de fallo:** Un `.cbr`/`.cb7`/`.cbt` creado en Linux con `Ch1/01.jpg` y `ch1/01.jpg` lista 2 páginas pero en modo sólido la página 0 queda permanentemente en blanco (`null`).
  - **Corrección:** En sólidos mapear `string → Queue<int>` (o clave `Ordinal` + ocurrencia); en no-sólidos guardar `IArchiveEntry[] _pageEntries` indexado por `index`.

- [ ] **BUG-SRC-04** · [Alto] · [Confirmado por análisis estático] — Tareas `inFlight` huérfanas al fallar o cancelar `PdfExportService.ExportAsync`
  - **Ubicación:** `src/LupasReader/Services/PdfExportService.cs:78-184`
  - **Descripción y causa raíz:** Si falla o se cancela una iteración, el `catch` borra `tmpPath` y relanza **sin cancelar ni esperar** a las otras `threads - 1` tareas aún en vuelo.
  - **Escenario de fallo:** Al cancelar una exportación con 8 hilos, el llamador hace `source.Dispose()` mientras 7 tareas siguen llamando a `source.GetPageBytesAsync` y `ProcessForExportBitmap` (use-after-dispose y `UnobservedTaskException`).
  - **Corrección:** Usar `linkedCts = CreateLinkedTokenSource(ct)` y en `catch`/`finally` cancelar y esperar `await Task.WhenAll(inFlight)` absorbiendo excepciones secundarias.

- [ ] **BUG-SRC-05** · [Alto] · [Verificado funcionalmente] — `EpubExportService.BuildOpf` genera OPF inválido frente a EPUB 3.0 (`opf:role` y prefijo `xmlns:opf`)
  - **Ubicación:** `src/LupasReader/Services/EpubExportService.cs:259-261, 285-288, 324-334`
  - **Descripción y causa raíz:** Declara `version="3.0"` pero emite atributos EPUB 2 `opf:role="aut"`/`"art"` en `<dc:creator>` (eliminados en EPUB 3.0). Además, `pkg` y `opf` comparten el mismo URI sin `xmlns="..."` por defecto, prefijando todos los elementos como `<opf:package>`, `<opf:metadata>`, etc.
  - **Evidencia funcional:** *Probe 11* — Confirmado: `hasOpfPrefix=True, hasOpfRole=True`.
  - **Corrección:** Eliminar `xmlns:opf` y `opf:role`, usando `id="creator-aut"` + `<meta refines="#creator-aut" property="role" scheme="marc:relators">aut</meta>`.

- [ ] **BUG-SRC-06** · [Medio] · [Verificado funcionalmente] — `CbzExportService` sobrescribe el archivo destino con un CBZ vacío (0 páginas) si todas las páginas fallan
  - **Ubicación:** `src/LupasReader/Services/CbzExportService.cs:111-162`
  - **Descripción y causa raíz:** A diferencia de `EpubExportService` y `PdfExportService`, no verifica que se haya escrito al menos una página válida antes de `File.Move(tmpPath, options.OutputPath, overwrite: true)`.
  - **Evidencia funcional:** *Probe 12* — Sobre un destino válido preexistente (`existing.cbz`) exportando una fuente con 1 imagen corrupta, se sobrescribió con un CBZ de **`0` entradas**.
  - **Corrección:** Contar `written` con `Interlocked.Increment` y lanzar `InvalidOperationException` si `written == 0` antes de mover.

- [ ] **BUG-SRC-07** · [Medio] · [Confirmado por análisis estático] — `EpubExportService.BuildPageXhtml` rompe `height: 100%` y falta saneamiento de caracteres de control XML
  - **Ubicación:** `src/LupasReader/Services/EpubExportService.cs:222-250, 252-335`
  - **Descripción y causa raíz:** `<body><div><img/></div></body>` tiene `div` con `height: auto`, anulando `img { height: 100%; }`. `BuildNavXhtml` y `BuildOpf` no filtran caracteres ilegales XML 1.0 (`\x00-\x08`, `\x0B`, `\x0C`, `\x0E-\x1F`).
  - **Escenario de fallo:** Un `ComicInfo.xml` con `\x1F` o `\x0B` hace fallar `BuildOpf` con `ArgumentException` tras procesar todo el libro; lectores fixed-layout recortan/descuadran imágenes.
  - **Corrección:** Añadir `div` a la regla CSS `width:100%;height:100%` y filtrar strings con `XmlConvert.IsXmlChar`.

- [ ] **BUG-SRC-08** · [Medio] · [Confirmado por análisis estático] — `PdfExportService` supera el límite de `14400 pt` de PDF 1.4 en páginas Webtoon largas
  - **Ubicación:** `src/LupasReader/Services/PdfExportService.cs:121, 139-145`
  - **Descripción y causa raíz:** Emite `%PDF-1.4` con `/MediaBox [0 0 {Width} {Height}]` a `1 px = 1 pt`, mientras `MaxImageDimension` permite hasta `20000 px`.
  - **Escenario de fallo:** Exportar una tira Webtoon de `800×18000 px` genera un PDF fuera de estándar que Acrobat/visores estrictos recortan o rechazan.
  - **Corrección:** Escalar `/MediaBox` y matriz `cm` para no exceder `14400`, o usar `%PDF-1.6` con `/UserUnit`.

- [ ] **BUG-SRC-09** · [Medio] · [Verificado funcionalmente] — `NaturalSortComparer` ordena mal dígitos Unicode de ancho completo (`０`-`９`)
  - **Ubicación:** `src/LupasReader/Services/Sources/NaturalSortComparer.cs:20-51`
  - **Descripción y causa raíz:** Detecta dígitos con `char.IsDigit` (Unicode), pero salta ceros iniciales solo comparando ASCII `'0'` y compara dígitos por code unit UTF-16 en vez de `CharUnicodeInfo.GetDecimalDigitValue`.
  - **Evidencia funcional:** *Probe 8* — `'第０１話.jpg' vs '第２話.jpg'` devolvió **`1`** (cap. 1 después de cap. 2) y `'page9.jpg' vs 'page１.jpg'` devolvió **`-65240`** (pág. 9 antes de pág. 1).
  - **Corrección:** Usar `CharUnicodeInfo.GetDecimalDigitValue` en el salto de ceros y comparación numérica, o restringir a `char.IsAsciiDigit`.

- [ ] **BUG-SRC-10** · [Medio] · [Confirmado por análisis estático] — `ImageProcessingService.ApplyAutoCrop`: `IndexOutOfRangeException` si falla `Copy(Bgra8888)` y retorno `null` en `Copy()`
  - **Ubicación:** `src/LupasReader/Services/ImageProcessingService.cs:96-111, 149, 536`
  - **Descripción y causa raíz:** Si `source.Copy(SKColorType.Bgra8888)` devuelve `null` en una imagen `Gray8`/`Rgb565`, `src = srcConverted ?? source` indexa con `stride = sw * 4` sobre 1–2 bytes/píxel. Además, L102/L149/L536 pueden retornar `null` violando el tipo `SKBitmap` no-nullable.
  - **Escenario de fallo:** Bajo presión de memoria con páginas `Gray8`/`Rgb565`, `ApplyAutoCrop` lanza `IndexOutOfRangeException`.
  - **Corrección:** Retornar `source.Copy() ?? new SKBitmap()` si `srcConverted is null` y usar `src.RowBytes` en lugar de `sw * 4`.

- [ ] **BUG-SRC-11** · [Medio] · [Confirmado por análisis estático] — `ApplyConvolveSharp` viola la invariante premultiplicada (`RGB <= A`) y la exportación JPEG no compone transparencias sobre blanco
  - **Ubicación:** `src/LupasReader/Services/ImageProcessingService.cs:186-189, 322-338, 532-575`; `src/LupasReader/Services/PdfExportService.cs:247-249`
  - **Descripción y causa raíz:** La convolución de nitidez limita B/G/R a `[0, 255]` sin acotar a `A` en bitmaps `Premul`, pudiendo desbordar la des-premultiplicación en `PdfExportService`. `ProcessForExport` y `CreateCoverJpeg` codifican a JPEG directamente bitmaps con canal alfa.
  - **Escenario de fallo:** Exportar PNG transparentes a JPEG genera fondos negros sólidos; aplicar `Sharp > 0` sobre bordes semitransparentes produce halos corruptos.
  - **Corrección:** En `Premul`, limitar cada canal a `[0, a]`; componer sobre `SKColors.White` antes de codificar a JPEG; añadir `Math.Min(255, ...)` en `PdfExportService.cs:247-249`.

- [ ] **BUG-SRC-12** · [Medio] · [Confirmado por análisis estático] — `FolderComicSource` falla en directorios raíz (`C:\`, `/`) y pierde `ComicInfo.xml` en Linux por casing
  - **Ubicación:** `src/LupasReader/Services/Sources/FolderComicSource.cs:23, 25`
  - **Descripción y causa raíz:** `folderPath.TrimEnd(...)` convierte `"C:\\"` en `"C:"` (directorio actual de la unidad) y `"/"` en `""` (`ArgumentException`). `EnumerateFiles(..., "ComicInfo.xml")` es case-sensitive en Linux.
  - **Escenario de fallo:** Abrir `E:\` lee el CWD de `E:`; abrir una carpeta con `comicinfo.xml` en Linux ignora los metadatos.
  - **Corrección:** Usar `Path.TrimEndingDirectorySeparator` y `new EnumerationOptions { MatchCasing = MatchCasing.CaseInsensitive }`.

- [ ] **BUG-SRC-13** · [Medio] · [Confirmado por análisis estático] — `SharpCompressComicSource` y `ZipComicSource` no detectan `ComicInfo.xml` en Linux/macOS con separador `\`
  - **Ubicación:** `src/LupasReader/Services/Sources/SharpCompressComicSource.cs:54-57`; `src/LupasReader/Services/Sources/ZipComicSource.cs:38-40`
  - **Descripción y causa raíz:** Usan `Path.GetFileName(e.Key)` / `entry.Name` sin normalizar `\` a `/` (en Unix `\` es parte del nombre de archivo).
  - **Escenario de fallo:** Abrir en Linux un `.cbr`/`.cb7`/`.cbz` empaquetado en Windows con `Subcarpeta\ComicInfo.xml` omite silenciosamente los metadatos.
  - **Corrección:** Usar `ComicSourceHelpers.GetFileName(ComicSourceHelpers.NormalizeRelativePath(key))`.

- [ ] **BUG-SRC-14** · [Bajo] · [Verificado funcionalmente] — `ComicInfoParser` acepta años centinela inválidos (`<Year>-1</Year>`, `0`)
  - **Ubicación:** `src/LupasReader/Services/ComicInfoParser.cs:108`; impacto en `src/LupasReader/Services/EpubExportService.cs:292`
  - **Descripción y causa raíz:** `int.TryParse` no valida rango positivo; en el estándar ComicRack, `-1` significa "no especificado".
  - **Evidencia funcional:** *Probe 11* — Un `ComicInfo.xml` con `<Year>-1</Year>` generó `<dc:date>-1</dc:date>` en el OPF del EPUB exportado (`hasNegYear=True`).
  - **Corrección:** Validar `y is >= 1 and <= 9999`.

- [ ] **BUG-SRC-15** · [Bajo] · [Verificado funcionalmente] — `ComicPanelDetectorService.RenderGrayscale` no limpia el lienzo a blanco (afecta a paneles oscuros con márgenes transparentes)
  - **Ubicación:** `src/LupasReader/Services/ComicPanelDetectorService.cs:222-240`
  - **Descripción y causa raíz:** Rasteriza sobre un `SKBitmap` `Premul` inicializado a `(0,0,0,0)` sin `canvas.Clear(SKColors.White)`. *Nota de verificación:* En el *Probe 13* con paneles **claros** sobre transparente siguió detectando 2 paneles correctamente, pero el defecto sigue presente para páginas oscuras/nocturnas con márgenes transparentes (donde ambos se evalúan como luminancia `0`).
  - **Escenario de fallo:** En cómics digitales PNG/WebP oscuros con calles transparentes, el detector confunde los bordes con contenido oscuro y no separa viñetas.
  - **Corrección:** Añadir `canvas.Clear(SKColors.White);` antes de `canvas.DrawImage(...)`.

- [ ] **BUG-SRC-16** · [Bajo] · [Confirmado por análisis estático] — `SharpCompressComicSource.WaitForMetadataAsync` traga `OperationCanceledException` del caller
  - **Ubicación:** `src/LupasReader/Services/Sources/SharpCompressComicSource.cs:407-420`
  - **Descripción y causa raíz:** El filtro `when (ex is OperationCanceledException or TimeoutException)` absorbe la cancelación explícita del `CancellationToken` del llamador igual que un timeout de 30 s.
  - **Escenario de fallo:** Cancelar una exportación mientras espera metadatos de un RAR sólido continúa ejecutando `ExportAsync` y creando el temporal.
  - **Corrección:** Capturar solo `TimeoutException` o `OperationCanceledException when !ct.IsCancellationRequested`.

- [ ] **BUG-SRC-17** · [Bajo] · [Confirmado por análisis estático] — `PageCacheManager` no asocia flags de procesado a `_processedBitmaps` e inconsistencia en `IsDisposed`
  - **Ubicación:** `src/LupasReader/Services/PageCacheManager.cs:70-71, 124, 183-187`
  - **Descripción y causa raíz:** `_processedBitmaps` se indexa solo por `index` (sin `autoLevels`/`autoCrop`), y si `IsDisposed` cambia a `true` justo tras almacenar `procBmp`, devuelve `procBmp` en lugar de liberar y devolver `null`.
  - **Escenario de fallo:** Llamadas concurrentes con distintos flags o cierre de pestaña durante procesado entregan un bitmap erróneo o vivo desde un caché ya dispuesto.
  - **Corrección:** Guardar `(Bitmap, AutoLevels, AutoCrop)` y liberar ambas refs retornando `null` cuando `IsDisposed`.

---

## 4. IA Local: OCR, Traducción, TTS, Audio y Diccionarios

- [ ] **BUG-AI-01** · [Crítico] · [Confirmado por análisis estático] — *Use-After-Free* nativo en `OnnxOcrService.RunWithTimeout` / `TryRunWithTimeout` al vencer timeout
  - **Ubicación:** `src/LupasReader/Services/Ocr/OnnxOcrService.cs:382-406, 417-460, 566, 834`
  - **Descripción y causa raíz:** `TryRunWithTimeout` ejecuta `Task.Run(() => session.Run(feeds))` sin adquirir un ref-count propio sobre `RefCountedSession<InferenceSession>`. Si expira `task.Wait(timeout)` (120 s), `RecognizeInternal` desenrolla y libera los leases mientras `session.Run` sigue corriendo en código nativo (`onnxruntime.dll`). Además ignora `CancellationToken`.
  - **Escenario de fallo:** Una inferencia lenta (>120 s) coincide con `RefreshModels()`, evicción LRU o `Dispose()`: `OrtSession*` se destruye bajo el hilo nativo → `AccessViolationException` y caída inmediata del proceso.
  - **Corrección:** Adquirir un `SessionLease` adicional propiedad de la tarea de `Run` (liberado en su `finally`) y pasar `RunOptions` con `Terminate = true` vinculado a `ct` + timeout.

- [ ] **BUG-AI-02** · [Alto] · [Confirmado por análisis estático] — Fuga nativa de `InferenceSession` en `OnnxSessionPool.Acquire` ante carrera con `Dispose()`
  - **Ubicación:** `src/LupasReader/Services/Ocr/OnnxOcrService.cs:130-156, 202-211`
  - **Descripción y causa raíz:** `newDet` y `newRec` se crean fuera de `_sync`, y al reentrar `ObjectDisposedException.ThrowIf(_disposed, this)` lanza antes de registrarlas en `orphans`, por lo que el `catch` nunca las dispone.
  - **Escenario de fallo:** Cerrar la app mientras el OCR carga `det-server` (~110 MB) + reconocedor (~12 MB) fuga ambas sesiones nativas.
  - **Corrección:** Rastrear `detAdopted`/`recAdopted` (o añadirlas a una lista de limpieza) y disponer toda sesión no adoptada en el `catch`.

- [ ] **BUG-AI-03** · [Alto] · [Confirmado por análisis estático] — `NullReferenceException` / `KeyNotFoundException` y detector erróneo en `OnnxSessionPool.Acquire`
  - **Ubicación:** `src/LupasReader/Services/Ocr/OnnxOcrService.cs:120-200, 231`
  - **Descripción y causa raíz:** Entre el primer y segundo `lock (_sync)` no se revalida que el elemento sin *miss* siga presente o coincida con `detPath`/`recPath` tras un `Refresh()` o evicción LRU concurrente.
  - **Escenario de fallo:** Ejecutar OCR en idioma `en` mientras Ajustes llama `RefreshModels()` o cambia de idioma provocando LRU eviction → `NullReferenceException` en L231 o `KeyNotFoundException` en L180.
  - **Corrección:** Revalidar `_detSession` y `_recSessions.ContainsKey(recPath)` en el segundo lock y reintentar en bucle acotado si cambiaron.

- [ ] **BUG-AI-04** · [Alto] · [Confirmado por análisis estático] — Carrera entre `SherpaTtsService.Speak()` y `OpenAlAudioPlayer.EnqueuePcm16()`: audio obsoleto y resaltado desincronizado
  - **Ubicación:** `src/LupasReader/Services/Epub/OpenAlAudioPlayer.cs:154-164, 215-260`; `src/LupasReader/Services/Epub/SherpaTtsService.cs:346-378, 439-456`
  - **Descripción y causa raíz:** `EnqueuePcm16` comprueba `ct.IsCancellationRequested` fuera de `lock (_sync)` (TOCTOU). Además `Speak()` llama `_player.Stop()` antes de adquirir `_pipelineGate`, y `EnsureOpen()` no limpia la cola si el dispositivo no cambió.
  - **Escenario de fallo:** Al saltar rápido al párrafo 2, un chunk cancelado del párrafo 1 entra al lock después de `Stop()`, se reproduce antes del párrafo 2 y desincroniza el resaltado de palabras.
  - **Corrección:** Comprobar `ct.IsCancellationRequested` **dentro** de `lock (_sync)` en `EnqueuePcm16` y ejecutar `_player.Stop()` tras adquirir `_pipelineGate`.

- [ ] **BUG-AI-05** · [Alto] · [Confirmado por análisis estático] — `Dispose()` prematuro de `_playCts` en `SherpaTtsService.CancelPlaybackLocked()` provoca `ObjectDisposedException`
  - **Ubicación:** `src/LupasReader/Services/Epub/SherpaTtsService.cs:358-361, 439, 464, 491, 515, 530-538, 768-776`
  - **Descripción y causa raíz:** El hilo cancelador llama `_playCts.Cancel()` y `_playCts.Dispose()` inmediatamente mientras `RunSpeakPipeline` y el productor siguen usando `ct = _playCts.Token` en `CreateLinkedTokenSource`, `_pipelineGate.Wait(ct)` y `WriteAsync`.
  - **Escenario de fallo:** Pulsar Stop o cambiar rápido de párrafo contamina `LastError` con `"Cannot access a disposed object"` y registra advertencias falsas.
  - **Corrección:** Transferir la propiedad del `CancellationTokenSource` a `RunSpeakPipeline` para disponerlo en su `finally`.

- [ ] **BUG-AI-06** · [Alto] · [Confirmado por análisis estático] — Finalizador de `OpenAlAudioPlayer` accede a objeto manejado finalizable (`_alc`) y fuga buffers/dispositivo
  - **Ubicación:** `src/LupasReader/Services/Epub/OpenAlAudioPlayer.cs:468-505`
  - **Descripción y causa raíz:** Con `disposing == false`, llama a `_alc.DestroyContext`/`_alc.CloseDevice` sobre un wrapper manejado cuyo orden de finalización no está garantizado, y sin liberar los buffers pendientes (OpenAL impide cerrar el dispositivo si quedan buffers vivos).
  - **Escenario de fallo:** Un fallo parcial en inicialización o abandono sin `Dispose()` puede fallar en el finalizador o dejar abierto el dispositivo de audio nativo.
  - **Corrección:** Encapsular `Device*` y `Context*` en `SafeHandle` dedicados asegurando limpieza de buffers antes de `alcCloseDevice`.

- [ ] **BUG-AI-07** · [Medio] · [Confirmado por análisis estático] — Data race en `_paused` y política de timeout global en `OpenAlAudioPlayer.EnqueuePcm16()` que trunca audio en pausas
  - **Ubicación:** `src/LupasReader/Services/Epub/OpenAlAudioPlayer.cs:28, 219-273`
  - **Descripción y causa raíz:** `_paused` no es `volatile` y se lee sin lock en L266. `waitSw` mide tiempo total (reproducción + pausa), no solo pausa, descartando frases tras 30 s.
  - **Escenario de fallo:** Pausar la lectura Piper durante 1 minuto y reanudar: una o más frases han sido descartadas silenciosamente produciendo saltos en la narración.
  - **Corrección:** Leer `_paused` bajo lock/`volatile` y esperar mediante un evento/condición que despierte en `Resume()`, `Stop()` o `ct`.

- [ ] **BUG-AI-08** · [Medio] · [Confirmado por análisis estático] — Lectura fuera de límites en `OpenAlAudioPlayer.ParseNullTerminatedDeviceList(byte*)` ante lista vacía
  - **Ubicación:** `src/LupasReader/Services/Epub/OpenAlAudioPlayer.cs:75-87`
  - **Descripción y causa raíz:** El bucle evalúa `ptr[len] == 0 && ptr[len + 1] == 0` asumiendo al menos 2 bytes legibles; ante `""` (`\0` único), lee `ptr[1]` fuera del literal.
  - **Escenario de fallo:** Entorno sin dispositivos de audio (VM, RDP sin audio) puede leer hasta 64 KB de memoria adyacente o lanzar `AccessViolationException`.
  - **Corrección:** Añadir `if (ptr[0] == 0) return [];` antes del `while`.

- [ ] **BUG-AI-09** · [Medio] · [Confirmado por análisis estático] — Fuga determinista de `SKBitmap` en `WindowsOcrService.RecognizeAsync` si se cancela antes de arrancar `Task.Run`
  - **Ubicación:** `src/LupasReader/Services/Ocr/WindowsOcrService.cs:112-127`
  - **Descripción y causa raíz:** `var snapshot = bitmap.Copy();` se crea en el hilo llamador pero `using (snapshot)` está dentro de la lambda de `Task.Run(..., ct)`.
  - **Escenario de fallo:** Cancelar el token entre la copia y la ejecución del ThreadPool omite el `Dispose()` de `snapshot`.
  - **Corrección:** Mover a `using var snapshot = bitmap.Copy();` en el cuerpo de `RecognizeAsync`.

- [ ] **BUG-AI-10** · [Medio] · [Confirmado por análisis estático] — `WindowsTtsService`: omisión de `SVSFIsNotXML` y borrado de pares sustitutos UTF-16 válidos
  - **Ubicación:** `src/LupasReader/Services/Epub/TtsService.cs:283-285, 728-729, 910-911, 955-966, 1147-1163`
  - **Descripción y causa raíz:** Llamar `Speak(text, SvsFlagsAsync)` sin `SVSFIsNotXML (16)` activa autodetección XML en SAPI5. `IsValidXmlChar(char)` excluye `0xD800..0xDFFF`, borrando caracteres suplementarios (`U+10000+`, CJK Ext. B-F, emojis).
  - **Escenario de fallo:** Un libro técnico con `<div class="x">` o `List<string>` con pitch 0 falla en SAPI (`SPERR_XML_BAD_SYNTAX`) o desalinea el resaltado; emojis/CJK suplementarios desaparecen con pitch ≠ 0.
  - **Corrección:** Añadir `SvsfIsNotXml = 16` en L729/L911 y validar pares sustitutos (`char.IsHighSurrogate` + `char.IsLowSurrogate`).

- [ ] **BUG-AI-11** · [Medio] · [Confirmado por análisis estático] — `ObjectDisposedException` en el worker STA de `WindowsTtsService.InvokeOnWorker` tras timeout
  - **Ubicación:** `src/LupasReader/Services/Epub/TtsService.cs:433-468`
  - **Descripción y causa raíz:** `using var done = new ManualResetEventSlim(false)` se dispone al expirar `done.Wait(3s)` mientras la acción encolada todavía ejecutará `done.Set()` en su `finally`.
  - **Escenario de fallo:** Si SAPI tarda >3 s en `GetAudioOutputs()`, el worker STA lanza `ObjectDisposedException` segundos después.
  - **Corrección:** Sustituir `ManualResetEventSlim` por `TaskCompletionSource<T>(RunContinuationsAsynchronously)`.

- [ ] **BUG-AI-12** · [Medio] · [Confirmado por análisis estático] — Race condition y flag pegado en `_unloadRequested` de `OnnxTranslationService`
  - **Ubicación:** `src/LupasReader/Services/Translation/OnnxTranslationService.cs:112-125, 264-294`
  - **Descripción y causa raíz:** `UnloadCurrentModel()` no resetea `_unloadRequested` a `0` al descargar bajo `_gate`. En `TranslateWithSingleModelAsync`, el `finally` libera `_gate` antes de comprobar `_unloadRequested`.
  - **Escenario de fallo:** Un modelo NLLB de 0,7–7,5 GB queda retenido indefinidamente o se descarga inmediatamente al terminar la siguiente traducción recién cargada.
  - **Corrección:** Resetear `_unloadRequested` a `0` dentro de `_gate` en `UnloadCurrentModel()` y consumirlo en el `finally` **antes** de liberar `_gate`.

- [ ] **BUG-AI-13** · [Medio] · [Confirmado por análisis estático] — `AudioExportService`: FFmpeg potencialmente huérfano, falta de `-nostdin` y bitrate `<= 0` sin validar
  - **Ubicación:** `src/LupasReader/Services/Epub/AudioExportService.cs:482, 554, 690, 859, 878-936`
  - **Descripción y causa raíz:** `RunFfmpegCore` solo mata el proceso en el callback de `ct.Register`, no en `finally` ante excepciones no canceladas; ningún comando pasa `-nostdin` ni cierra `StandardInput`; `ConvertToMp3`/`MergeToMp3` no validan `bitrateKbps > 0`.
  - **Escenario de fallo:** Un error de I/O leyendo stderr deja `ffmpeg.exe` bloqueando `.part` e impidiendo limpiar `tempRoot`.
  - **Corrección:** Añadir `"-nostdin"` (o cerrar `StandardInput`), matar el árbol de proceso en `finally` si `!proc.HasExited` y usar fallback `128` para bitrate `<= 0`.

- [ ] **BUG-AI-14** · [Medio] · [Confirmado por análisis estático] — Corrupción persistente en caché `.prepared` y cast inseguro `ulong→int` en `PiperVoiceDiscovery`
  - **Ubicación:** `src/LupasReader/Services/Epub/PiperVoiceDiscovery.cs:164-179, 240-263, 458, 468-496`
  - **Descripción y causa raíz:** `MirrorToPreparedFolder` y `AppendOnnxMetadataProps` escriben de forma no atómica (`FileMode.Append`) y `EnsureSherpaReady` no regenera cuando `HasPiperCommentMetadata` devuelve `Error`. En L458, `pos + (int)len > entry.Length` castea `ulong` a `int` con signo.
  - **Escenario de fallo:** Un corte durante la preparación inicial de una voz Piper (109 MB) la deja inutilizable hasta borrar manualmente `%AppData%\LupasReader\voices\.prepared`.
  - **Corrección:** Construir en archivo `.tmp` y hacer `File.Move(..., overwrite: true)`; regenerar ante `MetadataCheckStatus.Error`; comprobar `len > (ulong)(entry.Length - pos)`.

- [ ] **BUG-AI-15** · [Bajo] · [Confirmado por análisis estático] — `StarDictDictionary.Lookup`: el fallback sin diacríticos ignora puntuación y formas flexionadas
  - **Ubicación:** `src/LupasReader/Services/Epub/StarDictService.cs:123-149`
  - **Descripción y causa raíz:** `foldedIndex` solo busca `RemoveDiacritics(clean).ToLowerInvariant()` sobre la cadena cruda, ignorando los candidatos ya limpiados/lematizados de `BuildCandidateForms(clean)`.
  - **Escenario de fallo:** Consultar `"cancion,"` o `"arboles"` devuelve 0 resultados aunque el diccionario contenga `"canción"` / `"árbol"`.
  - **Corrección:** Iterar todos los elementos de `candidates` en el fallback de `foldedIndex`.

- [ ] **BUG-AI-16** · [Bajo] · [Confirmado por análisis estático] — `SentencePieceUnigramTokenizer` omite normalización NFKC y acepta `NaN`/`Infinity`
  - **Ubicación:** `src/LupasReader/Services/Translation/SentencePieceUnigramTokenizer.cs:125-144, 171-189`
  - **Descripción y causa raíz:** `Normalize` solo reemplaza espacios sin aplicar `NormalizationForm.FormKC`, y `ParseSentencePiece` no verifica `float.IsFinite(score)`.
  - **Escenario de fallo:** Ligaduras tipográficas (`ﬁ`, `ﬂ`) o letras de ancho completo se convierten en `<unk>`, degradando traducciones Opus-MT.
  - **Corrección:** Aplicar `text.Trim().Normalize(NormalizationForm.FormKC)` y validar `float.IsFinite(score)`.

---

## 5. Motor EPUB / eBooks

- [ ] **BUG-EPUB-01** · [Crítico] · [Confirmado por análisis estático] — Mutación cross-thread de `AvailableFonts` y fuente guardada ignorada al abrir el libro
  - **Ubicación:** `src/LupasReader/ViewModels/EpubReaderViewModel.cs:544, 592, 612, 769-782`; `src/LupasReader/Services/Epub/EpubFontService.cs:93`
  - **Descripción y causa raíz:** `LoadFontsInBackgroundAsync()` usa `.ConfigureAwait(false)` y añade elementos a `AvailableFonts` (`ObservableCollection` enlazada en `EpubReaderView.axaml:596`) e invoca `ContentUpdated` desde un hilo del ThreadPool. Además, `EpubFontService.LoadFonts()` accede a `FontManager.Current?.SystemFonts` fuera del hilo UI, y `FontChoiceIndex`/`ApplyFontFamily()` jamás se re-aplican tras cargar las fuentes.
  - **Escenario de fallo:** Abrir un EPUB con fuente personalizada guardada muestra siempre Serif; al concluir la carga en background puede lanzar `InvalidOperationException` (*Call from invalid thread*).
  - **Corrección:** Leer `SystemFonts` en UI, cargar `SKTypeface` portables en `Task.Run`, poblar `AvailableFonts` en `Dispatcher.UIThread.Post` y recalcular `FontChoiceIndex`/`ApplyFontFamily()` con `_suppressOptionSave = true`.

- [ ] **BUG-EPUB-02** · [Crítico] · [Verificado funcionalmente] — Pérdida de páginas (truncado a 12 capítulos) en cómics/manga EPUB
  - **Ubicación:** `src/LupasReader/Services/Epub/EpubBook.cs:259, 674-725`; `src/LupasReader/Services/Sources/EpubComicSource.cs:25`
  - **Descripción y causa raíz:** `DetectComicLike` corta el bucle en `if (scanned >= 12) break;` para acelerar libros de texto, pero cuando clasifica `isComic == true` devuelve solo las imágenes de los primeros 12 capítulos.
  - **Evidencia funcional:** *Probe 4a* — Un manga EPUB de 20 páginas devolvió `IsComicLike=True, Chapters=20, ComicImageEntries=12` (8 páginas perdidas silenciosamente; en un tomo de 180 páginas se pierden 168).
  - **Corrección:** Una vez confirmado `isComic == true`, continuar recorriendo `chapters[scanned..]` para recolectar todas las imágenes del volumen.

- [ ] **BUG-EPUB-03** · [Crítico] · [Confirmado por análisis estático] — Crash cross-thread en auto-avance TTS de capítulo y carrera con `GoToChapter`
  - **Ubicación:** `src/LupasReader/ViewModels/EpubReaderViewModel.Tts.cs:549-580`; `src/LupasReader/Views/Helpers/EpubBlockRenderer.cs:105-123`
  - **Descripción y causa raíz:** Con `userFollowingTts == false` en modo paginado, `Task.Run` ejecuta `PaginateBlocks` llamando a `PageHeightMeasurer`, que instancia controles Avalonia (`StackPanel`, `Border`, `JustifiedParagraphControl`) y toca diccionarios no thread-safe desde el ThreadPool. Con `userFollowingTts == true`, llama `GoToChapter` (asíncrono) seguido de `StartSpeakingFromBlock(0)` (síncrono).
  - **Escenario de fallo:** Al terminar el capítulo 1 en lectura TTS, o bien lanza `InvalidOperationException` y el TTS queda mudo, o bien empieza a releer el capítulo 1 etiquetado como capítulo 2.
  - **Corrección:** Usar `LoadChapter(..., postLoad: () => StartSpeakingFromBlock(0))` cuando el usuario sigue al TTS; paginar con `measurePageHeight: null` en background o despachar la medición al `Dispatcher.UIThread`.

- [ ] **BUG-EPUB-04** · [Crítico] · [Confirmado por análisis estático] — Virtualización de modo Scroll rota: placeholder duplicado, `Children.Clear()` en cada scroll y medición eager completa
  - **Ubicación:** `src/LupasReader/Views/EpubReaderView.axaml.cs:143-151, 663-680, 747-863`
  - **Descripción y causa raíz:** (1) `RenderChunk` inserta `sp` en `ScrollBlocksPanel.Children` sin eliminar `c.Placeholder` (huecos vacíos gigantes). (2) `RenderScrollWindow` llama `panel.Children.Clear()` en cada tick de scroll, disparando `DisposeCachedLayouts()` en todos los `JustifiedParagraphControl` y recomponiendo cada `TextLayout` visible + `UpdateLayout()` síncrono. (3) `RenderBlocks` llama `ChunkIndexForBlock` antes de `BuildScrollChunks`. (4) `BuildScrollChunks` mide **todo** el capítulo síncronamente con `MeasurePageHeight`. (5) `RenderChunk` usa `EffectiveColumnWidth` en vez de `ActivePanelWidth`.
  - **Escenario de fallo:** Congelación inicial en capítulos largos, huecos en blanco de ~40 párrafos al saltar a búsqueda/desplazar, y CPU al 100 % durante el scroll.
  - **Corrección:** Reemplazar in-place (`Children[slot] = sp`), eliminar `Children.Clear()`, calcular `forced` tras `BuildScrollChunks` y estimar alturas con `EpubHtmlParser.EstimateBlockHeight`.

- [ ] **BUG-EPUB-05** · [Alto] · [Confirmado por análisis estático] — `ClickToTurnPage` no funciona al hacer clic sobre texto en modo Paginado
  - **Ubicación:** `src/LupasReader/Views/EpubReaderView.axaml.cs:200, 985-1064, 1138-1179, 1791-1833`; `src/LupasReader/Views/EpubReaderView.axaml:280-303`
  - **Descripción y causa raíz:** `OnReadingHostPointerPressedTunnel` intercepta el clic sobre párrafos, limpia `_paginatedPressPos = null` y marca `e.Handled = true`. Al soltar sin arrastrar, `FinishCrossBlockSelection` no invoca el paso de página.
  - **Escenario de fallo:** Con `ClickToTurnPage = true`, hacer clic en cualquier párrafo no pasa de página (solo funciona en los márgenes vacíos).
  - **Corrección:** En `FinishCrossBlockSelection`, si fue clic simple sin selección ni enlace ni `_hadSelectionOnPress`, disparar paso de página cuando `_vm.IsPaginatedMode && _vm.ClickToTurnPage`.

- [ ] **BUG-EPUB-06** · [Alto] · [Confirmado por análisis estático] — `_cellWidthCache` en tablas colisiona siempre en la clave `""`
  - **Ubicación:** `src/LupasReader/Views/Helpers/EpubBlockRenderer.cs:34, 677-686, 976-1029`
  - **Descripción y causa raíz:** La clave usa `tb.Text ?? ""`, pero `BuildSingleSelectableText` puebla `tb.Inlines` sin asignar nunca `tb.Text` (siempre `null`). Además falta `FontFamily` en la clave.
  - **Escenario de fallo:** En una tabla con columna `"#"` (~12 px) y columna `"Temperatura"` (~95 px), `"Temperatura"` recibe de caché `12 px`, colapsando al mínimo (`36 px`) y partiendo palabras letra a letra.
  - **Corrección:** Usar `cellText` (calculado en L653) junto con `ReaderFontFamily.Name` y flags de estilo como clave.

- [ ] **BUG-EPUB-07** · [Alto] · [Confirmado por análisis estático] — Selección y resaltado en tablas afectan a todas las celdas simultáneamente
  - **Ubicación:** `src/LupasReader/Views/Helpers/EpubBlockRenderer.cs:587, 654, 665, 951-958`; `src/LupasReader/Views/EpubReaderView.axaml.cs:710, 909, 1413-1429`
  - **Descripción y causa raíz:** Todas las celdas de la tabla comparten `tb.Tag = chapterBlockIndex`, y `TableCellTextBlock` no hereda de `ReaderSelectableTextBlock`.
  - **Escenario de fallo:** Seleccionar 5 caracteres en la celda `(0,0)` marca visualmente los caracteres `0..5` en todas las celdas de la tabla y copia todas concatenadas.
  - **Corrección:** Hacer que `TableCellTextBlock` herede de `ReaderSelectableTextBlock` e identificar celdas individualmente por referencia/índice compuesto en selección y resaltados.

- [ ] **BUG-EPUB-08** · [Alto] · [Confirmado por análisis estático] — Texto CJK y URLs largas se recortan en una sola línea en `JustifiedParagraphControl` y no se paginan
  - **Ubicación:** `src/LupasReader/Controls/JustifiedParagraphControl.cs:402-423, 499-504, 695-720`; `src/LupasReader/Services/Epub/EpubHtmlParser.cs:256-269`
  - **Descripción y causa raíz:** Tokenización exclusiva por `char.IsWhiteSpace` con `TextWrapping.NoWrap` y sin corte de emergencia; `TrySplitParagraphToFit` aborta si `tokens.Count < 4`.
  - **Escenario de fallo:** Un EPUB en japonés/chino o un párrafo con URL larga se dibuja en una sola línea horizontal recortada por `ClipToBounds`.
  - **Corrección:** Permitir cortes entre ideogramas CJK y corte de emergencia por grafema cuando una palabra exceda `AvailableWidth` en línea vacía.

- [ ] **BUG-EPUB-09** · [Alto] · [Verificado funcionalmente] — Fragmentos `#anchor` perdidos en todo el TOC (NAV/NCX) y carrera síncrona en `GoToTocItem`
  - **Ubicación:** `src/LupasReader/Services/Epub/EpubBook.cs:544-547, 631, 658`; `src/LupasReader/ViewModels/EpubReaderViewModel.cs:690-706`
  - **Descripción y causa raíz:** `ParseNavLi` y `ParseNavPoint` llaman a `ResolveRelativePath`, que ejecuta `StripFragment(...)`, descartando todos los `#anchor`. Además, `GoToTocItem` busca `FindTocTargetBlockIndex` inmediatamente tras iniciar `GoToChapter` (asíncrono), sobre el capítulo antiguo.
  - **Evidencia funcional:** *Probe 4b* — Una entrada `<a href="p1.xhtml#sec1">` en `nav.xhtml` resultó en `Toc[0].Href='OEBPS/p1.xhtml'` (sin `#sec1`).
  - **Corrección:** Preservar el `#fragment` tras resolver la ruta base y encadenar `FindTocTargetBlockIndex` mediante `postLoad` de `LoadChapter`.

- [ ] **BUG-EPUB-10** · [Alto] · [Confirmado por análisis estático] — Carrera de datos en `_searchPlainTextCache` y actualización UI fuera de hilo en `catch`
  - **Ubicación:** `src/LupasReader/ViewModels/EpubReaderViewModel.Search.cs:33, 45-53, 161-166`
  - **Descripción y causa raíz:** `_searchPlainTextCache` es un `Dictionary<int, List<string>>` accedido simultáneamente desde búsquedas `Task.Run` solapadas; el `catch` llama `SetSearchProgress("")` sin `Dispatcher.UIThread.Post`.
  - **Escenario de fallo:** Escribir rápido en Ctrl+F sobre un EPUB grande dispara `InvalidOperationException` por concurrencia en `Dictionary` y actualiza `SearchProgressText` desde ThreadPool.
  - **Corrección:** Cambiar a `ConcurrentDictionary<int, List<string>>` y despachar `SetSearchProgress("")` en `Dispatcher.UIThread.Post`.

- [ ] **BUG-EPUB-11** · [Alto] · [Confirmado por análisis estático] — Resaltados de búsqueda permanecen pegados en pantalla al cerrar Ctrl+F
  - **Ubicación:** `src/LupasReader/Views/Helpers/EpubBlockRenderer.cs:962`; `src/LupasReader/ViewModels/EpubReaderViewModel.Search.cs:26-30`
  - **Descripción y causa raíz:** `CloseSearch()` pone `IsSearchOpen = false` manteniendo `SearchQuery`, pero `CollectTextHighlights` solo comprueba `!string.IsNullOrWhiteSpace(vm.SearchQuery)`.
  - **Escenario de fallo:** Pulsar `Esc` para cerrar la barra de búsqueda deja todas las coincidencias resaltadas en amarillo indefinidamente.
  - **Corrección:** Cambiar L962 a `if (vm.IsSearchOpen && !string.IsNullOrWhiteSpace(vm.SearchQuery))`.

- [ ] **BUG-EPUB-12** · [Medio] · [Confirmado por análisis estático] — Cascada CSS rota entre shorthands y longhands, falta de clamping y `background` roto con `rgb(...)`
  - **Ubicación:** `src/LupasReader/Services/Epub/EpubCssParser.cs:427-460, 526-547, 618`
  - **Descripción y causa raíz:** Sobrescribir una clave shorthand en `Dictionary<string, string>` conserva su posición anterior, dejando que un longhand menos específico la pise. Los longhands `margin-*`/`padding-*` no aplican `Math.Clamp(px, 0, 120)`. `BuildInlineStyle` usa `Split(' ')[0]` en `background`.
  - **Escenario de fallo:** `p { margin: 0; margin-bottom: 6px; } p.scene-break { margin: 2em 0; }` deja `margin-bottom: 6px`; `padding-top: 2000px` rompe el layout; `background: rgb(255, 255, 0)` falla.
  - **Corrección:** Expandir shorthands a longhands al fusionar, aplicar `Math.Clamp(px, 0, 120)` y usar `SplitCssTokensRespectingParens`.

- [ ] **BUG-EPUB-13** · [Medio] · [Confirmado por análisis estático] — Medición inexacta en `TrySplitParagraphToFit` y recorte de bloques `Quote`/`ListItem` largos
  - **Ubicación:** `src/LupasReader/Services/Epub/EpubHtmlParser.cs:157-189, 275-311, 402-415`
  - **Descripción y causa raíz:** El bloque candidato en búsqueda binaria omite `Style`, `ContinuesFromPreviousPage` y `ContinuesOnNextPage = true`. `PaginateBlocks` no divide bloques `Quote` ni `ListItem`.
  - **Escenario de fallo:** Párrafos con `font-size: 1.3em` o citas/poemas/código >1 página se recortan en el borde inferior en modo paginado.
  - **Corrección:** Copiar metadatos de estilo y continuación al candidato y permitir split de `Quote`/`ListItem` (sin repetir `"• "` en `tail`).

- [ ] **BUG-EPUB-14** · [Medio] · [Confirmado por análisis estático] — `_pendingPostChapterLoad` puede dispararse en el capítulo equivocado y `_repaginateTimer` corrompe modo Scroll
  - **Ubicación:** `src/LupasReader/ViewModels/EpubReaderViewModel.cs:762, 811-815, 885-907`; `src/LupasReader/ViewModels/EpubReaderViewModel.Options.cs:204-230`
  - **Descripción y causa raíz:** `LoadChapter` no limpia `_pendingPostChapterLoad` cuando `postLoad` es `null`; `_repaginateTimer` no se detiene al pasar a Scroll ni comprueba `IsPaginatedMode`/`_disposed`.
  - **Escenario de fallo:** Mover el slider de fuente y cambiar a Scroll antes de 200 ms reemplaza `VisibleBlocks` por una única página paginada.
  - **Corrección:** Pasar `postLoad` como parámetro local y detener/guardar `_repaginateTimer` en Scroll o `_disposed`.

- [ ] **BUG-EPUB-15** · [Medio] · [Confirmado por análisis estático] — Superíndices pegados a palabras no se elevan y clics en márgenes vacíos activan enlaces
  - **Ubicación:** `src/LupasReader/Controls/JustifiedParagraphControl.cs:825-856, 957-971, 993-1015`
  - **Descripción y causa raíz:** El tokenizador no parte en fronteras `<sup>`, por lo que `"frase.1"` no cumple `IsFragmentSuperscript`. `HitTestCharIndex` clampa `p.X < frag.X` al carácter 0, activando enlaces a la izquierda de texto centrado/alineado a la derecha.
  - **Escenario de fallo:** Las notas al pie `palabra<sup>1</sup>` no se elevan; hacer clic 200 px a la izquierda de un enlace centrado lo abre.
  - **Corrección:** Partir tokens en fronteras de `_superscriptSpans` (sin oportunidad de salto) y comprobar bounding box exacto `[frag.X, frag.X + frag.Width]` para enlaces.

- [ ] **BUG-EPUB-16** · [Medio] · [Confirmado por análisis estático] — Selección/subrayados invisibles en texto RTL y guion silábico sin estilo de la palabra
  - **Ubicación:** `src/LupasReader/Controls/JustifiedParagraphControl.cs:486-491, 1203-1208`
  - **Descripción y causa raíz:** `DrawCharRangeHighlight` asume `x1 <= x2` (en RTL `x1 > x2`), por lo que `rectRight > rectLeft` falla. `visualHyphen` se crea siempre con peso normal y color base.
  - **Escenario de fallo:** Seleccionar texto en árabe/hebreo no muestra ningún resaltado visual.
  - **Corrección:** Ordenar `lo = Math.Min(x1, x2); hi = Math.Max(x1, x2);` y heredar `TextRunProperties` del carácter previo al guion.

- [ ] **BUG-EPUB-17** · [Medio] · [Verificado funcionalmente] — `EpubHyphenator` falla en palabras con puntuación y aplica reglas inglesas a idiomas desconocidos
  - **Ubicación:** `src/LupasReader/Services/Epub/EpubHyphenator.cs:100-125`
  - **Descripción y causa raíz:** Rechaza cualquier palabra si contiene un solo carácter no `char.IsLetter` (p. ej. coma/punto/paréntesis) y `NormalizeLanguage` cae a `"en"` para idiomas no soportados (alemán, polaco, etc.).
  - **Evidencia funcional:** *Probe 10* — `GetHyphenationPoints("extraordinariamente")` devolvió **`6` puntos**, mientras `"extraordinariamente,"` devolvió **`0` puntos**.
  - **Corrección:** Recortar puntuación inicial/final antes de guionizar (sumando el offset inicial) y devolver `null` en `GetForLanguage` para idiomas no soportados.

- [ ] **BUG-EPUB-18** · [Medio] · [Confirmado por análisis estático] — Defectos de máquina de estados en TTS de libros (`TtsPrevParagraph`, pausa en retardo, cambio a Scroll, cambio de idioma)
  - **Ubicación:** `src/LupasReader/ViewModels/EpubReaderViewModel.Tts.cs:111-125, 316-367, 520-523, 730-742`
  - **Descripción y causa raíz:** (1) `TtsPrevParagraph` hace `Math.Max(0, 0 - 1)` quedando bloqueado en el primer párrafo de la página. (2) Pausar durante `TtsParagraphPauseMs` cancela el avance y al reanudar queda mudo. (3) Pasar de Paginado a Scroll con TTS activo hace que `NextStep()` salte todo el resto del capítulo. (4) `RebuildTts*` en `OnLocalizationChanged` carece de `_suppressOptionSave = true`, reiniciando el sleep timer y el párrafo actual.
  - **Escenario de fallo:** Configurar pausa de 800 ms, pausar entre párrafos y reanudar → silencio indefinido con `IsTtsPlaying = true`.
  - **Corrección:** Retroceder a página previa en bloque 0; añadir `_ttsAdvanceOnResume`; envolver `RebuildTts*` en `_suppressOptionSave = true`.

- [ ] **BUG-EPUB-19** · [Medio] · [Confirmado por análisis estático] — Navegación a búsquedas/subrayados en modo Paginado salta a la página equivocada en párrafos partidos
  - **Ubicación:** `src/LupasReader/ViewModels/EpubReaderViewModel.Search.cs:225-250`
  - **Descripción y causa raíz:** Los clones `head`/`tail` creados por `PaginateBlocks` rompen `ReferenceEquals`, y el fallback busca la primera página desde `p = 0` que contenga el texto buscado.
  - **Escenario de fallo:** En una búsqueda, avanzar a una coincidencia en la página 9 dentro de un párrafo partido salta de vuelta a la página 1.
  - **Corrección:** Propagar `SourceBlockIndex` y `SourceCharOffset` en `EpubContentBlock` al dividir en `PaginateBlocks`.

- [ ] **BUG-EPUB-20** · [Medio] · [Confirmado por análisis estático] — Defectos de parsing y seguridad en Markdown, HTML, EPUB y FB2
  - **Ubicación:** `src/LupasReader/Services/Epub/MarkdownBookParser.cs:10-14, 175-184, 406-416, 640-646`; `EpubHtmlParser.cs:664-670, 732-736, 801-824, 871`; `EpubBook.cs:573-582`; `Fb2Parser.cs:221, 397-404`; `EpubBlockRenderer.cs:356`
  - **Descripción y causa raíz:** (1) `MarkdownBookParser.Open` lee sin límite de tamaño ni fallback CP-1252, usa `Uri.UnescapeDataString` (falla con `%` literal) y admite `.svg` que `new Bitmap(ms)` no renderiza. (2) `.TrimEnd('#')` mutila títulos como `# Guía de C#`. (3) `EpubHtmlParser` descarta `<img>` dentro de `<li>`/`<a>` e ignora `align`/`colspan`/`rowspan` en tablas. (4) `FindOpfPath` no hace URL-unescape de `full-path` (`My%20Book.opf`). (5) `Fb2Parser` no pasa `pendingAnchors` a `TryAddImage` dentro de `<p>`.
  - **Escenario de fallo:** Abrir un EPUB con espacio `%20` en `container.xml` falla al abrir; imágenes envueltas en enlaces desaparecen; `.md` enormes pueden causar OOM.
  - **Corrección:** Reutilizar `MaxTextFileBytes`, `DecodeTextBytes` y `SafeUnescapeDataString`; extraer `<img>` en `<li>`/`<a>`; pasar `pendingAnchors` a `TryAddImage`.

- [ ] **BUG-EPUB-21** · [Bajo] · [Confirmado por análisis estático] — Solapamiento del botón `← Volver` sobre el TOC, render en pestaña desacoplada y carrera en Diccionario
  - **Ubicación:** `src/LupasReader/Views/EpubReaderView.axaml:1022-1039`; `EpubReaderView.axaml.cs:166-188, 260-278`; `EpubReaderViewModel.cs:1049-1071`
  - **Descripción y causa raíz:** El botón `CanJumpBack` vive en `RootGrid` (se monta encima del TOC). `OnContentUpdated` sigue renderizando tras `DetachedFromVisualTree` (`DisposeParagraphLayouts` es código muerto). En `ExecuteDictionaryLookupAsync`, una búsqueda vieja que termina tarde apaga `IsDictionarySearching` durante una nueva.
  - **Corrección:** Mover `CanJumpBack` a `ReadingHost`; ignorar `OnContentUpdated` si `!IsAttachedToVisualTree()`; usar contador de generación en diccionario; eliminar `DisposeParagraphLayouts`.

---

## 6. Lector de Cómics, Efectos y Diálogos de Exportación

- [ ] **BUG-COM-01** · [Crítico] · [Verificado funcionalmente] — `ReaderViewModel.Dispose()` dispone el `ITtsService` singleton compartido por toda la aplicación
  - **Ubicación:** `src/LupasReader/ViewModels/ReaderViewModel.cs:673-678, 3997-4005, 4225-4230`
  - **Descripción y causa raíz:** `ReaderViewModel` rastrea propiedad de OCR (`_ownsOcrService`) pero omitió `_ownsOcrTts = ttsService is null;`. `MainWindowViewModel` inyecta el mismo `_ttsService` singleton en todas las pestañas. Además, no filtra eventos `SpeakCompleted` ajenos.
  - **Evidencia funcional:** *Probe 15* — Al llamar `Dispose()` sobre un `ReaderViewModel` con `ITtsService` inyectado, `sharedTts.Disposed=True, StopCount=1`. Cerrar una pestaña de cómic mata el TTS permanentemente en toda la app (EPUB, OCR TTS, Lectura Guiada, Exportar Audio).
  - **Corrección:** Añadir `private readonly bool _ownsOcrTts = ttsService is null;`; detener solo si esta pestaña reproduce y disponer solo si `_ownsOcrTts`; ignorar `SpeakCompleted` cuando la instancia no reproduce.

- [ ] **BUG-COM-02** · [Alto] · [Verificado funcionalmente] — Modificar cualquier efecto en `ComicEffectsPanel` borra `Rotation`, `PageRotations`, `ViewMode`, `WebtoonZoom`, `ThumbColumns` y delays guiados
  - **Ubicación:** `src/LupasReader/ViewModels/ReaderViewModel.cs:680-685, 1806-1814, 2067-2095`; `src/LupasReader/ViewModels/ComicEffectsViewModel.cs:145-165, 167-191, 325`
  - **Descripción y causa raíz:** `ComicEffectsViewModel.NotifyChanged()` y `OnSelectedPresetIndexChanged()` llaman a `ToSettings()` con `existing = null`, emitiendo un `ComicImageSettings` parcial con todos los ajustes no-efecto en valor por defecto, que `ReaderViewModel` guarda directamente en SQLite. Además, cargar un preset ignora `preset.ReaderBg`.
  - **Evidencia funcional:** *Probe 16* — `BEFORE=(Rot=90, View=Webtoon, Wz=1,5)` → al poner `Effects.Brightness = 115` → **`AFTER=(Rot=0, View=null, Wz=null)`**.
  - **Corrección:** Fusionar únicamente los campos de efectos sobre `ComicImage.Clone()` (o pasar `ComicImage` a `ToSettings`) y restaurar `ReaderBg` en `OnSelectedPresetIndexChanged`.

- [ ] **BUG-COM-03** · [Alto] · [Confirmado por análisis estático] — Doble Página + Modo Manga (RTL): última página impar duplicada lado a lado y panorámicas emparejadas
  - **Ubicación:** `src/LupasReader/ViewModels/ReaderViewModel.cs:1134-1169, 1228-1233`
  - **Descripción y causa raíz:** Con `TotalPages = 3`, `MangaMode = true`, `idx = 2`: `leftIdx = 3` (fuera de rango) se reemplaza por `leftIdx = idx` mientras `rightIdx` sigue siendo `2` (duplicada). Además, solo se verifica `IsPanoramic(rightIdx)` y nunca `IsPanoramic(leftIdx)`.
  - **Escenario de fallo:** En un cómic de 3 páginas en Doble Página + Manga, la última página aparece dibujada dos veces una al lado de la otra.
  - **Corrección:** Si el compañero está fuera de rango o es panorámico (en cualquiera de las dos ranuras), colapsar a página única (`leftIdx = idx; rightIdx = -1;`).

- [ ] **BUG-COM-04** · [Alto] · [Confirmado por análisis estático] — Lectura Guiada lee bocadillos traducidos usando el perfil de voz del idioma **original**
  - **Ubicación:** `src/LupasReader/ViewModels/ReaderViewModel.cs:3067-3108, 3219-3231`
  - **Descripción y causa raíz:** `StartGuidedSpeechBlock` llama siempre a `GetOriginalOcrTtsParams()` aunque `RunGuidedPanelAutoTtsAsync` haya traducido `_guidedSpeechQueue`.
  - **Escenario de fallo:** Con perfil Original=EN y Traducido=ES, los bocadillos traducidos al español se locutan con voz inglesa.
  - **Corrección:** Guardar `_guidedQueueIsTranslated` y seleccionar `GetTranslatedOcrTtsParams()` cuando sea `true`.

- [ ] **BUG-COM-05** · [Alto] · [Confirmado por análisis estático] — Banderas `IsOcrTranslating`, `IsOcrScanning` e `IsGuidedPanelTextLoading` quedan atascadas en `true` y carrera `Unload`/`Translate`
  - **Ubicación:** `src/LupasReader/ViewModels/ReaderViewModel.cs:2852-2948, 3032-3129, 3646-3709, 3737-3786, 3824-3884`
  - **Descripción y causa raíz:** `CloseOcrResult()` cancela `_ocrCts`/`_ocrTranslateCts` sin limpiar flags, y los `finally` solo limpian `if (!ct.IsCancellationRequested)`. `OnSelectedOcrTranslationTargetChanged` lanza `UnloadCurrentModel` y `TranslateAsync` en paralelo. El `Dispatcher.UIThread.Post` de progreso parcial no revalida `ct`/`_disposed`.
  - **Escenario de fallo:** Cerrar el diálogo OCR mientras traduce deja `WaitCursor` fijo y el botón manual "Traducir" deshabilitado permanentemente.
  - **Corrección:** Usar comprobación de propiedad por instancia (`ReferenceEquals(_ocrTranslateCts, localCts)`), limpiar flags al cancelar/cerrar, serializar `Unload` y revalidar `ct`/`_disposed` dentro del `Post`.

- [ ] **BUG-COM-06** · [Alto] · [Confirmado por análisis estático] — Arrastrar/cancelar el scrub de `ProgressBarControl` desconecta permanentemente el binding `OneWay` en Avalonia 11
  - **Ubicación:** `src/LupasReader/Views/ReaderView.axaml:719`; `src/LupasReader/Views/ReaderView.axaml.cs:912-917, 943-947`
  - **Descripción y causa raíz:** `ProgressBarControl.Value = ...` escribe a prioridad `LocalValue`, destruyendo en Avalonia 11 el binding `{Binding ProgressPercent}` (`OneWay`).
  - **Escenario de fallo:** Arrastrar una vez la barra inferior de progreso hace que deje de actualizarse al cambiar de página con teclado o rueda.
  - **Corrección:** Usar `ProgressBarControl.SetCurrentValue(RangeBase.ValueProperty, ...)` o una propiedad `DisplayedProgressPercent` en el VM.

- [ ] **BUG-COM-07** · [Alto] · [Confirmado por análisis estático] — Coerción rota de `ScaleValue` en `ExportDialogViewModel` y `SettingsViewModel` (+ `NullReferenceException` / reentrada en `ExportCoreAsync`)
  - **Ubicación:** `src/LupasReader/ViewModels/ExportDialogViewModel.cs:184-205, 224-245`; `src/LupasReader/ViewModels/SettingsViewModel.cs:959-991`; `src/LupasReader/Views/SettingsDrawerView.axaml:312-320`
  - **Descripción y causa raíz:** En ambos ViewModels, `OnScaleModeIndexChanged` asigna `ScaleValue` (`1600`/`75`) **antes** de notificar `ScaleMin`/`ScaleMax`. El `NumericUpDown` (TwoWay) coacciona el nuevo valor contra los límites anteriores y sobrescribe SQLite con `200 px` o `100 %`. Además, `ExportCoreAsync` activa `IsExporting` tras `await RequestSaveFilePathAsync`, permitiendo cierre (`_source = null` → NRE en L236) o doble picker.
  - **Escenario de fallo:** Cambiar de "Porcentaje" a "Ancho máximo" en Exportar o Ajustes persiste `200 px` en vez de `1600 px`.
  - **Corrección:** Emitir `ScaleMin`/`ScaleMax`/`ScaleStep` primero (bajo flag de supresión), después asignar `ScaleValue` y validarlo contra el rango; proteger `RequestSaveFilePathAsync` con `_isPickingFile` y captura local `var source = _source;`.

- [ ] **BUG-COM-08** · [Medio] · [Confirmado por análisis estático] — Transiciones Lectura Guiada ↔ Doble / Webtoon inconsistentes
  - **Ubicación:** `src/LupasReader/ViewModels/ReaderViewModel.cs:1495-1575, 1978-1996, 2029-2065, 2491-2561`
  - **Descripción y causa raíz:** Atajos/comandos (`CycleViewMode`, `SetViewMode`, `CycleFitMode`, `SetFitMode`, `Zoom*`) no comprueban `IsGuidedViewActive`. Al entrar desde Webtoon no se llama `UnloadAllWebtoonPages()`; al salir hacia Webtoon no se protege `ZoomFactor` con `_isSwitchingViewMode`.
  - **Escenario de fallo:** Pulsar `V` dentro de Lectura Guiada activa Doble Página o Webtoon con cámara descentrada y flechas secuestradas por `NextPanel`/`PrevPanel`.
  - **Corrección:** Bloquear (o salir automáticamente de Guided View) en esos comandos y limpiar/restaurar Webtoon bajo `_isSwitchingViewMode`.

- [ ] **BUG-COM-09** · [Medio] · [Confirmado por análisis estático] — Truncamiento silencioso en capturas OCR > 4096 px y fuga de `SKBitmap` en `OcrOverlay_PointerReleased`
  - **Ubicación:** `src/LupasReader/Controls/ComicCanvasControl.cs:860-902`; `src/LupasReader/Views/ReaderView.axaml.cs:1018-1051, 1138-1186`
  - **Descripción y causa raíz:** `destW`/`destH` se acotan a `4096` pero el dibujo sigue a escala `1.0`, recortando todo lo que supera 4096 px. En `OcrOverlay_PointerReleased`, `cropTransferred = true` se fija antes de verificar si `_vm` sigue siendo no-nulo tras el `await`.
  - **Escenario de fallo:** Seleccionar una franja muy alta (>4096 px) en un Webtoon pierde la mitad inferior del texto sin aviso.
  - **Corrección:** Aplicar `downscale = Math.Min(1.0, Math.Min(4096.0/rawW, 4096.0/rawH))` al lienzo/dstRect y transferir ownership solo tras validar `vm is not null`.

- [ ] **BUG-COM-10** · [Medio] · [Confirmado por análisis estático] — Carrera en saltos rápidos en Doble Página por leer `RightBitmap` asíncrono
  - **Ubicación:** `src/LupasReader/ViewModels/ReaderViewModel.cs:1425-1478`
  - **Descripción y causa raíz:** `NextPage()` y `PrevPage()` deciden `step = 2 vs 1` comprobando `RightBitmap is not null`, cuyo valor refleja la página anterior hasta que termine `RenderCurrentPageAsync`.
  - **Escenario de fallo:** Pulsar `→` dos veces rápido desde portada en Doble Página muestra el par (1–2) dos veces o salta páginas sobre una panorámica.
  - **Corrección:** Calcular el spread de forma pura a partir de `(CurrentIndex, TotalPages, DoubleCoverOffset, IsPanoramic)`.

- [ ] **BUG-COM-11** · [Medio] · [Confirmado por análisis estático] — Entrar en Webtoon no cancela decodificación previa ni libera `Left/RightBitmap`, y `GoToPage` no cancela Auto-TTS guiado
  - **Ubicación:** `src/LupasReader/ViewModels/ReaderViewModel.cs:1117-1126, 1401-1409, 2595-2608`
  - **Descripción y causa raíz:** La rama Webtoon retorna antes de `CancelAndDispose(ref _renderCts)` y no anula `LeftBitmap`/`RightBitmap`; `GoToPage` y `panels.Count == 0` no llaman `CancelGuidedAutoTts()`.
  - **Escenario de fallo:** Saltar a otra página desde miniaturas mientras suena Lectura Guiada sigue locutando la viñeta vieja y, al acabar, vuelve a cambiar de página.
  - **Corrección:** Cancelar `_renderCts` y liberar bitmaps en Webtoon; invocar `CancelGuidedAutoTts()` en `GoToPage` y `panels.Count == 0`.

- [ ] **BUG-COM-12** · [Medio] · [Confirmado por análisis estático] — `AudioExportDialogViewModel`: ruta `.m4b` residual en modo carpeta y carrera en detección de FFmpeg
  - **Ubicación:** `src/LupasReader/ViewModels/AudioExportDialogViewModel.cs:190-205, 246-265, 339-347`
  - **Descripción y causa raíz:** Pasar de M4B a MP3/WAV conserva `"...\MiLibro.m4b"` como ruta de carpeta destino. El callback de `ResolveFfmpegAvailabilityAsync` no comprueba `!IsExporting && !IsCompleted`.
  - **Escenario de fallo:** Exportar a MP3 tras haber seleccionado M4B crea un **directorio** llamado `MiLibro.m4b\`.
  - **Corrección:** Reconstruir ruta con `BuildDefaultOutputPath()` al cambiar de archivo a carpeta y guardar el callback FFmpeg con `!IsExporting && !IsCompleted`.

- [ ] **BUG-COM-13** · [Medio] · [Confirmado por análisis estático] — `BatchExportViewModel`: títulos `.tmp_<guid>` en PDF/EPUB, borrado tras cancelación y carrera en `Items`
  - **Ubicación:** `src/LupasReader/ViewModels/BatchExportViewModel.cs:326-371, 409-413, 436, 541-570`
  - **Descripción y causa raíz:** Pasa un `tempPath` con `.tmp_<32hex>` en `ExportOptions.OutputPath`, que `PdfExportService`/`EpubExportService` usan como título fallback interno. `CommitConvertedFile` no comprueba `ct.ThrowIfCancellationRequested()`. `AddFoldersAsync`/`ConfirmDeleteAndStart`/`RunConversionAsync` carecen de guarda `IsConverting`.
  - **Escenario de fallo:** Los EPUB/PDF sin `ComicInfo.xml` exportados por lotes quedan con título `"Comic01.tmp_9f2a4c..."`.
  - **Corrección:** Pasar `fullDestPath` (o `FallbackTitle`), comprobar cancelación antes de commitear/borrar originales y añadir guarda `IsConverting`.

- [ ] **BUG-COM-14** · [Medio] · [Confirmado por análisis estático] — `ComicCanvasControl`: rueda invertida en Modo Manga, `ZoomAtPoint` anulado en OCR, lupa congelada y animación pausada
  - **Ubicación:** `src/LupasReader/Controls/ComicCanvasControl.cs:462-474, 633-637, 679-705, 777-783`; `src/LupasReader/Views/ReaderView.axaml.cs:37-44, 1072-1086`
  - **Descripción y causa raíz:** Clic lateral y rueda comparten `PageTurnRequested` (se invierten ambos en RTL). `OcrOverlay_PointerWheelChanged` llama `ZoomAtPoint` antes de actualizar `_vm.ZoomFactor`. Faltan overrides de `OnPointerExited` (lupa) y `OnAttachedToVisualTree` (animación guiada).
  - **Escenario de fallo:** En Modo Manga, girar la rueda hacia abajo retrocede de página; sacar el ratón con lupa activa deja el círculo pegado.
  - **Corrección:** Separar `PageClickTurnRequested` de `PageWheelTurnRequested`; asignar `ZoomFactor` antes de `ZoomAtPoint`; implementar `OnPointerExited` y `OnAttachedToVisualTree`.

- [ ] **BUG-COM-15** · [Bajo] · [Confirmado por análisis estático] — Paneles flotantes sin clamping, settle timer de Webtoon desincronizado y cursor oculto sobre modales en fullscreen
  - **Ubicación:** `src/LupasReader/Views/ReaderView.axaml.cs:77-83, 415-492, 816-826, 1359-1379, 1464-1484, 1617-1638`
  - **Descripción y causa raíz:** `GuidedOptionsPanel`, `OcrDialogPanel` y `GuidedPanelTextPanel` pueden arrastrarse fuera de pantalla sin `FloatingPanelDragHelper`. `_isSyncingWebtoonPage` se desactiva antes de finalizar `_webtoonSettleTimer`. `_cursorHideTimer` no excluye modales OCR/Marcadores/Guiada.
  - **Corrección:** Reutilizar `FloatingPanelDragHelper`, alinear `_isSyncingWebtoonPage` con `StopWebtoonSettle` y ampliar las excepciones de `_cursorHideTimer`.

- [ ] **BUG-COM-16** · [Bajo] · [Confirmado por análisis estático] — Fuga de suscripciones a `LocalizationService.PropertyChanged` en ViewModels `IDisposable`
  - **Ubicación:** `src/LupasReader/ViewModels/BatchExportViewModel.cs:118-122, 417-422`; `ExportDialogViewModel.cs:73, 320-326`; `SettingsViewModel.cs:342-346, 1075-1085`
  - **Descripción y causa raíz:** Se suscriben con lambdas anónimas al singleton `_loc.PropertyChanged` y nunca se desuscriben en `Dispose()`.
  - **Escenario de fallo:** Instancias recreadas (en tests o múltiples ciclos de vida) quedan retenidas en memoria por `LocalizationService`.
  - **Corrección:** Usar un handler nombrado y retirarlo con `-=` en `Dispose()`.

---

## 7. Biblioteca y Explorador de Archivos

- [ ] **BUG-LIB-01** · [Crítico] · [Confirmado por análisis estático] — Mutación cross-thread de `ObservableCollection` y estado UI por `ConfigureAwait(false)` en `ExplorerViewModel`
  - **Ubicación:** `src/LupasReader/ViewModels/ExplorerViewModel.cs:2167-2231, 2269-2311, 2333-2367, 2401-2519`; `src/LupasReader/ViewModels/LibraryViewModel.cs:834-876`
  - **Descripción y causa raíz:** Los métodos `AddFilesToLibraryAsync`, `ConfirmNewCollectionDialogAsync`, `AddFolderToCollectionInternalAsync` y `AddFolderToLibraryAsync` usan `.ConfigureAwait(false)` y luego mutan propiedades enlazadas a UI (`IsInLibrary`, `IsCollectionExistsDialogOpen`) e invocan `LibraryChanged`, que dispara `Library.RefreshAsync()` sobre ThreadPool mutando `DisplayItems`, `DisplayRows`, `Breadcrumbs` y `TagFilterOptions`.
  - **Escenario de fallo:** Añadir cómics o carpetas a la Biblioteca desde el Explorador lanza `InvalidOperationException: Call from invalid thread` y deja la Biblioteca sin refrescar (o `IsLibraryLoading` atascado).
  - **Corrección:** Quitar `.ConfigureAwait(false)` en los `await` de ViewModel y despachar `ApplyRefreshSnapshot()` / `IsLibraryLoading` en `Dispatcher.UIThread.InvokeAsync` si `!CheckAccess()`.

- [ ] **BUG-LIB-02** · [Alto] · [Confirmado por análisis estático] — Carrera de cancelación deja archivos y carpetas permanentemente sin portada en `ExplorerViewModel`
  - **Ubicación:** `src/LupasReader/ViewModels/ExplorerViewModel.cs:52-53, 124-125, 1324-1476, 1511-1663`
  - **Descripción y causa raíz:** `CoverLoadedOrAttempted = true` y `PreviewLoadedOrAttempted = true` (campos `bool` no `volatile`) se escriben en background antes del `Dispatcher.UIThread.Post`. Si una corrida #2 arranca antes de ese `Post`, omite el ítem y luego el `Post` cancelado de corrida #1 lo descarta y resetea a `false`.
  - **Escenario de fallo:** Filtrar o buscar mientras cargan portadas deja tarjetas permanentemente vacías.
  - **Corrección:** Mutar esos flags únicamente en el hilo UI al aplicar el bitmap (o usar generación entera por ítem).

- [ ] **BUG-LIB-03** · [Alto] · [Confirmado por análisis estático] — `LibraryViewModel.IsLibraryLoading` queda atascado en `true` si un `Refresh()` síncrono interrumpe a `RefreshAsync()`
  - **Ubicación:** `src/LupasReader/ViewModels/LibraryViewModel.cs:822-856`; `src/LupasReader/Views/LibraryView.axaml:253-260`
  - **Descripción y causa raíz:** `RefreshAsync()` sale temprano en `if (generation != _refreshGeneration) return;` antes de `IsLibraryLoading = false;`, y `Refresh()` síncrono incrementa `_refreshGeneration` sin apagar `IsLibraryLoading`.
  - **Escenario de fallo:** Crear/renombrar/borrar una colección mientras refresca en segundo plano deja visible indefinidamente el overlay "Cargando...".
  - **Corrección:** Apagar `IsLibraryLoading = false` dentro de `ApplyRefreshSnapshot(...)` (y migrar mutaciones a `RefreshAsync()`).

- [ ] **BUG-LIB-04** · [Alto] · [Confirmado por análisis estático] — `LibraryScroll` tapa e intercepta clics sobre el botón "Inicio" de `HasNoVisibleItems` y el indicador `IsLibraryLoading`
  - **Ubicación:** `src/LupasReader/Views/LibraryView.axaml:239-270`
  - **Descripción y causa raíz:** Ambos `StackPanel` están declarados **antes** que `LibraryScroll` (sin `ZIndex`), y `LibraryScroll` solo se oculta cuando `IsEmpty == true`, no cuando `HasNoVisibleItems == true`.
  - **Escenario de fallo:** Entrar en una colección vacía muestra el botón "Inicio", pero hacer clic no hace nada porque `LibraryScroll` absorbe el evento.
  - **Corrección:** Declarar los paneles de estado vacío/carga después de `LibraryScroll` (o ocultar `LibraryScroll` con `!IsEmpty && !HasNoVisibleItems`).

- [ ] **BUG-LIB-05** · [Alto] · [Confirmado por análisis estático] — Múltiples bugs de ciclo de vida, fugas y carreras en `FileSystemWatcher` y carga incremental de `ExplorerViewModel`
  - **Ubicación:** `src/LupasReader/ViewModels/ExplorerViewModel.cs:200-201, 1168-1170, 1185-1305, 1689-1695, 2691-2999, 3097-3140`
  - **Descripción y causa raíz:** (1) `ScheduleWatcherFlush`/`ProcessPendingFsChanges` no comprueban `_disposed` (resurrección post-cierre). (2) `_incrementalCoverCts` y `_incrementalCoverSemaphore` nunca se disponen. (3) `LoadSingleIncrementalCoverAsync` lee `_allFilesInDir.Contains(item)` desde ThreadPool. (4) `_watcherNeedsFullReload` no cancela workers previos ni recrea `_watcher` si murió. (5) `SetupWatcher` arranca antes de terminar la enumeración inicial (duplicados/resurrección). (6) `DisposeBitmapsDelayed` se programa sin limpiar `CoverImage = null`/`PreviewCovers.Clear()`.
  - **Escenario de fallo:** Cerrar pestañas durante eventos de disco, desconectar USB o abrir carpetas activas con descargas produce duplicados, crashes de `List<T>` o fugas.
  - **Corrección:** Guardas `_disposed`, disponer CTS/semáforo, no leer `_allFilesInDir` en background, diferir `SetupWatcher` hasta terminar carga inicial, recrear watcher en error y limpiar referencias antes de disponer bitmaps.

- [ ] **BUG-LIB-06** · [Alto] · [Confirmado por análisis estático] — Data race leyendo diccionarios mutables de `LibraryViewModel` desde ThreadPool en `CreateAutoPreviewCoverFetcher`
  - **Ubicación:** `src/LupasReader/ViewModels/LibraryViewModel.cs:346, 946-953, 1264-1340`
  - **Descripción y causa raíz:** El delegado ejecutado en `Task.Run` captura `this` y lee 5 campos diccionario no `volatile` que `RebuildCollectionIndexes()` reemplaza secuencialmente en UI.
  - **Escenario de fallo:** Refrescar la biblioteca mientras se generan collages 2×2 puede leer mapas inconsistentes de generaciones distintas.
  - **Corrección:** Precalcular en el hilo UI la lista inmutable de hasta 4 orígenes y capturar solo esa lista + `_libraryRepo`.

- [ ] **BUG-LIB-07** · [Medio] · [Confirmado por análisis estático] — El selector de tamaño de tarjetas en `LibraryView` no persiste la preferencia ni notifica `CardScaleChanged`
  - **Ubicación:** `src/LupasReader/Views/LibraryView.axaml:186-197`; `src/LupasReader/ViewModels/LibraryViewModel.cs:754-798`
  - **Descripción y causa raíz:** El `ComboBox` enlaza directamente a `Library.CardScaleIndex`, saltándose `SetCardScaleIndex(index, persist: true)`.
  - **Escenario de fallo:** Cambiar el tamaño en el desplegable de la barra superior se pierde al reiniciar la app (mientras Ctrl+Rueda sí lo guarda).
  - **Corrección:** Mover persistencia y `CardScaleChanged?.Invoke()` a `OnCardScaleIndexChanged` (con flag `_suppressScalePersist`).

- [ ] **BUG-LIB-08** · [Medio] · [Confirmado por análisis estático] — `DriveComboBox` en `ExplorerView` queda en blanco tras pulsar Refrescar
  - **Ubicación:** `src/LupasReader/Views/ExplorerView.axaml:197-205`; `src/LupasReader/ViewModels/ExplorerViewModel.cs:536-553, 1915-1922`
  - **Descripción y causa raíz:** `Drives.Clear()` limpia la selección visual del `ComboBox` (`SelectedItem` `OneWay`), pero `_selectedDrive` conserva `"C:\\"`, por lo que reasignar el mismo valor no dispara `PropertyChanged`.
  - **Escenario de fallo:** Pulsar `↻` en Explorer deja vacío el desplegable de unidades.
  - **Corrección:** Actualizar `Drives` diferencialmente o emitir `OnPropertyChanged(nameof(SelectedDrive))` al final de `ApplyDrivesList()`.

- [ ] **BUG-LIB-09** · [Medio] · [Confirmado por análisis estático] — Hacer zoom en Vista Detalle de `ExplorerView` sobrescribe permanentemente `DetailColImageWidth`
  - **Ubicación:** `src/LupasReader/Views/ExplorerView.axaml.cs:48-63, 381-399`
  - **Descripción y causa raíz:** `_applyingDetailColLayout` se pone a `false` en el `finally` síncrono, antes de que el pase de layout asíncrono dispare `ColHeaderImage.SizeChanged`.
  - **Escenario de fallo:** Hacer zoom a 4.0× y volver a 1.0× deja la columna Imagen atascada en 160 px (en vez de 64 px) y la persiste en SQLite.
  - **Corrección:** Actualizar `DetailCol*Width` solo en respuesta al arrastre real del `GridSplitter` o resetear la bandera en `DispatcherPriority.Loaded`.

- [ ] **BUG-LIB-10** · [Medio] · [Confirmado por análisis estático] — Fuga de suscripciones a eventos en `LibraryView` y `ExplorerView` si `DataContextChanged` ocurre desconectadas
  - **Ubicación:** `src/LupasReader/Views/LibraryView.axaml.cs:54-91`; `src/LupasReader/Views/ExplorerView.axaml.cs:80-125`
  - **Descripción y causa raíz:** Se desuscriben en `DetachedFromVisualTree`, pero `DataContextChanged` vuelve a suscribir sin comprobar si la vista sigue adjunta al árbol visual.
  - **Escenario de fallo:** Reasignar `DataContext` o cerrar pestañas retiene el árbol visual completo en memoria.
  - **Corrección:** Verificar `_isAttached` (`GetVisualRoot() is not null`) antes de suscribir.

- [ ] **BUG-LIB-11** · [Medio] · [Confirmado por análisis estático] — Eliminar una colección sin cómics directos pero con subcolecciones la borra sin confirmación
  - **Ubicación:** `src/LupasReader/ViewModels/LibraryViewModel.cs:2124-2136`
  - **Descripción y causa raíz:** Solo comprueba `_directItemCounts.GetValueOrDefault(id) > 0`, ignorando `GetDirectChildCollections(id).Count > 0`.
  - **Escenario de fallo:** Borrar una colección padre que contiene `Shonen` y `Seinen` (sin obras directas) la elimina al instante sin confirmación, reparentando las hijas.
  - **Corrección:** Exigir confirmación si tiene ítems directos **o** subcolecciones hijas.

- [ ] **BUG-LIB-12** · [Medio] · [Confirmado por análisis estático] — Cuatro defectos en Drag & Drop de `LibraryView` / `LibraryViewModel`
  - **Ubicación:** `src/LupasReader/ViewModels/LibraryViewModel.cs:1738-1748, 1791-1806, 1859-1865, 1906-1909`; `src/LupasReader/Views/LibraryView.axaml.cs:403-416, 530-532`
  - **Descripción y causa raíz:** (1) `BeginDragValidation` no aplica `FilterTopLevelSelectedCollections` (muestra destino válido pero hace no-op). (2) `OnLibraryPointerReleased` no comprueba `MouseButton.Left` (soltar clic derecho ejecuta el drop). (3) `LibraryRefreshed` no cancela un drag activo. (4) Toast duplicado de `collectionMoveFailed` en L1803-1804.
  - **Corrección:** Aplicar `FilterTopLevelSelectedCollections` al validar, exigir `MouseButton.Left`, cancelar drag en `LibraryRefreshed` y eliminar el `else if` redundante.

- [ ] **BUG-LIB-13** · [Medio] · [Confirmado por análisis estático] — Selección mixta (`SelectAllFiles` / `SelectFile`) y contador de carpetas obsoleto en barra de estado de `ExplorerViewModel`
  - **Ubicación:** `src/LupasReader/ViewModels/ExplorerViewModel.cs:1264-1282, 1700-1740, 1844-1850, 2938-2942`; `src/LupasReader/Views/ExplorerView.axaml.cs:844-853`
  - **Descripción y causa raíz:** `SelectAllFiles` no deselecciona carpetas ni actualiza `FocusedDisplayIndex`; `ApplyFolderFilter` omite `UpdateStatusText()`.
  - **Escenario de fallo:** Seleccionar una carpeta, pulsar `Ctrl+A` y `Enter` abre la carpeta en vez de los archivos; la barra inferior puede mostrar "0 carpetas".
  - **Corrección:** Limpiar selección de carpetas y sincronizar foco en `SelectAllFiles`/`SelectFile`; llamar `UpdateStatusText()` en `ApplyFolderFilter()`.

- [ ] **BUG-LIB-14** · [Medio] · [Confirmado por análisis estático] — Duplicados ilimitados en `_priorityQueue` y `_folderPriorityQueue` durante scroll en `ExplorerView`
  - **Ubicación:** `src/LupasReader/ViewModels/ExplorerViewModel.cs:1317-1321, 1412, 1506-1510, 1574`; `src/LupasReader/Views/ExplorerView.axaml.cs:679-692`
  - **Descripción y causa raíz:** `CoverQueuedOrLoaded`/`PreviewQueuedOrLoaded` se marcan al desencolar, no al encolar, permitiendo miles de duplicados al hacer scroll.
  - **Corrección:** Deduplicar al encolar con bandera `int` y `Interlocked.CompareExchange`.

- [ ] **BUG-LIB-15** · [Bajo] · [Confirmado por análisis estático] — `LibraryViewModel.Dispose()` no detiene `_searchDebounce`
  - **Ubicación:** `src/LupasReader/ViewModels/LibraryViewModel.cs:740-752, 800-825`
  - **Descripción y causa raíz:** No detiene el `DispatcherTimer` ni guarda un flag `_disposed`, pudiendo ejecutar `RebuildDisplayItems()` tras el dispose.
  - **Corrección:** Añadir `_disposed`, llamar `_searchDebounce?.Stop()` en `Dispose()` y salir si `_disposed` en el tick.

- [ ] **BUG-LIB-16** · [Bajo] · [Confirmado por análisis estático] — Breadcrumb raíz vacío en Linux/macOS y progreso inconsistente para "Leídos" en `ExplorerViewModel`
  - **Ubicación:** `src/LupasReader/ViewModels/ExplorerViewModel.cs:488-492, 1298-1300, 2675-2689, 2882-2884`
  - **Descripción y causa raíz:** `"/".TrimEnd('/')` produce `""`. El porcentaje de progreso ignora `ReadingState == Read` (muestra 90 % en vez de 100 %, o 0 % en cómics de 1 página).
  - **Corrección:** Si `label` queda vacío, usar `root`; compartir helper de porcentaje respetando `Read => 100` y `Unread => 0`.

- [ ] **BUG-LIB-17** · [Bajo] · [Confirmado por análisis estático] — Fallos menores en enumeración, ordenación de persistencia, doble snapshot, `SidebarSplitter` y reset de scroll en `LibraryView`
  - **Ubicación:** `src/LupasReader/ViewModels/ExplorerViewModel.cs:422-482, 1138-1166, 1226-1240, 1291-1315`; `ExplorerView.axaml.cs:24-30, 332-345`; `LibraryView.axaml.cs:284-292`
  - **Descripción y causa raíz:** Un solo symlink roto aborta la enumeración de la carpeta; `TryNavigate` lanza dos `Task.Run` de persistencia sin orden; `RefreshLibraryBadges` dispara doble `GetAll()`; `ContentSplitGrid.ColumnDefinitions[0]` no ajusta `MaxWidth` al redimensionar; navegar entre colecciones en `LibraryView` no resetea `LibraryScroll.Offset`.
  - **Corrección:** Usar `IgnoreInaccessible = true` + `try/catch` por entrada; serializar persistencia; single-flight en `GetLibrarySnapshot()`; clamplear `MaxWidth` en `SizeChanged`; resetear `LibraryScroll.Offset` al cambiar `CurrentCollectionId`.

---

## 8. Shell Principal, Pestañas, Ajustes, Atajos, Arranque y Estilos/Localización

- [ ] **BUG-SHL-01** · [Crítico] · [Confirmado por análisis estático] — Race condition con pérdida silenciosa de persistencia de sesión y sobrescritura en apagado
  - **Ubicación:** `src/LupasReader/ViewModels/MainWindowViewModel.cs:1731-1785, 1870-1882`
  - **Descripción y causa raíz:** `_pendingSessionSnapshot` se asigna fuera de `lock (_sessionSaveGate)`, y `StartSessionSaveWorker()` comprueba `_sessionSaveTask.IsCompleted` (que sigue `false` entre salir del lock y `return;`). `SaveAllOnShutdown()` tampoco limpia `_pendingSessionSnapshot` antes de drenar el worker.
  - **Escenario de fallo:** Si un snapshot se publica justo cuando `SessionSaveLoop` decidió salir, el snapshot queda huérfano y jamás se guarda en SQLite; un worker lento (>2 s) en shutdown puede sobrescribir la sesión final o tocar `_sessionRepo` tras el `Dispose` de DI.
  - **Corrección:** Publicar `_pendingSessionSnapshot` bajo `_sessionSaveGate` y controlar el ciclo de vida del worker con un booleano `_sessionWorkerRunning` puesto a `false` dentro del mismo lock; limpiar pendiente bajo lock en `SaveAllOnShutdown()`.

- [ ] **BUG-SHL-02** · [Alto] · [Confirmado por análisis estático] — Captura de atajos en `HelpDialog` incapaz de capturar `Space`, `Enter`, `Tab`, `Ctrl+Tab`, flechas, `PgUp`/`PgDn`, `Home` y `End`
  - **Ubicación:** `src/LupasReader/Views/MainWindow.axaml.cs:776-788`; `Views/HelpDialog.axaml:80-108`; `ViewModels/HelpDialogViewModel.cs:181-244`
  - **Descripción y causa raíz:** `HandleCapturedKey(e)` corre en fase **Bubble** después de `if (e.Handled) return;`. `Button`, `ScrollViewer` y la navegación de foco consumen esas teclas antes de llegar a `MainWindow.OnKeyDown`.
  - **Escenario de fallo:** Reasignar `Página siguiente` a `Space`, `PageDown`, `Home` o `Tab` resulta imposible; `Space`/`Enter` cancelan la captura al reactivar el botón.
  - **Corrección:** Interceptar `HelpVm.IsOpen && (HelpVm.IsCapturingShortcut || HelpVm.HasConflict)` en fase `RoutingStrategies.Tunnel`.

- [ ] **BUG-SHL-03** · [Alto] · [Confirmado por análisis estático] — Escribir `'s'`/`'S'` en un `TextBox` dentro de Ajustes cierra el cajón de Ajustes
  - **Ubicación:** `src/LupasReader/Views/MainWindow.axaml.cs:978-1002`; `src/LupasReader/Views/SettingsDrawerView.axaml:345`
  - **Descripción y causa raíz:** En el bloque `SettingsVm.IsOpen`, se evalúa `sc.Matches(ShortcutAction.ToggleSettings, e)` (por defecto tecla `S` sin modificadores) **antes** de comprobar `FocusManager?.GetFocusedElement() is TextBox`.
  - **Escenario de fallo:** Escribir `_scans` en el campo `ExportFileSuffix` cierra bruscamente Ajustes al pulsar la primera `s`.
  - **Corrección:** Comprobar `Key.Escape` primero, luego omitir si hay `TextBox` enfocado, y solo entonces evaluar `ToggleSettings`/`ToggleHelp`.

- [ ] **BUG-SHL-04** · [Alto] · [Confirmado por análisis estático] — Falta de captura inicial y encapsulado de foco (`Tab`) en modales
  - **Ubicación:** `src/LupasReader/Views/MainWindow.axaml.cs:183-201, 938-1002`; `MainWindow.axaml:18-158, 333-335`; `SettingsDrawerView.axaml:1-10`; `HelpDialog.axaml:1-8`
  - **Descripción y causa raíz:** Solo se restaura foco al cerrar modales (`IsOpen == false`), nunca al abrirse. Ningún modal define `KeyboardNavigation.TabNavigation="Cycle"` ni deshabilita el `Grid` principal subyacente.
  - **Escenario de fallo:** Al abrir Ajustes/Ayuda/Exportar, el foco sigue en controles ocultos tras el backdrop; pulsar `Tab` saca el foco hacia botones de pestañas y vistas de fondo.
  - **Corrección:** Invocar `FocusActiveView` al abrir (`DispatcherPriority.Input`), añadir `TabNavigation="Cycle"` y deshabilitar el `Grid` de fondo mientras `HasBlockingModalOpen()`.

- [ ] **BUG-SHL-05** · [Alto] · [Confirmado por análisis estático] — Desincronización de recarga en vivo de plugins (OCR, Traducción, Diccionarios, Voces y Fuentes)
  - **Ubicación:** `src/LupasReader/ViewModels/SettingsViewModel.cs:1255, 1573-1574, 1661-1665, 1700-1701, 1725, 1768-1769, 1796`; `MainWindowViewModel.cs:311-319`
  - **Descripción y causa raíz:** `PluginsChanged` se dispara antes de que termine `RefreshPluginsInfo()` (fire-and-forget); `RefreshOcrModels` y `RefreshTranslationModels` no disparan `PluginsChanged`; y `MainWindowViewModel` nunca recarga fuentes en pestañas `EpubReaderViewModel` abiertas.
  - **Escenario de fallo:** Tras descargar modelos ONNX/traducción o añadir fuentes y pulsar "Actualizar", los lectores ya abiertos siguen mostrando el inventario antiguo hasta reabrir el documento.
  - **Corrección:** Esperar `await RefreshPluginsInfoAsync()` antes de emitir `PluginsChanged`, convertir los comandos `Refresh*` a `async Task` emitiendo el evento y añadir `RefreshFontsAsync()` en `EpubReaderViewModel`.

- [ ] **BUG-SHL-06** · [Alto] · [Confirmado por análisis estático] — Barra de pestañas: `ScrollViewer` dentro de `StackPanel` horizontal jamás activa scroll
  - **Ubicación:** `src/LupasReader/Views/MainWindow.axaml:47-105`
  - **Descripción y causa raíz:** Un `StackPanel` horizontal mide hijos con ancho infinito, por lo que `TabsScrollViewer` nunca restringe su `Viewport.Width` y expulsa pestañas y el botón `+` fuera de pantalla.
  - **Escenario de fallo:** Abrir 7–9 pestañas en una ventana de 900–1280 px oculta las últimas pestañas y el botón `+` sin scrollbar.
  - **Corrección:** Cambiar el `StackPanel` por `<Grid ColumnDefinitions="*,Auto">` (o `DockPanel` con `+` a la derecha).

- [ ] **BUG-SHL-07** · [Alto] · [Confirmado por análisis estático] — Pérdida de logs fatales en `AppDomain.CurrentDomain.UnhandledException` por escritura asíncrona sin `Flush()`
  - **Ubicación:** `src/LupasReader/App.axaml.cs:39-40`; `src/LupasReader/Services/LogService.cs:130-147`
  - **Descripción y causa raíz:** `LogService.Error` solo encola en un `Channel<T>` de fondo; cuando `e.IsTerminating == true`, el CLR mata el proceso antes de volcar al disco. Si `e.ExceptionObject` no es `Exception`, se pierde.
  - **Escenario de fallo:** Un crash en un hilo de fondo no deja traza en `lupas_reader.log`.
  - **Corrección:** Registrar `e.ExceptionObject?.ToString()` si no es `Exception` y llamar `logService.Flush(1500)` (o escritura síncrona de emergencia).

- [ ] **BUG-SHL-08** · [Alto] · [Confirmado por análisis estático] — `LogService.Flush()` puede colgarse todo el timeout (`DropOldest`) o volver sin vaciar en carrera con `Dispose`/`DeleteLog`
  - **Ubicación:** `src/LupasReader/Services/LogService.cs:28-33, 70-103, 195-201`
  - **Descripción y causa raíz:** El canal `DropOldest` puede descartar silenciosamente el ítem centinela `FlushSignal` sin completar su `tcs`; además, si `Dispose()` cierra el canal entre la comprobación `_disposed` y `TryWrite`, `Flush()` retorna sin esperar a `_workerTask`.
  - **Escenario de fallo:** Bajo alta carga `Flush()` espera los 2 000 ms completos; `DeleteLog()` puede borrar el fichero mientras `_workerTask` aún tiene entradas y lo recrea.
  - **Corrección:** Usar `itemDropped` en `BoundedChannelOptions` para completar `FlushSignal` si se descarta, `Interlocked.Exchange` para `_disposed`, y esperar `_workerTask.Wait(timeoutMs)` cuando `TryWrite` devuelva `false`.

- [ ] **BUG-SHL-09** · [Alto] · [Confirmado por análisis estático] — `ShortcutService.TrySwapConflict` valida el binding equivocado (sobrecarga incorrecta)
  - **Ubicación:** `src/LupasReader/Services/ShortcutService.cs:248-263, 309-322`
  - **Descripción y causa raíz:** L311 llama a `CanSwapConflict(targetAction, targetSlot, conflict)` (que valida el binding viejo) en lugar de la sobrecarga con `newBinding`, pero luego persiste `newBinding`.
  - **Escenario de fallo:** Si `newBinding` difiere del binding actual en `conflict`, puede generar atajos duplicados en el mismo ámbito.
  - **Corrección:** Pasar `newBinding`: `CanSwapConflict(targetAction, targetSlot, newBinding, conflict)`.

- [ ] **BUG-SHL-10** · [Medio] · [Verificado funcionalmente] — `ShortcutService.Matches(..., allowExtraShift: true)` ignora `Shift` cuando el atajo **requiere** `Shift`
  - **Ubicación:** `src/LupasReader/Services/ShortcutService.cs:192-207` (L203)
  - **Descripción y causa raíz:** Enmascara `~KeyModifiers.Shift` en **ambos** lados de la igualdad en vez de permitir solo un bit `Shift` adicional.
  - **Evidencia funcional:** *Probe 14* — Al enlazar `SwitchTab` a `Shift+F6`, `Matches(SwitchTab, Key.F6, KeyModifiers.None, allowExtraShift: true)` devolvió **`True`**.
  - **Corrección:** Cambiar L203 a `if (allowExtraShift && normMods == (binding.Modifiers | KeyModifiers.Shift)) return true;`.

- [ ] **BUG-SHL-11** · [Medio] · [Confirmado por análisis estático] — Desincronización memoria vs SQLite en `ShortcutService` y falta de validación `IsDisallowedBinding`
  - **Ubicación:** `src/LupasReader/Services/ShortcutService.cs:136-156, 287-376`
  - **Descripción y causa raíz:** Mutan `_activeBindings` **antes** de escribir en SQLite; tampoco rechazan `IsDisallowedBinding` (`Escape`, `Alt+F4`, solo modificadores) en `Load()` ni en los métodos mutadores.
  - **Escenario de fallo:** Un `SqliteException` deja los atajos en memoria divergentes respecto a la BD hasta reiniciar.
  - **Corrección:** Persistir primero y mutar `_activeBindings` solo tras éxito; validar `IsDisallowedBinding` en servicio y en `Load()`.

- [ ] **BUG-SHL-12** · [Medio] · [Confirmado por análisis estático] — Texto blanco sobre fondo blanco en botones de captura de atajos en tema Claro
  - **Ubicación:** `src/LupasReader/Styles/AppStyles.axaml:164-175`; `src/LupasReader/App.axaml:47`
  - **Descripción y causa raíz:** `Button.kbd-badge-btn:pointerover /template/ ContentPresenter` sobrescribe el fondo a `BgCardBrush` (`#ffffff` en tema Claro) mientras `Button.kbd-badge-btn.capturing` mantiene `Foreground="White"`.
  - **Escenario de fallo:** En tema Claro, al hacer clic en un botón de atajo para reasignarlo (con el cursor encima), el texto se vuelve invisible.
  - **Corrección:** Añadir selector `Button.kbd-badge-btn.capturing /template/ ContentPresenter` fijando `Background="{DynamicResource AccentBrush}"` y `Foreground="White"`.

- [ ] **BUG-SHL-13** · [Medio] · [Confirmado por análisis estático] — `LocalizationService.Translate`: corrupción de datos de usuario por `StripSmallHtml` post-interpolación y doble sustitución
  - **Ubicación:** `src/LupasReader/Services/LocalizationService.cs:107-117`
  - **Descripción y causa raíz:** `StripSmallHtml` se aplica **después** de sustituir `args`, mutilando etiquetas literales `<b>`/`<i>`/`<small>`/`<strong>` en nombres de archivo/colección; y los `string.Replace` secuenciales permiten doble sustitución si un argumento contiene `{otroKey}`. *(Nota: en Probe 9 se comprobó que `toast.collectionCreated` no lleva placeholder `{name}`; el impacto real afecta a claves con placeholders como `library.collectionExists`.)*
  - **Escenario de fallo:** Una colección llamada `Vol. 1 <b>Extra</b>` aparece como `Vol. 1 Extra` en el aviso `library.collectionExists` (donde `{name}` sí se interpola antes de `StripSmallHtml`).
  - **Corrección:** Aplicar `StripSmallHtml` sobre la plantilla **antes** de interpolar y sustituir placeholders en una sola pasada con Regex.

- [ ] **BUG-SHL-14** · [Medio] · [Confirmado por análisis estático] — `App.axaml.cs`: carrera entre inicialización de sesión e IPC entrante + fuga de handlers estáticos
  - **Ubicación:** `src/LupasReader/App.axaml.cs:39-42, 57-90, 132-144`
  - **Descripción y causa raíz:** `StartListening` acepta mensajes IPC antes de terminar `ObserveInitializeSessionAsync` y sin flag `_shuttingDown`; `UnhandledException`/`UnobservedTaskException` nunca se desuscriben; en `DisposeShutdownResources` se pasa `log` al disponer `ServiceProvider` que posee `log`.
  - **Escenario de fallo:** Abrir dos archivos simultáneamente desde el explorador o cerrar durante un evento IPC compite con la restauración de sesión o `vm` ya dispuesto.
  - **Corrección:** Esperar/serializar la tarea de inicialización antes de procesar IPC, comprobar `volatile bool _shuttingDown`, desuscribir eventos globales en `ShutdownRequested` y pasar `log: null` al disponer `ServiceProvider`.

- [ ] **BUG-SHL-15** · [Medio] · [Confirmado por análisis estático] — `FileAssociationService`: falsos positivos en Windows 10/11 (`UserChoice` ignorado) y registro roto vía `dotnet.exe`
  - **Ubicación:** `src/LupasReader/Services/FileAssociationService.cs:42-44, 86-127`
  - **Descripción y causa raíz:** `IsExtensionAssociatedWindows` ignora `Explorer\FileExts\{ext}\UserChoice` y devuelve `true` con solo existir en `OpenWithProgids`. `Environment.ProcessPath` no rechaza `dotnet.exe`. Sobrescribe el valor por defecto previo sin restaurarlo.
  - **Escenario de fallo:** En Windows 11 con Edge como visor PDF, marcar `.pdf` muestra "asociado" pero sigue abriendo Edge; ejecutar con `dotnet LupasReader.dll` registra `dotnet.exe "%1"`.
  - **Corrección:** Leer `UserChoice\ProgId`, rechazar `dotnet.exe`, registrar `Capabilities\FileAssociations` y ofrecer enlace a `ms-settings:defaultapps`.

- [ ] **BUG-SHL-16** · [Medio] · [Confirmado por análisis estático] — `OpenAdjacentComicAsync`: sobrescritura de pestaña tras `await`, fuga de `ExplorerViewModel`, duplicado EPUB e incumplimiento de `IsNotInLibrary`
  - **Ubicación:** `src/LupasReader/ViewModels/MainWindowViewModel.cs:805-825`
  - **Descripción y causa raíz:** Tras `FindSiblingComic` no valida `!_disposed` ni que `ActiveTab` siga siendo la misma (y `SetReader()` no llama `DetachExplorer`). Solo busca duplicados `IsReaderMode` (omite `IsEpubMode`/`IsPending`) y omite `addToLibrary: !reader.IsNotInLibrary`.
  - **Escenario de fallo:** Pulsar `Ctrl+Derecha` en un cómic abierto sin añadir a Biblioteca sí añade el siguiente; cambiar de pestaña en una carpeta de red lenta sobrescribe la nueva pestaña.
  - **Corrección:** Validar `ReferenceEquals(ActiveTab, targetTab) && ReferenceEquals(targetTab.Reader, reader)` tras el `await`, buscar en todos los modos y pasar `addToLibrary: !isNotInLibrary`.

- [ ] **BUG-SHL-17** · [Medio] · [Confirmado por análisis estático] — Desincronización de `IsLoading`/`_loadingCount` en backup/importación y falta de guard `_disposed` en `OnDrop`/aperturas
  - **Ubicación:** `src/LupasReader/ViewModels/MainWindowViewModel.cs:351-364, 759-793, 827-864, 1552-1575, 1637-1663`; `Views/MainWindow.axaml.cs:680-721`
  - **Descripción y causa raíz:** `SaveLibraryAsync`/`ImportLibraryCoreAsync` escriben `IsLoading = true/false` sin usar `BeginLoading`/`EndLoading`. `OnDragOver`/`OnDrop` solo comprueban `BatchExportVm.IsOpen`, no `HasBlockingModalOpen()` ni `IsLoading`. Falta guard `_disposed` en `OpenComicAsync`, `OpenClipboardComicAsync` y el bucle de `OnDrop`.
  - **Escenario de fallo:** Soltar un archivo durante importación de librería retira el overlay bloqueante mientras SQLite sigue mutando.
  - **Corrección:** Usar `BeginLoading`/`EndLoading`, bloquear `OnDragOver`/`OnDrop` con modales abiertos y comprobar `_disposed` antes y después de cada `await`.

- [ ] **BUG-SHL-18** · [Medio] · [Confirmado por análisis estático] — Desincronización de `IsFullscreen` cuando el SO o `BringWindowToFront` sale de pantalla completa
  - **Ubicación:** `src/LupasReader/Views/MainWindow.axaml.cs:132-136, 395-406`
  - **Descripción y causa raíz:** `PropertyChanged` de `WindowStateProperty` solo sincroniza `IsMaximized`, nunca `IsFullscreen`.
  - **Escenario de fallo:** Entrar en `F11`, minimizar (`Win+D`) y abrir otro archivo vía IPC deja `WindowState = Normal` con `_vm.IsFullscreen == true` (sin barra de título ni pestañas).
  - **Corrección:** Sincronizar `_vm.OnWindowFullscreenChanged(WindowState == WindowState.FullScreen)` en `PropertyChanged`.

- [ ] **BUG-SHL-19** · [Medio] · [Confirmado por análisis estático] — `NextComic`/`PrevComic` devoran teclas fuera del lector de cómics y bloqueo rígido de `ToggleSettings` en Explorador
  - **Ubicación:** `src/LupasReader/Views/MainWindow.axaml.cs:1126-1137, 1230-1235`
  - **Descripción y causa raíz:** `NextComic`/`PrevComic` consumen `e.Handled = true` aunque `!_vm.IsReaderActive`; `ToggleSettings` se bloquea en Explorador incluso si se reasignó con modificadores (p. ej. `Ctrl+,`).
  - **Escenario de fallo:** Reasignar `NextComic` a `F5` o `Alt+Derecha` rompe esa tecla en Biblioteca y Explorador.
  - **Corrección:** Exigir `&& _vm.IsReaderActive` en `NextComic`/`PrevComic`; en Explorador bloquear `ToggleSettings` solo si `e.KeyModifiers == KeyModifiers.None`.

- [ ] **BUG-SHL-20** · [Medio] · [Confirmado por análisis estático] — Fugas y estados retenidos en ciclo de vida de pestañas y apertura concurrente duplicada
  - **Ubicación:** `src/LupasReader/ViewModels/MainWindowViewModel.cs:827-864, 1274-1285, 1897-1909`; `Views/MainWindow.axaml.cs:161-165, 1593-1603`
  - **Descripción y causa raíz:** (1) `Dispose()` anula `_observedEpubVm` antes de `ActiveTab = null`, omitiendo la desuscripción. (2) `ReturnActiveTabToLibrary()` no limpia `_pendingContinue*` ni `IsContinueDialogOpen`. (3) `Deactivated` y cambio de pestaña no apagan `PreviewOriginal`/`MagnifierActive`. (4) `OpenComicAsync` no marca la pestaña con `filePath` antes del `await`, permitiendo abrir dos pestañas duplicadas en doble clic/drop concurrente.
  - **Corrección:** Desuscribir `_observedEpubVm` antes de anularlo; limpiar estado pendiente al resetear pestaña; apagar lupa y vista original en `Deactivated`/cambio de pestaña; deduplicar aperturas en vuelo por ruta.

- [ ] **BUG-SHL-21** · [Medio] · [Confirmado por análisis estático] — Prioridad invertida de `IsAdjacentComicDialogOpen` frente a overlays internos del lector
  - **Ubicación:** `src/LupasReader/Views/MainWindow.axaml.cs:1004-1075`; `MainWindow.axaml:111-199`
  - **Descripción y causa raíz:** En el árbol visual `IsAdjacentComicDialogOpen` está encima de `ReaderView`/`EpubReaderView`, pero en `OnKeyDown` se comprueba después de `IsSavePresetOpen`, `IsOcrResultOpen`, `IsBookmarkDialogOpen` y `IsNoteModalOpen`.
  - **Escenario de fallo:** Con OCR abierto, si aparece "Siguiente cómic", `Enter`/`Space`/`Escape` actúan sobre el panel OCR oculto debajo.
  - **Corrección:** Evaluar `IsAdjacentComicDialogOpen` antes que los overlays internos de lectores.

- [ ] **BUG-SHL-22** · [Medio] · [Confirmado por análisis estático] — `PlatformService`: bloqueo global del portapapeles de Windows durante decodificación y pérdida de estado Maximizado
  - **Ubicación:** `src/LupasReader/Services/PlatformService.cs:82-97, 430-479`
  - **Descripción y causa raíz:** `TryReadWindowsClipboardPayload` ejecuta `SKBitmap.Decode` y `ConvertToPng` **dentro** de `OpenClipboard`/`CloseClipboard` (bloqueando al SO durante cientos de ms y sin reintentos). `BringWindowToFront` fuerza `win.WindowState = WindowState.Normal` antes de `ShowWindow(SwRestore)`, destruyendo el estado Maximizado previo.
  - **Escenario de fallo:** Minimizar LupasReader maximizado y abrir un `.cbz` por doble clic lo restaura des-maximizado; pegar capturas 4K bloquea el portapapeles global.
  - **Corrección:** Copiar solo bytes crudos dentro de `OpenClipboard` y decodificar fuera (con reintentos); en Windows llamar `ShowWindow(SwRestore)` sin forzar `WindowState.Normal`.

- [ ] **BUG-SHL-23** · [Bajo] · [Confirmado por análisis estático] — `HiddenControlFocusGuard` invoca `restore()` aunque el `TopLevel` esté oculto o cerrándose
  - **Ubicación:** `src/LupasReader/Services/HiddenControlFocusGuard.cs:44-53`
  - **Descripción y causa raíz:** La rama con `CustomRestoreHandlers` no verifica `topLevel.IsEffectivelyVisible`.
  - **Corrección:** Añadir `if (!topLevel.IsEffectivelyVisible) return;` al inicio del callback en `Dispatcher.UIThread.Post`.

- [ ] **BUG-SHL-24** · [Bajo] · [Confirmado por análisis estático] — `AppStyles.axaml`: salto de layout y foco pegajoso por `:focus` + cambio de `BorderThickness` (`0` → `2`)
  - **Ubicación:** `src/LupasReader/Styles/AppStyles.axaml:40-43, 69-72, 94-97, 111-114`
  - **Descripción y causa raíz:** Un clic de ratón deja borde de foco persistente y desplaza el icono 1–2 px.
  - **Corrección:** Usar `:focus-visible` y mantener `BorderThickness` constante (borde `Transparent` en reposo).

- [ ] **BUG-SHL-25** · [Bajo] · [Confirmado por análisis estático] — `Program.cs`: pérdida silenciosa de archivo cuando `SendToPrimary` falla en arranque lento y silencio ante `--reset`
  - **Ubicación:** `src/LupasReader/Program.cs:13-20`
  - **Descripción y causa raíz:** Ignora el booleano devuelto por `SendToPrimary(fileArg)`; el Mutex se adquiere antes de abrir el pipe en `App.axaml.cs`. `--reset` en segunda instancia enfoca la primera sin avisar.
  - **Corrección:** Iniciar escucha IPC antes (con cola temprana) o aumentar reintentos y notificar/loguear si `SendToPrimary` falla.

- [ ] **BUG-SHL-26** · [Bajo] · [Confirmado por análisis estático] — Recorte de `EpubMaxWidth > 2400`, modales más altos que `MinHeight="600"` y `BatchProgressPanel` fuera de viewport
  - **Ubicación:** `src/LupasReader/Views/SettingsDrawerView.axaml:11, 464`; `HelpDialog.axaml:9`; `MainWindow.axaml:9`; `MainWindow.axaml.cs:137`
  - **Descripción y causa raíz:** El slider de `EpubMaxWidth` tiene `Maximum="2400"` (TwoWay) aunque el backend admite `4000`; `SettingsDrawerView` (`635`) y `HelpDialog` (`640`) superan `MinHeight="600"`; `SizeChanged` no re-acota `_batchProgressTransform`.
  - **Corrección:** Subir `Maximum="4000"`, usar `MaxHeight` responsivo y re-clampear `_batchProgressTransform` en `SizeChanged`.

- [ ] **BUG-SHL-27** · [Bajo] · [Confirmado por análisis estático] — I/O síncrono y lecturas repetitivas del Registro de Windows por `SettingsVm.LoadFromAppSettings()` con Ajustes cerrados
  - **Ubicación:** `src/LupasReader/ViewModels/MainWindowViewModel.cs:290, 876-881, 1238, 1255`; `SettingsViewModel.cs:368-435`
  - **Descripción y causa raíz:** Cambiar zoom en Biblioteca o ancho de miniaturas dispara `RefreshDatabaseSize()`, `RefreshLogInfo()` y `RefreshFileAssociations()` (14 claves de Registro) aunque el cajón de Ajustes esté cerrado.
  - **Corrección:** Separar sincronización ligera en memoria (`SyncFromAppSettings()`) del I/O (solo al abrir Ajustes/pestaña).
