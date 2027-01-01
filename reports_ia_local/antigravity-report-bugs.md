# Informe de Bugs y Riesgos Técnicos — LupasReader (`src/LupasReader`)

> **Alcance:** Auditoría línea a línea exclusiva de `src/LupasReader` (138 archivos, 74.386 líneas físicas; excluyendo `bin/` y `obj/`).  
> **Verificación:** Todos los hallazgos de criticidad **Alta (P1)** fueron contrastados directamente en el código fuente.  
> **Rol:** Experto en Diseño Técnico, Analista Programador Senior y de Arquitectura.

---

## 1. Resumen ejecutivo y estadísticas

Se han identificado y catalogado **48 bugs y riesgos técnicos verificables** (0 Críticos confirmados como corrupción/ejecución remota directa sin interacción; **12 Altos**, **21 Medios** y **15 Bajos**), además de la deuda transversal detectada por el análisis estático automatizado:

- **251 bloques `catch` vacíos o triviales** (de los cuales numerosos son `catch { }` desnudos sin filtro de excepción ni log).
- **8 métodos `async void`** (incluyendo el helper genérico `ExplorerView.RunExplorerAsync`).
- **10 llamadas síncronas a `.Result` / `.GetAwaiter().GetResult()`**.
- **3 usos de `Thread.Sleep`** (`OpenAlAudioPlayer.cs` x2, `SingleInstanceService.cs` x1).
- **17 llamadas a `Process.Start`**, **23 bloques/métodos `unsafe`** y **35 implementaciones de `IDisposable`**.
- **0 llamadas a `GC.Collect`**.

### Distribución por Criticidad

| Criticidad | Cantidad | % |
| --- | ---: | ---: |
| **Crítico (P0)** | 0 | 0,0 % |
| **Alto (P1)** | 12 | 25,0 % |
| **Medio (P2)** | 21 | 43,8 % |
| **Bajo (P3)** | 15 | 31,2 % |
| **Total** | **48** | **100,0 %** |

### Distribución por Tipo

| Tipo | P1 (Alto) | P2 (Medio) | P3 (Bajo) | Total |
| --- | ---: | ---: | ---: | ---: |
| **Concurrencia / Threading** | 5 | 4 | 3 | 12 |
| **Memoria / Recursos Nativos (`IDisposable`)** | 3 | 4 | 1 | 8 |
| **Seguridad / Validación** | 3 | 4 | 1 | 8 |
| **Lógica / Funcional / NLP** | 1 | 3 | 5 | 9 |
| **UI / Avalonia** | 0 | 2 | 2 | 4 |
| **Persistencia / SQLite** | 0 | 2 | 1 | 3 |
| **Rendimiento / I/O** | 0 | 2 | 1 | 3 |
| **Localización / Portabilidad** | 0 | 0 | 1 | 1 |
| **Total** | **12** | **21** | **15** | **48** |

---

## 2. Criterios de clasificación

- **Crítico (P0):** pérdida segura de datos, corrupción silenciosa generalizada, RCE o crash determinista en el flujo normal de arranque/lectura.
- **Alto (P1):** crash nativo / *use-after-free* posible, deadlock/bloqueo indefinido, exposición de seguridad por validación ausente, fallo recurrente bajo concurrencia (`SQLITE_BUSY`), pérdida silenciosa de excepciones críticas o degradación severa de funcionalidad principal.
- **Medio (P2):** fugas moderadas de recursos/eventos, riesgo de DoS ante archivos malformados, inconsistencias de caché o de estado en casos límite, degradación notable de rendimiento/memoria o deuda técnica que propicia regresiones.
- **Bajo (P3):** defectos menores de UX/accesibilidad, edge cases improbables, inconsistencias de localización, código muerto o *smells* de mantenibilidad.

---

## 3. Catálogo de bugs — Criticidad ALTA (P1)

