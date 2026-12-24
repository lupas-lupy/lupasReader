using SharpCompress.Archives.SevenZip;

namespace LupasReader.Services.Sources;

public sealed class SevenZipComicSource : SharpCompressComicSource
{
    public SevenZipComicSource(string filePath)
        : base(filePath, SevenZipArchive.OpenArchive(filePath))
    {
    }

    protected override SequentialReaderScope OpenSequentialReaderScope()
    {
        var archive = SevenZipArchive.OpenArchive(FilePath);
        try
        {
            var reader = archive.ExtractAllEntries();
            return new SequentialReaderScope(reader, archive);
        }
        catch
        {
            archive.Dispose();
            throw;
        }
    }
}
