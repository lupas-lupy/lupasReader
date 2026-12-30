using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LupasReader.Data;
using LupasReader.Models;
using LupasReader.Services;
using LupasReader.Services.Sources;

namespace LupasReader.ViewModels;

public sealed partial class BatchExportItemViewModel : ViewModelBase
{
    public string SourcePath { get; }
    public string DisplayName { get; }
    public string RelativeFolder { get; }

    [ObservableProperty] private string _statusText = "";

    public BatchExportItemViewModel(string sourcePath, string displayName, string relativeFolder, string initialStatus)
    {
        SourcePath = sourcePath;
        DisplayName = displayName;
        RelativeFolder = relativeFolder;
        StatusText = initialStatus;
    }
}

public enum BatchOutputFormat { Cbz, Epub, Pdf }

public sealed partial class BatchExportViewModel : ViewModelBase, IDisposable
{
    private readonly CbzExportService _exportService;
    private readonly EpubExportService _epubExportService;
    private readonly PdfExportService _pdfExportService;
    private readonly AppSettings _settings;
    private readonly LocalizationService _loc;
    private readonly LogService? _logService;

    private CancellationTokenSource? _cts;
    private List<string> _pendingFolders = [];
    private BatchOutputFormat _targetOutputFormat = BatchOutputFormat.Cbz;
    private bool _disposed;

    public LocalizationService Loc => _loc;
    public ComicEffectsViewModel Effects { get; }
    public ObservableCollection<BatchExportItemViewModel> Items { get; } = [];

    [ObservableProperty] private bool _isOpen;
    [ObservableProperty] private bool _isEffectsOpen;
    [ObservableProperty] private bool _isExportOptionsOpen;
    [ObservableProperty] private bool _isRecursivePromptOpen;
    [ObservableProperty] private bool _isDeleteConfirmOpen;
    [ObservableProperty] private bool _isProgressModalOpen;
    [ObservableProperty] private bool _isConverting;

    [ObservableProperty] private string _outputFolder = "";
    [ObservableProperty] private string _outputFolderError = "";
    [ObservableProperty] private string _fileSuffix = "_export";
    [ObservableProperty] private bool _keepFolderStructure = true;
    [ObservableProperty] private int _existingFileModeIndex; // 0=Skip, 1=Overwrite
    [ObservableProperty] private bool _deleteOriginal;

    [ObservableProperty] private int _formatIndex; // 0=webp, 1=png
    [ObservableProperty] private int _quality = 78;
    [ObservableProperty] private int _scaleModeIndex; // 0=original, 1=percent, 2=maxWidth, 3=maxHeight
    [ObservableProperty] private int _scaleValue = 75;
    [ObservableProperty] private int _threads = 1;

    [ObservableProperty] private string _filtersSummary = "";
    [ObservableProperty] private double _globalProgressPercent;
    [ObservableProperty] private string _globalProgressText = "";
    [ObservableProperty] private double _currentProgressPercent;
    [ObservableProperty] private string _currentProgressText = "";
    [ObservableProperty] private string _summaryStatusText = "";
    [ObservableProperty] private string _progressLogText = "";

    public int MaxThreads { get; } = Math.Max(1, Environment.ProcessorCount);
    public bool HasItems => Items.Count > 0;
    public bool ShowScaleValue => ScaleModeIndex != 0;

    public string ScaleLabel => ScaleModeIndex switch
    {
        1 => _loc["export.scalePercentVal"],
        2 => _loc["export.scaleMaxWVal"],
        3 => _loc["export.scaleMaxHVal"],
        _ => ""
    };

    public string ScaleUnit => ScaleModeIndex == 1 ? "%" : "px";
    public int ScaleMin => ScaleModeIndex == 1 ? 10 : 200;
    public int ScaleMax => ScaleModeIndex == 1 ? 100 : 8000;
    public int ScaleStep => ScaleModeIndex == 1 ? 5 : 100;

    public Func<Task<IReadOnlyList<string>>>? RequestPickFilesAsync { get; set; }
    public Func<Task<string?>>? RequestPickFolderAsync { get; set; }
    public Func<string, Task<string?>>? RequestPickOutputFolderAsync { get; set; }