### BUG-001 — `SharedBitmap.Lease` es un `readonly struct` copiable sin protección contra doble `Dispose()`
- **Criticidad:** Alto (P1) · **Tipo:** Memoria / Recursos Nativos
- **Ubicación:** `src/LupasReader/Models/SharedBitmap.cs:L39-L48`, `L60-L78`
- **Causa raíz:** `Lease` guarda `readonly SharedBitmap? _owner` y `Dispose()` invoca directamente `_owner?.Release()`. Al ser tipo valor, copiar la struct o llamar `Dispose()` dos veces decrementa `_refCount` dos veces por un único `TryAddRef()`.
- **Impacto:** Liberación prematura del `SKBitmap` nativo mientras el compositor de Avalonia u otro consumidor activo aún lo lee (riesgo de *use-after-free* / crash nativo).
- **Corrección:** Convertir `Lease` en clase o respaldarlo con un token `Interlocked.Exchange(ref _owner, null)` para garantizar liberación única.

### BUG-002 — Transacciones `DEFERRED` en operaciones lectura-luego-escritura en SQLite (`SQLITE_BUSY` inmediato)
- **Criticidad:** Alto (P1) · **Tipo:** Concurrencia / Threading (SQLite)
- **Ubicación:** `src/LupasReader/Data/ExplorerRepository.cs:L54-L103` (`UpsertCover`), `LibraryRepository.cs:L278, L324, L348, L402, L421, L655, L776, L868, L905, L936, L959`, `SessionRepository.cs:L43`, `SettingsRepository.cs:L341`, `ShortcutRepository.cs:L80`
- **Causa raíz:** `conn.BeginTransaction()` inicia por defecto transacciones `DEFERRED`. En SQLite, escalar de lectura a escritura de forma concurrente falla con **`SQLITE_BUSY` inmediato** sin esperar `busy_timeout=5000`.
- **Impacto:** Errores intermitentes `SQLite Error 5: 'database is locked'` al guardar portadas del explorador, etiquetas o colecciones en paralelo con otras escrituras.
- **Corrección:** Crear un helper `AppDatabase.BeginWriteTransaction(conn)` que use `deferred: false` (`BEGIN IMMEDIATE`).

### BUG-003 — Ausencia total de `FOREIGN KEY` y `PRAGMA foreign_keys=ON`
- **Criticidad:** Alto (P1) · **Tipo:** Seguridad / Validación (Integridad de datos)
- **Ubicación:** `src/LupasReader/Data/AppDatabase.cs:L80-L87`, `L125-L250`; `LibraryRepository.cs:L860-L878`
- **Causa raíz:** Ninguna tabla declara restricciones `FOREIGN KEY` y `PRAGMA foreign_keys=ON` no se ejecuta nunca. Además `SetItemsCollection` no valida que `collectionId` exista.
- **Impacto:** Cualquier fallo u omisión manual deja registros huérfanos o libros asignados a colecciones inexistentes (invisibles en la biblioteca).
- **Corrección:** Validar `collectionId` en `SetItemsCollection`, activar `PRAGMA foreign_keys=ON` y migrar FKs con `ON DELETE CASCADE` / `SET NULL`.

### BUG-004 — `PlatformService.OpenUrl` ejecuta `Process.Start` sin validar esquema
- **Criticidad:** Alto (P1) · **Tipo:** Seguridad / Validación
- **Ubicación:** `src/LupasReader/Services/PlatformService.cs:L330-L338`
- **Causa raíz:** `OpenUrl(string url)` lanza `Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })` sin comprobar si el esquema es `http` o `https`.
- **Impacto:** Riesgo de abrir `file://`, ejecutables locales o manejadores de protocolo arbitrarios si llega una URL no confiable.
- **Corrección:** Validar con `Uri.TryCreate(url, UriKind.Absolute, out var uri)` y aceptar únicamente `http` y `https`.

