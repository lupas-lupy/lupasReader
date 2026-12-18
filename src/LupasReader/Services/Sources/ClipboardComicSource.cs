using LupasReader.Models;
using SkiaSharp;

namespace LupasReader.Services.Sources;

/// <summary>
/// Cómic efímero de una sola página creado a partir de la imagen del portapapeles.
/// No existe archivo detrás: <see cref="FilePath"/> es una ruta virtual
/// <c>clipboard://…</c> que nunca debe tocarte disco ni base de datos.
/// </summary>
public sealed class ClipboardComicSource : IComicSource
{
    public const string PathPrefix = "clipboard://";

    private readonly byte[] _imageBytes;

    public string FilePath { get; }
    public IReadOnlyList<ComicPage> Pages { get; }
    public IReadOnlyList<ChapterInfo> Chapters { get; } = [];
    public ComicMetadata? Metadata => null;
    public bool IsSolidStream => false;

    public ClipboardComicSource(byte[] imageBytes)
    {
        _imageBytes = imageBytes;
        string name = "clipboard.png";
        FilePath = PathPrefix + Guid.NewGuid().ToString("N");
        Pages = [new ComicPage(0, name, name, string.Empty, name)];
    }

    public Task<byte[]?> GetPageBytesAsync(int index, CancellationToken ct = default)
        => Task.FromResult<byte[]?>(index == 0 ? _imageBytes : null);

    public Task<SKBitmap?> DecodePageAsync(int index, CancellationToken ct = default)
    {
        if (index != 0) return Task.FromResult<SKBitmap?>(null);
        ct.ThrowIfCancellationRequested();
        return Task.FromResult<SKBitmap?>(SKBitmap.Decode(_imageBytes));
    }

    public Task<ImageMetadataInfo?> GetPageInfoAsync(int index, CancellationToken ct = default)
    {
        if (index != 0) return Task.FromResult<ImageMetadataInfo?>(null);
        using var bmp = SKBitmap.Decode(_imageBytes);
        if (bmp is null) return Task.FromResult<ImageMetadataInfo?>(null);
        var info = bmp.Info;
        string fmt = IdentifyFormat(_imageBytes);
        return Task.FromResult<ImageMetadataInfo?>(new ImageMetadataInfo(
            info.Width, info.Height, info.BytesPerPixel * 8, fmt));
    }

    public void Dispose()
    {
        // Nada que liberar: los bytes son inmutables y el bitmap se decodifica por petición.
    }

    private static string IdentifyFormat(byte[] bytes)
    {
        if (bytes.Length >= 8 && bytes[0] == 0x89 && bytes[1] == (byte)'P') return "PNG";
        if (bytes.Length >= 3 && bytes[0] == 0xFF && bytes[1] == 0xD8) return "JPEG";
        if (bytes.Length >= 2 && bytes[0] == (byte)'B' && bytes[1] == (byte)'M') return "BMP";
        return "Image";
    }
}
