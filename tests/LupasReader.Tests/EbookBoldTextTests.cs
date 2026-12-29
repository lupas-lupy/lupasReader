using Avalonia.Media;
using LupasReader.Data;
using LupasReader.Models;
using LupasReader.Services;
using LupasReader.Services.Epub;
using LupasReader.ViewModels;
using Xunit;

namespace LupasReader.Tests;

public sealed class EbookBoldTextTests : IDisposable
{
    private readonly string _tempDir;

    public EbookBoldTextTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"LupasReader_BoldTextTests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch
        {
            // Ignorar errores de limpieza de SQLite en Windows.
        }
    }

    [Fact]
    public void SettingsRepository_PersistsAndLoads_EpubBoldText()
    {
        var db = new AppDatabase(Path.Combine(_tempDir, "settings_bold.db"));
        var repo = new SettingsRepository(db);

        Assert.False(repo.Load().EpubBoldText);

        repo.Set(nameof(AppSettings.EpubBoldText), true);
        Assert.True(repo.Load().EpubBoldText);

        var updated = repo.Load();
        updated.EpubBoldText = false;
        repo.SaveAll(updated);
        Assert.False(repo.Load().EpubBoldText);
    }

    [Fact]
    public void EbookReaderSettings_FromDefaultsAndClone_PreserveBoldText()
    {
        var appSettings = new AppSettings { EpubBoldText = true };
        var fromDefaults = EbookReaderSettings.FromDefaults(appSettings);
        Assert.True(fromDefaults.BoldText);

        var cloned = fromDefaults.Clone();
        Assert.True(cloned.BoldText);
    }

    [Fact]
    public void EpubReaderViewModel_BoldText_ComputesSemiBoldWeightsPersistsPerBookAndResetsToGlobalDefault()
    {
        var db = new AppDatabase(Path.Combine(_tempDir, "reader_bold.db"));
        var libRepo = new LibraryRepository(db);
        var settingsRepo = new SettingsRepository(db);
        var settings = settingsRepo.Load();
        settings.EpubBoldText = true;
        settingsRepo.SaveAll(settings);

        var loc = new LocalizationService();
        loc.SetLanguage("es");

        var bookPath = Path.Combine(_tempDir, "sample.md");
        File.WriteAllText(bookPath, "# Title\n\nHello world.\n");
        // El flujo real (MainWindowViewModel al abrir un EPUB) hace TouchOpened
        // antes de persistir; DAT-07 eliminó el INSERT fallback de SaveEbookSettings.
        libRepo.TouchOpened(bookPath, 1, new ComicImageSettings());
        var book = EpubBook.CreatePrebuilt(
            filePath: bookPath,
            title: "Sample",
            metadata: new ComicMetadata(),
            coverBytes: null,
            chapters: [new EpubChapterInfo(0, "c1", "c1.xhtml", "Chapter 1")],
            toc: [],
            chapterBlocks: [[new EpubContentBlock(EpubBlockKind.Paragraph, [new EpubInlineSpan("Hello world.")])]]
        );

        var vm = new EpubReaderViewModel(book, libRepo, settingsRepo, settings, loc, 0, () => { });

        Assert.True(vm.BoldText);
        Assert.Equal(FontWeight.SemiBold, vm.BaseTextWeight);
        Assert.Equal(FontWeight.Bold, vm.Heading3Weight);
        Assert.Equal(FontWeight.Bold, vm.TableHeaderWeight);

        vm.BoldText = false;
        Assert.Equal(FontWeight.Normal, vm.BaseTextWeight);
        Assert.Equal(FontWeight.SemiBold, vm.Heading3Weight);
        Assert.Equal(FontWeight.SemiBold, vm.TableHeaderWeight);

        var saved = libRepo.GetByPath(bookPath);
        Assert.NotNull(saved?.EbookSettings);
        Assert.False(saved.EbookSettings.BoldText);

        vm.ResetAllOptionsCommand.Execute(null);
        Assert.True(vm.BoldText);
        Assert.Equal(FontWeight.SemiBold, vm.BaseTextWeight);
        Assert.Equal(FontWeight.Bold, vm.Heading3Weight);
        Assert.Equal(FontWeight.Bold, vm.TableHeaderWeight);
        Assert.True(libRepo.GetByPath(bookPath)!.EbookSettings!.BoldText);
    }
}
