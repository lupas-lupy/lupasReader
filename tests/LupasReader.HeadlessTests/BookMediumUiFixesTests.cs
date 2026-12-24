using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Text;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LupasReader.Controls;
using LupasReader.Data;
using LupasReader.Models;
using LupasReader.Services;
using LupasReader.Services.Epub;
using LupasReader.ViewModels;
using LupasReader.Views;
using Microsoft.Data.Sqlite;
using Xunit;

namespace LupasReader.Tests;

public sealed class BookMediumUiFixesTests : IDisposable
{
    private readonly string _tempDir;

    public BookMediumUiFixesTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"LupasReader_BookMedUi_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            Dispatcher.UIThread.RunJobs();
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch { }
    }

    private string CreateListEpub(string fileName)
    {
        string path = Path.Combine(_tempDir, fileName);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);

        void WriteEntry(string name, string content)
        {
            var e = zip.CreateEntry(name);
            using var w = new StreamWriter(e.Open(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            w.Write(content);
        }

        WriteEntry("mimetype", "application/epub+zip");
        WriteEntry("META-INF/container.xml",
            """<?xml version="1.0"?><container version="1.0" xmlns="urn:oasis:names:tc:opendocument:xmlns:container"><rootfiles><rootfile full-path="OEBPS/content.opf" media-type="application/oebps-package+xml"/></rootfiles></container>""");
        WriteEntry("OEBPS/content.opf",
            """<?xml version="1.0"?><package xmlns="http://www.idpf.org/2007/opf" version="2.0" unique-identifier="uid"><metadata xmlns:dc="http://purl.org/dc/elements/1.1/"><dc:title>ListBook</dc:title><dc:identifier id="uid">uid-1</dc:identifier><dc:language>es</dc:language></metadata><manifest><item id="c1" href="ch1.xhtml" media-type="application/xhtml+xml"/></manifest><spine><itemref idref="c1"/></spine></package>""");
        WriteEntry("OEBPS/ch1.xhtml",
            """<html xmlns="http://www.w3.org/1999/xhtml"><body><ul><li>Alpha item text for testing TTS offset</li></ul><p>Second paragraph text for context menu check.</p></body></html>""");

        return path;
    }

    private EpubReaderViewModel CreateVm(string dbName, string epubPath)
    {
        var db = new AppDatabase(Path.Combine(_tempDir, dbName));
        var settingsRepo = new SettingsRepository(db);
        var libRepo = new LibraryRepository(db);
        var annRepo = new EbookAnnotationRepository(db);
        var settings = settingsRepo.Load();
        settings.EpubJustify = true;
        var loc = new LocalizationService();
        loc.SetLanguage("es");
        var log = new LogService(settings, settingsRepo);
        var book = EpubBook.OpenDocument(epubPath);
        var ebookSettings = EbookReaderSettings.FromDefaults(settings);
        ebookSettings.Justify = true;
        ebookSettings.ReadingMode = EpubReadingMode.Scroll;
        libRepo.TouchOpened(epubPath, book.Chapters.Count, ComicImageSettings.FromDefaults(settings), book.Metadata);
        libRepo.SaveEbookSettings(epubPath, ebookSettings);
        return new EpubReaderViewModel(
            book, libRepo, settingsRepo, settings, loc,
            initialChapterIndex: 0,
            onSessionChanged: () => { },
            annotationRepo: annRepo,
            ttsService: new NullTtsService(),
            ebookSettings: ebookSettings,
            logService: log);
    }

    [AvaloniaFact]
    public void TryFindSelectionForTts_SubtractsListItemPrefixLength()
    {
        string epubPath = CreateListEpub("tts_prefix.epub");
        using var vm = CreateVm("book16.db", epubPath);
        var view = new EpubReaderView { DataContext = vm };
        var window = new Window { Content = view, Width = 960, Height = 700 };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        view.UpdateLayout();

        var jpc = view.GetVisualDescendants().OfType<JustifiedParagraphControl>()
            .FirstOrDefault(p => p.PrefixLength > 0);
        Assert.NotNull(jpc);

        jpc!.SetSelection(jpc.PrefixLength + 6, jpc.PrefixLength + 10);
        var mi = typeof(EpubReaderView).GetMethod("TryFindSelectionForTts", BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.NotNull(mi);

        object?[] args = [0, 0];
        bool found = (bool)mi!.Invoke(view, args)!;
        Assert.True(found);
        Assert.Equal(6, (int)args[1]!);

        window.Close();
    }

    [AvaloniaFact]
    public void SelectableTextLength_HandlesInlinesWhenTextIsNull()
    {
        var stb = new SelectableTextBlock();
        stb.Inlines!.Add(new Run("Hello "));
        stb.Inlines.Add(new Run("world!"));
        Assert.Null(stb.Text);

        var mi = typeof(EpubReaderView).GetMethod("GetSelectableTextLength", BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(mi);
        int len = (int)mi!.Invoke(null, [stb])!;
        Assert.Equal(12, len);
    }

    [AvaloniaFact]
    public void SharedContextMenu_DoesNotAllocatePerParagraphContextMenus()
    {
        string epubPath = CreateListEpub("shared_ctx.epub");
        using var vm = CreateVm("book18.db", epubPath);
        var view = new EpubReaderView { DataContext = vm };
        var window = new Window { Content = view, Width = 960, Height = 700 };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        view.UpdateLayout();

        var paragraphs = view.GetVisualDescendants().OfType<JustifiedParagraphControl>().ToList();
        Assert.True(paragraphs.Count >= 2);
        Assert.All(paragraphs, p => Assert.Null(p.ContextMenu));

        window.Close();
    }

    [AvaloniaFact]
    public void TryCloseTransientOverlay_RespectsZOrderAndSearchEscapeDoesNotCloseTranslation()
    {
        string epubPath = CreateListEpub("escape_order.epub");
        using var vm = CreateVm("book21.db", epubPath);
        var view = new EpubReaderView { DataContext = vm };
        var window = new Window { Content = view, Width = 960, Height = 700 };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        var translationPanel = view.FindControl<Border>("TranslationPanel")!;
        vm.IsMetadataOpen = true;
        translationPanel.IsVisible = true;
        vm.OpenFootnotePopup("Note", "Body", 0, null);
        vm.IsDictionaryOpen = true;
        vm.IsTtsSettingsOpen = true;
        vm.IsSearchOpen = true;
        vm.IsOptionsOpen = true;

        Assert.True(view.TryCloseTransientOverlay()); Assert.False(vm.IsMetadataOpen);
        Assert.True(view.TryCloseTransientOverlay()); Assert.False(translationPanel.IsVisible);
        Assert.True(view.TryCloseTransientOverlay()); Assert.False(vm.IsFootnotePopupOpen);
        Assert.True(view.TryCloseTransientOverlay()); Assert.False(vm.IsDictionaryOpen);
        Assert.True(view.TryCloseTransientOverlay()); Assert.False(vm.IsTtsSettingsOpen);
        Assert.True(view.TryCloseTransientOverlay()); Assert.False(vm.IsSearchOpen);
        Assert.True(view.TryCloseTransientOverlay()); Assert.False(vm.IsOptionsOpen);
        Assert.False(view.TryCloseTransientOverlay());

        // Escape inside SearchBox closes Search directly without closing TranslationPanel.
        translationPanel.IsVisible = true;
        vm.IsSearchOpen = true;
        var searchBoxKeyDown = typeof(EpubReaderView).GetMethod("SearchBox_KeyDown", BindingFlags.NonPublic | BindingFlags.Instance)!;
        searchBoxKeyDown.Invoke(view, [null, new KeyEventArgs { Key = Key.Escape }]);
        Assert.False(vm.IsSearchOpen);
        Assert.True(translationPanel.IsVisible);

        window.Close();
    }

    [AvaloniaFact]
    public void FootnotePopup_ClickingOutsideClosesPopupAndFocusesReadingSurface()
    {
        string epubPath = CreateListEpub("footnote_outside.epub");
        using var vm = CreateVm("book_fn_outside.db", epubPath);
        var view = new EpubReaderView { DataContext = vm };
        var window = new Window { Content = view, Width = 960, Height = 700 };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        view.UpdateLayout();

        var footnotePopup = view.FindControl<Border>("FootnotePopup")!;
        var readingHost = view.FindControl<Control>("ReadingHost")!;
        var paragraph = view.GetVisualDescendants().OfType<JustifiedParagraphControl>().First();

        vm.OpenFootnotePopup("Nota", "Texto de la nota", 0, null);
        Dispatcher.UIThread.RunJobs();
        view.UpdateLayout();

        var insideText = footnotePopup.GetVisualDescendants().OfType<SelectableTextBlock>().First();
        insideText.Focus();
        Assert.True(vm.IsFootnotePopupOpen);

        var pointer = new Avalonia.Input.Pointer(Avalonia.Input.Pointer.GetNextFreeId(), PointerType.Mouse, isPrimary: true);
        var leftPressProps = new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed);

        // Click inside FootnotePopup: must stay open.
        var insideArgs = new PointerPressedEventArgs(
            insideText,
            pointer,
            footnotePopup,
            new Avalonia.Point(10, 10),
            timestamp: 0,
            leftPressProps,
            KeyModifiers.None)
        {
            RoutedEvent = InputElement.PointerPressedEvent
        };
        insideText.RaiseEvent(insideArgs);
        Dispatcher.UIThread.RunJobs();
        Assert.True(vm.IsFootnotePopupOpen);

        // Click on normal non-link paragraph text outside FootnotePopup: must close and refocus ReadingHost.
        var outsideArgs = new PointerPressedEventArgs(
            paragraph,
            pointer,
            paragraph,
            new Avalonia.Point(10, 10),
            timestamp: 1,
            leftPressProps,
            KeyModifiers.None)
        {
            RoutedEvent = InputElement.PointerPressedEvent
        };
        paragraph.RaiseEvent(outsideArgs);
        Dispatcher.UIThread.RunJobs();

        Assert.False(vm.IsFootnotePopupOpen);
        Assert.True(outsideArgs.Handled);
        Assert.True(readingHost.IsFocused);

        window.Close();
    }
}
