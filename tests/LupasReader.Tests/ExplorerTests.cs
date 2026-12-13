using LupasReader.Data;
using LupasReader.Services;
using LupasReader.Services.Sources;
using Xunit;

namespace LupasReader.Tests;

public sealed class ExplorerTests : IDisposable
{
    private readonly string _tempDir;
    private readonly AppDatabase _db;
    private readonly ExplorerRepository _repo;

    public ExplorerTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "lupas_exp_tests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _db = new AppDatabase(Path.Combine(_tempDir, "test.db"));
        _repo = new ExplorerRepository(_db);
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

    [Theory]
    [InlineData("comic.cbz", 0, true)]
    [InlineData("comic.cbr", 0, true)]
    [InlineData("comic.cb7", 0, true)]
    [InlineData("comic.cbt", 0, true)]
    [InlineData("archive.zip", 0, false)]
    [InlineData("book.pdf", 0, false)]
    [InlineData("archive.zip", 1, true)]
    [InlineData("archive.rar", 1, true)]
    [InlineData("archive.7z", 1, true)]
    [InlineData("archive.tar", 1, true)]
    [InlineData("novel.fb2.zip", 1, false)]
    [InlineData("book.pdf", 2, true)]
    [InlineData("novel.epub", 2, true)]
    [InlineData("novel.fb2", 2, true)]
    [InlineData("novel.fb2.zip", 2, true)]
    [InlineData("notes.md", 2, false)]
    [InlineData("notes.txt", 2, false)]
    [InlineData("archive.zip", 3, true)]
    [InlineData("novel.fb2.zip", 3, true)]
    [InlineData("notes.md", 3, false)]
    [InlineData("comic.cbz", 4, false)]
    [InlineData("book.pdf", 4, true)]
    [InlineData("novel.epub", 4, true)]
    [InlineData("novel.fb2.zip", 4, true)]
    [InlineData("notes.txt", 4, false)]
    public void FilterMatch_RespectsAllFiveModes_AndExcludesMdAndTxt(string fileName, int filterIndex, bool expected)
    {
        Assert.Equal(expected, ExplorerCoverService.IsFilterMatch(fileName, filterIndex));
    }

    [Fact]
    public void ExplorerCoverCache_UpsertGetInvalidateAndFolderDelete_Works()
    {
        string folder = Path.Combine(_tempDir, "Comics");
        string sub = Path.Combine(folder, "Sub");
        string other = Path.Combine(_tempDir, "Other");
        string file1 = Path.Combine(folder, "a.cbz");
        string file2 = Path.Combine(sub, "b.cbz");
        string file3 = Path.Combine(other, "c.cbz");

        byte[] data1 = [1, 2, 3, 4];
        byte[] data2 = [5, 6, 7];
        byte[] data3 = [8, 9];

        _repo.UpsertCover(file1, folder, 100, 1000, data1);
        _repo.UpsertCover(file2, sub, 200, 2000, data2);
        _repo.UpsertCover(file3, other, 300, 3000, data3);

        Assert.Equal(data1, _repo.GetCover(file1, 100, 1000));
        Assert.Null(_repo.GetCover(file1, 101, 1000));
        Assert.Null(_repo.GetCover(file1, 100, 1001));

        int deleted = _repo.DeleteCoversInFolder(folder);
        Assert.Equal(2, deleted);
        Assert.Null(_repo.GetCover(file1, 100, 1000));
        Assert.Null(_repo.GetCover(file2, 200, 2000));
        Assert.Equal(data3, _repo.GetCover(file3, 300, 3000));

        Assert.Equal(1, _repo.ClearAllCovers());
        Assert.Null(_repo.GetCover(file3, 300, 3000));
    }

    [Fact]
    public void ExplorerBookmarks_Crud_Works()
    {
        string folder = Path.Combine(_tempDir, "Favs");
        var bm = _repo.UpsertBookmark(folder, "Mis favoritos");
        Assert.True(_repo.IsBookmarked(folder));
        Assert.Equal("Mis favoritos", bm.Comment);

        _repo.UpdateBookmarkComment(bm.Id, "Actualizado");
        var all = _repo.GetAllBookmarks();
        Assert.Single(all);
        Assert.Equal("Actualizado", all[0].Comment);

        _repo.DeleteBookmark(bm.Id);
        Assert.False(_repo.IsBookmarked(folder));
        Assert.Empty(_repo.GetAllBookmarks());
    }

    [Fact]
    public void NaturalSort_PlacesUnderscoreBeforeDigitsAndLetters()
    {
        string[] input = ["Manga", "01_Intro", "Anime", "_Favoritos", "_Archivo"];
        var sorted = input.OrderBy(x => x, NaturalSortComparer.Instance).ToArray();
        Assert.Equal(["_Archivo", "_Favoritos", "01_Intro", "Anime", "Manga"], sorted);
    }

    [Fact]
    public void ComicSourceFactory_DetectsZipRenamedAsCbr_AndOpensIt()
    {
        string fakeCbr = Path.Combine(_tempDir, "renamed_zip.cbr");
        using (var zip = System.IO.Compression.ZipFile.Open(fakeCbr, System.IO.Compression.ZipArchiveMode.Create))
        {
            var entry = zip.CreateEntry("001.png");
            using var s = entry.Open();
            // Mínimo PNG válido (1x1)
            byte[] png1x1 = Convert.FromBase64String(
                "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=");
            s.Write(png1x1, 0, png1x1.Length);
        }

        Assert.Equal("zip", ComicSourceFactory.DetectArchiveFormat(fakeCbr));
        using var src = ComicSourceFactory.Open(fakeCbr);
        Assert.IsType<ZipComicSource>(src);
        Assert.Single(src.Pages);
    }

    [Fact]
    public void SettingsRepository_PersistsExplorerShowFileSizeAndLayout()
    {
        var settingsRepo = new SettingsRepository(_db);
        var loaded = settingsRepo.Load();
        Assert.True(loaded.ExplorerShowFileSize);

        settingsRepo.Set(nameof(LupasReader.Models.AppSettings.ExplorerShowFileSize), false);
        settingsRepo.Set(nameof(LupasReader.Models.AppSettings.ExplorerCardScaleIndex), 3);
        settingsRepo.Set(nameof(LupasReader.Models.AppSettings.ExplorerSidebarWidth), 420.0);

        var reloaded = settingsRepo.Load();
        Assert.False(reloaded.ExplorerShowFileSize);
        Assert.Equal(3, reloaded.ExplorerCardScaleIndex);
        Assert.Equal(420.0, reloaded.ExplorerSidebarWidth);
    }
}
