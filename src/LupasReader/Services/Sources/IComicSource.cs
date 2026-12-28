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

    // EXP-02: espera a que la metadata asíncrona (fuentes sólidas que la leen en
    // background) esté disponible. Implementación por defecto: nada que esperar.
    Task WaitForMetadataAsync(CancellationToken ct = default) => Task.CompletedTask;

    Task<byte[]?> GetPageBytesAsync(int index, CancellationToken ct = default);
    Task<SKBitmap?> DecodePageAsync(int index, CancellationToken ct = default);
    Task<ImageMetadataInfo?> GetPageInfoAsync(int index, CancellationToken ct = default);
}
