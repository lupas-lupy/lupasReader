using System.Collections.ObjectModel;
using System.ComponentModel;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LupasReader.Data;
using LupasReader.Models;
using LupasReader.Services;
using LupasReader.Services.Sources;

namespace LupasReader.ViewModels;

public sealed partial class LibraryTagChoiceViewModel : ViewModelBase
{
    public string Name { get; }
    public bool IsThreeState { get; }
    [ObservableProperty] private bool? _isChecked;

    public LibraryTagChoiceViewModel(string name, bool? isChecked, bool isThreeState = false)
    {
        Name = name;
        _isChecked = isChecked;
        IsThreeState = isThreeState;
    }
}

public sealed partial class LibraryCoverPickerItemViewModel : ViewModelBase
{
    public const int ThumbnailDecodeWidth = 210;
    private static readonly SemaphoreSlim DecodeGate = new(4, 4);

    public string FilePath { get; }
    public string Title { get; }

    private Bitmap? _coverImage;
    private bool _coverLoadStarted;
    private volatile bool _detached;
    private readonly Func<byte[]?> _coverFetcher;
    private readonly LogService? _log;

    public Bitmap? CoverImage
    {
        get
        {
            if (!_coverLoadStarted && !_detached)
            {
                _coverLoadStarted = true;
                _ = LoadCoverAsync(_coverFetcher);
            }
            return _coverImage;
        }
        internal set
        {
            if (ReferenceEquals(_coverImage, value)) return;
            _coverImage = value;
            OnPropertyChanged();
        }
    }

    public LibraryCoverPickerItemViewModel(
        string filePath,
        string title,
        Func<byte[]?> coverFetcher,
        LogService? log)
    {
        FilePath = filePath;
        Title = title;
        _coverFetcher = coverFetcher;
        _log = log;
    }

    internal void MarkDetached() => _detached = true;

    internal void DisposeCover()
    {
        _detached = true;
        if (_coverImage is { } bmp)
        {
            _coverImage = null;
            OnPropertyChanged(nameof(CoverImage));
            bmp.Dispose();
        }
    }

    private async Task LoadCoverAsync(Func<byte[]?> coverFetcher)
    {
        if (_detached) return;

        await DecodeGate.WaitAsync();
        try
        {
            if (_detached) return;
            var bmp = await Task.Run(() =>
            {
                if (_detached) return null;
                var bytes = coverFetcher();
                if (_detached || bytes is not { Length: > 0 }) return null;
                using var ms = new MemoryStream(bytes);
                return Bitmap.DecodeToWidth(ms, ThumbnailDecodeWidth);
            });
            if (bmp is null) return;
            if (_detached)
            {
                bmp.Dispose();
                return;
            }
            Dispatcher.UIThread.Post(() =>
            {
                if (_detached) { bmp.Dispose(); return; }
                CoverImage = bmp;
            });
        }
        catch (Exception ex)
        {
            _log?.Warn("LibraryCover", $"No se pudo decodificar la portada de '{Title}'", ex);
        }
        finally
        {
            DecodeGate.Release();
        }
    }
}

public sealed record LibraryBreadcrumbItem(long? CollectionId, string Label);

public sealed record HierarchicalCollectionOption(LibraryCollection Collection, int Depth, string DisplayLabel);

public sealed record LibraryDropMoveResult(int MovedFiles, int MovedCollections, int FailedCollections);

public sealed partial class LibraryCollectionCardViewModel : ViewModelBase
{
    public long Id { get; }
    public string Name { get; }
    public long? ParentCollectionId { get; }
    public int SubCollectionCount { get; }
    public int ItemCount { get; }
    public string CountLabel { get; }
    public bool HasCustomCover { get; }

    private readonly Func<byte[]?>? _customCoverFetcher;
    private readonly Func<IReadOnlyList<byte[]>>? _autoPreviewFetcher;
    private bool _coverLoadStarted;

    private Bitmap? _customCoverImage;
    public Bitmap? CustomCoverImage
    {
        get
        {
            EnsureCoversRequested();
            return _customCoverImage;
        }
        internal set
        {
            if (ReferenceEquals(_customCoverImage, value)) return;
            _customCoverImage = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasCustomCoverImage));
            OnPropertyChanged(nameof(ShowCollage));
            OnPropertyChanged(nameof(ShowFallbackIcon));
        }
    }

    private readonly ObservableCollection<Bitmap> _previewCovers = [];
    public ObservableCollection<Bitmap> PreviewCovers
    {
        get
        {
            EnsureCoversRequested();
            return _previewCovers;
        }
    }

    [ObservableProperty] private bool _isSelected;
    [ObservableProperty] private bool _isDragging;
    [ObservableProperty] private bool _isDropTarget;
    public bool HasCustomCoverImage
    {
        get
        {
            EnsureCoversRequested();
            return _customCoverImage is not null;
        }
    }
    public bool HasPreviewCovers => _previewCovers.Count > 0;
    public bool ShowCollage
    {
        get
        {
            EnsureCoversRequested();
            return _customCoverImage is null && HasPreviewCovers;
        }
    }
    public bool ShowFallbackIcon
    {
        get
        {
            EnsureCoversRequested();
            return _customCoverImage is null && !HasPreviewCovers;
        }
    }

    internal static readonly SemaphoreSlim LibraryCoverDecodeGate = new(5, 5);

    private readonly Action<long> _openAction;
    private readonly Action<long> _pickCoverFileAction;
    private readonly LogService _log;

    public LibraryCollectionCardViewModel(
        LibraryCollection collection,
        int subCollectionCount,
        int totalItemCount,
        Func<IReadOnlyList<byte[]>>? autoPreviewFetcher,
        Func<byte[]?>? customCoverFetcher,
        LocalizationService loc,
        LogService log,
        Action<long> openAction,
        Action<long> pickCoverFileAction)
    {
        Id = collection.Id;
        Name = collection.Name;
        ParentCollectionId = collection.ParentCollectionId;
        SubCollectionCount = subCollectionCount;
        ItemCount = totalItemCount;
        _log = log;

        string subLabel = subCollectionCount == 1
            ? loc["library.collectionSubCountOne"]
            : loc.Translate("library.collectionSubCount", ("count", subCollectionCount));
        string itemLabel = totalItemCount == 1
            ? loc["library.collectionCountOne"]
            : loc.Translate("library.collectionCount", ("count", totalItemCount));

        CountLabel = subCollectionCount > 0 && totalItemCount > 0
            ? $"{subLabel} · {itemLabel}"
            : subCollectionCount > 0
                ? subLabel
                : itemLabel;

        _customCoverFetcher = customCoverFetcher;
        _autoPreviewFetcher = autoPreviewFetcher;
        HasCustomCover = collection.HasCustomCover;

        _openAction = openAction;
        _pickCoverFileAction = pickCoverFileAction;

        _previewCovers.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(HasPreviewCovers));
            OnPropertyChanged(nameof(ShowCollage));
            OnPropertyChanged(nameof(ShowFallbackIcon));
        };
    }

    private volatile bool _detached;

    internal bool HasStartedCoverLoad => _coverLoadStarted;

    private void EnsureCoversRequested()
    {
        if (_coverLoadStarted || _detached) return;
        _coverLoadStarted = true;

        if (HasCustomCover && _customCoverFetcher is not null)
            _ = LoadCustomCoverAsync();
        else if (_autoPreviewFetcher is not null)
            _ = LoadAutoPreviewCoversAsync(_autoPreviewFetcher);
    }

    /// <summary>PERF-06: el BLOB de portada se lee bajo demanda en background
    /// (nunca en el hilo UI ni en el listado de colecciones).</summary>
    private async Task LoadCustomCoverAsync()
    {
        if (_detached) return;
        byte[]? bytes;
        try
        {
            bytes = await Task.Run(() => _detached ? null : _customCoverFetcher!());
        }
        catch (Exception ex)
        {
            _log.Warn("LibraryCover", $"No se pudo leer la portada de la colección '{Name}'", ex);
            return;
        }
        if (_detached || bytes is not { Length: > 0 }) return;
        await DecodeCustomCoverAsync(bytes);
    }

    /// <summary>Marca la tarjeta como retirada de la vista (rebuild). Los
    /// decodificados asíncronos en vuelo liberarán su bitmap ellos mismos.</summary>
    internal void MarkDetached() => _detached = true;

    internal void DisposeCovers()
    {
        _detached = true;
        if (_customCoverImage is { } custom)
        {
            _customCoverImage = null;
            OnPropertyChanged(nameof(CustomCoverImage));
            OnPropertyChanged(nameof(HasCustomCoverImage));
            OnPropertyChanged(nameof(ShowCollage));
            OnPropertyChanged(nameof(ShowFallbackIcon));
            custom.Dispose();
        }
        if (_previewCovers.Count > 0)
        {
            var copy = _previewCovers.ToList();
            _previewCovers.Clear();
            foreach (var bmp in copy)
                bmp.Dispose();
        }
    }

    private async Task DecodeCustomCoverAsync(byte[] bytes)
    {
        if (_detached) return;
        await LibraryCoverDecodeGate.WaitAsync();
        try
        {
            if (_detached) return;
            var bmp = await Task.Run(() =>
            {
                if (_detached) return null;
                using var ms = new MemoryStream(bytes);
                return Bitmap.DecodeToWidth(ms, 600);
            });
            if (bmp is null) return;
            if (_detached) { bmp.Dispose(); return; }
            Dispatcher.UIThread.Post(() =>
            {
                if (_detached) { bmp.Dispose(); return; }
                CustomCoverImage = bmp;
            });
        }
        catch (Exception ex)
        {
            _log.Warn("LibraryCover", $"No se pudo decodificar la portada de la colección '{Name}'", ex);
        }
        finally
        {
            LibraryCoverDecodeGate.Release();
        }
    }

    private async Task LoadAutoPreviewCoversAsync(Func<IReadOnlyList<byte[]>> fetcher)
    {
        if (_detached) return;
        IReadOnlyList<byte[]> coverList;
        await LibraryCoverDecodeGate.WaitAsync();
        try
        {
            if (_detached) return;
            coverList = await Task.Run(() => _detached ? [] : fetcher());
        }
        catch (Exception ex)
        {
            _log.Warn("LibraryCover", $"No se pudieron cargar las portadas de la colección '{Name}'", ex);
            return;
        }
        finally
        {
            LibraryCoverDecodeGate.Release();
        }

        foreach (var bytes in coverList.Take(4))
        {
            if (_detached) break;
            if (bytes is not { Length: > 0 }) continue;
            await LibraryCoverDecodeGate.WaitAsync();
            try
            {
                if (_detached) break;
                var bmp = await Task.Run(() =>
                {
                    if (_detached) return null;
                    using var ms = new MemoryStream(bytes);
                    return Bitmap.DecodeToWidth(ms, 260);
                });
                if (bmp is null) continue;
                if (_detached) { bmp.Dispose(); break; }
                Dispatcher.UIThread.Post(() =>
                {
                    if (_detached) { bmp.Dispose(); return; }
                    _previewCovers.Add(bmp);
                });
            }
            catch (Exception ex)
            {
                _log.Warn("LibraryCover", $"No se pudo decodificar una portada del collage de '{Name}'", ex);
            }
            finally
            {
                LibraryCoverDecodeGate.Release();
            }
        }
    }

    [RelayCommand] private void Open() => _openAction(Id);
    [RelayCommand] private void PickCoverFromFile() => _pickCoverFileAction(Id);
}

