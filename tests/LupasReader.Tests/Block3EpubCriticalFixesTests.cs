using System.Collections.Specialized;
using System.IO.Compression;
using System.Text;
using Avalonia.Media;
using LupasReader.Data;
using LupasReader.Models;
using LupasReader.Services;
using LupasReader.Services.Epub;
using LupasReader.ViewModels;
using LupasReader.Views;
using SkiaSharp;
using Xunit;

namespace LupasReader.Tests;

/// <summary>
/// Bloque 3 de críticos (Motor EPUB):
/// - EPUB-01: LoadFontsInBackgroundAsync publica AvailableFonts en el SynchronizationContext capturado y reaplica la fuente guardada.
/// - EPUB-02: DetectComicLike recolecta todas las imágenes más allá de los primeros 12 capítulos.
/// - EPUB-03: Auto-avance TTS espera la carga del siguiente capítulo (userFollowingTts) y ejecuta PaginateBlocks fuera del ThreadPool.
/// - EPUB-04: Virtualización scroll reemplaza placeholders in-place, filtra ventana visible y corrige offset con alturas previas.
/// </summary>
public sealed class Block3EpubCriticalFixesTests : IDisposable
{
    private readonly string _tempDir;

    public Block3EpubCriticalFixesTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "lupas_block3_tests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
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

    private sealed class RecordingSyncContext : SynchronizationContext
    {
        public int PostCount;
        public override void Post(SendOrPostCallback d, object? state)
        {
            Interlocked.Increment(ref PostCount);
            ThreadPool.QueueUserWorkItem(_ =>
            {
                var prev = Current;
                SetSynchronizationContext(this);
                try { d(state); }
                finally { SetSynchronizationContext(prev); }
            });
        }
    }

    private sealed class RecordingTtsService : ITtsService
    {
        public List<string> SpokenTexts { get; } = [];
        public bool IsSupported => true;
        public event EventHandler? SpeakCompleted { add { } remove { } }
        public IReadOnlyList<TtsVoiceChoice> GetVoices() => [];
        public IReadOnlyList<TtsAudioOutputChoice> GetAudioOutputs() => [];
        public void Speak(string text, string? voiceName, int rate, int volume, int pitchPercent, string? audioOutputId = null)
        {
            lock (SpokenTexts)
                SpokenTexts.Add(text);
        }
        public void Pause() { }
        public void Resume() { }
        public void Stop() { }
        public void Dispose() { }
    }

    private static EpubBook CreatePrebuiltBook(string filePath, params string[] chapterTexts)
    {
        var chapters = new List<EpubChapterInfo>(chapterTexts.Length);
        var toc = new List<EpubTocItem>(chapterTexts.Length);
        var blocks = new List<IReadOnlyList<EpubContentBlock>>(chapterTexts.Length);
        for (int i = 0; i < chapterTexts.Length; i++)
        {
            string href = $"ch{i + 1}.xhtml";
            chapters.Add(new EpubChapterInfo(i, $"ch{i + 1}", href, $"Cap {i + 1}"));
            toc.Add(new EpubTocItem($"Cap {i + 1}", href, i));
            blocks.Add([new EpubContentBlock(EpubBlockKind.Paragraph, [new EpubInlineSpan(chapterTexts[i])])]);
        }

        return EpubBook.CreatePrebuilt(
            filePath,
            "Test Book",
            new ComicMetadata(),
            coverBytes: null,
            chapters,
            toc,
            blocks);
    }

    private static void WriteZipText(ZipArchive zip, string entryName, string content)
    {
        var entry = zip.CreateEntry(entryName);
        using var stream = entry.Open();
        using var writer = new StreamWriter(stream, Encoding.UTF8);
        writer.Write(content);
    }

    private static byte[] CreateTinyPng()
    {
        using var bmp = new SKBitmap(8, 8);
        bmp.Erase(SKColors.Coral);
        using var img = SKImage.FromBitmap(bmp);
        using var data = img.Encode(SKEncodedImageFormat.Png, 90);
        return data.ToArray();
    }

