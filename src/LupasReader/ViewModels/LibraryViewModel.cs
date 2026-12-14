using System.Collections.ObjectModel;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LupasReader.Data;
using LupasReader.Models;
using LupasReader.Services;
using LupasReader.Services.Sources;

namespace LupasReader.ViewModels;

public sealed partial class LibraryCardViewModel : ViewModelBase
{
    public string FilePath { get; }
    public string Title { get; }
    public string Subtitle { get; }
    public bool HasSubtitle => !string.IsNullOrEmpty(Subtitle);
    public string CardToolTip { get; }
    public int ProgressPercent { get; }
    public double ProgressFraction => ProgressPercent / 100.0;
    public string ProgressLabel { get; }
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCover))]
    [NotifyPropertyChangedFor(nameof(CoverStretch))]
    private Bitmap? _coverImage;
    public bool HasCover => CoverImage is not null;
    public Stretch CoverStretch => CoverImage is not null && CoverImage.PixelSize.Width > CoverImage.PixelSize.Height
        ? Stretch.Uniform
        : Stretch.UniformToFill;

    public ComicMetadata? Metadata { get; }
    public bool HasMetadata { get; }
    public bool CanSendToBatchExport => !ComicSourceHelpers.IsEbookFile(FilePath);

    private readonly Action<string> _openAction;
    private readonly Action<string> _openInExplorerAction;
    private readonly Action<ComicMetadata> _showMetadataAction;
    private readonly Action<string> _copyPathAction;
    private readonly Action<string> _batchExportAction;
    private readonly Action<string> _removeAction;

    public LibraryCardViewModel(
        LibraryEntry entry,
        LocalizationService loc,
        Action<string> openAction,
        Action<string> openInExplorerAction,
        Action<ComicMetadata> showMetadataAction,
        Action<string> copyPathAction,
        Action<string> batchExportAction,
        Action<string> removeAction)
    {
        FilePath = entry.FilePath;
        Title = !string.IsNullOrWhiteSpace(entry.Metadata?.Title) ? entry.Metadata.Title! : entry.Title;
        Subtitle = entry.Metadata?.FormatSubtitle() ?? "";

        var tipParts = new List<string> { entry.FilePath };
        if (entry.Metadata is { } m)
        {
            if (!string.IsNullOrWhiteSpace(m.Writer)) tipParts.Add($"{loc["meta.writer"]}: {m.Writer}");
            if (!string.IsNullOrWhiteSpace(m.Publisher)) tipParts.Add($"{loc["meta.publisher"]}: {m.Publisher}");
            if (m.Year.HasValue) tipParts.Add($"{loc["meta.year"]}: {m.Year}");
        }
        CardToolTip = string.Join("\n", tipParts);
        ProgressPercent = entry.TotalPages > 0
            ? (int)Math.Round(entry.CurrentPage * 100.0 / entry.TotalPages)
            : 0;
        ProgressLabel = ProgressPercent > 0
            ? loc.Translate("library.read", ("pct", ProgressPercent))
            : loc.Translate("library.notStarted");

        if (entry.CoverBytes is { Length: > 0 } coverBytes)
            _ = DecodeCoverAsync(coverBytes);

        Metadata = entry.Metadata;
        HasMetadata = entry.Metadata?.HasMeaningfulInfo(entry.Title) == true;
        _openAction = openAction;
        _openInExplorerAction = openInExplorerAction;
        _showMetadataAction = showMetadataAction;
        _copyPathAction = copyPathAction;
        _batchExportAction = batchExportAction;
        _removeAction = removeAction;
    }

    private async Task DecodeCoverAsync(byte[] coverBytes)
    {
        try
        {
            var bmp = await Task.Run(() =>
            {
                using var ms = new MemoryStream(coverBytes);
                return Bitmap.DecodeToWidth(ms, 600);
            });
            Avalonia.Threading.Dispatcher.UIThread.Post(() => CoverImage = bmp);
        }
        catch
        {
        }
    }

    [RelayCommand]
    private void Open() => _openAction(FilePath);

    [RelayCommand]
    private void ShowMetadata()
    {
        if (Metadata is not null)
            _showMetadataAction(Metadata);
    }

    [RelayCommand]
    private void OpenInExplorer() => _openInExplorerAction(FilePath);

    [RelayCommand]
    private void CopyPath() => _copyPathAction(FilePath);

    [RelayCommand]
    private void SendToBatchExport() => _batchExportAction(FilePath);

    [RelayCommand]
    private void ShowInFolder() => PlatformService.ShowInFolder(FilePath);

    [RelayCommand]
    private void Remove() => _removeAction(FilePath);
}

