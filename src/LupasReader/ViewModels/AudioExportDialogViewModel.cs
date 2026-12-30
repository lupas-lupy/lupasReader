using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LupasReader.Services;
using LupasReader.Services.Epub;

namespace LupasReader.ViewModels;

public sealed record AudioChapterOption(int Index, string DisplayName);
public sealed record AudioQualityOption(int Value, string DisplayName);

public sealed partial class AudioExportDialogViewModel : ViewModelBase
{
    private readonly EpubBook _book;
    private readonly ITtsService _tts;
    private readonly LocalizationService _loc;
    private string? _voiceId;
    private string _voiceDisplayName;
    private int _rate;
    private int _volume;
    private int _pitch;
    private int _paragraphPauseMs;
    private readonly int _currentChapterIndex;
    private readonly string _bookTitle;

    private CancellationTokenSource? _cts;
    private Func<Task>? _openVoiceSettingsAsync;

    public LocalizationService Loc => _loc;
    public bool IsWholeBook { get; }
    public string WindowTitle => IsWholeBook ? _loc["epub.audioExportBook"] : _loc["epub.audioExportChapter"];
    [ObservableProperty] private string _summaryText = "";

    public bool HasVoiceSettings => _openVoiceSettingsAsync is not null;

    public Func<Task>? OpenVoiceSettingsAsync
    {
        get => _openVoiceSettingsAsync;
        set
        {
            if (_openVoiceSettingsAsync == value) return;
            _openVoiceSettingsAsync = value;
            OnPropertyChanged(nameof(HasVoiceSettings));
        }
    }

    public ObservableCollection<AudioChapterOption> Chapters { get; } = [];
    public ObservableCollection<AudioQualityOption> QualityOptions { get; } = [];

    [ObservableProperty] private int _formatIndex; // 0 = MP3, 1 = M4B (Audiobook), 2 = WAV
    [ObservableProperty] private int _qualityIndex;
    [ObservableProperty] private string _outputPath = "";
    [ObservableProperty] private int _fromChapterIndex;
    [ObservableProperty] private int _toChapterIndex;
    [ObservableProperty] private bool _mergeIntoSingleFile;
    [ObservableProperty] private bool _skipExisting = true;
    [ObservableProperty] private bool _embedMetadataAndCover = true;

    [ObservableProperty] private bool _isFfmpegAvailable;
    [ObservableProperty] private bool _isDownloadingFfmpeg;
    [ObservableProperty] private double _ffmpegDownloadPercent;

    [ObservableProperty] private bool _isExporting;
    [ObservableProperty] private bool _isCompleted;
    [ObservableProperty] private double _chapterProgressPercent;
    [ObservableProperty] private string _chapterProgressText = "";
    [ObservableProperty] private double _totalProgressPercent;
    [ObservableProperty] private string _totalProgressText = "";
    [ObservableProperty] private string _statusMessage = "";
    [ObservableProperty] private bool _hasError;

    public bool IsMp3Selected => FormatIndex == 0;
    public bool IsM4bSelected => FormatIndex == 1;
    public bool IsWavSelected => FormatIndex == 2;
    public bool ShowMetadataAndCoverOption => IsMp3Selected || IsM4bSelected;
    public bool ShowMergeCheckbox => IsWholeBook && !IsM4bSelected;
    public bool ShowSkipExistingCheckbox => IsWholeBook;
    public bool IsFileTargetMode => !IsWholeBook || MergeIntoSingleFile || IsM4bSelected;
    public bool ShowDualProgress => IsWholeBook && !IsFileTargetMode;
    public bool ShowDownloadFfmpegButton => OperatingSystem.IsWindows();
    public bool NeedsFfmpeg => !IsFfmpegAvailable && (IsMp3Selected || IsM4bSelected || (IsWholeBook && MergeIntoSingleFile));
    private CancellationTokenSource? _ffmpegDownloadCts;
    public bool CanStartExport => !IsExporting && !IsDownloadingFfmpeg && !NeedsFfmpeg && !string.IsNullOrWhiteSpace(OutputPath);
    public bool CanClickPrimaryButton => !IsExporting && !IsDownloadingFfmpeg && (IsCompleted || CanStartExport);
    public string PrimaryButtonText => IsCompleted ? _loc["common.close"] : _loc["epub.audioExportStart"];
    public string TargetPathLabel => IsFileTargetMode ? _loc["epub.audioDestFile"] : _loc["epub.audioDestFolder"];
    public string CancelOrCloseText => _loc["common.cancel"];

