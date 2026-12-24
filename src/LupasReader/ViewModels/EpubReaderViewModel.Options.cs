using System.Collections.ObjectModel;
using System.ComponentModel;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LupasReader.Data;
using LupasReader.Models;
using LupasReader.Services;
using LupasReader.Services.Epub;

namespace LupasReader.ViewModels;

public sealed partial class EpubReaderViewModel
{
    [RelayCommand]
    public void ToggleToc() => IsTocVisible = !IsTocVisible;

    [RelayCommand]
    public void ToggleOptions() => IsOptionsOpen = !IsOptionsOpen;

    [RelayCommand]
    public void ToggleJustify() => JustifyText = !JustifyText;

    [RelayCommand]
    public void ToggleClickToTurnPage() => ClickToTurnPage = !ClickToTurnPage;

    private void SaveBookOptions()
    {
        if (_disposed || _suppressOptionSave || IsNotInLibrary) return;
        _hasPendingBookOptionsSave = false;
        CancelAndDisposeCts(ref _bookOptionsSaveCts);
        _libraryRepo.SaveEbookSettings(BookPath, _ebookSettings);
    }

    private void ScheduleSaveBookOptions()
    {
        if (_disposed || _suppressOptionSave || IsNotInLibrary) return;
        _hasPendingBookOptionsSave = true;
        CancelAndDisposeCts(ref _bookOptionsSaveCts);
        var cts = new CancellationTokenSource();
        _bookOptionsSaveCts = cts;
        var ct = cts.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(300, ct).ConfigureAwait(false);
                if (ct.IsCancellationRequested || _disposed || !_hasPendingBookOptionsSave || IsNotInLibrary)
                    return;
                _hasPendingBookOptionsSave = false;
                _libraryRepo.SaveEbookSettings(BookPath, _ebookSettings);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                _logService?.Warn("EPUB", "No se pudieron guardar las opciones del libro", ex);
            }
        }, ct);
    }

    private void FlushPendingBookOptionsSave()
    {
        CancelAndDisposeCts(ref _bookOptionsSaveCts);
        if (!_hasPendingBookOptionsSave || IsNotInLibrary) return;
        _hasPendingBookOptionsSave = false;
        try { _libraryRepo.SaveEbookSettings(BookPath, _ebookSettings); }
        catch (Exception ex) { _logService?.Warn("EPUB", "Error al vaciar opciones pendientes del libro", ex); }
    }

    private void ScheduleTtsSettingsSave(bool respeak)
    {
        _hasPendingTtsSettingsSave = true;
        CancelAndDisposeCts(ref _ttsSettingsSaveCts);
        var saveCts = new CancellationTokenSource();
        _ttsSettingsSaveCts = saveCts;
        var saveCt = saveCts.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(300, saveCt).ConfigureAwait(false);
                if (saveCt.IsCancellationRequested || _disposed || !_hasPendingTtsSettingsSave)
                    return;
                PersistPendingTtsSettings();
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                _logService?.Warn("TTS", "No se pudieron guardar los ajustes TTS", ex);
            }
        }, saveCt);

        if (respeak)
        {
            CancelAndDisposeCts(ref _ttsRespeakDebounceCts);
            var respeakCts = new CancellationTokenSource();
            _ttsRespeakDebounceCts = respeakCts;
            var respeakCt = respeakCts.Token;
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(250, respeakCt).ConfigureAwait(false);
                    if (respeakCt.IsCancellationRequested || _disposed) return;
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (!_disposed && IsTtsPlaying && !IsTtsPaused)
                            RespeakCurrentTtsBlock();
                    });
                }
                catch (OperationCanceledException) { }
            }, respeakCt);
        }
    }

    private void PersistPendingTtsSettings()
    {
        _hasPendingTtsSettingsSave = false;
        _settingsRepo.Set(nameof(AppSettings.TtsRate), _settings.TtsRate);
        _settingsRepo.Set(nameof(AppSettings.TtsVolume), _settings.TtsVolume);
        _settingsRepo.Set(nameof(AppSettings.TtsPitch), _settings.TtsPitch);
        _settingsRepo.Set(nameof(AppSettings.TtsParagraphPauseMs), _settings.TtsParagraphPauseMs);
    }

    private void FlushPendingTtsSettingsSave()
    {
        CancelAndDisposeCts(ref _ttsSettingsSaveCts);
        CancelAndDisposeCts(ref _ttsRespeakDebounceCts);
        if (!_hasPendingTtsSettingsSave) return;
        try { PersistPendingTtsSettings(); }
        catch (Exception ex) { _logService?.Warn("TTS", "Error al vaciar ajustes TTS pendientes", ex); }
    }

    private static void CancelAndDisposeCts(ref CancellationTokenSource? cts)
    {
        var old = Interlocked.Exchange(ref cts, null);
        if (old is null) return;
        try { old.Cancel(); } catch (ObjectDisposedException) { }
        try { old.Dispose(); } catch (ObjectDisposedException) { }
    }

    [RelayCommand]
    private void AddToLibrary()
    {
        if (!IsNotInLibrary) return;
        var comicImg = ComicImageSettings.FromDefaults(_settings);
        _libraryRepo.TouchOpened(BookPath, TotalChapters, comicImg, _book.Metadata);
        _libraryRepo.SaveEbookSettings(BookPath, _ebookSettings);
        _libraryRepo.UpdateProgress(BookPath, CurrentChapterIndex, TotalChapters);
        var cover = _book.GetOrRenderCoverBytes();
        if (cover is { Length: > 0 })
            _libraryRepo.UpdateCoverIfMissing(BookPath, cover);
        IsNotInLibrary = false;
        AddedToLibrary?.Invoke();
        ShowHud(_loc["library.addedToLibrary"], force: true);
    }

    partial void OnClickToTurnPageChanged(bool value)
    {
        if (_suppressOptionSave) return;
        _ebookSettings.ClickToTurnPage = value;
        SaveBookOptions();
    }

    [RelayCommand]
    public void ToggleShowHighlights() => ShowHighlights = !ShowHighlights;

    partial void OnShowHighlightsChanged(bool value)
    {
        if (!_suppressOptionSave)
        {
            _ebookSettings.ShowHighlights = value;
            SaveBookOptions();
        }
        ContentUpdated?.Invoke();
    }

    [RelayCommand]
    public void DecreaseColumnWidth() => MaxReadingWidth = Math.Max(480, EffectiveColumnWidth - 40);

    [RelayCommand]
    public void IncreaseColumnWidth() => MaxReadingWidth = Math.Min(MaxAvailableColumnWidth, EffectiveColumnWidth + 40);

    [RelayCommand]
    public void IncreaseFont() => FontSize = Math.Min(36, FontSize + 1);

    [RelayCommand]
    public void DecreaseFont() => FontSize = Math.Max(12, FontSize - 1);

    [RelayCommand]
    private void RequestSettings() => SettingsRequested?.Invoke();

    [RelayCommand]
    private void RequestHelp() => HelpRequested?.Invoke();

    [RelayCommand]
    private void RequestFullscreen() => FullscreenRequested?.Invoke();

    [RelayCommand]
    private void OpenFolderInExplorer() => OpenFolderInExplorerRequested?.Invoke(BookPath);

    public void SetProgressRatio(double ratio)
    {
        if (TotalChapters <= 0) return;
        double clamped = Math.Clamp(ratio, 0, 1);
        int ch = Math.Clamp((int)Math.Round(clamped * Math.Max(0, TotalChapters - 1)), 0, TotalChapters - 1);
        GoToChapter(ch);
    }

    public void SetTocWidth(double width, bool persist)
    {
        double maxW = _viewportWidth > 0 ? Math.Max(400, _viewportWidth + TocWidth - 200) : 1600;
        double clamped = Math.Clamp(width, 160, maxW);
        TocWidth = clamped;
        _ebookSettings.TocWidth = clamped;
        if (persist)
            SaveBookOptions();
    }

    partial void OnReadingModeIndexChanged(int value)
    {
        if (value < 0 || value > 1) return;
        var mode = value == 1 ? EpubReadingMode.Paginated : EpubReadingMode.Scroll;
        ReadingMode = mode;
        OnPropertyChanged(nameof(IsScrollMode));
        OnPropertyChanged(nameof(IsPaginatedMode));
        UpdateAvailableColumnWidth();

        if (!_suppressOptionSave)
        {
            _ebookSettings.ReadingMode = mode;
            SaveBookOptions();
        }

        if (IsPaginatedMode)
            RebuildPagination(keepRatio: false);
        else
        {
            VisibleBlocks = _chapterBlocks;
            UpdateStatus();
            NotifyLayoutMetricsChanged();
            ContentUpdated?.Invoke();
        }
    }

    partial void OnThemeIndexChanged(int value)
    {
        if (value < 0 || value > 3) return;
        var theme = (EpubTheme)Math.Clamp(value, 0, 3);
        OnPropertyChanged(nameof(IsCustomTheme));
        if (!_suppressOptionSave)
        {
            _ebookSettings.Theme = theme;
            SaveBookOptions();
        }
        ApplyThemeBrushes();
        ContentUpdated?.Invoke();
    }

    partial void OnFontChoiceIndexChanged(int value)
    {
        if (value < 0 || value >= AvailableFonts.Count) return;
        var choice = AvailableFonts[value];
        if (!_suppressOptionSave)
        {
            _ebookSettings.FontKey = choice.Key;
            SaveBookOptions();
        }
        ApplyFontFamily();
        if (IsPaginatedMode) RebuildPagination(keepRatio: true);
        else ContentUpdated?.Invoke();
    }

    partial void OnJustifyTextChanged(bool value)
    {
        if (!_suppressOptionSave)
        {
            _ebookSettings.Justify = value;
            SaveBookOptions();
        }
        if (IsPaginatedMode) RebuildPagination(keepRatio: true);
        else ContentUpdated?.Invoke();
    }

    partial void OnBoldTextChanged(bool value)
    {
        OnPropertyChanged(nameof(BaseTextWeight));
        OnPropertyChanged(nameof(Heading3Weight));
        OnPropertyChanged(nameof(TableHeaderWeight));
        if (!_suppressOptionSave)
        {
            _ebookSettings.BoldText = value;
            SaveBookOptions();
        }
        if (IsPaginatedMode) RebuildPagination(keepRatio: true);
        else ContentUpdated?.Invoke();
    }

    partial void OnCustomBgColorChanged(Color value)
    {
        string hex = $"#{value.R:X2}{value.G:X2}{value.B:X2}";
        if (!_suppressOptionSave)
        {
            _ebookSettings.CustomBg = hex;
            SaveBookOptions();
        }
        if (ThemeIndex == 3)
        {
            ApplyThemeBrushes();
            ContentUpdated?.Invoke();
        }
    }

    partial void OnCustomFgColorChanged(Color value)
    {
        string hex = $"#{value.R:X2}{value.G:X2}{value.B:X2}";
        if (!_suppressOptionSave)
        {
            _ebookSettings.CustomFg = hex;
            SaveBookOptions();
        }
        if (ThemeIndex == 3)
        {
            ApplyThemeBrushes();
            ContentUpdated?.Invoke();
        }
    }

    partial void OnFontSizeChanged(double value)
    {
        double clamped = Math.Round(Math.Clamp(value, 12, 36), 0);
        if (!_suppressOptionSave)
        {
            _ebookSettings.FontSize = clamped;
            ScheduleSaveBookOptions();
        }
        if (IsPaginatedMode) RebuildPagination(keepRatio: true);
        else ContentUpdated?.Invoke();
    }

    partial void OnLineHeightChanged(double value)
    {
        double clamped = Math.Round(Math.Clamp(value, 1.2, 2.4), 2);
        if (!_suppressOptionSave)
        {
            _ebookSettings.LineHeight = clamped;
            ScheduleSaveBookOptions();
        }
        if (IsPaginatedMode) RebuildPagination(keepRatio: true);
        else ContentUpdated?.Invoke();
    }

    partial void OnParagraphSpacingChanged(double value)
    {
        double clamped = Math.Round(Math.Clamp(value, 0, 24), 1);
        if (!_suppressOptionSave)
        {
            _ebookSettings.ParagraphSpacing = clamped;
            ScheduleSaveBookOptions();
        }
        if (IsPaginatedMode) RebuildPagination(keepRatio: true);
        else ContentUpdated?.Invoke();
    }

    partial void OnFirstLineIndentChanged(double value)
    {
        double clamped = Math.Round(Math.Clamp(value, 0, 3.0), 2);
        if (!_suppressOptionSave)
        {
            _ebookSettings.FirstLineIndent = clamped;
            ScheduleSaveBookOptions();
        }
        if (IsPaginatedMode) RebuildPagination(keepRatio: true);
        else ContentUpdated?.Invoke();
    }

    partial void OnHyphenationChanged(bool value)
    {
        if (!_suppressOptionSave)
        {
            _ebookSettings.Hyphenation = value;
            SaveBookOptions();
        }
        if (IsPaginatedMode) RebuildPagination(keepRatio: true);
        else ContentUpdated?.Invoke();
    }

    partial void OnRespectPublisherCssChanged(bool value)
    {
        if (!_suppressOptionSave)
        {
            _ebookSettings.RespectPublisherCss = value;
            SaveBookOptions();
        }
        if (IsPaginatedMode) RebuildPagination(keepRatio: true);
        else ContentUpdated?.Invoke();
    }

    partial void OnAvoidWidowsOrphansChanged(bool value)
    {
        if (!_suppressOptionSave)
        {
            _ebookSettings.AvoidWidowsOrphans = value;
            SaveBookOptions();
        }
        if (IsPaginatedMode) RebuildPagination(keepRatio: true);
        else ContentUpdated?.Invoke();
    }

    [RelayCommand]
    private void ResetAllOptions()
    {
        var defaults = EbookReaderSettings.FromDefaults(_settings);
        _suppressOptionSave = true;
        try
        {
            ReadingModeIndex = defaults.ReadingMode == EpubReadingMode.Paginated ? 1 : 0;
            ReadingMode = defaults.ReadingMode;
            OnPropertyChanged(nameof(IsScrollMode));
            OnPropertyChanged(nameof(IsPaginatedMode));
            ThemeIndex = (int)defaults.Theme;
            FontChoiceIndex = EpubFontService.FindFontIndex(defaults.FontKey, AvailableFonts, defaults.FontFamily);
            JustifyText = defaults.Justify;
            BoldText = defaults.BoldText;
            CustomBgColor = Color.TryParse(defaults.CustomBg, out var cbg) ? cbg : Color.Parse("#FAF9F5");
            CustomFgColor = Color.TryParse(defaults.CustomFg, out var cfg) ? cfg : Color.Parse("#1F1F24");
            FontSize = defaults.FontSize;
            LineHeight = defaults.LineHeight;
            MaxReadingWidth = Math.Clamp(defaults.MaxWidth, 480, Math.Max(480, MaxAvailableColumnWidth));
            MarginTop = defaults.MarginTop;
            MarginBottom = defaults.MarginBottom;
            MarginLeft = defaults.MarginLeft;
            MarginRight = defaults.MarginRight;
            ParagraphSpacing = defaults.ParagraphSpacing;
            FirstLineIndent = defaults.FirstLineIndent;
            Hyphenation = defaults.Hyphenation;
            AvoidWidowsOrphans = defaults.AvoidWidowsOrphans;
            RespectPublisherCss = defaults.RespectPublisherCss;

            _ebookSettings.ReadingMode = defaults.ReadingMode;
            _ebookSettings.Theme = defaults.Theme;
            _ebookSettings.FontFamily = defaults.FontFamily;
            _ebookSettings.FontKey = defaults.FontKey;
            _ebookSettings.Justify = defaults.Justify;
            _ebookSettings.BoldText = defaults.BoldText;
            _ebookSettings.CustomBg = defaults.CustomBg;
            _ebookSettings.CustomFg = defaults.CustomFg;
            _ebookSettings.FontSize = defaults.FontSize;
            _ebookSettings.LineHeight = defaults.LineHeight;
            _ebookSettings.MaxWidth = defaults.MaxWidth;
            _ebookSettings.MarginTop = defaults.MarginTop;
            _ebookSettings.MarginBottom = defaults.MarginBottom;
            _ebookSettings.MarginLeft = defaults.MarginLeft;
            _ebookSettings.MarginRight = defaults.MarginRight;
            _ebookSettings.ParagraphSpacing = defaults.ParagraphSpacing;
            _ebookSettings.FirstLineIndent = defaults.FirstLineIndent;
            _ebookSettings.Hyphenation = defaults.Hyphenation;
            _ebookSettings.AvoidWidowsOrphans = defaults.AvoidWidowsOrphans;
            _ebookSettings.RespectPublisherCss = defaults.RespectPublisherCss;
        }
        finally
        {
            _suppressOptionSave = false;
        }

        ApplyThemeBrushes();
        ApplyFontFamily();
        UpdateAvailableColumnWidth();
        SaveBookOptions();

        if (IsPaginatedMode)
        {
            RebuildPagination(keepRatio: true);
        }
        else
        {
            VisibleBlocks = _chapterBlocks;
            UpdateStatus();
            NotifyLayoutMetricsChanged();
            ContentUpdated?.Invoke();
        }
    }

    partial void OnIsTocVisibleChanged(bool value)
    {
        if (!_suppressOptionSave)
        {
            _ebookSettings.TocVisible = value;
            SaveBookOptions();
        }
    }

    partial void OnSidePanelTabIndexChanged(int value)
    {
        int clamped = Math.Clamp(value, 0, 1);
        OnPropertyChanged(nameof(IsSideTocTab));
        OnPropertyChanged(nameof(IsSideAnnotationsTab));
        if (!_suppressOptionSave)
        {
            _ebookSettings.SidePanelTabIndex = clamped;
            SaveBookOptions();
        }
    }

    partial void OnMaxReadingWidthChanged(double value)
    {
        double clamped = Math.Round(Math.Clamp(value, 480, 4000), 0);
        OnPropertyChanged(nameof(EffectiveColumnWidth));
        OnPropertyChanged(nameof(ActivePanelWidth));
        if (!_suppressOptionSave && !_isUpdatingColumnLimit)
        {
            _ebookSettings.MaxWidth = clamped;
            ScheduleSaveBookOptions();
        }
        if (IsPaginatedMode) RebuildPagination(keepRatio: true);
        else ContentUpdated?.Invoke();
    }

    partial void OnMarginTopChanged(double value)
    {
        double clamped = Math.Round(Math.Clamp(value, 0, 140), 0);
        OnPropertyChanged(nameof(PagePadding));
        NotifyLayoutMetricsChanged();
        if (!_suppressOptionSave)
        {
            _ebookSettings.MarginTop = clamped;
            ScheduleSaveBookOptions();
        }
        if (IsPaginatedMode) RebuildPagination(keepRatio: true);
    }

    partial void OnMarginBottomChanged(double value)
    {
        double clamped = Math.Round(Math.Clamp(value, 0, 140), 0);
        OnPropertyChanged(nameof(PagePadding));
        NotifyLayoutMetricsChanged();
        if (!_suppressOptionSave)
        {
            _ebookSettings.MarginBottom = clamped;
            ScheduleSaveBookOptions();
        }
        if (IsPaginatedMode) RebuildPagination(keepRatio: true);
    }

    partial void OnMarginLeftChanged(double value)
    {
        double clamped = Math.Round(Math.Clamp(value, 0, 180), 0);
        OnPropertyChanged(nameof(PagePadding));
        UpdateAvailableColumnWidth();
        NotifyLayoutMetricsChanged();
        if (!_suppressOptionSave)
        {
            _ebookSettings.MarginLeft = clamped;
            ScheduleSaveBookOptions();
        }
        if (IsPaginatedMode) RebuildPagination(keepRatio: true);
    }

    partial void OnMarginRightChanged(double value)
    {
        double clamped = Math.Round(Math.Clamp(value, 0, 180), 0);
        OnPropertyChanged(nameof(PagePadding));
        UpdateAvailableColumnWidth();
        NotifyLayoutMetricsChanged();
        if (!_suppressOptionSave)
        {
            _ebookSettings.MarginRight = clamped;
            ScheduleSaveBookOptions();
        }
        if (IsPaginatedMode) RebuildPagination(keepRatio: true);
    }

    private void ApplyThemeBrushes()
    {
        switch ((EpubTheme)Math.Clamp(ThemeIndex, 0, 3))
        {
            case EpubTheme.Light:
                PageBgBrush = new ImmutableSolidColorBrush(Color.Parse("#FAF9F5"));
                PageTextBrush = new ImmutableSolidColorBrush(Color.Parse("#1F1F24"));
                PageMutedBrush = new ImmutableSolidColorBrush(Color.Parse("#606070"));
                PageQuoteBgBrush = new ImmutableSolidColorBrush(Color.Parse("#EFECE4"));
                break;
            case EpubTheme.Sepia:
                PageBgBrush = new ImmutableSolidColorBrush(Color.Parse("#F4ECD8"));
                PageTextBrush = new ImmutableSolidColorBrush(Color.Parse("#3B2F23"));
                PageMutedBrush = new ImmutableSolidColorBrush(Color.Parse("#7A6752"));
                PageQuoteBgBrush = new ImmutableSolidColorBrush(Color.Parse("#EADEC3"));
                break;
            case EpubTheme.Custom:
                PageBgBrush = new ImmutableSolidColorBrush(CustomBgColor);
                PageTextBrush = new ImmutableSolidColorBrush(CustomFgColor);
                PageMutedBrush = new ImmutableSolidColorBrush(BlendColor(CustomFgColor, CustomBgColor, 0.55));
                PageQuoteBgBrush = new ImmutableSolidColorBrush(BlendColor(CustomFgColor, CustomBgColor, 0.08));
                break;
            default:
                PageBgBrush = new ImmutableSolidColorBrush(Color.Parse("#12121A"));
                PageTextBrush = new ImmutableSolidColorBrush(Color.Parse("#E6E6F0"));
                PageMutedBrush = new ImmutableSolidColorBrush(Color.Parse("#9494B0"));
                PageQuoteBgBrush = new ImmutableSolidColorBrush(Color.Parse("#1B1B2B"));
                break;
        }
    }

    private static Color BlendColor(Color fg, Color bg, double fgWeight)
    {
        byte Mix(byte a, byte b) => (byte)Math.Clamp(Math.Round(a * fgWeight + b * (1.0 - fgWeight)), 0, 255);
        return Color.FromArgb(255, Mix(fg.R, bg.R), Mix(fg.G, bg.G), Mix(fg.B, bg.B));
    }

    private void ApplyFontFamily()
    {
        if (FontChoiceIndex >= 0 && FontChoiceIndex < AvailableFonts.Count)
            ReaderFontFamily = AvailableFonts[FontChoiceIndex].FontFamily;
        else
            ReaderFontFamily = EpubFontService.ResolveFontFamily(_ebookSettings.FontKey, AvailableFonts, _ebookSettings.FontFamily);
    }

    public void ShowHud(string message, bool force = false)
    {
        if (_disposed || (!force && !IsFullscreen && !BarsHidden)) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (_disposed) return;
            HudMessage = message;
            IsHudVisible = true;
            try { _hudCts?.Cancel(); } catch { }
            try { _hudCts?.Dispose(); } catch { }
            _hudCts = new CancellationTokenSource();
            var ct = _hudCts.Token;
            _ = Task.Delay(1600, ct).ContinueWith(_ =>
            {
                if (!ct.IsCancellationRequested && !_disposed)
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (!ct.IsCancellationRequested && !_disposed)
                            IsHudVisible = false;
                    });
            }, TaskScheduler.Default);
        });
    }

    private void ScheduleSaveProgress()
    {
        _saveDebounceCts?.Cancel();
        _saveDebounceCts?.Dispose();
        _saveDebounceCts = new CancellationTokenSource();
        var ct = _saveDebounceCts.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(500, ct).ConfigureAwait(false);
                SaveProgressNow();
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                _logService?.Warn("EPUB", $"Error guardando progreso: {ex.Message}");
            }
        }, ct);
    }

}
