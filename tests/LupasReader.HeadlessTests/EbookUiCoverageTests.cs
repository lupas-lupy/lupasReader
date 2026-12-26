using System.IO.Compression;
using System.Reflection;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Threading;
using LupasReader.Controls;
using LupasReader.Data;
using LupasReader.Models;
using LupasReader.Services;
using LupasReader.Services.Epub;
using LupasReader.ViewModels;
using LupasReader.Views;
using Xunit;

namespace LupasReader.Tests;

public sealed class EbookUiCoverageTests : IDisposable
{
    private readonly string _tempDir;

    public EbookUiCoverageTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"LupasReader_EbookUiCov_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            Dispatcher.UIThread.RunJobs();
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch
        {
            // Ignore transient locks on Windows.
        }
    }

    private sealed class FakeTtsService : ITtsService
    {
        public bool IsSupported => true;
        public List<string> SpokenTexts { get; } = [];
        public int PauseCount { get; private set; }
        public int ResumeCount { get; private set; }
        public int StopCount { get; private set; }

        public event EventHandler? SpeakCompleted;

        public IReadOnlyList<TtsVoiceChoice> GetVoices() => [new("fake-es", "Fake Español", "es-ES", "Español")];
        public IReadOnlyList<TtsAudioOutputChoice> GetAudioOutputs() => [new("default", "Default")];
        public void Speak(string text, string? voiceName, int rate, int volume, int pitchPercent, string? audioOutputId = null)
            => SpokenTexts.Add(text);
        public void Pause() => PauseCount++;
        public void Resume() => ResumeCount++;
        public void Stop() => StopCount++;
        public void Dispose() { }

        public void RaiseSpeakCompleted() => SpeakCompleted?.Invoke(this, EventArgs.Empty);
    }

    private string CreateSampleEpub(string name)
    {
        string path = Path.Combine(_tempDir, name);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        WriteEntry(zip, "mimetype", "application/epub+zip");
        WriteEntry(zip, "META-INF/container.xml", """
            <?xml version="1.0"?>
            <container version="1.0" xmlns="urn:oasis:names:tc:opendocument:xmlns:container">
              <rootfiles><rootfile full-path="OEBPS/content.opf" media-type="application/oebps-package+xml"/></rootfiles>
            </container>
            """);
        WriteEntry(zip, "OEBPS/content.opf", """
            <?xml version="1.0" encoding="utf-8"?>
            <package xmlns="http://www.idpf.org/2007/opf" version="3.0">
              <metadata xmlns:dc="http://purl.org/dc/elements/1.1/">
                <dc:title>Libro Test</dc:title>
                <dc:language>es</dc:language>
              </metadata>
              <manifest>
                <item id="c1" href="c1.xhtml" media-type="application/xhtml+xml"/>
                <item id="c2" href="c2.xhtml" media-type="application/xhtml+xml"/>
              </manifest>
              <spine><itemref idref="c1"/><itemref idref="c2"/></spine>
            </package>
            """);
        WriteEntry(zip, "OEBPS/c1.xhtml", """
            <html xmlns="http://www.w3.org/1999/xhtml"><body>
              <h1>Capítulo 1</h1>
              <p>Primer párrafo de prueba con contenido suficiente.</p>
              <p>Segundo párrafo del primer capítulo.</p>
            </body></html>
            """);
        WriteEntry(zip, "OEBPS/c2.xhtml", """
            <html xmlns="http://www.w3.org/1999/xhtml"><body>
              <h1>Capítulo 2</h1>
              <p>Texto del segundo capítulo.</p>
            </body></html>
            """);
        return path;
    }

    private static void WriteEntry(ZipArchive zip, string path, string text)
    {
        var e = zip.CreateEntry(path);
        using var sw = new StreamWriter(e.Open(), new UTF8Encoding(false));
        sw.Write(text);
    }

    // ═══════════════════════════════════════════════════════════════
    // 1. JustifiedParagraphControl composition, hit-testing, hyphenation, TTS
    // ═══════════════════════════════════════════════════════════════

    [AvaloniaFact]
    public void JustifiedParagraphControl_CompositionSelectionHyphenationAndTtsBoundsWork()
    {
        var hyphenator = EpubHyphenator.GetForLanguage("es");
        var ctrl = new JustifiedParagraphControl(
            [
                new EpubInlineSpan("Extraordinariamente "),
                new EpubInlineSpan("enlace", LinkHref: "https://example.org")
            ],
            new FontFamily("Inter"),
            16,
            24,
            FontWeight.Normal,
            Brushes.Black,
            targetWidth: 160,
            margin: new Thickness(0),
            hyphenator: hyphenator);

        ctrl.Measure(new Size(160, 400));
        ctrl.Arrange(new Rect(0, 0, 160, ctrl.DesiredSize.Height));
        Assert.True(ctrl.DesiredSize.Height > 24); // Wrapped across multiple lines

        // Selection preserves clean text without soft hyphens
        ctrl.SetSelection(0, 19);
        Assert.Equal("Extraordinariamente", ctrl.SelectedText);
        Assert.NotNull(ctrl.GetSelectionBounds());

        ctrl.ClearSelection();
        Assert.False(ctrl.HasSelection);
        Assert.Null(ctrl.GetSelectionBounds());

        // TTS line tracker
        ctrl.SetTtsProgress(0, 5, showWord: true, dimRead: false);
        Assert.NotNull(ctrl.GetTtsLineBounds());
        ctrl.ClearTtsProgress();
        Assert.Null(ctrl.GetTtsLineBounds());
    }

    // ═══════════════════════════════════════════════════════════════
    // 2. EpubReaderViewModel TTS orchestration
    // ═══════════════════════════════════════════════════════════════

    [AvaloniaFact]
    public void EpubReaderViewModel_TtsOrchestration_PlayPauseAdvanceChapterAndStop()
    {
        string epubPath = CreateSampleEpub("tts_orch.epub");
        var db = new AppDatabase(Path.Combine(_tempDir, "tts_orch.db"));
        var libRepo = new LibraryRepository(db);
        var settingsRepo = new SettingsRepository(db);
        var settings = settingsRepo.Load();
        var loc = new LocalizationService();
        loc.SetLanguage("es");
        var fakeTts = new FakeTtsService();

        using var book = EpubBook.Open(epubPath);
        using var vm = new EpubReaderViewModel(
            book, libRepo, settingsRepo, settings, loc,
            initialChapterIndex: 0, onSessionChanged: () => { },
            ttsService: fakeTts);

        vm.TtsParagraphPauseMs = 0;
        vm.TtsAutoAdvanceChapter = true;

        // Chapter blocks now load asynchronously; wait until the first chapter is applied.
        for (int i = 0; i < 200 && vm.VisibleBlocks.Count == 0; i++)
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(5);
        }
        Assert.NotEmpty(vm.VisibleBlocks);

        // Play starts speaking first non-empty block
        vm.TtsPlayPauseCommand.Execute(null);
        Assert.True(vm.IsTtsPlaying);
        Assert.False(vm.IsTtsPaused);
        Assert.Single(fakeTts.SpokenTexts);

        // Pause & Resume
        vm.TtsPlayPauseCommand.Execute(null);
        Assert.True(vm.IsTtsPaused);
        Assert.Equal(1, fakeTts.PauseCount);

        vm.TtsPlayPauseCommand.Execute(null);
        Assert.False(vm.IsTtsPaused);
        Assert.Equal(1, fakeTts.ResumeCount);

        // Simulate SpeakCompleted advancing through remaining blocks and into Chapter 2
        int safety = 0;
        while (vm.CurrentChapterIndex == 0 && safety++ < 10)
        {
            fakeTts.RaiseSpeakCompleted();
            Dispatcher.UIThread.RunJobs();
        }
        Assert.Equal(1, vm.CurrentChapterIndex);
        Assert.True(fakeTts.SpokenTexts.Count >= 4);

        // Sleep timer stops playback on tick
        vm.TtsSleepTimerIndex = 1;
        var onSleepTick = typeof(EpubReaderViewModel).GetMethod("OnSleepTimerTick", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(onSleepTick);
        onSleepTick!.Invoke(vm, [null, EventArgs.Empty]);

        Assert.False(vm.IsTtsPlaying);
        Assert.True(fakeTts.StopCount >= 1);
    }

    // ═══════════════════════════════════════════════════════════════
    // 3. EpubReaderView panels & selection toolbar
    // ═══════════════════════════════════════════════════════════════

    [AvaloniaFact]
    public void EpubReaderView_RendersBlocksAndTogglesSidePanelsAndSelectionToolbar()
    {
        string epubPath = CreateSampleEpub("view_panels.epub");
        var db = new AppDatabase(Path.Combine(_tempDir, "view_panels.db"));
        var libRepo = new LibraryRepository(db);
        var settingsRepo = new SettingsRepository(db);
        var annRepo = new EbookAnnotationRepository(db);
        var settings = settingsRepo.Load();
        var loc = new LocalizationService();
        loc.SetLanguage("es");

        using var book = EpubBook.Open(epubPath);
        using var vm = new EpubReaderViewModel(
            book, libRepo, settingsRepo, settings, loc,
            initialChapterIndex: 0, onSessionChanged: () => { },
            annotationRepo: annRepo,
            ttsService: new NullTtsService(),
            dictionaryService: new DictionaryService());

        var view = new EpubReaderView { DataContext = vm };
        var win = new Window { Width = 1000, Height = 700, Content = view };
        win.Show();
        Dispatcher.UIThread.RunJobs();

        var selectionToolbar = view.FindControl<Border>("SelectionToolbar");
        Assert.NotNull(selectionToolbar);
        Assert.False(selectionToolbar!.IsVisible);

        // Toggle side panel tabs (TOC <-> Annotations)
        vm.OpenAnnotationsPanel();
        Assert.True(vm.IsTocVisible);
        Assert.True(vm.IsSideAnnotationsTab);

        // Dictionary panel toggle
        vm.LookupWord("lectura");
        Assert.True(vm.IsDictionaryOpen);
        vm.CloseDictionaryCommand.Execute(null);
        Assert.False(vm.IsDictionaryOpen);

        win.Close();
    }
}
