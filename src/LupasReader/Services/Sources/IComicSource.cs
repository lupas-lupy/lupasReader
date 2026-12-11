using LupasReader.Models;
using SkiaSharp;

namespace LupasReader.Services.Sources;

public interface IComicSource : IDisposable
{
    string FilePath { get; }
    IReadOnlyList<ComicPage> Pages { get; }
    IReadOnlyList<ChapterInfo> Chapters { get; }
    ComicMetadata? Metadata { get; }
    bool IsSolidStream { get; }
    string? ComicInfoRelativePath => null;
    byte[]? GetComicInfoXmlBytes() => null;

    Task<byte[]?> GetPageBytesAsync(int index, CancellationToken ct = default);
    Task<SKBitmap?> DecodePageAsync(int index, CancellationToken ct = default);
    Task<ImageMetadataInfo?> GetPageInfoAsync(int index, CancellationToken ct = default);
}
