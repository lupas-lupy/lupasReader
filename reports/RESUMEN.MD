# Resumen Ejecutivo de Auditoría — LupasReader (`src/LupasReader`)

- **Fecha:** 2026-12-29
- **Alcance:** Análisis estático exhaustivo del **100 % de `src/LupasReader`** + verificación de build, tests, localización y pruebas funcionales aisladas.
- **Informes detallados:** [BUGS.MD](BUGS.MD) · [MEJORAS.MD](MEJORAS.MD)

---

## 1. Diagnóstico General

**LupasReader** es una aplicación multiplataforma (.NET 10 / Avalonia 11.2.3) notablemente ambiciosa y con una base funcional madura: **compila limpia en `src/` (`0` errores, `0` warnings)**, cuenta con **564 pruebas automatizadas en verde**, **localización 100 % sincronizada en 6 idiomas** (786 claves cada uno) y un arranque/cierre de ejecutable correcto.

Sin embargo, el crecimiento rápido de funcionalidades (lector de cómics + OCR/traducción ONNX + motor EPUB/FB2/MD/TXT + TTS SAPI5/Sherpa/OpenAL + exportación PDF/CBZ/EPUB/MP3/M4B + biblioteca y explorador) ha generado tres focos principales de riesgo:

1. **Concurrencia y ciclo de vida de recursos:** Uso incorrecto de `ConfigureAwait(false)` en ViewModels, `Dispose()` de servicios singleton compartidos (`ITtsService`), *use-after-free* en inferencia ONNX con timeout, deadlocks en archivos RAR/7z sólidos y carreras en persistencia de sesión/búsqueda/TTS.
2. **Integridad de datos y seguridad:** Crash al migrar BDs legacy, pérdida de `EndBlockIndex` en backups, `CompactDatabase()` que deja el `-wal` sin truncar, bypass de validación en `tar.exe` (Zip Slip), desbordamiento de entero `unsafe` en portapapeles Windows y límites de tamaño/OOM ausentes en `FolderComicSource`/`PdfComicSource`/`MarkdownBookParser`.
3. **Deuda arquitectónica (*God Classes*):** Varios ViewModels y *code-behind* superan las 1 500–4 200 líneas, dificultando mantener invariantes de estado (como la sobrescritura de rotación/vista desde `ComicEffectsPanel` o la desincronización de foco/atajos en `MainWindow`).

---

## 2. Métricas Base del Proyecto

| Métrica | Valor |
| :--- | :--- |
| Archivos en `src/LupasReader` (excluyendo `bin/obj`) | **138** (127 `.cs`/`.axaml` + recursos) |
| Líneas de código C# (`src/LupasReader`) | **59 067 LOC** |
| Líneas de AXAML (`src/LupasReader`) | **7 268 LOC** |
| Compilación `LupasReader.sln` | **0 errores**, **0 warnings** en `src/`, **21 warnings** en `LupasReader.Tests` |
| Tests unitarios/integración (`LupasReader.Tests`) | **499 / 499 correctos** |
| Tests headless UI (`LupasReader.HeadlessTests`) | **65 / 65 correctos** |
| Localización (`Assets/Locales/*.json`) | **6 idiomas × 786 claves** (`0` faltantes, `0` desajustes de placeholders) |
| Ocurrencias de `async void` en `src/` | **8** |
| Arranque real `LupasReader.exe` (APPDATA aislado) | Correcto (`LupasReader - Biblioteca`, `ExitCode: 0`) |
| Probes funcionales ejecutados en esta auditoría | **17 escenarios** (`17` entradas marcadas como verificadas funcionalmente en `BUGS.MD` —incl. `BUG-SRC-15` matizado para paneles oscuros— + `1` falso positivo `Unpremul` descartado) |

### Top 10 archivos más grandes de `src/LupasReader`

