using System.Runtime.Versioning;
using LupasReader.Models;
using PDFtoImage;
using SkiaSharp;

namespace LupasReader.Services.Sources;

/// <summary>
/// Renderiza páginas PDF bajo demanda en memoria usando PDFium (PDFtoImage).
/// </summary>
[SupportedOSPlatform("windows")]
[SupportedOSPlatform("linux")]
[SupportedOSPlatform("macos")]
public sealed class PdfComicSource : IComicSource
{
    private readonly byte[] _pdfBytes;
    private readonly SemaphoreSlim _renderLock = new(1, 1);
    private bool _disposed;

    public string FilePath { get; }
    public IReadOnlyList<ComicPage> Pages { get; }
    public IReadOnlyList<ChapterInfo> Chapters { get; }
    public ComicMetadata? Metadata => null;
    public bool IsSolidStream => false;

    private static void EnsureDesktopPlatformSupported()
    {
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
            throw new PlatformNotSupportedException("PDF rendering is only supported on Windows, Linux, and macOS.");
    }

    public PdfComicSource(string filePath)
    {
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
            throw new PlatformNotSupportedException("PDF rendering is only supported on Windows, Linux, and macOS.");

        FilePath = filePath;
        _pdfBytes = File.ReadAllBytes(filePath);
        int total = Conversion.GetPageCount(_pdfBytes);

        int padLen = Math.Max(4, total.ToString().Length);
        var pages = new List<ComicPage>(total);
        for (int i = 0; i < total; i++)
        {
            var name = $"page_{(i + 1).ToString().PadLeft(padLen, '0')}.png";
            pages.Add(new ComicPage(i, name, name, "", i.ToString()));
        }

        Pages = pages;
        Chapters = ComicSourceHelpers.BuildChapters(pages);
    }

    public async Task<SKBitmap?> DecodePageAsync(int index, CancellationToken ct = default)
    {
        if (_disposed || index < 0 || index >= Pages.Count) return null;

        await _renderLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_disposed || ct.IsCancellationRequested) return null;

            return await Task.Run(() =>
            {
                // Escala ~144 DPI (2x) limitada a ~2800px en el lado mayor, igual que CBReaderEx
                var pageIndex = new Index(index);
                var pageSize = Conversion.GetPageSize(_pdfBytes, page: pageIndex);
                float maxDim = Math.Max(pageSize.Width, pageSize.Height);
                int dpi = 144;
                if (maxDim > 0)
                {
                    float pxAt144 = maxDim * (144f / 72f);
                    if (pxAt144 > 2800f)
                    {
                        dpi = Math.Max(72, (int)Math.Floor(2800f / maxDim * 72f));
                    }
                }

                return Conversion.ToImage(_pdfBytes, page: pageIndex, options: new RenderOptions(Dpi: dpi));
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _renderLock.Release();
        }
    }

    public async Task<byte[]?> GetPageBytesAsync(int index, CancellationToken ct = default)
    {
        using var bmp = await DecodePageAsync(index, ct).ConfigureAwait(false);
        if (bmp is null) return null;

        using var image = SKImage.FromBitmap(bmp);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    public async Task<ImageMetadataInfo?> GetPageInfoAsync(int index, CancellationToken ct = default)
    {
        using var bmp = await DecodePageAsync(index, ct).ConfigureAwait(false);
        if (bmp is null) return null;
        return new ImageMetadataInfo(bmp.Width, bmp.Height, bmp.BytesPerPixel * 8, "PDF");
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _renderLock.Dispose();
    }
}
