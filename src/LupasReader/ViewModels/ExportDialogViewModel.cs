using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LupasReader.Data;
using LupasReader.Models;
using LupasReader.Services;
using LupasReader.Services.Sources;

namespace LupasReader.ViewModels;

public sealed partial class ExportDialogViewModel : ViewModelBase, IDisposable
{
    private readonly CbzExportService _exportService;
    private readonly EpubExportService _epubExportService;
    private readonly PdfExportService _pdfExportService;
    private readonly SettingsRepository _settingsRepo;
    private readonly LocalizationService _loc;
    private readonly AppSettings _settings;
    private readonly LogService? _logService;

    private IComicSource? _source;
    private ComicImageSettings _filters = new();
    private string _defaultBaseName = "comic_export";
    private CancellationTokenSource? _cts;
    private bool _suppressSave;
    private bool _isPickingFile;

    public LocalizationService Loc => _loc;
    public int MaxThreads { get; } = Math.Max(1, Environment.ProcessorCount);

    [ObservableProperty] private bool _isOpen;
    [ObservableProperty] private bool _isExporting;
    [ObservableProperty] private int _formatIndex; // 0=webp, 1=png
    [ObservableProperty] private int _quality = 78;
    [ObservableProperty] private int _scaleModeIndex; // 0=original, 1=percent, 2=maxWidth, 3=maxHeight
    [ObservableProperty] private int _scaleValue = 75;
    [ObservableProperty] private int _threads = 1;
    [ObservableProperty] private string _filtersSummary = "";
    [ObservableProperty] private double _progressPercent;
    [ObservableProperty] private string _progressText = "0 / 0";
    [ObservableProperty] private string? _statusMessage;

    public bool ShowScaleValue => ScaleModeIndex > 0;
    public string ScaleLabel => ScaleModeIndex switch
    {
        1 => _loc["export.percent"],
        2 => _loc["export.maxWidth"],
        3 => _loc["export.maxHeight"],
        _ => ""
    };
    public string ScaleUnit => ScaleModeIndex == 1 ? "%" : "px";
    public int ScaleMin => ScaleModeIndex == 1 ? 10 : 200;
    public int ScaleMax => ScaleModeIndex == 1 ? 100 : 8000;
    public int ScaleStep => ScaleModeIndex == 1 ? 5 : 100;

    public Func<string, string, Task<string?>>? RequestSaveFilePathAsync { get; set; } // (nombreSugerido, extension)
    public Action<string>? ShowNotification { get; set; }

    public ExportDialogViewModel(
        CbzExportService exportService,
        EpubExportService epubExportService,
        PdfExportService pdfExportService,
        SettingsRepository settingsRepo,
        LocalizationService loc,
        AppSettings settings,
        LogService? logService = null)
    {
        _exportService = exportService;
        _epubExportService = epubExportService;
        _pdfExportService = pdfExportService;
        _settingsRepo = settingsRepo;
        _loc = loc;
        _settings = settings;
        _logService = logService;
        _loc.PropertyChanged += OnLocalizationPropertyChanged;
    }

    private void OnLocalizationPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        => OnPropertyChanged(nameof(ScaleLabel));

    public void OpenForComic(IComicSource source, string comicTitle, ComicImageSettings filters)
    {
        _source = source;
        _filters = filters.Clone();
        string suffix = _settings.ExportFileSuffix ?? "_export";
        _defaultBaseName = (string.IsNullOrWhiteSpace(comicTitle) ? "comic" : comicTitle) + suffix;

        _suppressSave = true;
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

        int defThreads = Math.Max(1, Math.Min(MaxThreads, MaxThreads - 1));
        Threads = _settings.ExportThreads > 0
            ? Math.Clamp(_settings.ExportThreads, 1, MaxThreads)
            : defThreads;

        OnPropertyChanged(nameof(ShowScaleValue));
        OnPropertyChanged(nameof(ScaleLabel));
        OnPropertyChanged(nameof(ScaleUnit));
        OnPropertyChanged(nameof(ScaleMin));
        OnPropertyChanged(nameof(ScaleMax));
        OnPropertyChanged(nameof(ScaleStep));

        int loadedScaleVal = _settings.ExportScaleValue > 0 ? _settings.ExportScaleValue : 75;
        ScaleValue = ScaleModeIndex > 0 ? Math.Clamp(loadedScaleVal, ScaleMin, ScaleMax) : loadedScaleVal;
        _suppressSave = false;

        UpdateFiltersSummary();
        ProgressPercent = 0;
        ProgressText = $"0 / {source.Pages.Count}";
        StatusMessage = null;
        IsExporting = false;
        IsOpen = true;
    }

