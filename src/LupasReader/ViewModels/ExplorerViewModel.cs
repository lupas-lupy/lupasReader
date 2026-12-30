using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LupasReader.Data;
using LupasReader.Models;
using LupasReader.Services;
using LupasReader.Services.Epub;
using LupasReader.Services.Sources;

namespace LupasReader.ViewModels;

public sealed class ExplorerBreadcrumbItem
{
    public string Label { get; }
    public string FullPath { get; }

    public ExplorerBreadcrumbItem(string label, string fullPath)
    {
        Label = label;
        FullPath = fullPath;
    }
}

public sealed class ExplorerQuickAccessItem
{
    public string Label { get; }
    public string Icon { get; }
    public string FolderPath { get; }

    public ExplorerQuickAccessItem(string label, string icon, string folderPath)
    {
        Label = label;
        Icon = icon;
        FolderPath = folderPath;
    }
}

public sealed partial class ExplorerFolderItemViewModel : ObservableObject
{
    public string FullPath { get; }
    [ObservableProperty] private string _name;
    public DateTime ModifiedUtc { get; }
    public string ModifiedText { get; }
    public bool IsParentEntry { get; }
    [ObservableProperty] private bool _isBookmarked;
    [ObservableProperty] private bool _isSelected;
    public ObservableCollection<Bitmap> PreviewCovers { get; } = [];
    public bool HasPreviewCovers => PreviewCovers.Count > 0;
    internal bool PreviewQueuedOrLoaded;
    internal bool PreviewLoadedOrAttempted;
    private int _previewEnqueued;

    internal bool TryMarkPreviewEnqueued() => Interlocked.CompareExchange(ref _previewEnqueued, 1, 0) == 0;
    internal void ResetPreviewEnqueued() => Volatile.Write(ref _previewEnqueued, 0);

    public ExplorerFolderItemViewModel(string fullPath, string name, DateTime modifiedUtc, bool isBookmarked, bool isParentEntry = false)
    {
        FullPath = fullPath;
        _name = name;
        ModifiedUtc = modifiedUtc;
        IsParentEntry = isParentEntry;
        ModifiedText = isParentEntry ? "" : modifiedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
        _isBookmarked = isBookmarked;
        PreviewCovers.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasPreviewCovers));
    }
}

public sealed partial class ExplorerFileItemViewModel : ObservableObject
{
    public string FilePath { get; }
    public string FolderPath { get; }
    public string Name { get; }
    public long FileSize { get; }
    public string FileSizeText { get; }
    public DateTime ModifiedUtc { get; }
    public long ModifiedTicks => ModifiedUtc.Ticks;
    public string ModifiedText { get; }
    public ExplorerFileKind Kind { get; }
    public string DefaultIconGlyph => Kind switch
    {
        ExplorerFileKind.Pdf => "📄",
        ExplorerFileKind.Ebook => "📖",
        _ => "📚"
    };
    public string KindLabel => Kind switch
    {
        ExplorerFileKind.Pdf => "PDF",
        ExplorerFileKind.Ebook => Path.GetExtension(Name).TrimStart('.').ToUpperInvariant(),
        _ => Path.GetExtension(Name).TrimStart('.').ToUpperInvariant()
    };

    private Bitmap? _coverImage;
    /// <summary>Portada con liberación diferida: al reemplazar, el bitmap anterior
    /// se disposea a prioridad Background (tras el render) para evitar fugas en
    /// directorios con miles de archivos.</summary>
    public Bitmap? CoverImage
    {
        get => _coverImage;
        set
        {
            if (ReferenceEquals(_coverImage, value)) return;
            var old = _coverImage;
            _coverImage = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasCover));
            OnPropertyChanged(nameof(CoverStretch));
            if (old is not null)
                Dispatcher.UIThread.Post(() => old.Dispose(), DispatcherPriority.Background);
        }
    }

    [ObservableProperty] private bool _isSelected;
    [ObservableProperty] private bool _isInLibrary;
    [ObservableProperty] private int _readingProgressPercent;

    public bool HasCover => CoverImage is not null;
    public bool HasReadingProgress => ReadingProgressPercent > 0;
    public double ProgressFraction => ReadingProgressPercent / 100.0;
    public Stretch CoverStretch => CoverImage is not null && CoverImage.PixelSize.Width > CoverImage.PixelSize.Height
        ? Stretch.Uniform
        : Stretch.UniformToFill;

    internal bool CoverQueuedOrLoaded;
    internal bool CoverLoadedOrAttempted;
    private int _priorityEnqueued;

    internal bool TryMarkPriorityEnqueued() => Interlocked.CompareExchange(ref _priorityEnqueued, 1, 0) == 0;
    internal void ResetPriorityEnqueued() => Volatile.Write(ref _priorityEnqueued, 0);

    public ExplorerFileItemViewModel(
        string filePath,
        string folderPath,
        string name,
        long fileSize,
        DateTime modifiedUtc,
        ExplorerFileKind kind,
        bool isInLibrary,
        int readingProgressPercent)
    {
        FilePath = filePath;
        FolderPath = folderPath;
        Name = name;
        FileSize = fileSize;
        FileSizeText = FormatBytes(fileSize);
        ModifiedUtc = modifiedUtc;
        ModifiedText = modifiedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
        Kind = kind;
        _isInLibrary = isInLibrary;
        _readingProgressPercent = readingProgressPercent;
    }

    partial void OnReadingProgressPercentChanged(int value)
    {
        OnPropertyChanged(nameof(HasReadingProgress));
        OnPropertyChanged(nameof(ProgressFraction));
    }

    public static string FormatBytes(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        double kb = bytes / 1024.0;
        if (kb < 1024) return $"{kb:0.#} KB";
        double mb = kb / 1024.0;
        if (mb < 1024) return $"{mb:0.##} MB";
        return $"{mb / 1024.0:0.##} GB";
    }
}

public sealed partial class ExplorerBookmarkItemViewModel : ObservableObject
{
    public long Id { get; }
    public string FolderPath { get; }
    public string FolderName { get; }
    [ObservableProperty] private string _comment;
    public bool HasComment => !string.IsNullOrWhiteSpace(Comment);

    public ExplorerBookmarkItemViewModel(ExplorerBookmark bm)
    {
        Id = bm.Id;
        FolderPath = bm.FolderPath;
        string name = Path.GetFileName(bm.FolderPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        FolderName = string.IsNullOrWhiteSpace(name) ? bm.FolderPath : name;
        _comment = bm.Comment;
    }

    partial void OnCommentChanged(string value) => OnPropertyChanged(nameof(HasComment));
}

public sealed partial class ExplorerViewModel : ViewModelBase, IDisposable
{
    private readonly ExplorerRepository _explorerRepo;
    private readonly LibraryRepository _libraryRepo;
    private readonly SettingsRepository _settingsRepo;
    private readonly ExplorerCoverService _coverService;
    private readonly ImageProcessingService _imageSvc;
    private readonly AppSettings _settings;
    private readonly LocalizationService _loc;
    private readonly LogService? _log;
    private readonly PropertyChangedEventHandler _onLocChanged;

    private readonly object _libraryCacheLock = new();
    private IReadOnlyList<LibraryEntry>? _cachedLibraryEntries;
    private Dictionary<string, LibraryEntry>? _cachedLibraryMap;

    private readonly Stack<string> _backStack = new();
    private readonly Stack<string> _forwardStack = new();
    private readonly Dictionary<string, string> _driveLastPaths = new(StringComparer.OrdinalIgnoreCase);

    private List<ExplorerFileItemViewModel> _allFilesInDir = [];
    private CancellationTokenSource? _coverCts;
    private CancellationTokenSource? _incrementalCoverCts;
    private readonly SemaphoreSlim _incrementalCoverSemaphore = new(Math.Clamp(Environment.ProcessorCount / 2, 2, 4));
    private CancellationTokenSource? _folderPreviewCts;
    private int _drivesRefreshGen;
    private int _quickAccessRefreshGen;
    private volatile bool _disposed;
    // Generaciones de carga: descartan resultados de cargas de directorio
    // obsoletas (navegaciones o recargas del watcher más recientes).
    private int _folderLoadGen;
    private int _fileLoadGen;
    public const int FolderPreviewDecodeWidth = 260;

    private readonly ConcurrentQueue<ExplorerFileItemViewModel> _priorityQueue = new();
    private readonly ConcurrentQueue<ExplorerFolderItemViewModel> _folderPriorityQueue = new();
    private sealed record FsWatchChange(WatcherChangeTypes ChangeType, string FullPath, string? OldFullPath);
    private const int MaxIncrementalWatcherEvents = 50;

    private FileSystemWatcher? _watcher;
    private DispatcherTimer? _watcherDebounce;
    private readonly ConcurrentQueue<FsWatchChange> _pendingFsChanges = new();
    private readonly ConcurrentDictionary<string, byte> _pendingChangedPaths = new(StringComparer.OrdinalIgnoreCase);
    private volatile bool _watcherNeedsFullReload;
    private DispatcherTimer? _searchDebounce;
    internal int SearchDebounceMs { get; set; } = 180;
    internal bool AutoLoadIncrementalCovers { get; set; } = true;
    private bool _suppressDriveChange;
    private int _anchorIndex = -1;
    public int FocusedFileIndex { get; private set; } = -1;
    public int FocusedFolderIndex { get; private set; } = -1;
    public int FocusedDisplayIndex { get; private set; } = -1;

    public LocalizationService Loc => _loc;

    public ObservableCollection<string> Drives { get; } = [];
    public ObservableCollection<ExplorerBreadcrumbItem> Breadcrumbs { get; } = [];
    public ObservableCollection<ExplorerQuickAccessItem> QuickAccess { get; } = [];
    public ObservableCollection<ExplorerFolderItemViewModel> Folders { get; } = [];
    public ObservableCollection<ExplorerFolderItemViewModel> FilteredFolders { get; } = [];
    public ObservableCollection<ExplorerFileItemViewModel> Files { get; } = [];
    [ObservableProperty] private ObservableCollection<object> _displayItems = [];
    public ObservableCollection<ExplorerBookmarkItemViewModel> Bookmarks { get; } = [];