public sealed partial class LibraryCardViewModel : ViewModelBase
{
    public string FilePath { get; }
    public string Title { get; }
    public string Subtitle { get; }
    public bool HasSubtitle => !string.IsNullOrEmpty(Subtitle);
    public string CardToolTip { get; }
    public int ProgressPercent { get; }
    public string ProgressLabel { get; }
    [ObservableProperty] private bool _isFavorite;
    public LibraryReadingState ReadingState { get; }
    public long? CollectionId { get; }
    public IReadOnlyList<string> Tags { get; }
    public bool HasTags => Tags.Count > 0;
    public string TagsSummary => Tags.Count == 0
        ? ""
        : string.Join(" · ", Tags.Take(3)) + (Tags.Count > 3 ? $" +{Tags.Count - 3}" : "");

    [ObservableProperty] private bool _isSelected;
    [ObservableProperty] private bool _isDragging;

    private Bitmap? _coverImage;
    private bool _coverLoadStarted;
    private readonly bool _hasCover;
    private readonly Func<byte[]?> _coverFetcher;

    /// <summary>Portada con carga diferida: el fetch y decode arrancan en el
    /// primer acceso (cuando la tarjeta se materializa), no en el constructor.
    /// Así la virtualización del grid evita decodificar tarjetas fuera de pantalla.</summary>
    public Bitmap? CoverImage
    {
        get
        {
            if (!_coverLoadStarted && _hasCover && !_detached)
            {
                _coverLoadStarted = true;
                _ = LoadCoverAsync(_coverFetcher);
            }
            return _coverImage;
        }
        internal set
        {
            if (ReferenceEquals(_coverImage, value)) return;
            _coverImage = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasCover));
            OnPropertyChanged(nameof(CoverStretch));
        }
    }
    public bool HasCover => CoverImage is not null;
    public Stretch CoverStretch => CoverImage is not null && CoverImage.PixelSize.Width > CoverImage.PixelSize.Height
        ? Stretch.Uniform
        : Stretch.UniformToFill;

    public ComicMetadata? Metadata { get; }
    public bool HasMetadata { get; }
    public bool CanSendToBatchExport => !ComicSourceHelpers.IsEbookFile(FilePath);

    private readonly Action<string> _openAction;
    private readonly Action<string> _toggleFavoriteAction;
    private readonly Action<string> _openInExplorerAction;
    private readonly Action<ComicMetadata> _showMetadataAction;
    private readonly Action<string> _removeAction;
    private readonly LogService _log;

    public LibraryCardViewModel(
        LibraryEntry entry,
        bool hasCover,
        Func<byte[]?> coverFetcher,
        LocalizationService loc,
        LogService log,
        Action<string> openAction,
        Action<string> toggleFavoriteAction,
        Action<string> openInExplorerAction,
        Action<ComicMetadata> showMetadataAction,
        Action<string> removeAction)
    {
        FilePath = entry.FilePath;
        Title = !string.IsNullOrWhiteSpace(entry.Metadata?.Title) ? entry.Metadata.Title! : entry.Title;
        Subtitle = entry.Metadata?.FormatSubtitle() ?? "";
        _isFavorite = entry.IsFavorite;
        ReadingState = entry.ReadingState;
        CollectionId = entry.CollectionId;
        Tags = entry.Tags;

        var tipParts = new List<string> { entry.FilePath };
        if (entry.Metadata is { } m)
        {
            if (!string.IsNullOrWhiteSpace(m.Writer)) tipParts.Add($"{loc["meta.writer"]}: {m.Writer}");
            if (!string.IsNullOrWhiteSpace(m.Publisher)) tipParts.Add($"{loc["meta.publisher"]}: {m.Publisher}");
            if (m.Year.HasValue) tipParts.Add($"{loc["meta.year"]}: {m.Year}");
        }
        if (entry.Tags.Count > 0)
            tipParts.Add($"{loc["library.tagsDialogTitle"]}: {string.Join(", ", entry.Tags)}");
        CardToolTip = string.Join("\n", tipParts);

        if (entry.ReadingState == LibraryReadingState.Read)
        {
            ProgressPercent = 100;
            ProgressLabel = loc["library.stateReadBadge"];
        }
        else if (entry.ReadingState == LibraryReadingState.Unread)
        {
            ProgressPercent = 0;
            ProgressLabel = loc["library.notStarted"];
        }
        else
        {
            ProgressPercent = entry.TotalPages > 0
                ? Math.Clamp((int)Math.Round(entry.CurrentPage * 100.0 / entry.TotalPages), 1, 99)
                : 0;
            ProgressLabel = ProgressPercent > 0
                ? loc.Translate("library.read", ("pct", ProgressPercent))
                : loc["library.stateReading"];
        }

        _hasCover = hasCover;
        _coverFetcher = coverFetcher;

        Metadata = entry.Metadata;
        HasMetadata = entry.Metadata?.HasMeaningfulInfo(entry.Title) == true;
        _openAction = openAction;
        _toggleFavoriteAction = toggleFavoriteAction;
        _openInExplorerAction = openInExplorerAction;
        _showMetadataAction = showMetadataAction;
        _removeAction = removeAction;
        _log = log;
    }

    private volatile bool _detached;

    /// <summary>Marca la tarjeta como retirada de la vista (rebuild). Los
    /// decodificados asíncronos en vuelo liberarán su bitmap ellos mismos.</summary>
    internal void MarkDetached() => _detached = true;

    internal void DisposeCovers()
    {
        _detached = true;
        if (_coverImage is { } bmp)
        {
            _coverImage = null;
            OnPropertyChanged(nameof(CoverImage));
            OnPropertyChanged(nameof(HasCover));
            OnPropertyChanged(nameof(CoverStretch));
            bmp.Dispose();
        }
    }

    private async Task LoadCoverAsync(Func<byte[]?> coverFetcher)
    {
        if (_detached) return;
        await LibraryCollectionCardViewModel.LibraryCoverDecodeGate.WaitAsync();
        try
        {
            if (_detached) return;
            var bmp = await Task.Run(() =>
            {
                if (_detached) return null;
                var bytes = coverFetcher();
                if (_detached || bytes is not { Length: > 0 }) return null;
                using var ms = new MemoryStream(bytes);
                return Bitmap.DecodeToWidth(ms, 600);
            });
            if (bmp is null) return;
            if (_detached) { bmp.Dispose(); return; }
            Dispatcher.UIThread.Post(() =>
            {
                if (_detached) { bmp.Dispose(); return; }
                CoverImage = bmp;
            });
        }
        catch (Exception ex)
        {
            _log.Warn("LibraryCover", $"No se pudo cargar la portada de '{FilePath}'", ex);
        }
        finally
        {
            LibraryCollectionCardViewModel.LibraryCoverDecodeGate.Release();
        }
    }

    [RelayCommand] private void Open() => _openAction(FilePath);
    [RelayCommand] private void ToggleFavorite() => _toggleFavoriteAction(FilePath);
    [RelayCommand] private void ShowMetadata() { if (Metadata is not null) _showMetadataAction(Metadata); }
    [RelayCommand] private void OpenInExplorer() => _openInExplorerAction(FilePath);
    [RelayCommand] private void ShowInFolder() => PlatformService.ShowInFolder(FilePath);
    [RelayCommand] private void Remove() => _removeAction(FilePath);
}

public sealed partial class LibraryViewModel : ViewModelBase, IDisposable
{
    public static readonly double[] ScaleSteps = [0.75, 1.0, 1.5, 2.0];

    private readonly LibraryRepository _libraryRepo;
    private readonly SettingsRepository _settingsRepo;
    private readonly AppSettings _settings;
    private readonly LocalizationService _loc;
    private readonly LogService _log;
    private readonly PropertyChangedEventHandler _onLocChanged;
    private List<LibraryEntry> _allEntries = [];
    private List<LibraryCollection> _allCollections = [];
    private HashSet<string> _coveredPaths = new(OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase
        : StringComparer.Ordinal);
    private Dictionary<long, LibraryCollection> _collectionsById = [];
    private Dictionary<long, List<LibraryCollection>> _childCollectionsByParent = [];
    private List<LibraryCollection> _rootCollections = [];
    private Dictionary<long, HashSet<long>> _descendantCollectionIds = [];
    private Dictionary<long, int> _directItemCounts = [];
    private Dictionary<long, int> _subtreeItemCounts = [];
    private Dictionary<long, List<string>> _coveredEntryPathsByCollection = [];
    private int _anchorIndex = -1;

