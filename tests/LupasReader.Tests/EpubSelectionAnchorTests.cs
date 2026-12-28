using LupasReader.Data;
using LupasReader.Services;
using LupasReader.Services.Epub;
using LupasReader.ViewModels;
using Xunit;

namespace LupasReader.Tests;

/// <summary>
/// UI-02: la resolución de la selección de ePub solo acepta coincidencia única
/// de bloque; las anotaciones sin bloque anclable no se persisten.
/// </summary>
public sealed class EpubSelectionAnchorTests : IDisposable
{
    private readonly string _tempDir;

    public EpubSelectionAnchorTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"LupasReader_EpubAnchor_{Guid.NewGuid():N}");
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

    private (EpubReaderViewModel Vm, EbookAnnotationRepository Repo) CreateVm(string dbName, string md)
    {
        string mdPath = Path.Combine(_tempDir, "book.md");
        File.WriteAllText(mdPath, md);
        var db = new AppDatabase(Path.Combine(_tempDir, dbName));
        var repo = new EbookAnnotationRepository(db);
        var settingsRepo = new SettingsRepository(db);
        var libRepo = new LibraryRepository(db);
        var settings = settingsRepo.Load();
        var loc = new LocalizationService();

        var book = EpubBook.OpenDocument(mdPath);
        var vm = new EpubReaderViewModel(book, libRepo, settingsRepo, settings, loc, 0, () => { },
            annotationRepo: repo, logService: null);
        return (vm, repo);
    }

    [Fact]
    public async Task ResolveUniqueBlockIndex_AcceptsOnlyUniqueMatches()
    {
        var (vm, _) = CreateVm("unique.db", """
            # Cap

            Texto repetido alpha.

            Otro párrafo con alpha también.

            Palabra única zulu.
            """);

        // La carga de bloques del capítulo es asíncrona: esperar a que haya bloques.
        var deadline = DateTime.UtcNow.AddSeconds(3);
        while (vm.VisibleBlocks.Count == 0 && DateTime.UtcNow < deadline)
            await Task.Delay(50);
        Assert.NotEmpty(vm.VisibleBlocks);

        Assert.Equal(-1, vm.ResolveUniqueBlockIndexByText("alpha"));       // ambigua
        Assert.Equal(-1, vm.ResolveUniqueBlockIndexByText("zzz"));         // ausente
        Assert.Equal(-1, vm.ResolveUniqueBlockIndexByText(""));            // vacía
        Assert.True(vm.ResolveUniqueBlockIndexByText("zulu") >= 0);        // única
        Assert.True(vm.ResolveUniqueBlockIndexByText("repetido") >= 0);    // única
    }

    [Fact]
    public async Task AddHighlight_WithoutAnchoredBlock_DoesNotPersist()
    {
        var (vm, repo) = CreateVm("phantom.db", """
            # Cap

            Texto normal para anclar.
            """);

        // Sin bloque anclable: no se persiste el fantasma.
        Assert.Null(vm.AddHighlight(-1, 0, 5, "#FFE066", "Texto"));
        Assert.Empty(repo.GetHighlights(vm.BookPath));
        Assert.Empty(vm.Highlights);

        // Control: con índice válido sí persiste.
        var deadline = DateTime.UtcNow.AddSeconds(3);
        while (vm.VisibleBlocks.Count == 0 && DateTime.UtcNow < deadline)
            await Task.Delay(50);
        int block = vm.ResolveUniqueBlockIndexByText("Texto normal");
        Assert.True(block >= 0);
        var entry = vm.AddHighlight(block, 0, 5, "#FFE066", "Texto normal");
        Assert.NotNull(entry);
        Assert.Single(repo.GetHighlights(vm.BookPath));
        Assert.Single(vm.Highlights);
    }
}