    public BatchExportViewModel(
        CbzExportService exportService,
        AppSettings settings,
        LocalizationService loc,
        EffectPresetRepository presetRepo,
        LogService? logService = null,
        EpubExportService? epubExportService = null,
        PdfExportService? pdfExportService = null)
    {
        _exportService = exportService;
        _epubExportService = epubExportService ?? new EpubExportService(new ImageProcessingService());
        _pdfExportService = pdfExportService ?? new PdfExportService(new ImageProcessingService());
        _settings = settings;
        _loc = loc;
        _logService = logService;

        Effects = new ComicEffectsViewModel(presetRepo, settings, loc, showReaderBg: false, logService: logService);
        Effects.SettingsChanged += (_, _) => UpdateFiltersSummary();
        Effects.CloseRequested += () => IsEffectsOpen = false;

        Items.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasItems));
        _loc.PropertyChanged += OnLocalizationPropertyChanged;
    }

    private void OnLocalizationPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        OnPropertyChanged(nameof(ScaleLabel));
        UpdateFiltersSummary();
    }

    public void Open()
    {
        FormatIndex = _settings.ExportFormat.ToLowerInvariant() switch
        {
            "png" => 1,
            "jpg" or "jpeg" => 2,
            _ => 0
        };
        Quality = Math.Clamp(_settings.ExportQuality, 1, 100);
        ScaleModeIndex = _settings.ExportScaleMode switch
        {
            "percent" => 1,
            "maxWidth" => 2,
            "maxHeight" => 3,
            _ => 0
        };
        ScaleValue = _settings.ExportScaleValue > 0 ? _settings.ExportScaleValue : 75;
        int defThreads = Math.Max(1, Math.Min(MaxThreads, MaxThreads - 1));
        Threads = _settings.ExportThreads > 0 ? Math.Clamp(_settings.ExportThreads, 1, MaxThreads) : defThreads;

        OutputFolder = string.IsNullOrWhiteSpace(_settings.ExportOutputFolder)
            ? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
            : _settings.ExportOutputFolder;
        OutputFolderError = "";
        FileSuffix = _settings.ExportFileSuffix ?? "_export";
        KeepFolderStructure = true;
        DeleteOriginal = false;

        Effects.RefreshPresets();
        Effects.LoadFrom(ComicImageSettings.FromDefaults(_settings));
        UpdateFiltersSummary();

        IsEffectsOpen = false;
        IsExportOptionsOpen = false;
        IsRecursivePromptOpen = false;
        IsDeleteConfirmOpen = false;
        IsProgressModalOpen = false;
        IsOpen = true;
    }

    [RelayCommand]
    private void Close()
    {
        if (IsConverting) return;
        IsOpen = false;
    }

    [RelayCommand]
    private async Task AddFilesAsync()
    {
        if (RequestPickFilesAsync is null || IsConverting) return;
        var files = await RequestPickFilesAsync();
        if (files.Count > 0)
            AddFiles(files);
    }

    [RelayCommand]
    private async Task AddFolderAsync()
    {
        if (RequestPickFolderAsync is null || IsConverting) return;
        var folder = await RequestPickFolderAsync();
        if (!string.IsNullOrWhiteSpace(folder))
            await ProcessDroppedPathsAsync([folder]);
    }

    [RelayCommand]
    private void ClearQueue()
    {
        if (IsConverting) return;
        Items.Clear();
    }

    [RelayCommand]
    private void RemoveItem(BatchExportItemViewModel? item)
    {
        if (item is null || IsConverting) return;
        Items.Remove(item);
    }

    [RelayCommand]
    private void ToggleEffects()
    {
        IsExportOptionsOpen = false;
        IsEffectsOpen = !IsEffectsOpen;
        if (IsEffectsOpen)
            Effects.RefreshPresets();
    }

    [RelayCommand]
    private void ToggleExportOptions()
    {
        IsEffectsOpen = false;
        IsExportOptionsOpen = !IsExportOptionsOpen;
    }

    [RelayCommand]
    private void CloseExportOptions() => IsExportOptionsOpen = false;

    [RelayCommand]
    private async Task BrowseOutputFolderAsync()
    {
        if (RequestPickOutputFolderAsync is null || IsConverting) return;
        var picked = await RequestPickOutputFolderAsync(OutputFolder);
        if (!string.IsNullOrWhiteSpace(picked))
            OutputFolder = picked;
    }

    public void ProcessDroppedPaths(IReadOnlyList<string> paths)
        => _ = ProcessDroppedPathsAsync(paths);

    public async Task ProcessDroppedPathsAsync(IReadOnlyList<string> paths)
    {
        if (_disposed || IsConverting || paths.Count == 0) return;

        var (files, folders, hasSubdirs) = await Task.Run(() =>
        {
            var foundFiles = new List<string>();
            var foundFolders = new List<string>();
            foreach (var p in paths)
            {
                try
                {
                    if (Directory.Exists(p))
                        foundFolders.Add(p);
                    else if (File.Exists(p) && ComicSourceHelpers.IsSupportedComicFile(p))
                        foundFiles.Add(p);
                }
                catch (Exception ex)
                {
                    _logService?.Warn("BatchExport", $"Error inspecting dropped path '{p}'", ex);
                }
            }

            bool anySubdirs = foundFolders.Any(f =>
            {
                try { return Directory.GetDirectories(f).Length > 0; }
                catch { return false; }
            });
            return (foundFiles, foundFolders, anySubdirs);
        });

        if (_disposed || IsConverting) return;

        if (files.Count > 0)
            AddFiles(files);

        if (folders.Count > 0)
        {
            if (hasSubdirs)
            {
                _pendingFolders = folders;
                IsRecursivePromptOpen = true;
            }
            else
            {
                await AddFoldersAsync(folders, recursive: false);
            }
        }
    }

    [RelayCommand]
    private async Task ConfirmRecursiveFoldersAsync(string includeSubdirs)
    {
        bool recursive = string.Equals(includeSubdirs, "true", StringComparison.OrdinalIgnoreCase);
        IsRecursivePromptOpen = false;
        var folders = _pendingFolders;
        _pendingFolders = [];
        if (folders.Count > 0)
            await AddFoldersAsync(folders, recursive);
    }

    [RelayCommand]
    private void CancelRecursiveFolders()
    {
        IsRecursivePromptOpen = false;
        _pendingFolders = [];
    }

    public void AddFiles(IEnumerable<string> filePaths)
    {
        if (_disposed || IsConverting) return;
        var existing = new HashSet<string>(Items.Select(i => i.SourcePath), StringComparer.OrdinalIgnoreCase);
        foreach (var path in filePaths)
        {
            if (!File.Exists(path) || !ComicSourceHelpers.IsSupportedComicFile(path)) continue;
            if (existing.Add(path))
                Items.Add(new BatchExportItemViewModel(path, Path.GetFileName(path), "", _loc["batch.pending"]));
        }
    }

    public void AddFolders(IEnumerable<string> folderPaths, bool recursive)
        => _ = AddFoldersAsync(folderPaths, recursive);

    public async Task AddFoldersAsync(IEnumerable<string> folderPaths, bool recursive)
    {
        if (_disposed || IsConverting) return;
        var roots = folderPaths.ToList();
        if (roots.Count == 0) return;

        var discovered = await Task.Run(() =>
        {
            var results = new List<(string File, string Display, string FolderPart)>();
            var enumOpts = new EnumerationOptions
            {
                RecurseSubdirectories = recursive,
                IgnoreInaccessible = true
            };

            foreach (var rootDir in roots)
            {
                try
                {
                    if (!Directory.Exists(rootDir)) continue;
                    string trimmedRoot = rootDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                    string rootName = Path.GetFileName(trimmedRoot);
                    if (string.IsNullOrEmpty(rootName)) rootName = trimmedRoot;

                    var files = Directory.EnumerateFiles(trimmedRoot, "*.*", enumOpts)
                        .Where(ComicSourceHelpers.IsSupportedComicFile)
                        .OrderBy(p => p, NaturalSortComparer.Instance)
                        .ToList();

                    foreach (var file in files)
                    {
                        string relDir = Path.GetRelativePath(trimmedRoot, Path.GetDirectoryName(file) ?? trimmedRoot);
                        string folderPart = relDir == "." ? rootName : Path.Combine(rootName, relDir);
                        string display = Path.Combine(folderPart, Path.GetFileName(file));
                        results.Add((file, display, folderPart));
                    }
                }
                catch (Exception ex)
                {
                    _logService?.Warn("BatchExport", $"Error enumerating folder '{rootDir}'", ex);
                }
            }
            return results;
        });

        if (_disposed || IsConverting) return;
        var existing = new HashSet<string>(Items.Select(i => i.SourcePath), StringComparer.OrdinalIgnoreCase);
        foreach (var (file, display, folderPart) in discovered)
        {
            if (existing.Add(file))
                Items.Add(new BatchExportItemViewModel(file, display, folderPart, _loc["batch.pending"]));
        }
    }

    internal static bool IsValidFileSuffix(string? suffix)
    {
        if (string.IsNullOrEmpty(suffix))
            return true;

        if (suffix.Contains("..", StringComparison.Ordinal) ||
            suffix.Contains('/', StringComparison.Ordinal) ||
            suffix.Contains('\\', StringComparison.Ordinal))
            return false;

        char[] invalid = Path.GetInvalidFileNameChars();
        return suffix.IndexOfAny(invalid) < 0;
    }

    [RelayCommand]
    private Task StartConversionAsync() => StartConversionForFormatAsync(BatchOutputFormat.Cbz);

    [RelayCommand]
    private Task StartConversionEpubAsync() => StartConversionForFormatAsync(BatchOutputFormat.Epub);

    [RelayCommand]
    private Task StartConversionPdfAsync() => StartConversionForFormatAsync(BatchOutputFormat.Pdf);

    private async Task StartConversionForFormatAsync(BatchOutputFormat format)
    {
        if (IsConverting || Items.Count == 0) return;

        OutputFolderError = "";
        string targetDir = (OutputFolder ?? "").Trim();
        string suffix = FileSuffix ?? "";
        if (!IsValidFileSuffix(suffix))
        {
            OutputFolderError = _loc["batch.invalidFileSuffix"];
            return;
        }

        bool folderOk = !string.IsNullOrWhiteSpace(targetDir) &&
                        await Task.Run(() => EnsureOutputFolderExists(targetDir));
        if (!folderOk)
        {
            OutputFolderError = _loc["batch.invalidOutputFolder"];
            return;
        }
        OutputFolder = targetDir;
        _targetOutputFormat = format;

        if (DeleteOriginal)
        {
            IsDeleteConfirmOpen = true;
            return;
        }
        await RunConversionAsync(format);
    }

    private static bool EnsureOutputFolderExists(string path)
    {
        try
        {
            if (Directory.Exists(path)) return true;
            Directory.CreateDirectory(path);
            return Directory.Exists(path);
        }
        catch
        {
            return false;
        }
    }

    [RelayCommand]
    private void ConfirmDeleteAndStart()
    {
        if (_disposed || IsConverting || Items.Count == 0) return;
        IsDeleteConfirmOpen = false;
        _ = RunConversionAsync(_targetOutputFormat);
    }

    [RelayCommand]
    private void CancelDeleteConfirm() => IsDeleteConfirmOpen = false;

    [RelayCommand]
    private void CancelConversion()
    {
        try { _cts?.Cancel(); } catch (ObjectDisposedException) { }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _loc.PropertyChanged -= OnLocalizationPropertyChanged;
        if (!IsConverting)
        {
            var cts = Interlocked.Exchange(ref _cts, null);
            if (cts is not null)
            {
                try { cts.Cancel(); } catch (ObjectDisposedException) { }
                cts.Dispose();
            }
        }
        else
        {
            try { _cts?.Cancel(); } catch (ObjectDisposedException) { }
        }
    }

    [RelayCommand]
    private void CloseProgressModal()
    {
        if (IsConverting) return;
        IsProgressModalOpen = false;
    }

    internal Task RunConversionForTestAsync(BatchOutputFormat format = BatchOutputFormat.Cbz)
        => RunConversionAsync(format);

    internal static bool AreSamePath(string pathA, string pathB, bool ignoreCase)
        => string.Equals(pathA, pathB, ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    internal static void CommitConvertedFile(string tempPath, string destPath, string sourcePath, bool samePath, bool deleteOriginal, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        // Replace atomically without pre-deleting sourcePath so a failed move never loses the original.
        File.Move(tempPath, destPath, overwrite: true);
        if (!samePath && deleteOriginal && File.Exists(sourcePath))
            File.Delete(sourcePath);
    }

    private async Task RunConversionAsync(BatchOutputFormat outputFormat = BatchOutputFormat.Cbz)
    {
        if (_disposed || IsConverting || Items.Count == 0) return;
        IsOpen = false;
        IsConverting = true;
        IsProgressModalOpen = true;
        SummaryStatusText = "";
        ProgressLogText = "";
        GlobalProgressPercent = 0;
        CurrentProgressPercent = 0;

        var localCts = new CancellationTokenSource();
        if (_disposed)
        {
            localCts.Dispose();
            IsConverting = false;
            return;
        }
        Interlocked.Exchange(ref _cts, localCts)?.Cancel();
        var ct = localCts.Token;

        string outputExt = outputFormat switch
        {
            BatchOutputFormat.Epub => ".epub",
            BatchOutputFormat.Pdf => ".pdf",
            _ => ".cbz"
        };

        var filters = Effects.ToSettings();
        string format = FormatIndex switch { 1 => "png", 2 => "jpg", _ => "webp" };
        string scaleMode = ScaleModeIndex switch
        {
            1 => "percent",
            2 => "maxWidth",
            3 => "maxHeight",
            _ => "original"
        };
        bool overwriteExisting = ExistingFileModeIndex == 1;
        string suffix = FileSuffix ?? "";
        string outputRoot = OutputFolder;
        bool keepStructure = KeepFolderStructure;
        bool deleteOriginal = DeleteOriginal;

        int total = Items.Count;
        int okCount = 0;
        int skipCount = 0;
        int errCount = 0;

        try
        {
            if (!IsValidFileSuffix(suffix))
            {
                OutputFolderError = _loc["batch.invalidFileSuffix"];
                SummaryStatusText = OutputFolderError;
                return;
            }

            for (int i = 0; i < total; i++)
            {
                ct.ThrowIfCancellationRequested();
                var item = Items[i];
                GlobalProgressText = $"{i + 1} / {total} · {item.DisplayName}";
                GlobalProgressPercent = (double)i / total * 100.0;
                CurrentProgressPercent = 0;
                CurrentProgressText = "0 / 0";
                item.StatusText = _loc["batch.converting"];

                string? tempPath = null;
                string? resolvedDestPath = null;
                try
                {
                    var progress = new Progress<(int Done, int Total)>(p =>
                    {
                        CurrentProgressText = $"{p.Done} / {p.Total}";
                        CurrentProgressPercent = p.Total > 0 ? p.Done * 100.0 / p.Total : 0;
                    });

                    var outcome = await Task.Run(async () =>
                    {
                        string destDir = keepStructure && !string.IsNullOrWhiteSpace(item.RelativeFolder)
                            ? Path.Combine(outputRoot, item.RelativeFolder)
                            : outputRoot;
                        Directory.CreateDirectory(destDir);

                        string baseName = Path.GetFileNameWithoutExtension(item.SourcePath);
                        string destPath = Path.Combine(destDir, baseName + suffix + outputExt);

                        string fullDestDir = Path.GetFullPath(destDir);
                        string destDirWithSep = fullDestDir.EndsWith(Path.DirectorySeparatorChar)
                            ? fullDestDir
                            : fullDestDir + Path.DirectorySeparatorChar;
                        string fullDestPath = Path.GetFullPath(destPath);
                        var pathCmp = OperatingSystem.IsWindows()
                            ? StringComparison.OrdinalIgnoreCase
                            : StringComparison.Ordinal;
                        if (!fullDestPath.StartsWith(destDirWithSep, pathCmp))
                            throw new InvalidOperationException(_loc["batch.invalidFileSuffix"]);

                        resolvedDestPath = fullDestPath;

                        bool samePath = AreSamePath(
                            Path.GetFullPath(item.SourcePath),
                            fullDestPath,
                            OperatingSystem.IsWindows());

                        if (File.Exists(fullDestPath) && !overwriteExisting)
                            return false;

                        tempPath = Path.Combine(fullDestDir, $"{baseName}.tmp_{Guid.NewGuid():N}{outputExt}");
                        using (var source = ComicSourceFactory.Open(item.SourcePath))
                        {
                            var opts = new ExportOptions
                            {
                                OutputPath = tempPath,
                                FallbackTitle = baseName,
                                Format = format,
                                Quality = Quality,
                                ScaleMode = scaleMode,
                                ScaleValue = ScaleValue,
                                Threads = Threads,
                                Filters = filters.Clone()
                            };

                            switch (outputFormat)
                            {
                                case BatchOutputFormat.Epub:
                                    await _epubExportService.ExportAsync(source, opts, progress, ct).ConfigureAwait(false);
                                    break;
                                case BatchOutputFormat.Pdf:
                                    await _pdfExportService.ExportAsync(source, opts, progress, ct).ConfigureAwait(false);
                                    break;
                                default:
                                    await _exportService.ExportAsync(source, opts, progress, ct).ConfigureAwait(false);
                                    break;
                            }
                        }

                        CommitConvertedFile(tempPath, fullDestPath, item.SourcePath, samePath, deleteOriginal, ct);
                        return true;
                    }, ct);

                    string logPath = resolvedDestPath ?? item.SourcePath;
                    if (!outcome)
                    {
                        item.StatusText = _loc["batch.skipped"];
                        skipCount++;
                        AppendProgressLog($"[{_loc["batch.skipped"]}] {logPath}");
                        continue;
                    }

                    item.StatusText = _loc["batch.done"];
                    okCount++;
                    AppendProgressLog($"[{_loc["batch.done"]}] {logPath}");
                }
                catch (OperationCanceledException)
                {
                    if (tempPath is not null)
                        await Task.Run(() => TryDeleteQuiet(tempPath));
                    item.StatusText = _loc["export.cancelled"];
                    AppendProgressLog($"[{_loc["export.cancelled"]}] {resolvedDestPath ?? item.SourcePath}");
                    throw;
                }
                catch (Exception ex)
                {
                    if (tempPath is not null)
                        await Task.Run(() => TryDeleteQuiet(tempPath));
                    _logService?.Error("BatchExport", $"Error converting '{item.SourcePath}'", ex);
                    item.StatusText = $"{_loc["batch.error"]}: {ex.Message}";
                    errCount++;
                    AppendProgressLog($"[{_loc["batch.error"]}] {resolvedDestPath ?? item.SourcePath}: {ex.Message}");
                }
            }

            GlobalProgressPercent = 100;
            SummaryStatusText = _loc.Translate("batch.summaryDone",
                ("ok", okCount), ("skip", skipCount), ("err", errCount));
            if (errCount == 0 && okCount > 0)
                Items.Clear();
        }
        catch (OperationCanceledException)
        {
            SummaryStatusText = _loc["export.cancelled"];
        }
        catch (Exception ex)
        {
            _logService?.Error("BatchExport", "Unexpected batch export failure", ex);
            SummaryStatusText = $"{_loc["batch.error"]}: {ex.Message}";
            AppendProgressLog($"[{_loc["batch.error"]}] {ex.Message}");
        }
        finally
        {
            Interlocked.CompareExchange(ref _cts, null, localCts);
            localCts.Dispose();
            IsConverting = false;
        }
    }

    private void AppendProgressLog(string line)
    {
        ProgressLogText = string.IsNullOrEmpty(ProgressLogText)
            ? line
            : ProgressLogText + Environment.NewLine + line;
    }

    private static void TryDeleteQuiet(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    partial void OnFormatIndexChanged(int value) => Quality = value == 1 ? 80 : (value == 2 ? 85 : 78);

    partial void OnScaleModeIndexChanged(int value)
    {
        OnPropertyChanged(nameof(ShowScaleValue));
        OnPropertyChanged(nameof(ScaleLabel));
        OnPropertyChanged(nameof(ScaleUnit));
        OnPropertyChanged(nameof(ScaleMin));
        OnPropertyChanged(nameof(ScaleMax));
        OnPropertyChanged(nameof(ScaleStep));
        ScaleValue = value switch
        {
            1 => 75,
            2 => 1600,
            3 => 2160,
            _ => ScaleValue
        };
    }

    private void UpdateFiltersSummary()
    {
        FiltersSummary = ExportDialogViewModel.BuildFiltersSummary(Effects.ToSettings(), _loc);
    }
}
