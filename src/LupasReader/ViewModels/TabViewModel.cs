using CommunityToolkit.Mvvm.ComponentModel;
using LupasReader.Services;

namespace LupasReader.ViewModels;

public sealed partial class TabViewModel : ViewModelBase, IDisposable
{
    private readonly LocalizationService _loc;

    public string Id { get; } = Guid.NewGuid().ToString("N")[..8];

    [ObservableProperty] private bool _isReaderMode;
    [ObservableProperty] private bool _isEpubMode;
    [ObservableProperty] private bool _isExplorerMode;
    [ObservableProperty] private bool _isActive;
    [ObservableProperty] private ReaderViewModel? _reader;
    [ObservableProperty] private EpubReaderViewModel? _epubReader;
    [ObservableProperty] private ExplorerViewModel? _explorer;
    [ObservableProperty] private string _title;
    [ObservableProperty] private string _toolTipText;

    public string? PendingPath { get; private set; }
    public int PendingPage { get; private set; }
    public bool PendingAddToLibrary { get; private set; } = true;
    public bool IsPending => !string.IsNullOrEmpty(PendingPath);
    public bool IsPendingExplorer => PendingPath?.StartsWith("explorer://", StringComparison.OrdinalIgnoreCase) == true;

    public bool IsAnyReaderMode => IsReaderMode || IsEpubMode || IsExplorerMode || IsPending;

    public TabViewModel(LocalizationService loc)
    {
        _loc = loc;
        _title = loc["tabs.library"];
        _toolTipText = loc["tabs.library"];
        _loc.PropertyChanged += (_, _) =>
        {
            if (IsExplorerMode || IsPendingExplorer)
            {
                Title = _loc["tabs.explorer"];
                if (IsExplorerMode)
                    ToolTipText = _loc["tabs.explorer"];
            }
            else if (!IsReaderMode && !IsEpubMode && !IsPending)
            {
                Title = _loc["tabs.library"];
                ToolTipText = _loc["tabs.library"];
            }
        };
    }

    public void SetPending(string path, int page = 0, bool addToLibrary = true)
    {
        ClearPending();
        PendingPath = path;
        PendingPage = page;
        PendingAddToLibrary = addToLibrary;
        if (IsPendingExplorer)
        {
            string dir = path["explorer://".Length..];
            Title = _loc["tabs.explorer"];
            ToolTipText = string.IsNullOrWhiteSpace(dir) ? _loc["tabs.explorer"] : dir;
        }
        else
        {
            string clean = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string name = Path.GetFileNameWithoutExtension(clean);
            Title = string.IsNullOrWhiteSpace(name) ? Path.GetFileName(clean) : name;
            ToolTipText = path;
        }
        OnPropertyChanged(nameof(IsAnyReaderMode));
    }

    public void ClearPending()
    {
        PendingPath = null;
        PendingPage = 0;
        PendingAddToLibrary = true;
    }

    public void SetReader(ReaderViewModel reader)
    {
        ClearPending();
        Reader?.Dispose();
        EpubReader?.SaveProgressNow();
        EpubReader?.Dispose();
        EpubReader = null;
        IsEpubMode = false;
        Explorer = null;
        IsExplorerMode = false;
        Reader = reader;
        IsReaderMode = true;
        Title = reader.ComicTitle;
        ToolTipText = reader.ComicPath;
        OnPropertyChanged(nameof(IsAnyReaderMode));
    }

    public void SetEpubReader(EpubReaderViewModel epubReader)
    {
        ClearPending();
        Reader?.SaveProgressNow();
        Reader?.Dispose();
        Reader = null;
        IsReaderMode = false;
        Explorer = null;
        IsExplorerMode = false;
        EpubReader?.Dispose();
        EpubReader = epubReader;
        IsEpubMode = true;
        Title = epubReader.BookTitle;
        ToolTipText = epubReader.BookPath;
        OnPropertyChanged(nameof(IsAnyReaderMode));
    }

    public void SetExplorer(ExplorerViewModel explorer)
    {
        ClearPending();
        Reader?.SaveProgressNow();
        Reader?.Dispose();
        Reader = null;
        IsReaderMode = false;
        EpubReader?.SaveProgressNow();
        EpubReader?.Dispose();
        EpubReader = null;
        IsEpubMode = false;
        Explorer = explorer;
        IsExplorerMode = true;
        Title = _loc["tabs.explorer"];
        ToolTipText = _loc["tabs.explorer"];
        OnPropertyChanged(nameof(IsAnyReaderMode));
    }

    public void ResetToLibrary()
    {
        ClearPending();
        Reader?.SaveProgressNow();
        Reader?.Dispose();
        Reader = null;
        IsReaderMode = false;
        EpubReader?.SaveProgressNow();
        EpubReader?.Dispose();
        EpubReader = null;
        IsEpubMode = false;
        Explorer = null;
        IsExplorerMode = false;
        Title = _loc["tabs.library"];
        ToolTipText = _loc["tabs.library"];
        OnPropertyChanged(nameof(IsAnyReaderMode));
    }

    public void Dispose()
    {
        Reader?.SaveProgressNow();
        Reader?.Dispose();
        Reader = null;
        EpubReader?.SaveProgressNow();
        EpubReader?.Dispose();
        EpubReader = null;
    }
}
