using System.Collections.Concurrent;
using System.Reflection;
using LupasReader.Data;
using LupasReader.Models;
using LupasReader.Services;
using LupasReader.Services.Epub;
using LupasReader.ViewModels;
using LupasReader.Views.Helpers;
using Xunit;

namespace LupasReader.Tests;

/// <summary>
/// Bloque 10C — EPUB búsqueda, anotaciones, TTS y paginación:
/// EPUB-10, EPUB-11, EPUB-14, EPUB-18, EPUB-19, EPUB-23, EPUB-24.
/// </summary>
public sealed class Block10CEpubStateTests : IDisposable
{
    private readonly string _tempDir;
    private readonly AppDatabase _db;
    private readonly SettingsRepository _settingsRepo;
    private readonly LibraryRepository _libRepo;
    private readonly EbookAnnotationRepository _annotationRepo;
    private readonly LocalizationService _loc;

    public Block10CEpubStateTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "lupas_b10c_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _db = new AppDatabase(Path.Combine(_tempDir, "test.db"));
        _settingsRepo = new SettingsRepository(_db);
        _libRepo = new LibraryRepository(_db);
        _annotationRepo = new EbookAnnotationRepository(_db);
        _loc = new LocalizationService();
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch { }
    }

    private sealed class RecordingTtsService : ITtsService
    {
        public bool IsSupported => true;
        public List<string> Spoken { get; } = [];
        public int ResumeCount { get; private set; }
        public int PauseCount { get; private set; }
        public event EventHandler? SpeakCompleted { add { } remove { } }
        public IReadOnlyList<TtsVoiceChoice> GetVoices() => [];
        public IReadOnlyList<TtsAudioOutputChoice> GetAudioOutputs() => [];
        public void Speak(string text, string? voiceName, int rate, int volume, int pitchPercent, string? audioOutputId = null)
            => Spoken.Add(text);
        public void Pause() => PauseCount++;
        public void Resume() => ResumeCount++;
        public void Stop() { }
        public void Dispose() { }
    }

    private EpubReaderViewModel CreateVm(
        EpubBook book,
        AppSettings? settings = null,
        ITtsService? tts = null)
    {
        settings ??= new AppSettings();
        return new EpubReaderViewModel(
            book,
            _libRepo,
            _settingsRepo,
            settings,
            _loc,
            initialChapterIndex: 0,
            onSessionChanged: () => { },
            annotationRepo: _annotationRepo,
            ttsService: tts,
            isNotInLibrary: true,
            fontLoader: EpubFontService.GetPresetFonts);
    }

    private static EpubBook CreateBook(string path, params IReadOnlyList<EpubContentBlock>[] chapterBlocks)
    {
        var chapters = new List<EpubChapterInfo>();
        var toc = new List<EpubTocItem>();
        for (int i = 0; i < chapterBlocks.Length; i++)
        {
            string href = $"ch{i + 1}.xhtml";
            chapters.Add(new EpubChapterInfo(i, $"ch{i + 1}", href, $"Cap {i + 1}"));
            toc.Add(new EpubTocItem($"Cap {i + 1}", href, i));
        }
        return EpubBook.CreatePrebuilt(path, "Test", new ComicMetadata { Title = "Test" }, null, chapters, toc, chapterBlocks);
    }

    // ── EPUB-10: _searchPlainTextCache is ConcurrentDictionary ──

    [Fact]
    public void SearchPlainTextCache_IsConcurrentDictionary()
    {
        var field = typeof(EpubReaderViewModel).GetField("_searchPlainTextCache", BindingFlags.NonPublic | BindingFlags.Instance)!;
        Assert.Equal(typeof(ConcurrentDictionary<int, List<string>>), field.FieldType);
    }

    // ── EPUB-11: Closing search clears search highlights ──

    [Fact]
    public void EpubBlockRenderer_CollectTextHighlightsCore_NoHighlightsWhenSearchClosed()
    {
        // When IsSearchOpen is false, EpubBlockRenderer passes null for searchQuery.
        var results = EpubBlockRenderer.CollectTextHighlightsCore(
            "Hello world hello",
            highlights: null,
            currentChapterIndex: 0,
            chapterBlockIndex: 0,
            searchQuery: null,
            searchCaseSensitive: false);

        Assert.Empty(results);
    }

    // ── EPUB-14: LoadChapter does not leak stale postLoad across chapters ──

    [Fact]
    public async Task LoadChapter_StalePostLoad_DoesNotFireOnNextChapter()
    {
        using var book = CreateBook(
            Path.Combine(_tempDir, "epub14.epub"),
            [new EpubContentBlock(EpubBlockKind.Paragraph, [new EpubInlineSpan("Chapter 0")])],
            [new EpubContentBlock(EpubBlockKind.Paragraph, [new EpubInlineSpan("Chapter 1")])]);
        using var vm = CreateVm(book);

        bool staleFired = false;
        var loadMethod = typeof(EpubReaderViewModel).GetMethod("LoadChapter", BindingFlags.NonPublic | BindingFlags.Instance)!;
        var awaitMethod = typeof(EpubReaderViewModel).GetMethod("AwaitChapterLoadAsync", BindingFlags.NonPublic | BindingFlags.Instance)!;

        loadMethod.Invoke(vm, [0, false, (Action)(() => staleFired = true)]);
        loadMethod.Invoke(vm, [1, false, null]);
        await (Task)awaitMethod.Invoke(vm, null)!;

        Assert.False(staleFired);
        Assert.Equal(1, vm.CurrentChapterIndex);
    }

    // ── EPUB-18: TtsPrevParagraph crosses page boundary to previous page ──

    [Fact]
    public void TtsPrevParagraph_FromBlockZero_MovesToPreviousPage()
    {
        var tts = new RecordingTtsService();
        using var book = CreateBook(
            Path.Combine(_tempDir, "epub18.epub"),
            [
                new EpubContentBlock(EpubBlockKind.Paragraph, [new EpubInlineSpan("First page text")]),
                new EpubContentBlock(EpubBlockKind.Paragraph, [new EpubInlineSpan("Second page text")])
            ]);
        using var vm = CreateVm(book, tts: tts);

        IReadOnlyList<IReadOnlyList<EpubContentBlock>> pages =
        [
            [new EpubContentBlock(EpubBlockKind.Paragraph, [new EpubInlineSpan("First page text")])],
            [new EpubContentBlock(EpubBlockKind.Paragraph, [new EpubInlineSpan("Second page text")])]
        ];

        var t = typeof(EpubReaderViewModel);
        t.GetField("_ttsReadingPages", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(vm, pages);
        t.GetField("_ttsReadingChapterIndex", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(vm, 0);
        t.GetField("_ttsReadingPageIndex", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(vm, 1);
        t.GetField("_ttsReadingBlockIndex", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(vm, 0);
        vm.IsTtsPlaying = true;

        var prevMethod = t.GetMethod("TtsPrevParagraph", BindingFlags.NonPublic | BindingFlags.Instance)!;
        prevMethod.Invoke(vm, null);

        Assert.Single(tts.Spoken);
        Assert.Equal("First page text", tts.Spoken[0]);
    }

    // ── EPUB-19: PaginateBlocks propagates SourceBlockIndex/SourceCharOffset and search navigates accurately ──

    [Fact]
    public void FindPaginatedPageForBlock_UsesSourceCharOffsetForSplitParagraph()
    {
        string repeated = "clave " + string.Join(" ", Enumerable.Repeat("texto", 40)) + " clave final";
        var block = new EpubContentBlock(EpubBlockKind.Paragraph, [new EpubInlineSpan(repeated)]);

        double Measure(IReadOnlyList<EpubContentBlock> blocks)
            => blocks.Sum(b => b.Inlines.Sum(s => s.Text.Length) * 2.0);

        var pages = EpubHtmlParser.PaginateBlocks([block], 200, 400, 16, 1.4, Measure);
        Assert.True(pages.Count > 1);
        Assert.Equal(0, pages[0][0].SourceBlockIndex);
        Assert.Equal(0, pages[1][0].SourceBlockIndex);
        Assert.True(pages[1][0].SourceCharOffset > 0);

        int lastIdx = repeated.LastIndexOf("clave", StringComparison.Ordinal);
        int pageFound = EpubReaderViewModel.FindPaginatedPageForBlock(
            pages, block, blockIndex: 0, startChar: lastIdx, fallbackText: "clave", StringComparison.OrdinalIgnoreCase);

        Assert.Equal(pages.Count - 1, pageFound);
    }

    // ── EPUB-23: Scroll mode bookmarks are keyed by block index ──

    [Fact]
    public async Task ScrollBookmarks_AllowMultiplePerChapterAndRemoveOnlyCurrent()
    {
        using var book = CreateBook(
            Path.Combine(_tempDir, "epub23.epub"),
            [
                new EpubContentBlock(EpubBlockKind.Paragraph, [new EpubInlineSpan("Block 0")]),
                new EpubContentBlock(EpubBlockKind.Paragraph, [new EpubInlineSpan("Block 1")]),
                new EpubContentBlock(EpubBlockKind.Paragraph, [new EpubInlineSpan("Block 2")])
            ]);
        var settings = new AppSettings { EpubReadingMode = EpubReadingMode.Scroll };
        using var vm = CreateVm(book, settings);

        var awaitMethod = typeof(EpubReaderViewModel).GetMethod("AwaitChapterLoadAsync", BindingFlags.NonPublic | BindingFlags.Instance)!;
        await (Task)awaitMethod.Invoke(vm, null)!;

        vm.CurrentScrollBlockIndex = 0;
        vm.ToggleBookmarkCurrentPage();
        Assert.Single(vm.Bookmarks);
        Assert.True(vm.IsCurrentPageBookmarked);

        vm.CurrentScrollBlockIndex = 2;
        Assert.False(vm.IsCurrentPageBookmarked);
        vm.ToggleBookmarkCurrentPage();
        Assert.Equal(2, vm.Bookmarks.Count);
        Assert.True(vm.IsCurrentPageBookmarked);

        // Quitar el del bloque 2 conserva el del bloque 0
        vm.ToggleBookmarkCurrentPage();
        Assert.Single(vm.Bookmarks);
        Assert.Equal(0, vm.Bookmarks[0].PageInChapter);
    }

    // ── EPUB-24: GetChapterBlockIndex uses SourceBlockIndex and requires uniqueness on text fallback ──

    [Fact]
    public async Task GetChapterBlockIndex_PrefersSourceBlockIndex_AndRejectsAmbiguousFallback()
    {
        using var book = CreateBook(
            Path.Combine(_tempDir, "epub24.epub"),
            [
                new EpubContentBlock(EpubBlockKind.Paragraph, [new EpubInlineSpan("Fin.")]),
                new EpubContentBlock(EpubBlockKind.Paragraph, [new EpubInlineSpan("Otro texto.")]),
                new EpubContentBlock(EpubBlockKind.Paragraph, [new EpubInlineSpan("Fin.")])
            ]);
        using var vm = CreateVm(book);

        var awaitMethod = typeof(EpubReaderViewModel).GetMethod("AwaitChapterLoadAsync", BindingFlags.NonPublic | BindingFlags.Instance)!;
        await (Task)awaitMethod.Invoke(vm, null)!;

        // Clon sin referencia en el mapa pero con SourceBlockIndex = 2
        var splitClone = new EpubContentBlock(EpubBlockKind.Paragraph, [new EpubInlineSpan("Fin.")], SourceBlockIndex: 2);
        Assert.Equal(2, vm.GetChapterBlockIndex(splitClone));

        // Clon sin referencia y sin SourceBlockIndex con texto duplicado ("Fin.") -> -1
        var ambiguous = new EpubContentBlock(EpubBlockKind.Paragraph, [new EpubInlineSpan("Fin.")]);
        Assert.Equal(-1, vm.GetChapterBlockIndex(ambiguous));
    }
}
