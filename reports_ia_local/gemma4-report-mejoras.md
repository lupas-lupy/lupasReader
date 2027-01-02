# Improvement & Optimization Report: LupasReader

## 1. Executive Summary
This report identifies opportunities to enhance the architecture, performance, and maintainability of LupasReader. While the current implementation is high-quality, addressing the following areas will improve scalability and developer productivity.

## 2. Architectural & Design Improvements

### 2.1 Decomposition of the "God ViewModel"
**Observation**: The `LibraryViewModel` manages an excessive number of responsibilities (filtering, sorting, collection hierarchy, search, cover loading, selection, etc.).
**Proposal**:
*   **Refactor into Sub-ViewModels**: Decompose `LibraryViewModel` into smaller, specialized components such as `LibraryFilterViewModel`, `LibraryCollectionManagerViewModel`, and `LibrarySearchViewModel`.
*   **Service-Based Logic**: Move complex logic (like the hierarchical collection tree construction) into a dedicated `LibraryHierarchyService`.

### 2.2 Enhanced Service Modularization
**Observation**: As the application grows, the `ConfigureServices` method in `App.axaml.cs` becomes a bottleneck for maintenance.
**Proposal**:
*   **Service Collection Extensions**: Use `IServiceCollection` extension methods (e.g., `services.AddLibraryServices()`, `services.AddMediaServices()`) to organize registration.

### 2.3 Formalizing the "Detached" Pattern
**Observation**: The `_detached` pattern used to cancel asynchronous operations is effective but relies on manual implementation in every ViewModel/Service.
**Proposal**:
*   **CancellationToken Integration**: Replace the manual `_detached` boolean with standard .NET `CancellationTokenSource`. This is more idious, integrates better with existing libraries, and reduces the risk of "forgotten" checks.

## 3. Performance & Scalability

### 3.1 Memory Management for Massive Libraries
**Observation**: For libraries with tens of thousands of entries, the in-memory storage of `_allEntries` and various dictionaries in `LibraryViewModel` may lead to high RAM usage.
**Proposal**:
*   **Paged Data Loading**: Implement a paging or "windowing" mechanism in the `LibraryRepository` to fetch only a subset of entries from SQLite at a time.
*   **Flyweight Pattern**: Use the Flyweight pattern for metadata that is frequently repeated across entries.

### 3.2 Rendering Pipeline Optimization
**Observation**: While cover loading is lazy, the `RebuildDisplayRows` process still involves O(n) operations on the main thread for row calculation.
**Proposal**:
*   **Virtualizing Collection**: Ensure the UI uses a truly virtualizing layout where the number of items in the `ObservableCollection` is managed dynamically based on the viewport.

## 4. Code Quality & Maintainability

### 4.1 Testability
**Observation**: Many business rules are embedded within ViewModels (e.g., the logic for `CountLabel` or `ProgressLabel`).
**Proposal**:
*   **Unit Testing of Logic**: Extract formatting and calculation logic into pure, testable helper classes or services.
*   **Mocking Dependencies**: Ensure all services are fully interface-based to allow for robust unit testing using mocking frameworks.

### 4.2 Standardizing Error Handling
**Observation**: Error handling is robust but sometimes relies on local `try-catch` blocks that might be redundant if a global error policy is applied.
**Proposal**:
*   **Global Exception Policy**: Define a standardized way to handle "expected" errors (like `IOException` during file access) vs. "unexpected" errors, perhaps using a middleware-like pattern in the service layer.

## 5. Functional & Security Enhancements

### 5.1 Security: IPC Hardening
**Observation**: The `SingleInstanceService` uses IPC to pass file paths.
**Proposal**:
*   **Path Validation**: Ensure that the path received via IPC is strictly validated against malicious inputs (e.g., directory traversal attempts) before being passed to the library.

### 5.2 Functional: Advanced Filtering
**Proposal**:
*   Introduce more complex query capabilities (e.g., date ranges, file size, multi-tag boolean logic) to improve user experience in large libraries.
