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
    // MARCADORES, SUBRAYADOS Y NOTAS
    // ═══════════════════════════════════════════════════════════════

    private void LoadAnnotations()
    {
        if (_annotationRepo is null) return;
        if (Application.Current is null)
        {
            Bookmarks.Clear();
            foreach (var b in _annotationRepo.GetBookmarks(BookPath))
                Bookmarks.Add(b);
            Highlights.Clear();
            foreach (var h in _annotationRepo.GetHighlights(BookPath))
                Highlights.Add(h);
            UpdateBookmarkState();
            return;
        }

        string path = BookPath;
        var repo = _annotationRepo;
        _ = Task.Run(() => (Bookmarks: repo.GetBookmarks(path), Highlights: repo.GetHighlights(path)))
            .ContinueWith(t =>
            {
                if (t.IsFaulted || _disposed) return;
                var (bookmarks, highlights) = t.Result;
                Dispatcher.UIThread.Post(() =>
                {
                    if (_disposed) return;
                    Bookmarks.Clear();
                    foreach (var b in bookmarks)
                        Bookmarks.Add(b);
                    Highlights.Clear();
                    foreach (var h in highlights)
                        Highlights.Add(h);
                    UpdateBookmarkState();
                    if (highlights.Count > 0)
                        ContentUpdated?.Invoke();
                });
            }, TaskScheduler.Default);
    }

    private int GetCurrentBookmarkPageKey()
        => IsPaginatedMode ? CurrentPageInChapter : Math.Max(0, _currentScrollBlockIndex);

    private void UpdateBookmarkState()
    {
        int key = GetCurrentBookmarkPageKey();
        IsCurrentPageBookmarked = Bookmarks.Any(b =>
            b.ChapterIndex == CurrentChapterIndex && b.PageInChapter == key);
    }

    [RelayCommand]
    private void SelectSidePanelTab(string tabIdx)
    {
        if (int.TryParse(tabIdx, out int idx))
            SidePanelTabIndex = Math.Clamp(idx, 0, 1);
    }

    [RelayCommand]
    public void OpenAnnotationsPanel()
    {
        SidePanelTabIndex = 1;
        IsTocVisible = true;
    }

    [RelayCommand]
    public void ToggleBookmarkCurrentPage()
    {
        if (_annotationRepo is null || TotalChapters == 0) return;

        int key = GetCurrentBookmarkPageKey();
        var existing = Bookmarks.FirstOrDefault(b =>
            b.ChapterIndex == CurrentChapterIndex && b.PageInChapter == key);

        if (existing is not null)
        {
            _annotationRepo.DeleteBookmark(existing.Id);
            Bookmarks.Remove(existing);
            IsCurrentPageBookmarked = false;
            ShowHud(_loc["epub.bookmarkRemoved"], force: true);
            return;
        }

        string preview = BuildCurrentPagePreview();
        string title = string.IsNullOrWhiteSpace(preview)
            ? (IsPaginatedMode
                ? $"{CurrentChapterTitle} · Pág. {key + 1}"
                : $"{CurrentChapterTitle} · #{key + 1}")
            : $"{CurrentChapterTitle} — {preview}";
        var added = _annotationRepo.AddBookmark(BookPath, CurrentChapterIndex, key, title);
        Bookmarks.Add(added);
        IsCurrentPageBookmarked = true;
        ShowHud(_loc["epub.bookmarkAdded"], force: true);
    }

    private string BuildCurrentPagePreview()
    {
        int startIdx = IsPaginatedMode ? 0 : Math.Clamp(_currentScrollBlockIndex, 0, Math.Max(0, VisibleBlocks.Count - 1));
        for (int i = startIdx; i < VisibleBlocks.Count; i++)
        {
            var txt = ExtractPlainText(VisibleBlocks[i]);
            if (!string.IsNullOrWhiteSpace(txt))
                return txt.Length > 48 ? txt[..48].TrimEnd() + "…" : txt;
        }
        return "";
    }

    public int GetChapterBlockIndex(EpubContentBlock visibleBlock)
    {
        if (visibleBlock.SourceBlockIndex >= 0 && visibleBlock.SourceBlockIndex < _chapterBlocks.Count)
            return visibleBlock.SourceBlockIndex;

        if (_chapterBlockIndexMap.TryGetValue(visibleBlock, out int mappedIdx))
            return mappedIdx;

        // EPUB-24: exigir coincidencia única en el fallback por texto.
        string needle = ExtractPlainText(visibleBlock);
        return ResolveUniqueBlockIndexByText(needle);
    }

    /// <summary>
    /// UI-02: resolución del índice de bloque para una selección de texto.
    /// Solo acepta coincidencia única: 0 o varias coincidencias → -1
    /// (sin anclar; evita pintar la primera ocurrencia de un texto repetido).
    /// </summary>
    internal int ResolveUniqueBlockIndexByText(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return -1;
        int found = -1;
        for (int i = 0; i < _chapterBlocks.Count; i++)
        {
            if (!ExtractPlainText(_chapterBlocks[i]).Contains(text, StringComparison.Ordinal)) continue;
            if (found >= 0) return -1; // ambigua: el texto aparece en varios bloques
            found = i;
        }
        return found;
    }

    public EbookHighlightEntry? AddHighlight(
        int chapterBlockIndex,
        int startChar,
        int endChar,
        string colorHex,
        string selectedText,
        string note = "",
        int endBlockIndex = -1)
    {
        if (_annotationRepo is null || string.IsNullOrWhiteSpace(selectedText)) return null;
        // UI-02: un resaltaje sin bloque anclado no se puede pintar nunca;
        // persistirlo crearía una anotación fantasma en la BD.
        if (chapterBlockIndex < 0)
        {
            _logService?.Warn("EpubReader", "Resaltaje descartado: la selección no está anclada a un bloque identificable");
            return null;
        }
        var entry = _annotationRepo.AddHighlight(
            BookPath,
            CurrentChapterIndex,
            chapterBlockIndex,
            startChar,
            endChar,
            colorHex,
            selectedText.Trim(),
            note.Trim(),
            endBlockIndex);
        Highlights.Add(entry);
        if (!ShowHighlights)
            ShowHighlights = true;
        else
            ContentUpdated?.Invoke();
        return entry;
    }

    public void UpdateHighlightNote(long id, string note)
    {
        if (_annotationRepo is null) return;
        _annotationRepo.UpdateHighlightNote(id, note.Trim());
        for (int i = 0; i < Highlights.Count; i++)
        {
            if (Highlights[i].Id == id)
            {
                Highlights[i] = Highlights[i] with { Note = note.Trim() };
                break;
            }
        }
    }

    [RelayCommand]
    private void DeleteBookmark(EbookBookmarkEntry? entry)
    {
        if (entry is null || _annotationRepo is null) return;
        _annotationRepo.DeleteBookmark(entry.Id);
        Bookmarks.Remove(entry);
        UpdateBookmarkState();
    }

    [RelayCommand]
    private void DeleteHighlight(EbookHighlightEntry? entry)
    {
        if (entry is null || _annotationRepo is null) return;
        _annotationRepo.DeleteHighlight(entry.Id);
        Highlights.Remove(entry);
        ContentUpdated?.Invoke();
    }

    [RelayCommand]
    private async Task GoToBookmark(EbookBookmarkEntry? entry)
    {
        if (entry is null) return;
        try
        {
            if (entry.ChapterIndex != CurrentChapterIndex)
            {
                GoToChapter(entry.ChapterIndex);
                // CONC-03: esperar la carga del capítulo destino antes de leer
                // _paginatedPages del destino.
                await AwaitChapterLoadAsync();
                int clamped = TotalChapters == 0 ? -1 : Math.Clamp(entry.ChapterIndex, 0, TotalChapters - 1);
                if (clamped >= 0 && CurrentChapterIndex != clamped) return;
            }

            if (IsPaginatedMode && entry.PageInChapter >= 0 && entry.PageInChapter < TotalPagesInChapter)
            {
                CurrentPageInChapter = entry.PageInChapter;
                VisibleBlocks = _paginatedPages[CurrentPageInChapter];
                UpdateStatus();
                NotifyLayoutMetricsChanged();
                ContentUpdated?.Invoke();
            }
            else if (!IsPaginatedMode && entry.PageInChapter > 0)
            {
                await NavigateToChapterBlockAsync(entry.ChapterIndex, entry.PageInChapter, null, forceRender: false);
            }
        }
        catch (Exception ex)
        {
            _logService?.Warn("EPUB", $"Error yendo al marcador: {ex.Message}");
        }
    }

    [RelayCommand]
    private async Task GoToHighlight(EbookHighlightEntry? entry)
    {
        if (entry is null) return;
        await NavigateToChapterBlockAsync(entry.ChapterIndex, entry.BlockIndex, entry.SelectedText, entry.StartChar, forceRender: false);
    }

}