public sealed partial class LibraryViewModel : ViewModelBase
{
    public static readonly double[] ScaleSteps = [0.75, 1.0, 1.5, 2.0];

    private readonly LibraryRepository _libraryRepo;
    private readonly SettingsRepository _settingsRepo;
    private readonly AppSettings _settings;
    private readonly LocalizationService _loc;
    private List<LibraryEntry> _allEntries = [];

    [ObservableProperty] private string _searchQuery = "";
    [ObservableProperty] private int _sortIndex = 0; // 0: Recent, 1: Name, 2: Progress
    [ObservableProperty] private bool _isEmpty = true;
    [ObservableProperty] private int _cardScaleIndex;
    [ObservableProperty] private ComicMetadata? _selectedMetadata;
    [ObservableProperty] private bool _isMetadataOpen;

    public double CardScale => ScaleSteps[Math.Clamp(CardScaleIndex, 0, ScaleSteps.Length - 1)];
    public double CardWidth => Math.Round(178.0 * CardScale);
    public double CoverHeight => Math.Round(238.0 * CardScale);
    public double CardTitleFontSize => Math.Round(13.0 * Math.Clamp(CardScale, 0.9, 1.25), 1);

    public ObservableCollection<LibraryCardViewModel> Cards { get; } = [];
    public LocalizationService Loc => _loc;

    public event Action<string>? ComicOpenRequested;
    public event Action<string>? OpenInExplorerRequested;
    public event Action<string>? CopyPathRequested;
    public event Action<string>? SendToBatchExportRequested;
    public event Action? CardScaleChanged;

    public LibraryViewModel(
        LibraryRepository libraryRepo,
        SettingsRepository settingsRepo,
        AppSettings settings,
        LocalizationService loc)
    {
        _libraryRepo = libraryRepo;
        _settingsRepo = settingsRepo;
        _settings = settings;
        _loc = loc;
        _cardScaleIndex = Math.Clamp(_settings.LibraryCardScaleIndex, 0, ScaleSteps.Length - 1);
        _loc.PropertyChanged += (_, _) => RebuildCards();
    }

    partial void OnCardScaleIndexChanged(int value)
    {
        OnPropertyChanged(nameof(CardScale));
        OnPropertyChanged(nameof(CardWidth));
        OnPropertyChanged(nameof(CoverHeight));
        OnPropertyChanged(nameof(CardTitleFontSize));
    }

    public void SetCardScaleIndex(int index, bool persist = true)
    {
        int clamped = Math.Clamp(index, 0, ScaleSteps.Length - 1);
        if (CardScaleIndex != clamped)
            CardScaleIndex = clamped;

        if (persist && _settings.LibraryCardScaleIndex != clamped)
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

    partial void OnSearchQueryChanged(string value) => RebuildCards();
    partial void OnSortIndexChanged(int value) => RebuildCards();

    public void Refresh()
    {
        _allEntries = _libraryRepo.GetAll();
        RebuildCards();
    }

    private void RebuildCards()
    {
        Cards.Clear();
        IsEmpty = _allEntries.Count == 0;
        if (IsEmpty) return;

        IEnumerable<LibraryEntry> query = _allEntries;

        var q = SearchQuery.Trim();
        if (!string.IsNullOrEmpty(q))
        {
            query = query.Where(e => e.Title.Contains(q, StringComparison.OrdinalIgnoreCase));
        }

        query = SortIndex switch
        {
            1 => query.OrderBy(e => e.Title, NaturalSortComparer.Instance),
            2 => query.OrderByDescending(e => e.TotalPages > 0 ? (double)e.CurrentPage / e.TotalPages : 0.0),
            _ => query.OrderByDescending(e => e.LastOpenedUtc)
        };

        foreach (var entry in query)
        {
            Cards.Add(new LibraryCardViewModel(
                entry,
                _loc,
                fp => ComicOpenRequested?.Invoke(fp),
                fp => OpenInExplorerRequested?.Invoke(fp),
                ShowMetadataModal,
                fp => CopyPathRequested?.Invoke(fp),
                fp => SendToBatchExportRequested?.Invoke(fp),
                RemoveEntry));
        }
    }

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
        _libraryRepo.Remove(filePath);
        Refresh();
    }

    public void ClearAll()
    {
        _libraryRepo.ClearAll();
        Refresh();
    }
}