    private void UpdateFiltersSummary()
    {
        FiltersSummary = BuildFiltersSummary(_filters, _loc);
    }

    public static string BuildFiltersSummary(ComicImageSettings filters, LocalizationService loc)
    {
        var active = new List<string>();
        if (filters.AutoLevels) active.Add(loc["image.autoLevels"]);
        if (filters.AutoCrop) active.Add(loc["image.autoCrop"]);
        int rot = ((filters.Rotation % 360) + 360) % 360;
        if (rot != 0) active.Add($"{loc["toolbar.rotate"]} ({rot}°)");
        if (filters.Brightness != 100) active.Add($"{loc["image.brightness"]}: {filters.Brightness}");
        if (filters.Contrast != 100) active.Add($"{loc["image.contrast"]}: {filters.Contrast}");
        if (filters.Sharp > 0) active.Add($"{loc["image.sharp"]}: {filters.Sharp}");
        if (filters.Gamma != 100) active.Add($"{loc["image.gamma"]}: {(filters.Gamma / 100.0).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)}");
        if (filters.BlackLevel != 0) active.Add($"{loc["image.blackLevel"]}: {(filters.BlackLevel / 100.0).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)}");
        if (filters.Exposure != 0) active.Add($"{loc["image.exposure"]}: {(filters.Exposure / 10.0).ToString("+0.0;-0.0;0.0", System.Globalization.CultureInfo.InvariantCulture)} EV");
        if (filters.TempOriginal != filters.TempIntended)
            active.Add($"{loc["image.colorTempGroup"]}: {filters.TempOriginal} K → {filters.TempIntended} K");
        if (filters.Saturation != 100) active.Add($"{loc["image.saturation"]}: {filters.Saturation}%");
        if (filters.WarmPaperFilter) active.Add(loc["image.warmPaper"]);
        if (filters.GrayscaleCleanFilter) active.Add(loc["image.grayscaleClean"]);
        if (filters.InvertColorsFilter) active.Add(loc["image.invertColors"]);

        return active.Count == 0
            ? loc["export.filtersNone"]
            : $"{loc["export.filtersPrefix"]} {string.Join(" · ", active)}";
    }

    partial void OnFormatIndexChanged(int value)
    {
        if (_suppressSave) return;
        string fmt = value switch { 1 => "png", 2 => "jpg", _ => "webp" };
        int nextQuality = value == 1 ? 80 : (value == 2 ? 85 : 78);
        _suppressSave = true;
        try
        {
            Quality = nextQuality;
        }
        finally
        {
            _suppressSave = false;
        }
        _settings.ExportFormat = fmt;
        _settings.ExportQuality = nextQuality;
        _settingsRepo.Set(nameof(AppSettings.ExportFormat), fmt);
        _settingsRepo.Set(nameof(AppSettings.ExportQuality), nextQuality);
    }

    partial void OnQualityChanged(int value)
    {
        if (_suppressSave) return;
        _settings.ExportQuality = value;
        _settingsRepo.Set(nameof(AppSettings.ExportQuality), value);
    }

    partial void OnScaleModeIndexChanged(int value)
    {
        if (_suppressSave) return;
        string mode = value switch
        {
            1 => "percent",
            2 => "maxWidth",
            3 => "maxHeight",
            _ => "original"
        };

        _settings.ExportScaleMode = mode;
        _settingsRepo.Set(nameof(AppSettings.ExportScaleMode), mode);

        // Emitir límites antes de asignar ScaleValue para que NumericUpDown (TwoWay)
        // no coaccione el nuevo valor contra el rango anterior y sobrescriba SQLite.
        int nextVal = value switch
        {
            1 => 75,
            2 => 1600,
            3 => 2160,
            _ => ScaleValue
        };
        if (value > 0)
            nextVal = Math.Clamp(nextVal, ScaleMin, ScaleMax);

        _suppressSave = true;
        try
        {
            OnPropertyChanged(nameof(ShowScaleValue));
            OnPropertyChanged(nameof(ScaleLabel));
            OnPropertyChanged(nameof(ScaleUnit));
            OnPropertyChanged(nameof(ScaleMin));
            OnPropertyChanged(nameof(ScaleMax));
            OnPropertyChanged(nameof(ScaleStep));
            ScaleValue = nextVal;
        }
        finally
        {
            _suppressSave = false;
        }

        if (value > 0)
        {
            _settings.ExportScaleValue = nextVal;
            _settingsRepo.Set(nameof(AppSettings.ExportScaleValue), nextVal);
        }
    }

