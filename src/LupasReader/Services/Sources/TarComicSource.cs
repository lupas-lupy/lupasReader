using SharpCompress.Archives;
using SharpCompress.Readers;

namespace LupasReader.Services.Sources;

public sealed class TarComicSource : SharpCompressComicSource
{
    public TarComicSource(string filePath)
        : base(filePath, ArchiveFactory.OpenArchive(filePath))
    {
    }

    protected override IReader OpenSequentialReader(Stream stream)
        => ReaderFactory.OpenReader(stream);
}