### BUG-005 — `EpubReaderView.HandleLinkClicked` ejecuta `Process.Start` sin allowlist local de esquemas
- **Criticidad:** Alto (P1) · **Tipo:** Seguridad / Validación
- **Ubicación:** `src/LupasReader/Views/EpubReaderView.axaml.cs:L2141-L2158`
- **Causa raíz:** Confía exclusivamente en `EpubHtmlParser.IsExternalUrl(href)` sin aplicar una allowlist explícita (`http`, `https`, `mailto`) justo antes de `Process.Start(..., UseShellExecute = true)`.
- **Impacto:** Un EPUB manipulado podría intentar invocar protocolos o ejecutables no deseados si la heurística de `IsExternalUrl` es permisiva.
- **Corrección:** Aplicar allowlist `uri.Scheme is "http" or "https" or "mailto"` inmediatamente antes de `Process.Start`.

### BUG-006 — Contexto OpenAL *thread-local* no activado al invocar operaciones desde otros hilos
- **Criticidad:** Alto (P1) · **Tipo:** Concurrencia / Recursos Nativos
- **Ubicación:** `src/LupasReader/Services/Epub/OpenAlAudioPlayer.cs:L186-L290`, `L330-L435`, `L493-L561`
- **Causa raíz:** `alcMakeContextCurrent(_context)` solo se ejecuta en `EnsureOpen()`, pero `Pause()`, `Resume()`, `Stop()`, `SetVolume()`, `TryGetPlaybackPosition()` y `CloseDeviceLocked()` se llaman desde otros hilos sin asegurar que `_context` sea actual en ese hilo.
- **Impacto:** Fallos silenciosos, buffers sin liberar o afectación cruzada si coexiste más de un contexto OpenAL.
- **Corrección:** Invocar `EnsureCurrentContextLocked()` bajo `_sync` o encapsular OpenAL en un hilo dedicado.

### BUG-007 — `DownloadWindowsFfmpegAsync` crea `HttpClient` por llamada y no acota el tamaño de descarga
- **Criticidad:** Alto (P1) · **Tipo:** Memoria / Recursos Nativos (Red/Disco)
- **Ubicación:** `src/LupasReader/Services/Epub/AudioExportService.cs:L196-L220`
- **Causa raíz:** Crea `new HttpClient` en cada intento y copia el stream completo a disco sin comprobar `ContentLength` ni cortar al superar un máximo antes del SHA-256.
- **Impacto:** Posible agotamiento de espacio en disco o sockets ante respuestas HTTP anómalas.
- **Corrección:** Reutilizar `HttpClient` estático y aplicar `MaxFfmpegZipBytes` (p. ej. 300 MiB).

### BUG-008 — `PiperVoiceDiscovery.MirrorToPreparedFolder` no invalida copias `.prepared` al actualizar modelos de igual/menor tamaño
- **Criticidad:** Alto (P1) · **Tipo:** Lógica / Funcional
- **Ubicación:** `src/LupasReader/Services/Epub/PiperVoiceDiscovery.cs:L259-L283`
- **Causa raíz:** Solo recopia `modelDst` si `Length` es estrictamente menor que el origen, y `configDst` solo si `!File.Exists(configDst)`.
- **Impacto:** Si el usuario actualiza un modelo Piper con tamaño igual o menor (o modifica su `.json`), la app seguirá usando indefinidamente el modelo obsoleto en `.prepared`.
- **Corrección:** Comparar también `LastWriteTimeUtc` (o manifiesto `.source` con hash/tamaño) y recopiar `modelDst`, `configDst` y `tokens.txt` cuando cambie el origen.

### BUG-009 — Polling WinRT en `WindowsOcrService` sin timeout interno
- **Criticidad:** Alto (P1) · **Tipo:** Concurrencia / Threading
- **Ubicación:** `src/LupasReader/Services/Ocr/WindowsOcrService.cs:L184-L225`
- **Causa raíz:** El bucle `while (true)` espera a `PollAsyncOperation` sin un límite de tiempo propio; solo termina si el llamador cancela `ct`.
- **Impacto:** Bloqueo indefinido del worker thread reteniendo objetos COM nativos (`engine`, `swBitmap`, `asyncOp`) si WinRT se cuelga.
- **Corrección:** Enlazar un `CancellationTokenSource` con `CancelAfter(30s)`, llamar `TryCancelAsyncOperation(asyncOp)` y devolver error controlado.