    partial void OnScaleValueChanged(int value)
    {
        if (_suppressSave) return;
        int clamped = ScaleModeIndex > 0 ? Math.Clamp(value, ScaleMin, ScaleMax) : value;
        _settings.ExportScaleValue = clamped;
        _settingsRepo.Set(nameof(AppSettings.ExportScaleValue), clamped);
    }

    partial void OnThreadsChanged(int value)
    {
        if (_suppressSave) return;
        _settings.ExportThreads = value;
        _settingsRepo.Set(nameof(AppSettings.ExportThreads), value);
    }

    [RelayCommand]
    private Task StartExportEpubAsync() => ExportCoreAsync("epub");

    [RelayCommand]
    private Task StartExportPdfAsync() => ExportCoreAsync("pdf");

    [RelayCommand]
    private Task StartExportAsync() => ExportCoreAsync("cbz");

    private async Task ExportCoreAsync(string format)
    {
        var source = _source;
        if (IsExporting || _isPickingFile || source is null || source.Pages.Count == 0 || RequestSaveFilePathAsync is null)
            return;

        string extension = format;
        string? outPath;
        _isPickingFile = true;
        try
        {
            outPath = await RequestSaveFilePathAsync(_defaultBaseName + "." + extension, extension);
        }
        finally
        {
            _isPickingFile = false;
        }

        if (string.IsNullOrWhiteSpace(outPath) || _disposed || !IsOpen || !ReferenceEquals(_source, source))
            return;

        IsExporting = true;
        StatusMessage = null;
        ProgressPercent = 0;
        ProgressText = $"0 / {source.Pages.Count} (0%)";

        _cts = new CancellationTokenSource();
        var options = new ExportOptions
        {
            OutputPath = outPath,
            Format = FormatIndex switch { 1 => "png", 2 => "jpg", _ => "webp" },
            Quality = Quality,
            ScaleMode = ScaleModeIndex switch
            {
                1 => "percent",
                2 => "maxWidth",
                3 => "maxHeight",
                _ => "original"
            },
            ScaleValue = ScaleValue,
            Threads = Threads,
            Filters = _filters.Clone()
        };

        var progress = new Progress<(int Current, int Total)>(p =>
        {
            double pct = p.Total > 0 ? Math.Round(p.Current * 100.0 / p.Total) : 0;
            ProgressPercent = pct;
            ProgressText = $"{p.Current} / {p.Total} ({pct:0}%)";
        });

        try
        {
            switch (format)
            {
                case "epub":
                    await _epubExportService.ExportAsync(source, options, progress, _cts.Token);
                    break;
                case "pdf":
                    await _pdfExportService.ExportAsync(source, options, progress, _cts.Token);
                    break;
                default:
                    await _exportService.ExportAsync(source, options, progress, _cts.Token);
                    break;
            }
            IsExporting = false;
            IsOpen = false;
            _source = null;
            ShowNotification?.Invoke(_loc.Translate("export.done", ("path", outPath)));
        }
        catch (OperationCanceledException)
        {
            IsExporting = false;
            ProgressPercent = 0;
            StatusMessage = _loc["err.exportCancelled"];
        }
        catch (Exception ex)
        {
            _logService?.Error("Export", $"Error exporting '{format}' to '{outPath}'", ex);
            IsExporting = false;
            StatusMessage = _loc.Translate("err.export", ("error", ex.Message));
        }
        finally
        {
            _cts?.Dispose();
            _cts = null;
        }
    }

    private bool _disposed;

    [RelayCommand]
    private void CancelOrClose()
    {
        if (IsExporting)
        {
            try { _cts?.Cancel(); } catch (ObjectDisposedException) { }
        }
        else
        {
            IsOpen = false;
            _source = null;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _loc.PropertyChanged -= OnLocalizationPropertyChanged;
        try { _cts?.Cancel(); } catch (ObjectDisposedException) { }
        _source = null;
    }
}
