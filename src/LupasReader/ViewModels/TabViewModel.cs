using CommunityToolkit.Mvvm.ComponentModel;
using LupasReader.Services;

namespace LupasReader.ViewModels;

public sealed partial class TabViewModel : ViewModelBase, IDisposable
{
    private readonly LocalizationService _loc;
    private bool _ownsExplorer;
    private bool _disposed;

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
        _loc.PropertyChanged += OnLocalizationPropertyChanged;
    }

    public static string FormatExplorerTabTitle(string? path, string fallbackTitle)
    {
        if (string.IsNullOrWhiteSpace(path))
            return $"📁 {fallbackTitle}";

        string trimmed = path.Trim();
        string withoutTrailing = trimmed.TrimEnd('/', '\\');

        if (string.IsNullOrEmpty(withoutTrailing))
            return "📁 /";

        if (withoutTrailing.Length == 2 && char.IsLetter(withoutTrailing[0]) && withoutTrailing[1] == ':')
            return $"📁 {char.ToUpperInvariant(withoutTrailing[0])}:\\";

        int lastSep = withoutTrailing.LastIndexOfAny(['/', '\\']);
        string dirName = lastSep >= 0 ? withoutTrailing[(lastSep + 1)..] : withoutTrailing;
        if (string.IsNullOrWhiteSpace(dirName))
            return $"📁 {withoutTrailing}";

        return $"📁 {dirName}";
    }

    public void UpdateExplorerTitle(string? path)
    {
        Title = FormatExplorerTabTitle(path, _loc["tabs.explorer"]);
        ToolTipText = string.IsNullOrWhiteSpace(path) ? _loc["tabs.explorer"] : path;
    }

    private void OnLocalizationPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (_disposed) return;

        if (IsExplorerMode)
        {
            var explorer = Explorer;
            UpdateExplorerTitle(explorer?.CurrentPath);
        }
        else if (IsPendingExplorer)
        {
            if (PendingPath is { Length: >= 11 } pending)
                UpdateExplorerTitle(pending["explorer://".Length..]);
        }
        else if (!IsReaderMode && !IsEpubMode && !IsPending)
        {
            Title = _loc["tabs.library"];
            ToolTipText = _loc["tabs.library"];
        }
    }

    public void SetPending(string path, int page = 0, bool addToLibrary = true)
    {
        ClearPending();
        PendingPath = path;
        PendingPage = page;
        PendingAddToLibrary = addToLibrary;
        if (IsPendingExplorer)
        {
            UpdateExplorerTitle(path["explorer://".Length..]);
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
        if (!ReferenceEquals(Reader, reader))
        {
            Reader?.SaveProgressNow();
            Reader?.Dispose();
        }
        EpubReader?.SaveProgressNow();
        EpubReader?.Dispose();
        EpubReader = null;
        IsEpubMode = false;
        ReleaseExplorer();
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
        ReleaseExplorer();
        if (!ReferenceEquals(EpubReader, epubReader))
        {
            EpubReader?.SaveProgressNow();
            EpubReader?.Dispose();
        }
        EpubReader = epubReader;
        IsEpubMode = true;
        Title = epubReader.BookTitle;
        ToolTipText = epubReader.BookPath;
        OnPropertyChanged(nameof(IsAnyReaderMode));
    }

    public void SetExplorer(ExplorerViewModel explorer, bool ownsInstance = false)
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
        if (!ReferenceEquals(Explorer, explorer))
            ReleaseExplorer();
        Explorer = explorer;
        _ownsExplorer = ownsInstance;
        IsExplorerMode = true;
        UpdateExplorerTitle(explorer.CurrentPath);
        OnPropertyChanged(nameof(IsAnyReaderMode));
    }

    private void ReleaseExplorer()
    {
        var exp = Explorer;
        bool shouldDispose = _ownsExplorer;
        Explorer = null;
        _ownsExplorer = false;
        IsExplorerMode = false;
        if (shouldDispose && exp is not null)
            exp.Dispose();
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
        ReleaseExplorer();
        Title = _loc["tabs.library"];
        ToolTipText = _loc["tabs.library"];
        OnPropertyChanged(nameof(IsAnyReaderMode));
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _loc.PropertyChanged -= OnLocalizationPropertyChanged;
        Reader?.SaveProgressNow();
        Reader?.Dispose();
        Reader = null;
        IsReaderMode = false;
        EpubReader?.SaveProgressNow();
        EpubReader?.Dispose();
        EpubReader = null;
        IsEpubMode = false;
        // Dispose only non-singleton Explorer instances owned by this tab.
        ReleaseExplorer();
    }
}
