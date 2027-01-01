# Resumen Ejecutivo — Auditoría de `src/LupasReader`

> **Alcance auditado:** Exclusivamente `src/LupasReader` (excluyendo `bin/` y `obj/`).  
> **Cobertura:** **138 archivos** (135 de código/XAML/JSON/configuración + 3 binarios: `icon.ico`, `icon.png`, `ffmpeg.exe`). **74.386 líneas físicas totales** (66.979 líneas no vacías).  
> **Fecha del informe:** 2026-12-31.

---

## 1. Documentos generados

| Documento | Propósito | Enlace |
| --- | --- | --- |
| **Diseño Técnico** | Arquitectura, stack, DI, esquema SQLite/ER, subsistemas, diagramas de secuencia, concurrencia/cachés e inventario completo de los 138 archivos. | [antigravity-report-tecnico.md](file:///c:/Users/ivana/Downloads/Antigravity/Projects/lupasCBReaderEx/reports_ia_local/antigravity-report-tecnico.md) |
| **Mejoras** | Diagnóstico arquitectónico, cambios de patrones de diseño, descomposición concreta de *God Classes*, mejoras técnicas/funcionales y hoja de ruta priorizada en 4 fases. | [antigravity-report-mejoras.md](file:///c:/Users/ivana/Downloads/Antigravity/Projects/lupasCBReaderEx/reports_ia_local/antigravity-report-mejoras.md) |
| **Bugs y Riesgos** | Catálogo de 48 bugs y riesgos clasificados por criticidad (P0–P3) y tipo, con trazabilidad exacta `archivo:línea`, causa raíz, impacto y corrección. | [antigravity-report-bugs.md](file:///c:/Users/ivana/Downloads/Antigravity/Projects/lupasCBReaderEx/reports_ia_local/antigravity-report-bugs.md) |
| **Resumen Ejecutivo** | Este documento: visión global, métricas clave y síntesis de cada informe. | [antigravity-report-resumen.md](file:///c:/Users/ivana/Downloads/Antigravity/Projects/lupasCBReaderEx/reports_ia_local/antigravity-report-resumen.md) |

---

## 2. Resumen del contenido de cada informe

### 2.1 `antigravity-report-tecnico.md`
Documenta el diseño técnico completo de **LupasReader** (`.NET 10`, `Avalonia 11.2.3`, `Skia`, `SQLite`, `ONNX Runtime`, `Sherpa-ONNX`, `OpenAL Soft`, `SharpCompress`, `PDFtoImage`, `ffmpeg` embebido):
- **DI y arranque:** los **30 servicios** registrados en `App.axaml.cs` (todos `Singleton`), instancia única por `NamedPipe` y gestión de temas `Dark`/`Light`.
- **Modelo de datos y SQLite:** diagrama ER con las **14 tablas**, sus índices (incl. `COLLATE NOCASE` en Windows), estrategia de migración ad-hoc y resumen de los 9 archivos de `Data/`.
- **Subsistemas:**
  - Lector de cómics (`Services/Sources/`, `PageCacheManager`, `ComicPanelDetectorService`, `ImageProcessingService`, `ComicCanvasControl`, `WebtoonPageControl`).
  - Lector de eBooks (`EpubBook`, `Fb2Parser`, `MarkdownBookParser`, `TextBookParser`, `EpubCssParser`, `EpubHtmlParser`, `EpubHyphenator`, `StarDictService`, `JustifiedParagraphControl`, `EpubBlockRenderer`).
  - TTS y audio (`TtsService`, `SherpaTtsService`, `PiperVoice*`, `OpenAlAudioPlayer`, `AudioExportService`).
  - OCR y traducción local (`HybridOcrService`, `WindowsOcrService`, `OnnxOcrService`, `OnnxTranslationService`, `SentencePieceUnigramTokenizer`).
  - Exportación (CBZ/EPUB/PDF), respaldo JSON, descargas seguras de plugins y servicios de plataforma.
- **Diagramas Mermaid:** arquitectura por capas, esquema ER SQLite y 3 diagramas de secuencia (renderizado de cómic, lectura+TTS EPUB y OCR+traducción).
- **Inventario completo:** relación de los 138 archivos de `src/LupasReader`.

### 2.2 `antigravity-report-mejoras.md`
Recoge la evaluación de arquitectura, diseño y producto:
- **Fortalezas:** seguridad defensiva en descargas/XML/decodificación de imágenes, rendering GPU Skia, *lease pooling* para modelos nativos y paridad del **100 % en los 6 locales** (786 claves cada uno).
- **Patrones recomendados:** *Unit of Work* (`BEGIN IMMEDIATE`) + migraciones con `PRAGMA user_version`, *Options Pattern* para `AppSettings`, `DeferredDisposable` compartido, actor/hilo dedicado para OpenAL, factoría `SafeXmlReaderSettings`, *Template Method* para descargas de plugins, `FloatingPanelDragHelper` unificado, `WeakReferenceMessenger` y puertos para testabilidad (`IDispatcherService`, `IShellLauncher`, `IFileSystem`).
- **Descomposición de *God Classes*:** plan concreto para dividir `ReaderViewModel` (4.403 L), `EpubReaderViewModel.*` (3.337 L), `ExplorerViewModel` (3.213 L), `LibraryViewModel` (2.656 L), `MainWindowViewModel` (2.005 L) y `SettingsViewModel` (1.887 L), así como reducir el code-behind en las vistas principales.
- **Mejoras técnicas y funcionales:** streaming JSON (evitar LOH), `StreamWriter` persistente en `LogService`, `SKImage` cacheado en `ComicCanvasControl`, detección de ciclos n-gramas en traducción, accesibilidad (`AutomationProperties.Name`) y verificación SHA-256 desde UI.
- **Hoja de ruta en 4 fases:** Quick Wins → Estabilidad y Rendimiento → Calidad de IA y Funcional → Refactorización Estructural.

### 2.3 `antigravity-report-bugs.md`
Presenta el catálogo priorizado de **48 bugs y riesgos técnicos**:
- **Por criticidad:** **0 Críticos (P0)** · **12 Altos (P1)** · **21 Medios (P2)** · **15 Bajos (P3)**.
- **Métricas estáticas clave:** 251 `catch` vacíos/triviales, 8 `async void`, 10 `.Result`/`.GetAwaiter().GetResult()`, 3 `Thread.Sleep`, 0 `GC.Collect`, 17 `Process.Start`, 23 bloques/métodos `unsafe` y 35 implementaciones de `IDisposable`.
- **Principales hallazgos P1 (verificados en código):**
  1. Posible doble `Dispose()` en `SharedBitmap.Lease` (`Models/SharedBitmap.cs`).
  2. Transacciones `DEFERRED` en SQLite con riesgo de `SQLITE_BUSY` inmediato (`Data/*.cs`).
  3. Falta de `FOREIGN KEY` / `PRAGMA foreign_keys=ON` (`Data/AppDatabase.cs`).
  4. Validación ausente/incompleta de esquemas en `Process.Start` (`PlatformService.OpenUrl`, `EpubReaderView.HandleLinkClicked`).
  5. Contexto OpenAL *thread-local* no reactivado desde otros hilos (`OpenAlAudioPlayer.cs`).
  6. `DownloadWindowsFfmpegAsync` sin reutilizar `HttpClient` ni límite de tamaño (`AudioExportService.cs`).
  7. Invalidación incompleta de `.prepared` en `PiperVoiceDiscovery.cs`.
  8. Polling WinRT sin timeout interno en `WindowsOcrService.cs`.
  9. Decoding greedy sin detección de ciclos n-gramas en `OnnxTranslationService.cs`.
  10. Carrera sobre `List<T> _allFilesInDir` en `ExplorerViewModel.cs`.
  11. `async void RunExplorerAsync` con `catch { }` vacío (`ExplorerView.axaml.cs`) y carreras de `Dispose()` en `EpubReaderViewModel`, `ReaderViewModel` y `AudioExportDialogViewModel`.

---

## 3. Conclusión y prioridad inmediata

**LupasReader** posee una base funcional y técnica muy ambiciosa y notablemente cuidada en áreas complejas (seguridad de descargas, rendering Skia GPU, pooling ONNX/Sherpa, localización). Los mayores riesgos inmediatos no están en fallos de diseño de producto, sino en:
1. **Concurrencia y ciclo de vida de recursos nativos/CTS** (`SharedBitmap.Lease`, OpenAL, WinRT timeout, `Dispose()` en ViewModels).
2. **Transacciones SQLite (`BEGIN IMMEDIATE`) e integridad referencial**.
3. **Endurecimiento de enlaces/URLs externas (`Process.Start`) y visibilidad de excepciones** (`catch` vacíos / `async void`).
4. **Mantenibilidad a largo plazo**, abordable incrementalmente descomponiendo las *God Classes* según la hoja de ruta de [antigravity-report-mejoras.md](file:///c:/Users/ivana/Downloads/Antigravity/Projects/lupasCBReaderEx/reports_ia_local/antigravity-report-mejoras.md).