### BUG-010 — Decoding greedy en `OnnxTranslationService` sin detección de ciclos de n-gramas
- **Criticidad:** Alto (P1) · **Tipo:** Lógica / Funcional (NLP)
- **Ubicación:** `src/LupasReader/Services/Translation/OnnxTranslationService.cs:L571-L584`
- **Causa raíz:** Solo detecta repeticiones de 1 token consecutivo (`lastToken` x12), no ciclos de 2–8 tokens.
- **Impacto:** Bucles repetitivos (`"de la de la..."`) que agotan hasta 512 pasos de decoder en CPU, degradando calidad y latencia.
- **Corrección:** Detectar ciclos de n-gramas recientes (2–8) y considerar penalización de repetición o beam search ligero.

### BUG-011 — Acceso concurrente no sincronizado a `List<ExplorerFileItemViewModel> _allFilesInDir`
- **Criticidad:** Alto (P1) · **Tipo:** Concurrencia / Threading
- **Ubicación:** `src/LupasReader/ViewModels/ExplorerViewModel.cs:L3040-L3076`
- **Causa raíz:** `LoadSingleIncrementalCoverAsync` llama `_allFilesInDir.Contains(item)` desde un hilo del ThreadPool tras `await ...ConfigureAwait(false)`, mientras el hilo UI muta `_allFilesInDir` (`Add`/`Remove`/`Clear`).
- **Impacto:** Posibles `IndexOutOfRangeException` o corrupción de estado al navegar rápidamente o recibir eventos del `FileSystemWatcher`.
- **Corrección:** Validar mediante contador de generación (`Volatile.Read(ref _fileLoadGen)`) en el ThreadPool y comprobar `_allFilesInDir.Contains(item)` únicamente en `Dispatcher.UIThread.Post`.

### BUG-012 — `async void RunExplorerAsync` con `catch { }` vacío + carreras de `Dispose()` en VMs
- **Criticidad:** Alto (P1) · **Tipo:** Concurrencia / Memoria / Recursos Nativos
- **Ubicación:**
  - `src/LupasReader/Views/ExplorerView.axaml.cs:L583-L593` (`RunExplorerAsync`)
  - `src/LupasReader/ViewModels/EpubReaderViewModel.cs:L1215-L1228` (`Dispose()` no espera `_chapterLoadTask` ni `_ttsNextChapterLoadTask`)
  - `src/LupasReader/ViewModels/ReaderViewModel.cs:L4370-L4402` (`Dispose()` libera `_source`/`_cache`/`_thumbLoadGate` sin drenar tareas)
  - `src/LupasReader/ViewModels/AudioExportDialogViewModel.cs:L18, L381, L476, L538-L553` (sin `IDisposable` y `Cancel()` sin guarda `ObjectDisposedException`)
- **Causa raíz:** `RunExplorerAsync` traga toda excepción inesperada en silencio; los cierres de pestaña/diálogo liberan recursos compartidos mientras aún hay tareas de fondo activas.
- **Impacto:** Fallos silenciosos difíciles de depurar, `ObjectDisposedException` intermitentes en segundo plano y tareas huérfanas tras cerrar `AudioExportWindow`.
- **Corrección:** Reemplazar `RunExplorerAsync` por `FireAndForget` con logging; encadenar `Task.WhenAll` de tareas activas antes de disponer `_book`/`_source`/`_cache`; implementar `IDisposable` en `AudioExportDialogViewModel`.

---

## 4. Catálogo de bugs — Criticidad MEDIA (P2)

