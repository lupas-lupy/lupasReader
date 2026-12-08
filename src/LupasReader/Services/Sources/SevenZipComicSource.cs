using SharpCompress.Archives.SevenZip;
using SharpCompress.Readers;

namespace LupasReader.Services.Sources;

public sealed class SevenZipComicSource : SharpCompressComicSource
{
    public SevenZipComicSource(string filePath)
        : base(filePath, SevenZipArchive.OpenArchive(filePath))
    {
    }

    protected override IReader OpenSequentialReader(Stream stream)
        => ReaderFactory.OpenReader(stream);
}
