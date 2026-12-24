using LupasReader.Services.Epub;
using LupasReader.Services.Sources;
using SkiaSharp;

namespace LupasReader.Services;

public enum ExplorerFileKind
{
    Comic,
    Pdf,
    Ebook
}

/// <summary>
/// Filtrado de extensiones y extracción de portadas (×2) para el Explorador de archivos.
/// </summary>
public sealed class ExplorerCoverService
{
    private static readonly HashSet<string> ComicStrictExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".cbz", ".cbr", ".cb7", ".cbt"
    };

    private static readonly HashSet<string> ArchiveExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".zip", ".rar", ".7z", ".tar"
    };

    private static readonly HashSet<string> EbookExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".epub", ".fb2"
    };

    private static readonly HashSet<string> DocumentEbookExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".epub", ".fb2", ".md", ".markdown", ".txt"
    };

    private readonly ImageProcessingService _imageSvc;

    public ExplorerCoverService(ImageProcessingService imageSvc)
    {
        _imageSvc = imageSvc;
    }

    /// <summary>
    /// Comprueba si un archivo coincide con uno de los 5 filtros del Explorador:
    /// 0: cbz/cbr/cb7/cbt
    /// 1: cbz/cbr/cb7/cbt + zip/rar/7z/tar
    /// 2: Opción 0 + pdf + epub/fb2/fb2.zip
    /// 3: Opción 1 + pdf + epub/fb2/fb2.zip
    /// 4: pdf + epub/fb2/fb2.zip
    /// </summary>
    public static bool IsFilterMatch(string filePath, int filterIndex)
    {
        if (string.IsNullOrWhiteSpace(filePath)) return false;
        string name = Path.GetFileName(filePath);
        bool isFb2Zip = name.EndsWith(".fb2.zip", StringComparison.OrdinalIgnoreCase);
        string ext = Path.GetExtension(name);

        bool isStrictComic = ComicStrictExtensions.Contains(ext);
        bool isArchive = !isFb2Zip && ArchiveExtensions.Contains(ext);
        bool isPdf = string.Equals(ext, ".pdf", StringComparison.OrdinalIgnoreCase);
        bool isEbook = isFb2Zip || EbookExtensions.Contains(ext);

        return filterIndex switch
        {
            0 => isStrictComic,
            1 => isStrictComic || isArchive,
            2 => isStrictComic || isPdf || isEbook,
            3 => isStrictComic || isArchive || isPdf || isEbook,
            4 => isPdf || isEbook,
            _ => isStrictComic || isPdf || isEbook
        };
    }

    public static ExplorerFileKind ClassifyFile(string filePath)
    {
        string name = Path.GetFileName(filePath);
        if (name.EndsWith(".fb2.zip", StringComparison.OrdinalIgnoreCase))
            return ExplorerFileKind.Ebook;

        string ext = Path.GetExtension(name);
        if (string.Equals(ext, ".pdf", StringComparison.OrdinalIgnoreCase))
            return ExplorerFileKind.Pdf;
        if (EbookExtensions.Contains(ext) || DocumentEbookExtensions.Contains(ext))
            return ExplorerFileKind.Ebook;
        return ExplorerFileKind.Comic;
    }

    public static bool IsEbookFileForExplorer(string filePath)
    {
        string name = Path.GetFileName(filePath);
        if (name.EndsWith(".fb2.zip", StringComparison.OrdinalIgnoreCase))
            return true;
        return DocumentEbookExtensions.Contains(Path.GetExtension(name));
    }

    public async Task<byte[]?> ExtractCoverJpegAsync(string filePath, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string name = Path.GetFileName(filePath);
        bool isFb2Zip = name.EndsWith(".fb2.zip", StringComparison.OrdinalIgnoreCase);
        string ext = Path.GetExtension(name);

        if (isFb2Zip || string.Equals(ext, ".fb2", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(ext, ".epub", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(ext, ".md", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(ext, ".markdown", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(ext, ".txt", StringComparison.OrdinalIgnoreCase))
        {
            using var book = await Task.Run(() => EpubBook.OpenDocument(filePath), ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if (book.CoverBytes is { Length: > 0 })
            {
                var encoded = EncodeCoverBytes(book.CoverBytes);
                if (encoded is { Length: > 0 })
                    return encoded;
            }
            if (!book.IsComicLike)
                return book.GetOrRenderCoverBytes();
            // Si es EPUB de solo imágenes sin portada declarada, cae al extractor de cómic.
        }

        using var source = await Task.Run(() => ComicSourceFactory.Open(filePath), ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (source.Pages.Count == 0) return null;

        byte[]? pageBytes = await source.GetPageBytesAsync(0, ct).ConfigureAwait(false);
        if (pageBytes is null || pageBytes.Length == 0) return null;
        ct.ThrowIfCancellationRequested();

        return EncodeCoverBytes(pageBytes);
    }

    private byte[]? EncodeCoverBytes(byte[] rawImageBytes)
    {
        using var bmp = ComicSourceHelpers.DecodeBitmap(rawImageBytes);
        if (bmp is null) return null;
        return _imageSvc.CreateCoverJpeg(bmp, maxW: 540, maxH: 720, quality: 85);
    }
}
