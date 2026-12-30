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
    // ═══════════════════════════════════════════════════════════════
    // TTS (LECTURA EN VOZ ALTA)
    // ═══════════════════════════════════════════════════════════════

    [RelayCommand]
    private void ToggleTtsBar()
    {
        if (!IsTtsSupported) return;
        IsTtsBarOpen = !IsTtsBarOpen;
        if (!IsTtsBarOpen)
        {
            IsTtsSettingsOpen = false;
            TtsStop();
        }
    }

    [RelayCommand]
    private void ToggleTtsSettings() => IsTtsSettingsOpen = !IsTtsSettingsOpen;

    [RelayCommand]
    public void RefreshTtsVoices()
    {
        if (_tts is not { IsSupported: true }) return;
        string? preferredId = TtsVoiceIndex >= 0 && TtsVoiceIndex < TtsVoices.Count
            ? TtsVoices[TtsVoiceIndex].Id
            : _settings.TtsVoiceName;

        _tts.RefreshVoices();
        _ttsAllVoices.Clear();
        _ttsAllVoices.AddRange(_tts.GetVoices());
        RebuildTtsLanguages();
        RebuildFilteredTtsVoices(preferredId);
        UpdateTtsCapabilities();
    }

    [RelayCommand]
    private void OpenTtsVoicesFolder()
    {
        try
        {
            string dir = PiperVoiceDiscovery.GetPreferredVoicesFolder();
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = dir,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            _logService?.Warn("TTS", $"Error abriendo carpeta de voces: {ex.Message}");
            ShowHud(ex.Message, force: true);
        }
    }

    [RelayCommand]
    private void TtsPlayPause()
    {
        if (_tts is not { IsSupported: true }) return;

        if (IsTtsPlaying && !IsTtsPaused)
        {
            if (_ttsPauseDelayCts is not null)
                _ttsAdvanceOnResume = true;
            CancelTtsPauseDelay();
            _tts.Pause();
            IsTtsPaused = true;
            return;
        }

        if (IsTtsPlaying && IsTtsPaused)
        {
            IsTtsPaused = false;
            if (_ttsAdvanceOnResume)
            {
                _ttsAdvanceOnResume = false;
                AdvanceTtsFromCurrent();
                return;
            }
            _tts.Resume();
            return;
        }

        StartSpeakingFromBlock(0);
    }

    [RelayCommand]
    public void TtsStop()
    {
        _ttsAdvancePending = false;
        _ttsAdvanceOnResume = false;
        CancelTtsPauseDelay();
        _ttsSleepTimer?.Stop();
        _tts?.Stop();
        IsTtsPlaying = false;
        IsTtsPaused = false;
        TtsActiveBlockIndex = -1;
        TtsActiveBlock = null;
        TtsWordStart = -1;
        TtsWordLength = 0;
        Interlocked.Increment(ref _ttsSpeakSerial);
        _ttsReadingChapterIndex = -1;
        _ttsReadingPages = [];
        _ttsReadingPageIndex = 0;
        _ttsReadingBlockIndex = -1;
        ContentUpdated?.Invoke();
    }

    [RelayCommand]
    private void TtsNextParagraph()
    {
        if (_tts is not { IsSupported: true }) return;
        if (IsTtsPlaying && _ttsReadingPages.Count > 0)
        {
            AdvanceTtsFromCurrent();
            return;
        }
        int start = TtsActiveBlockIndex >= 0 ? TtsActiveBlockIndex + 1 : 0;
        StartSpeakingFromBlock(start);
    }

    [RelayCommand]
    private void TtsPrevParagraph()
    {
        if (_tts is not { IsSupported: true }) return;
        if (IsTtsPlaying && _ttsReadingPages.Count > 0 && _ttsReadingPageIndex >= 0 && _ttsReadingPageIndex < _ttsReadingPages.Count)
        {
            var pageBlocks = _ttsReadingPages[_ttsReadingPageIndex];
            for (int i = Math.Min(Math.Max(-1, _ttsReadingBlockIndex - 1), pageBlocks.Count - 1); i >= 0; i--)
            {
                if (!string.IsNullOrWhiteSpace(ExtractPlainText(pageBlocks[i])))
                {
                    SpeakReadingBlock(_ttsReadingChapterIndex, _ttsReadingPages, _ttsReadingPageIndex, i);
                    return;
                }
            }

            // EPUB-18: si estamos en el primer bloque de la página, retroceder a páginas anteriores.
            for (int p = _ttsReadingPageIndex - 1; p >= 0; p--)
            {
                var prevBlocks = _ttsReadingPages[p];
                for (int i = prevBlocks.Count - 1; i >= 0; i--)
                {
                    if (!string.IsNullOrWhiteSpace(ExtractPlainText(prevBlocks[i])))
                    {
                        if (IsPaginatedMode && _ttsReadingChapterIndex == CurrentChapterIndex && p < _paginatedPages.Count)
                        {
                            CurrentPageInChapter = p;
                            VisibleBlocks = _paginatedPages[p];
                            UpdateStatus();
                            NotifyLayoutMetricsChanged();
                            SpeakVisibleBlock(i);
                        }
                        else
                        {
                            SpeakReadingBlock(_ttsReadingChapterIndex, _ttsReadingPages, p, i);
                        }
                        return;
                    }
                }
            }
            return;
        }
        if (VisibleBlocks.Count == 0) return;
        int target = Math.Clamp(TtsActiveBlockIndex - 1, 0, VisibleBlocks.Count - 1);
        for (int i = target; i >= 0; i--)
        {
            if (!string.IsNullOrWhiteSpace(ExtractPlainText(VisibleBlocks[i])))
            {
                SpeakVisibleBlock(i);
                return;
            }
        }
    }

    [RelayCommand]
    private void ResetTtsSlider(string key)
    {
        switch (key)
        {
            case nameof(TtsRate): TtsRate = 0; break;
            case nameof(TtsVolume): TtsVolume = 100; break;
            case nameof(TtsPitch): TtsPitch = 0; break;
            case nameof(TtsParagraphPauseMs): TtsParagraphPauseMs = 0; break;
        }
    }

    public (string? VoiceId, string VoiceDisplayName, int Rate, int Volume, int Pitch, int ParagraphPauseMs) GetCurrentTtsVoiceSnapshot()
    {
        var selected = TtsVoiceIndex >= 0 && TtsVoiceIndex < TtsVoices.Count ? TtsVoices[TtsVoiceIndex] : null;
        return (selected?.Id, selected?.DisplayName ?? "", TtsRate, TtsVolume, TtsPitch, TtsParagraphPauseMs);
    }

    public AudioExportDialogViewModel? CreateAudioExportViewModel(bool isWholeBook)
    {
        if (_tts is not { IsSupported: true }) return null;
        var snap = GetCurrentTtsVoiceSnapshot();
        return new AudioExportDialogViewModel(
            book: _book,
            tts: _tts,
            loc: _loc,
            isWholeBook: isWholeBook,
            currentChapterIndex: CurrentChapterIndex,
            voiceId: snap.VoiceId,
            voiceDisplayName: snap.VoiceDisplayName,
            rate: snap.Rate,
            volume: snap.Volume,
            pitch: snap.Pitch,
            paragraphPauseMs: snap.ParagraphPauseMs);
    }

    public void StartSpeakingFromSelection(int visibleBlockIndex, int startCharOffset)
    {
        if (_tts is not { IsSupported: true }) return;
        if (visibleBlockIndex >= 0 && visibleBlockIndex < VisibleBlocks.Count)
        {
            SpeakVisibleBlock(visibleBlockIndex, startCharOffset);
            return;
        }
        StartSpeakingFromBlock(0);
    }

    partial void OnTtsVoiceIndexChanged(int value)
    {
        if (_suppressOptionSave || value < 0 || value >= TtsVoices.Count) return;
        _settings.TtsVoiceName = TtsVoices[value].Id;
        _settingsRepo.Set(nameof(AppSettings.TtsVoiceName), _settings.TtsVoiceName);
        UpdateTtsCapabilities();
        if (IsTtsPlaying && !IsTtsPaused)
            RespeakCurrentTtsBlock();
    }

    partial void OnTtsRateChanged(int value)
    {
        if (_suppressOptionSave) return;
        _settings.TtsRate = Math.Clamp(value, -10, 10);
        ScheduleTtsSettingsSave(respeak: IsTtsPlaying && !IsTtsPaused);
    }

    partial void OnTtsVolumeChanged(int value)
    {
        if (_suppressOptionSave) return;
        _settings.TtsVolume = Math.Clamp(value, 0, 100);
        ScheduleTtsSettingsSave(respeak: IsTtsPlaying && !IsTtsPaused);
    }

    partial void OnTtsPitchChanged(int value)
    {
        if (_suppressOptionSave) return;
        _settings.TtsPitch = Math.Clamp(value, -50, 50);
        ScheduleTtsSettingsSave(respeak: IsTtsPlaying && !IsTtsPaused);
    }

    partial void OnTtsLanguageFilterIndexChanged(int value)
    {
        if (value < 0 || value >= TtsLanguages.Count) return;
        string code = TtsLanguages[value].Code;
        if (!_suppressOptionSave)
        {
            _settings.TtsLanguageFilter = code;
            _settingsRepo.Set(nameof(AppSettings.TtsLanguageFilter), code);
        }
        string? preferredId = TtsVoiceIndex >= 0 && TtsVoiceIndex < TtsVoices.Count
            ? TtsVoices[TtsVoiceIndex].Id
            : _settings.TtsVoiceName;
        RebuildFilteredTtsVoices(preferredId);
    }

    partial void OnTtsAudioOutputIndexChanged(int value)
    {
        if (_suppressOptionSave || value < 0 || value >= TtsAudioOutputs.Count) return;
        _settings.TtsAudioOutputId = TtsAudioOutputs[value].Id;
        _settingsRepo.Set(nameof(AppSettings.TtsAudioOutputId), _settings.TtsAudioOutputId);
        if (IsTtsPlaying && !IsTtsPaused)
            RespeakCurrentTtsBlock();
    }

    partial void OnTtsParagraphPauseMsChanged(int value)
    {
        if (_suppressOptionSave) return;
        _settings.TtsParagraphPauseMs = Math.Clamp(value, 0, 1000);
        ScheduleTtsSettingsSave(respeak: false);
    }

    partial void OnTtsAutoAdvanceChapterChanged(bool value)
    {
        if (_suppressOptionSave) return;
        _settings.TtsAutoAdvanceChapter = value;
        _settingsRepo.Set(nameof(AppSettings.TtsAutoAdvanceChapter), value);
    }

    partial void OnTtsHighlightParagraphChanged(bool value)
    {
        if (_suppressOptionSave) return;
        _settings.TtsHighlightParagraph = value;
        _settingsRepo.Set(nameof(AppSettings.TtsHighlightParagraph), value);
        ContentUpdated?.Invoke();
    }

    partial void OnTtsAutoScrollChanged(bool value)
    {
        if (_suppressOptionSave) return;
        _settings.TtsAutoScroll = value;
        _settingsRepo.Set(nameof(AppSettings.TtsAutoScroll), value);
    }

    partial void OnTtsSleepTimerIndexChanged(int value)
    {
        ConfigureSleepTimer();
    }

    private void RebuildTtsLanguages()
    {
        int prevIdx = TtsLanguageFilterIndex;
        string? prevCode = prevIdx >= 0 && prevIdx < TtsLanguages.Count ? TtsLanguages[prevIdx].Code : null;

        TtsLanguages.Clear();
        TtsLanguages.Add(new TtsLanguageFilterChoice("", _loc["epub.ttsAllLanguages"]));

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var langs = new List<TtsLanguageFilterChoice>();
        foreach (var v in _ttsAllVoices)
        {
            if (string.IsNullOrWhiteSpace(v.LanguageCode)) continue;
            if (seen.Add(v.LanguageCode))
            {
                string label = string.IsNullOrWhiteSpace(v.LanguageName) ? v.LanguageCode : v.LanguageName;
                langs.Add(new TtsLanguageFilterChoice(v.LanguageCode, label));
            }
        }
        langs.Sort((a, b) => string.Compare(a.DisplayName, b.DisplayName, StringComparison.CurrentCultureIgnoreCase));
        bool prevSuppressLang = _suppressOptionSave;
        _suppressOptionSave = true;
        try
        {
            foreach (var l in langs)
                TtsLanguages.Add(l);

            if (prevCode is not null)
            {
                int idx = TtsLanguages.ToList().FindIndex(l => string.Equals(l.Code, prevCode, StringComparison.OrdinalIgnoreCase));
                TtsLanguageFilterIndex = idx >= 0 ? idx : 0;
            }
        }
        finally
        {
            _suppressOptionSave = prevSuppressLang;
        }
    }

    private void RebuildTtsAudioOutputs()
    {
        if (_tts is null) return;
        int prevIdx = TtsAudioOutputIndex;
        string? prevId = prevIdx >= 0 && prevIdx < TtsAudioOutputs.Count ? TtsAudioOutputs[prevIdx].Id : null;

        bool prevSuppressOut = _suppressOptionSave;
        _suppressOptionSave = true;
        try
        {
            TtsAudioOutputs.Clear();
            TtsAudioOutputs.Add(new TtsAudioOutputChoice("", _loc["epub.ttsDefaultOutput"]));
            foreach (var output in _tts.GetAudioOutputs())
                TtsAudioOutputs.Add(output);

            if (prevId is not null)
            {
                int idx = TtsAudioOutputs.ToList().FindIndex(a => string.Equals(a.Id, prevId, StringComparison.OrdinalIgnoreCase));
                TtsAudioOutputIndex = idx >= 0 ? idx : 0;
            }
        }
        finally
        {
            _suppressOptionSave = prevSuppressOut;
        }
    }

    private void RebuildTtsSleepTimers()
    {
        int prevIdx = TtsSleepTimerIndex;
        bool prevSuppressSleep = _suppressOptionSave;
        _suppressOptionSave = true;
        try
        {
            TtsSleepTimers.Clear();
            TtsSleepTimers.Add(new TtsSleepTimerChoice(0, _loc["epub.ttsSleepOff"]));
            foreach (int mins in new[] { 15, 30, 60, 90, 120, 180, 240 })
                TtsSleepTimers.Add(new TtsSleepTimerChoice(mins, string.Format(_loc["epub.ttsSleepMinutes"], mins)));
            TtsSleepTimers.Add(new TtsSleepTimerChoice(-1, _loc["epub.ttsSleepEndChapter"]));
            TtsSleepTimerIndex = Math.Clamp(prevIdx, 0, TtsSleepTimers.Count - 1);
        }
        finally
        {
            _suppressOptionSave = prevSuppressSleep;
        }
    }

    private void RebuildFilteredTtsVoices(string? preferredVoiceId)
    {
        string filterCode = TtsLanguageFilterIndex >= 0 && TtsLanguageFilterIndex < TtsLanguages.Count
            ? TtsLanguages[TtsLanguageFilterIndex].Code
            : "";

        bool prevSuppress = _suppressOptionSave;
        _suppressOptionSave = true;
        try
        {
            TtsVoices.Clear();
            foreach (var v in _ttsAllVoices)
            {
                if (string.IsNullOrEmpty(filterCode) ||
                    string.Equals(v.LanguageCode, filterCode, StringComparison.OrdinalIgnoreCase))
                {
                    TtsVoices.Add(v);
                }
            }

            if (TtsVoices.Count > 0)
            {
                int idx = !string.IsNullOrWhiteSpace(preferredVoiceId)
                    ? TtsVoices.ToList().FindIndex(v => string.Equals(v.Id, preferredVoiceId, StringComparison.OrdinalIgnoreCase))
                    : -1;
                TtsVoiceIndex = idx >= 0 ? idx : 0;
            }
            else
            {
                TtsVoiceIndex = -1;
            }
        }
        finally
        {
            _suppressOptionSave = prevSuppress;
            UpdateTtsCapabilities();
        }
    }

    private void UpdateTtsCapabilities()
    {
        var selected = TtsVoiceIndex >= 0 && TtsVoiceIndex < TtsVoices.Count
            ? TtsVoices[TtsVoiceIndex]
            : null;
        CanAdjustTtsPitch = _tts?.SupportsPitch(selected?.Id) ?? true;
        ShowEspeakMissingWarning = selected?.Engine == TtsEngineKind.Sherpa && _tts?.HasEspeakData == false;
    }

    private void OnTtsLoadingChanged(bool loading)
        => Dispatcher.UIThread.Post(() => IsTtsLoadingVoice = loading);

    private int GetSelectedSleepMinutes()
    {
        return TtsSleepTimerIndex >= 0 && TtsSleepTimerIndex < TtsSleepTimers.Count
            ? TtsSleepTimers[TtsSleepTimerIndex].Minutes
            : 0;
    }

    private void ConfigureSleepTimer()
    {
        _ttsSleepTimer?.Stop();
        int mins = GetSelectedSleepMinutes();
        if (mins <= 0 || !IsTtsPlaying)
            return;

        _ttsSleepTimer ??= new DispatcherTimer();
        _ttsSleepTimer.Tick -= OnSleepTimerTick;
        _ttsSleepTimer.Tick += OnSleepTimerTick;
        _ttsSleepTimer.Interval = TimeSpan.FromMinutes(mins);
        _ttsSleepTimer.Start();
    }

    private void OnSleepTimerTick(object? sender, EventArgs e)
    {
        _ttsSleepTimer?.Stop();
        if (_disposed || !IsTtsPlaying) return;
        TtsSleepTimerIndex = 0;
        TtsStop();
        ShowHud(_loc["epub.ttsSleepEnded"], force: true);
    }

    private void CancelTtsPauseDelay()
    {
        var cts = _ttsPauseDelayCts;
        _ttsPauseDelayCts = null;
        if (cts is null) return;
        try { cts.Cancel(); }
        catch (ObjectDisposedException) { }
        catch (Exception ex) { _logService?.Warn("TTS", "Error al cancelar retardo de pausa TTS", ex); }
        try { cts.Dispose(); }
        catch (ObjectDisposedException) { }
        catch (Exception ex) { _logService?.Warn("TTS", "Error al liberar retardo de pausa TTS", ex); }
    }

    private Task _ttsNextChapterLoadTask = Task.CompletedTask;
    internal Task WaitForTtsNextChapterLoadAsync() => _ttsNextChapterLoadTask;
    internal void TriggerAdvanceTtsForTest() => AdvanceTtsFromCurrent();

    private void StartSpeakingFromBlock(int startIndex)
    {
        for (int i = Math.Max(0, startIndex); i < VisibleBlocks.Count; i++)
        {
            if (!string.IsNullOrWhiteSpace(ExtractPlainText(VisibleBlocks[i])))
            {
                SpeakVisibleBlock(i);
                return;
            }
        }

        TtsStop();
    }

    private void AdvanceTtsFromCurrent()
    {
        if (_ttsReadingPages.Count == 0 || _ttsReadingPageIndex < 0 || _ttsReadingPageIndex >= _ttsReadingPages.Count)
        {
            StartSpeakingFromBlock(TtsActiveBlockIndex + 1);
            return;
        }

        // 1. Buscar siguiente bloque en la página de lectura actual
        var curPage = _ttsReadingPages[_ttsReadingPageIndex];
        for (int i = Math.Max(0, _ttsReadingBlockIndex + 1); i < curPage.Count; i++)
        {
            if (!string.IsNullOrWhiteSpace(ExtractPlainText(curPage[i])))
            {
                SpeakReadingBlock(_ttsReadingChapterIndex, _ttsReadingPages, _ttsReadingPageIndex, i);
                return;
            }
        }

        // 2. Comprobar si el usuario estaba viendo la página donde sonaba el TTS
        bool userFollowingTts = CurrentChapterIndex == _ttsReadingChapterIndex &&
                                (!IsPaginatedMode || CurrentPageInChapter == _ttsReadingPageIndex);

        // 3. Avanzar a la siguiente página dentro del mismo capítulo
        for (int p = _ttsReadingPageIndex + 1; p < _ttsReadingPages.Count; p++)
        {
            var nextPage = _ttsReadingPages[p];
            for (int i = 0; i < nextPage.Count; i++)
            {
                if (!string.IsNullOrWhiteSpace(ExtractPlainText(nextPage[i])))
                {
                    if (userFollowingTts)
                    {
                        if (IsPaginatedMode && p != CurrentPageInChapter)
                        {
                            if (p >= 0 && p < _paginatedPages.Count)
                            {
                                CurrentPageInChapter = p;
                                VisibleBlocks = _paginatedPages[p];
                                UpdateStatus();
                                NotifyLayoutMetricsChanged();
                                SpeakVisibleBlock(i);
                            }
                            else
                            {
                                // La paginación actual se redujo (resize/zoom): seguir leyendo en la snapshot vigente sin crashear.
                                SpeakReadingBlock(_ttsReadingChapterIndex, _ttsReadingPages, p, i);
                            }
                        }
                        else if (!IsPaginatedMode && p != _ttsReadingPageIndex)
                        {
                            // EPUB-18: en modo Scroll, NextStep() salta de capítulo entero; seguir en el snapshot vigente.
                            SpeakReadingBlock(_ttsReadingChapterIndex, _ttsReadingPages, p, i);
                        }
                        else
                        {
                            SpeakVisibleBlock(i);
                        }
                    }
                    else
                    {
                        SpeakReadingBlock(_ttsReadingChapterIndex, _ttsReadingPages, p, i);
                    }
                    return;
                }
            }
        }

        // 4. Fin de capítulo: temporizador o avance automático
        int sleepMins = GetSelectedSleepMinutes();
        if (sleepMins == -1)
        {
            TtsSleepTimerIndex = 0;
            TtsStop();
            ShowHud(_loc["epub.ttsSleepEnded"], force: true);
            return;
        }
        if (!TtsAutoAdvanceChapter || _ttsReadingChapterIndex + 1 >= TotalChapters)
        {
            TtsStop();
            return;
        }

        int nextChapter = _ttsReadingChapterIndex + 1;
        if (userFollowingTts)
        {
            // EPUB-03: esperar a que termine la carga asíncrona del capítulo antes de
            // empezar a leer su primer bloque (evita leer bloques del capítulo anterior).
            long expectedSerial = Volatile.Read(ref _ttsSpeakSerial);
            LoadChapter(nextChapter, goToLastPage: false, postLoad: () =>
            {
                if (_disposed || !IsTtsPlaying || Volatile.Read(ref _ttsSpeakSerial) != expectedSerial || CurrentChapterIndex != nextChapter)
                    return;
                StartSpeakingFromBlock(0);
            });
            ScheduleSaveProgress();
        }
        else
        {
            // EBOOK-02: leer el siguiente capítulo en segundo plano (solo ReadChapterBlocks).
            _ttsNextChapterLoadTask = LoadAndSpeakNextChapterAsync(nextChapter);
        }
    }

    private async Task LoadAndSpeakNextChapterAsync(int nextChapter)
    {
        long expectedSerial = Volatile.Read(ref _ttsSpeakSerial);
        try
        {
            var nextBlocks = await Task.Run(() => _book.ReadChapterBlocks(nextChapter));

            // Si el usuario detuvo el TTS o cambió de capítulo mientras cargaba, descartar.
            if (_disposed || !IsTtsPlaying || Volatile.Read(ref _ttsSpeakSerial) != expectedSerial || _ttsReadingChapterIndex != nextChapter - 1)
                return;

            // EPUB-03: PaginateBlocks invoca PageHeightMeasurer (crea controles Avalonia),
            // por lo que DEBE ejecutarse en el hilo de UI, nunca en el ThreadPool.
            IReadOnlyList<IReadOnlyList<EpubContentBlock>> nextPages = IsPaginatedMode
                ? EpubHtmlParser.PaginateBlocks(
                    nextBlocks,
                    Math.Max(140, _viewportHeight - MarginTop - MarginBottom),
                    EffectiveColumnWidth,
                    FontSize,
                    LineHeight,
                    PageHeightMeasurer,
                    avoidWidowsOrphans: EffectiveAvoidWidowsOrphans)
                : new[] { nextBlocks };

            for (int p = 0; p < nextPages.Count; p++)
            {
                for (int i = 0; i < nextPages[p].Count; i++)
                {
                    if (!string.IsNullOrWhiteSpace(ExtractPlainText(nextPages[p][i])))
                    {
                        SpeakReadingBlock(nextChapter, nextPages, p, i);
                        return;
                    }
                }
            }
            TtsStop();
        }
        catch (Exception ex)
        {
            _logService?.Error("TTS", $"Error leyendo el capítulo siguiente: {ex.Message}", ex);
        }
    }

    private void SpeakVisibleBlock(int visibleIndex, int startCharOffset = 0)
    {
        if (_tts is not { IsSupported: true } || visibleIndex < 0 || visibleIndex >= VisibleBlocks.Count)
            return;

        IReadOnlyList<IReadOnlyList<EpubContentBlock>> pages = IsPaginatedMode
            ? _paginatedPages
            : new[] { _chapterBlocks };
        int pageIdx = IsPaginatedMode ? CurrentPageInChapter : 0;
        SpeakReadingBlock(CurrentChapterIndex, pages, pageIdx, visibleIndex, startCharOffset);
    }

    private void RespeakCurrentTtsBlock()
    {
        if (TtsActiveBlock is null || _ttsReadingPages.Count == 0) return;
        SpeakReadingBlock(_ttsReadingChapterIndex, _ttsReadingPages, _ttsReadingPageIndex, _ttsReadingBlockIndex);
    }

    private void SpeakReadingBlock(
        int chapterIndex,
        IReadOnlyList<IReadOnlyList<EpubContentBlock>> pages,
        int pageIndex,
        int blockIndex,
        int startCharOffset = 0)
    {
        if (_tts is not { IsSupported: true } ||
            pageIndex < 0 || pageIndex >= pages.Count ||
            blockIndex < 0 || blockIndex >= pages[pageIndex].Count)
            return;

        var block = pages[pageIndex][blockIndex];
        string text = ExtractPlainText(block);
        if (string.IsNullOrWhiteSpace(text)) return;
        // Offset of the spoken text inside the raw concatenated inline text (what the view renders),
        // so engine-reported positions can be mapped back onto the paragraph on screen.
        string rawInlineText = block.Inlines.Count > 0 ? string.Concat(block.Inlines.Select(s => s.Text)) : "";
        int baseOffset = rawInlineText.Length - rawInlineText.TrimStart().Length;
        if (startCharOffset > 0 && startCharOffset < text.Length)
        {
            string sub = text[startCharOffset..];
            string trimmedSub = sub.TrimStart();
            baseOffset += startCharOffset + (sub.Length - trimmedSub.Length);
            text = trimmedSub;
        }
        if (string.IsNullOrWhiteSpace(text)) return;

        string? voiceId = TtsVoiceIndex >= 0 && TtsVoiceIndex < TtsVoices.Count
            ? TtsVoices[TtsVoiceIndex].Id
            : null;
        string? audioOutputId = TtsAudioOutputIndex >= 0 && TtsAudioOutputIndex < TtsAudioOutputs.Count
            ? TtsAudioOutputs[TtsAudioOutputIndex].Id
            : null;

        CancelTtsPauseDelay();
        _ttsAdvancePending = false;
        bool wasPlaying = IsTtsPlaying;

        _ttsReadingChapterIndex = chapterIndex;
        _ttsReadingPages = pages;
        _ttsReadingPageIndex = pageIndex;
        _ttsReadingBlockIndex = blockIndex;
        TtsActiveBlock = block;
        Interlocked.Increment(ref _ttsSpeakSerial);
        _ttsSpokenBaseOffset = baseOffset;
        _ttsSpokenLength = text.Length;
        TtsWordStart = baseOffset;
        TtsWordLength = 0;

        bool visibleOnCurrentPage = chapterIndex == CurrentChapterIndex &&
                                    (!IsPaginatedMode || pageIndex == CurrentPageInChapter);
        TtsActiveBlockIndex = visibleOnCurrentPage ? blockIndex : -1;

        IsTtsPlaying = true;
        IsTtsPaused = false;
        if (!wasPlaying)
            ConfigureSleepTimer();
        ContentUpdated?.Invoke();

        _ttsAdvancePending = true;
        try
        {
            _tts.Speak(text, voiceId, TtsRate, TtsVolume, TtsPitch, audioOutputId);
        }
        catch (Exception ex)
        {
            _logService?.Error("TTS", $"Error reproduciendo párrafo: {ex.Message}", ex);
            TtsStop();
        }
    }

    private void OnTtsSpeechProgress(int index, int length)
    {
        // Raised on a background thread; capture the speak serial so late events from a previous
        // paragraph are discarded once a new one has started.
        int serial = Volatile.Read(ref _ttsSpeakSerial);
        Dispatcher.UIThread.Post(() =>
        {
            if (_disposed || !IsTtsPlaying || serial != _ttsSpeakSerial || TtsActiveBlock is null) return;
            if (index < 0 || index > _ttsSpokenLength) return;
            int len = Math.Clamp(length, 0, _ttsSpokenLength - index);
            int start = _ttsSpokenBaseOffset + index;
            if (start == TtsWordStart && len == TtsWordLength) return;
            TtsWordStart = start;
            TtsWordLength = len;
            TtsSpeechPositionChanged?.Invoke();
        });
    }

    private void RebuildTtsTrackingModes()
    {
        int prevIdx = TtsTrackingModeIndex;
        bool prevSuppress = _suppressOptionSave;
        _suppressOptionSave = true;
        TtsTrackingModes.Clear();
        TtsTrackingModes.Add(_loc["epub.ttsTrackingNone"]);
        TtsTrackingModes.Add(_loc["epub.ttsTrackingLine"]);
        TtsTrackingModes.Add(_loc["epub.ttsTrackingLineWord"]);
        TtsTrackingModeIndex = Math.Clamp(prevIdx, 0, TtsTrackingModes.Count - 1);
        _suppressOptionSave = prevSuppress;
    }

    partial void OnTtsTrackingModeIndexChanged(int value)
    {
        if (_suppressOptionSave || value < 0) return;
        _settings.TtsTrackingMode = Math.Clamp(value, 0, 2);
        _settingsRepo.Set(nameof(AppSettings.TtsTrackingMode), _settings.TtsTrackingMode);
        if (IsTtsPlaying)
            ContentUpdated?.Invoke();
    }

    partial void OnTtsDimReadTextChanged(bool value)
    {
        if (_suppressOptionSave) return;
        _settings.TtsDimReadText = value;
        _settingsRepo.Set(nameof(AppSettings.TtsDimReadText), value);
        TtsSpeechPositionChanged?.Invoke();
    }

    private void OnTtsSpeakCompleted(object? sender, EventArgs e)
    {
        int serial = Volatile.Read(ref _ttsSpeakSerial);
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                if (_disposed || !IsTtsPlaying || IsTtsPaused || !_ttsAdvancePending || serial != Volatile.Read(ref _ttsSpeakSerial))
                    return;
                _ttsAdvancePending = false;

                // Skip the inter-paragraph pause when a paragraph is split across two pages
                // so narration continues smoothly across the page turn.
                bool isMidParagraphSplit = TtsActiveBlock?.ContinuesOnNextPage == true;
                int pauseMs = isMidParagraphSplit ? 0 : Math.Clamp(TtsParagraphPauseMs, 0, 1000);
                if (pauseMs > 0)
                {
                    CancelTtsPauseDelay();
                    _ttsAdvanceOnResume = true;
                    _ttsPauseDelayCts = new CancellationTokenSource();
                    var token = _ttsPauseDelayCts.Token;
                    try
                    {
                        await Task.Delay(pauseMs, token);
                    }
                    catch (OperationCanceledException)
                    {
                        return;
                    }
                    if (_disposed || !IsTtsPlaying || IsTtsPaused || token.IsCancellationRequested || serial != Volatile.Read(ref _ttsSpeakSerial))
                        return;
                    _ttsAdvanceOnResume = false;
                }

                AdvanceTtsFromCurrent();
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                _logService?.Error("TTS", $"Error avanzando narración: {ex.Message}", ex);
                TtsStop();
            }
        });
    }
}