    [ObservableProperty] private string _currentPath = "";
    [ObservableProperty] private string _editablePathText = "";
    [ObservableProperty] private bool _isEditingPath;
    [ObservableProperty] private string? _selectedDrive;
    [ObservableProperty] private int _filterIndex;
    [ObservableProperty] private int _sortIndex;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSearchQuery))]
    private string _searchQuery = "";
    public bool HasSearchQuery => !string.IsNullOrWhiteSpace(SearchQuery);
    public static readonly double[] DetailScaleSteps = [0.75, 1.0, 1.5, 2.0, 2.5, 3.0, 3.5, 4.0];

    [ObservableProperty] private int _cardScaleIndex;
    [ObservableProperty] private int _detailScaleIndex = 1;
    [ObservableProperty] private bool _isSidebarOpen = true;
    [ObservableProperty] private double _sidebarWidth = 280;
    [ObservableProperty] private double _bookmarksHeight = 260;
    [ObservableProperty] private bool _isBookmarksPanelOpen = true;
    [ObservableProperty] private bool _showFileSize = true;
    [ObservableProperty] private bool _showFoldersInGrid = true;
    [ObservableProperty] private bool _isDetailView;
    [ObservableProperty] private bool _sortDescending;
    [ObservableProperty] private double _detailColImageWidth = 64;
    [ObservableProperty] private double _detailColNameWidth = 420;
    [ObservableProperty] private double _detailColSizeWidth = 110;
    [ObservableProperty] private double _detailColDateWidth = 160;
    [ObservableProperty] private bool _isBatchExportBusy;
    [ObservableProperty] private bool _isCurrentFolderBookmarked;
    [ObservableProperty] private string _statusText = "";
    [ObservableProperty] private string _coverProgressText = "";
    [ObservableProperty] private bool _hasFolders;
    [ObservableProperty] private bool _hasFilteredFolders;
    [ObservableProperty] private bool _hasDisplayItems;
    [ObservableProperty] private int _selectedFilesCount;

    // Diálogo de añadir/editar marcador
    [ObservableProperty] private bool _isBookmarkDialogOpen;
    [ObservableProperty] private string _bookmarkDialogTitle = "";
    [ObservableProperty] private string _bookmarkCommentInput = "";
    private long? _editingBookmarkId;
    private string? _bookmarkTargetPath;

    // Diálogo de marcador inaccesible
    [ObservableProperty] private bool _isMissingBookmarkDialogOpen;
    [ObservableProperty] private string _missingBookmarkPromptText = "";
    private ExplorerBookmarkItemViewModel? _pendingMissingBookmark;

    // Diálogo de propiedades
    [ObservableProperty] private bool _isPropertiesDialogOpen;
    [ObservableProperty] private string _propertiesTitle = "";
    [ObservableProperty] private string _propertiesBody = "";

    // Diálogo de nueva colección desde carpeta o archivos
    [ObservableProperty] private bool _isNewCollectionDialogOpen;
    [ObservableProperty] private string _newCollectionNameInput = "";
    private ExplorerFolderItemViewModel? _pendingCollectionFolder;
    private List<ExplorerFileItemViewModel>? _pendingCollectionFiles;

    // Diálogo de colección duplicada al añadir una carpeta o archivos
    [ObservableProperty] private bool _isCollectionExistsDialogOpen;
    [ObservableProperty] private string _collectionExistsPromptText = "";
    private ExplorerFolderItemViewModel? _pendingExistingCollectionFolder;
    private List<ExplorerFileItemViewModel>? _pendingExistingCollectionFiles;
    private long? _pendingExistingCollectionId;

    private string _typeAheadBuffer = "";
    private DateTime _lastTypeAheadUtc = DateTime.MinValue;
    private static readonly TimeSpan TypeAheadTimeout = TimeSpan.FromMilliseconds(900);

    public double CardScale => LibraryViewModel.ScaleSteps[Math.Clamp(CardScaleIndex, 0, LibraryViewModel.ScaleSteps.Length - 1)];
    public double CardWidth => Math.Round(178.0 * CardScale);
    public double CoverHeight => Math.Round(238.0 * CardScale);
    public double CardTitleFontSize => Math.Round(13.0 * Math.Clamp(CardScale, 0.9, 1.25), 1);
    public double DetailScale => DetailScaleSteps[Math.Clamp(DetailScaleIndex, 0, DetailScaleSteps.Length - 1)];
    public double DetailRowHeight => Math.Round(48.0 * DetailScale);
    public double DetailThumbSize => Math.Round(36.0 * DetailScale);
    public double DetailFolderIconFontSize => Math.Round(22.0 * DetailScale);
    public bool ShowDetailFolderCovers => DetailScaleIndex >= 4;
    public double EffectiveDetailColImageWidth => Math.Max(DetailColImageWidth, DetailThumbSize + 16);

    public string SortNameIndicator => SortIndex == 0 ? (SortDescending ? " ▼" : " ▲") : "";
    public string SortDateIndicator => SortIndex == 1 ? (SortDescending ? " ▼" : " ▲") : "";
    public string SortSizeIndicator => SortIndex == 2 ? (SortDescending ? " ▼" : " ▲") : "";

    public bool CanGoBack => _backStack.Count > 0;
    public bool CanGoForward => _forwardStack.Count > 0;
    public bool CanGoUp => !string.IsNullOrEmpty(GetParentPath(CurrentPath));
    public bool CanGoRoot => !string.IsNullOrEmpty(CurrentPath) &&
                             !string.Equals(CurrentPath, Path.GetPathRoot(CurrentPath), StringComparison.OrdinalIgnoreCase);

    public event Action<string>? FileOpenRequested;
    public event Action? DisplayItemsRebuilt;
    public event Action<IReadOnlyList<string>>? SendToBatchExportRequested;
    public event Action<IReadOnlyList<string>>? SendFoldersToBatchExportRequested;
    public event Action? LibraryChanged;
    public event Action? BookmarksChanged;
    public event Action<string>? AlertRequested;
    public event Action<string>? CopyTextRequested;
    public event Action? SettingsRequested;
    public event Action? BatchExportRequested;

    public ExplorerViewModel(
        ExplorerRepository explorerRepo,
        LibraryRepository libraryRepo,
        SettingsRepository settingsRepo,
        ExplorerCoverService coverService,
        ImageProcessingService imageSvc,
        AppSettings settings,
        LocalizationService loc,
        LogService? log = null)
    {
        _explorerRepo = explorerRepo;
        _libraryRepo = libraryRepo;
        _settingsRepo = settingsRepo;
        _coverService = coverService;
        _imageSvc = imageSvc;
        _settings = settings;
        _loc = loc;
        _log = log;

        _filterIndex = Math.Clamp(_settings.ExplorerFilterIndex, 0, 4);
        _sortIndex = Math.Clamp(_settings.ExplorerSortIndex, 0, 2);
        _cardScaleIndex = Math.Clamp(_settings.ExplorerCardScaleIndex, 0, LibraryViewModel.ScaleSteps.Length - 1);
        _detailScaleIndex = Math.Clamp(_settings.ExplorerDetailScaleIndex, 0, DetailScaleSteps.Length - 1);
        _isSidebarOpen = _settings.ExplorerSidebarOpen;
        _isBookmarksPanelOpen = _settings.ExplorerBookmarksOpen;
        _sidebarWidth = Math.Max(260, _settings.ExplorerSidebarWidth);
        _bookmarksHeight = Math.Max(110, _settings.ExplorerBookmarksHeight);
        _showFileSize = _settings.ExplorerShowFileSize;
        _showFoldersInGrid = _settings.ExplorerShowFoldersInGrid;
        _isDetailView = _settings.ExplorerIsDetailView;
        _sortDescending = _settings.ExplorerSortDescending;
        _detailColImageWidth = Math.Clamp(_settings.ExplorerDetailColImageWidth, 40, 220);
        _detailColNameWidth = Math.Clamp(_settings.ExplorerDetailColNameWidth, 140, 1200);
        _detailColSizeWidth = Math.Clamp(_settings.ExplorerDetailColSizeWidth, 70, 400);
        _detailColDateWidth = Math.Clamp(_settings.ExplorerDetailColDateWidth, 100, 400);

        LoadDriveLastPaths();
        RefreshDrives();
        RefreshBookmarks();
        _ = RefreshQuickAccessAsync();

        _onLocChanged = (_, _) =>
        {
            foreach (var f in Folders)
            {
                if (f.IsParentEntry)
                    f.Name = _loc["explorer.parentFolderEntry"];
            }
            _ = RefreshQuickAccessAsync();
            UpdateStatusText();
        };
        _loc.PropertyChanged += _onLocChanged;

        string initial = ResolveInitialDirectory();
        NavigateTo(initial, recordHistory: false);
    }

    public ExplorerViewModel CreateNewInstance()
        => new(_explorerRepo, _libraryRepo, _settingsRepo, _coverService, _imageSvc, _settings, _loc, _log);

    public void InvalidateLibraryCache()
    {
        lock (_libraryCacheLock)
        {
            _cachedLibraryEntries = null;
            _cachedLibraryMap = null;
        }

        // PERF-09: precalienta el snapshot en background para que el flush del
        // watcher (ProcessPendingFsChanges) no pague el GetAll en el hilo de la UI.
        if (!_disposed)
        {
            _ = Task.Run(() =>
            {
                try { GetLibrarySnapshot(); }
                catch (Exception ex) { _log?.Warn("Explorer", "No se pudo precalentar el snapshot de biblioteca", ex); }
            });
        }
    }

    /// <summary>Caché de biblioteca ya cargada (PERF-09; verificación en tests).</summary>
    internal bool IsLibraryCacheWarm
    {
        get
        {
            lock (_libraryCacheLock)
                return _cachedLibraryEntries is not null && _cachedLibraryMap is not null;
        }
    }

    private (IReadOnlyList<LibraryEntry> Entries, Dictionary<string, LibraryEntry> Map) GetLibrarySnapshot()
    {
        lock (_libraryCacheLock)
        {
            if (_cachedLibraryEntries is not null && _cachedLibraryMap is not null)
                return (_cachedLibraryEntries, _cachedLibraryMap);

            var entries = _libraryRepo.GetAll();
            var map = entries.ToDictionary(e => e.FilePath, e => e, StringComparer.OrdinalIgnoreCase);
            _cachedLibraryEntries = entries;
            _cachedLibraryMap = map;
            return (entries, map);
        }
    }

    public void RefreshLibraryBadges()
    {
        InvalidateLibraryCache();
        var (_, libMap) = GetLibrarySnapshot();
        ApplyLibraryBadges(libMap);
        RefreshQuickAccess();
    }

    /// <summary>
    /// PERF-08: variante off-UI — la lectura SQLite del snapshot y los
    /// Directory.Exists del acceso rápido corren en background; badges y
    /// QuickAccess se aplican de vuelta en el hilo de la UI.
    /// </summary>
    public async Task RefreshLibraryBadgesAsync()
    {
        InvalidateLibraryCache();
        var (_, libMap) = await Task.Run(() => GetLibrarySnapshot());
        ApplyLibraryBadges(libMap);
        await RefreshQuickAccessAsync();
    }

    internal static int ComputeReadingProgressPercent(LibraryEntry? entry)
    {
        if (entry is null) return 0;
        if (entry.ReadingState == LibraryReadingState.Read) return 100;
        if (entry.ReadingState == LibraryReadingState.Unread) return 0;
        if (entry.TotalPages <= 0) return 0;
        return Math.Clamp((int)Math.Round(entry.CurrentPage * 100.0 / entry.TotalPages), 0, 100);
    }

    private void ApplyLibraryBadges(IReadOnlyDictionary<string, LibraryEntry> libMap)
    {
        foreach (var file in _allFilesInDir)
        {
            if (libMap.TryGetValue(file.FilePath, out var entry))
            {
                file.IsInLibrary = true;
                file.ReadingProgressPercent = ComputeReadingProgressPercent(entry);
            }
            else
            {
                file.IsInLibrary = false;
                file.ReadingProgressPercent = 0;
            }
        }
    }

    public void RefreshDrives()
    {
        var list = EnumerateReadyDrives();
        ApplyDrivesList(list);
    }

    public Task RefreshDrivesAsync()
    {
        int gen = Interlocked.Increment(ref _drivesRefreshGen);
        return Task.Run(() =>
        {
            if (_disposed) return;
            var list = EnumerateReadyDrives();
            Dispatcher.UIThread.Post(() =>
            {
                if (_disposed || gen != Volatile.Read(ref _drivesRefreshGen)) return;
                ApplyDrivesList(list);
            });
        });
    }

    private List<string> EnumerateReadyDrives()
    {
        var list = new List<string>();
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (d.IsReady)
                    list.Add(d.Name);
            }
            catch (Exception ex)
            {
                _log?.Warn("Explorer", $"No se pudo consultar la unidad '{d.Name}'", ex);
            }
        }
        return list;
    }

    private void ApplyDrivesList(List<string> list)
    {
        _suppressDriveChange = true;
        try
        {
            Drives.Clear();
            foreach (var name in list)
                Drives.Add(name);

            if (!string.IsNullOrEmpty(CurrentPath))
            {
                string? root = Path.GetPathRoot(CurrentPath);
                if (!string.IsNullOrEmpty(root) && !Drives.Any(x => string.Equals(x, root, StringComparison.OrdinalIgnoreCase)))
                    Drives.Add(root);
                SelectedDrive = Drives.FirstOrDefault(x => string.Equals(x, root, StringComparison.OrdinalIgnoreCase));
            }
        }
        finally
        {
            _suppressDriveChange = false;
        }

        // LIB-08: Drives.Clear() limpia la selección visual del ComboBox aunque SelectedDrive
        // conserve el mismo valor; re-notificar para restaurar la unidad visible.
        OnPropertyChanged(nameof(SelectedDrive));
    }

    public void RefreshQuickAccess()
    {
        var items = ComputeQuickAccessItems();
        ApplyQuickAccessItems(items);
    }

    public Task RefreshQuickAccessAsync()
    {
        int gen = Interlocked.Increment(ref _quickAccessRefreshGen);
        string desktopLabel = _loc["explorer.desktop"];
        string documentsLabel = _loc["explorer.documents"];
        string downloadsLabel = _loc["explorer.downloads"];
        return Task.Run(() =>
        {
            if (_disposed) return;
            var items = ComputeQuickAccessItems(desktopLabel, documentsLabel, downloadsLabel);
            Dispatcher.UIThread.Post(() =>
            {
                if (_disposed || gen != Volatile.Read(ref _quickAccessRefreshGen)) return;
                ApplyQuickAccessItems(items);
            });
        });
    }

    private List<ExplorerQuickAccessItem> ComputeQuickAccessItems(
        string? desktopLabel = null,
        string? documentsLabel = null,
        string? downloadsLabel = null)
    {
        var items = new List<ExplorerQuickAccessItem>();
        void TryAdd(string label, string icon, string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            try
            {
                if (!Directory.Exists(path)) return;
            }
            catch (Exception ex)
            {
                _log?.Warn("Explorer", $"No se pudo comprobar acceso rápido '{path}'", ex);
                return;
            }
            if (items.Any(q => string.Equals(q.FolderPath, path, StringComparison.OrdinalIgnoreCase))) return;
            items.Add(new ExplorerQuickAccessItem(label, icon, path));
        }

        TryAdd(desktopLabel ?? _loc["explorer.desktop"], "🖥", Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
        TryAdd(documentsLabel ?? _loc["explorer.documents"], "📄", Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
        string downloads = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        TryAdd(downloadsLabel ?? _loc["explorer.downloads"], "⬇", downloads);

        var (entries, _) = GetLibrarySnapshot();
        var libFolders = entries
            .Select(e => Path.GetDirectoryName(e.FilePath))
            .Where(d => !string.IsNullOrWhiteSpace(d))
            .Distinct(StringComparer.OrdinalIgnoreCase);
        int addedLib = 0;
        foreach (var folder in libFolders)
        {
            if (folder is null) continue;
            bool exists;
            try { exists = Directory.Exists(folder); }
            catch (Exception ex)
            {
                _log?.Warn("Explorer", $"No se pudo comprobar carpeta de biblioteca '{folder}'", ex);
                continue;
            }
            if (!exists) continue;
            string label = Path.GetFileName(folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (string.IsNullOrWhiteSpace(label)) label = folder;
            TryAdd(label, "📚", folder);
            if (++addedLib >= 3) break;
        }
        return items;
    }

    private void ApplyQuickAccessItems(List<ExplorerQuickAccessItem> items)
    {
        QuickAccess.Clear();
        foreach (var item in items)
            QuickAccess.Add(item);
    }

    public void RefreshBookmarks()
    {
        Bookmarks.Clear();
        var items = _explorerRepo.GetAllBookmarks()
            .Select(bm => new ExplorerBookmarkItemViewModel(bm))
            .OrderBy(b => b.FolderName, NaturalSortComparer.Instance)
            .ThenBy(b => b.FolderPath, NaturalSortComparer.Instance);
        foreach (var item in items)
            Bookmarks.Add(item);
        UpdateCurrentBookmarkFlag();
    }

    private void UpdateCurrentBookmarkFlag()
    {
        var bookmarkedSet = Bookmarks.Select(b => b.FolderPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        IsCurrentFolderBookmarked = !string.IsNullOrEmpty(CurrentPath) &&
                                    bookmarkedSet.Contains(NormalizeDirPath(CurrentPath));
        foreach (var f in Folders)
            f.IsBookmarked = !f.IsParentEntry && bookmarkedSet.Contains(f.FullPath);
    }

    public void SwitchDrive(string? drive)
    {
        if (string.IsNullOrWhiteSpace(drive)) return;

        if (!string.IsNullOrEmpty(CurrentPath) &&
            string.Equals(Path.GetPathRoot(CurrentPath), drive, StringComparison.OrdinalIgnoreCase))
        {
            string? matching = Drives.FirstOrDefault(d => string.Equals(d, drive, StringComparison.OrdinalIgnoreCase)) ?? drive;
            if (!string.Equals(SelectedDrive, matching, StringComparison.OrdinalIgnoreCase))
            {
                _suppressDriveChange = true;
                try
                {
                    SelectedDrive = matching;
                }
                finally
                {
                    _suppressDriveChange = false;
                }
            }
            return;
        }

        string target = drive;
        if (_settings.ExplorerRememberDriveFolder &&
            _driveLastPaths.TryGetValue(drive, out var remembered) &&
            Directory.Exists(remembered))
        {
            target = remembered;
        }
        NavigateTo(target);
    }

    partial void OnSelectedDriveChanged(string? value)
    {
        if (_suppressDriveChange || string.IsNullOrWhiteSpace(value)) return;
        SwitchDrive(value);
    }

    partial void OnFilterIndexChanged(int value)
    {
        int clamped = Math.Clamp(value, 0, 4);
        _settings.ExplorerFilterIndex = clamped;
        _settingsRepo.Set(nameof(AppSettings.ExplorerFilterIndex), clamped);
        if (!string.IsNullOrEmpty(CurrentPath))
        {
            ReloadCurrentDirectoryFilesOnly();
            if (ShowFoldersInGrid && HasFilteredFolders)
                StartFolderPreviewsLoading(forceReload: true);
        }
    }

    partial void OnSortIndexChanged(int value)
    {
        int clamped = Math.Clamp(value, 0, 2);
        _settings.ExplorerSortIndex = clamped;
        _settingsRepo.Set(nameof(AppSettings.ExplorerSortIndex), clamped);
        NotifySortIndicators();
        ApplyFileFilterAndSort();
    }

    partial void OnSortDescendingChanged(bool value)
    {
        _settings.ExplorerSortDescending = value;
        _settingsRepo.Set(nameof(AppSettings.ExplorerSortDescending), value);
        NotifySortIndicators();
        ApplyFileFilterAndSort();
    }

    private void NotifySortIndicators()
    {
        OnPropertyChanged(nameof(SortNameIndicator));
        OnPropertyChanged(nameof(SortDateIndicator));
        OnPropertyChanged(nameof(SortSizeIndicator));
    }

    private bool _suppressSearchFilter;

    partial void OnSearchQueryChanged(string value)
    {
        if (_suppressSearchFilter)
        {
            _searchDebounce?.Stop();
            return;
        }
        if (string.IsNullOrEmpty(value) || SearchDebounceMs <= 0)
        {
            _searchDebounce?.Stop();
            ApplySearchFilterNow();
            return;
        }

        if (_searchDebounce is null)
        {
            _searchDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(SearchDebounceMs) };
            _searchDebounce.Tick += (_, _) =>
            {
                _searchDebounce.Stop();
                ApplySearchFilterNow();
            };
        }
        _searchDebounce.Interval = TimeSpan.FromMilliseconds(SearchDebounceMs);
        _searchDebounce.Stop();
        _searchDebounce.Start();
    }

    internal void FlushSearchDebounce()
    {
        _searchDebounce?.Stop();
        ApplySearchFilterNow();
    }

    private void ApplySearchFilterNow()
    {
        ApplyFileFilterAndSort(rebuildDisplay: false);
        ApplyFolderFilter();
        StartBackgroundCoverLoading();
    }

    partial void OnCardScaleIndexChanged(int value)
    {
        OnPropertyChanged(nameof(CardScale));
        OnPropertyChanged(nameof(CardWidth));
        OnPropertyChanged(nameof(CoverHeight));
        OnPropertyChanged(nameof(CardTitleFontSize));
        int clamped = Math.Clamp(value, 0, LibraryViewModel.ScaleSteps.Length - 1);
        _settings.ExplorerCardScaleIndex = clamped;
        _settingsRepo.Set(nameof(AppSettings.ExplorerCardScaleIndex), clamped);
    }

    partial void OnDetailScaleIndexChanged(int value)
    {
        OnPropertyChanged(nameof(DetailScale));
        OnPropertyChanged(nameof(DetailRowHeight));
        OnPropertyChanged(nameof(DetailThumbSize));
        OnPropertyChanged(nameof(DetailFolderIconFontSize));
        OnPropertyChanged(nameof(ShowDetailFolderCovers));
        OnPropertyChanged(nameof(EffectiveDetailColImageWidth));
        int clamped = Math.Clamp(value, 0, DetailScaleSteps.Length - 1);
        _settings.ExplorerDetailScaleIndex = clamped;
        _settingsRepo.Set(nameof(AppSettings.ExplorerDetailScaleIndex), clamped);
    }

    partial void OnDetailColImageWidthChanged(double value)
    {
        OnPropertyChanged(nameof(EffectiveDetailColImageWidth));
    }

    partial void OnIsDetailViewChanged(bool value)
    {
        _settings.ExplorerIsDetailView = value;
        _settingsRepo.Set(nameof(AppSettings.ExplorerIsDetailView), value);
    }

    public void SaveDetailColumnWidths()
    {
        _settings.ExplorerDetailColImageWidth = DetailColImageWidth;
        _settings.ExplorerDetailColNameWidth = DetailColNameWidth;
        _settings.ExplorerDetailColSizeWidth = DetailColSizeWidth;
        _settings.ExplorerDetailColDateWidth = DetailColDateWidth;
        _settingsRepo.Set(nameof(AppSettings.ExplorerDetailColImageWidth), DetailColImageWidth);
        _settingsRepo.Set(nameof(AppSettings.ExplorerDetailColNameWidth), DetailColNameWidth);
        _settingsRepo.Set(nameof(AppSettings.ExplorerDetailColSizeWidth), DetailColSizeWidth);
        _settingsRepo.Set(nameof(AppSettings.ExplorerDetailColDateWidth), DetailColDateWidth);
    }

    partial void OnIsSidebarOpenChanged(bool value)
    {
        _settings.ExplorerSidebarOpen = value;
        _settingsRepo.Set(nameof(AppSettings.ExplorerSidebarOpen), value);
    }

    partial void OnIsBookmarksPanelOpenChanged(bool value)
    {
        _settings.ExplorerBookmarksOpen = value;
        _settingsRepo.Set(nameof(AppSettings.ExplorerBookmarksOpen), value);
    }

    partial void OnSidebarWidthChanged(double value)
    {
        double clamped = Math.Max(260, value);
        _settings.ExplorerSidebarWidth = clamped;
        _settingsRepo.Set(nameof(AppSettings.ExplorerSidebarWidth), clamped);
    }

    partial void OnBookmarksHeightChanged(double value)
    {
        double clamped = Math.Max(110, value);
        _settings.ExplorerBookmarksHeight = clamped;
        _settingsRepo.Set(nameof(AppSettings.ExplorerBookmarksHeight), clamped);
    }

    partial void OnShowFileSizeChanged(bool value)
    {
        _settings.ExplorerShowFileSize = value;
        _settingsRepo.Set(nameof(AppSettings.ExplorerShowFileSize), value);
    }

    partial void OnShowFoldersInGridChanged(bool value)
    {
        _settings.ExplorerShowFoldersInGrid = value;
        _settingsRepo.Set(nameof(AppSettings.ExplorerShowFoldersInGrid), value);
        RebuildDisplayItems();
        if (ShowFoldersInGrid && HasFilteredFolders)
            StartFolderPreviewsLoading();
        else
            CancelFolderPreviewsLoading();
    }

    public void SelectFolder(ExplorerFolderItemViewModel folder)
    {
        for (int i = 0; i < Folders.Count; i++)
            Folders[i].IsSelected = ReferenceEquals(Folders[i], folder);
        foreach (var f in Files)
            f.IsSelected = false;
        FocusedFolderIndex = FilteredFolders.IndexOf(folder);
        FocusedDisplayIndex = DisplayItems.IndexOf(folder);
        UpdateSelectionCount();
    }

    public void OpenSelectedFolder()
    {
        ExplorerFolderItemViewModel? folder = null;
        if (FocusedDisplayIndex >= 0 &&
            FocusedDisplayIndex < DisplayItems.Count &&
            DisplayItems[FocusedDisplayIndex] is ExplorerFolderItemViewModel displayFolder)
        {
            folder = displayFolder;
        }
        else if (FocusedFolderIndex >= 0 && FocusedFolderIndex < FilteredFolders.Count)
        {
            folder = FilteredFolders[FocusedFolderIndex];
        }
        else
        {
            folder = FilteredFolders.FirstOrDefault(f => f.IsSelected)
                ?? Folders.FirstOrDefault(f => f.IsSelected);
        }

        if (folder is not null)
            NavigateTo(folder.FullPath);
    }

    [RelayCommand]
    private void ToggleSidebar() => IsSidebarOpen = !IsSidebarOpen;

    [RelayCommand]
    private void ToggleViewMode() => IsDetailView = !IsDetailView;

    [RelayCommand]
    private void SortByColumn(string? columnIndexStr)
    {
        if (!int.TryParse(columnIndexStr, out int colIdx)) return;
        colIdx = Math.Clamp(colIdx, 0, 2);
        if (SortIndex == colIdx)
        {
            SortDescending = !SortDescending;
        }
        else
        {
            SortIndex = colIdx;
            SortDescending = colIdx != 0;
        }
    }

    [RelayCommand]
    private void OpenSettings() => SettingsRequested?.Invoke();

    [RelayCommand]
    private void OpenBatchExport() => BatchExportRequested?.Invoke();

    public void StepCardScale(int delta)
    {
        int step = delta > 0 ? 1 : -1;
        if (IsDetailView)
        {
            int next = Math.Clamp(DetailScaleIndex + step, 0, DetailScaleSteps.Length - 1);
            if (next != DetailScaleIndex)
                DetailScaleIndex = next;
        }
        else
        {
            int next = Math.Clamp(CardScaleIndex + step, 0, LibraryViewModel.ScaleSteps.Length - 1);
            if (next != CardScaleIndex)
                CardScaleIndex = next;
        }
    }

    public bool RestoreSessionFolder(string? targetDir)
    {
        if (!string.IsNullOrWhiteSpace(targetDir) && TryNavigate(targetDir, recordHistory: false, showAlerts: false))
            return true;

        string downloads = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        if (Directory.Exists(downloads) && TryNavigate(downloads, recordHistory: false, showAlerts: false))
            return false;

        string fallback = ResolveInitialDirectory();
        TryNavigate(fallback, recordHistory: false, showAlerts: false);
        return false;
    }

    public void NavigateTo(string path, bool recordHistory = true) =>
        TryNavigate(path, recordHistory, showAlerts: true);

    private bool TryNavigate(string path, bool recordHistory, bool showAlerts)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        string fullPath;
        try
        {
            fullPath = NormalizeDirPath(path);
            if (!Directory.Exists(fullPath))
            {
                if (showAlerts)
                    AlertRequested?.Invoke(_loc.Translate("explorer.dirNotFound", ("path", path)));
                return false;
            }
        }
        catch (Exception ex)
        {
            if (showAlerts)
                AlertRequested?.Invoke(_loc.Translate("explorer.dirAccessError", ("msg", ex.Message)));
            return false;
        }

        CancelCoverLoading();
        CancelFolderPreviewsLoading();

        bool changingDir = !string.IsNullOrEmpty(CurrentPath) &&
                           !string.Equals(CurrentPath, fullPath, StringComparison.OrdinalIgnoreCase);
        if (recordHistory && changingDir)
        {
            _backStack.Push(CurrentPath);
            _forwardStack.Clear();
        }

        if (changingDir && _settings.ExplorerClearFilterOnNavigate && !string.IsNullOrEmpty(SearchQuery))
        {
            _suppressSearchFilter = true;
            try
            {
                _searchDebounce?.Stop();
                SearchQuery = "";
            }
            finally
            {
                _suppressSearchFilter = false;
            }
        }

        CurrentPath = fullPath;
        EditablePathText = fullPath;
        IsEditingPath = false;

        string? root = Path.GetPathRoot(fullPath);
        if (!string.IsNullOrEmpty(root))
        {
            _driveLastPaths[root] = fullPath;
            string driveJson = JsonSerializer.Serialize(_driveLastPaths);
            _settings.ExplorerDrivePathsJson = driveJson;
            _ = Task.Run(() =>
            {
                if (_disposed) return;
                try { _settingsRepo.Set(nameof(AppSettings.ExplorerDrivePathsJson), driveJson); }
                catch (Exception ex) { _log?.Warn("Explorer", "No se pudo guardar las últimas rutas por unidad", ex); }
            });

            _suppressDriveChange = true;
            try
            {
                if (!Drives.Any(d => string.Equals(d, root, StringComparison.OrdinalIgnoreCase)))
                {
                    Drives.Add(root);
                    _ = RefreshDrivesAsync();
                }
                SelectedDrive = Drives.FirstOrDefault(d => string.Equals(d, root, StringComparison.OrdinalIgnoreCase));
            }
            finally
            {
                _suppressDriveChange = false;
            }
        }

        _settings.ExplorerLastFolder = fullPath;
        _ = Task.Run(() =>
        {
            if (_disposed) return;
            try { _settingsRepo.Set(nameof(AppSettings.ExplorerLastFolder), fullPath); }
            catch (Exception ex) { _log?.Warn("Explorer", "No se pudo guardar ExplorerLastFolder", ex); }
        });

        BuildBreadcrumbs(fullPath);
        LoadDirectoryContents(fullPath, showAlerts);
        SetupWatcher(fullPath);
        UpdateNavCanExecute();
        UpdateCurrentBookmarkFlag();
        return true;
    }

    private void ReloadCurrentDirectoryFilesOnly()
    {
        if (string.IsNullOrEmpty(CurrentPath) || !Directory.Exists(CurrentPath)) return;
        CancelCoverLoading();
        LoadDirectoryFiles(CurrentPath);
    }

    private void LoadDirectoryContents(string fullPath, bool showAlerts = false)
    {
        var oldFolders = Folders.ToList();
        var oldFolderBitmaps = new List<Bitmap>();
        foreach (var f in oldFolders)
        {
            if (f.PreviewCovers.Count == 0) continue;
            oldFolderBitmaps.AddRange(f.PreviewCovers);
            f.PreviewCovers.Clear();
        }

        // Desconectar todas las referencias de la UI antes de programar el dispose.
        Folders.Clear();
        FilteredFolders.Clear();
        HasFilteredFolders = false;
        DisplayItems = [];
        HasDisplayItems = false;
        FocusedDisplayIndex = -1;
        FocusedFolderIndex = -1;
        DisposeBitmapsDelayed(oldFolderBitmaps);

        string? parentPath = GetParentPath(fullPath);
        if (!string.IsNullOrEmpty(parentPath))
        {
            Folders.Add(new ExplorerFolderItemViewModel(
                parentPath,
                _loc["explorer.parentFolderEntry"],
                DateTime.MinValue,
                isBookmarked: false,
                isParentEntry: true));
        }
        HasFolders = Folders.Count > 0;

        var bookmarkedSet = Bookmarks.Select(b => b.FolderPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        int folderGen = ++_folderLoadGen;

        // Enumeración y construcción de ítems fuera del hilo UI: en carpetas
        // grandes evita congelar la interfaz. El resultado se publica al hilo UI.
        _ = Task.Run(() =>
        {
            var folderItems = new List<ExplorerFolderItemViewModel>();
            string? accessError = null;
            try
            {
                var dirOptions = new EnumerationOptions
                {
                    IgnoreInaccessible = true,
                    AttributesToSkip = FileAttributes.System
                };
                foreach (var d in new DirectoryInfo(fullPath)
                    .EnumerateDirectories("*", dirOptions)
                    .OrderBy(d => d.Name, NaturalSortComparer.Instance))
                {
                    try
                    {
                        folderItems.Add(new ExplorerFolderItemViewModel(
                            d.FullName,
                            d.Name,
                            d.LastWriteTimeUtc,
                            bookmarkedSet.Contains(d.FullName)));
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        _log?.Warn("Explorer", $"Entrada de carpeta inaccesible omitida '{d.FullName}': {ex.Message}");
                    }
                }
            }
            catch (Exception ex)
            {
                _log?.Warn("Explorer", $"No se pudieron enumerar subcarpetas en '{fullPath}'", ex);
                if (ex is UnauthorizedAccessException or IOException)
                    accessError = ex.Message;
            }

            Dispatcher.UIThread.Post(() =>
            {
                if (_disposed || folderGen != _folderLoadGen) return; // hay una navegación más reciente
                if (showAlerts && accessError is not null)
                    AlertRequested?.Invoke(_loc.Translate("explorer.dirAccessError", ("msg", accessError)));

                foreach (var f in folderItems)
                    Folders.Add(f);

                HasFolders = Folders.Count > 0;
                ApplyFolderFilter();
            });
        });

        LoadDirectoryFiles(fullPath);
    }

    private void ApplyFolderFilter()
    {
        FilteredFolders.Clear();
        IEnumerable<ExplorerFolderItemViewModel> query = Folders.Where(f => !f.IsParentEntry);
        if (!string.IsNullOrWhiteSpace(SearchQuery))
        {
            string q = SearchQuery.Trim();
            query = query.Where(f => f.Name.Contains(q, StringComparison.OrdinalIgnoreCase));
        }
        foreach (var f in query)
            FilteredFolders.Add(f);

        HasFilteredFolders = FilteredFolders.Count > 0;
        FocusedFolderIndex = -1;
        RebuildDisplayItems();
        UpdateStatusText();
        if (ShowFoldersInGrid && HasFilteredFolders)
            StartFolderPreviewsLoading();
        else
            CancelFolderPreviewsLoading();
    }

    private void RebuildDisplayItems()
    {
        var next = new ObservableCollection<object>();
        if (ShowFoldersInGrid)
        {
            foreach (var folder in FilteredFolders)
                next.Add(folder);
        }
        foreach (var file in Files)
            next.Add(file);

        DisplayItems = next;
        HasDisplayItems = next.Count > 0;
        FocusedDisplayIndex = -1;
        ResetTypeAhead();
        DisplayItemsRebuilt?.Invoke();
    }

    private void LoadDirectoryFiles(string fullPath)
    {
        var oldItems = _allFilesInDir.ToList();
        _allFilesInDir.Clear();
        Files.Clear();
        // Quitar los ítems de archivo antiguos de DisplayItems antes de liberar sus portadas.
        RebuildDisplayItems();
        foreach (var oldItem in oldItems)
            oldItem.CoverImage = null;
        _anchorIndex = -1;
        FocusedFileIndex = -1;
        SelectedFilesCount = 0;

        int filter = FilterIndex;
        int fileGen = ++_fileLoadGen;

        // Consulta a la biblioteca (SQLite) y enumeración de archivos fuera del
        // hilo UI; el repositorio ya protege su acceso con lock. El resultado se
        // publica al hilo UI solo si sigue siendo la carga vigente.
        _ = Task.Run(() =>
        {
            var (_, libMap) = GetLibrarySnapshot();

            var items = new List<ExplorerFileItemViewModel>();
            try
            {
                var fileOptions = new EnumerationOptions { IgnoreInaccessible = true };
                foreach (var f in new DirectoryInfo(fullPath).EnumerateFiles("*", fileOptions))
                {
                    if (!ExplorerCoverService.IsFilterMatch(f.FullName, filter))
                        continue;

                    try
                    {
                        bool inLib = libMap.TryGetValue(f.FullName, out var entry);
                        int pct = inLib ? ComputeReadingProgressPercent(entry) : 0;

                        items.Add(new ExplorerFileItemViewModel(
                            f.FullName,
                            fullPath,
                            f.Name,
                            f.Length,
                            f.LastWriteTimeUtc,
                            ExplorerCoverService.ClassifyFile(f.FullName),
                            inLib,
                            pct));
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        _log?.Warn("Explorer", $"Archivo inaccesible omitido '{f.FullName}': {ex.Message}");
                    }
                }
            }
            catch (Exception ex)
            {
                _log?.Warn("Explorer", $"No se pudieron enumerar archivos en '{fullPath}'", ex);
            }

            Dispatcher.UIThread.Post(() =>
            {
                if (_disposed || fileGen != _fileLoadGen) return; // hay una carga de archivos más reciente
                foreach (var item in items)
                    _allFilesInDir.Add(item);

                ApplyFileFilterAndSort();
                StartBackgroundCoverLoading();
            });
        });
    }

    private void ApplyFileFilterAndSort(bool rebuildDisplay = true)
    {
        IEnumerable<ExplorerFileItemViewModel> query = _allFilesInDir;

        if (!string.IsNullOrWhiteSpace(SearchQuery))
        {
            string q = SearchQuery.Trim();
            query = query.Where(f => f.Name.Contains(q, StringComparison.OrdinalIgnoreCase));
        }

        query = (SortIndex, SortDescending) switch
        {
            (1, false) => query.OrderBy(f => f.ModifiedUtc).ThenBy(f => f.Name, NaturalSortComparer.Instance),
            (1, true) => query.OrderByDescending(f => f.ModifiedUtc).ThenBy(f => f.Name, NaturalSortComparer.Instance),
            (2, false) => query.OrderBy(f => f.FileSize).ThenBy(f => f.Name, NaturalSortComparer.Instance),
            (2, true) => query.OrderByDescending(f => f.FileSize).ThenBy(f => f.Name, NaturalSortComparer.Instance),
            (0, true) => query.OrderByDescending(f => f.Name, NaturalSortComparer.Instance),
            _ => query.OrderBy(f => f.Name, NaturalSortComparer.Instance)
        };

        var sorted = query.ToList();
        Files.Clear();
        foreach (var item in sorted)
            Files.Add(item);

        _anchorIndex = -1;
        FocusedFileIndex = -1;
        if (rebuildDisplay)
            RebuildDisplayItems();
        UpdateSelectionCount();
        UpdateStatusText();
    }

    public void PrioritizeFileCover(ExplorerFileItemViewModel item)
    {
        if (item.CoverQueuedOrLoaded || !item.TryMarkPriorityEnqueued()) return;
        _priorityQueue.Enqueue(item);
    }

    private string CoverCaption(int done, int total) =>
        _loc.Translate("explorer.coversProgress", ("done", done), ("total", total), ("percent", total > 0 ? Math.Min(100, done * 100 / total) : 100));

    private void StartBackgroundCoverLoading()
    {
        CancelCoverLoading();
        var items = Files.Where(f => !f.CoverLoadedOrAttempted).ToList();
        if (items.Count == 0)
        {
            CoverProgressText = "";
            return;
        }

        foreach (var item in items)
        {
            item.CoverQueuedOrLoaded = false;
            item.ResetPriorityEnqueued();
        }

        var cts = new CancellationTokenSource();
        _coverCts = cts;
        var ct = cts.Token;

        int total = items.Count;
        int done = 0;
        CoverProgressText = CoverCaption(0, total);

        // Do NOT pass ct to the outer Task.Run so finally { cts.Dispose(); } always runs
        // strictly after all worker tasks have stopped using ct (EXPL-07).
        _ = Task.Run(async () =>
        {
            try
            {
                if (ct.IsCancellationRequested) return;

                // 1. Carga rápida desde SQLite para todos los archivos con caché válida
                var pending = new List<ExplorerFileItemViewModel>();
                foreach (var item in items)
                {
                    if (ct.IsCancellationRequested) return;
                    byte[]? cached = null;
                    try
                    {
                        cached = _explorerRepo.GetCover(item.FilePath, item.FileSize, item.ModifiedTicks);
                    }
                    catch (Exception ex)
                    {
                        _log?.Warn("ExplorerCover", $"Error al leer caché de portada '{item.FilePath}'", ex);
                    }

                    if (cached is { Length: > 0 })
                    {
                        var bmp = DecodeUiBitmap(cached);
                        item.CoverQueuedOrLoaded = true;
                        int currentDone = Interlocked.Increment(ref done);
                        Dispatcher.UIThread.Post(() =>
                        {
                            // LIB-02: solo marcar CoverLoadedOrAttempted cuando el hilo de UI acepta
                            // el resultado, y no pisar un resultado previo al cancelar.
                            if (ct.IsCancellationRequested || _disposed)
                            {
                                bmp?.Dispose();
                                if (!item.CoverLoadedOrAttempted)
                                    item.CoverQueuedOrLoaded = false;
                                return;
                            }
                            item.CoverLoadedOrAttempted = true;
                            if (bmp is not null) item.CoverImage = bmp;
                            CoverProgressText = CoverCaption(currentDone, total);
                        });
                    }
                    else
                    {
                        pending.Add(item);
                    }
                }

                if (pending.Count == 0 || ct.IsCancellationRequested)
                {
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (!ct.IsCancellationRequested && !_disposed)
                        {
                            CoverProgressText = "";
                        }
                    });
                    return;
                }

                // 2. Extracción paralela controlada priorizando elementos visibles
                int workers = Math.Clamp(Environment.ProcessorCount / 2, 2, 4);
                var remainingSet = new ConcurrentDictionary<string, ExplorerFileItemViewModel>(StringComparer.OrdinalIgnoreCase);
                foreach (var p in pending) remainingSet[p.FilePath] = p;
                var fallbackQueue = new ConcurrentQueue<ExplorerFileItemViewModel>(pending);

                var tasks = Enumerable.Range(0, workers).Select(_ => Task.Run(async () =>
                {
                    while (!ct.IsCancellationRequested)
                    {
                        ExplorerFileItemViewModel? next = null;
                        while (_priorityQueue.TryDequeue(out var prio))
                        {
                            if (remainingSet.TryRemove(prio.FilePath, out next))
                                break;
                            next = null;
                        }
                        if (next is null)
                        {
                            while (fallbackQueue.TryDequeue(out var fb))
                            {
                                if (remainingSet.TryRemove(fb.FilePath, out next))
                                    break;
                                next = null;
                            }
                        }
                        if (next is null) break;

                        next.CoverQueuedOrLoaded = true;

                        Bitmap? bmp = null;
                        bool cancelled = false;
                        try
                        {
                            byte[]? jpg = await _coverService.ExtractCoverJpegAsync(next.FilePath, ct).ConfigureAwait(false);
                            if (ct.IsCancellationRequested)
                            {
                                cancelled = true;
                            }
                            else if (jpg is { Length: > 0 })
                            {
                                _explorerRepo.UpsertCover(next.FilePath, next.FolderPath, next.FileSize, next.ModifiedTicks, jpg);
                                bmp = DecodeUiBitmap(jpg);
                            }
                        }
                        catch (OperationCanceledException)
                        {
                            cancelled = true;
                        }
                        catch (Exception ex)
                        {
                            _log?.Warn("ExplorerCover", $"No se pudo procesar la portada de '{next.FilePath}'", ex);
                        }

                        if (cancelled || ct.IsCancellationRequested)
                        {
                            bmp?.Dispose();
                            if (!next.CoverLoadedOrAttempted)
                                next.CoverQueuedOrLoaded = false;
                            break;
                        }

                        int currentDone = Interlocked.Increment(ref done);
                        var target = next;
                        var finalBmp = bmp;
                        Dispatcher.UIThread.Post(() =>
                        {
                            if (ct.IsCancellationRequested || _disposed)
                            {
                                finalBmp?.Dispose();
                                if (!target.CoverLoadedOrAttempted)
                                    target.CoverQueuedOrLoaded = false;
                                return;
                            }
                            target.CoverLoadedOrAttempted = true;
                            if (finalBmp is not null) target.CoverImage = finalBmp;
                            CoverProgressText = CoverCaption(currentDone, total);
                        });
                    }
                }, ct)).ToArray();

                await Task.WhenAll(tasks).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { }
            finally
            {
                Dispatcher.UIThread.Post(() =>
                {
                    if (!ct.IsCancellationRequested && !_disposed)
                    {
                        CoverProgressText = "";
                    }
                });
                cts.Dispose();
            }
        });
    }

    private Bitmap? DecodeUiBitmap(byte[] bytes, int decodeWidth = 600)
    {
        try
        {
            using var ms = new MemoryStream(bytes);
            return Bitmap.DecodeToWidth(ms, decodeWidth);
        }
        catch (Exception ex)
        {
            _log?.Warn("ExplorerCover", "No se pudo decodificar la miniatura de portada", ex);
            return null;
        }
    }

    /// <summary>Disposea bitmaps ya desvinculados de la UI a prioridad Background,
    /// después de que el render haya soltado las referencias anteriores.</summary>
    private static void DisposeBitmapsDelayed(IEnumerable<Bitmap?> bitmaps)
    {
        var list = bitmaps.OfType<Bitmap>().ToList();
        if (list.Count == 0) return;
        Dispatcher.UIThread.Post(() =>
        {
            foreach (var b in list) b.Dispose();
        }, DispatcherPriority.Background);
    }

    [ObservableProperty] private string _folderProgressText = "";
    partial void OnFolderProgressTextChanged(string value) { OnPropertyChanged(nameof(ToolbarProgressText)); OnPropertyChanged(nameof(HasToolbarProgress)); }
    partial void OnCoverProgressTextChanged(string value) { OnPropertyChanged(nameof(ToolbarProgressText)); OnPropertyChanged(nameof(HasToolbarProgress)); }
    public bool HasToolbarProgress => !string.IsNullOrEmpty(CoverProgressText) || !string.IsNullOrEmpty(FolderProgressText);
    public string ToolbarProgressText => string.Join("  ·  ", new[] { FolderProgressText, CoverProgressText }.Where(s => !string.IsNullOrEmpty(s)));

    private string FolderCaption(int done, int total) =>
        _loc.Translate("explorer.foldersProgress", ("done", done), ("total", total), ("percent", total > 0 ? Math.Min(100, done * 100 / total) : 100));

    public void PrioritizeFolderPreview(ExplorerFolderItemViewModel folder)
    {
        if (folder.IsParentEntry || folder.PreviewQueuedOrLoaded || !folder.TryMarkPreviewEnqueued()) return;
        _folderPriorityQueue.Enqueue(folder);
    }

    private void StartFolderPreviewsLoading(bool forceReload = false)
    {
        CancelFolderPreviewsLoading();
        var candidates = FilteredFolders.Where(f => !f.IsParentEntry).ToList();
        if (forceReload)
        {
            foreach (var f in candidates)
            {
                f.PreviewLoadedOrAttempted = false;
                f.PreviewQueuedOrLoaded = false;
            }
            var oldBitmaps = new List<Bitmap>();
            foreach (var f in candidates)
            {
                if (f.PreviewCovers.Count == 0) continue;
                oldBitmaps.AddRange(f.PreviewCovers);
                f.PreviewCovers.Clear();
            }
            DisposeBitmapsDelayed(oldBitmaps);
        }

        var folders = candidates.Where(f => forceReload || !f.PreviewLoadedOrAttempted).ToList();
        if (folders.Count == 0) { FolderProgressText = ""; return; }

        int filter = FilterIndex;
        int totalFolders = folders.Count;
        int doneFolders = 0;
        FolderProgressText = FolderCaption(0, totalFolders);
        var cts = new CancellationTokenSource();
        _folderPreviewCts = cts;
        var ct = cts.Token;

        foreach (var f in folders)
        {
            f.PreviewQueuedOrLoaded = false;
            f.ResetPreviewEnqueued();
        }

        int workers = Math.Min(Math.Clamp(Environment.ProcessorCount / 2, 2, 3), folders.Count);
        var remainingSet = new ConcurrentDictionary<string, ExplorerFolderItemViewModel>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in folders)
            remainingSet[f.FullPath] = f;
        var fallbackQueue = new ConcurrentQueue<ExplorerFolderItemViewModel>(folders);

        // Do NOT pass ct to the outer Task.Run so finally { cts.Dispose(); } always executes
        // strictly after all worker tasks have stopped using ct (EXPL-07).
        _ = Task.Run(async () =>
        {
            try
            {
                if (ct.IsCancellationRequested) return;

                var tasks = Enumerable.Range(0, workers).Select(_ => Task.Run(async () =>
                {
                    while (!ct.IsCancellationRequested)
                    {
                        ExplorerFolderItemViewModel? next = null;
                        while (_folderPriorityQueue.TryDequeue(out var pf))
                        {
                            if (remainingSet.TryRemove(pf.FullPath, out next))
                                break;
                            next = null;
                        }
                        if (next is null)
                        {
                            while (fallbackQueue.TryDequeue(out var fb))
                            {
                                if (remainingSet.TryRemove(fb.FullPath, out next))
                                    break;
                                next = null;
                            }
                        }
                        if (next is null) break;

                        next.PreviewQueuedOrLoaded = true;

                        List<FileInfo> topFiles;
                        try
                        {
                            topFiles = new DirectoryInfo(next.FullPath)
                                .EnumerateFiles()
                                .Where(fi => ExplorerCoverService.IsFilterMatch(fi.FullName, filter))
                                .OrderBy(fi => fi.Name, NaturalSortComparer.Instance)
                                .Take(4)
                                .ToList();
                        }
                        catch (Exception ex)
                        {
                            _log?.Warn("ExplorerCover", $"No se pudieron enumerar archivos de vista previa en '{next.FullPath}'", ex);
                            next.PreviewLoadedOrAttempted = true;
                            int skippedDone = Interlocked.Increment(ref doneFolders);
                            Dispatcher.UIThread.Post(() => { if (!ct.IsCancellationRequested && !_disposed) FolderProgressText = FolderCaption(skippedDone, totalFolders); });
                            continue;
                        }

                        var bitmaps = new List<Bitmap>(4);
                        bool cancelled = false;
                        foreach (var fi in topFiles)
                        {
                            if (ct.IsCancellationRequested)
                            {
                                cancelled = true;
                                break;
                            }
                            try
                            {
                                byte[]? jpg = _explorerRepo.GetCover(fi.FullName, fi.Length, fi.LastWriteTimeUtc.Ticks);
                                if (jpg is null)
                                {
                                    jpg = await _coverService.ExtractCoverJpegAsync(fi.FullName, ct).ConfigureAwait(false);
                                    if (jpg is { Length: > 0 } && !ct.IsCancellationRequested)
                                        _explorerRepo.UpsertCover(fi.FullName, next.FullPath, fi.Length, fi.LastWriteTimeUtc.Ticks, jpg);
                                }
                                if (jpg is { Length: > 0 })
                                {
                                    var bmp = DecodeUiBitmap(jpg, FolderPreviewDecodeWidth);
                                    if (bmp is not null) bitmaps.Add(bmp);
                                }
                            }
                            catch (OperationCanceledException)
                            {
                                cancelled = true;
                                break;
                            }
                            catch (Exception ex)
                            {
                                _log?.Warn("ExplorerCover", $"No se pudo procesar la portada de carpeta '{next.FullPath}'", ex);
                            }
                        }

                        if (cancelled || ct.IsCancellationRequested)
                        {
                            DisposeBitmapsDelayed(bitmaps);
                            if (!next.PreviewLoadedOrAttempted)
                                next.PreviewQueuedOrLoaded = false;
                            break;
                        }

                        var target = next;
                        int doneNow = Interlocked.Increment(ref doneFolders);
                        Dispatcher.UIThread.Post(() =>
                        {
                            if (ct.IsCancellationRequested || _disposed)
                            {
                                DisposeBitmapsDelayed(bitmaps);
                                if (!target.PreviewLoadedOrAttempted)
                                    target.PreviewQueuedOrLoaded = false;
                                return;
                            }
                            target.PreviewLoadedOrAttempted = true;
                            if (bitmaps.Count > 0)
                            {
                                var old = target.PreviewCovers.ToArray();
                                target.PreviewCovers.Clear();
                                foreach (var b in bitmaps)
                                    target.PreviewCovers.Add(b);
                                DisposeBitmapsDelayed(old);
                            }
                            FolderProgressText = FolderCaption(doneNow, totalFolders);
                        });
                    }
                }, ct)).ToArray();

                await Task.WhenAll(tasks).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { }
            finally
            {
                Dispatcher.UIThread.Post(() => { if (!ct.IsCancellationRequested && !_disposed) FolderProgressText = ""; });
                cts.Dispose();
            }
        });
    }

    private void CancelFolderPreviewsLoading()
    {
        FolderProgressText = "";
        var cts = _folderPreviewCts;
        _folderPreviewCts = null;
        if (cts is not null)
        {
            // Dispose happens in StartFolderPreviewsLoading's outer finally after workers exit (EXPL-07).
            try { cts.Cancel(); } catch (ObjectDisposedException) { }
        }
        while (_folderPriorityQueue.TryDequeue(out _)) { }
    }

    private void CancelCoverLoading()
    {
        var cts = _coverCts;
        _coverCts = null;
        if (cts is not null)
        {
            // Dispose happens in StartBackgroundCoverLoading's outer finally after workers exit (EXPL-07).
            try { cts.Cancel(); } catch (ObjectDisposedException) { }
        }

        var incCts = _incrementalCoverCts;
        _incrementalCoverCts = null;
        if (incCts is not null)
        {
            try { incCts.Cancel(); } catch (ObjectDisposedException) { }
        }

        while (_priorityQueue.TryDequeue(out _)) { }
        CoverProgressText = "";
    }

    public void SelectFile(ExplorerFileItemViewModel item, bool ctrl, bool shift, bool isRightClick = false)
    {
        int idx = Files.IndexOf(item);
        if (idx < 0) return;

        if (isRightClick && item.IsSelected)
        {
            FocusedFileIndex = idx;
            UpdateSelectionCount();
            return;
        }

        if (shift && _anchorIndex >= 0 && _anchorIndex < Files.Count)
        {
            int start = Math.Min(_anchorIndex, idx);
            int end = Math.Max(_anchorIndex, idx);
            if (!ctrl)
            {
                foreach (var f in Files) f.IsSelected = false;
            }
            for (int i = start; i <= end; i++)
                Files[i].IsSelected = true;
            FocusedFileIndex = idx;
        }
        else if (ctrl)
        {
            item.IsSelected = !item.IsSelected;
            _anchorIndex = idx;
            FocusedFileIndex = idx;
        }
        else
        {
            foreach (var f in Files) f.IsSelected = false;
            item.IsSelected = true;
            _anchorIndex = idx;
            FocusedFileIndex = idx;
        }

        FocusedDisplayIndex = DisplayItems.IndexOf(item);
        if (!ctrl && !shift)
        {
            foreach (var f in Folders) f.IsSelected = false;
        }
        UpdateSelectionCount();
    }

    public int MoveDisplaySelection(int targetIndex, bool extendSelection)
    {
        if (DisplayItems.Count == 0) return -1;
        int idx = Math.Clamp(targetIndex, 0, DisplayItems.Count - 1);
        var targetItem = DisplayItems[idx];

        if (targetItem is ExplorerFolderItemViewModel folder)
        {
            SelectFolder(folder);
            return idx;
        }

        if (targetItem is ExplorerFileItemViewModel file)
        {
            int fileIdx = Files.IndexOf(file);
            if (fileIdx >= 0)
            {
                MoveFileSelection(fileIdx, extendSelection);
                foreach (var fl in Folders) fl.IsSelected = false;
                FocusedDisplayIndex = idx;
            }
        }
        return idx;
    }

    public bool HasActiveTypeAhead =>
        !string.IsNullOrEmpty(_typeAheadBuffer) &&
        (DateTime.UtcNow - _lastTypeAheadUtc) <= TypeAheadTimeout;

    public void ResetTypeAhead()
    {
        _typeAheadBuffer = "";
        _lastTypeAheadUtc = DateTime.MinValue;
    }

    public int TypeAheadSelect(string text, DateTime? nowUtc = null)
    {
        if (DisplayItems.Count == 0 || string.IsNullOrEmpty(text))
            return -1;

        var now = nowUtc ?? DateTime.UtcNow;
        if ((now - _lastTypeAheadUtc) > TypeAheadTimeout)
            _typeAheadBuffer = "";

        if (string.IsNullOrEmpty(_typeAheadBuffer) && string.IsNullOrWhiteSpace(text))
            return -1;

        bool wasEmpty = string.IsNullOrEmpty(_typeAheadBuffer);
        _typeAheadBuffer += text;
        _lastTypeAheadUtc = now;

        int startIdx = wasEmpty ? 0 : Math.Max(0, FocusedDisplayIndex);
        for (int offset = 0; offset < DisplayItems.Count; offset++)
        {
            int i = (startIdx + offset) % DisplayItems.Count;
            if (MatchesTypeAhead(GetDisplayItemName(DisplayItems[i]), _typeAheadBuffer))
            {
                MoveDisplaySelection(i, extendSelection: false);
                return i;
            }
        }

        // Repeated same-character cycling (e.g. pressing 'a' repeatedly cycles through 'A*' items)
        if (_typeAheadBuffer.Length > 1 &&
            _typeAheadBuffer.All(c => char.ToUpperInvariant(c) == char.ToUpperInvariant(_typeAheadBuffer[0])))
        {
            string singleChar = _typeAheadBuffer[0].ToString();
            int cycleStart = FocusedDisplayIndex >= 0 ? (FocusedDisplayIndex + 1) % DisplayItems.Count : 0;
            for (int offset = 0; offset < DisplayItems.Count; offset++)
            {
                int i = (cycleStart + offset) % DisplayItems.Count;
                if (MatchesTypeAhead(GetDisplayItemName(DisplayItems[i]), singleChar))
                {
                    MoveDisplaySelection(i, extendSelection: false);
                    return i;
                }
            }
        }

        return -1;
    }

    private static string GetDisplayItemName(object item) => item switch
    {
        ExplorerFolderItemViewModel folder => folder.IsParentEntry ? "" : folder.Name,
        ExplorerFileItemViewModel file => file.Name,
        _ => ""
    };

    private static bool MatchesTypeAhead(string name, string prefix)
    {
        if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(prefix))
            return false;
        return CultureInfo.CurrentCulture.CompareInfo.IsPrefix(
            name, prefix, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace);
    }

    public int MoveFileSelection(int targetIndex, bool extendSelection)
    {
        if (Files.Count == 0) return -1;
        int idx = Math.Clamp(targetIndex, 0, Files.Count - 1);

        if (extendSelection)
        {
            if (_anchorIndex < 0 || _anchorIndex >= Files.Count)
                _anchorIndex = FocusedFileIndex >= 0 && FocusedFileIndex < Files.Count ? FocusedFileIndex : idx;

            int start = Math.Min(_anchorIndex, idx);
            int end = Math.Max(_anchorIndex, idx);
            foreach (var f in Files) f.IsSelected = false;
            for (int i = start; i <= end; i++)
                Files[i].IsSelected = true;
        }
        else
        {
            foreach (var f in Files) f.IsSelected = false;
            Files[idx].IsSelected = true;
            _anchorIndex = idx;
        }

        FocusedFileIndex = idx;
        UpdateSelectionCount();
        return idx;
    }

    [RelayCommand]
    public void SelectAllFiles()
    {
        foreach (var folder in Folders) folder.IsSelected = false;
        FocusedFolderIndex = -1;
        foreach (var f in Files) f.IsSelected = true;
        if (Files.Count > 0)
        {
            _anchorIndex = 0;
            FocusedFileIndex = 0;
            FocusedDisplayIndex = DisplayItems.IndexOf(Files[0]);
        }
        else
        {
            FocusedFileIndex = -1;
            FocusedDisplayIndex = -1;
        }
        UpdateSelectionCount();
    }

    public List<ExplorerFileItemViewModel> GetSelectedFiles() =>
        Files.Where(f => f.IsSelected).ToList();

    private void UpdateSelectionCount()
    {
        SelectedFilesCount = Files.Count(f => f.IsSelected);
        UpdateStatusText();
    }

    private void UpdateStatusText()
    {
        long totalBytes = Files.Sum(f => f.FileSize);
        int realFolderCount = Folders.Count(f => !f.IsParentEntry);
        string baseText = _loc.Translate("explorer.statusSummary",
            ("folders", realFolderCount),
            ("files", Files.Count),
            ("size", ExplorerFileItemViewModel.FormatBytes(totalBytes)));

        if (SelectedFilesCount > 0)
        {
            long selBytes = Files.Where(f => f.IsSelected).Sum(f => f.FileSize);
            baseText += "  ·  " + _loc.Translate("explorer.statusSelected",
                ("count", SelectedFilesCount),
                ("size", ExplorerFileItemViewModel.FormatBytes(selBytes)));
        }

        StatusText = baseText;
    }

    [RelayCommand]
    private void GoBack()
    {
        if (_backStack.Count == 0) return;
        string target = _backStack.Pop();
        string previous = CurrentPath;
        if (TryNavigate(target, recordHistory: false, showAlerts: true) && !string.IsNullOrEmpty(previous))
            _forwardStack.Push(previous);
        UpdateNavCanExecute();
    }

    [RelayCommand]
    private void GoForward()
    {
        if (_forwardStack.Count == 0) return;
        string target = _forwardStack.Pop();
        string previous = CurrentPath;
        if (TryNavigate(target, recordHistory: false, showAlerts: true) && !string.IsNullOrEmpty(previous))
            _backStack.Push(previous);
        UpdateNavCanExecute();
    }

    [RelayCommand]
    private void GoUp()
    {
        string? parent = GetParentPath(CurrentPath);
        if (!string.IsNullOrEmpty(parent))
            NavigateTo(parent);
    }

    [RelayCommand]
    private void GoRoot()
    {
        if (string.IsNullOrEmpty(CurrentPath)) return;
        string? root = Path.GetPathRoot(CurrentPath);
        if (!string.IsNullOrEmpty(root))
            NavigateTo(root);
    }

    [RelayCommand]
    private void Refresh()
    {
        if (!string.IsNullOrEmpty(CurrentPath))
        {
            _ = RefreshDrivesAsync();
            NavigateTo(CurrentPath, recordHistory: false);
        }
    }

    [RelayCommand]
    private void CommitEditablePath()
    {
        IsEditingPath = false;
        if (!string.IsNullOrWhiteSpace(EditablePathText))
            NavigateTo(EditablePathText.Trim());
        else
            EditablePathText = CurrentPath;
    }

    [RelayCommand]
    private void CancelEditablePath()
    {
        IsEditingPath = false;
        EditablePathText = CurrentPath;
    }

    [RelayCommand]
    private void BeginEditPath()
    {
        EditablePathText = CurrentPath;
        IsEditingPath = true;
    }

    [RelayCommand]
    private void ToggleBookmarksPanel()
    {
        bool next = !IsBookmarksPanelOpen;
        IsBookmarksPanelOpen = next;
        if (next && !IsSidebarOpen)
            IsSidebarOpen = true;
    }

    [RelayCommand]
    private void OpenBookmarkCurrentDialog()
    {
        if (string.IsNullOrEmpty(CurrentPath)) return;
        OpenBookmarkDialogForPath(CurrentPath);
    }

    [RelayCommand]
    private void BookmarkFolder(ExplorerFolderItemViewModel? folder)
    {
        if (folder is null || folder.IsParentEntry || string.IsNullOrEmpty(folder.FullPath)) return;
        OpenBookmarkDialogForPath(folder.FullPath);
    }

    [RelayCommand]
    private void OpenFolder(ExplorerFolderItemViewModel? folder)
    {
        if (folder is not null)
            NavigateTo(folder.FullPath);
    }

    [RelayCommand]
    private void ShowFolderInOs(ExplorerFolderItemViewModel? folder)
    {
        if (folder is not null && Directory.Exists(folder.FullPath))
            PlatformService.ShowInFolder(folder.FullPath);
    }

    [RelayCommand]
    private void CopyFolderPath(ExplorerFolderItemViewModel? folder)
    {
        if (folder is not null && !string.IsNullOrEmpty(folder.FullPath))
            CopyTextRequested?.Invoke(folder.FullPath);
    }

    [RelayCommand]
    private void SendFolderToBatchExport(ExplorerFolderItemViewModel? folder)
    {
        if (folder is null || folder.IsParentEntry || !Directory.Exists(folder.FullPath)) return;
        SendFoldersToBatchExportRequested?.Invoke([folder.FullPath]);
    }

    private void OpenBookmarkDialogForPath(string folderPath)
    {
        var existing = Bookmarks.FirstOrDefault(b => string.Equals(b.FolderPath, folderPath, StringComparison.OrdinalIgnoreCase));
        _editingBookmarkId = existing?.Id;
        _bookmarkTargetPath = folderPath;
        BookmarkDialogTitle = Path.GetFileName(folderPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (string.IsNullOrWhiteSpace(BookmarkDialogTitle)) BookmarkDialogTitle = folderPath;
        BookmarkCommentInput = existing?.Comment ?? "";
        IsBookmarkDialogOpen = true;
    }

    [RelayCommand]
    private void OpenEditBookmarkDialog(ExplorerBookmarkItemViewModel? item)
    {
        if (item is null) return;
        _editingBookmarkId = item.Id;
        _bookmarkTargetPath = item.FolderPath;
        BookmarkDialogTitle = item.FolderName;
        BookmarkCommentInput = item.Comment;
        IsBookmarkDialogOpen = true;
    }

    [RelayCommand]
    private void SaveBookmarkDialog()
    {
        IsBookmarkDialogOpen = false;
        string target = !string.IsNullOrEmpty(_bookmarkTargetPath) ? _bookmarkTargetPath : CurrentPath;
        if (_editingBookmarkId.HasValue)
            _explorerRepo.UpdateBookmarkComment(_editingBookmarkId.Value, BookmarkCommentInput.Trim());
        else if (!string.IsNullOrEmpty(target))
            _explorerRepo.UpsertBookmark(target, BookmarkCommentInput.Trim());

        _editingBookmarkId = null;
        _bookmarkTargetPath = null;
        RefreshBookmarks();
        BookmarksChanged?.Invoke();
    }

    [RelayCommand]
    private void CancelBookmarkDialog()
    {
        IsBookmarkDialogOpen = false;
        _editingBookmarkId = null;
        _bookmarkTargetPath = null;
    }

    [RelayCommand]
    private void DeleteBookmark(ExplorerBookmarkItemViewModel? item)
    {
        if (item is null) return;
        _explorerRepo.DeleteBookmark(item.Id);
        RefreshBookmarks();
        BookmarksChanged?.Invoke();
    }

    public void OpenBookmark(ExplorerBookmarkItemViewModel item)
    {
        if (Directory.Exists(item.FolderPath))
        {
            NavigateTo(item.FolderPath);
            return;
        }

        _pendingMissingBookmark = item;
        MissingBookmarkPromptText = _loc.Translate("explorer.missingBookmarkPrompt", ("path", item.FolderPath));
        IsMissingBookmarkDialogOpen = true;
    }

    [RelayCommand]
    private void ConfirmDeleteMissingBookmark()
    {
        IsMissingBookmarkDialogOpen = false;
        var bm = _pendingMissingBookmark;
        _pendingMissingBookmark = null;
        if (bm is null) return;

        _explorerRepo.DeleteBookmark(bm.Id);
        _explorerRepo.DeleteCoversInFolder(bm.FolderPath);
        RefreshBookmarks();
        BookmarksChanged?.Invoke();
    }

    [RelayCommand]
    private void CancelDeleteMissingBookmark()
    {
        IsMissingBookmarkDialogOpen = false;
        _pendingMissingBookmark = null;
    }

    [RelayCommand]
    public void OpenSelectedFiles()
    {
        var selected = GetSelectedFiles();
        foreach (var f in selected)
            FileOpenRequested?.Invoke(f.FilePath);
    }

    public void OpenFile(ExplorerFileItemViewModel? item)
    {
        if (item is not null)
            FileOpenRequested?.Invoke(item.FilePath);
    }

    [RelayCommand]
    public Task AddSelectedToLibraryAsync() => AddSelectedToLibraryInCollectionAsync(null);

    public Task AddSelectedToLibraryInCollectionAsync(long? collectionId)
        => AddFilesToLibraryAsync(GetSelectedFiles(), collectionId);

    private async Task AddFilesToLibraryAsync(IReadOnlyList<ExplorerFileItemViewModel> items, long? collectionId)
    {
        if (items.Count == 0) return;

        var defaults = ComicImageSettings.FromDefaults(_settings);
        var addedItems = new List<ExplorerFileItemViewModel>();
        var addedPaths = new List<string>();
        int failed = 0;

        try
        {
            foreach (var item in items)
            {
                bool exists;
                try { exists = await Task.Run(() => File.Exists(item.FilePath)); }
                catch (Exception ex)
                {
                    failed++;
                    _log?.Warn("Explorer", $"No se pudo comprobar '{item.FilePath}'", ex);
                    continue;
                }
                if (!exists) continue;

                try
                {
                    bool added;
                    if (ExplorerCoverService.IsEbookFileForExplorer(item.FilePath))
                    {
                        await AddEbookToLibraryAsync(item, defaults);
                        added = true;
                    }
                    else
                    {
                        added = await AddComicToLibraryAsync(item, defaults);
                    }

                    if (added)
                    {
                        addedItems.Add(item);
                        addedPaths.Add(item.FilePath);
                    }
                }
                catch (Exception ex)
                {
                    failed++;
                    _log?.Warn("Explorer", $"No se pudo añadir '{item.FilePath}' a la biblioteca", ex);
                }
            }

            if (collectionId.HasValue && addedPaths.Count > 0)
            {
                await Task.Run(() => _libraryRepo.SetItemsCollection(addedPaths, collectionId.Value));
            }

            foreach (var addedItem in addedItems)
                addedItem.IsInLibrary = true;

            InvalidateLibraryCache();
            LibraryChanged?.Invoke();
            _ = RefreshQuickAccessAsync();
            ReportAddToLibraryFailures(addedPaths.Count, failed);
        }
        catch (Exception ex)
        {
            _log?.Error("Explorer", "Error al añadir archivos seleccionados a la biblioteca", ex);
            AlertRequested?.Invoke(_loc.Translate("explorer.addFailedError", ("failed", Math.Max(1, items.Count))));
        }
    }

    private void ReportAddToLibraryFailures(int addedCount, int failedCount)
    {
        if (failedCount <= 0) return;
        AlertRequested?.Invoke(addedCount > 0
            ? _loc.Translate("explorer.addPartialError", ("added", addedCount), ("failed", failedCount))
            : _loc.Translate("explorer.addFailedError", ("failed", failedCount)));
    }

    public IReadOnlyList<LibraryCollection> GetLibraryCollections()
    {
        try
        {
            return _libraryRepo.GetAllCollections();
        }
        catch (Exception ex)
        {
            _log?.Error("Explorer", "No se pudieron obtener las colecciones de la biblioteca", ex);
            AlertRequested?.Invoke(_loc.Translate("explorer.addFailedError", ("failed", 1)));
            return [];
        }
    }

    public void BeginAddFolderToNewCollection(ExplorerFolderItemViewModel? folder)
    {
        if (folder is null || folder.IsParentEntry || !Directory.Exists(folder.FullPath)) return;
        _pendingCollectionFolder = folder;
        _pendingCollectionFiles = null;
        NewCollectionNameInput = folder.Name;
        IsNewCollectionDialogOpen = true;
    }

    public void BeginAddSelectedFilesToNewCollection()
    {
        var selected = GetSelectedFiles();
        if (selected.Count == 0) return;
        _pendingCollectionFolder = null;
        _pendingCollectionFiles = selected;
        NewCollectionNameInput = selected.Count == 1 ? Path.GetFileNameWithoutExtension(selected[0].Name) : "";
        IsNewCollectionDialogOpen = true;
    }

    [RelayCommand]
    public async Task ConfirmNewCollectionDialogAsync()
    {
        string name = NewCollectionNameInput.Trim();
        if (string.IsNullOrWhiteSpace(name)) return;

        var folder = _pendingCollectionFolder;
        var files = _pendingCollectionFiles;
        IsNewCollectionDialogOpen = false;
        _pendingCollectionFolder = null;
        _pendingCollectionFiles = null;

        try
        {
            var existing = await Task.Run(() =>
                _libraryRepo.GetAllCollections().FirstOrDefault(c =>
                    c.ParentCollectionId is null &&
                    string.Equals(c.Name.Trim(), name, StringComparison.OrdinalIgnoreCase)));

            if (existing is not null)
            {
                _pendingExistingCollectionFolder = folder;
                _pendingExistingCollectionFiles = files;
                _pendingExistingCollectionId = existing.Id;
                CollectionExistsPromptText = _loc.Translate("explorer.collectionExistsPrompt", ("name", existing.Name));
                IsCollectionExistsDialogOpen = true;
                return;
            }

            var created = await Task.Run(() => _libraryRepo.CreateCollection(name));
            if (folder is not null)
                await AddFolderToLibraryAsync(folder, created.Id);
            else if (files is { Count: > 0 })
                await AddFilesToLibraryAsync(files, created.Id);
            else
                LibraryChanged?.Invoke();
        }
        catch (Exception ex)
        {
            _log?.Error("Explorer", $"Error al crear la colección '{name}'", ex);
            AlertRequested?.Invoke(_loc.Translate("explorer.addFailedError", ("failed", 1)));
        }
    }

    [RelayCommand]
    public void CancelNewCollectionDialog()
    {
        IsNewCollectionDialogOpen = false;
        _pendingCollectionFolder = null;
        _pendingCollectionFiles = null;
    }

    /// <summary>
    /// Añade una carpeta a la biblioteca creando en la raíz una colección con su nombre.
    /// Si ya existe una colección con ese nombre, pregunta al usuario si quiere usarla.
    /// </summary>
    public Task AddFolderToLibraryAsCollectionAsync(ExplorerFolderItemViewModel? folder)
        => AddFolderToCollectionInternalAsync(folder, parentCollectionId: null);

    /// <summary>
    /// Añade una carpeta creando dentro de la colección indicada una sub-colección con su nombre.
    /// Si ya existe una colección con ese nombre en ese mismo nivel, pregunta al usuario si quiere usarla.
    /// </summary>
    public Task AddFolderToCollectionAsync(ExplorerFolderItemViewModel? folder, long parentCollectionId)
        => AddFolderToCollectionInternalAsync(folder, parentCollectionId);

    private async Task AddFolderToCollectionInternalAsync(ExplorerFolderItemViewModel? folder, long? parentCollectionId)
    {
        if (folder is null || folder.IsParentEntry) return;

        try
        {
            bool exists = await Task.Run(() => Directory.Exists(folder.FullPath));
            if (!exists) return;

            string name = folder.Name.Trim();
            var existing = await Task.Run(() =>
                _libraryRepo.GetAllCollections().FirstOrDefault(c =>
                    c.ParentCollectionId == parentCollectionId &&
                    string.Equals(c.Name.Trim(), name, StringComparison.OrdinalIgnoreCase)));

            if (existing is not null)
            {
                _pendingExistingCollectionFolder = folder;
                _pendingExistingCollectionFiles = null;
                _pendingExistingCollectionId = existing.Id;
                CollectionExistsPromptText = _loc.Translate("explorer.collectionExistsPrompt", ("name", existing.Name));
                IsCollectionExistsDialogOpen = true;
                return;
            }

            var created = await Task.Run(() => _libraryRepo.CreateCollection(name, parentCollectionId));
            await AddFolderToLibraryAsync(folder, created.Id);
        }
        catch (Exception ex)
        {
            _log?.Error("Explorer", $"Error al añadir la carpeta '{folder.FullPath}' como colección", ex);
            AlertRequested?.Invoke(_loc.Translate("explorer.addFailedError", ("failed", 1)));
        }
    }

    [RelayCommand]
    public async Task ConfirmCollectionExistsDialogAsync()
    {
        var folder = _pendingExistingCollectionFolder;
        var files = _pendingExistingCollectionFiles;
        var collectionId = _pendingExistingCollectionId;
        IsCollectionExistsDialogOpen = false;
        _pendingExistingCollectionFolder = null;
        _pendingExistingCollectionFiles = null;
        _pendingExistingCollectionId = null;

        try
        {
            if (!collectionId.HasValue) return;
            if (folder is not null)
                await AddFolderToLibraryAsync(folder, collectionId.Value);
            else if (files is { Count: > 0 })
                await AddFilesToLibraryAsync(files, collectionId.Value);
        }
        catch (Exception ex)
        {
            _log?.Error("Explorer", "Error al añadir elementos a la colección existente", ex);
            AlertRequested?.Invoke(_loc.Translate("explorer.addFailedError", ("failed", 1)));
        }
    }

    [RelayCommand]
    public void CancelCollectionExistsDialog()
    {
        IsCollectionExistsDialogOpen = false;
        _pendingExistingCollectionFolder = null;
        _pendingExistingCollectionFiles = null;
        _pendingExistingCollectionId = null;
    }

    public async Task AddFolderToLibraryAsync(ExplorerFolderItemViewModel? folder, long? collectionId = null)
    {
        if (folder is null || folder.IsParentEntry) return;

        var defaults = ComicImageSettings.FromDefaults(_settings);
        var addedPaths = new List<string>();
        int failed = 0;

        try
        {
            bool dirExists = await Task.Run(() => Directory.Exists(folder.FullPath));
            if (!dirExists) return;

            int filterIdx = FilterIndex;
            List<string> matchingFiles;
            try
            {
                matchingFiles = await Task.Run(() =>
                    Directory.EnumerateFiles(folder.FullPath)
                        .Where(f => ExplorerCoverService.IsFilterMatch(f, filterIdx))
                        .OrderBy(f => Path.GetFileName(f), NaturalSortComparer.Instance)
                        .ToList());
            }
            catch (Exception ex)
            {
                _log?.Warn("Explorer", $"No se pudo leer la carpeta '{folder.FullPath}'", ex);
                AlertRequested?.Invoke(_loc.Translate("explorer.dirAccessError", ("msg", ex.Message)));
                return;
            }

            if (matchingFiles.Count > 0)
            {
                foreach (var filePath in matchingFiles)
                {
                    try
                    {
                        var fi = await Task.Run(() => new FileInfo(filePath));
                        if (!fi.Exists) continue;
                        var kind = ExplorerCoverService.ClassifyFile(filePath);
                        var tempItem = new ExplorerFileItemViewModel(
                            filePath,
                            folder.FullPath,
                            fi.Name,
                            fi.Length,
                            fi.LastWriteTimeUtc,
                            kind,
                            isInLibrary: false,
                            readingProgressPercent: 0);

                        bool added;
                        if (ExplorerCoverService.IsEbookFileForExplorer(filePath) || ComicSourceHelpers.IsEbookFile(filePath))
                        {
                            await AddEbookToLibraryAsync(tempItem, defaults);
                            added = true;
                        }
                        else
                        {
                            added = await AddComicToLibraryAsync(tempItem, defaults);
                        }

                        if (added)
                            addedPaths.Add(filePath);
                    }
                    catch (Exception ex)
                    {
                        failed++;
                        _log?.Warn("Explorer", $"No se pudo añadir '{filePath}' a la biblioteca", ex);
                    }
                }
            }
            else
            {
                bool hasLooseImages;
                try
                {
                    hasLooseImages = await Task.Run(() =>
                        Directory.EnumerateFiles(folder.FullPath)
                            .Any(ComicSourceHelpers.IsImageFile));
                }
                catch (Exception ex)
                {
                    _log?.Warn("Explorer", $"No se pudo enumerar imágenes en '{folder.FullPath}'", ex);
                    AlertRequested?.Invoke(_loc.Translate("explorer.dirAccessError", ("msg", ex.Message)));
                    return;
                }

                if (hasLooseImages)
                {
                    try
                    {
                        bool added = await Task.Run(async () =>
                        {
                            using var source = ComicSourceFactory.Open(folder.FullPath);
                            int totalPages = source.Pages.Count;
                            ComicMetadata? meta = source.Metadata;
                            if (totalPages <= 0)
                                return false;

                            byte[]? coverBytes = null;
                            var raw = await source.GetPageBytesAsync(0, CancellationToken.None).ConfigureAwait(false);
                            if (raw is { Length: > 0 })
                            {
                                using var bmp = ComicSourceHelpers.DecodeBitmap(raw);
                                if (bmp is not null)
                                    coverBytes = _imageSvc.CreateCoverJpeg(bmp, 540, 720, 85);
                            }

                            _libraryRepo.TouchOpened(folder.FullPath, totalPages, defaults, meta);
                            if (coverBytes is { Length: > 0 })
                                _libraryRepo.UpdateCoverIfMissing(folder.FullPath, coverBytes);
                            return true;
                        });

                        if (added)
                            addedPaths.Add(folder.FullPath);
                    }
                    catch (Exception ex)
                    {
                        failed++;
                        _log?.Warn("Explorer", $"No se pudo añadir la carpeta '{folder.FullPath}' a la biblioteca", ex);
                    }
                }
            }

            if (collectionId.HasValue && addedPaths.Count > 0)
            {
                await Task.Run(() => _libraryRepo.SetItemsCollection(addedPaths, collectionId.Value));
            }

            InvalidateLibraryCache();
            LibraryChanged?.Invoke();
            _ = RefreshQuickAccessAsync();
            ReportAddToLibraryFailures(addedPaths.Count, failed);
        }
        catch (Exception ex)
        {
            _log?.Error("Explorer", $"Error al añadir la carpeta '{folder.FullPath}' a la biblioteca", ex);
            AlertRequested?.Invoke(_loc.Translate("explorer.addFailedError", ("failed", Math.Max(1, failed))));
        }
    }

    private Task<bool> AddComicToLibraryAsync(ExplorerFileItemViewModel item, ComicImageSettings defaults)
    {
        return Task.Run(async () =>
        {
            byte[]? coverBytes = _explorerRepo.GetCover(item.FilePath, item.FileSize, item.ModifiedTicks);
            using var source = ComicSourceFactory.Open(item.FilePath);
            int totalPages = source.Pages.Count;
            if (totalPages <= 0)
                return false;

            ComicMetadata? meta = source.Metadata;
            if (coverBytes is null)
            {
                var raw = await source.GetPageBytesAsync(0, CancellationToken.None).ConfigureAwait(false);
                if (raw is { Length: > 0 })
                {
                    using var bmp = ComicSourceHelpers.DecodeBitmap(raw);
                    if (bmp is not null)
                        coverBytes = _imageSvc.CreateCoverJpeg(bmp, 540, 720, 85);
                }
            }

            _libraryRepo.TouchOpened(item.FilePath, totalPages, defaults, meta);
            if (coverBytes is { Length: > 0 })
                _libraryRepo.UpdateCoverIfMissing(item.FilePath, coverBytes);
            return true;
        });
    }

    private Task AddEbookToLibraryAsync(ExplorerFileItemViewModel item, ComicImageSettings defaults)
    {
        return Task.Run(() =>
        {
            byte[]? coverBytes = _explorerRepo.GetCover(item.FilePath, item.FileSize, item.ModifiedTicks);
            using var book = EpubBook.OpenDocument(item.FilePath);
            int totalChapters = book.Chapters.Count;
            ComicMetadata? meta = book.Metadata;
            coverBytes ??= book.GetOrRenderCoverBytes();

            _libraryRepo.TouchOpened(item.FilePath, Math.Max(1, totalChapters), defaults, meta);
            if (coverBytes is { Length: > 0 })
                _libraryRepo.UpdateCoverIfMissing(item.FilePath, coverBytes);
        });
    }

    [RelayCommand]
    public void SendSelectedToBatchExport()
    {
        var paths = GetSelectedFiles()
            .Where(f => f.Kind is ExplorerFileKind.Comic or ExplorerFileKind.Pdf)
            .Select(f => f.FilePath)
            .ToList();
        if (paths.Count > 0)
            SendToBatchExportRequested?.Invoke(paths);
    }

    [RelayCommand]
    private void ShowSelectedInFolder()
    {
        var first = GetSelectedFiles().FirstOrDefault();
        if (first is not null)
            PlatformService.ShowInFolder(first.FilePath);
    }

    [RelayCommand]
    private void CopySelectedPaths()
    {
        var paths = GetSelectedFiles().Select(f => f.FilePath).ToList();
        if (paths.Count > 0)
            CopyTextRequested?.Invoke(string.Join(Environment.NewLine, paths));
    }

    [RelayCommand]
    private void ShowSelectedProperties()
    {
        var selected = GetSelectedFiles();
        if (selected.Count == 0) return;

        if (selected.Count == 1)
        {
            var f = selected[0];
            PropertiesTitle = f.Name;
            PropertiesBody = string.Join(Environment.NewLine,
                $"{_loc["explorer.propType"]}: {f.KindLabel}",
                $"{_loc["explorer.propSize"]}: {f.FileSizeText} ({f.FileSize:N0} {_loc["explorer.propBytes"]})",
                $"{_loc["explorer.propModified"]}: {f.ModifiedText}",
                $"{_loc["explorer.propPath"]}: {f.FilePath}",
                $"{_loc["explorer.propLibrary"]}: {(f.IsInLibrary ? _loc["common.yes"] : _loc["common.no"])}");
        }
        else
        {
            long totalSize = selected.Sum(x => x.FileSize);
            PropertiesTitle = _loc.Translate("explorer.propMultiTitle", ("count", selected.Count));
            PropertiesBody = string.Join(Environment.NewLine,
                $"{_loc["explorer.propCount"]}: {selected.Count}",
                $"{_loc["explorer.propSize"]}: {ExplorerFileItemViewModel.FormatBytes(totalSize)} ({totalSize:N0} {_loc["explorer.propBytes"]})",
                $"{_loc["explorer.propPath"]}: {CurrentPath}");
        }

        IsPropertiesDialogOpen = true;
    }

    [RelayCommand]
    private void ClosePropertiesDialog() => IsPropertiesDialogOpen = false;

    private void BuildBreadcrumbs(string fullPath)
    {
        Breadcrumbs.Clear();
        string? root = Path.GetPathRoot(fullPath);
        if (string.IsNullOrEmpty(root)) return;

        Breadcrumbs.Add(new ExplorerBreadcrumbItem(FormatRootBreadcrumbLabel(root), root));
        string relative = fullPath[root.Length..].Trim(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (string.IsNullOrEmpty(relative)) return;

        string acc = root;
        foreach (var part in relative.Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar }, StringSplitOptions.RemoveEmptyEntries))
        {
            acc = Path.Combine(acc, part);
            Breadcrumbs.Add(new ExplorerBreadcrumbItem(part, acc));
        }
    }

    private void SetupWatcher(string fullPath)
    {
        if (_disposed) return;
        try
        {
            _watcherDebounce?.Stop();
            while (_pendingFsChanges.TryDequeue(out _)) { }
            _pendingChangedPaths.Clear();
            _watcherNeedsFullReload = false;

            if (_watcher is not null)
            {
                _watcher.Created -= OnFsChanged;
                _watcher.Changed -= OnFsChanged;
                _watcher.Deleted -= OnFsChanged;
                _watcher.Renamed -= OnFsChanged;
                _watcher.Error -= OnFsError;
                _watcher.Dispose();
            }

            _watcher = new FileSystemWatcher(fullPath)
            {
                IncludeSubdirectories = false,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size
            };
            _watcher.Created += OnFsChanged;
            _watcher.Changed += OnFsChanged;
            _watcher.Deleted += OnFsChanged;
            _watcher.Renamed += OnFsChanged;
            _watcher.Error += OnFsError;
            _watcher.EnableRaisingEvents = true;
        }
        catch (Exception ex)
        {
            _log?.Warn("Explorer", $"No se pudo iniciar FileSystemWatcher en '{fullPath}'", ex);
            _watcher = null;
        }
    }

    private void OnFsError(object sender, ErrorEventArgs e)
    {
        if (_disposed) return;
        _watcherNeedsFullReload = true;
        ScheduleWatcherFlush();
    }

    private void OnFsChanged(object sender, FileSystemEventArgs e)
    {
        if (_disposed) return;
        if (e.ChangeType == WatcherChangeTypes.Changed)
        {
            if (!_pendingChangedPaths.TryAdd(e.FullPath, 0))
            {
                ScheduleWatcherFlush();
                return;
            }
        }

        string? oldPath = e is RenamedEventArgs re ? re.OldFullPath : null;
        _pendingFsChanges.Enqueue(new FsWatchChange(e.ChangeType, e.FullPath, oldPath));
        if (_pendingFsChanges.Count > MaxIncrementalWatcherEvents)
            _watcherNeedsFullReload = true;
        ScheduleWatcherFlush();
    }

    private void ScheduleWatcherFlush()
    {
        if (_disposed) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (_disposed) return;
            if (_watcherDebounce is null)
            {
                _watcherDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
                _watcherDebounce.Tick += (_, _) =>
                {
                    _watcherDebounce.Stop();
                    if (_disposed) return;
                    ProcessPendingFsChanges();
                };
            }
            _watcherDebounce.Stop();
            _watcherDebounce.Start();
        });
    }

    internal void EnqueueWatcherChangeForTest(WatcherChangeTypes changeType, string fullPath, string? oldFullPath = null)
        => _pendingFsChanges.Enqueue(new FsWatchChange(changeType, fullPath, oldFullPath));

    internal void ProcessPendingFsChanges()
    {
        if (_disposed)
        {
            while (_pendingFsChanges.TryDequeue(out _)) { }
            return;
        }
        if (string.IsNullOrEmpty(CurrentPath) || !Directory.Exists(CurrentPath))
        {
            while (_pendingFsChanges.TryDequeue(out _)) { }
            _watcherNeedsFullReload = false;
            return;
        }

        if (_watcherNeedsFullReload)
        {
            while (_pendingFsChanges.TryDequeue(out _)) { }
            _pendingChangedPaths.Clear();
            _watcherNeedsFullReload = false;
            LoadDirectoryContents(CurrentPath);
            return;
        }

        _pendingChangedPaths.Clear();
        var batch = new List<FsWatchChange>();
        while (_pendingFsChanges.TryDequeue(out var change))
            batch.Add(change);
        if (batch.Count == 0) return;

        string dirNorm = NormalizeDirPath(CurrentPath);
        bool filesChanged = false;
        bool foldersChanged = false;
        var newlyAddedFiles = new Dictionary<string, ExplorerFileItemViewModel>(StringComparer.OrdinalIgnoreCase);
        var handledAddedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, LibraryEntry>? libMap = null;
        HashSet<string>? bookmarkedSet = null;

        bool IsDirectChild(string? candidatePath)
        {
            if (string.IsNullOrWhiteSpace(candidatePath)) return false;
            string? parent = GetParentPath(candidatePath);
            return !string.IsNullOrEmpty(parent) &&
                   string.Equals(NormalizeDirPath(parent), dirNorm, StringComparison.OrdinalIgnoreCase);
        }

        // LIB-05: descartar eventos rezagados que no pertenecen a CurrentPath.
        batch.RemoveAll(c => !IsDirectChild(c.FullPath) && !IsDirectChild(c.OldFullPath));
        if (batch.Count == 0) return;

        void RemovePath(string path)
        {
            newlyAddedFiles.Remove(path);
            var existingFile = _allFilesInDir.FirstOrDefault(f => string.Equals(f.FilePath, path, StringComparison.OrdinalIgnoreCase));
            if (existingFile is not null)
            {
                _allFilesInDir.Remove(existingFile);
                if (existingFile.CoverImage is { } bmp)
                    DisposeBitmapsDelayed([bmp]);
                filesChanged = true;
            }

            var existingFolder = Folders.FirstOrDefault(f => !f.IsParentEntry && string.Equals(f.FullPath, path, StringComparison.OrdinalIgnoreCase));
            if (existingFolder is not null)
            {
                Folders.Remove(existingFolder);
                if (existingFolder.PreviewCovers.Count > 0)
                    DisposeBitmapsDelayed(existingFolder.PreviewCovers.ToList());
                foldersChanged = true;
            }
        }

        void AddOrUpdatePath(string path, bool isContentChange)
        {
            if (Directory.Exists(path))
            {
                if (isContentChange)
                    return; // Ignore folder metadata Changed events to avoid wiping previews (EXPL-10).

                try
                {
                    var di = new DirectoryInfo(path);
                    if (di.Attributes.HasFlag(FileAttributes.System)) return;

                    var oldFolder = Folders.FirstOrDefault(f => !f.IsParentEntry && string.Equals(f.FullPath, path, StringComparison.OrdinalIgnoreCase));
                    if (oldFolder is not null)
                    {
                        Folders.Remove(oldFolder);
                        if (oldFolder.PreviewCovers.Count > 0)
                            DisposeBitmapsDelayed(oldFolder.PreviewCovers.ToList());
                    }

                    bookmarkedSet ??= Bookmarks.Select(b => b.FolderPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
                    var newFolder = new ExplorerFolderItemViewModel(
                        di.FullName,
                        di.Name,
                        di.LastWriteTimeUtc,
                        bookmarkedSet.Contains(di.FullName));

                    int insertIdx = Folders.Count > 0 && Folders[0].IsParentEntry ? 1 : 0;
                    while (insertIdx < Folders.Count && NaturalSortComparer.Instance.Compare(Folders[insertIdx].Name, newFolder.Name) < 0)
                        insertIdx++;
                    Folders.Insert(insertIdx, newFolder);
                    foldersChanged = true;
                }
                catch (Exception ex)
                {
                    _log?.Warn("Explorer", $"Error al actualizar carpeta '{path}' desde watcher", ex);
                }
                return;
            }

            if (!File.Exists(path) || !ExplorerCoverService.IsFilterMatch(path, FilterIndex))
                return;

            try
            {
                var fi = new FileInfo(path);
                if (!fi.Exists) return;

                var oldFile = _allFilesInDir.FirstOrDefault(f => string.Equals(f.FilePath, path, StringComparison.OrdinalIgnoreCase));
                bool wasSelected = oldFile?.IsSelected == true;
                if (isContentChange && oldFile is not null &&
                    oldFile.FileSize == fi.Length &&
                    oldFile.ModifiedTicks == fi.LastWriteTimeUtc.Ticks &&
                    oldFile.CoverImage is not null)
                {
                    return;
                }

                if (oldFile is not null)
                {
                    _allFilesInDir.Remove(oldFile);
                    if (oldFile.CoverImage is { } bmp)
                        DisposeBitmapsDelayed([bmp]);
                }

                libMap ??= GetLibrarySnapshot().Map;
                bool inLib = libMap.TryGetValue(fi.FullName, out var entry);
                int pct = inLib ? ComputeReadingProgressPercent(entry) : 0;

                var newItem = new ExplorerFileItemViewModel(
                    fi.FullName,
                    dirNorm,
                    fi.Name,
                    fi.Length,
                    fi.LastWriteTimeUtc,
                    ExplorerCoverService.ClassifyFile(fi.FullName),
                    inLib,
                    pct)
                {
                    IsSelected = wasSelected
                };
                _allFilesInDir.Add(newItem);
                newlyAddedFiles[newItem.FilePath] = newItem;
                filesChanged = true;
            }
            catch (Exception ex)
            {
                _log?.Warn("Explorer", $"Error al actualizar archivo '{path}' desde watcher", ex);
            }
        }

        foreach (var ch in batch)
        {
            if (ch.ChangeType == WatcherChangeTypes.Renamed)
            {
                if (IsDirectChild(ch.OldFullPath)) RemovePath(ch.OldFullPath!);
                if (IsDirectChild(ch.FullPath)) AddOrUpdatePath(ch.FullPath, isContentChange: false);
            }
            else if (ch.ChangeType == WatcherChangeTypes.Deleted)
            {
                if (IsDirectChild(ch.FullPath)) RemovePath(ch.FullPath);
            }
            else if (ch.ChangeType == WatcherChangeTypes.Created)
            {
                if (IsDirectChild(ch.FullPath))
                {
                    handledAddedPaths.Add(ch.FullPath);
                    AddOrUpdatePath(ch.FullPath, isContentChange: false);
                }
            }
            else if (ch.ChangeType == WatcherChangeTypes.Changed)
            {
                if (IsDirectChild(ch.FullPath) && !handledAddedPaths.Contains(ch.FullPath))
                    AddOrUpdatePath(ch.FullPath, isContentChange: true);
            }
        }

        if (!filesChanged && !foldersChanged)
            return;

        if (filesChanged && foldersChanged)
        {
            HasFolders = Folders.Count > 0;
            ApplyFileFilterAndSort(rebuildDisplay: false);
            ApplyFolderFilter();
        }
        else if (filesChanged)
        {
            ApplyFileFilterAndSort();
        }
        else
        {
            HasFolders = Folders.Count > 0;
            ApplyFolderFilter();
        }

        if (AutoLoadIncrementalCovers && newlyAddedFiles.Count > 0)
        {
            var cts = _incrementalCoverCts;
            if (cts is null || cts.IsCancellationRequested)
            {
                cts = new CancellationTokenSource();
                _incrementalCoverCts = cts;
            }
            var ct = cts.Token;

            foreach (var item in newlyAddedFiles.Values)
                _ = LoadSingleIncrementalCoverAsync(item, ct);
        }
    }

    private async Task LoadSingleIncrementalCoverAsync(ExplorerFileItemViewModel item, CancellationToken ct)
    {
        if (_disposed || ct.IsCancellationRequested || !_allFilesInDir.Contains(item)) return;
        item.CoverQueuedOrLoaded = true;

        bool acquired = false;
        try
        {
            await _incrementalCoverSemaphore.WaitAsync(ct).ConfigureAwait(false);
            acquired = true;

            if (_disposed || ct.IsCancellationRequested || !_allFilesInDir.Contains(item))
                return;

            byte[]? cached = await Task.Run(() =>
                _explorerRepo.GetCover(item.FilePath, item.FileSize, item.ModifiedTicks), ct).ConfigureAwait(false);
            byte[]? jpg = cached;
            if (jpg is not { Length: > 0 })
            {
                jpg = await _coverService.ExtractCoverJpegAsync(item.FilePath, ct).ConfigureAwait(false);
                if (jpg is { Length: > 0 } && !ct.IsCancellationRequested)
                    _explorerRepo.UpsertCover(item.FilePath, item.FolderPath, item.FileSize, item.ModifiedTicks, jpg);
            }

            if (jpg is not { Length: > 0 } || ct.IsCancellationRequested) return;
            var bmp = DecodeUiBitmap(jpg);
            if (bmp is null) return;

            Dispatcher.UIThread.Post(() =>
            {
                if (_disposed || ct.IsCancellationRequested || !_allFilesInDir.Contains(item))
                {
                    bmp.Dispose();
                    return;
                }
                item.CoverImage = bmp;
            });
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
        catch (Exception ex)
        {
            _log?.Warn("ExplorerCover", $"No se pudo cargar la portada incremental de '{item.FilePath}'", ex);
        }
        finally
        {
            if (acquired)
            {
                try { _incrementalCoverSemaphore.Release(); }
                catch (ObjectDisposedException) { }
            }
            item.CoverLoadedOrAttempted = true;
        }
    }

    private void UpdateNavCanExecute()
    {
        OnPropertyChanged(nameof(CanGoBack));
        OnPropertyChanged(nameof(CanGoForward));
        OnPropertyChanged(nameof(CanGoUp));
        OnPropertyChanged(nameof(CanGoRoot));
    }

    private string ResolveInitialDirectory()
    {
        if (!string.IsNullOrWhiteSpace(_settings.ExplorerLastFolder) && Directory.Exists(_settings.ExplorerLastFolder))
            return _settings.ExplorerLastFolder;

        string docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        if (!string.IsNullOrWhiteSpace(docs) && Directory.Exists(docs))
            return docs;

        string? firstDrive = Drives.FirstOrDefault();
        if (!string.IsNullOrEmpty(firstDrive) && Directory.Exists(firstDrive))
            return firstDrive;

        return Environment.CurrentDirectory;
    }

    private static string? GetParentPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try { return Directory.GetParent(path)?.FullName; }
        catch { return null; }
    }

    private static string NormalizeDirPath(string path)
    {
        string full = Path.GetFullPath(path);
        string? root = Path.GetPathRoot(full);
        if (!string.Equals(full, root, StringComparison.OrdinalIgnoreCase))
            full = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return full;
    }

    internal static string FormatRootBreadcrumbLabel(string root)
    {
        string trimmed = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return string.IsNullOrEmpty(trimmed) ? root : trimmed;
    }

    private void LoadDriveLastPaths()
    {
        try
        {
            if (string.IsNullOrWhiteSpace(_settings.ExplorerDrivePathsJson))
                return;
            var dict = JsonSerializer.Deserialize<Dictionary<string, string>>(_settings.ExplorerDrivePathsJson);
            if (dict is null) return;
            foreach (var kv in dict)
                _driveLastPaths[kv.Key] = kv.Value;
        }
        catch (Exception ex)
        {
            _log?.Warn("Explorer", "No se pudo deserializar ExplorerDrivePathsJson", ex);
        }
    }

    private void SaveDriveLastPaths()
    {
        try
        {
            string json = JsonSerializer.Serialize(_driveLastPaths);
            _settings.ExplorerDrivePathsJson = json;
            _settingsRepo.Set(nameof(AppSettings.ExplorerDrivePathsJson), json);
        }
        catch (Exception ex)
        {
            _log?.Warn("Explorer", "No se pudo guardar ExplorerDrivePathsJson", ex);
        }
    }

    public void Dispose()
    {
        _disposed = true;
        _loc.PropertyChanged -= _onLocChanged;
        _searchDebounce?.Stop();
        _watcherDebounce?.Stop();
        if (_watcher is not null)
        {
            _watcher.Created -= OnFsChanged;
            _watcher.Changed -= OnFsChanged;
            _watcher.Deleted -= OnFsChanged;
            _watcher.Renamed -= OnFsChanged;
            _watcher.Error -= OnFsError;
            _watcher.Dispose();
            _watcher = null;
        }
        CancelCoverLoading();
        CancelFolderPreviewsLoading();

        var oldFiles = _allFilesInDir.ToList();
        var oldFolders = Folders.ToList();
        var oldFolderBitmaps = new List<Bitmap>();
        foreach (var f in oldFolders)
        {
            if (f.PreviewCovers.Count == 0) continue;
            oldFolderBitmaps.AddRange(f.PreviewCovers);
            f.PreviewCovers.Clear();
        }

        _allFilesInDir.Clear();
        Files.Clear();
        Folders.Clear();
        FilteredFolders.Clear();
        HasFilteredFolders = false;
        DisplayItems = [];
        HasDisplayItems = false;

        foreach (var item in oldFiles)
            item.CoverImage = null;
        DisposeBitmapsDelayed(oldFolderBitmaps);
    }
}