| ID | Título | Tipo | Ubicación (`src/LupasReader/...`) | Causa raíz / Impacto / Corrección |
| --- | --- | --- | --- | --- |
| **BUG-013** | Recursión sin límite en parsers HTML, CSS y FB2 (`StackOverflowException`) | Seguridad / Validación | `Services/Epub/EpubHtmlParser.cs:L581-L794, L925-L995`; `EpubCssParser.cs:L251-L315`; `Fb2Parser.cs:L358-L382` | Sin `MaxNestingDepth`; un archivo con miles de nodos anidados aborta el proceso. Añadir tope (p. ej. 128). |
| **BUG-014** | Regex sin `matchTimeout` en parsers externos (riesgo ReDoS) | Seguridad / Validación | `Services/Epub/MarkdownBookParser.cs:L731, L190`; `EpubHtmlParser.cs:L1200-L1224`; `EpubBook.cs:L991-L1005`; `StarDictService.cs:L693-L702`; `EpubCssParser.cs:L1019-L1026` | Ningún `[GeneratedRegex]` define `matchTimeoutMilliseconds`. Especialmente crítico en `InlineTokenRegex`. Añadir timeout de 250–1000 ms. |
| **BUG-015** | `XmlReaderSettings` sin `MaxCharactersInDocument` | Seguridad / Validación | `Services/Epub/EpubBook.cs:L912-L917`; `EpubHtmlParser.cs:L514-L533`; `Fb2Parser.cs:L231-L236` | Protege XXE/entidades pero no expansión masiva de nodos XML. Establecer `MaxCharactersInDocument` y reutilizar instancia estática. |
| **BUG-016** | `PluginDownloadService` no re-verifica SHA-256 en archivos ya existentes | Seguridad / Validación | `Services/PluginDownloadService.cs:L480-L505, L530-L561` | `if (File.Exists && Length > 0) continue;` ignora corrupción o truncado. Verificar hash si el catálogo lo provee. |
| **BUG-017** | Falta de `PointerCaptureLost` en 4 paneles arrastrables/redimensionables de `EpubReaderView` | UI / Avalonia | `Views/EpubReaderView.axaml:L419-L423, L505-L508, L848-L852, L884-L888, L981-L999`; `.cs:L2147-L2707` | Nunca se invocan `CancelDrag()` / `CancelResize()` de `FloatingPanelDragHelper`; el panel queda pegado al ratón al perder captura. |
| **BUG-018** | Desuscripción incompleta en `EpubReaderView.DetachedFromVisualTree` | Memoria / Recursos Nativos | `Views/EpubReaderView.axaml.cs:L193-L212` vs `L222-L261` | No desuscribe eventos del VM ni limpia delegados de medición si se separa sin `DataContext = null`. Extraer `DetachVmEvents()`. |
| **BUG-019** | Fuga de referencias entre `AudioExportWindow` y `AudioExportDialogViewModel` | Memoria / Recursos Nativos | `Views/AudioExportWindow.axaml.cs:L19-L27` | `RequestClose` y `BrowsePathAsync` capturan `this` y no se limpian al cambiar `DataContext` ni en `OnClosed`. |
| **BUG-020** | Doble `Dispose()` explícito sobre singleton `MainWindowViewModel` y tareas de arranque sin drenar | Memoria / Recursos Nativos | `App.axaml.cs:L57-L59, L81-L87, L157-L168, L239` | Llama `vm?.Dispose()` antes de `ServiceProvider.Dispose()`; `PurgeThumbnailCache` e `initSessionTask` no se cancelan al cerrar. |
| **BUG-021** | Handlers globales de excepción registrados tarde y sin protección interna | Lógica / Funcional | `App.axaml.cs:L39-L53, L242-L261` | Se suscriben tras cargar `AppSettings` y `LogService`; `crash-{timestamp}.log` puede colisionar por segundo. |
| **BUG-022** | Carrera `_enqueuedSeq` vs `TryWrite` en `LogService.Flush()` | Concurrencia / Threading | `Services/LogService.cs:L74-L108, L157-L158` | `_enqueuedSeq` se incrementa antes de `TryWrite` sin lock; `Flush()` puede retornar antes de escribir líneas previas. |
| **BUG-023** | Matching incorrecto de duplicados en archivos sólidos expulsados | Lógica / Funcional | `Services/Sources/SharpCompressComicSource.cs:L330-L331` | `ExtractEvictedSolidPageAsync` devuelve la primera ocurrencia con `rel == targetRel` en vez de usar el ordinal de ocurrencia. |
| **BUG-024** | `LibraryBackupService.Export` usa ruta temporal fija `.tmp` | Concurrencia / Threading | `Services/LibraryBackupService.cs:L122-L132` | Dos exportaciones concurrentes al mismo destino colisionan. Usar `.tmp_{Guid:N}`. |
| **BUG-025** | `HttpsOnlyRedirectHandler` puede fugar `currentRequest` si `base.SendAsync` lanza | Memoria / Recursos Nativos | `Services/PluginDownloadService.cs:L77-L125` | Tras una redirección, una excepción omite el `Dispose()` de la petición clonada. Envolver en `try/finally`. |
| **BUG-026** | `Fb2Parser.LoadXml` corrompe texto no UTF-8 en su tercer fallback | Lógica / Funcional | `Services/Epub/Fb2Parser.cs:L255-L263` | Decodifica con `Encoding.UTF8.GetString` en lugar de `EpubBook.DecodeTextBytes(bytes)`. |
| **BUG-027** | `OnnxOcrService.OnnxSessionPool` evicta por orden arbitrario de `Dictionary` (no LRU real) | Rendimiento / I/O | `Services/Ocr/OnnxOcrService.cs:L208-L219` | Puede expulsar la sesión más usada causando recargas de segundos. Usar contador `lastUsed`. |
| **BUG-028** | Falta validación de `Dimensions` en tensores ONNX (OCR detector y traducción logits) | Lógica / Funcional | `Services/Ocr/OnnxOcrService.cs:L761-L767`; `Services/Translation/OnnxTranslationService.cs:L594-L627` | Posibles cajas corruptas o `IndexOutOfRangeException` ante modelos con shapes inesperadas. |
| **BUG-029** | `OnnxTranslationService.ReadConfig` ignora `eos_token_id` cuando es array JSON | Lógica / Funcional | `Services/Translation/OnnxTranslationService.cs:L966-L980` | `transformers` modernos emiten `[2, ...]`; el código conserva `2` silenciosamente. |
| **BUG-030** | Carga JSON como `string` en LOH y `ExtractCleanBubbleBitmap` sin cota de área | Rendimiento / I/O | `Services/Translation/OnnxTranslationService.cs:L972, L989, L1007`; `Services/Ocr/OcrTextPostProcessor.cs:L159-L216` | Picos de ~34 MB LOH en `tokenizer.json` y >100 MB temporales por bocadillo grande. Usar `FileStream` y cota de área/`ArrayPool`. |
| **BUG-031** | `VACUUM` sin protección ante lectores activos y N+1/comandos en bucle en SQLite | Persistencia / SQLite | `Data/AppDatabase.cs:L107-L115`; `ThumbnailCacheRepository.cs:L94-L122`; `LibraryRepository.cs:L325-L340, L782-L855` | Riesgo de `SQLITE_BUSY` en `VACUUM` y degradación en borrado de colecciones grandes. |
| **BUG-032** | Heurística frágil `Contains("UNIQUE")` en migración de `LibraryCollections` | Persistencia / SQLite | `Data/AppDatabase.cs:L301-L352` | Abre `BEGIN IMMEDIATE` en cada arranque y reconstruye si `"UNIQUE"` aparece en cualquier parte del DDL. Migrar a `PRAGMA user_version`. |
| **BUG-033** | I/O síncrono en hilo UI y cancelación no atómica de CTS en VMs | Concurrencia / Threading | `MainWindowViewModel.cs:L964, L1028, L1035`; `ExplorerViewModel.cs:L534, L988-L995, L2818-L2954`; `LibraryViewModel.cs:L912, L1078`; `SettingsViewModel.cs:L1550, L1630-L1880` | `DriveInfo`, `Directory.Exists`, `GetAllTags`, `ApplyFileAssociations` en UI thread; `PluginsChanged` fuera del dispatcher; `Cancel*Download` sin `catch (ObjectDisposedException)`. |