    private string CreateComicOrProseEpub(string fileName, int chapterCount, bool comicLike)
    {
        string path = Path.Combine(_tempDir, fileName);
        byte[] png = CreateTinyPng();
        var manifest = new StringBuilder();
        var spine = new StringBuilder();

        using var fs = File.Create(path);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create);

        WriteZipText(zip, "mimetype", "application/epub+zip");
        WriteZipText(zip, "META-INF/container.xml", """
            <?xml version="1.0"?>
            <container version="1.0" xmlns="urn:oasis:names:tc:opendocument:xmlns:container">
              <rootfiles><rootfile full-path="OEBPS/content.opf" media-type="application/oebps-package+xml"/></rootfiles>
            </container>
            """);

        for (int i = 1; i <= chapterCount; i++)
        {
            manifest.AppendLine($"    <item id=\"ch{i}\" href=\"ch{i}.xhtml\" media-type=\"application/xhtml+xml\"/>");
            spine.AppendLine($"    <itemref idref=\"ch{i}\"/>");

            if (comicLike)
            {
                string imgName = $"page{i:D2}.png";
                manifest.AppendLine($"    <item id=\"img{i}\" href=\"{imgName}\" media-type=\"image/png\"/>");
                var entry = zip.CreateEntry($"OEBPS/{imgName}");
                using (var es = entry.Open())
                    es.Write(png);

                WriteZipText(zip, $"OEBPS/ch{i}.xhtml",
                    $"<html xmlns=\"http://www.w3.org/1999/xhtml\"><body><img src=\"{imgName}\" alt=\"p{i}\"/></body></html>");
            }
            else
            {
                string prose = string.Join(" ", Enumerable.Repeat($"Paragraph {i} contains enough prose words.", 8));
                WriteZipText(zip, $"OEBPS/ch{i}.xhtml",
                    $"<html xmlns=\"http://www.w3.org/1999/xhtml\"><body><p>{prose}</p></body></html>");
            }
        }

        WriteZipText(zip, "OEBPS/content.opf", $"""
            <?xml version="1.0" encoding="utf-8"?>
            <package xmlns="http://www.idpf.org/2007/opf" version="3.0">
              <metadata xmlns:dc="http://purl.org/dc/elements/1.1/">
                <dc:title>{fileName}</dc:title>
                <dc:language>en</dc:language>
              </metadata>
              <manifest>
            {manifest}  </manifest>
              <spine>
            {spine}  </spine>
            </package>
            """);