    public Func<bool, string, string, Task<string?>>? BrowsePathAsync { get; set; }
    public Action? RequestClose { get; set; }

    public AudioExportDialogViewModel(
        EpubBook book,
        ITtsService tts,
        LocalizationService loc,
        bool isWholeBook,
        int currentChapterIndex,
        string? voiceId,
        string voiceDisplayName,
        int rate,
        int volume,
        int pitch,
        int paragraphPauseMs)
    {
        _book = book;
        _tts = tts;
        _loc = loc;
        IsWholeBook = isWholeBook;
        _currentChapterIndex = Math.Clamp(currentChapterIndex, 0, Math.Max(0, book.Chapters.Count - 1));
        _voiceId = voiceId;
        _voiceDisplayName = string.IsNullOrWhiteSpace(voiceDisplayName) ? loc["epub.audioDefaultVoice"] : voiceDisplayName;
        _rate = rate;
        _volume = volume;
        _pitch = pitch;
        _paragraphPauseMs = paragraphPauseMs;

        // PERF-10: la disponibilidad de FFmpeg se resuelve en background — la
        // primera extracción del binario embebido (decenas de MB) no debe
        // bloquear la UI al abrir el diálogo. WAV queda seleccionable de inmediato.
        _formatIndex = 2;
        _ = ResolveFfmpegAvailabilityAsync();

        for (int i = 0; i < book.Chapters.Count; i++)
        {
            string t = string.IsNullOrWhiteSpace(book.Chapters[i].Title)
                ? string.Format(_loc["epub.audioChapterFallback"], i + 1)
                : book.Chapters[i].Title;
            Chapters.Add(new AudioChapterOption(i, $"{i + 1}. {t}"));
        }

        _fromChapterIndex = 0;
        _toChapterIndex = Math.Max(0, Chapters.Count - 1);

        _bookTitle = string.IsNullOrWhiteSpace(book.Title) ? Path.GetFileNameWithoutExtension(book.FilePath) : book.Title;
        RebuildSummaryText();

        RebuildQualityOptions();
        _wasFileTargetMode = IsFileTargetMode;
        OutputPath = BuildDefaultOutputPath();
    }

    private void RebuildSummaryText()
    {
        if (IsWholeBook)
        {
            SummaryText = string.Format(_loc["epub.audioSummaryBook"], _bookTitle, _book.Chapters.Count, _voiceDisplayName);
        }
        else
        {
            string chTitle = Chapters.Count > 0 ? Chapters[_currentChapterIndex].DisplayName : "1";
            SummaryText = string.Format(_loc["epub.audioSummaryChapter"], _bookTitle, chTitle, _voiceDisplayName);
        }
    }

    public void UpdateVoiceSettings(
        string? voiceId,
        string voiceDisplayName,
        int rate,
        int volume,
        int pitch,
        int paragraphPauseMs)
    {
        _voiceId = voiceId;
        _voiceDisplayName = string.IsNullOrWhiteSpace(voiceDisplayName) ? _loc["epub.audioDefaultVoice"] : voiceDisplayName;
        _rate = rate;
        _volume = volume;
        _pitch = pitch;
        _paragraphPauseMs = paragraphPauseMs;
        ResetCompleted();
        RebuildSummaryText();
    }

    [RelayCommand]
    private async Task OpenVoiceSettings()
    {
        if (IsExporting || _openVoiceSettingsAsync is null) return;
        await _openVoiceSettingsAsync();
    }

    partial void OnFormatIndexChanged(int value)
    {
        _formatTouchedByUser = true;
        ResetCompleted();
        OnPropertyChanged(nameof(IsMp3Selected));
        OnPropertyChanged(nameof(IsM4bSelected));
        OnPropertyChanged(nameof(IsWavSelected));
        OnPropertyChanged(nameof(ShowMetadataAndCoverOption));
        OnPropertyChanged(nameof(ShowMergeCheckbox));
        OnPropertyChanged(nameof(ShowSkipExistingCheckbox));
        OnPropertyChanged(nameof(IsFileTargetMode));
        OnPropertyChanged(nameof(ShowDualProgress));
        OnPropertyChanged(nameof(TargetPathLabel));
        OnPropertyChanged(nameof(NeedsFfmpeg));
        OnPropertyChanged(nameof(CanStartExport));
        OnPropertyChanged(nameof(CanClickPrimaryButton));
        RebuildQualityOptions();
        bool modeChanged = _wasFileTargetMode != IsFileTargetMode;
        bool hasResidualAudioExt = !IsFileTargetMode &&
            (string.IsNullOrWhiteSpace(OutputPath) ||
             Path.GetExtension(OutputPath).ToLowerInvariant() is ".m4b" or ".mp3" or ".wav");
        if (modeChanged || hasResidualAudioExt || (IsWholeBook && !MergeIntoSingleFile && (value == 1 || Directory.Exists(OutputPath) || !Path.HasExtension(OutputPath))))
            OutputPath = BuildDefaultOutputPath();
        else
            UpdateOutputExtension();
        _wasFileTargetMode = IsFileTargetMode;
    }

