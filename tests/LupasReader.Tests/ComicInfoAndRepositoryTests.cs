using System.Text;
using LupasReader.Data;
using LupasReader.Models;
using LupasReader.Services;
using Xunit;

namespace LupasReader.Tests;

public sealed class ComicInfoAndRepositoryTests : IDisposable
{
    private readonly string _tempDir;

    public ComicInfoAndRepositoryTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"LupasReader_ComicInfoRepoTests_{Guid.NewGuid():N}");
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

    private sealed class NonSeekableRepeatingStream(long totalBytes, byte fillByte) : Stream
    {
        public long BytesRead { get; private set; }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush() { }

        public override int Read(byte[] buffer, int offset, int count)
        {
            long remaining = totalBytes - BytesRead;
            if (remaining <= 0) return 0;
            int toRead = (int)Math.Min(count, remaining);
            Array.Fill(buffer, fillByte, offset, toRead);
            BytesRead += toRead;
            return toRead;
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Fact]
    public void ComicInfoParser_ParsesValidXml_FromBytesAndStream()
    {
        const string xml = """
            <ComicInfo>
              <Title>Issue One</Title>
              <Series>Galactic Tales</Series>
              <Number>1</Number>
              <Writer>Ada Lovelace</Writer>
              <Year>2025</Year>
              <Summary>First adventure.</Summary>
            </ComicInfo>
            """;
        var bytes = Encoding.UTF8.GetBytes(xml);

        var fromBytes = ComicInfoParser.Parse(bytes);
        Assert.NotNull(fromBytes);
        Assert.Equal("Issue One", fromBytes.Title);
        Assert.Equal("Galactic Tales", fromBytes.Series);
        Assert.Equal("1", fromBytes.Number);
        Assert.Equal("Ada Lovelace", fromBytes.Writer);
        Assert.Equal(2025, fromBytes.Year);
        Assert.Equal("First adventure.", fromBytes.Summary);

        using var ms = new MemoryStream(bytes);
        var fromStream = ComicInfoParser.Parse(ms);
        Assert.NotNull(fromStream);
        Assert.Equal(fromBytes.Title, fromStream.Title);
        Assert.Equal(fromBytes.Series, fromStream.Series);
        Assert.Equal(fromBytes.Year, fromStream.Year);
    }

    [Fact]
    public void ComicInfoParser_RejectsOversizedByteArrayAndNonSeekableStream()
    {
        var oversized = new byte[ComicInfoParser.MaxXmlBytes + 1];
        Array.Fill(oversized, (byte)'a');
        Assert.Null(ComicInfoParser.Parse(oversized));

        using var stream = new NonSeekableRepeatingStream(ComicInfoParser.MaxXmlBytes * 4L, (byte)'x');
        Assert.Null(ComicInfoParser.Parse(stream));
        Assert.True(stream.BytesRead <= ComicInfoParser.MaxXmlBytes + 16384);
    }

    [Fact]
    public void ComicInfoParser_RejectsDtdXml()
    {
        const string xmlWithDtd = """
            <?xml version="1.0"?>
            <!DOCTYPE ComicInfo [ <!ENTITY xxe "boom"> ]>
            <ComicInfo><Title>&xxe;</Title></ComicInfo>
            """;
        Assert.Null(ComicInfoParser.Parse(Encoding.UTF8.GetBytes(xmlWithDtd)));
    }

    [Fact]
    public void LibraryRepository_GetAllAndGetByPath_ReturnConsistentMappedFields()
    {
        var db = new AppDatabase(Path.Combine(_tempDir, "repo_consistency.db"));
        var repo = new LibraryRepository(db);
        var col = repo.CreateCollection("Coleccion");

        var filePath = Path.Combine(_tempDir, "volume_1.cbz");
        File.WriteAllText(filePath, "comic");
        var meta = new ComicMetadata { Title = "Volumen 1", Series = "Serie", Writer = "Autor", Year = 2024 };
        var imgSettings = new ComicImageSettings { Brightness = 12, Contrast = 15 };
        byte[] coverBytes = [0xFF, 0xD8, 0xFF, 0xE0, 0x01, 0x02];

        repo.TouchOpened(filePath, 42, imgSettings, meta);
        repo.UpdateCover(filePath, coverBytes);
        repo.SetFavorite(filePath, true);
        repo.SetReadingStates([filePath], LibraryReadingState.Reading);
        repo.SetItemCollection(filePath, col.Id);
        repo.SetItemTags(filePath, ["manga", "accion"]);

        var fromAll = Assert.Single(repo.GetAll());
        var fromByPath = repo.GetByPath(filePath);
        Assert.NotNull(fromByPath);

        Assert.Equal(fromAll.FilePath, fromByPath.FilePath);
        Assert.Equal(fromAll.Title, fromByPath.Title);
        Assert.Equal(fromAll.CurrentPage, fromByPath.CurrentPage);
        Assert.Equal(fromAll.TotalPages, fromByPath.TotalPages);
        Assert.Equal(fromAll.IsFavorite, fromByPath.IsFavorite);
        Assert.Equal(fromAll.ReadingState, fromByPath.ReadingState);
        Assert.Equal(fromAll.CollectionId, fromByPath.CollectionId);
        Assert.Equal(fromAll.LastOpenedUtc, fromByPath.LastOpenedUtc);
        Assert.Equal(fromAll.Tags, fromByPath.Tags);
        Assert.Equal(fromAll.Metadata?.Title, fromByPath.Metadata?.Title);
        Assert.Equal(fromAll.ImageSettings?.Brightness, fromByPath.ImageSettings?.Brightness);
        Assert.Equal(fromAll.ImageSettings?.Contrast, fromByPath.ImageSettings?.Contrast);

        Assert.Null(fromAll.CoverBytes);
        Assert.Equal(coverBytes, fromByPath.CoverBytes);
    }
}
