using System.Drawing;
using System.Runtime.Versioning;
using LupasReader.Models;
using PDFtoImage;
using SkiaSharp;

namespace LupasReader.Services.Sources;

/// <summary>
/// Renderiza páginas PDF bajo demanda en streaming usando PDFium (PDFtoImage) sobre un FileStream.
/// </summary>
[SupportedOSPlatform("windows")]
[SupportedOSPlatform("linux")]
[SupportedOSPlatform("macos")]
public sealed class PdfComicSource : IComicSource
{
    private readonly FileStream _pdfStream;
    private readonly SizeF[] _pageSizes;
    private readonly SemaphoreSlim _renderLock = new(1, 1);
    private volatile bool _disposed;
    private int _resourcesDisposed;

    public string FilePath { get; }
    public IReadOnlyList<ComicPage> Pages { get; }
    public IReadOnlyList<ChapterInfo> Chapters { get; }
    public ComicMetadata? Metadata => null;
    public bool IsSolidStream => false;

    public PdfComicSource(string filePath)
    {
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
            throw new PlatformNotSupportedException("PDF rendering is only supported on Windows, Linux, and macOS.");

        FilePath = filePath;
        _pdfStream = new FileStream(
            filePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete);

        try
        {
            _pdfStream.Position = 0;
            _pageSizes = Conversion.GetPageSizes(_pdfStream, leaveOpen: true).ToArray();
            int total = _pageSizes.Length;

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
        catch
        {
            _pdfStream.Dispose();
            _renderLock.Dispose();
            throw;
        }
    }

    public async Task<SKBitmap?> DecodePageAsync(int index, CancellationToken ct = default)
    {
        if (_disposed || index < 0 || index >= Pages.Count) return null;

        try
        {
            await _renderLock.WaitAsync(ct).ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
            return null;
        }

        bool released = false;
        try
        {
            if (_disposed || ct.IsCancellationRequested) return null;

            return await Task.Run(() =>
            {
                if (_disposed || ct.IsCancellationRequested) return null;

                // Escala ~144 DPI (2x) limitada a ~2800px en el lado mayor, igual que CBReaderEx
                int dpi = ComputeRenderDpi(index);

                _pdfStream.Position = 0;
                return Conversion.ToImage(_pdfStream, page: new Index(index), leaveOpen: true, options: new RenderOptions(Dpi: dpi));
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            try
            {
                _renderLock.Release();
                released = true;
            }
            catch (ObjectDisposedException) { }

            if (released && _disposed)
                TryFinalizeDispose();
        }
    }

    public async Task<byte[]?> GetPageBytesAsync(int index, CancellationToken ct = default)
    {
        using var bmp = await DecodePageAsync(index, ct).ConfigureAwait(false);
        if (bmp is null) return null;

        using var image = SKImage.FromBitmap(bmp);
        if (image is null) return null;
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data?.ToArray();
    }

    private int ComputeRenderDpi(int index)
    {
        int dpi = 144;
        if (index >= 0 && index < _pageSizes.Length)
        {
            var pageSize = _pageSizes[index];
            float maxDim = Math.Max(pageSize.Width, pageSize.Height);
            if (maxDim > 0)
            {
                float pxAt144 = maxDim * (144f / 72f);
                if (pxAt144 > 2800f)
                    // SEC-06: sin piso de 72 DPI — el DPI se baja hasta ~1 para que la
                    // dimensión mayor nunca supere ~2800 px (una página de 25.000 pt a
                    // 72 DPI renderiza ~2,5 GB y provoca OOM).
                    dpi = Math.Max(1, (int)Math.Floor(2800f / maxDim * 72f));
            }
        }
        return dpi;
    }

    public Task<ImageMetadataInfo?> GetPageInfoAsync(int index, CancellationToken ct = default)
    {
        if (_disposed || index < 0 || index >= _pageSizes.Length)
            return Task.FromResult<ImageMetadataInfo?>(null);

        var pageSize = _pageSizes[index];
        if (pageSize.Width <= 0 || pageSize.Height <= 0)
            return Task.FromResult<ImageMetadataInfo?>(null);

        int dpi = ComputeRenderDpi(index);
        int w = Math.Max(1, (int)Math.Round(pageSize.Width * (dpi / 72f)));
        int h = Math.Max(1, (int)Math.Round(pageSize.Height * (dpi / 72f)));
        return Task.FromResult<ImageMetadataInfo?>(new ImageMetadataInfo(w, h, 32, "PDF"));
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        TryFinalizeDispose();
    }

    private void TryFinalizeDispose()
    {
        if (!_disposed || Volatile.Read(ref _resourcesDisposed) != 0) return;

        bool lockTaken;
        try
        {
            lockTaken = _renderLock.Wait(0);
        }
        catch (ObjectDisposedException)
        {
            return;
        }

        if (!lockTaken) return;

        if (Interlocked.Exchange(ref _resourcesDisposed, 1) != 0)
        {
            try { _renderLock.Release(); } catch (ObjectDisposedException) { }
            return;
        }

        try
        {
            _pdfStream.Dispose();
        }
        catch { }
        finally
        {
            try { _renderLock.Release(); } catch (ObjectDisposedException) { }
            try { _renderLock.Dispose(); } catch (ObjectDisposedException) { }
        }
    }
}
