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
    public Bitmap? CoverImage { get; }
    public bool HasCover => CoverImage is not null;
    public Stretch CoverStretch => CoverImage is not null && CoverImage.PixelSize.Width > CoverImage.PixelSize.Height
        ? Stretch.Uniform
        : Stretch.UniformToFill;

    private readonly Action<string> _openAction;
    private readonly Action<string> _removeAction;

    public LibraryCardViewModel(
        LibraryEntry entry,
        LocalizationService loc,
        Action<string> openAction,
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

        if (entry.CoverBytes is { Length: > 0 })
        {
            try
            {
                using var ms = new MemoryStream(entry.CoverBytes);
                CoverImage = Bitmap.DecodeToWidth(ms, 220);
            }
            catch
            {
                CoverImage = null;
            }
        }

        _openAction = openAction;
        _removeAction = removeAction;
    }

    [RelayCommand]
    private void Open() => _openAction(FilePath);

    [RelayCommand]
    private void ShowInFolder() => PlatformService.ShowInFolder(FilePath);

    [RelayCommand]
    private void Remove() => _removeAction(FilePath);
}

public sealed partial class LibraryViewModel : ViewModelBase
{
    private readonly LibraryRepository _libraryRepo;
    private readonly LocalizationService _loc;
    private List<LibraryEntry> _allEntries = [];

    [ObservableProperty] private string _searchQuery = "";
    [ObservableProperty] private int _sortIndex = 0; // 0: Recent, 1: Name, 2: Progress
    [ObservableProperty] private bool _isEmpty = true;

    public ObservableCollection<LibraryCardViewModel> Cards { get; } = [];
    public LocalizationService Loc => _loc;

    public event Action<string>? ComicOpenRequested;

    public LibraryViewModel(LibraryRepository libraryRepo, LocalizationService loc)
    {
        _libraryRepo = libraryRepo;
        _loc = loc;
        _loc.PropertyChanged += (_, _) => RebuildCards();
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
                RemoveEntry));
        }
    }

    private void RemoveEntry(string filePath)
    {
        _libraryRepo.Remove(filePath);
        Refresh();
    }
}
