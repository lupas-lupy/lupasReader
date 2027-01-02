# Bug & Risk Analysis Report: LupasReader

## 1. Executive Summary
This report categorizes potential technical risks and bugs identified through static code analysis and architectural review. As no runtime testing was performed, these are classified as **Architectural Risks** or **Identified Patterns** that may lead to bugs under specific conditions.

## 2. Bug Catalog

### 2.1 Concurrency & Threading

| ID | Type | Severity | Description | Potential Impact |
| :--- | :--- | :--- | :--- | :--- |
| **BUG-01** | Concurrency | **High** | **Manual Cancellation Risk**: The `_detached` pattern requires manual checks. If a new developer implements an `async` method in a ViewModel and forgets to check `if (_detached)`, a background task might attempt to update a disposed object or a non-existent UI element. | `ObjectDisposedException` or inconsistent UI state. |
| **BUG-02** | Concurrency | **Medium** | **Race Condition in Rapid Refresh**: Although `_refreshGeneration` is used, a very rapid sequence of `RefreshAsync` calls could still lead to transient states where multiple background tasks are competing for the same `LibraryRepository` resources. | Temporary UI flickering or stale data. |

### 2.2 Memory & Resource Management

| ID | Type | Severity | Description | Potential Impact |
| :--- | :--- | :--- | :--- | :--- |
| **BUG-03** | Memory | **Medium** | **Large Library Memory Footprint**: The current architecture keeps the entire `_allEntries` list in memory. For libraries exceeding 50k-100k items, this will cause significant RAM pressure. | Slow application performance or OOM (Out of Memory) crashes. |
| **BUG-04** | Memory | **Low** | **Bitmap Lifecycle Management**: While `DisposeCovers()` is implemented, the complexity of the "detach-then-dispose-on-background" logic increases the risk of memory leaks if the lifecycle of a `LibraryCardViewModel` is not perfectly managed. | Gradual increase in RAM usage over long sessions. |

### 2.3 Logic & Functional

| ID | Type | Severity | Description | Potential Impact |
| :--- | :--- | :--- | :--- | :--- |
| **BUG-05** | Logic | **Low** | **Search Debounce Edge Case**: If a user types extremely rapidly, there is a small window where `_searchDebounce.Stop()` and `Start()` might interact with the `RebuildDisplayItems` call if the timer fires exactly during a manual rebuild. | Unexpected search results or UI stutter. |
| **BUG-06** | Logic | **Low** | **Natural Sort Consistency**: The use of `NaturalSortComparer` is excellent, but edge cases in filename formatting (e.g., leading zeros vs. non-zero) should be verified across different OS environments. | Inconsistent sorting order between Windows and Linux. |

### 2.4 Security

| ID | Type | Severity | Description | Potential Impact |
| :--- | :--- | :--- | :--- | :--- |
| **BUG-07** | Security | **Low** | **IPC Path Injection**: The `SingleInstanceService` accepts a path via IPC. While currently used for legitimate files, a malicious process could attempt to pass paths to sensitive system files. | Potential information disclosure if the app opens files it shouldn't. |

## 3. Summary Table

| Severity | Count |
| :--- | :--- |
| **Critical** | 0 |
| **High** | 1 |
| **Medium** | 2 |
| **Low** | 4 |
| **Total** | **7** |

## 4. Recommendations
1.  **Immediate**: Transition from the manual `_detached` pattern to standard `CancellationToken` usage to eliminate **BUG-01**.
2.  **Short-term**: Implement path validation in `SingleInstanceService` to mitigate **BUG-07**.
3.  **Medium-term**: Introduce paging/windowing in the data layer to address **BUG-03**.
