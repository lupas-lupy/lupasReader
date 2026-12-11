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
    [ObservableProperty] private bool _isCompleted;
    [ObservableProperty] private bool _hasError;

    public BatchExportItemViewModel(string sourcePath, string displayName, string relativeFolder, string initialStatus)
    {
        SourcePath = sourcePath;
        DisplayName = displayName;
        RelativeFolder = relativeFolder;
        StatusText = initialStatus;
    }
}

public sealed partial class BatchExportViewModel : ViewModelBase
{
    private readonly CbzExportService _exportService;
    private readonly AppSettings _settings;
    private readonly LocalizationService _loc;
    private readonly EffectPresetRepository _presetRepo;

    private CancellationTokenSource? _cts;
    private List<string> _pendingFolders = [];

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
    public int ScaleMax => ScaleModeIndex == 1 ? 100 : 4000;
    public int ScaleStep => ScaleModeIndex == 1 ? 5 : 100;

    public Func<Task<IReadOnlyList<string>>>? RequestPickFilesAsync { get; set; }
    public Func<Task<string?>>? RequestPickFolderAsync { get; set; }
    public Func<string, Task<string?>>? RequestPickOutputFolderAsync { get; set; }

    public BatchExportViewModel(
        CbzExportService exportService,
        AppSettings settings,
        LocalizationService loc,
        EffectPresetRepository presetRepo)
    {
        _exportService = exportService;
        _settings = settings;
        _loc = loc;
        _presetRepo = presetRepo;

        Effects = new ComicEffectsViewModel(presetRepo, settings, loc, showReaderBg: false);
        Effects.SettingsChanged += (_, _) => UpdateFiltersSummary();
        Effects.CloseRequested += () => IsEffectsOpen = false;

        Items.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasItems));
        _loc.PropertyChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(ScaleLabel));
            UpdateFiltersSummary();
        };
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
            ProcessDroppedPaths([folder]);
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
    {
        if (IsConverting || paths.Count == 0) return;

        var files = new List<string>();
        var folders = new List<string>();

        foreach (var p in paths)
        {
            if (Directory.Exists(p))
                folders.Add(p);
            else if (File.Exists(p) && ComicSourceHelpers.IsSupportedComicFile(p))
                files.Add(p);
        }

        if (files.Count > 0)
            AddFiles(files);

        if (folders.Count > 0)
        {
            bool hasSubdirs = folders.Any(f =>
            {
                try { return Directory.GetDirectories(f).Length > 0; }
                catch { return false; }
            });

            if (hasSubdirs)
            {
                _pendingFolders = folders;
                IsRecursivePromptOpen = true;
            }
            else
            {
                AddFolders(folders, recursive: false);
            }
        }
    }

    [RelayCommand]
    private void ConfirmRecursiveFolders(string includeSubdirs)
    {
        bool recursive = string.Equals(includeSubdirs, "true", StringComparison.OrdinalIgnoreCase);
        IsRecursivePromptOpen = false;
        var folders = _pendingFolders;
        _pendingFolders = [];
        if (folders.Count > 0)
            AddFolders(folders, recursive);
    }

    [RelayCommand]
    private void CancelRecursiveFolders()
    {
        IsRecursivePromptOpen = false;
        _pendingFolders = [];
    }

    public void AddFiles(IEnumerable<string> filePaths)
    {
        var existing = new HashSet<string>(Items.Select(i => i.SourcePath), StringComparer.OrdinalIgnoreCase);
        foreach (var path in filePaths)
        {
            if (!File.Exists(path) || !ComicSourceHelpers.IsSupportedComicFile(path)) continue;
            if (existing.Add(path))
                Items.Add(new BatchExportItemViewModel(path, Path.GetFileName(path), "", _loc["batch.pending"]));
        }
    }

    public void AddFolders(IEnumerable<string> folderPaths, bool recursive)
    {
        var existing = new HashSet<string>(Items.Select(i => i.SourcePath), StringComparer.OrdinalIgnoreCase);
        foreach (var rootDir in folderPaths)
        {
            if (!Directory.Exists(rootDir)) continue;
            string trimmedRoot = rootDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string rootName = Path.GetFileName(trimmedRoot);
            if (string.IsNullOrEmpty(rootName)) rootName = trimmedRoot;

            var searchOpt = recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly;
            IEnumerable<string> files;
            try
            {
                files = Directory.EnumerateFiles(trimmedRoot, "*.*", searchOpt)
                    .Where(ComicSourceHelpers.IsSupportedComicFile)
                    .OrderBy(p => p, NaturalSortComparer.Instance);
            }
            catch
            {
                continue;
            }

            foreach (var file in files)
            {
                if (!existing.Add(file)) continue;
                string relDir = Path.GetRelativePath(trimmedRoot, Path.GetDirectoryName(file) ?? trimmedRoot);
                string folderPart = relDir == "." ? rootName : Path.Combine(rootName, relDir);
                string display = Path.Combine(folderPart, Path.GetFileName(file));
                Items.Add(new BatchExportItemViewModel(file, display, folderPart, _loc["batch.pending"]));
            }
        }
    }

    [RelayCommand]
    private void StartConversion()
    {
        if (IsConverting || Items.Count == 0) return;

        OutputFolderError = "";
        string targetDir = (OutputFolder ?? "").Trim();
        if (string.IsNullOrWhiteSpace(targetDir) || !EnsureOutputFolderExists(targetDir))
        {
            OutputFolderError = _loc["batch.invalidOutputFolder"];
            return;
        }
        OutputFolder = targetDir;

        if (DeleteOriginal)
        {
            IsDeleteConfirmOpen = true;
            return;
        }
        _ = RunConversionAsync();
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
        IsDeleteConfirmOpen = false;
        _ = RunConversionAsync();
    }

    [RelayCommand]
    private void CancelDeleteConfirm() => IsDeleteConfirmOpen = false;

    [RelayCommand]
    private void CancelConversion() => _cts?.Cancel();

    [RelayCommand]
    private void CloseProgressModal()
    {
        if (IsConverting) return;
        IsProgressModalOpen = false;
    }

    private async Task RunConversionAsync()
    {
        IsOpen = false;
        IsConverting = true;
        IsProgressModalOpen = true;
        SummaryStatusText = "";
        ProgressLogText = "";
        GlobalProgressPercent = 0;
        CurrentProgressPercent = 0;

        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;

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

        int total = Items.Count;
        int okCount = 0;
        int skipCount = 0;
        int errCount = 0;

        try
        {
            for (int i = 0; i < total; i++)
            {
                ct.ThrowIfCancellationRequested();
                var item = Items[i];
                GlobalProgressText = $"{i + 1} / {total} · {item.DisplayName}";
                GlobalProgressPercent = (double)i / total * 100.0;
                CurrentProgressPercent = 0;
                CurrentProgressText = "0 / 0";
                item.StatusText = _loc["batch.converting"];
                item.HasError = false;
                item.IsCompleted = false;

                string destDir = KeepFolderStructure && !string.IsNullOrWhiteSpace(item.RelativeFolder)
                    ? Path.Combine(OutputFolder, item.RelativeFolder)
                    : OutputFolder;
                Directory.CreateDirectory(destDir);

                string baseName = Path.GetFileNameWithoutExtension(item.SourcePath);
                string destPath = Path.Combine(destDir, baseName + suffix + ".cbz");
                bool samePath = string.Equals(
                    Path.GetFullPath(item.SourcePath),
                    Path.GetFullPath(destPath),
                    StringComparison.OrdinalIgnoreCase);

                if (!samePath && File.Exists(destPath) && !overwriteExisting)
                {
                    item.StatusText = _loc["batch.skipped"];
                    item.IsCompleted = true;
                    skipCount++;
                    AppendProgressLog($"[{_loc["batch.skipped"]}] {item.DisplayName}");
                    continue;
                }

                string tempPath = Path.Combine(destDir, $"{baseName}.tmp_{Guid.NewGuid():N}.cbz");
                try
                {
                    using (var source = ComicSourceFactory.Open(item.SourcePath))
                    {
                        var opts = new ExportOptions
                        {
                            OutputPath = tempPath,
                            Format = format,
                            Quality = Quality,
                            ScaleMode = scaleMode,
                            ScaleValue = ScaleValue,
                            Threads = Threads,
                            Filters = filters.Clone()
                        };

                        var progress = new Progress<(int Done, int Total)>(p =>
                        {
                            CurrentProgressText = $"{p.Done} / {p.Total}";
                            CurrentProgressPercent = p.Total > 0 ? p.Done * 100.0 / p.Total : 0;
                        });

                        await _exportService.ExportAsync(source, opts, progress, ct);
                    }

                    if (samePath)
                    {
                        File.Delete(item.SourcePath);
                        File.Move(tempPath, destPath, overwrite: true);
                    }
                    else
                    {
                        File.Move(tempPath, destPath, overwrite: true);
                        if (DeleteOriginal && File.Exists(item.SourcePath))
                            File.Delete(item.SourcePath);
                    }

                    item.StatusText = _loc["batch.done"];
                    item.IsCompleted = true;
                    okCount++;
                    AppendProgressLog($"[{_loc["batch.done"]}] {item.DisplayName}");
                }
                catch (OperationCanceledException)
                {
                    TryDeleteQuiet(tempPath);
                    item.StatusText = _loc["export.cancelled"];
                    AppendProgressLog($"[{_loc["export.cancelled"]}] {item.DisplayName}");
                    throw;
                }
                catch (Exception ex)
                {
                    TryDeleteQuiet(tempPath);
                    item.StatusText = $"{_loc["batch.error"]}: {ex.Message}";
                    item.HasError = true;
                    errCount++;
                    AppendProgressLog($"[{_loc["batch.error"]}] {item.DisplayName}: {ex.Message}");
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
        finally
        {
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
            3 => 2000,
            _ => ScaleValue
        };
    }

    private void UpdateFiltersSummary()
    {
        FiltersSummary = ExportDialogViewModel.BuildFiltersSummary(Effects.ToSettings(), _loc);
    }
}
