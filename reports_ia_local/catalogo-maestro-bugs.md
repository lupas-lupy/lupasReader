# Catálogo Maestro de Bugs — LupasReader (fusión LOCAL + GOOGLE)

**Fecha:** 2026-12-29
**Fusión de:** `reports/BUGS.MD` (Google, 140 bugs) + `reports_ia_local/informe-errores.md` (LOCAL, 72 bugs).
**Método:** IDs de Google como primarios (SEC/DAT/SRC/AI/EPUB/COM/LIB/SHL). Los defectos exclusivos de LOCAL se re-numeran al final de cada sección con IDs continuos y se indica su origen `(LOC xxx)` entre paréntesis. Los defectos de LOCAL parcialmente solapados con uno de Google se incluyen como entrada propia con referencia cruzada.
**Total:** 192 bugs (140 GOOGLE + 52 LOCAL).
**Leyenda:** 🔴 Crítico/Alto · 🟠 Medio · 🟡 Bajo. Cada entrada lleva `[ ]` para marcar corrección.

---

## 1. Seguridad, archivos, plataforma e IPC (12 + 3)

- [x] **SEC-01** 🔴 · Zip Slip en `TryExtractWithWindowsTarAsync`: validación de rutas saltada si `tar -tf` falla; TOCTOU symlinks; sin límites — `PluginDownloadService.cs:685-787`
- [x] **SEC-02** 🔴 · Desbordamiento int en `CopyBitmapToWindowsClipboard` (imagen ≥2 GB → corrupción nativa) — `PlatformService.cs:196-246`
- [x] **SEC-03** 🔴 · Inyección de argumentos a `explorer.exe` en `ShowInFolder` (rutas con `\` final o `"`) — `PlatformService.cs:116,135-141`
- [x] **SEC-04** 🔴 · IPC sin `PipeOptions.CurrentUserOnly`; fail-open en Unix; DoS por errores de cliente — `SingleInstanceService.cs:33,82,105-118`
- [x] **SEC-05** 🔴 · Downgrade HTTPS→HTTP en redirecciones; `tag` de GitHub sin escapar — `PluginDownloadService.cs:50-59,220-231`
- [x] **SEC-06** 🔴 · `PdfComicSource.ComputeRenderDpi`: piso 72 DPI anula techo 2800 px → OOM — `PdfComicSource.cs:85-128`
- [x] **SEC-07** 🔴 · `MemoryStream` preasignado con `Entry.Size` spoofeable (RAR/7z/TAR → ~5 GB LOH) — `SharpCompressComicSource.cs:166-172`
- [x] **SEC-08** 🔴 · `FolderComicSource` lee páginas y `ComicInfo.xml` sin límite → OOM — `FolderComicSource.cs:31,73`
- [ ] **SEC-09** 🟠 · 5 defectos `PluginDownloadService`: closure de bucle en progreso, extracción parcial permanente, bomba multi-entrada, pérdida en aplanado, stdout/stderr no observados — `PluginDownloadService.cs:82-811`
- [ ] **SEC-10** 🟠 · `SingleInstanceService.Dispose` libera `_cts` sin esperar listener; `ReadLineAsync` sin límite — `SingleInstanceService.cs:126-207`
- [ ] **SEC-11** 🟠 · `SanitizeZipEntryPath` no sanea unidades (`C:`), colons, streams NTFS, controles — `CbzExportService.cs:17-33`
- [ ] **SEC-12** 🟠 · Portapapeles: solo publica "PNG" (roto Linux/macOS); detección UTF-16 falla con CJK; DIB `biClrUsed` ignorado — `PlatformService.cs:185,377-396,525-606`
- [ ] **SRC-18** 🟡 · Detección TAR solo por magia `ustar` (GNU/v7 no); FileStream sin `FileShare.Delete` bloquea el borrado — `ComicSourceFactory.cs:47-94` *(LOC COM-10)*
- [ ] **SRC-19** 🟡 · `samePath` con `OrdinalIgnoreCase` en todos los SO → overwrite erróneo en Linux/macOS — `BatchExportViewModel.cs:574-577` *(LOC IA-12)*
- [ ] **SRC-20** 🟡 · `BatchExportViewModel.Dispose` cancela `_cts` pero no lo disposea — `BatchExportViewModel.cs:456-461` *(LOC IA-13)*

## 2. Persistencia, SQLite y copias de seguridad (14 + 4)

- [x] **DAT-01** 🔴 · Crash de arranque con BD legacy: `CREATE INDEX` sobre columnas migradas antes de `EnsureColumnExists`; índice perdido tras rebuild — `AppDatabase.cs:125-341`
- [x] **DAT-02** 🔴 · `wal_checkpoint(TRUNCATE)` antes de `VACUUM` → el WAL no se compacta (verificado) — `AppDatabase.cs:90-113`
- [x] **DAT-03** 🔴 · Backup descarta `EndBlockIndex` → resaltados multi-bloque truncados al importar — `LibraryBackupService.cs:68-78,689-709`
- [x] **DAT-04** 🔴 · `DeleteCoversInFolder("")` borra toda la tabla; LIKE case-insensitive en Linux — `ExplorerRepository.cs:147-166`
- [x] **DAT-05** 🔴 · `MoveCollection` crea huérfanos (padre inexistente), sin transacción, traga errores SQL — `LibraryRepository.cs:533-596`
- [x] **DAT-06** 🔴 · `GetAll()` hace ~2.000 syscalls `Directory.Exists` con reader abierto — `LibraryRepository.cs:29-131`
- [x] **DAT-07** 🔴 · TOCTOU de ruta canónica: duplicados por casing; `SaveEbookSettings` reinserta filas zombi `TotalPages=0` — `LibraryRepository.cs:163-279`
- [x] **DAT-08** 🟠 · `SettingsRepository.Load()` parsea enteros con cultura actual → falla en 57 culturas ICU — `SettingsRepository.cs:31-170`
- [x] **DAT-09** 🟠 · Etiquetas huérfanas tras Remove/RemoveMany/DeleteCollectionWithContents — `LibraryRepository.cs:281-344,718-770`
- [x] **DAT-10** 🟠 · `CreateCollection`: `HasCustomCover=false` en existentes, TOCTOU, padre sin validar — `LibraryRepository.cs:475-531`
- [x] **DAT-11** 🟠 · `_upsertsSincePrune` sin sincronización entre workers de portadas — `ExplorerRepository.cs:96-100`
- [x] **DAT-12** 🟠 · Backup merge sobrescribe portadas de colecciones; anotaciones duplicadas; `ReadBackup` sin tope ni validaciones — `LibraryBackupService.cs:301-355,655-709`
- [x] **DAT-13** 🟡 · `EffectPresetRepository.Save` devuelve casing divergente en ON CONFLICT — `EffectPresetRepository.cs:49-74`
- [x] **DAT-14** 🟡 · `UpsertBookmark` sin validación de ruta vacía ni RETURNING — `ExplorerRepository.cs:211-230`
- [x] **DAT-15** 🟠 · Purge de huérfanos al inicio borra caché de portadas de pestañas efímeras — `ThumbnailCacheRepository.cs:60-84` *(LOC BIB-01)*
- [x] **DAT-16** 🟡 · Import `replace:true` no limpia `SessionTabs` → rutas fantasma al reiniciar — `LibraryBackupService.cs:386-396` *(LOC BIB-14)*
- [x] **DAT-17** 🟡 · Índice único `UX_LibraryCollections_Parent_Name` creado fuera de la transacción de migración — `AppDatabase.cs:330-335` *(LOC BIB-13, complementa DAT-01)*
- [x] **DAT-18** 🟡 · Snapshot de sesión marca varias pestañas biblioteca como `IsActive` → se pierde la activa real — `MainWindowViewModel.cs:1799-1814` *(LOC BIB-08, complementa SHL-01)*

## 3. Fuentes de cómics, procesado de imagen y exportación (17)

- [x] **SRC-01** 🔴 · Deadlock permanente en waiters de archivos sólidos: TCS removido sin completar; retiene permiso de `_loadGate` — `SharpCompressComicSource.cs:327-360`
- [x] **SRC-02** 🔴 · `StoreSolidPage` no resta tamaño previo ni sincroniza con Dispose → caché inflada y fuga post-cierre — `SharpCompressComicSource.cs:239-258,452-490`
- [x] **SRC-03** 🔴 · Rutas que difieren solo en casing → páginas perdidas (`null` permanente) en modo sólido — `SharpCompressComicSource.cs:86-100`
- [x] **SRC-04** 🔴 · Tareas in-flight huérfanas al cancelar `PdfExportService.ExportAsync` (use-after-dispose) — `PdfExportService.cs:78-184`
- [x] **SRC-05** 🔴 · OPF EPUB 3 inválido: `opf:role` y `xmlns:opf` compartido (verificado) — `EpubExportService.cs:259-334`
- [x] **SRC-06** 🟠 · CBZ con 0 páginas sobrescribe el destino válido preexistente (verificado) — `CbzExportService.cs:111-162`
- [x] **SRC-07** 🟠 · EPUB export: `height:100%` roto por div; caracteres de control XML sin filtrar — `EpubExportService.cs:222-335`
- [x] **SRC-08** 🟠 · PDF export supera 14400 pt en webtons largos (fuera de estándar PDF 1.4) — `PdfExportService.cs:121-145`
- [ ] **SRC-09** 🟠 · `NaturalSortComparer` ordena mal dígitos Unicode de ancho completo (verificado) — `NaturalSortComparer.cs:20-51`
- [ ] **SRC-10** 🟠 · `ApplyAutoCrop`: IndexOutOfRange si `Copy(Bgra8888)` falla; retornos null — `ImageProcessingService.cs:96-149,536`
- [ ] **SRC-11** 🟠 · Convolución viola premultiplicación; JPEG sin componer sobre blanco — `ImageProcessingService.cs:186-575`
- [ ] **SRC-12** 🟠 · `FolderComicSource` falla en raíces (`C:\`, `/`); ComicInfo case-sensitive en Linux — `FolderComicSource.cs:23-25`
- [ ] **SRC-13** 🟠 · `ComicInfo.xml` con separador `\` no se detecta en Linux/macOS — `SharpCompressComicSource.cs:54-57`
- [ ] **SRC-14** 🟡 · `ComicInfoParser` acepta años centinela (`-1`, `0`) → OPF con `<dc:date>-1` — `ComicInfoParser.cs:108`
- [ ] **SRC-15** 🟡 · `RenderGrayscale` no limpia a blanco → paneles oscuros con márgenes transparentes — `ComicPanelDetectorService.cs:222-240`
- [ ] **SRC-16** 🟡 · `WaitForMetadataAsync` traga la cancelación del llamador — `SharpCompressComicSource.cs:407-420`
- [ ] **SRC-17** 🟡 · `PageCacheManager`: processed sin flags autoLevels/autoCrop; `IsDisposed` inconsistente — `PageCacheManager.cs:70-187`

## 4. IA local: OCR, traducción, TTS, audio y diccionarios (16 + 14)

- [x] **AI-01** 🔴 · Use-after-free nativo en OCR ONNX al vencer timeout de 120 s (lease liberado con Run huérfano vivo) — `OnnxOcrService.cs:382-460`
- [x] **AI-02** 🔴 · Fuga de `InferenceSession` nativa en `Acquire` ante carrera con Dispose — `OnnxOcrService.cs:130-211`
- [x] **AI-03** 🔴 · Race `Acquire` vs Refresh/evicción: NRE/KeyNotFoundException — `OnnxOcrService.cs:120-231`
- [x] **AI-04** 🔴 · Carrera Speak/EnqueuePcm16 en Sherpa: audio obsoleto y resaltado desincronizado — `SherpaTtsService.cs:346-456`
- [x] **AI-05** 🔴 · `Dispose()` prematuro de `_playCts` en Sherpa → ObjectDisposedException — `SherpaTtsService.cs:358-538`
- [x] **AI-06** 🔴 · Finalizador de OpenAlAudioPlayer accede a objeto manejado finalizable + fuga de buffers/dispositivo — `OpenAlAudioPlayer.cs:468-505`
- [ ] **AI-07** 🟠 · `_paused` sin volatile; timeout global que trunca frases en pausas largas — `OpenAlAudioPlayer.cs:28,219-273`
- [ ] **AI-08** 🟠 · Lectura fuera de límites en `ParseNullTerminatedDeviceList` (entornos sin audio) — `OpenAlAudioPlayer.cs:75-87`
- [ ] **AI-09** 🟠 · Fuga de `SKBitmap` en `WindowsOcrService` si `Task.Run` se cancela antes de arrancar — `WindowsOcrService.cs:112-127`
- [ ] **AI-10** 🟠 · SAPI sin `SVSFIsNotXML`; borrado de pares sustitutos (emojis/CJK suplementario) — `TtsService.cs:283-1163`
- [ ] **AI-11** 🟠 · `ObjectDisposedException` en worker STA tras timeout de `InvokeOnWorker` (MRES disposeado) — `TtsService.cs:433-468`
- [ ] **AI-12** 🟠 · `_unloadRequested` pegado: modelo NLLB retenido o descargado prematuramente — `OnnxTranslationService.cs:112-294`
- [ ] **AI-13** 🟠 · ffmpeg potencialmente huérfano; falta `-nostdin`; bitrate ≤ 0 sin validar — `AudioExportService.cs:859-936`
- [ ] **AI-14** 🟠 · Caché `.prepared` de Piper no atómica (corrupción permanente); cast `ulong→int` — `PiperVoiceDiscovery.cs:164-496`
- [ ] **AI-15** 🟡 · StarDict fallback sin diacríticos ignora puntuación y flexionadas — `StarDictService.cs:123-149`
- [ ] **AI-16** 🟡 · Tokenizer sentencepiece sin NFKC; acepta NaN/Infinity — `SentencePieceUnigramTokenizer.cs:125-189`
- [ ] **AI-17** 🟡 · Fuga de `_wakeEvent` en `TtsService.Dispose` — `TtsService.cs:792-797` *(LOC EKB-15)*
- [ ] **AI-18** 🟡 · StarDict: primera búsqueda paga índice folded O(n) — `StarDictService.cs:276-300` *(LOC EKB-21)*
- [ ] **AI-19** 🟠 · Agotamiento del thread pool por OCR (2 threads por Run + wait bloqueante) — `OnnxOcrService.cs:398-434` *(LOC IA-05)*
- [ ] **AI-20** 🟠 · Interop WinRT con vtables manuales hardcodeadas sin verificación; AV enmascarado — `WindowsOcrService.cs` *(LOC IA-07)*
- [ ] **AI-21** 🟠 · `GetInventory()` de OCR síncrono bajo lock en hilo UI → congela al abrir — `OnnxOcrService.cs:339-349` *(LOC IA-09)*
- [ ] **AI-22** 🟡 · Un fallo en un box tumba toda la página de OCR (sin try/catch por box) — `OnnxOcrService.cs:468-483` *(LOC IA-10)*
- [ ] **AI-23** 🟡 · Selección implícita del NLLB más pesado instalado — `TranslationModelDiscovery.cs:28-29` *(LOC IA-15)*
- [ ] **AI-24** 🟡 · Caché de traducción con LRU impreciso (no reordena al acertar clave) — `OnnxTranslationService.cs:331-348` *(LOC IA-16)*
- [ ] **AI-25** 🟡 · Shas de vocab `en-it`/`it-en` rompen el patrón por par — `TranslationModelCatalog.cs:186-194` *(LOC IA-18)*
- [ ] **AI-26** 🟠 · UI congelada hasta 3 s al abrir lector y en cada `Speak` (`GetAudioOutputs` síncrono vía worker STA) — `TtsService.cs:191-465` *(LOC EKB-04, complementa AI-11)*
- [ ] **AI-27** 🟡 · Sherpa: `Stop` fuera del candado; pipeline bloqueado en pausa indefinida — `SherpaTtsService.cs:365,538` *(LOC EKB-16, complementa AI-04/07)*
- [ ] **AI-28** 🟡 · MP3 con álbum como título; cancelación tardía borra el `.part` completo — `AudioExportService.cs:548,918-935` *(LOC EKB-18, complementa AI-13)*
- [ ] **AI-29** 🟠 · Modelo de traducción colgado sostiene el gate indefinidamente (sin timeout) — `OnnxTranslationService.cs:373,449` *(LOC IA-04, complementa AI-12)*
- [ ] **AI-30** 🟡 · `UnloadCurrentModel` bloquea 3 s al llamante sin documentarlo — `OnnxTranslationService.cs:116` *(LOC IA-14)*

## 5. Motor EPUB / eBooks (21 + 13)

- [x] **EPUB-01** 🔴 · Mutación cross-thread de `AvailableFonts`; fuente guardada ignorada al abrir — `EpubReaderViewModel.cs:544-782`
- [x] **EPUB-02** 🔴 · EPUB-cómic truncado a 12 capítulos: páginas perdidas silenciosamente (verificado) — `EpubBook.cs:674-725`
- [x] **EPUB-03** 🔴 · Auto-avance TTS: `PaginateBlocks` crea controles Avalonia en ThreadPool; carrera con `GoToChapter` — `EpubReaderViewModel.Tts.cs:549-580`
- [x] **EPUB-04** 🔴 · Virtualización scroll rota: placeholder duplicado, `Children.Clear()` por tick, medición eager — `EpubReaderView.axaml.cs:663-863`
- [ ] **EPUB-05** 🟠 · `ClickToTurnPage` no funciona al clicar sobre texto en modo paginado — `EpubReaderView.axaml.cs:985-1179`
- [ ] **EPUB-06** 🟠 · `_cellWidthCache` colisiona en clave `""` → columnas de tabla colapsadas — `EpubBlockRenderer.cs:677-1029`
- [ ] **EPUB-07** 🟠 · Selección/resaltado en tablas afecta a todas las celdas a la vez — `EpubBlockRenderer.cs:587-958`
- [ ] **EPUB-08** 🟠 · Texto CJK y URLs largas en una sola línea recortada; sin corte de emergencia — `JustifiedParagraphControl.cs:402-720`
- [ ] **EPUB-09** 🟠 · `#fragment` perdidos en todo el TOC; `GoToTocItem` busca en bloques del capítulo anterior (verificado) — `EpubBook.cs:544-658`
- [ ] **EPUB-10** 🟠 · Carrera sobre `_searchPlainTextCache` (Dictionary) + UI fuera de hilo en catch — `EpubReaderViewModel.Search.cs:33-166`
- [ ] **EPUB-11** 🟠 · Resaltados de búsqueda permanecen tras cerrar Ctrl+F — `EpubBlockRenderer.cs:962`
- [ ] **EPUB-12** 🟠 · Cascada CSS rota shorthand/longhand; falta clamp; `rgb()` roto — `EpubCssParser.cs:427-618`
- [ ] **EPUB-13** 🟠 · Medición inexacta en `TrySplitParagraphToFit`; Quote/ListItem no se dividen — `EpubHtmlParser.cs:157-415`
- [ ] **EPUB-14** 🟠 · `_pendingPostChapterLoad` en capítulo equivocado; `_repaginateTimer` corrompe Scroll — `EpubReaderViewModel.cs:762-907`
- [ ] **EPUB-15** 🟠 · Superíndices no se elevan; clics en márgenes activan enlaces — `JustifiedParagraphControl.cs:825-1015`
- [ ] **EPUB-16** 🟠 · Selección/resaltado invisibles en RTL; guion sin estilo — `JustifiedParagraphControl.cs:486-1208`
- [ ] **EPUB-17** 🟠 · Hyphenator falla con puntuación; aplica reglas inglesas a idiomas desconocidos (verificado) — `EpubHyphenator.cs:100-125`
- [ ] **EPUB-18** 🟠 · Máquina de estados TTS rota (prev en bloque 0, pausa en retardo, cambio a Scroll/idioma) — `EpubReaderViewModel.Tts.cs:111-742`
- [ ] **EPUB-19** 🟠 · Navegación a búsqueda salta a página equivocada en párrafos partidos — `EpubReaderViewModel.Search.cs:225-250`
- [ ] **EPUB-20** 🟠 · 6 defectos de parsing: MD sin tope/CP-1252, títulos `#` mutilados, `<img>` en `<li>`, OPF `%20`, FB2 anchors — varios
- [ ] **EPUB-21** 🟡 · Botón Volver sobre TOC; render en pestaña desacoplada; carrera en diccionario — `EpubReaderView.axaml(.cs)`
- [ ] **EPUB-22** 🟠 · Href duplicado en spine → TOC navega siempre a la primera copia — `EpubBook.cs:218` *(LOC EKB-05)*
- [ ] **EPUB-23** 🟠 · Marcadores en modo scroll: solo uno por capítulo; "quitar" borra el equivocado — `EpubReaderViewModel.Annotations.cs:34-81` *(LOC EKB-09)*
- [ ] **EPUB-24** 🟠 · Fallback de bloque por substring → subrayado en párrafo equivocado — `Annotations.cs:94-107` *(LOC EKB-10)*
- [ ] **EPUB-25** 🟡 · Cada re-render decodifica todas las imágenes del capítulo (solo se cachea el tamaño) — `EpubBlockRenderer.cs:339-346` *(LOC EKB-11)*
- [ ] **EPUB-26** 🟡 · `Dispose` de VM disposea `_book` con tareas de lectura vivas — `EpubReaderViewModel.cs:1084-1130` *(LOC EKB-12)*
- [ ] **EPUB-27** 🟡 · Fallback de portada no determinista (`manifest.Values`) — `EpubBook.cs:194-197` *(LOC EKB-14)*
- [ ] **EPUB-28** 🟠 · XML sin `XmlResolver=null` ni `MaxCharactersFromEntities` — `EpubHtmlParser.cs:476` *(LOC EKB-19)*
- [ ] **EPUB-29** 🟡 · `NormalizePath` no colapsa `..` → imágenes perdidas — `EpubBook.cs:830-831` *(LOC EKB-20)*
- [ ] **EPUB-30** 🟡 · SQLite síncrono en hilo UI para anotaciones — `EbookAnnotationRepository.cs` *(LOC EKB-23)*
- [ ] **EPUB-31** 🟠 · CSS: `!important` eliminado y orden de cascada ignorado — `EpubCssParser.cs:382-462` *(LOC EKB-06, complementa EPUB-12)*
- [ ] **EPUB-32** 🟠 · FB2 decodifica todos los binarios a RAM; `coverId` falla con `#fragment` — `Fb2Parser.cs:27-54` *(LOC EKB-08, complementa EPUB-20)*
- [ ] **EPUB-33** 🟡 · Decodificación divergente EPUB vs TXT (provider repetido, sin validación estricta) — `EpubBook.cs:393` *(LOC EKB-13)*
- [ ] **EPUB-34** 🟡 · Resaltado de búsqueda fallback pinta la primera ocurrencia — `EpubBlockRenderer.cs:935-941` *(LOC EKB-22, complementa EPUB-19)*

## 6. Lector de cómics, efectos y diálogos de exportación (16 + 10)

- [x] **COM-01** 🔴 · `ReaderViewModel.Dispose` disposea el `ITtsService` singleton → mata el TTS de toda la app (verificado) — `ReaderViewModel.cs:673-678,4225`
- [x] **COM-02** 🔴 · Cualquier efecto en ComicEffectsPanel borra rotación, ViewMode, WebtoonZoom y delays (verificado) — `ReaderViewModel.cs:680-685`
- [x] **COM-03** 🔴 · Doble Página + Manga: última página impar duplicada; solo se comprueba `IsPanoramic(rightIdx)` — `ReaderViewModel.cs:1134-1233`
- [ ] **COM-04** 🟠 · Lectura Guiada locuta texto traducido con perfil de voz del idioma original — `ReaderViewModel.cs:3067-3231`
- [ ] **COM-05** 🟠 · Banderas OCR/Traducción/Guiada atascadas en true; carrera Unload/Translate — `ReaderViewModel.cs:2852-3884`
- [ ] **COM-06** 🟠 · Scrub de ProgressBar destruye el binding OneWay (Avalonia 11) → barra muere — `ReaderView.axaml:719`
- [ ] **COM-07** 🟠 · Coerción rota de `ScaleValue` al cambiar modo (persiste 200 px); NRE/reentrada en `ExportCoreAsync` — `ExportDialogViewModel.cs:184-245`
- [ ] **COM-08** 🟠 · Transiciones Guiada↔Doble/Webtoon inconsistentes (cámara, teclas secuestradas) — `ReaderViewModel.cs:1495-2561`
- [ ] **COM-09** 🟠 · Capturas OCR >4096 px truncadas; fuga de SKBitmap en PointerReleased — `ComicCanvasControl.cs:860-902`
- [ ] **COM-10** 🟠 · Carrera en saltos rápidos en Doble Página leyendo `RightBitmap` asíncrono — `ReaderViewModel.cs:1425-1478`
- [ ] **COM-11** 🟠 · Entrar en Webtoon no cancela decodificación previa ni libera bitmaps; `GoToPage` no cancela Auto-TTS — `ReaderViewModel.cs:1117-1409`
- [ ] **COM-12** 🟠 · AudioExport: ruta `.m4b` residual crea un directorio al exportar MP3 — `AudioExportDialogViewModel.cs:190-347`
- [ ] **COM-13** 🟠 · Batch: títulos `.tmp_<guid>` en PDF/EPUB; borrado tras cancelación; carrera en Items — `BatchExportViewModel.cs:326-570`
- [ ] **COM-14** 🟠 · Rueda invertida en Manga; ZoomAtPoint anulado en OCR; lupa congelada; animación pausada — `ComicCanvasControl.cs:462-783`
- [ ] **COM-15** 🟡 · Paneles flotantes sin clamping; settle timer webtoon; cursor oculto sobre modales — `ReaderView.axaml.cs`
- [ ] **COM-16** 🟡 · Fuga de suscripciones a `LocalizationService.PropertyChanged` en VMs IDisposable — varios ViewModels
- [ ] **COM-17** 🟠 · La rueda no hace pan horizontal cuando el contenido es más ancho — `ComicCanvasControl.cs:735-748` *(LOC COM-03)*
- [ ] **COM-18** 🟠 · `async void` en `Dispatcher.UIThread.Post` de `OnOcrTtsSpeakCompleted` — `ReaderViewModel.cs:~3996` *(LOC COM-04)*
- [ ] **COM-19** 🟡 · Excepción de precache tragada sin log — `PageCacheManager.cs:280-282` *(LOC COM-08)*
- [ ] **COM-20** 🟡 · `ComicDrawOperation.Equals` siempre false → re-render completo por frame — `ComicCanvasControl.cs:1104` *(LOC COM-09)*
- [ ] **COM-21** 🟡 · `GetWebtoonPageBitmapAsync` no propaga CancellationToken — `ReaderViewModel.cs:4073` *(LOC COM-12)*
- [ ] **COM-22** 🟡 · Ventana de race en `SharedBitmap.Bitmap` (doble lectura no atómica) — `SharedBitmap.cs:29` *(LOC COM-13)*
- [ ] **COM-23** 🟡 · Clave de localización incorrecta en botón de preset de efectos — `ComicEffectsPanel.axaml:243` *(LOC IA-17)*
- [ ] **COM-24** 🟠 · Heurística panorámica con caché fría en primera visita modo Doble → pares incorrectos — `ReaderViewModel.cs:1084-1217` *(LOC COM-05, complementa COM-03)*
- [ ] **COM-25** 🟠 · Fire-and-forget sin garantía de orden en renders (`_ = Task.Run` por todas partes) — `ReaderViewModel.cs:1071-4198` *(LOC COM-06, complementa COM-10)*
- [x] **COM-26** 🟡 · Cancelación deja TCS registrados en `_solidWaiters` (acumulación) — `SharpCompressComicSource.cs:345,365` *(LOC COM-07, complementa SRC-01)*

## 7. Biblioteca y explorador (17 + 2)

- [x] **LIB-01** 🔴 · Mutación cross-thread de ObservableCollection y `ConfigureAwait(false)` al añadir a biblioteca desde Explorador — `ExplorerViewModel.cs:2167-2519`
- [ ] **LIB-02** 🟠 · Carrera de cancelación deja tarjetas permanentemente sin portada — `ExplorerViewModel.cs:1324-1663`
- [ ] **LIB-03** 🟠 · `IsLibraryLoading` atascado si `Refresh()` síncrono interrumpe a `RefreshAsync()` — `LibraryViewModel.cs:822-856`
- [ ] **LIB-04** 🟠 · `LibraryScroll` intercepta clics del botón "Inicio" en estado vacío — `LibraryView.axaml:239-270`
- [ ] **LIB-05** 🟠 · 6 defectos de ciclo de vida FileSystemWatcher/carga incremental en Explorer — `ExplorerViewModel.cs:200-3140`
- [ ] **LIB-06** 🟠 · Data race leyendo diccionarios mutables desde ThreadPool (collages 2×2) — `LibraryViewModel.cs:346-1340`
- [ ] **LIB-07** 🟡 · Selector de tamaño de tarjetas no persiste ni notifica `CardScaleChanged` — `LibraryView.axaml:186-197`
- [ ] **LIB-08** 🟡 · DriveComboBox queda en blanco tras Refrescar — `ExplorerViewModel.cs:536-553`
- [ ] **LIB-09** 🟡 · Zoom en Vista Detalle sobrescribe permanentemente el ancho de columna — `ExplorerView.axaml.cs:48-63`
- [ ] **LIB-10** 🟡 · Fuga de suscripciones de vistas si `DataContextChanged` desconectadas — `LibraryView/ExplorerView.axaml.cs`
- [ ] **LIB-11** 🟡 · Borrar colección con subcolecciones (sin ítems directos) no pide confirmación — `LibraryViewModel.cs:2124-2136`
- [ ] **LIB-12** 🟡 · 4 defectos de Drag & Drop (validación, clic derecho, refresh, toast duplicado) — `LibraryViewModel.cs:1738-1909`
- [ ] **LIB-13** 🟡 · Selección mixta Ctrl+A y contador de carpetas obsoleto — `ExplorerViewModel.cs:1264-2942`
- [ ] **LIB-14** 🟡 · Duplicados ilimitados en colas de prioridad de portadas al hacer scroll — `ExplorerViewModel.cs:1317-1574`
- [ ] **LIB-15** 🟡 · `DispatcherTimer` de búsqueda no se detiene en Dispose — `LibraryViewModel.cs:740-825`
- [ ] **LIB-16** 🟡 · Breadcrumb raíz vacío en Linux/macOS; progreso "Leídos" inconsistente — `ExplorerViewModel.cs`
- [ ] **LIB-17** 🟡 · Symlink roto aborta enumeración; doble snapshot; splitter; scroll no reseteado — varios
- [ ] **LIB-18** 🟠 · SQLite síncrono en hilo UI en operaciones de usuario (favorite, remove, bookmarks, ctors) — `LibraryViewModel.cs:1610-2549` y otros *(LOC BIB-03)*
- [ ] **LIB-19** 🟡 · `CoverPickerRows` con `Skip(i).Take(...)` → O(n²) — `LibraryViewModel.cs:2408-2409` *(LOC BIB-12)*

## 8. Shell, pestañas, ajustes, atajos, arranque y estilos (27 + 6)

- [x] **SHL-01** 🔴 · Race con pérdida silenciosa de persistencia de sesión y sobrescritura en apagado — `MainWindowViewModel.cs:1731-1882`
- [ ] **SHL-02** 🟠 · Captura de atajos incapaz de usar Space/Enter/Tab/flechas/PgUp/PgDn/Home/End — `MainWindow.axaml.cs:776-788`
- [ ] **SHL-03** 🟠 · Escribir 's' en un TextBox de Ajustes cierra el cajón — `MainWindow.axaml.cs:978-1002`
- [ ] **SHL-04** 🟠 · Modales sin captura inicial de foco ni Tab-cycle — `MainWindow.axaml.cs:183-201`
- [ ] **SHL-05** 🟠 · Recarga en vivo de plugins desincronizada (lectores abiertos con inventario viejo) — `SettingsViewModel.cs`
- [ ] **SHL-06** 🟠 · Barra de pestañas: ScrollViewer dentro de StackPanel horizontal jamás scrollea — `MainWindow.axaml:47-105`
- [ ] **SHL-07** 🟠 · Pérdida de logs fatales: escritura asíncrona sin Flush en `UnhandledException` — `App.axaml.cs:39-40`
- [ ] **SHL-08** 🟠 · `LogService.Flush()` colgado por DropOldest; carrera con Dispose/DeleteLog — `LogService.cs:28-201`
- [ ] **SHL-09** 🟠 · `TrySwapConflict` valida el binding equivocado (sobrecarga incorrecta) — `ShortcutService.cs:309-322`
- [ ] **SHL-10** 🟠 · `Matches(allowExtraShift)` ignora Shift cuando el atajo lo requiere (verificado) — `ShortcutService.cs:192-207`
- [ ] **SHL-11** 🟠 · Atajos: memoria vs SQLite desincronizados; sin validar bindings prohibidos — `ShortcutService.cs:136-376`
- [ ] **SHL-12** 🟠 · Texto blanco sobre blanco en botones de captura (tema claro) — `AppStyles.axaml:164-175`
- [ ] **SHL-13** 🟠 · `Translate`: StripSmallHtml post-interpolación corrompe nombres de usuario — `LocalizationService.cs:107-117`
- [ ] **SHL-14** 🟠 · Carrera IPC vs inicialización de sesión; fuga de handlers estáticos — `App.axaml.cs:39-144`
- [ ] **SHL-15** 🟠 · Asociación de archivos ignora `UserChoice`; falsos positivos; registro vía `dotnet.exe` — `FileAssociationService.cs:42-127`
- [ ] **SHL-16** 🟠 · `OpenAdjacentComicAsync`: sobrescritura tras await, duplicado EPUB, IsNotInLibrary ignorado — `MainWindowViewModel.cs:805-825`
- [ ] **SHL-17** 🟠 · `IsLoading`/`_loadingCount` desincronizados en backup/import; drag&drop sin guards — `MainWindowViewModel.cs`
- [ ] **SHL-18** 🟠 · `IsFullscreen` desincronizado al salir del SO de pantalla completa — `MainWindow.axaml.cs:132-136`
- [ ] **SHL-19** 🟠 · `NextComic`/`PrevComic` devoran teclas fuera del lector; `ToggleSettings` rígido en Explorador — `MainWindow.axaml.cs:1126-1235`
- [ ] **SHL-20** 🟠 · Fugas y estados retenidos en ciclo de vida de pestañas; doble clic duplica pestañas — `MainWindowViewModel.cs`
- [ ] **SHL-21** 🟠 · Prioridad invertida del diálogo "Siguiente cómic" frente a overlays del lector — `MainWindow.axaml.cs:1004-1075`
- [ ] **SHL-22** 🟠 · Portapapeles de Windows bloqueado durante decodificación; pérdida de Maximizado — `PlatformService.cs:82-97,430-479`
- [ ] **SHL-23** 🟡 · `HiddenControlFocusGuard` restaura foco con TopLevel oculto — `HiddenControlFocusGuard.cs:44-53`
- [ ] **SHL-24** 🟡 · Estilos: `:focus` + cambio de BorderThickness → salto de layout y foco pegajoso — `AppStyles.axaml:40-114`
- [ ] **SHL-25** 🟡 · `Program.cs`: archivo perdido si `SendToPrimary` falla en arranque lento — `Program.cs:13-20`
- [ ] **SHL-26** 🟡 · `EpubMaxWidth` limitado a 2400 en UI; modales >MinHeight; panel batch fuera de viewport — varios AXAML
- [ ] **SHL-27** 🟡 · I/O de Registro repetitivo con Ajustes cerrado al cambiar zoom/miniaturas — `SettingsViewModel.cs:368-435`
- [ ] **SHL-28** 🟡 · `TabViewModel.OnLocalizationPropertyChanged` sin guards de null — `TabViewModel.cs:67` *(LOC COM-14)*
- [ ] **SHL-29** 🟡 · Sliders de Ajustes escriben SQLite en cada tick (sin debounce) — `SettingsViewModel.cs:852-877` *(LOC BIB-06)*
- [ ] **SHL-30** 🟡 · `LogService.Dispose` bloquea al llamante hasta 2 s en cierre — `LogService.cs:200` *(LOC BIB-09, complementa SHL-08)*
- [ ] **SHL-31** 🟡 · `UnhandledException` solo registra; el proceso muere sin traza ni diálogo — `App.axaml.cs:39-40` *(LOC BIB-10, complementa SHL-07)*
- [ ] **SHL-32** 🟡 · `OnKeyUp` de la lupa ignora modificadores → desactiva lupa de otra pestaña — `MainWindow.axaml.cs:1593-1603` *(LOC BIB-17, complementa SHL-10)*
- [ ] **SHL-33** 🟡 · `ExportScaleValue` se carga sin clamp (valor absurdo persistido) — `SettingsRepository.cs:68` *(LOC BIB-05, complementa COM-07)*

---

## Estadísticas del catálogo fusionado

| Sección | GOOGLE | LOCAL | Total |
|---|---:|---:|---:|
| 1. Seguridad/Plataforma/IPC | 12 | 3 | 15 |
| 2. Persistencia/SQLite/Backups | 14 | 4 | 18 |
| 3. Fuentes/Imagen/Exportación | 17 | 0 | 17 |
| 4. IA (OCR/Traducción/TTS/Audio) | 16 | 14 | 30 |
| 5. Motor EPUB | 21 | 13 | 34 |
| 6. Lector de cómics | 16 | 10 | 26 |
| 7. Biblioteca/Explorador | 17 | 2 | 19 |
| 8. Shell/Ajustes/Atajos | 27 | 6 | 33 |
| **Total** | **140** | **52** | **192** |

**Criticidad (aprox. tras fusión):** 🔴 Crítico/Alto ≈ 65 · 🟠 Medio ≈ 75 · 🟡 Bajo ≈ 52.

**Notas de uso:**
1. Entradas con "complementa X" son defectos distintos en la misma zona: corregir ambas.
2. Los IDs `(LOC xxx)` permiten trazabilidad con `informe-errores.md` (donde están las descripciones ampliadas con escenario de fallo y fix propuesto).
3. Las descripciones completas, escenarios de fallo y correcciones detalladas de cada bug Google están en `reports/BUGS.MD`; las de LOCAL en `reports_ia_local/informe-errores.md`.
