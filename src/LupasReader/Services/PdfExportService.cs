using System.Globalization;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using LupasReader.Models;
using LupasReader.Services.Sources;
using SkiaSharp;

namespace LupasReader.Services;

/// <summary>
/// Exporta un cómic a PDF mediante un escritor PDF mínimo y determinista: cada
/// imagen ocupa una página completa con sus propias dimensiones (1 px = 1 pt).
/// Las imágenes JPG se incrustan tal cual (/DCTDecode, sin re-codificación) y las
/// WebP/PNG se decodifican a RGB y se incrustan sin pérdida (/FlateDecode).
/// Si el origen contiene ComicInfo.xml, sus metadatos se escriben en el
/// diccionario Info del PDF (título, autores, sinopsis).
/// </summary>
public sealed class PdfExportService
{
    private readonly ImageProcessingService _imgProc;
    private readonly LogService? _log;

    public PdfExportService(ImageProcessingService imgProc, LogService? log = null)
    {
        _imgProc = imgProc;
        _log = log;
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

        bool useJpeg = options.Format.ToLowerInvariant() is "jpg" or "jpeg";
        int threads = Math.Clamp(options.Threads, 1, Math.Max(1, Environment.ProcessorCount));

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

        // Metadatos del PDF desde ComicInfo.xml del origen (EXP-02: esperar metadata asíncrona en sólidos)
        await source.WaitForMetadataAsync(ct).ConfigureAwait(false);
        byte[]? comicInfoBytes = source.GetComicInfoXmlBytes();
        ComicMetadata? meta = comicInfoBytes is { Length: > 0 } ? ComicInfoParser.Parse(comicInfoBytes) : null;
        meta ??= source.Metadata;

        string fallbackTitle = !string.IsNullOrWhiteSpace(options.FallbackTitle)
            ? options.FallbackTitle
            : Path.GetFileNameWithoutExtension(options.OutputPath);
        string title = !string.IsNullOrWhiteSpace(meta?.Title) ? meta!.Title!
            : !string.IsNullOrWhiteSpace(meta?.FormatSubtitle()) ? meta!.FormatSubtitle()
            : fallbackTitle;
        string author = string.Join(" · ", new[] { meta?.Writer, meta?.Penciller }
            .Where(s => !string.IsNullOrWhiteSpace(s)));

        int total = pageIndexes.Count;
        int pagesObj = 3 * total + 1;
        int catalogObj = 3 * total + 2;
        int infoObj = 3 * total + 3;
        var offsets = new long[infoObj + 1];
        Array.Fill(offsets, -1L);
        var kids = new List<int>();

        string tmpPath = options.OutputPath + $".tmp_{Guid.NewGuid():N}";
        // SRC-04: token enlazado — al fallar/cancelar se cancelan y DRENAJAN las tareas
        // in-flight antes de relanzar, para que el llamador pueda hacer Dispose(source)
        // en cuanto reciba la excepción (sin use-after-dispose ni UnobservedTaskException).
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        int completed = 0;
        var inFlight = new Queue<Task<(byte[] ImageBytes, string Filter, int Width, int Height)?>>(threads);
        int nextToStart = 0;

        Task<(byte[] ImageBytes, string Filter, int Width, int Height)?> StartPageTask(int slot)
        {
            int pageIdx = pageIndexes[slot];
            return Task.Run(async () =>
            {
                byte[]? rawBytes = await source.GetPageBytesAsync(pageIdx, linkedCts.Token).ConfigureAwait(false);
                // EXP-01: sin pre-validación redundante — ProcessForExport valida
                // cabecera + límites SEC-02 y lanza en bytes no-imagen (catch → omite).
                if (rawBytes is null || rawBytes.Length == 0)
                    return null;

                try
                {
                    if (useJpeg)
                    {
                        byte[] converted = _imgProc.ProcessForExport(rawBytes!, options, pageIdx);
                        if (converted.Length == 0) return null;
                        var bounds = SKBitmap.DecodeBounds(converted);
                        if (bounds.Width <= 0 || bounds.Height <= 0) return null;
                        return ((byte[] ImageBytes, string Filter, int Width, int Height)?)(converted, "DCTDecode", bounds.Width, bounds.Height);
                    }

                    using var processedBmp = _imgProc.ProcessForExportBitmap(rawBytes!, options, pageIdx);
                    return BuildImagePayloadFromBitmap(processedBmp);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    _log?.Warn("PdfExport", $"Página #{pageIdx + 1} omitida al exportar PDF", ex);
                    return null;
                }
            }, linkedCts.Token);
        }

        try
        {
            using (var fs = new FileStream(tmpPath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                // Cabecera + comentario binario (recomendado por la especificación)
                WriteAscii(fs, "%PDF-1.4\n");
                fs.Write(new byte[] { 0x25, 0xE2, 0xE3, 0xCF, 0xD3, 0x0A });

                while (nextToStart < total && inFlight.Count < threads)
                    inFlight.Enqueue(StartPageTask(nextToStart++));

                for (int i = 0; i < total; i++)
                {
                    linkedCts.Token.ThrowIfCancellationRequested();
                    var payload = await inFlight.Dequeue().ConfigureAwait(false);

                    if (nextToStart < total)
                        inFlight.Enqueue(StartPageTask(nextToStart++));

                    if (payload is not null)
                    {
                        int pageObj = 1 + i * 3;
                        // SRC-08: PDF 1.4 limita las páginas a 14400 pt por lado. Las tiras
                        // Webtoon (>14400 px) escalan la PÁGINA (MediaBox + matriz cm); el
                        // XObject conserva sus dimensiones reales y el visor escala al dibujar.
                        double maxDim = Math.Max(payload.Value.Width, payload.Value.Height);
                        double scale = maxDim > 14400 ? 14400.0 / maxDim : 1.0;
                        string pageW = (payload.Value.Width * scale).ToString("0.##", CultureInfo.InvariantCulture);
                        string pageH = (payload.Value.Height * scale).ToString("0.##", CultureInfo.InvariantCulture);
                        WriteObject(fs, offsets, pageObj,
                            $"<< /Type /Page /Parent {pagesObj} 0 R /MediaBox [0 0 {pageW} {pageH}] " +
                            $"/Resources << /XObject << /Im0 {pageObj + 2} 0 R >> >> /Contents {pageObj + 1} 0 R >>");

                        byte[] content = Encoding.ASCII.GetBytes(
                            $"q\n{pageW} 0 0 {pageH} 0 0 cm\n/Im0 Do\nQ\n");
                        WriteStreamObject(fs, offsets, pageObj + 1, $"<< /Length {content.Length} >>", content);

                        WriteStreamObject(fs, offsets, pageObj + 2,
                            $"<< /Type /XObject /Subtype /Image /Width {payload.Value.Width} /Height {payload.Value.Height} " +
                            $"/ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /{payload.Value.Filter} /Length {payload.Value.ImageBytes.Length} >>",
                            payload.Value.ImageBytes);

                        kids.Add(pageObj);
                    }

                    completed++;
                    progress?.Report((completed, total));
                }

                if (kids.Count == 0)
                    throw new InvalidOperationException("El cómic no tiene páginas de imagen válidas.");

                WriteObject(fs, offsets, pagesObj,
                    $"<< /Type /Pages /Count {kids.Count} /Kids [{string.Join(" ", kids.Select(k => $"{k} 0 R"))}] >>");
                WriteObject(fs, offsets, catalogObj, $"<< /Type /Catalog /Pages {pagesObj} 0 R >>");

                var info = new StringBuilder("<<");
                if (!string.IsNullOrWhiteSpace(title)) info.Append($" /Title {PdfHexString(title)}");
                if (!string.IsNullOrWhiteSpace(author)) info.Append($" /Author {PdfHexString(author)}");
                if (!string.IsNullOrWhiteSpace(meta?.Summary)) info.Append($" /Subject {PdfHexString(meta!.Summary!)}");
                info.Append(" /Producer (LupasReader) >>");
                WriteObject(fs, offsets, infoObj, info.ToString());

                WriteXrefAndTrailer(fs, offsets, infoObj, catalogObj, infoObj, title, options.OutputPath);
            }

            File.Move(tmpPath, options.OutputPath, overwrite: true);
        }
        catch
        {
            // SRC-04: cancelar y drenar las tareas in-flight (absorbiendo excepciones
            // secundarias, incluida TaskCanceledException de las ya canceladas) para que
            // el llamador pueda hacer Dispose(source) sin tareas huérfanas.
            linkedCts.Cancel();
            while (inFlight.Count > 0)
            {
                try { await inFlight.Dequeue().ConfigureAwait(false); } catch { }
            }

            // Eliminar únicamente el archivo temporal; preservar cualquier destino previo.
            try
            {
                if (File.Exists(tmpPath))
                    File.Delete(tmpPath);
            }
            catch { }
            throw;
        }
    }

    /// <summary>
    /// Convierte un SKBitmap ya procesado a RGB sin pérdida comprimido con zlib (FlateDecode).
    /// </summary>
    private static (byte[] ImageBytes, string Filter, int Width, int Height)? BuildImagePayloadFromBitmap(SKBitmap bmp)
    {
        if (bmp.Width <= 0 || bmp.Height <= 0) return null;

        int w = bmp.Width, h = bmp.Height;
        long size = (long)w * h * 3;
        if (size > int.MaxValue) return null;

        // Composición sobre blanco en BGRA (las transparencias se vuelven opacas)
        using var bgra = new SKBitmap(w, h, SKColorType.Bgra8888, SKAlphaType.Premul);
        long srcByteCount = (long)bgra.RowBytes * h;
        if (srcByteCount <= 0 || srcByteCount > int.MaxValue) return null;

        using (var canvas = new SKCanvas(bgra))
        {
            canvas.Clear(SKColors.White);
            canvas.DrawBitmap(bmp, 0, 0);
        }

        byte[] src = new byte[srcByteCount];
        Marshal.Copy(bgra.GetPixels(), src, 0, src.Length);

        // Conversión manual BGRA (32 bpp) → RGB (24 bpp), des-premultiplicando si hace falta
        byte[] pixels = new byte[size];
        int rowBytes = bgra.RowBytes;
        for (int y = 0; y < h; y++)
        {
            int sRow = y * rowBytes;
            int dRow = y * w * 3;
            for (int x = 0; x < w; x++)
            {
                int s = sRow + x * 4;
                int d = dRow + x * 3;
                byte a = src[s + 3];
                if (a == 255)
                {
                    pixels[d] = src[s + 2];
                    pixels[d + 1] = src[s + 1];
                    pixels[d + 2] = src[s];
                }
                else if (a == 0)
                {
                    pixels[d] = 255;
                    pixels[d + 1] = 255;
                    pixels[d + 2] = 255;
                }
                else
                {
                    pixels[d] = (byte)(src[s + 2] * 255 / a);
                    pixels[d + 1] = (byte)(src[s + 1] * 255 / a);
                    pixels[d + 2] = (byte)(src[s] * 255 / a);
                }
            }
        }

        return (DeflateZlib(pixels), "FlateDecode", w, h);
    }

    /// <summary>Comprime con deflate y añade la cabecera zlib y el checksum Adler-32 (FlateDecode).</summary>
    private static byte[] DeflateZlib(byte[] data)
    {
        using var ms = new MemoryStream();
        ms.WriteByte(0x78); // CMF: deflate, ventana de 32K
        ms.WriteByte(0x9C); // FLG: nivel de compresión por defecto
        using (var ds = new DeflateStream(ms, CompressionLevel.Optimal, leaveOpen: true))
            ds.Write(data, 0, data.Length);
        uint adler = Adler32(data);
        ms.WriteByte((byte)((adler >> 24) & 0xFF));
        ms.WriteByte((byte)((adler >> 16) & 0xFF));
        ms.WriteByte((byte)((adler >> 8) & 0xFF));
        ms.WriteByte((byte)(adler & 0xFF));
        return ms.ToArray();
    }

    private static uint Adler32(byte[] data)
    {
        uint a = 1, b = 0;
        const uint mod = 65521;
        foreach (byte x in data)
        {
            a += x;
            if (a >= mod) a -= mod;
            b += a;
            if (b >= mod) b -= mod;
        }
        return (b << 16) | a;
    }

    private static void WriteObject(FileStream fs, long[] offsets, int num, string dict)
    {
        offsets[num] = fs.Position;
        WriteAscii(fs, $"{num} 0 obj\n{dict}\nendobj\n");
    }

    private static void WriteStreamObject(FileStream fs, long[] offsets, int num, string dict, byte[] data)
    {
        offsets[num] = fs.Position;
        WriteAscii(fs, $"{num} 0 obj\n{dict}\nstream\n");
        fs.Write(data, 0, data.Length);
        WriteAscii(fs, "\nendstream\nendobj\n");
    }

    private static void WriteAscii(FileStream fs, string text)
    {
        byte[] bytes = Encoding.ASCII.GetBytes(text);
        fs.Write(bytes, 0, bytes.Length);
    }

    /// <summary>Cadena hexadecimal PDF en UTF-16BE (con BOM) para textos Unicode.</summary>
    private static string PdfHexString(string text)
    {
        var sb = new StringBuilder("<FEFF");
        foreach (char c in text)
            sb.Append(((int)c).ToString("X4"));
        sb.Append('>');
        return sb.ToString();
    }

    private static void WriteXrefAndTrailer(FileStream fs, long[] offsets, int maxObj, int catalogObj, int infoObj, string title, string outputPath)
    {
        // Cadena de objetos libres (números reservados de páginas omitidas por error)
        var nextFree = new int[offsets.Length];
        int head = 0;
        for (int obj = maxObj; obj >= 1; obj--)
        {
            if (offsets[obj] < 0)
            {
                nextFree[obj] = head;
                head = obj;
            }
        }

        long xrefPos = fs.Position;
        WriteAscii(fs, $"xref\n0 {maxObj + 1}\n");
        WriteAscii(fs, $"{head:D10} 65535 f \n");
        for (int obj = 1; obj <= maxObj; obj++)
        {
            if (offsets[obj] < 0)
                WriteAscii(fs, $"{nextFree[obj]:D10} 65535 f \n");
            else
                WriteAscii(fs, $"{offsets[obj]:D10} 00000 n \n");
        }

        string idHex = Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes($"{title}|{outputPath}|{Guid.NewGuid():N}")));
        WriteAscii(fs, $"trailer\n<< /Size {maxObj + 1} /Root {catalogObj} 0 R /Info {infoObj} 0 R /ID [<{idHex}><{idHex}>] >>\nstartxref\n{xrefPos}\n%%EOF\n");
    }
}