> **Otros riesgos P2 de soporte:** `WindowsTtsService` no valida `paragraphPauseMs < 0` ni exige hilo STA (`TtsService.cs:L955-L968`) y fuga `ManualResetEventSlim initDone` en timeout (`L364-L447`); `AudioExportService` usa rutas absolutas con `-safe 0` en `concat.txt` (`L519-L523`); `PiperVoiceDiscovery` lee `config.json` sin tope (`L157`) y omite `metadata_props >= 4096` (`L395-L407`); `StarDictService` permite saltos secuenciales GZip de hasta 512 MiB (`L497-L518`); `OnnxOcrService.TryRunWithTimeout` abandona runs nativos sin cancelar (`L444-L482`); `OcrTextPostProcessor.FormatScannedBubbleText` fuerza `.ToLower(CurrentCulture)` (`L125`); `HelpDialogViewModel` se suscribe a singletons sin `IDisposable` (`L133-L134`); `ReaderViewModel.OpenOcrTranslation` acopla VM a Vista y carece de validación `http`/`https` (`L4145-L4155`); `LibraryView.OnPickCollectionCoverFileRequested` no valida si sigue adjunta tras `await` (`L157-L216`); `ExplorerView.OpenContextMenuForSelectedDisplayItem` usa `GetOrCreateElement` fuera de viewport (`L993-L1028`); `MainWindowViewModel.Dispose()` omite `Library`/`Explorer` y lambdas (`L1953-L1997`); `ExplorerViewModel` no dispone `_incrementalCoverSemaphore` ni `_incrementalCoverCts` (`L219, L1756, L3172-L3212`); `EpubReaderViewModel` muta colecciones sin `Dispatcher.UIThread.Post` (`L805-L846, L1119-L1150`).

