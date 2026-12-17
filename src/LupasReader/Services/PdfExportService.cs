using LupasReader.Models;
using LupasReader.Services.Sources;
using SkiaSharp;

namespace LupasReader.Services;

/// <summary>
/// Exporta un cómic a PDF mediante SKDocument (SkiaSharp), donde cada imagen
/// del cómic ocupa una página con las dimensiones de la propia imagen.
/// Si el origen contiene ComicInfo.xml, sus metadatos se usan para el título,
/// los autores y la sinopsis del PDF.
/// </summary>
public sealed class PdfExportService
{
    private readonly ImageProcessingService _imgProc;

    public PdfExportService(ImageProcessingService imgProc)
    {
        _imgProc = imgProc;
    }

    public async Task ExportAsync(
        IComicSource source,
        ExportOptions options,
        IProgress<(int Current, int Total)>? progress,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(options.OutputPath))
            throw new ArgumentException("Ruta de salida inválida.", nameof(options));
        if (source.Pages.Count == 0)
            throw new InvalidOperationException("El cómic no tiene páginas.");

        // Índices de páginas en el orden natural del cómic, ignorando metadatos de macOS (__MACOSX / ._)
        var pageIndexes = new List<int>(source.Pages.Count);
        for (int i = 0; i < source.Pages.Count; i++)
        {
            string normalized = source.Pages[i].RelativePath.Replace('\\', '/');
            if (!ComicSourceHelpers.IsMacOsMetadataPath(normalized))
                pageIndexes.Add(i);
        }

        if (pageIndexes.Count == 0)
            throw new InvalidOperationException("El cómic no tiene páginas de imagen válidas.");

        // Metadatos del PDF desde ComicInfo.xml del origen
        byte[]? comicInfoBytes = source.GetComicInfoXmlBytes();
        ComicMetadata? meta = comicInfoBytes is { Length: > 0 } ? ComicInfoParser.Parse(comicInfoBytes) : null;
        meta ??= source.Metadata;

        string fallbackTitle = Path.GetFileNameWithoutExtension(options.OutputPath);
        string title = !string.IsNullOrWhiteSpace(meta?.Title) ? meta!.Title!
            : !string.IsNullOrWhiteSpace(meta?.FormatSubtitle()) ? meta!.FormatSubtitle()
            : fallbackTitle;
        string author = string.Join(" · ", new[] { meta?.Writer, meta?.Penciller }
            .Where(s => !string.IsNullOrWhiteSpace(s)));

        int total = pageIndexes.Count;
        int completed = 0;
        int written = 0;

        try
        {
            var pdfMeta = new SKDocumentPdfMetadata
            {
                Title = title,
                Author = author,
                Subject = meta?.Summary ?? ""
            };
            using var document = SKDocument.CreatePdf(options.OutputPath, pdfMeta);

            foreach (int pageIndex in pageIndexes)
            {
                ct.ThrowIfCancellationRequested();

                byte[]? rawBytes = await source.GetPageBytesAsync(pageIndex, ct).ConfigureAwait(false);
                if (ComicSourceHelpers.IsValidImageBytes(rawBytes))
                {
                    byte[] converted;
                    try
                    {
                        converted = _imgProc.ProcessForExport(rawBytes!, options);
                    }
                    catch
                    {
                        converted = [];
                    }

                    if (converted.Length > 0)
                    {
                        using var bitmap = SKBitmap.Decode(converted);
                        if (bitmap is not null && bitmap.Width > 0 && bitmap.Height > 0)
                        {
                            using var image = SKImage.FromBitmap(bitmap);
                            // En SkiaSharp 3 el canvas pertenece al documento; no debe liberarse aquí
                            var canvas = document.BeginPage(bitmap.Width, bitmap.Height);
                            canvas.DrawImage(image, 0, 0);
                            document.EndPage();
                            written++;
                        }
                    }
                }

                completed++;
                progress?.Report((completed, total));
            }

            if (written == 0)
                throw new InvalidOperationException("El cómic no tiene páginas de imagen válidas.");
        }
        catch
        {
            // Eliminar archivo parcial si falla o se cancela
            try
            {
                if (File.Exists(options.OutputPath))
                    File.Delete(options.OutputPath);
            }
            catch { }
            throw;
        }
    }
}
