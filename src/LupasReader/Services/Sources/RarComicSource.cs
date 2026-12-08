using SharpCompress.Archives.Rar;
using SharpCompress.Readers;
using SharpCompress.Readers.Rar;

namespace LupasReader.Services.Sources;

public sealed class RarComicSource : SharpCompressComicSource
{
    public RarComicSource(string filePath)
        : base(filePath, RarArchive.OpenArchive(filePath))
    {
    }

    protected override IReader OpenSequentialReader(Stream stream)
        => RarReader.OpenReader(stream);
}
