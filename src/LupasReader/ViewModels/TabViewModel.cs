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

    public bool IsAnyReaderMode => IsReaderMode || IsEpubMode || IsExplorerMode;

    public TabViewModel(LocalizationService loc)
    {
        _loc = loc;
        _title = loc["tabs.library"];
        _toolTipText = loc["tabs.library"];
        _loc.PropertyChanged += (_, _) =>
        {
            if (IsExplorerMode)
            {
                Title = _loc["tabs.explorer"];
                ToolTipText = _loc["tabs.explorer"];
            }
            else if (!IsReaderMode && !IsEpubMode)
            {
                Title = _loc["tabs.library"];
                ToolTipText = _loc["tabs.library"];
            }
        };
    }

    public void SetReader(ReaderViewModel reader)
    {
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