---

## 5. Catálogo de bugs — Criticidad BAJA (P3)

| ID | Título | Tipo | Ubicación (`src/LupasReader/...`) | Resumen y corrección |
| --- | --- | --- | --- | --- |
| **BUG-034** | Claves duplicadas/imprecisas `addToLibraryFromExplorer` y `addToLibraryFromExternal` | Localización / Portabilidad | `Assets/Locales/es.json:L719-L720`, `en.json:L719-L720` | Texto idéntico y con erratas (`"comic"`, `"libreria"`). Diferenciar ambos textos y corregir ortografía en los 6 locales. |
| **BUG-035** | Doble empaquetado de `Assets\Locales\*.json` y dependencias prerelease/flotantes | Rendimiento / I/O | `LupasReader.csproj:L20-L23, L38-L48` | Locales en `AvaloniaResource` y `Content`; `sherpa.onnx` flotante; `SQLitePCLRaw` prerelease. |
| **BUG-036** | Sustitución doble en `LocalizationService.Translate` | Lógica / Funcional | `Services/LocalizationService.cs:L113-L116` | Bucle secuencial `Replace` permite sustituir placeholders introducidos por un argumento previo. Usar `Regex.Replace` en una pasada. |
| **BUG-037** | `CleanLine` descarta bocadillos de solo puntuación (`?!`, `...`, `!`) | Lógica / Funcional | `Services/Ocr/OcrTextPostProcessor.cs:L17-L28` | Exige `hasAlphaNum`. Permitir puntuación expresiva breve. |
| **BUG-038** | `RecognizeBox` comprime líneas anchas a `640 px` | Lógica / Funcional | `Services/Ocr/OnnxOcrService.cs:L903` | Subir tope a `1280–1600 px` para mejorar precisión en viñetas largas. |
| **BUG-039** | `OcrModelCatalog.IsInstalled` devuelve `true` si `Files.Count == 0` | Seguridad / Validación | `Services/Ocr/OcrModelCatalog.cs:L152-L161` | Mover guarda `if (model.Files.Count == 0) continue;` antes de `.All(...)`. |
| **BUG-040** | `OnnxOcrService._sync` muerto y `_preferredDetector`/`_activeEngine` sin `volatile` | Concurrencia / Threading | `Services/Ocr/OnnxOcrService.cs:L322, L1004-L1013`; `HybridOcrService.cs:L17` | Marcar campos como `volatile` y retirar lock inútil. |
| **BUG-041** | `LlamaTokenizer.Create` se intenta antes que `SentencePieceUnigramTokenizer` | Lógica / Funcional | `Services/Translation/OnnxTranslationService.cs:L861-L883` | Elegir Unigram directamente para Opus-MT. |
| **BUG-042** | `ComicSourceHelpers.FindSiblingComic` usa `OrdinalIgnoreCase` en Linux | Lógica / Funcional | `Services/Sources/ComicSourceHelpers.cs:L102` | Usar sensibilidad al caso según SO. |
| **BUG-043** | `SingleInstanceService.Dispose` libera `_mutex`/`_cts` con callback activo | Concurrencia / Threading | `Services/SingleInstanceService.cs:L149, L245-L258` | Despachar `onMessageReceived` fuera del bucle o esperar limpiamente. |
| **BUG-044** | `SettingsRepository.Set(key, null)` vs `SaveAll` inconsistentes | Persistencia / SQLite | `Data/SettingsRepository.cs:L205` vs `L358-L362` | `Set` guarda `""` y `SaveAll` ejecuta `DELETE`. Unificar semántica. |
| **BUG-045** | `EpubReaderViewModel.Annotations.cs` lee `t.Result` sin validar `t.IsCanceled` | Concurrencia / Threading | `ViewModels/EpubReaderViewModel.Annotations.cs:L36-L46` | Usar `async/await` o `t.IsCompletedSuccessfully`. |
| **BUG-046** | `ShouldKeepBarsVisible()` en `ReaderView` omite modales/overlays abiertos | UI / Avalonia | `Views/ReaderView.axaml.cs:L343-L348` | Alinear condiciones con `_cursorHideTimer`. |
| **BUG-047** | `IsVisible="{Binding HasCover}"` ausente en `<Image>` de `ExplorerView` | UI / Avalonia | `Views/ExplorerView.axaml:L525-L526, L866-L867` | Añadir binding para coherencia con `LibraryView`. |
| **BUG-048** | `BrushCache` estático sin límite en `JustifiedParagraphControl` | Memoria / Recursos Nativos | `Controls/JustifiedParagraphControl.cs:L25, L29-L30` | Acotar tamaño o cachear solo colores de tema. |