| Archivo | LOC |
| :--- | ---: |
| `ViewModels/ReaderViewModel.cs` | 4 259 |
| `ViewModels/ExplorerViewModel.cs` | 3 141 |
| `Views/EpubReaderView.axaml.cs` | 2 597 |
| `ViewModels/LibraryViewModel.cs` | 2 559 |
| `ViewModels/MainWindowViewModel.cs` | 1 936 |
| `Views/ReaderView.axaml.cs` | 1 850 |
| `ViewModels/SettingsViewModel.cs` | 1 797 |
| `Views/MainWindow.axaml.cs` | 1 604 |
| `Controls/ComicCanvasControl.cs` | 1 349 |
| `Views/LibraryView.axaml.cs` | 1 289 |

---

## 3. Matriz Resumen de Errores ([BUGS.MD](BUGS.MD))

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

## 4. Matriz Resumen de Mejoras ([MEJORAS.MD](MEJORAS.MD))

| Categoría | Alta | Media | Baja | Total |
| :--- | :---: | :---: | :---: | :---: |
| 1. Arquitectura y Patrones de Diseño | 5 | 2 | 1 | **8** |
| 2. Rendimiento y Gestión de Memoria | 6 | 4 | 0 | **10** |
| 3. Robustez, Concurrencia y Seguridad | 4 | 4 | 0 | **8** |
| 4. Mejoras Funcionales y Experiencia de Usuario (UX) | 0 | 4 | 2 | **6** |
| 5. Calidad de Código, Dependencias, Build y Testing | 1 | 2 | 1 | **4** |
| **TOTAL** | **16** | **16** | **4** | **36** |

---

## 5. Top 12 Prioridades Inmediatas

1. **`BUG-SEC-01` (Crítico)** — Zip Slip / bypass de validación y extracción sin límite en `TryExtractWithWindowsTarAsync` (`PluginDownloadService.cs`).
2. **`BUG-DAT-01` (Crítico · Verificado)** — Crash al migrar BDs legacy sin `CollectionId` (`AppDatabase.cs` → `'no such table: SessionTabs'`).
3. **`BUG-COM-01` (Crítico · Verificado)** — `ReaderViewModel.Dispose()` dispone el `ITtsService` singleton compartido, matando el TTS en toda la app.
4. **`BUG-EPUB-02` (Crítico · Verificado)** — Los mangas/cómics EPUB se truncan silenciosamente a **12 páginas** (`EpubBook.DetectComicLike`).
5. **`BUG-EPUB-01` (Crítico)** — Mutación cross-thread de `AvailableFonts` y fuente guardada ignorada al abrir eBooks.
6. **`BUG-EPUB-03` (Crítico)** — Crash cross-thread al auto-avanzar capítulo TTS en modo paginado y carrera con `GoToChapter`.
7. **`BUG-EPUB-04` (Crítico)** — Virtualización Scroll de EPUB rota (`Placeholder` nunca eliminado, `Children.Clear()` en cada scroll, medición síncrona completa).
8. **`BUG-AI-01` (Crítico)** — *Use-After-Free* nativo en `OnnxOcrService.RunWithTimeout` cuando expira el timeout de 120 s.
9. **`BUG-SRC-01` (Crítico)** — Deadlock permanente en `SharpCompressComicSource.GetPageBytesAsync` para archivos RAR/7z sólidos.
10. **`BUG-LIB-01` (Crítico)** — Mutación cross-thread de `ObservableCollection` en `ExplorerViewModel` → `Library.RefreshAsync()`.
11. **`BUG-SHL-01` (Crítico)** — Race condition con pérdida silenciosa de persistencia de sesión en `MainWindowViewModel`.
12. **`BUG-COM-02` / `BUG-DAT-02` / `BUG-DAT-03` (Altos · Verificados)** — Efectos que borran rotación/ViewMode/WebtoonZoom, `CompactDatabase()` que **aumenta** el tamaño por WAL invertido (`1,79 → 2,68 MB`), y backup que pierde `EndBlockIndex` en resaltados multi-bloque.

---

## 6. Hoja de Ruta Recomendada (4 Fases)

