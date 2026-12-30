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
    // BÚSQUEDA DE TEXTO EN EL LIBRO (Ctrl+F, no case sensitive por defecto)
    // ═══════════════════════════════════════════════════════════════

    [RelayCommand]
    public void OpenSearch() => IsSearchOpen = true;

    [RelayCommand]
    public void CloseSearch()
    {
        IsSearchOpen = false;
        ContentUpdated?.Invoke();
    }

    // U6 / EPUB-10: caché thread-safe de texto plano por capítulo (evita carreras en búsquedas solapadas).
    private readonly System.Collections.Concurrent.ConcurrentDictionary<int, List<string>> _searchPlainTextCache = new();

    [ObservableProperty] private string _searchProgressText = "";
    public bool IsSearchProgressVisible => !string.IsNullOrEmpty(SearchProgressText);

    private void SetSearchProgress(string text)
    {
        if (_disposed) return;
        SearchProgressText = text;
        OnPropertyChanged(nameof(IsSearchProgressVisible));
    }

    private List<string> GetChapterPlainText(int chapterIndex, CancellationToken ct)
    {
        if (_searchPlainTextCache.TryGetValue(chapterIndex, out var cached)) return cached;
        ct.ThrowIfCancellationRequested();
        var blocks = _book.ReadChapterBlocks(chapterIndex);
        var plain = new List<string>(blocks.Count);
        foreach (var b in blocks) plain.Add(ExtractPlainText(b));
        _searchPlainTextCache[chapterIndex] = plain;
        return plain;
    }

    partial void OnSearchQueryChanged(string value) => RebuildSearchMatches();
    partial void OnSearchCaseSensitiveChanged(bool value) => RebuildSearchMatches();

    private void RebuildSearchMatches()
    {
        if (_searchCts is not null)
        {
            try { _searchCts.Cancel(); } catch { }
            try { _searchCts.Dispose(); } catch { }
            _searchCts = null;
        }

        string needle = SearchQuery;
        bool caseSensitive = SearchCaseSensitive;

        if (_disposed || string.IsNullOrWhiteSpace(needle) || TotalChapters == 0)
        {
            SearchMatches.Clear();
            CurrentSearchMatchIndex = -1;
            _pendingSearchTask = Task.CompletedTask;
            SetSearchProgress("");
            OnPropertyChanged(nameof(SearchCounterText));
            OnPropertyChanged(nameof(ActiveSearchMatch));
            ContentUpdated?.Invoke();
            return;
        }

        var cts = new CancellationTokenSource();
        _searchCts = cts;
        var ct = cts.Token;
        int totalChapters = TotalChapters;
        var comparison = caseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;

        _pendingSearchTask = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(250, ct).ConfigureAwait(false);
                var results = new List<EpubSearchMatch>();

                for (int ch = 0; ch < totalChapters; ch++)
                {
                    ct.ThrowIfCancellationRequested();
                    if (_disposed || results.Count >= MaxSearchMatches) break;

                    Dispatcher.UIThread.Post(() =>
                    {
                        if (!ct.IsCancellationRequested && !_disposed)
                            SetSearchProgress(_loc.Translate("epub.searchProgress", ("n", ch + 1), ("m", totalChapters)));
                    });

                    var plain = GetChapterPlainText(ch, ct);
                    string chTitle = _book.Chapters[ch].Title;
                    for (int b = 0; b < plain.Count; b++)
                    {
                        if (results.Count >= MaxSearchMatches) break;
                        string blockPlain = plain[b];
                        if (string.IsNullOrEmpty(blockPlain)) continue;

                        int pos = 0;
                        while ((pos = blockPlain.IndexOf(needle, pos, comparison)) >= 0)
                        {
                            int previewStart = Math.Max(0, pos - 24);
                            int previewLen = Math.Min(blockPlain.Length - previewStart, needle.Length + 48);
                            string preview = blockPlain.Substring(previewStart, previewLen).Trim();
                            results.Add(new EpubSearchMatch(ch, b, pos, needle.Length, preview, chTitle));
                            if (results.Count >= MaxSearchMatches) break;
                            pos += Math.Max(1, needle.Length);
                        }
                    }
                }

                if (ct.IsCancellationRequested || _disposed) return;

                void ApplyResults()
                {
                    if (ct.IsCancellationRequested || _disposed) return;
                    SetSearchProgress("");
                    SearchMatches.Clear();
                    foreach (var m in results)
                        SearchMatches.Add(m);

                    if (SearchMatches.Count > 0)
                    {
                        int firstInOrAfter = results.FindIndex(m => m.ChapterIndex >= CurrentChapterIndex);
                        CurrentSearchMatchIndex = firstInOrAfter >= 0 ? firstInOrAfter : 0;
                        // Fire-and-forget en el dispatch de UI: NavigateToChapterBlockAsync
                        // ya captura sus propios errores, nada escapa al hilo.
                        _ = NavigateToSearchMatch(SearchMatches[CurrentSearchMatchIndex]);
                    }
                    else
                    {
                        CurrentSearchMatchIndex = -1;
                        ContentUpdated?.Invoke();
                    }

                    OnPropertyChanged(nameof(SearchCounterText));
                    OnPropertyChanged(nameof(ActiveSearchMatch));
                }

                if (Application.Current is not null && !Dispatcher.UIThread.CheckAccess())
                    Dispatcher.UIThread.Post(ApplyResults);
                else
                    ApplyResults();
            }
            catch (OperationCanceledException) { }
            catch (ObjectDisposedException) when (_disposed) { }
            catch (Exception ex)
            {
                _logService?.Warn("EPUB", $"Error buscando en el libro: {ex.Message}");
                if (Application.Current is not null && !Dispatcher.UIThread.CheckAccess())
                    Dispatcher.UIThread.Post(() => SetSearchProgress(""));
                else
                    SetSearchProgress("");
            }
        }, ct);
    }

    [RelayCommand]
    public async Task FindNext()
    {
        if (SearchMatches.Count == 0) return;
        CurrentSearchMatchIndex = (CurrentSearchMatchIndex + 1) % SearchMatches.Count;
        OnPropertyChanged(nameof(SearchCounterText));
        OnPropertyChanged(nameof(ActiveSearchMatch));
        await NavigateToSearchMatch(SearchMatches[CurrentSearchMatchIndex]);
    }

    [RelayCommand]
    public async Task FindPrev()
    {
        if (SearchMatches.Count == 0) return;
        CurrentSearchMatchIndex = (CurrentSearchMatchIndex - 1 + SearchMatches.Count) % SearchMatches.Count;
        OnPropertyChanged(nameof(SearchCounterText));
        OnPropertyChanged(nameof(ActiveSearchMatch));
        await NavigateToSearchMatch(SearchMatches[CurrentSearchMatchIndex]);
    }

    private async Task NavigateToSearchMatch(EpubSearchMatch match)
    {
        await NavigateToChapterBlockAsync(match.ChapterIndex, match.BlockIndex, SearchQuery, match.StartChar, forceRender: true);
    }

    internal static int FindPaginatedPageForBlock(
        IReadOnlyList<IReadOnlyList<EpubContentBlock>> pages,
        EpubContentBlock? targetBlock,
        int blockIndex,
        int startChar,
        string? fallbackText,
        StringComparison comparison)
    {
        if (targetBlock is not null)
        {
            for (int p = 0; p < pages.Count; p++)
            {
                if (pages[p].Any(b => ReferenceEquals(b, targetBlock)))
                    return p;
            }
        }

        // EPUB-19: para párrafos partidos en head/tail, usar SourceBlockIndex + SourceCharOffset.
        if (blockIndex >= 0)
        {
            int bestByOffset = -1;
            int firstMatchPage = -1;
            for (int p = 0; p < pages.Count; p++)
            {
                foreach (var b in pages[p])
                {
                    if (b.SourceBlockIndex != blockIndex) continue;
                    if (firstMatchPage < 0) firstMatchPage = p;

                    if (startChar >= 0)
                    {
                        int len = ExtractPlainText(b).Length;
                        if (startChar >= b.SourceCharOffset && startChar < b.SourceCharOffset + Math.Max(1, len))
                            return p;
                        if (b.SourceCharOffset <= startChar)
                            bestByOffset = p;
                    }
                }
            }

            if (bestByOffset >= 0) return bestByOffset;
            if (firstMatchPage >= 0) return firstMatchPage;
        }

        if (!string.IsNullOrEmpty(fallbackText))
        {
            for (int p = 0; p < pages.Count; p++)
            {
                if (pages[p].Any(b => ExtractPlainText(b).Contains(fallbackText, comparison)))
                    return p;
            }
        }

        return -1;
    }

    private async Task NavigateToChapterBlockAsync(int chapterIndex, int blockIndex, string? fallbackText, int startChar = -1, bool forceRender = true)
    {
        try
        {
            bool chapterChanged = chapterIndex != CurrentChapterIndex;
            if (chapterChanged)
            {
                GoToChapter(chapterIndex);
                // CONC-03: esperar la carga del capítulo destino antes de leer
                // _chapterBlocks/_paginatedPages (antes se leían del capítulo anterior).
                await AwaitChapterLoadAsync();
                int clamped = TotalChapters == 0 ? -1 : Math.Clamp(chapterIndex, 0, TotalChapters - 1);
                if (clamped >= 0 && CurrentChapterIndex != clamped) return; // navegación posterior tomó el control
            }

            if (IsPaginatedMode)
            {
                if (blockIndex >= 0 && blockIndex < _chapterBlocks.Count)
                {
                    var targetBlock = _chapterBlocks[blockIndex];
                    string targetText = !string.IsNullOrEmpty(fallbackText) ? fallbackText : ExtractPlainText(targetBlock);
                    var comparison = SearchCaseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;

                    int foundPage = FindPaginatedPageForBlock(_paginatedPages, targetBlock, blockIndex, startChar, targetText, comparison);

                    if (foundPage >= 0 && foundPage < TotalPagesInChapter)
                    {
                        CurrentPageInChapter = foundPage;
                        VisibleBlocks = _paginatedPages[CurrentPageInChapter];
                        UpdateStatus();
                        NotifyLayoutMetricsChanged();
                    }
                }

                if (!chapterChanged || forceRender)
                    ContentUpdated?.Invoke();
                return;
            }

            int resolvedBlockIndex = blockIndex;
            if ((resolvedBlockIndex < 0 || resolvedBlockIndex >= _chapterBlocks.Count) && !string.IsNullOrWhiteSpace(fallbackText))
            {
                for (int i = 0; i < _chapterBlocks.Count; i++)
                {
                    if (ExtractPlainText(_chapterBlocks[i]).Contains(fallbackText, StringComparison.OrdinalIgnoreCase))
                    {
                        resolvedBlockIndex = i;
                        break;
                    }
                }
            }

            if (!chapterChanged && forceRender)
                ContentUpdated?.Invoke();

            if (resolvedBlockIndex >= 0)
                ScrollToBlockRequested?.Invoke(resolvedBlockIndex, fallbackText, startChar);
        }
        catch (Exception ex)
        {
            _logService?.Warn("EPUB", $"Error navegando a bloque: {ex.Message}");
        }
    }

    public static string ExtractPlainText(EpubContentBlock block)
        => LupasReader.Services.Epub.EpubHtmlParser.ExtractPlainText(block);

    public static string ExtractRawText(EpubContentBlock block)
    {
        if (block.Inlines.Count == 0) return "";
        return string.Concat(block.Inlines.Select(s => s.Text));
    }

}