    partial void OnQualityIndexChanged(int value) => ResetCompleted();
    partial void OnFromChapterIndexChanged(int value) => ResetCompleted();
    partial void OnToChapterIndexChanged(int value) => ResetCompleted();
    partial void OnSkipExistingChanged(bool value) => ResetCompleted();
    partial void OnEmbedMetadataAndCoverChanged(bool value) => ResetCompleted();

    partial void OnMergeIntoSingleFileChanged(bool value)
    {
        ResetCompleted();
        OnPropertyChanged(nameof(IsFileTargetMode));
        OnPropertyChanged(nameof(ShowSkipExistingCheckbox));
        OnPropertyChanged(nameof(ShowDualProgress));
        OnPropertyChanged(nameof(NeedsFfmpeg));
        OnPropertyChanged(nameof(CanStartExport));
        OnPropertyChanged(nameof(CanClickPrimaryButton));
        OnPropertyChanged(nameof(TargetPathLabel));
        OutputPath = BuildDefaultOutputPath();
        _wasFileTargetMode = IsFileTargetMode;
    }

    partial void OnOutputPathChanged(string value)
    {
        ResetCompleted();
        OnPropertyChanged(nameof(CanStartExport));
        OnPropertyChanged(nameof(CanClickPrimaryButton));
    }

    partial void OnIsExportingChanged(bool value)
    {
        OnPropertyChanged(nameof(CanStartExport));
        OnPropertyChanged(nameof(CanClickPrimaryButton));
    }

    partial void OnIsCompletedChanged(bool value)
    {
        OnPropertyChanged(nameof(PrimaryButtonText));
        OnPropertyChanged(nameof(CanClickPrimaryButton));
    }

    partial void OnIsFfmpegAvailableChanged(bool value)
    {
        OnPropertyChanged(nameof(NeedsFfmpeg));
        OnPropertyChanged(nameof(CanStartExport));
        OnPropertyChanged(nameof(CanClickPrimaryButton));
    }

    // PERF-10: detección asíncrona de FFmpeg (extracción embebida fuera de UI).
    private bool _formatTouchedByUser;
    private bool _wasFileTargetMode;
    private volatile bool _ffmpegCheckCompleted;
    internal bool IsFfmpegCheckCompleted => _ffmpegCheckCompleted;