    private long? _editingCollectionId;
    private long? _creatingParentCollectionId;
    private List<string>? _pendingCollectionMovePaths;
    private long? _pendingMoveCollectionId;
    private List<long> _deletingCollectionIds = [];
    private List<string> _editingTagPaths = [];
    private long? _pickingCoverCollectionId;
    private bool _suppressFilterRebuild;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSearchQuery))]
    private string _searchQuery = "";
    public bool HasSearchQuery => !string.IsNullOrWhiteSpace(SearchQuery);
    [ObservableProperty] private int _sortIndex = 0; // 0: Recent, 1: Name, 2: Progress
    [ObservableProperty] private int _readingStateFilterIndex = 0; // 0: All, 1: Unread, 2: Reading, 3: Read
    [ObservableProperty] private bool _favoritesOnly;
    [ObservableProperty] private int _selectedTagFilterIndex = 0; // 0: All tags, 1..N: AvailableTags[i-1]
    [ObservableProperty] private long? _currentCollectionId;
    [ObservableProperty] private string _currentCollectionName = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowCardsGrid))]
    private bool _isEmpty = true;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowCardsGrid))]
    private bool _hasNoVisibleItems;
    public bool ShowCardsGrid => !IsEmpty && !HasNoVisibleItems && !IsLibraryLoading;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowCardsGrid))]
    private bool _isLibraryLoading;
    private int _refreshGeneration;
    [ObservableProperty] private string _emptyVisibleMessage = "";
    [ObservableProperty] private int _cardScaleIndex;
    [ObservableProperty] private int _selectedCount;

    [ObservableProperty] private ComicMetadata? _selectedMetadata;
    [ObservableProperty] private bool _isMetadataOpen;

    // Modal: Crear / Renombrar colección
    [ObservableProperty] private bool _isCollectionNameDialogOpen;
    [ObservableProperty] private string _collectionNameDialogTitle = "";
    [ObservableProperty] private string _collectionNameInput = "";
    [ObservableProperty] private string _collectionNameErrorText = "";
    public bool HasCollectionNameError => !string.IsNullOrEmpty(CollectionNameErrorText);

    partial void OnCollectionNameErrorTextChanged(string value) => OnPropertyChanged(nameof(HasCollectionNameError));

    // Modal: Confirmar borrado de colección
    [ObservableProperty] private bool _isDeleteCollectionDialogOpen;
    [ObservableProperty] private string _deleteCollectionPrompt = "";

    // Modal: Gestionar etiquetas
    [ObservableProperty] private bool _isTagsDialogOpen;
    [ObservableProperty] private string _tagsDialogTitle = "";
    [ObservableProperty] private string _newTagInput = "";
    public ObservableCollection<LibraryTagChoiceViewModel> TagChoices { get; } = [];

    // Modal: Elegir portada desde un elemento de la colección
    public const int CoverPickerColumnsPerRow = 3;
    [ObservableProperty] private bool _isCoverPickerOpen;
    public ObservableCollection<LibraryCoverPickerItemViewModel> CoverPickerItems { get; } = [];
    public ObservableCollection<List<LibraryCoverPickerItemViewModel>> CoverPickerRows { get; } = [];

    public bool IsInsideCollection => CurrentCollectionId.HasValue;
    public bool HasSelection => SelectedCount > 0;
    public string SelectedCountLabel => SelectedCount > 1
        ? _loc.Translate("library.selectedCount", ("count", SelectedCount))
        : "";

    public double CardScale => ScaleSteps[Math.Clamp(CardScaleIndex, 0, ScaleSteps.Length - 1)];
    public double CardWidth => Math.Round(178.0 * CardScale);
    public double CoverHeight => Math.Round(238.0 * CardScale);
    public double CardTitleFontSize => Math.Round(13.0 * Math.Clamp(CardScale, 0.9, 1.25), 1);

    public ObservableCollection<ViewModelBase> DisplayItems { get; } = [];
    public ObservableCollection<List<ViewModelBase>> DisplayRows { get; } = [];

    // Columnas del grid: la vista la calcula según el viewport y el zoom.
    [ObservableProperty] private int _columnsPerRow = 6;
    partial void OnColumnsPerRowChanged(int value) => RebuildDisplayRows();

    private void RebuildDisplayRows()
    {
        DisplayRows.Clear();
        int cols = Math.Max(1, ColumnsPerRow);
        // PERF-05: troceado O(n) por índice (Skip(i) era O(n²) en cada rebuild).
        int n = DisplayItems.Count;
        for (int i = 0; i < n; i += cols)
        {
            int rowSize = Math.Min(cols, n - i);
            var row = new List<ViewModelBase>(rowSize);
            for (int j = 0; j < rowSize; j++)
                row.Add(DisplayItems[i + j]);
            DisplayRows.Add(row);
        }
    }

    public ObservableCollection<LibraryBreadcrumbItem> Breadcrumbs { get; } = [];
    public ObservableCollection<string> TagFilterOptions { get; } = [];
    public IReadOnlyList<LibraryCollection> Collections => _allCollections;
    public LocalizationService Loc => _loc;

    public event Action<string>? ComicOpenRequested;
    public event Action<string>? OpenInExplorerRequested;
    public event Action<string>? CopyPathRequested;
    public event Action<IReadOnlyList<string>>? SendToBatchExportRequested;
    public event Action<long>? PickCollectionCoverFileRequested;
    public event Action? CardScaleChanged;
    public event Action<string>? ToastRequested;
    public event Action? LibraryRefreshed;

    public LibraryViewModel(
        LibraryRepository libraryRepo,
        SettingsRepository settingsRepo,
        AppSettings settings,
        LocalizationService loc,
        LogService log)
    {
        _libraryRepo = libraryRepo;
        _settingsRepo = settingsRepo;
        _settings = settings;
        _loc = loc;
        _log = log;
        _cardScaleIndex = Math.Clamp(_settings.LibraryCardScaleIndex, 0, ScaleSteps.Length - 1);
        RebuildTagFilterOptions();
        _onLocChanged = (_, _) =>
        {
            if (_disposed) return;
            RebuildTagFilterOptions();
            RebuildDisplayItems();
        };
        _loc.PropertyChanged += _onLocChanged;
    }

    private bool _disposed;
    private bool _suppressScalePersist;

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _searchDebounce?.Stop();
        _loc.PropertyChanged -= _onLocChanged;
        var items = DisplayItems.ToList();
        DisplayItems.Clear();
        DisplayRows.Clear();
        foreach (var vm in items)
        {
            if (vm is LibraryCardViewModel card) card.DisposeCovers();
            else if (vm is LibraryCollectionCardViewModel col) col.DisposeCovers();
        }
        ClearCoverPickerItems();
    }

    partial void OnCardScaleIndexChanged(int value)
    {
        OnPropertyChanged(nameof(CardScale));
        OnPropertyChanged(nameof(CardWidth));
        OnPropertyChanged(nameof(CoverHeight));
        OnPropertyChanged(nameof(CardTitleFontSize));

        if (!_suppressScalePersist)
        {
            int clamped = Math.Clamp(value, 0, ScaleSteps.Length - 1);
            if (_settings.LibraryCardScaleIndex != clamped)
            {
                _settings.LibraryCardScaleIndex = clamped;
                _settingsRepo.Set(nameof(AppSettings.LibraryCardScaleIndex), clamped);
                CardScaleChanged?.Invoke();
            }
        }
    }

    partial void OnCurrentCollectionIdChanged(long? value)
    {
        OnPropertyChanged(nameof(IsInsideCollection));
        CurrentCollectionName = value.HasValue
            ? _allCollections.FirstOrDefault(c => c.Id == value.Value)?.Name ?? ""
            : "";
        RebuildBreadcrumbs();
    }

    private void RebuildBreadcrumbs()
    {
        Breadcrumbs.Clear();
        if (!CurrentCollectionId.HasValue) return;

        var chain = new List<LibraryBreadcrumbItem>();
        long? cursor = CurrentCollectionId;
        var visited = new HashSet<long>();
        while (cursor.HasValue && visited.Add(cursor.Value) && _collectionsById.TryGetValue(cursor.Value, out var col))
        {
            chain.Add(new LibraryBreadcrumbItem(col.Id, col.Name));
            cursor = col.ParentCollectionId;
        }
        chain.Reverse();
        foreach (var item in chain)
            Breadcrumbs.Add(item);
    }

    partial void OnSelectedCountChanged(int value)
    {
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(SelectedCountLabel));
    }

    public void SetCardScaleIndex(int index, bool persist = true)
    {
        int clamped = Math.Clamp(index, 0, ScaleSteps.Length - 1);
        if (!persist)
        {
            _suppressScalePersist = true;
            try
            {
                if (CardScaleIndex != clamped)
                    CardScaleIndex = clamped;
            }
            finally
            {
                _suppressScalePersist = false;
            }
            return;
        }

        if (CardScaleIndex != clamped)
            CardScaleIndex = clamped;

        if (_settings.LibraryCardScaleIndex != clamped)
        {
            _settings.LibraryCardScaleIndex = clamped;
            _settingsRepo.Set(nameof(AppSettings.LibraryCardScaleIndex), clamped);
            CardScaleChanged?.Invoke();
        }
    }

    public void StepCardScale(int delta)
    {
        if (delta == 0) return;
        int next = Math.Clamp(CardScaleIndex + (delta > 0 ? 1 : -1), 0, ScaleSteps.Length - 1);
        SetCardScaleIndex(next, persist: true);
    }

    // PERF-05: debounce del buscador (igual que el Explorador). El TextBox sigue
    // vinculando SearchQuery al instante; lo que se difiere es la reconstrucción.
    private DispatcherTimer? _searchDebounce;
    internal int SearchDebounceMs { get; set; } = 180;

    partial void OnSearchQueryChanged(string value)
    {
        if (_disposed) return;
        if (_suppressFilterRebuild)
        {
            _searchDebounce?.Stop();
            return;
        }
        if (string.IsNullOrEmpty(value) || SearchDebounceMs <= 0)
        {
            // Borrar la búsqueda debe mostrar todo de inmediato.
            _searchDebounce?.Stop();
            RebuildDisplayItems();
            return;
        }

        if (_searchDebounce is null)
        {
            _searchDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(SearchDebounceMs) };
            _searchDebounce.Tick += (_, _) =>
            {
                _searchDebounce?.Stop();
                if (_disposed) return;
                RebuildDisplayItems();
            };
        }
        _searchDebounce.Interval = TimeSpan.FromMilliseconds(SearchDebounceMs);
        _searchDebounce.Stop();
        _searchDebounce.Start();
    }

    /// <summary>Ejecuta la rebuild pendiente del debounce (tests y flush forzado).</summary>
    internal void FlushSearchDebounce()
    {
        RebuildDisplayItems();
    }

    // Contador de reconstrucciones para pruebas del debounce (PERF-05).
    private int _displayRebuildCount;
    internal int DisplayRebuildCount => _displayRebuildCount;

    partial void OnSortIndexChanged(int value) { if (!_suppressFilterRebuild) RebuildDisplayItems(); }
    partial void OnReadingStateFilterIndexChanged(int value) { if (!_suppressFilterRebuild) RebuildDisplayItems(); }
    partial void OnFavoritesOnlyChanged(bool value) { if (!_suppressFilterRebuild) RebuildDisplayItems(); }
    partial void OnSelectedTagFilterIndexChanged(int value) { if (!_suppressFilterRebuild) RebuildDisplayItems(); }

    /// <summary>
    /// Refresco síncrono (compatibilidad: tests y arranque). La UI usa RefreshAsync.
    /// </summary>
    public void Refresh()
    {
        _refreshGeneration++;
        // LIB-03: limpiar IsLibraryLoading si Refresh() interrumpe a RefreshAsync().
        IsLibraryLoading = false;
        ApplyRefreshSnapshot(_libraryRepo.GetAll(), _libraryRepo.GetCoveredPaths(), _libraryRepo.GetAllCollections());
    }

    /// <summary>
    /// Refresco asíncrono: consultas SQLite en segundo plano; la UI solo reconstruye índices.
    /// </summary>
    public async Task RefreshAsync()
    {
        int generation = ++_refreshGeneration;
        IsLibraryLoading = true;

        List<LibraryEntry> entries;
        HashSet<string> covered;
        List<LibraryCollection> collections;
        try
        {
            (entries, covered, collections) = await Task.Run(() =>
                (_libraryRepo.GetAll(), _libraryRepo.GetCoveredPaths(), _libraryRepo.GetAllCollections()));
        }
        catch (Exception ex)
        {
            _log.Error("Library", "Error al refrescar la biblioteca", ex);
            if (generation == _refreshGeneration) IsLibraryLoading = false;
            return;
        }

        // Descarta resultados obsoletos si llegó otro refresco mientras consultaba.
        if (generation != _refreshGeneration) return;
        IsLibraryLoading = false;
        ApplyRefreshSnapshot(entries, covered, collections);
    }

    private void ApplyRefreshSnapshot(List<LibraryEntry> entries, HashSet<string> covered, List<LibraryCollection> collections)
    {
        _allEntries = entries;
        _coveredPaths = covered;
        _allCollections = collections;
        RebuildCollectionIndexes();

        if (CurrentCollectionId.HasValue)
        {
            if (_collectionsById.TryGetValue(CurrentCollectionId.Value, out var currentCol))
                CurrentCollectionName = currentCol.Name;
            else
                CurrentCollectionId = null;
        }

        RebuildBreadcrumbs();
        RebuildTagFilterOptions();
        RebuildDisplayItems();
        LibraryRefreshed?.Invoke();
    }

    private IReadOnlyList<LibraryCollection> GetDirectChildCollections(long? parentId)
    {
        if (!parentId.HasValue)
            return _rootCollections;
        return _childCollectionsByParent.TryGetValue(parentId.Value, out var list) ? list : [];
    }

    private void RebuildCollectionIndexes()
    {
        var byId = new Dictionary<long, LibraryCollection>(_allCollections.Count);
        var byParent = new Dictionary<long, List<LibraryCollection>>();
        var roots = new List<LibraryCollection>();

        foreach (var col in _allCollections)
        {
            byId[col.Id] = col;
            if (col.ParentCollectionId is { } parentId)
            {
                if (!byParent.TryGetValue(parentId, out var siblings))
                {
                    siblings = [];
                    byParent[parentId] = siblings;
                }
                siblings.Add(col);
            }
            else
            {
                roots.Add(col);
            }
        }

        static int CompareCollectionsByName(LibraryCollection a, LibraryCollection b)
            => NaturalSortComparer.Instance.Compare(a.Name, b.Name);

        roots.Sort(CompareCollectionsByName);
        foreach (var siblings in byParent.Values)
            siblings.Sort(CompareCollectionsByName);

        var descendants = new Dictionary<long, HashSet<long>>(byId.Count);
        var queue = new Queue<long>();
        foreach (var col in _allCollections)
        {
            var set = new HashSet<long> { col.Id };
            queue.Clear();
            queue.Enqueue(col.Id);
            while (queue.Count > 0)
            {
                long cur = queue.Dequeue();
                if (!byParent.TryGetValue(cur, out var children)) continue;
                foreach (var child in children)
                {
                    if (set.Add(child.Id))
                        queue.Enqueue(child.Id);
                }
            }
            descendants[col.Id] = set;
        }

        var directCounts = new Dictionary<long, int>(byId.Count);
        var itemCounts = new Dictionary<long, int>(byId.Count);
        var coveredByCollection = new Dictionary<long, List<string>>();
        var visitedAncestors = new HashSet<long>();

        foreach (var entry in _allEntries)
        {
            if (entry.CollectionId is not { } directColId) continue;
            directCounts[directColId] = directCounts.GetValueOrDefault(directColId) + 1;

            if (_coveredPaths.Contains(entry.FilePath))
            {
                if (!coveredByCollection.TryGetValue(directColId, out var paths))
                {
                    paths = [];
                    coveredByCollection[directColId] = paths;
                }
                paths.Add(entry.FilePath);
            }

            visitedAncestors.Clear();
            long? cursor = directColId;
            while (cursor.HasValue && visitedAncestors.Add(cursor.Value))
            {
                itemCounts[cursor.Value] = itemCounts.GetValueOrDefault(cursor.Value) + 1;
                if (!byId.TryGetValue(cursor.Value, out var col)) break;
                cursor = col.ParentCollectionId;
            }
        }

        _collectionsById = byId;
        _childCollectionsByParent = byParent;
        _rootCollections = roots;
        _descendantCollectionIds = descendants;
        _directItemCounts = directCounts;
        _subtreeItemCounts = itemCounts;
        _coveredEntryPathsByCollection = coveredByCollection;
    }

    private void RebuildTagFilterOptions()
    {
        string? prevTag = SelectedTagFilterIndex > 0 && SelectedTagFilterIndex < TagFilterOptions.Count
            ? TagFilterOptions[SelectedTagFilterIndex]
            : null;

        _suppressFilterRebuild = true;
        try
        {
            TagFilterOptions.Clear();
            TagFilterOptions.Add(_loc["library.tagsAll"]);
            var allTags = _libraryRepo.GetAllTags();
            foreach (var t in allTags)
                TagFilterOptions.Add(t);

            int nextIdx = 0;
            if (!string.IsNullOrEmpty(prevTag))
            {
                int found = TagFilterOptions.ToList().FindIndex(1, t => string.Equals(t, prevTag, StringComparison.OrdinalIgnoreCase));
                if (found > 0) nextIdx = found;
            }
            SelectedTagFilterIndex = nextIdx;
        }
        finally
        {
            _suppressFilterRebuild = false;
        }
    }

    private void RebuildDisplayItems()
    {
        // Una reconstrucción inmediata (filtro, orden, flush…) cancela la pendiente
        // del debounce y cuenta la rebuild (PERF-05).
        _searchDebounce?.Stop();
        _displayRebuildCount++;

        // Marcar las tarjetas viejas como desconectadas (para que sus
        // decodificados en vuelo liberen su bitmap) y liberar sus bitmaps
        // DESPUÉS de que la UI procese el Clear (prioridad Background),
        // para no desmemorizar lo que aún se está renderizando.
        var oldCards = DisplayItems.ToList();
        foreach (var vm in oldCards)
        {
            if (vm is LibraryCardViewModel) ((LibraryCardViewModel)vm).MarkDetached();
            else if (vm is LibraryCollectionCardViewModel) ((LibraryCollectionCardViewModel)vm).MarkDetached();
        }

        DisplayItems.Clear();
        DisplayRows.Clear();

        if (oldCards.Count > 0)
        {
            Dispatcher.UIThread.Post(() =>
            {
                foreach (var vm in oldCards)
                {
                    switch (vm)
                    {
                        case LibraryCardViewModel c:
                            if (c.CoverImage is { } cover) { c.CoverImage = null; cover.Dispose(); }
                            break;
                        case LibraryCollectionCardViewModel col:
                            if (col.CustomCoverImage is { } custom) { col.CustomCoverImage = null; custom.Dispose(); }
                            foreach (var b in col.PreviewCovers) b.Dispose();
                            col.PreviewCovers.Clear();
                            break;
                    }
                }
            }, DispatcherPriority.Background);
        }

        _anchorIndex = -1;
        _focusedIndex = -1;
        SelectedCount = 0;

        IsEmpty = _allEntries.Count == 0 && _allCollections.Count == 0;
        if (IsEmpty)
        {
            HasNoVisibleItems = false;
            return;
        }

        string q = SearchQuery.Trim();
        bool hasSearch = !string.IsNullOrEmpty(q);
        bool hasStateFilter = ReadingStateFilterIndex > 0;
        bool hasTagFilter = SelectedTagFilterIndex > 0 && SelectedTagFilterIndex < TagFilterOptions.Count;
        string? activeTag = hasTagFilter ? TagFilterOptions[SelectedTagFilterIndex] : null;
        bool hasAnyItemFilter = hasSearch || hasStateFilter || FavoritesOnly || hasTagFilter;

        // 1. Colecciones (hijas del nivel actual, o coincidentes en búsqueda)
        if (!hasStateFilter && !FavoritesOnly && !hasTagFilter)
        {
            IEnumerable<LibraryCollection> colQuery;
            if (hasSearch)
            {
                if (CurrentCollectionId.HasValue)
                {
                    var descIds = GetDescendantCollectionIds(CurrentCollectionId.Value);
                    var matching = new List<LibraryCollection>();
                    foreach (var id in descIds)
                    {
                        if (id == CurrentCollectionId.Value) continue;
                        if (_collectionsById.TryGetValue(id, out var col) &&
                            col.Name.Contains(q, StringComparison.OrdinalIgnoreCase))
                        {
                            matching.Add(col);
                        }
                    }
                    matching.Sort((a, b) => NaturalSortComparer.Instance.Compare(a.Name, b.Name));
                    colQuery = matching;
                }
                else
                {
                    colQuery = _allCollections
                        .Where(c => c.Name.Contains(q, StringComparison.OrdinalIgnoreCase))
                        .OrderBy(c => c.Name, NaturalSortComparer.Instance);
                }
            }
            else
            {
                colQuery = GetDirectChildCollections(CurrentCollectionId);
            }

            foreach (var col in colQuery)
            {
                int subCount = GetDirectChildCollections(col.Id).Count;
                int totalItems = _subtreeItemCounts.GetValueOrDefault(col.Id);
                Func<IReadOnlyList<byte[]>>? previewFetcher = col.HasCustomCover
                    ? null
                    : CreateAutoPreviewCoverFetcher(col.Id);

                DisplayItems.Add(new LibraryCollectionCardViewModel(
                    col,
                    subCount,
                    totalItems,
                    previewFetcher,
                    col.HasCustomCover ? () => _libraryRepo.GetCollectionCover(col.Id) : null,
                    _loc,
                    _log,
                    EnterCollection,
                    id => PickCollectionCoverFileRequested?.Invoke(id)));
            }
        }

        // 2. Elementos (obras)
        IEnumerable<LibraryEntry> query = _allEntries;

        if (CurrentCollectionId.HasValue)
        {
            if (hasAnyItemFilter)
            {
                var descIds = GetDescendantCollectionIds(CurrentCollectionId.Value);
                query = query.Where(e => e.CollectionId.HasValue && descIds.Contains(e.CollectionId.Value));
            }
            else
            {
                long cid = CurrentCollectionId.Value;
                query = query.Where(e => e.CollectionId == cid);
            }
        }
        else if (!hasAnyItemFilter)
        {
            // En raíz sin filtros activos: ocultar elementos que ya pertenecen a una colección
            query = query.Where(e => e.CollectionId is null);
        }

        if (FavoritesOnly)
            query = query.Where(e => e.IsFavorite);

        if (hasStateFilter)
        {
            var targetState = ReadingStateFilterIndex switch
            {
                1 => LibraryReadingState.Unread,
                2 => LibraryReadingState.Reading,
                3 => LibraryReadingState.Read,
                _ => LibraryReadingState.Unread
            };
            query = query.Where(e => e.ReadingState == targetState);
        }

        if (activeTag is not null)
            query = query.Where(e => e.Tags.Any(t => string.Equals(t, activeTag, StringComparison.OrdinalIgnoreCase)));

        if (hasSearch)
            query = query.Where(e => MatchesSearch(e, q, _collectionsById));

        query = SortIndex switch
        {
            1 => query.OrderBy(e => !string.IsNullOrWhiteSpace(e.Metadata?.Title) ? e.Metadata.Title! : e.Title, NaturalSortComparer.Instance),
            2 => query.OrderByDescending(e => e.ReadingState == LibraryReadingState.Read ? 1.0 : (e.TotalPages > 0 ? (double)e.CurrentPage / e.TotalPages : 0.0)),
            _ => query.OrderByDescending(e => e.LastOpenedUtc)
        };

        foreach (var entry in query)
        {
            var card = new LibraryCardViewModel(
                entry,
                _coveredPaths.Contains(entry.FilePath),
                () => _libraryRepo.GetCoverBytes(entry.FilePath),
                _loc,
                _log,
                fp => ComicOpenRequested?.Invoke(fp),
                ToggleSingleFavorite,
                fp => OpenInExplorerRequested?.Invoke(fp),
                ShowMetadataModal,
                RemoveEntry);
            DisplayItems.Add(card);
        }

        HasNoVisibleItems = DisplayItems.Count == 0;
        EmptyVisibleMessage = CurrentCollectionId.HasValue && !hasAnyItemFilter
            ? _loc["library.collectionEmpty"]
            : _loc["library.noFilterResults"];

        RebuildDisplayRows();
    }

    private static bool MatchesSearch(LibraryEntry e, string q, Dictionary<long, LibraryCollection> colMap)
    {
        if (e.Title.Contains(q, StringComparison.OrdinalIgnoreCase)) return true;
        if (e.FilePath.Contains(q, StringComparison.OrdinalIgnoreCase)) return true;
        if (e.Tags.Any(t => t.Contains(q, StringComparison.OrdinalIgnoreCase))) return true;

        long? cursor = e.CollectionId;
        var visited = new HashSet<long>();
        while (cursor.HasValue && visited.Add(cursor.Value) && colMap.TryGetValue(cursor.Value, out var col))
        {
            if (col.Name.Contains(q, StringComparison.OrdinalIgnoreCase))
                return true;
            cursor = col.ParentCollectionId;
        }

        if (e.Metadata is { } m)
        {
            if (!string.IsNullOrWhiteSpace(m.Title) && m.Title.Contains(q, StringComparison.OrdinalIgnoreCase)) return true;
            if (!string.IsNullOrWhiteSpace(m.Series) && m.Series.Contains(q, StringComparison.OrdinalIgnoreCase)) return true;
            if (!string.IsNullOrWhiteSpace(m.Writer) && m.Writer.Contains(q, StringComparison.OrdinalIgnoreCase)) return true;
            if (!string.IsNullOrWhiteSpace(m.Penciller) && m.Penciller.Contains(q, StringComparison.OrdinalIgnoreCase)) return true;
            if (!string.IsNullOrWhiteSpace(m.Publisher) && m.Publisher.Contains(q, StringComparison.OrdinalIgnoreCase)) return true;
            if (!string.IsNullOrWhiteSpace(m.Summary) && m.Summary.Contains(q, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    private IReadOnlySet<long> GetDescendantCollectionIds(long rootId)
        => _descendantCollectionIds.TryGetValue(rootId, out var set)
            ? set
            : new HashSet<long> { rootId };

    private string? FindFirstCoveredPathInSubtree(long rootId)
    {
        foreach (var id in GetDescendantCollectionIds(rootId))
        {
            if (_coveredEntryPathsByCollection.TryGetValue(id, out var paths) && paths.Count > 0)
                return paths[0];
        }
        return null;
    }

    /// <summary>
    /// Fetcher perezoso para el collage 2×2: el plan y las lecturas SQLite se
    /// resuelven en un hilo en segundo plano cuando la tarjeta se materializa
    /// (PERF-06: sin BLOBs en el listado ni lecturas en el hilo UI).
    /// </summary>
    internal Func<IReadOnlyList<byte[]>> CreateAutoPreviewCoverFetcher(long collectionId)
    {
        // LIB-06: fotografiar las hasta 4 fuentes de portada en el hilo de UI para que el
        // ThreadPool no lea jamás diccionarios mutables del ViewModel (_coveredEntryPathsByCollection, etc.).
        var snapshot = new List<(long? CollectionCoverId, string? EntryPath)>(4);
        var seenPaths = new HashSet<string>(_coveredPaths.Comparer);

        void SnapshotCollectionCover(long colId)
        {
            if (snapshot.Count >= 4) return;
            snapshot.Add((colId, null));
        }

        void SnapshotEntryPath(string? path)
        {
            if (snapshot.Count >= 4 || string.IsNullOrEmpty(path) || !seenPaths.Add(path)) return;
            snapshot.Add((null, path));
        }

        foreach (var child in GetDirectChildCollections(collectionId))
        {
            if (snapshot.Count >= 4) break;
            if (child.HasCustomCover)
            {
                SnapshotCollectionCover(child.Id);
                continue;
            }
            SnapshotEntryPath(FindFirstCoveredPathInSubtree(child.Id));
        }

        if (snapshot.Count < 4 && _coveredEntryPathsByCollection.TryGetValue(collectionId, out var directPaths))
        {
            foreach (var path in directPaths)
            {
                SnapshotEntryPath(path);
                if (snapshot.Count >= 4) break;
            }
        }

        if (snapshot.Count < 4)
        {
            foreach (var descId in GetDescendantCollectionIds(collectionId))
            {
                if (descId == collectionId) continue;
                if (!_coveredEntryPathsByCollection.TryGetValue(descId, out var descPaths)) continue;
                foreach (var path in descPaths)
                {
                    SnapshotEntryPath(path);
                    if (snapshot.Count >= 4) break;
                }
                if (snapshot.Count >= 4) break;
            }
        }

        var repo = _libraryRepo;
        return () =>
        {
            var covers = new List<byte[]>(snapshot.Count);
            foreach (var (colCoverId, entryPath) in snapshot)
            {
                if (covers.Count >= 4) break;
                byte[]? bytes = colCoverId.HasValue
                    ? repo.GetCollectionCover(colCoverId.Value)
                    : (entryPath is not null ? repo.GetCoverBytes(entryPath) : null);
                if (bytes is { Length: > 0 })
                    covers.Add(bytes);
            }
            return covers;
        };
    }

    public static List<HierarchicalCollectionOption> BuildHierarchicalCollections(
        IReadOnlyList<LibraryCollection> all,
        long? excludeSubtreeOfId = null)
    {
        var result = new List<HierarchicalCollectionOption>();
        var visited = new HashSet<long>();

        void Visit(long? parentId, int depth)
        {
            var children = all
                .Where(c => c.ParentCollectionId == parentId)
                .OrderBy(c => c.Name, NaturalSortComparer.Instance);

            foreach (var c in children)
            {
                if (excludeSubtreeOfId.HasValue && c.Id == excludeSubtreeOfId.Value)
                    continue;
                if (!visited.Add(c.Id))
                    continue;

                string label = depth == 0
                    ? $"📁 {c.Name}"
                    : $"{new string(' ', depth * 3)}└ 📁 {c.Name}";
                result.Add(new HierarchicalCollectionOption(c, depth, label));
                Visit(c.Id, depth + 1);
            }
        }

        Visit(null, 0);
        return result;
    }

    // ═══════════════════════════════════════════════════════════════
    // NAVEGACIÓN DE COLECCIONES
    // ═══════════════════════════════════════════════════════════════

    public void EnterCollection(long collectionId)
    {
        if (!_allCollections.Any(c => c.Id == collectionId)) return;
        CurrentCollectionId = collectionId;
        RebuildDisplayItems();
    }

    [RelayCommand]
    public void GoHome()
    {
        if (CurrentCollectionId is null) return;
        CurrentCollectionId = null;
        RebuildDisplayItems();
    }

    [RelayCommand]
    public void GoUp()
    {
        if (!CurrentCollectionId.HasValue) return;
        var cur = _allCollections.FirstOrDefault(c => c.Id == CurrentCollectionId.Value);
        CurrentCollectionId = cur?.ParentCollectionId;
        RebuildDisplayItems();
    }

    [RelayCommand]
    public void NavigateToBreadcrumb(LibraryBreadcrumbItem? crumb)
    {
        if (crumb is null) return;
        if (CurrentCollectionId == crumb.CollectionId) return;
        CurrentCollectionId = crumb.CollectionId;
        RebuildDisplayItems();
    }

    // ═══════════════════════════════════════════════════════════════
    // SELECCIÓN Y TECLADO
    // ═══════════════════════════════════════════════════════════════

    private int _focusedIndex = -1;

    public void HandleItemClick(ViewModelBase item, bool ctrl, bool shift)
    {
        int idx = DisplayItems.IndexOf(item);
        if (idx < 0) return;

        if (shift && _anchorIndex >= 0 && _anchorIndex < DisplayItems.Count)
        {
            if (!ctrl) ClearSelectionInternal();
            int start = Math.Min(_anchorIndex, idx);
            int end = Math.Max(_anchorIndex, idx);
            for (int i = start; i <= end; i++)
                SetItemSelected(DisplayItems[i], true);
            _focusedIndex = idx;
        }
        else if (ctrl)
        {
            SetItemSelected(item, !IsItemSelected(item));
            _anchorIndex = idx;
            _focusedIndex = idx;
        }
        else
        {
            ClearSelectionInternal();
            SetItemSelected(item, true);
            _anchorIndex = idx;
            _focusedIndex = idx;
        }
        UpdateSelectedCount();
    }

    public void EnsureContextSelection(ViewModelBase item)
    {
        if (!IsItemSelected(item))
            HandleItemClick(item, ctrl: false, shift: false);
    }

    public void ClearSelection()
    {
        ClearSelectionInternal();
        _anchorIndex = -1;
        _focusedIndex = -1;
        UpdateSelectedCount();
    }

    public void SelectAll()
    {
        for (int i = 0; i < DisplayItems.Count; i++)
            SetItemSelected(DisplayItems[i], true);
        if (DisplayItems.Count > 0)
        {
            if (_anchorIndex < 0) _anchorIndex = 0;
            _focusedIndex = DisplayItems.Count - 1;
        }
        UpdateSelectedCount();
    }

    public int SelectByDelta(int delta, bool extendSelection)
    {
        if (DisplayItems.Count == 0) return -1;
        int baseIdx = (_focusedIndex >= 0 && _focusedIndex < DisplayItems.Count) ? _focusedIndex : _anchorIndex;
        int current;
        if (baseIdx < 0 || baseIdx >= DisplayItems.Count)
            current = delta >= 0 ? 0 : DisplayItems.Count - 1;
        else
            current = Math.Clamp(baseIdx + delta, 0, DisplayItems.Count - 1);

        if (extendSelection && _anchorIndex >= 0 && _anchorIndex < DisplayItems.Count)
        {
            ClearSelectionInternal();
            int start = Math.Min(_anchorIndex, current);
            int end = Math.Max(_anchorIndex, current);
            for (int i = start; i <= end; i++)
                SetItemSelected(DisplayItems[i], true);
            // Mantener _anchorIndex fijo mientras se extiende y avanzar _focusedIndex
            _focusedIndex = current;
            UpdateSelectedCount();
            return current;
        }

        ClearSelectionInternal();
        SetItemSelected(DisplayItems[current], true);
        _anchorIndex = current;
        _focusedIndex = current;
        UpdateSelectedCount();
        return current;
    }

    public int SelectEdge(bool toEnd, bool extendSelection)
    {
        if (DisplayItems.Count == 0) return -1;
        int target = toEnd ? DisplayItems.Count - 1 : 0;
        if (extendSelection && _anchorIndex >= 0 && _anchorIndex < DisplayItems.Count)
        {
            ClearSelectionInternal();
            int start = Math.Min(_anchorIndex, target);
            int end = Math.Max(_anchorIndex, target);
            for (int i = start; i <= end; i++)
                SetItemSelected(DisplayItems[i], true);
            _focusedIndex = target;
            UpdateSelectedCount();
            return target;
        }

        ClearSelectionInternal();
        SetItemSelected(DisplayItems[target], true);
        _anchorIndex = target;
        _focusedIndex = target;
        UpdateSelectedCount();
        return target;
    }

    public void OpenSelectedItems()
    {
        var selectedCols = DisplayItems.OfType<LibraryCollectionCardViewModel>().Where(c => c.IsSelected).ToList();
        var selectedFiles = GetSelectedFileCards();

        if (selectedFiles.Count == 0 && selectedCols.Count == 1)
        {
            EnterCollection(selectedCols[0].Id);
            return;
        }

        foreach (var card in selectedFiles)
            ComicOpenRequested?.Invoke(card.FilePath);
    }

    public List<LibraryCardViewModel> GetSelectedFileCards()
        => DisplayItems.OfType<LibraryCardViewModel>().Where(c => c.IsSelected).ToList();

    public List<LibraryCollectionCardViewModel> GetSelectedCollections()
        => DisplayItems.OfType<LibraryCollectionCardViewModel>().Where(c => c.IsSelected).ToList();

    public bool CanShowContextMenuForSelection()
    {
        int colCount = 0;
        int fileCount = 0;
        foreach (var item in DisplayItems)
        {
            if (item is LibraryCollectionCardViewModel { IsSelected: true }) colCount++;
            else if (item is LibraryCardViewModel { IsSelected: true }) fileCount++;
        }

        if (colCount > 0 && fileCount > 0) return false;
        return colCount >= 1 || fileCount >= 1;
    }

    public ViewModelBase? GetPrimarySelectedItem()
    {
        if (_anchorIndex >= 0 && _anchorIndex < DisplayItems.Count && IsItemSelected(DisplayItems[_anchorIndex]))
            return DisplayItems[_anchorIndex];
        return DisplayItems.FirstOrDefault(IsItemSelected);
    }

    private void ClearSelectionInternal()
    {
        foreach (var item in DisplayItems)
            SetItemSelected(item, false);
    }

    private static bool IsItemSelected(ViewModelBase item) => item switch
    {
        LibraryCardViewModel c => c.IsSelected,
        LibraryCollectionCardViewModel col => col.IsSelected,
        _ => false
    };

    private static void SetItemSelected(ViewModelBase item, bool selected)
    {
        if (item is LibraryCardViewModel c) c.IsSelected = selected;
        else if (item is LibraryCollectionCardViewModel col) col.IsSelected = selected;
    }

    private void UpdateSelectedCount()
    {
        SelectedCount = DisplayItems.Count(IsItemSelected);
    }

    // ═══════════════════════════════════════════════════════════════
    // ACCIONES SOBRE OBRAS (INDIVIDUAL Y LOTE)
    // ═══════════════════════════════════════════════════════════════

    private Task _pendingWriteTask = Task.CompletedTask;
    internal Task WaitForPendingWritesAsync() => _pendingWriteTask;

    private void EnqueueBackgroundWrite(Action work, string errorContext)
    {
        var prev = _pendingWriteTask;
        _pendingWriteTask = Task.Run(async () =>
        {
            try { await prev.ConfigureAwait(false); } catch { }
            try { work(); }
            catch (Exception ex) { _log.Error("Library", errorContext, ex); }
        });
    }

    private void ToggleSingleFavorite(string filePath)
    {
        var entry = _allEntries.FirstOrDefault(e => string.Equals(e.FilePath, filePath, StringComparison.OrdinalIgnoreCase));
        if (entry is null) return;
        bool newValue = !entry.IsFavorite;
        string targetPath = entry.FilePath;
        entry.IsFavorite = newValue;
        // LIB-18: persistir en segundo plano sin bloquear el hilo de UI.
        EnqueueBackgroundWrite(() => _libraryRepo.SetFavorite(targetPath, newValue), "Error al cambiar favorito");
        ToastRequested?.Invoke(_loc[newValue ? "toast.favoriteAdded" : "toast.favoriteRemoved"]);

        // Con el filtro "solo favoritos" activo, el conjunto visible cambia:
        // reconstruir. Si no, actualizar solo la tarjeta afectada (sin rebuild).
        if (FavoritesOnly)
        {
            RebuildDisplayItems();
            return;
        }

        var card = DisplayItems.OfType<LibraryCardViewModel>()
            .FirstOrDefault(c => string.Equals(c.FilePath, filePath, StringComparison.OrdinalIgnoreCase));
        if (card is not null) card.IsFavorite = newValue;
    }

    public void SetFavoritesForPaths(IReadOnlyList<string> paths, bool isFavorite)
    {
        if (paths.Count == 0) return;
        _libraryRepo.SetFavorites(paths, isFavorite);
        Refresh();
    }

    public void SetReadingStateForPaths(IReadOnlyList<string> paths, LibraryReadingState state)
    {
        if (paths.Count == 0) return;
        _libraryRepo.SetReadingStates(paths, state);
        Refresh();
    }

    public void MovePathsToCollection(IReadOnlyList<string> paths, long? collectionId)
    {
        if (paths.Count == 0) return;
        _libraryRepo.SetItemsCollection(paths, collectionId);
        Refresh();
    }

    // UI-01: variantes async (menú contextual): escrituras SQLite en background
    // y refresco con RefreshAsync. No lanzan: los errores se loguean.

    public async Task SetFavoritesForPathsAsync(IReadOnlyList<string> paths, bool isFavorite)
    {
        if (paths.Count == 0) return;
        try
        {
            await Task.Run(() => _libraryRepo.SetFavorites(paths, isFavorite));
        }
        catch (Exception ex)
        {
            _log.Error("Library", "Error al marcar favoritos", ex);
            return;
        }
        await RefreshAsync();
    }

    public async Task SetReadingStateForPathsAsync(IReadOnlyList<string> paths, LibraryReadingState state)
    {
        if (paths.Count == 0) return;
        try
        {
            await Task.Run(() => _libraryRepo.SetReadingStates(paths, state));
        }
        catch (Exception ex)
        {
            _log.Error("Library", "Error al cambiar el estado de lectura", ex);
            return;
        }
        await RefreshAsync();
    }

    public async Task MovePathsToCollectionAsync(IReadOnlyList<string> paths, long? collectionId)
    {
        if (paths.Count == 0) return;
        try
        {
            await Task.Run(() => _libraryRepo.SetItemsCollection(paths, collectionId));
        }
        catch (Exception ex)
        {
            _log.Error("Library", "Error al mover a la colección", ex);
            return;
        }
        await RefreshAsync();
    }

    /// <summary>
    /// UI-04: validador de drop precomputado por drag. Se construye una vez al
    /// iniciar el drag para que cada mouse-move y tick de autoscrol no escaneen
    /// la biblioteca completa. La semántica es idéntica a
    /// <see cref="CanDropSelectionOnCollection"/> (que delega en él).
    /// </summary>
    public sealed class LibraryDropValidator
    {
        private readonly HashSet<long> _forbiddenTargets;      // IDs arrastrados + sus descendientes
        private readonly List<(long Id, long? Parent)> _draggedCols;
        private readonly HashSet<long?> _fileCollIds;          // CollectionIds distintos de los archivos arrastrados

        internal LibraryDropValidator(
            HashSet<long> forbiddenTargets,
            List<(long Id, long? Parent)> draggedCols,
            HashSet<long?> fileCollIds)
        {
            _forbiddenTargets = forbiddenTargets;
            _draggedCols = draggedCols;
            _fileCollIds = fileCollIds;
        }

        /// <summary>Supone un target conocido (el wrapper valida existencia antes).</summary>
        public bool IsValidTarget(long? targetCollectionId)
        {
            if (targetCollectionId.HasValue && _forbiddenTargets.Contains(targetCollectionId.Value))
                return false; // sobre sí misma o sobre un descendiente (ciclo)

            foreach (var (_, parent) in _draggedCols)
                if (parent != targetCollectionId)
                    return true; // alguna colección cambia de padre

            return _fileCollIds.Any(id => id != targetCollectionId);
        }
    }

    /// <summary>UI-04: construye el validador precomputado (una pasada O(E) al crearlo).</summary>
    public LibraryDropValidator BeginDragValidation(
        IReadOnlyList<string> filePaths,
        IReadOnlyList<long> collectionIds)
    {
        var forbidden = new HashSet<long>();
        var distinctColIds = collectionIds
            .Distinct()
            .Where(id => _collectionsById.ContainsKey(id))
            .ToList();
        foreach (var colId in distinctColIds)
        {
            forbidden.Add(colId);
            foreach (var d in GetDescendantCollectionIds(colId))
                forbidden.Add(d);
        }

        var topLevelCols = FilterTopLevelSelectedCollections(distinctColIds);
        var draggedCols = new List<(long, long?)>(topLevelCols.Count);
        foreach (var colId in topLevelCols)
        {
            if (_collectionsById.TryGetValue(colId, out var col))
                draggedCols.Add((colId, col.ParentCollectionId));
        }

        var fileCollIds = new HashSet<long?>();
        if (filePaths.Count > 0)
        {
            var fileSet = new HashSet<string>(filePaths, _coveredPaths.Comparer);
            foreach (var e in _allEntries)
                if (fileSet.Contains(e.FilePath))
                    fileCollIds.Add(e.CollectionId);
        }

        return new LibraryDropValidator(forbidden, draggedCols, fileCollIds);
    }

    public bool CanDropSelectionOnCollection(
        IReadOnlyList<string> filePaths,
        IReadOnlyList<long> collectionIds,
        long? targetCollectionId)
    {
        if (filePaths.Count == 0 && collectionIds.Count == 0) return false;
        if (targetCollectionId.HasValue && !_collectionsById.ContainsKey(targetCollectionId.Value))
            return false;

        // UI-04: la lógica vive en el validador precomputado (equivalencia exacta).
        return BeginDragValidation(filePaths, collectionIds).IsValidTarget(targetCollectionId);
    }

    public LibraryDropMoveResult MoveSelectionToCollection(
        IReadOnlyList<string> filePaths,
        IReadOnlyList<long> collectionIds,
        long? targetCollectionId)
    {
        if (!CanDropSelectionOnCollection(filePaths, collectionIds, targetCollectionId))
            return new LibraryDropMoveResult(0, 0, 0);

        var (filesToMove, topLevelCols) = BuildMoveLists(filePaths, collectionIds, targetCollectionId);
        var (movedCols, failedCols) = MoveSelectionCore(filesToMove, topLevelCols, targetCollectionId);
        EmitMoveToasts(filesToMove.Count, movedCols, failedCols, targetCollectionId);

        if (filesToMove.Count + movedCols > 0)
            Refresh();

        return new LibraryDropMoveResult(filesToMove.Count, movedCols, failedCols);
    }

    /// <summary>
    /// Variante async (UI): validación y listas en memoria, escrituras SQLite en
    /// background y refresco con RefreshAsync. No lanza: los errores se loguean.
    /// </summary>
    public async Task<LibraryDropMoveResult> MoveSelectionToCollectionAsync(
        IReadOnlyList<string> filePaths,
        IReadOnlyList<long> collectionIds,
        long? targetCollectionId)
    {
        if (!CanDropSelectionOnCollection(filePaths, collectionIds, targetCollectionId))
            return new LibraryDropMoveResult(0, 0, 0);

        var (filesToMove, topLevelCols) = BuildMoveLists(filePaths, collectionIds, targetCollectionId);

        int movedCols;
        int failedCols;
        try
        {
            (movedCols, failedCols) = await Task.Run(() =>
                MoveSelectionCore(filesToMove, topLevelCols, targetCollectionId));
        }
        catch (Exception ex)
        {
            _log.Error("Library", "Error al mover la selección a una colección", ex);
            return new LibraryDropMoveResult(0, 0, 0);
        }

        EmitMoveToasts(filesToMove.Count, movedCols, failedCols, targetCollectionId);

        if (filesToMove.Count + movedCols > 0)
            await RefreshAsync();

        return new LibraryDropMoveResult(filesToMove.Count, movedCols, failedCols);
    }

    private (List<string> FilesToMove, List<long> TopLevelCols) BuildMoveLists(
        IReadOnlyList<string> filePaths,
        IReadOnlyList<long> collectionIds,
        long? targetCollectionId)
    {
        List<string> filesToMove = [];
        if (filePaths.Count > 0)
        {
            var fileSet = new HashSet<string>(filePaths, _coveredPaths.Comparer);
            filesToMove = _allEntries
                .Where(e => fileSet.Contains(e.FilePath) && e.CollectionId != targetCollectionId)
                .Select(e => e.FilePath)
                .Distinct(_coveredPaths.Comparer)
                .ToList();
        }

        var distinctColIds = collectionIds
            .Distinct()
            .Where(id => _collectionsById.ContainsKey(id))
            .ToList();
        var topLevelCols = FilterTopLevelSelectedCollections(distinctColIds)
            .Where(id => _collectionsById[id].ParentCollectionId != targetCollectionId)
            .ToList();

        return (filesToMove, topLevelCols);
    }

    private (int MovedCols, int FailedCols) MoveSelectionCore(
        List<string> filesToMove,
        List<long> topLevelCols,
        long? targetCollectionId)
    {
        if (filesToMove.Count > 0)
            _libraryRepo.SetItemsCollection(filesToMove, targetCollectionId);

        int movedCols = 0;
        int failedCols = 0;
        foreach (var colId in topLevelCols)
        {
            if (_libraryRepo.MoveCollection(colId, targetCollectionId))
                movedCols++;
            else
                failedCols++;
        }
        return (movedCols, failedCols);
    }

    private void EmitMoveToasts(int fileCount, int movedCols, int failedCols, long? targetCollectionId)
    {
        int totalMoved = fileCount + movedCols;
        if (totalMoved > 0)
        {
            string? targetName = targetCollectionId.HasValue && _collectionsById.TryGetValue(targetCollectionId.Value, out var tCol)
                ? tCol.Name
                : null;

            if (targetName is null)
            {
                ToastRequested?.Invoke(totalMoved == 1
                    ? _loc["toast.itemMovedToRoot"]
                    : _loc.Translate("toast.itemsMovedToRoot", ("count", totalMoved)));
            }
            else
            {
                ToastRequested?.Invoke(totalMoved == 1
                    ? _loc.Translate("toast.itemMovedToCollection", ("target", targetName))
                    : _loc.Translate("toast.itemsMovedToCollection", ("count", totalMoved), ("target", targetName)));
            }

            if (failedCols > 0)
                ToastRequested?.Invoke(_loc.Translate("toast.movePartialFailed", ("count", failedCols)));
        }
        else if (failedCols > 0)
        {
            ToastRequested?.Invoke(_loc["toast.collectionMoveFailed"]);
        }
    }

    public void CopyPaths(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0) return;
        CopyPathRequested?.Invoke(string.Join(Environment.NewLine, paths));
    }

    public void SendPathsToBatchExport(IReadOnlyList<string> paths)
    {
        var eligible = paths.Where(p => !ComicSourceHelpers.IsEbookFile(p)).ToList();
        if (eligible.Count > 0)
            SendToBatchExportRequested?.Invoke(eligible);
    }

    public void RemovePaths(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0) return;
        _libraryRepo.RemoveMany(paths);
        Refresh();
    }

    // ═══════════════════════════════════════════════════════════════
    // MODALES DE COLECCIONES (CREAR / RENOMBRAR / ELIMINAR / PORTADA)
    // ═══════════════════════════════════════════════════════════════

    [RelayCommand]
    public void BeginCreateCollection()
    {
        _editingCollectionId = null;
        _creatingParentCollectionId = CurrentCollectionId;
        _pendingCollectionMovePaths = null;
        _pendingMoveCollectionId = null;
        CollectionNameDialogTitle = _loc["library.newCollectionTitle"];
        CollectionNameInput = "";
        CollectionNameErrorText = "";
        IsCollectionNameDialogOpen = true;
    }

    public void BeginCreateCollectionForPaths(IReadOnlyList<string> paths)
    {
        _editingCollectionId = null;
        _creatingParentCollectionId = CurrentCollectionId;
        _pendingCollectionMovePaths = paths.ToList();
        _pendingMoveCollectionId = null;
        CollectionNameDialogTitle = _loc["library.newCollectionTitle"];
        CollectionNameInput = "";
        CollectionNameErrorText = "";
        IsCollectionNameDialogOpen = true;
    }

    public void BeginCreateCollectionForMovingCollection(long collectionId)
    {
        _editingCollectionId = null;
        _creatingParentCollectionId = CurrentCollectionId;
        _pendingCollectionMovePaths = null;
        _pendingMoveCollectionId = collectionId;
        CollectionNameDialogTitle = _loc["library.newCollectionTitle"];
        CollectionNameInput = "";
        CollectionNameErrorText = "";
        IsCollectionNameDialogOpen = true;
    }

    public void BeginRenameCollection(long collectionId)
    {
        var col = _allCollections.FirstOrDefault(c => c.Id == collectionId);
        if (col is null) return;
        _editingCollectionId = collectionId;
        _creatingParentCollectionId = col.ParentCollectionId;
        _pendingCollectionMovePaths = null;
        _pendingMoveCollectionId = null;
        CollectionNameDialogTitle = _loc["library.renameCollection"];
        CollectionNameInput = col.Name;
        CollectionNameErrorText = "";
        IsCollectionNameDialogOpen = true;
    }

    [RelayCommand]
    public void ConfirmCollectionName()
    {
        string name = CollectionNameInput.Trim();
        if (string.IsNullOrWhiteSpace(name)) return;

        // Duplicado solo bajo el mismo padre (alineado con el índice único
        // de la BD): el mismo nombre en carpetas distintas es permitido.
        var duplicate = _allCollections.FirstOrDefault(c =>
            c.Id != _editingCollectionId &&
            string.Equals(c.Name.Trim(), name, StringComparison.OrdinalIgnoreCase) &&
            c.ParentCollectionId == _creatingParentCollectionId);
        if (duplicate is not null)
        {
            CollectionNameErrorText = _loc.Translate("library.collectionExists",
                ("name", name), ("path", GetCollectionLocationPath(duplicate)));
            return;
        }
        CollectionNameErrorText = "";

        if (_editingCollectionId.HasValue)
        {
            if (!_libraryRepo.RenameCollection(_editingCollectionId.Value, name))
            {
                ToastRequested?.Invoke(_loc["toast.collectionRenameFailed"]);
                return;
            }
            ToastRequested?.Invoke(_loc["toast.collectionRenamed"]);
        }
        else
        {
            var created = _libraryRepo.CreateCollection(name, _creatingParentCollectionId);
            if (_pendingCollectionMovePaths is { Count: > 0 })
                _libraryRepo.SetItemsCollection(_pendingCollectionMovePaths, created.Id);
            else if (_pendingMoveCollectionId.HasValue)
                _libraryRepo.MoveCollection(_pendingMoveCollectionId.Value, created.Id);
            ToastRequested?.Invoke(_loc["toast.collectionCreated"]);
        }

        IsCollectionNameDialogOpen = false;
        _editingCollectionId = null;
        _creatingParentCollectionId = null;
        _pendingCollectionMovePaths = null;
        _pendingMoveCollectionId = null;
        Refresh();
    }

    /// <summary>
    /// Ruta de ubicación de una colección, p. ej. "Biblioteca / Manga / Shonen"
    /// (sin incluir el nombre de la propia colección).
    /// </summary>
    internal string GetCollectionLocationPath(LibraryCollection col)
    {
        var ancestors = new List<string>();
        long? cursor = col.ParentCollectionId;
        var visited = new HashSet<long>();
        while (cursor.HasValue && visited.Add(cursor.Value) && _collectionsById.TryGetValue(cursor.Value, out var parent))
        {
            ancestors.Add(parent.Name);
            cursor = parent.ParentCollectionId;
        }
        ancestors.Reverse();

        var parts = new List<string>(ancestors.Count + 1) { _loc["library.rootPathLabel"] };
        parts.AddRange(ancestors);
        return string.Join(" / ", parts);
    }

    public void MoveCollectionToParent(long collectionId, long? newParentId)
    {
        if (!_libraryRepo.MoveCollection(collectionId, newParentId))
        {
            // Jerarquía inválida (ciclo, misma ubicación) o conflicto: no se
            // tocó la BD, así que no hay nada que refrescar.
            ToastRequested?.Invoke(_loc["toast.collectionMoveFailed"]);
            return;
        }
        Refresh();
    }

    [RelayCommand]
    public void CancelCollectionName()
    {
        IsCollectionNameDialogOpen = false;
        CollectionNameErrorText = "";
        _editingCollectionId = null;
        _pendingCollectionMovePaths = null;
        _pendingMoveCollectionId = null;
    }

    private int GetCollectionDepth(long collectionId)
    {
        int depth = 0;
        long? cursor = collectionId;
        var visited = new HashSet<long>();
        while (cursor.HasValue && visited.Add(cursor.Value) && _collectionsById.TryGetValue(cursor.Value, out var col))
        {
            cursor = col.ParentCollectionId;
            if (cursor.HasValue) depth++;
        }
        return depth;
    }

    private long? ResolveEffectiveParentAfterDeletion(long collectionId, HashSet<long> deletingSet)
    {
        long? cursor = _collectionsById.TryGetValue(collectionId, out var start) ? start.ParentCollectionId : null;
        var visited = new HashSet<long>();
        while (cursor.HasValue && deletingSet.Contains(cursor.Value) && visited.Add(cursor.Value))
        {
            cursor = _collectionsById.TryGetValue(cursor.Value, out var parent) ? parent.ParentCollectionId : null;
        }
        return cursor;
    }

    private List<long> FilterTopLevelSelectedCollections(IReadOnlyList<long> ids)
    {
        var selectedSet = ids.ToHashSet();
        var roots = new List<long>();
        foreach (var id in ids)
        {
            bool hasSelectedAncestor = false;
            long? cursor = _collectionsById.TryGetValue(id, out var col) ? col.ParentCollectionId : null;
            var visited = new HashSet<long>();
            while (cursor.HasValue && visited.Add(cursor.Value))
            {
                if (selectedSet.Contains(cursor.Value))
                {
                    hasSelectedAncestor = true;
                    break;
                }
                cursor = _collectionsById.TryGetValue(cursor.Value, out var parent) ? parent.ParentCollectionId : null;
            }
            if (!hasSelectedAncestor)
                roots.Add(id);
        }
        return roots;
    }

    public void RequestDeleteCollection(long collectionId) => RequestDeleteCollections([collectionId]);

    public void RequestDeleteCollections(IReadOnlyList<long> collectionIds)
    {
        var ids = collectionIds
            .Distinct()
            .Where(id => _collectionsById.ContainsKey(id))
            .ToList();
        if (ids.Count == 0) return;

        // Sin elementos directos ni subcolecciones hijas: eliminar directamente sin preguntar.
        if (!ids.Any(id => _directItemCounts.GetValueOrDefault(id) > 0 || GetDirectChildCollections(id).Count > 0))
        {
            DeleteCollectionsNow(ids);
            return;
        }

        _deletingCollectionIds = ids;

        if (ids.Count == 1)
        {
            var col = _collectionsById[ids[0]];
            string? parentName = col.ParentCollectionId.HasValue && _collectionsById.TryGetValue(col.ParentCollectionId.Value, out var parentCol)
                ? parentCol.Name
                : null;
            DeleteCollectionPrompt = string.IsNullOrEmpty(parentName)
                ? _loc.Translate("library.deleteCollectionConfirmRoot", ("name", col.Name))
                : _loc.Translate("library.deleteCollectionConfirmParent", ("name", col.Name), ("parent", parentName));
        }
        else
        {
            var deletingSet = ids.ToHashSet();
            var distinctParents = ids
                .Select(id => ResolveEffectiveParentAfterDeletion(id, deletingSet))
                .Distinct()
                .ToList();

            if (distinctParents.Count == 1)
            {
                long? commonParentId = distinctParents[0];
                if (!commonParentId.HasValue)
                {
                    DeleteCollectionPrompt = _loc.Translate("library.deleteCollectionsConfirmRoot", ("count", ids.Count));
                }
                else
                {
                    string parentName = _collectionsById.TryGetValue(commonParentId.Value, out var parentCol)
                        ? parentCol.Name
                        : "";
                    DeleteCollectionPrompt = _loc.Translate("library.deleteCollectionsConfirmParent",
                        ("count", ids.Count), ("parent", parentName));
                }
            }
            else
            {
                DeleteCollectionPrompt = _loc.Translate("library.deleteCollectionsConfirmMixedParent", ("count", ids.Count));
            }
        }

        IsDeleteCollectionDialogOpen = true;
    }

    [RelayCommand]
    public void ConfirmDeleteCollection()
    {
        var ids = _deletingCollectionIds.ToList();
        IsDeleteCollectionDialogOpen = false;
        _deletingCollectionIds.Clear();
        if (ids.Count > 0)
            DeleteCollectionsNow(ids);
    }

    [RelayCommand]
    public void CancelDeleteCollection()
    {
        IsDeleteCollectionDialogOpen = false;
        _deletingCollectionIds.Clear();
    }

    private void DeleteCollectionsNow(List<long> ids)
    {
        var deletingSet = ids.ToHashSet();
        try
        {
            if (CurrentCollectionId.HasValue && deletingSet.Contains(CurrentCollectionId.Value))
                CurrentCollectionId = ResolveEffectiveParentAfterDeletion(CurrentCollectionId.Value, deletingSet);

            foreach (var id in ids.OrderByDescending(GetCollectionDepth))
                _libraryRepo.DeleteCollection(id);

            ToastRequested?.Invoke(ids.Count == 1
                ? _loc["toast.collectionDeleted"]
                : _loc.Translate("toast.collectionsDeleted", ("count", ids.Count)));
        }
        catch (Exception ex)
        {
            _log?.Error("Library", "Error al eliminar colecciones", ex);
            ToastRequested?.Invoke(_loc["toast.collectionDeleteFailed"]);
        }
        finally
        {
            Refresh();
        }
    }

    // ── Eliminar colección con todos sus elementos ──

    private List<long> _deletingWithItemsCollectionIds = [];
    private int _deletingWithItemsSelectedCount;

    [ObservableProperty] private bool _isDeleteWithItemsDialogOpen;
    [ObservableProperty] private string _deleteWithItemsPrompt = "";
    [ObservableProperty] private bool _isDeleteWithItemsFinalDialogOpen;
    [ObservableProperty] private string _deleteWithItemsFinalPrompt = "";

    /// <summary>
    /// Elimina una colección junto con todo su contenido (colecciones internas
    /// y elementos). Si la colección está vacía se elimina directamente; si no,
    /// se muestra el recuento total y una doble confirmación.
    /// </summary>
    public void RequestDeleteCollectionWithItems(long collectionId) => RequestDeleteCollectionsWithItems([collectionId]);

    public void RequestDeleteCollectionsWithItems(IReadOnlyList<long> collectionIds)
    {
        var ids = collectionIds
            .Distinct()
            .Where(id => _collectionsById.ContainsKey(id))
            .ToList();
        if (ids.Count == 0) return;

        var rootIds = FilterTopLevelSelectedCollections(ids);
        var selectedSet = ids.ToHashSet();
        var unionSubtreeIds = new HashSet<long>();
        foreach (var rootId in rootIds)
        {
            foreach (var descId in GetDescendantCollectionIds(rootId))
                unionSubtreeIds.Add(descId);
        }

        int subCols = unionSubtreeIds.Count(id => !selectedSet.Contains(id));
        int totalItems = unionSubtreeIds.Sum(id => _directItemCounts.GetValueOrDefault(id));

        if (subCols == 0 && totalItems == 0)
        {
            // Colecciones vacías: eliminar sin preguntar.
            DeleteCollectionsWithContentsNow(rootIds, ids.Count);
            return;
        }

        var contents = new List<string>();
        if (subCols > 0)
            contents.Add(subCols == 1
                ? _loc["library.delSubColsOne"]
                : _loc.Translate("library.delSubCols", ("count", subCols)));
        if (totalItems > 0)
            contents.Add(totalItems == 1
                ? _loc["library.delItemsOne"]
                : _loc.Translate("library.delItems", ("count", totalItems)));

        _deletingWithItemsCollectionIds = rootIds;
        _deletingWithItemsSelectedCount = ids.Count;

        DeleteWithItemsPrompt = ids.Count == 1
            ? _loc.Translate("library.deleteWithItemsConfirm",
                ("name", _collectionsById[ids[0]].Name), ("contents", string.Join(" ", contents)))
            : _loc.Translate("library.deleteCollectionsWithItemsConfirm",
                ("count", ids.Count), ("contents", string.Join(" ", contents)));
        IsDeleteWithItemsDialogOpen = true;
    }

    [RelayCommand]
    public void ConfirmDeleteWithItems()
    {
        IsDeleteWithItemsDialogOpen = false;
        if (_deletingWithItemsCollectionIds.Count == 0) return;
        DeleteWithItemsFinalPrompt = _loc["library.deleteWithItemsFinalConfirm"];
        IsDeleteWithItemsFinalDialogOpen = true;
    }

    [RelayCommand]
    public void CancelDeleteWithItems()
    {
        IsDeleteWithItemsDialogOpen = false;
        _deletingWithItemsCollectionIds.Clear();
        _deletingWithItemsSelectedCount = 0;
    }

    [RelayCommand]
    public void ConfirmDeleteWithItemsFinal()
    {
        var rootIds = _deletingWithItemsCollectionIds.ToList();
        int selectedCount = _deletingWithItemsSelectedCount;
        IsDeleteWithItemsFinalDialogOpen = false;
        _deletingWithItemsCollectionIds.Clear();
        _deletingWithItemsSelectedCount = 0;
        if (rootIds.Count > 0)
            DeleteCollectionsWithContentsNow(rootIds, selectedCount);
    }

    [RelayCommand]
    public void CancelDeleteWithItemsFinal()
    {
        IsDeleteWithItemsFinalDialogOpen = false;
        _deletingWithItemsCollectionIds.Clear();
        _deletingWithItemsSelectedCount = 0;
    }

    private void DeleteCollectionsWithContentsNow(List<long> rootIds, int selectedCount)
    {
        try
        {
            // Si estamos dentro de algún subárbol eliminado, volver a la raíz.
            if (rootIds.Any(IsInsideSubtree))
                CurrentCollectionId = null;

            foreach (var rootId in rootIds)
                _libraryRepo.DeleteCollectionWithContents(rootId);

            ToastRequested?.Invoke(selectedCount == 1
                ? _loc["toast.collectionDeleted"]
                : _loc.Translate("toast.collectionsDeleted", ("count", selectedCount)));
        }
        catch (Exception ex)
        {
            _log?.Error("Library", "Error al eliminar colecciones con contenido", ex);
            ToastRequested?.Invoke(_loc["toast.collectionDeleteFailed"]);
        }
        finally
        {
            Refresh();
        }
    }

    private bool IsInsideSubtree(long rootId)
        => CurrentCollectionId.HasValue && GetDescendantCollectionIds(rootId).Contains(CurrentCollectionId.Value);

    public void SetCollectionCoverFromBytes(long collectionId, byte[]? coverBytes)
    {
        _libraryRepo.SetCollectionCover(collectionId, coverBytes);
        ToastRequested?.Invoke(_loc[coverBytes is { Length: > 0 } ? "toast.coverSet" : "toast.coverReset"]);
        Refresh();
    }

    public void ResetCollectionCover(long collectionId)
    {
        _libraryRepo.SetCollectionCover(collectionId, null);
        ToastRequested?.Invoke(_loc["toast.coverReset"]);
        Refresh();
    }

    private void ClearCoverPickerItems()
    {
        var oldItems = CoverPickerItems.ToList();
        foreach (var item in oldItems)
            item.MarkDetached();

        CoverPickerItems.Clear();
        CoverPickerRows.Clear();

        if (oldItems.Count > 0)
        {
            Dispatcher.UIThread.Post(() =>
            {
                foreach (var item in oldItems)
                    item.DisposeCover();
            }, DispatcherPriority.Background);
        }
    }

    public void BeginPickCoverFromItem(long collectionId)
    {
        _pickingCoverCollectionId = collectionId;
        ClearCoverPickerItems();
        var descIds = GetDescendantCollectionIds(collectionId);
        var itemsWithCover = _allEntries
            .Where(e => e.CollectionId.HasValue && descIds.Contains(e.CollectionId.Value) && _coveredPaths.Contains(e.FilePath))
            .Select(e => (Entry: e, DisplayTitle: !string.IsNullOrWhiteSpace(e.Metadata?.Title) ? e.Metadata.Title! : e.Title))
            .OrderBy(x => x.DisplayTitle, NaturalSortComparer.Instance)
            .ToList();
        foreach (var (entry, displayTitle) in itemsWithCover)
        {
            string filePath = entry.FilePath;
            CoverPickerItems.Add(new LibraryCoverPickerItemViewModel(
                filePath,
                displayTitle,
                () => _libraryRepo.GetCoverBytes(filePath),
                _log));
        }

        int cols = Math.Max(1, CoverPickerColumnsPerRow);
        for (int i = 0; i < CoverPickerItems.Count; i += cols)
        {
            int count = Math.Min(cols, CoverPickerItems.Count - i);
            var row = new List<LibraryCoverPickerItemViewModel>(count);
            for (int j = 0; j < count; j++)
                row.Add(CoverPickerItems[i + j]);
            CoverPickerRows.Add(row);
        }

        if (CoverPickerItems.Count > 0)
            IsCoverPickerOpen = true;
        else
        {
            _pickingCoverCollectionId = null;
            ToastRequested?.Invoke(_loc["toast.noCoversInCollection"]);
        }
    }

    [RelayCommand]
    public void SelectCoverFromItem(LibraryCoverPickerItemViewModel? item)
    {
        bool coverApplied = false;
        if (item is not null && _pickingCoverCollectionId.HasValue)
        {
            var coverBytes = _libraryRepo.GetCoverBytes(item.FilePath);
            if (coverBytes is { Length: > 0 })
            {
                _libraryRepo.SetCollectionCover(_pickingCoverCollectionId.Value, coverBytes);
                coverApplied = true;
            }
        }
        IsCoverPickerOpen = false;
        _pickingCoverCollectionId = null;
        ClearCoverPickerItems();
        if (coverApplied)
            ToastRequested?.Invoke(_loc["toast.coverSet"]);
        Refresh();
    }

    [RelayCommand]
    public void CancelCoverPicker()
    {
        IsCoverPickerOpen = false;
        _pickingCoverCollectionId = null;
        ClearCoverPickerItems();
    }

    // ═══════════════════════════════════════════════════════════════
    // MODAL DE ETIQUETAS (INDIVIDUAL Y LOTE)
    // ═══════════════════════════════════════════════════════════════

    public void BeginManageTags(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0) return;
        _editingTagPaths = paths.ToList();
        TagsDialogTitle = paths.Count == 1
            ? _loc["library.tagsDialogTitle"]
            : $"{_loc["library.tagsDialogTitle"]} ({paths.Count})";
        NewTagInput = "";
        TagChoices.Clear();

        var selectedEntries = _allEntries
            .Where(e => _editingTagPaths.Any(p => string.Equals(p, e.FilePath, StringComparison.OrdinalIgnoreCase)))
            .ToList();

        bool isMulti = _editingTagPaths.Count > 1;
        var allTags = _libraryRepo.GetAllTags();
        foreach (var tag in allTags)
        {
            int count = selectedEntries.Count(e => e.Tags.Any(t => string.Equals(t, tag, StringComparison.OrdinalIgnoreCase)));
            bool? state = count == 0
                ? false
                : (count == selectedEntries.Count ? true : (isMulti ? null : false));
            TagChoices.Add(new LibraryTagChoiceViewModel(tag, state, isThreeState: isMulti && state is null));
        }

        IsTagsDialogOpen = true;
    }

    [RelayCommand]
    public void AddNewTagChoice()
    {
        string clean = NewTagInput.Trim();
        if (string.IsNullOrWhiteSpace(clean)) return;

        var existing = TagChoices.FirstOrDefault(t => string.Equals(t.Name, clean, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
            existing.IsChecked = true;
        else
            TagChoices.Add(new LibraryTagChoiceViewModel(clean, isChecked: true));

        NewTagInput = "";
    }

    [RelayCommand]
    public void ConfirmTags()
    {
        if (!string.IsNullOrWhiteSpace(NewTagInput))
            AddNewTagChoice();

        if (_editingTagPaths.Count == 1)
        {
            var chosen = TagChoices.Where(t => t.IsChecked == true).Select(t => t.Name).ToList();
            _libraryRepo.SetItemTags(_editingTagPaths[0], chosen);
        }
        else if (_editingTagPaths.Count > 1)
        {
            foreach (var choice in TagChoices)
            {
                if (choice.IsChecked == true)
                    _libraryRepo.AddTagToItems(_editingTagPaths, choice.Name);
                else if (choice.IsChecked == false)
                    _libraryRepo.RemoveTagFromItems(_editingTagPaths, choice.Name);
                // null (indeterminate): leave each item's existing state untouched.
            }
        }

        IsTagsDialogOpen = false;
        _editingTagPaths = [];
        ToastRequested?.Invoke(_loc["toast.tagsSaved"]);
        Refresh();
    }

    [RelayCommand]
    public void CancelTags()
    {
        IsTagsDialogOpen = false;
        _editingTagPaths = [];
    }

    // ═══════════════════════════════════════════════════════════════
    // METADATOS Y LIMPIEZA
    // ═══════════════════════════════════════════════════════════════

    private void ShowMetadataModal(ComicMetadata metadata)
    {
        SelectedMetadata = metadata;
        IsMetadataOpen = true;
    }

    [RelayCommand]
    private void CloseMetadata() => IsMetadataOpen = false;

    public void RemoveByPath(string filePath) => RemoveEntry(filePath);

    private void RemoveEntry(string filePath)
    {
        _pendingWriteTask = RemoveEntryAsync(filePath);
    }

    private async Task RemoveEntryAsync(string filePath)
    {
        try
        {
            await Task.Run(() => _libraryRepo.Remove(filePath));
        }
        catch (Exception ex)
        {
            _log.Error("Library", "Error al quitar elemento de la biblioteca", ex);
            return;
        }
        await RefreshAsync();
    }

    public void ClearAll()
    {
        CurrentCollectionId = null;
        _libraryRepo.ClearAll();
        Refresh();
    }
}