        return path;
    }

    // ── EPUB-01 ──

    [Fact]
    public async Task EpubReaderViewModel_LoadFonts_MarshalsToSyncContextAndRestoresSavedFont()
    {
        var db = new AppDatabase(Path.Combine(_tempDir, "epub01.db"));
        var libRepo = new LibraryRepository(db);
        var settingsRepo = new SettingsRepository(db);
        var settings = new AppSettings();
        var loc = new LocalizationService();
        var customFamily = new FontFamily("CustomBookFont");
        var ebookSettings = new EbookReaderSettings
        {
            FontKey = "local:CustomBookFont"
        };

        var book = CreatePrebuiltBook(Path.Combine(_tempDir, "epub01.epub"), "Hello world");
        var syncCtx = new RecordingSyncContext();
        var mutationContexts = new List<SynchronizationContext?>();
        var prevCtx = SynchronizationContext.Current;
        EpubReaderViewModel? vm = null;
        try
        {
            SynchronizationContext.SetSynchronizationContext(syncCtx);
            vm = new EpubReaderViewModel(
                book, libRepo, settingsRepo, settings, loc,
                initialChapterIndex: 0,
                onSessionChanged: () => { },
                ebookSettings: ebookSettings,
                isNotInLibrary: true,
                fontLoader: () =>
                [
                    .. EpubFontService.GetPresetFonts(),
                    new EpubFontChoice("local:CustomBookFont", "[Portable] CustomBookFont", customFamily, "local")
                ]);

            vm.AvailableFonts.CollectionChanged += (_, e) =>
            {
                if (e.Action == NotifyCollectionChangedAction.Add)
                    lock (mutationContexts)
                        mutationContexts.Add(SynchronizationContext.Current);
            };

            await vm.WaitForFontsLoadedAsync();
            await vm.WaitForChapterLoadedAsync();

            Assert.NotEmpty(mutationContexts);
            Assert.All(mutationContexts, ctx => Assert.Same(syncCtx, ctx));
            Assert.Equal("local:CustomBookFont", vm.AvailableFonts[vm.FontChoiceIndex].Key);
            Assert.Equal(customFamily, vm.ReaderFontFamily);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(prevCtx);
            vm?.Dispose();
        }
    }

    // ── EPUB-02 ──

    [Fact]
    public void EpubBook_DetectComicLike_CollectsAllImagesBeyond12Chapters()
    {
        string path = CreateComicOrProseEpub("comic20.epub", chapterCount: 20, comicLike: true);
        using var book = EpubBook.Open(path);

        Assert.True(book.IsComicLike);
        Assert.Equal(20, book.ComicImageEntries.Count);
    }

    [Fact]
    public void EpubBook_DetectComicLike_ProseBookStillReturnsFalse()
    {
        string path = CreateComicOrProseEpub("prose15.epub", chapterCount: 15, comicLike: false);
        using var book = EpubBook.Open(path);

        Assert.False(book.IsComicLike);
        Assert.Empty(book.ComicImageEntries);
    }

    // ── EPUB-03 ──

    [Fact]
    public async Task EpubReaderViewModel_TtsAutoAdvance_FollowingUser_SpeaksNextChapterBlocksAfterLoad()
    {
        var db = new AppDatabase(Path.Combine(_tempDir, "epub03a.db"));
        var libRepo = new LibraryRepository(db);
        var settingsRepo = new SettingsRepository(db);
        var settings = new AppSettings { TtsAutoAdvanceChapter = true };
        var loc = new LocalizationService();
        var tts = new RecordingTtsService();
        var book = CreatePrebuiltBook(
            Path.Combine(_tempDir, "epub03a.epub"),
            "Chapter One Text",
            "Chapter Two Text");

        using var vm = new EpubReaderViewModel(
            book, libRepo, settingsRepo, settings, loc,
            initialChapterIndex: 0,
            onSessionChanged: () => { },
            ttsService: tts,
            isNotInLibrary: true,
            fontLoader: EpubFontService.GetPresetFonts);

        await vm.WaitForChapterLoadedAsync();
        await vm.WaitForFontsLoadedAsync();

        vm.TtsNextParagraphCommand.Execute(null);
        await Task.Yield();
        vm.TriggerAdvanceTtsForTest();
        await vm.WaitForChapterLoadedAsync();

        Assert.Equal(1, vm.CurrentChapterIndex);
        lock (tts.SpokenTexts)
        {
            Assert.Contains("Chapter Two Text", tts.SpokenTexts);
            Assert.Equal("Chapter Two Text", tts.SpokenTexts.Last());
        }
    }

    [Fact]
    public async Task EpubReaderViewModel_TtsAutoAdvance_NotFollowingUser_CallsPageHeightMeasurerOnCapturedContext()
    {
        var db = new AppDatabase(Path.Combine(_tempDir, "epub03b.db"));
        var libRepo = new LibraryRepository(db);
        var settingsRepo = new SettingsRepository(db);
        var settings = new AppSettings { TtsAutoAdvanceChapter = true };
        var ebookSettings = new EbookReaderSettings { ReadingMode = EpubReadingMode.Paginated };
        var loc = new LocalizationService();
        var tts = new RecordingTtsService();
        var book = CreatePrebuiltBook(
            Path.Combine(_tempDir, "epub03b.epub"),
            "Chapter One Text",
            "Chapter Two Text",
            "Chapter Three Text");

        var syncCtx = new RecordingSyncContext();
        var measurerContexts = new List<SynchronizationContext?>();
        var prevCtx = SynchronizationContext.Current;
        EpubReaderViewModel? vm = null;
        try
        {
            SynchronizationContext.SetSynchronizationContext(syncCtx);
            vm = new EpubReaderViewModel(
                book, libRepo, settingsRepo, settings, loc,
                initialChapterIndex: 0,
                onSessionChanged: () => { },
                ttsService: tts,
                ebookSettings: ebookSettings,
                isNotInLibrary: true,
                fontLoader: EpubFontService.GetPresetFonts);

            await vm.WaitForChapterLoadedAsync();
            await vm.WaitForFontsLoadedAsync();

            vm.PageHeightMeasurer = blocks =>
            {
                lock (measurerContexts)
                    measurerContexts.Add(SynchronizationContext.Current);
                return blocks.Count * 40.0;
            };

            // Empezar TTS en capítulo 0
            vm.TtsNextParagraphCommand.Execute(null);
            // Usuario salta al capítulo 2 (deja de seguir al TTS)
            vm.GoToChapter(2);
            await vm.WaitForChapterLoadedAsync();

            // Limpiar llamadas previas del measurer para comprobar solo LoadAndSpeakNextChapterAsync
            lock (measurerContexts)
                measurerContexts.Clear();

            vm.TriggerAdvanceTtsForTest();
            await vm.WaitForTtsNextChapterLoadAsync();

            Assert.NotEmpty(measurerContexts);
            Assert.All(measurerContexts, ctx => Assert.Same(syncCtx, ctx));
            lock (tts.SpokenTexts)
                Assert.Contains("Chapter Two Text", tts.SpokenTexts);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(prevCtx);
            vm?.Dispose();
        }
    }

    // ── EPUB-04 ──

    [Fact]
    public void EpubReaderView_ScrollVirtualization_ReplacesPlaceholderInPlaceAndComputesWindowAndOffset()
    {
        // 1. ReplacePlaceholderInPlace nunca duplica ni deja placeholders atrás
        var children = new List<string> { "ph0", "ph1", "ph2" };
        EpubReaderView.ReplacePlaceholderInPlace(children, "ph1", fallbackIndex: 1, rendered: "rendered1");
        Assert.Equal(["ph0", "rendered1", "ph2"], children);

        // 2. ComputeScrollChunksToRender solo incluye ventana + buffer + forced + TTS
        double[] heights = [500, 500, 500, 500, 500, 500];
        var toRender = EpubReaderView.ComputeScrollChunksToRender(
            heights,
            offset: 1000,
            viewport: 400,
            forcedIndexes: [5],
            ttsChunkIndex: 0);
        // Rango con buffer=400: [600, 1800] -> chunks 1 (500-1000), 2 (1000-1500), 3 (1500-2000) + forced 5 + tts 0
        Assert.Equal([0, 1, 2, 3, 5], toRender.OrderBy(i => i).ToArray());

        // 3. ComputeScrollOffsetCorrection suma delta de chunks por encima del viewport usando prevEst
        var corrInput = new (double EstimatedHeight, double? ActualHeight)[]
        {
            (500, 620), // top=0, bottom(prevEst)=500 <= 1001 -> delta +120
            (500, 480), // top=500, bottom(prevEst)=1000 <= 1001 -> delta -20
            (500, 900), // top=1000, bottom(prevEst)=1500 > 1001 -> ignorado
        };
        double correction = EpubReaderView.ComputeScrollOffsetCorrection(corrInput, offset: 1000);
        Assert.Equal(100.0, correction, precision: 3);

        // 4. EstimateBlocksHeight es aritmético y positivo
        var blocks = new[]
        {
            new EpubContentBlock(EpubBlockKind.Heading1, [new EpubInlineSpan("Título")]),
            new EpubContentBlock(EpubBlockKind.Paragraph, [new EpubInlineSpan(new string('a', 300))]),
            new EpubContentBlock(EpubBlockKind.Image, [])
        };
        double estimated = EpubHtmlParser.EstimateBlocksHeight(blocks, usableWidth: 700, fontSize: 16, lineHeight: 1.5, usableHeight: 800);
        Assert.True(estimated > 200);
    }
}