### Fase 1 — Críticos y *Quick Wins* de Alto Impacto (1–3 días)
- Corregir los **11 bugs Críticos** listados arriba (priorizando `BUG-COM-01`, `BUG-EPUB-02`, `BUG-DAT-01`, `BUG-SEC-01`, `BUG-SHL-01`, `BUG-LIB-01`, `BUG-SRC-01`, `BUG-AI-01`, `BUG-EPUB-01/03/04`).
- Aplicar *quick wins* verificados: `BUG-DAT-02` (invertir `VACUUM; wal_checkpoint(TRUNCATE);`), `BUG-DAT-03` (`EndBlockIndex` en backups), `BUG-DAT-04` (guarda de ruta vacía), `BUG-DAT-05` (validar padre en `MoveCollection`), `BUG-COM-02` (fusionar efectos sin borrar ajustes), `BUG-COM-06` (`SetCurrentValue`), `BUG-COM-07` (orden de `ScaleMin/Max`), `BUG-SHL-03` (tecla `S` en Ajustes), `BUG-SHL-06` (`Grid` en barra de pestañas), `BUG-SHL-09/10` (`ShortcutService`), `BUG-EPUB-09` (`#anchor` en TOC), `BUG-EPUB-11` (`IsSearchOpen` en resaltados), `BUG-LIB-04` (z-order de `LibraryScroll`).

### Fase 2 — Seguridad, Integridad de Datos y Concurrencia (3–5 días)
- Cerrar todos los bugs **Altos** restantes en IPC (`BUG-SEC-04`), portapapeles `unsafe` (`BUG-SEC-02`), `ShowInFolder` (`BUG-SEC-03`), descargas HTTPS/redirecciones (`BUG-SEC-05`), OOM en PDF/Folder/SharpCompress (`BUG-SEC-06/07/08`), ONNX/Sherpa/OpenAL (`BUG-AI-02..06`), exportadores (`BUG-SRC-04/05`), `LogService` (`BUG-SHL-07/08`) y `HelpDialog`/modales (`BUG-SHL-02/04/05`).
- Endurecer `LupasReader.csproj` (`MEJ-CAL-01`), permisos de escritura en `GetPreferred*Folder()` (`MEJ-ROB-02`) y límites agregados en `Fb2Parser` (`MEJ-ROB-03`).
- Añadir tests de regresión para todos los bugs críticos y altos (`MEJ-CAL-04`).

### Fase 3 — Refactorización Estructural y Rendimiento (1–2 semanas)
- Separar `ComicImageEffects` vs `ComicReaderPreferences` + `ComicSpreadCalculator` (`MEJ-ARQ-05`).
- Propagar `SourceBlockIndex`/`SourceCharOffset` en `EpubContentBlock` (`MEJ-ARQ-04`).
- Implementar tablas satélite para BLOBs + `PRAGMA synchronous = NORMAL` + CTE recursivo (`MEJ-PERF-01`).
- Cachear `SKImage` por `SharedBitmap` y filtros Skia (`MEJ-PERF-02`), techo en bytes en `PageCacheManager` (`MEJ-PERF-04`), `ZLibStream` en `PdfExportService` (`MEJ-PERF-06`), y mover I/O síncrono fuera del hilo UI (`MEJ-PERF-05`).
- Iniciar descomposición progresiva de `ReaderViewModel`, `ExplorerViewModel`, `LibraryViewModel`, `MainWindowViewModel`, `SettingsViewModel` y sus *code-behind* (`MEJ-ARQ-01/02/03`), además de `PRAGMA foreign_keys = ON` (`MEJ-ROB-01`).

### Fase 4 — Evolución Funcional y Calidad Continua (continuo)
- Resolver los bugs **Medios** y **Bajos** restantes de [BUGS.MD](BUGS.MD) (culturas ICU, CJK/RTL, `EpubHyphenator`, `NaturalSortComparer`, paridad de Explorador/Biblioteca, estilos tema Claro).
- Abordar mejoras de UX (`MEJ-UX-01..06`: EXIF, SVG/`@font-face`/CSS, `RunOptions.Terminate` en NLLB, StarDict `.syn`, paridad de menús).
- Dejar `LupasReader.Tests` con `0` warnings (`MEJ-CAL-02`) y limpiar código muerto (`MEJ-CAL-03`).
