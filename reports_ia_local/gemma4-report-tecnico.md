# Technical Design Report: LupasReader

## 1. Executive Summary
LupasReader is a cross-platform desktop application built using **.NET 10** and the **Avalonia UI** framework. The application is designed to manage and read various digital media formats (comics, EPUBs, etc.) with advanced features such as OCR, translation, and text-to-speech (TTS). The architecture is highly modular, prioritizing performance, concurrency management, and a responsive user interface.

## 2. Architectural Pattern: MVVM & Dependency Injection
The application strictly adheres to the **Model-View-ViewModel (MVVM)** pattern, which ensures a clean separation of concerns:

*   **Model**: Represents the data structures (e.g., `LibraryEntry`, `ComicMetadata`, `LibraryCollection`) and the data access layer (Repositories).
*   **View**: Defined in Avalonia XAML, these components are responsible for the visual presentation and are kept "thin" by delegating logic to ViewModels.
*   **ViewModel**: Acts as the intermediary, managing the state of the View and executing business logic through Commands. The application leverages `CommunityToolkit.Mvvm` to implement `ObservableObject` and `RelayCommand`.

**Dependency Injection (DI)**:
A central `IServiceProvider` is configured during application startup in `App.axaml.cs`. Services (Repositories, LogService, etc.) and ViewModels are registered as **Singletons**, facilitating easy access across the application while maintaining a single source of truth for stateful services.

## 3. Component Breakdown

### 3.1 Data Layer (Persistence)
The application uses **SQLite** via `Microsoft.Data.Sqlite` for local data storage. 
*   **Repository Pattern**: Access to data is abstracted through specialized repositories (e.g., `LibraryRepository`, `SettingsRepository`, `SessionRepository`), shielding the business logic from direct SQL manipulation.
*   **Schema Management**: The `AppDatabase` class implements a robust migration system using `ALTER TABLE` and `EnsureColumnExists` patterns, ensuring seamless upgrades for users.

### 3.2 Service Layer (Business Logic)
The service layer is highly modular and specialized:
*   **Core Services**: `LogService` (centralized logging), `LocalizationService` (i18n), `PlatformService` (OS abstractions).
*   **Media Processing**: `ImageProcessingService`, `OcrService` (Hybrid OCR with ONNX), `TranslationService` (ONNX-based).
*   **Extraction & Parsing**: `EpubService`, `ComicInfoParser`, and various `Source` handlers (Zip, Rar, Tar, etc.) using `SharpCompress`.
*   **Audio/TTS**: `SherpaTtsService` and `TtsServiceFactory` providing advanced text-to-speech capabilities.

### 3.3 ViewModel Layer (State Management)
ViewModels manage complex UI states. A notable feature is the use of **command-based interaction** and **property-change notification** to drive the UI. The `LibraryViewModel` manages a complex hierarchy of collections, search states, and filter criteria.

## 4. Key Design Patterns

*   **Singleton Pattern**: Used for core services and the single-instance application instance to ensure global state consistency.
*   **Factory Pattern**: Employed in `TtsServiceFactory` and `ComicSourceFactory` to instantiate complex objects based on runtime context.
*   **Strategy Pattern**: Implemented in the `IComicSource` and `IOcrService` interfaces, allowing the application to swap different implementation strategies (e.g., Windows OCR vs. ONNX OCR) at runtime.
*   **Observer Pattern**: Leveraged via `INotifyPropertyChanged` and Avalonia's data-binding engine.

## 5. Concurrency and Performance Model

LupasReader implements a sophisticated concurrency model to maintain UI responsiveness:

*   **Semaphore-based Throttling**: To prevent resource exhaustion (CPU/Memory) during heavy operations like image decoding or OCR, `SemaphoreSlim` is used to limit concurrent tasks.
*   **Asynchronous Programming (TAP)**: Extensive use of `async/await` ensures that I/O-bound and CPU-bound tasks do not block the UI thread.
*   **Background Processing**: Heavy computations (e.g., `Task.Run` for image decoding) are explicitly moved to the ThreadPool.
*   **UI Synchronization**: `Dispatcher.UIThread.Post` is used to safely marshal results from background threads back to the Avalonia UI thread.
*   **Lazy Loading & Virtualization**: Support for UI virtualization is augmented by "Lazy Loading" covers—bitmaps are only fetched and decoded when the corresponding card enters the viewport.

## 6. Technical Stack Summary

| Layer | Technology |
| :--- | :--- |
| **Runtime** | .NET 10 |
| **UI Framework** | Avalonia UI (11.2.3) |
| **Database** | SQLite |
| **AI / ML** | ONNX Runtime, Sherpa-ONNX |
| **Compression** | SharpCompress |
| **Graphics** | SkiaSharp |
| **Audio** | Silk.NET (OpenAL) |