> **Otros detalles menores verificados:** `ExplorerCoverService` reabre EPUB *comic-like* sin portada (`L100-L121`); `PluginDownloadService.DownloadDictionariesAsync` crea `dest` antes de descargar (`L263-L286`); `PlatformService.cs:L700` (`headerSize == 40 ? 40 : 40`) y `MainWindow.axaml.cs:L815` (`Math.Clamp(height, 40, 40)`); `HelpDialog.axaml.cs:L14-L24` (`catch { }` vacío en `WebsiteLink_Click`); `OpenDictionariesFolder`/`OpenTtsVoicesFolder` sin `Directory.Exists`; `ExplorerViewModel.cs:L3158` (`SaveDriveLastPaths` muerto); `ExplorerRepository.cs:L29` (`EscapeLikePattern` muerto); `EpubBook.cs:L443` (`ResolveRelativePath` no recorta `?query`); `OpenAlAudioPlayer.cs:L87-L103` (parser de lista `\0\0` confía en el driver); `LibraryBackupService.cs:L357` (no valida `EndBlockIndex < -1`); `App.axaml.cs:L87-L113` (callback IPC sin bandera `_isShuttingDown`); `EpubReaderView.axaml.cs:L1808` (Service Locator); `MainWindow.axaml.cs:L99-L112, L211-L224` (suscripción duplicada a `BatchExportVm.PropertyChanged`); `ThumbnailItemViewModel._loading` sin `Interlocked` (`ReaderViewModel.cs:L32`).
