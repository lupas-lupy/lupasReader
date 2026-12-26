using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using LupasReader.Data;
using LupasReader.Models;
using LupasReader.Services;
using LupasReader.Services.Epub;
using LupasReader.ViewModels;
using Microsoft.Data.Sqlite;
using Xunit;

namespace LupasReader.Tests;

public sealed class BookMediumFixesTests : IDisposable
{
    private readonly string _tempDir;

    public BookMediumFixesTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"LupasReader_BookMed_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch { }
    }

    private string CreateMinimalEpub(string fileName)
    {
        string path = Path.Combine(_tempDir, fileName);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);

        void WriteEntry(string name, string content)
        {
            var e = zip.CreateEntry(name);
            using var w = new StreamWriter(e.Open(), Encoding.UTF8);
            w.Write(content);
        }

        WriteEntry("mimetype", "application/epub+zip");
        WriteEntry("META-INF/container.xml",
            """<?xml version="1.0"?><container version="1.0" xmlns="urn:oasis:names:tc:opendocument:xmlns:container"><rootfiles><rootfile full-path="OEBPS/content.opf" media-type="application/oebps-package+xml"/></rootfiles></container>""");
        WriteEntry("OEBPS/content.opf",
            """<?xml version="1.0"?><package xmlns="http://www.idpf.org/2007/opf" version="2.0" unique-identifier="uid"><metadata xmlns:dc="http://purl.org/dc/elements/1.1/"><dc:title>BookMed</dc:title><dc:identifier id="uid">uid-1</dc:identifier><dc:language>es</dc:language></metadata><manifest><item id="c1" href="ch1.xhtml" media-type="application/xhtml+xml"/><item id="c2" href="ch2.xhtml" media-type="application/xhtml+xml"/></manifest><spine><itemref idref="c1"/><itemref idref="c2"/></spine></package>""");
        WriteEntry("OEBPS/ch1.xhtml",
            """<html xmlns="http://www.w3.org/1999/xhtml"><body><p>First chapter paragraph one.</p><p>Second paragraph.</p></body></html>""");
        WriteEntry("OEBPS/ch2.xhtml",
            """<html xmlns="http://www.w3.org/1999/xhtml"><body><p>Second chapter paragraph one.</p></body></html>""");

        return path;
    }

    private (EpubReaderViewModel Vm, LibraryRepository LibRepo, Func<int> SessionCalls) CreateVm(string dbName, string epubPath)
    {
        var db = new AppDatabase(Path.Combine(_tempDir, dbName));
        var settingsRepo = new SettingsRepository(db);
        var libRepo = new LibraryRepository(db);
        var annRepo = new EbookAnnotationRepository(db);
        var settings = settingsRepo.Load();
        var loc = new LocalizationService();
        loc.SetLanguage("es");
        var log = new LogService(settings, settingsRepo);
        var book = EpubBook.OpenDocument(epubPath);
        var ebookSettings = EbookReaderSettings.FromDefaults(settings);
        libRepo.TouchOpened(epubPath, book.Chapters.Count, ComicImageSettings.FromDefaults(settings), book.Metadata);
        libRepo.SaveEbookSettings(epubPath, ebookSettings);
        int sessionCalls = 0;
        var vm = new EpubReaderViewModel(
            book,
            libRepo,
            settingsRepo,
            settings,
            loc,
            initialChapterIndex: 0,
            onSessionChanged: () => sessionCalls++,
            annotationRepo: annRepo,
            ttsService: new NullTtsService(),
            ebookSettings: ebookSettings,
            logService: log);
        return (vm, libRepo, () => sessionCalls);
    }

    [Fact]
    public void DebouncedBookOptions_FlushOnDispose()
    {
        string epubPath = CreateMinimalEpub("flush.epub");
        var (vm, libRepo, _) = CreateVm("book14.db", epubPath);

        vm.FontSize = 27;
        vm.MarginTop = 44;
        vm.Dispose();

        var saved = libRepo.GetByPath(epubPath)?.EbookSettings;
        Assert.NotNull(saved);
        Assert.Equal(27, saved!.FontSize);
        Assert.Equal(44, saved.MarginTop);
    }

    [Fact]
    public void ExtractRawText_PreservesLeadingSpacesWhileExtractPlainTextTrims()
    {
        var block = new EpubContentBlock(EpubBlockKind.Paragraph, [new EpubInlineSpan("   Hello world  ")]);
        Assert.Equal("Hello world", EpubReaderViewModel.ExtractPlainText(block));
        Assert.Equal("   Hello world  ", EpubReaderViewModel.ExtractRawText(block));
    }

    [Fact]
    public void GetChapterBlockIndex_ReturnsExactIndexInConstantTime()
    {
        string epubPath = CreateMinimalEpub("idx.epub");
        var (vm, _, _) = CreateVm("book17.db", epubPath);
        using (vm)
        {
            // U3: la carga de capítulo es asíncrona; esperar a que se aplique.
            var deadline = DateTime.UtcNow.AddSeconds(3);
            while (DateTime.UtcNow < deadline && vm.VisibleBlocks.Count < 2)
                System.Threading.Thread.Sleep(20);
            Assert.True(vm.VisibleBlocks.Count >= 2);
            for (int i = 0; i < vm.VisibleBlocks.Count; i++)
                Assert.Equal(i, vm.GetChapterBlockIndex(vm.VisibleBlocks[i]));
        }
    }

    [Fact]
    public void Navigation_ClosesFootnotePopupAndSchedulesProgressSave()
    {
        string epubPath = CreateMinimalEpub("nav.epub");
        var (vm, _, getSessionCalls) = CreateVm("book20.db", epubPath);
        using (vm)
        {
            vm.OpenFootnotePopup("Note", "Body", 1, null);
            Assert.True(vm.IsFootnotePopupOpen);

            vm.GoToChapter(1);
            Assert.False(vm.IsFootnotePopupOpen);

            vm.OpenFootnotePopup("Note2", "Body2", 0, null);
            vm.NavigateToInternalTarget(0, null, 0);
            Assert.False(vm.IsFootnotePopupOpen);
            Assert.Equal(0, vm.CurrentChapterIndex);

            vm.JumpBack();
            Assert.Equal(1, vm.CurrentChapterIndex);
            // Debounced progress save runs asynchronously; confirm save calls eventually fire.
            var deadline = DateTime.UtcNow.AddSeconds(2);
            while (DateTime.UtcNow < deadline && getSessionCalls() == 0)
                System.Threading.Thread.Sleep(25);
            Assert.True(getSessionCalls() >= 1);
        }
    }
}