    private async Task ResolveFfmpegAvailabilityAsync()
    {
        try
        {
            string? path = await Task.Run(() => FfmpegHelper.FindFfmpegPath());
            // Aplicación en el hilo de la UI (evita pisar colecciones observables
            // del constructor desde el hilo de continuación del Task.Run).
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                IsFfmpegAvailable = !string.IsNullOrEmpty(path);
                if (IsFfmpegAvailable && !_formatTouchedByUser && !IsExporting && !IsCompleted)
                {
                    FormatIndex = 0; // restaura el formato por defecto (MP3)
                    _formatTouchedByUser = false;
                }
            });
        }
        catch
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(() => IsFfmpegAvailable = false);
        }
        finally
        {
            _ffmpegCheckCompleted = true;
        }
    }

    partial void OnIsDownloadingFfmpegChanged(bool value)
    {
        OnPropertyChanged(nameof(CanStartExport));
        OnPropertyChanged(nameof(CanClickPrimaryButton));
    }

    private void ResetCompleted()
    {
        if (!IsCompleted) return;
        IsCompleted = false;
        StatusMessage = "";
        HasError = false;
    }

    private void RebuildQualityOptions()
    {
        QualityOptions.Clear();
        if (IsMp3Selected)
        {
            QualityOptions.Add(new AudioQualityOption(64, "64 kbps"));
            QualityOptions.Add(new AudioQualityOption(128, "128 kbps"));
            QualityOptions.Add(new AudioQualityOption(192, "192 kbps"));
            QualityOptions.Add(new AudioQualityOption(320, "320 kbps"));
            QualityIndex = 1; // 128 kbps
        }
        else if (IsM4bSelected)
        {
            QualityOptions.Add(new AudioQualityOption(48, "48 kbps (AAC)"));
            QualityOptions.Add(new AudioQualityOption(64, "64 kbps (AAC)"));
            QualityOptions.Add(new AudioQualityOption(96, "96 kbps (AAC)"));
            QualityOptions.Add(new AudioQualityOption(128, "128 kbps (AAC)"));
            QualityOptions.Add(new AudioQualityOption(192, "192 kbps (AAC)"));
            QualityIndex = 1; // 64 kbps
        }
        else
        {
            QualityOptions.Add(new AudioQualityOption(0, _loc["epub.audioWavNative"]));
            QualityOptions.Add(new AudioQualityOption(16000, "16 000 Hz (16-bit PCM)"));
            QualityOptions.Add(new AudioQualityOption(22050, "22 050 Hz (16-bit PCM)"));
            QualityOptions.Add(new AudioQualityOption(44100, "44 100 Hz (16-bit PCM)"));
            QualityIndex = 0;
        }
    }

    private string BuildDefaultOutputPath()
    {
        string baseDir = Path.GetDirectoryName(_book.FilePath)
            ?? Environment.GetFolderPath(Environment.SpecialFolder.MyMusic);
        string safeBook = AudioExportService.SanitizeFileName(
            string.IsNullOrWhiteSpace(_book.Title) ? Path.GetFileNameWithoutExtension(_book.FilePath) : _book.Title);
        string ext = IsMp3Selected ? ".mp3" : IsM4bSelected ? ".m4b" : ".wav";

        if (!IsWholeBook)
        {
            string chTitle = _currentChapterIndex >= 0 && _currentChapterIndex < _book.Chapters.Count
                ? _book.Chapters[_currentChapterIndex].Title
                : string.Format(_loc["epub.audioChapterFallback"], _currentChapterIndex + 1);
            string safeCh = AudioExportService.SanitizeFileName(chTitle);
            return Path.Combine(baseDir, $"{safeBook} - {safeCh}{ext}");
        }

        if (MergeIntoSingleFile || IsM4bSelected)
            return Path.Combine(baseDir, $"{safeBook}{ext}");

        return Path.Combine(baseDir, $"{safeBook} ({_loc["epub.audioFolderSuffix"]})");
    }

    private void UpdateOutputExtension()
    {
        if (!IsFileTargetMode || string.IsNullOrWhiteSpace(OutputPath)) return;
        string targetExt = IsMp3Selected ? ".mp3" : IsM4bSelected ? ".m4b" : ".wav";
        try
        {
            OutputPath = Path.ChangeExtension(OutputPath, targetExt);
        }
        catch { }
    }

    [RelayCommand]
    private async Task BrowseAsync()
    {
        if (BrowsePathAsync is null) return;
        string ext = IsMp3Selected ? "mp3" : IsM4bSelected ? "m4b" : "wav";
        string? picked = await BrowsePathAsync(IsFileTargetMode, OutputPath, ext);
        if (!string.IsNullOrWhiteSpace(picked))
            OutputPath = picked;
    }

    [RelayCommand]
    private async Task DownloadFfmpegAsync()
    {
        if (IsDownloadingFfmpeg || !OperatingSystem.IsWindows()) return;
        IsDownloadingFfmpeg = true;
        HasError = false;
        StatusMessage = _loc["epub.audioDownloadingFfmpeg"];
        FfmpegDownloadPercent = 0;

        var localCts = new CancellationTokenSource();
        Interlocked.Exchange(ref _ffmpegDownloadCts, localCts)?.Cancel();
        try
        {
            var prog = new Progress<double>(p => FfmpegDownloadPercent = p);
            string? path = await FfmpegHelper.DownloadWindowsFfmpegAsync(prog, localCts.Token);
            IsFfmpegAvailable = !string.IsNullOrEmpty(path);
            StatusMessage = IsFfmpegAvailable ? "" : _loc["epub.audioFfmpegError"];
            HasError = !IsFfmpegAvailable;
        }
        catch (OperationCanceledException)
        {
            HasError = false;
            StatusMessage = _loc["epub.audioExportCancelled"];
        }
        catch (Exception ex)
        {
            HasError = true;
            StatusMessage = ex.Message;
        }
        finally
        {
            Interlocked.CompareExchange(ref _ffmpegDownloadCts, null, localCts);
            localCts.Dispose();
            IsDownloadingFfmpeg = false;
        }
    }

    [RelayCommand]
    private Task PrimaryActionAsync()
    {
        if (IsCompleted)
        {
            RequestClose?.Invoke();
            return Task.CompletedTask;
        }
        return StartExportAsync();
    }

    [RelayCommand]
    private async Task StartExportAsync()
    {
        if (!CanStartExport) return;

        var indices = new List<int>();
        if (IsWholeBook)
        {
            int from = Math.Clamp(Math.Min(FromChapterIndex, ToChapterIndex), 0, Math.Max(0, _book.Chapters.Count - 1));
            int to = Math.Clamp(Math.Max(FromChapterIndex, ToChapterIndex), 0, Math.Max(0, _book.Chapters.Count - 1));
            for (int i = from; i <= to; i++)
                indices.Add(i);
        }
        else
        {
            indices.Add(_currentChapterIndex);
        }

        var format = IsMp3Selected
            ? AudioExportFormat.Mp3
            : IsM4bSelected
                ? AudioExportFormat.M4b
                : AudioExportFormat.Wav;
        int qVal = QualityIndex >= 0 && QualityIndex < QualityOptions.Count ? QualityOptions[QualityIndex].Value : 0;
        bool effectiveMerge = MergeIntoSingleFile || IsM4bSelected;

        var options = new AudioExportOptions(
            IsWholeBook: IsWholeBook,
            ChapterIndices: indices,
            Format: format,
            Mp3BitrateKbps: format == AudioExportFormat.Mp3
                ? (qVal > 0 ? qVal : 128)
                : format == AudioExportFormat.M4b
                    ? (qVal > 0 ? qVal : 64)
                    : 128,
            WavSampleRate: format == AudioExportFormat.Wav ? qVal : 0,
            OutputPath: OutputPath.Trim(),
            MergeIntoSingleFile: effectiveMerge,
            SkipExisting: IsWholeBook && SkipExisting,
            EmbedMetadataAndCover: EmbedMetadataAndCover,
            VoiceId: _voiceId,
            Rate: _rate,
            Volume: _volume,
            PitchPercent: _pitch,
            ParagraphPauseMs: _paragraphPauseMs);

        IsExporting = true;
        IsCompleted = false;
        HasError = false;
        StatusMessage = "";
        ChapterProgressPercent = 0;
        TotalProgressPercent = 0;
        ChapterProgressText = "";
        TotalProgressText = "";

        var localCts = new CancellationTokenSource();
        Interlocked.Exchange(ref _cts, localCts)?.Cancel();
        var progress = new Progress<AudioExportProgress>(p =>
        {
            ChapterProgressPercent = p.ChapterPercent;
            TotalProgressPercent = p.TotalPercent;
            ChapterProgressText = string.IsNullOrWhiteSpace(p.CurrentChapterTitle)
                ? $"{p.ChapterPercent:F0}%"
                : $"{p.CurrentChapterTitle} — {p.ChapterPercent:F0}%";
            TotalProgressText = string.Format(
                _loc["epub.audioTotalProgress"],
                p.CurrentChapterOrdinal,
                p.TotalChapters,
                p.TotalPercent);
        });

        AudioExportResult result;
        try
        {
            result = await AudioExportService.ExportAsync(_book, _tts, options, progress, localCts.Token);
        }
        catch (OperationCanceledException)
        {
            StatusMessage = _loc["epub.audioExportCancelled"];
            return;
        }
        catch (Exception ex)
        {
            HasError = true;
            StatusMessage = ex.Message;
            return;
        }
        finally
        {
            Interlocked.CompareExchange(ref _cts, null, localCts);
            localCts.Dispose();
            IsExporting = false;
        }

        if (result.Cancelled)
        {
            StatusMessage = _loc["epub.audioExportCancelled"];
            return;
        }

        if (!result.Success)
        {
            HasError = true;
            StatusMessage = result.ErrorMessage ?? _loc["epub.audioExportError"];
            return;
        }

        IsCompleted = true;
        StatusMessage = string.Format(_loc["epub.audioExportDone"], result.ExportedCount);
    }

    [RelayCommand]
    private void CancelOrClose()
    {
        if (IsDownloadingFfmpeg)
        {
            _ffmpegDownloadCts?.Cancel();
            return;
        }
        if (IsExporting)
        {
            _cts?.Cancel();
            return;
        }
        RequestClose?.Invoke();
    }

    [RelayCommand]
    private void OpenOutputFolder()
    {
        try
        {
            string? dir = IsFileTargetMode ? Path.GetDirectoryName(OutputPath) : OutputPath;
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
            {
                Process.Start(new ProcessStartInfo { FileName = dir, UseShellExecute = true });
            }
        }
        catch { }
    }
}
