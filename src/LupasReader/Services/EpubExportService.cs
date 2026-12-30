using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using LupasReader.Models;
using LupasReader.Services.Sources;
using SkiaSharp;

namespace LupasReader.Services;

/// <summary>
/// Exporta un cómic a EPUB 3 con maquetación fija (fixed-layout), donde cada imagen
/// del cómic ocupa una página completa. Si el origen contiene ComicInfo.xml, sus
/// metadatos se convierten al formato OPF del EPUB (título, autores, editorial, etc.).
/// </summary>
public sealed class EpubExportService
{
    private readonly ImageProcessingService _imgProc;
    private readonly LogService? _log;
    private readonly LocalizationService? _loc;

    public EpubExportService(ImageProcessingService imgProc, LogService? log = null, LocalizationService? loc = null)
    {
        _imgProc = imgProc;
        _log = log;
        _loc = loc;
    }

    private sealed record EpubPage(string ImgHref, string PageHref, int Width, int Height);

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

        string ext = options.Format.ToLowerInvariant() switch
        {
            "png" => ".png",
            "jpg" or "jpeg" => ".jpg",
            _ => ".webp"
        };
        string imageMediaType = ext switch
        {
            ".png" => "image/png",
            ".jpg" => "image/jpeg",
            _ => "image/webp"
        };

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

        int exportTotal = pageIndexes.Count;
        int threads = Math.Clamp(options.Threads, 1, Math.Max(1, Environment.ProcessorCount));
        int completed = 0;
        var pagesBySlot = new System.Collections.Concurrent.ConcurrentDictionary<int, EpubPage>();
        var zipLock = new SemaphoreSlim(1, 1);
        string tmpPath = options.OutputPath + $".tmp_{Guid.NewGuid():N}";

        try
        {
            await using (var outStream = new FileStream(tmpPath, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var archive = new ZipArchive(outStream, ZipArchiveMode.Create, leaveOpen: false))
            {
                // La entrada "mimetype" debe ser la primera y sin comprimir (requisito OCF del EPUB)
                var mimeEntry = archive.CreateEntry("mimetype", CompressionLevel.NoCompression);
                await using (var ms = mimeEntry.Open())
                {
                    byte[] mimeBytes = Encoding.ASCII.GetBytes("application/epub+zip");
                    await ms.WriteAsync(mimeBytes, ct).ConfigureAwait(false);
                }

                await WriteTextEntryAsync(archive, "META-INF/container.xml", ContainerXml, ct).ConfigureAwait(false);

                var parallelOpts = new ParallelOptions
                {
                    MaxDegreeOfParallelism = threads,
                    CancellationToken = ct
                };

                await Parallel.ForEachAsync(Enumerable.Range(0, exportTotal), parallelOpts, async (slot, token) =>
                {
                    byte[]? rawBytes = await source.GetPageBytesAsync(pageIndexes[slot], token).ConfigureAwait(false);
                    // EXP-01: sin pre-validación redundante — ProcessForExport valida
                    // cabecera + límites SEC-02 y lanza en bytes no-imagen (catch → omite).
                    if (rawBytes is null || rawBytes.Length == 0)
                    {
                        _log?.Warn("EpubExport", $"Página #{pageIndexes[slot] + 1} omitida (bytes de imagen inválidos)");
                        int skippedDone = Interlocked.Increment(ref completed);
                        progress?.Report((skippedDone, exportTotal));
                        return;
                    }

                    byte[] converted;
                    try
                    {
                        converted = _imgProc.ProcessForExport(rawBytes!, options, pageIndexes[slot]);
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        _log?.Warn("EpubExport", $"Página #{pageIndexes[slot] + 1} omitida al exportar EPUB", ex);
                        int failedDone = Interlocked.Increment(ref completed);
                        progress?.Report((failedDone, exportTotal));
                        return;
                    }

                    var bounds = SKBitmap.DecodeBounds(converted);
                    if (bounds.Width <= 0 || bounds.Height <= 0)
                    {
                        _log?.Warn("EpubExport", $"Página #{pageIndexes[slot] + 1} omitida (dimensiones inválidas)");
                        int badDone = Interlocked.Increment(ref completed);
                        progress?.Report((badDone, exportTotal));
                        return;
                    }

                    string imgHref = $"images/img{slot + 1:0000}{ext}";
                    string pageHref = $"pages/page{slot + 1:0000}.xhtml";

                    await zipLock.WaitAsync(token).ConfigureAwait(false);
                    try
                    {
                        var entry = archive.CreateEntry("OEBPS/" + imgHref, CompressionLevel.NoCompression);
                        await using var es = entry.Open();
                        await es.WriteAsync(converted, token).ConfigureAwait(false);
                    }
                    finally
                    {
                        zipLock.Release();
                    }

                    pagesBySlot[slot] = new EpubPage(imgHref, pageHref, bounds.Width, bounds.Height);
                    int done = Interlocked.Increment(ref completed);
                    progress?.Report((done, exportTotal));
                }).ConfigureAwait(false);

                var pages = pagesBySlot.OrderBy(kv => kv.Key).Select(kv => kv.Value).ToList();
                if (pages.Count == 0)
                    throw new InvalidOperationException("El cómic no tiene páginas de imagen válidas.");

                // Metadatos: ComicInfo.xml del origen → OPF del EPUB (EXP-02: esperar metadata asíncrona en sólidos)
                await source.WaitForMetadataAsync(ct).ConfigureAwait(false);
                byte[]? comicInfoBytes = source.GetComicInfoXmlBytes();
                ComicMetadata? meta = comicInfoBytes is { Length: > 0 } ? ComicInfoParser.Parse(comicInfoBytes) : null;
                meta ??= source.Metadata;
                var (languageIso, rightToLeft) = ComicInfoParser.ParseReadingHints(
                    comicInfoBytes,
                    ex => _log?.Warn("EpubExport", "ComicInfo.xml inválido o rechazado al exportar EPUB", ex));

                string fallbackTitle = !string.IsNullOrWhiteSpace(options.FallbackTitle)
                    ? options.FallbackTitle
                    : Path.GetFileNameWithoutExtension(options.OutputPath);
                string title = !string.IsNullOrWhiteSpace(meta?.Title) ? meta!.Title!
                    : !string.IsNullOrWhiteSpace(meta?.FormatSubtitle()) ? meta!.FormatSubtitle()
                    : fallbackTitle;

                string pageWord = _loc?["reader.page"] ?? "Page";
                for (int i = 0; i < pages.Count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    await WriteTextEntryAsync(archive, "OEBPS/" + pages[i].PageHref, BuildPageXhtml(i + 1, pages[i], pageWord), ct).ConfigureAwait(false);
                }

                await WriteTextEntryAsync(archive, "OEBPS/nav.xhtml", BuildNavXhtml(pages, title, pageWord), ct).ConfigureAwait(false);
                await WriteTextEntryAsync(archive, "OEBPS/content.opf", BuildOpf(pages, meta, languageIso, rightToLeft, title, imageMediaType), ct).ConfigureAwait(false);
            }

            File.Move(tmpPath, options.OutputPath, overwrite: true);
        }
        catch
        {
            // Eliminar únicamente el archivo temporal; preservar cualquier destino previo.
            try
            {
                if (File.Exists(tmpPath))
                    File.Delete(tmpPath);
            }
            catch { }
            throw;
        }
        finally
        {
            zipLock.Dispose();
        }
    }

    private static async Task WriteTextEntryAsync(ZipArchive archive, string path, string content, CancellationToken ct)
    {
        var entry = archive.CreateEntry(path, CompressionLevel.Optimal);
        await using var s = entry.Open();
        byte[] bytes = new UTF8Encoding(false).GetBytes(content);
        await s.WriteAsync(bytes, ct).ConfigureAwait(false);
    }

    private const string ContainerXml =
        "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n" +
        "<container version=\"1.0\" xmlns=\"urn:oasis:names:tc:opendocument:xmlns:container\">\n" +
        "  <rootfiles>\n" +
        "    <rootfile full-path=\"OEBPS/content.opf\" media-type=\"application/oebps-package+xml\"/>\n" +
        "  </rootfiles>\n" +
        "</container>";

    private static string BuildPageXhtml(int number, EpubPage page, string pageWord)
    {
        // SRC-07: el div también necesita height:100% — sin él, el height:100% del img
        // colapsa (100% de un div con height:auto) y los lectores fixed-layout recortan.
        string label = WebUtility.HtmlEncode(SanitizeXml($"{pageWord} {number}"));
        return $$"""
            <?xml version="1.0" encoding="utf-8"?>
            <!DOCTYPE html>
            <html xmlns="http://www.w3.org/1999/xhtml" xmlns:epub="http://www.idpf.org/2007/ops">
            <head>
            <title>{{label}}</title>
            <meta name="viewport" content="width={{page.Width}}, height={{page.Height}}"/>
            <style type="text/css">html,body,div{margin:0;padding:0;height:100%;overflow:hidden;}img{display:block;width:100%;height:100%;}</style>
            </head>
            <body><div><img src="../{{page.ImgHref}}" alt="{{label}}"/></div></body>
            </html>
            """;
    }

    private static string BuildNavXhtml(List<EpubPage> pages, string title, string pageWord)
    {
        string enc = WebUtility.HtmlEncode(SanitizeXml(title));
        var items = new StringBuilder();
        for (int i = 0; i < pages.Count; i++)
        {
            string label = WebUtility.HtmlEncode(SanitizeXml($"{pageWord} {i + 1}"));
            items.Append($"<li><a href=\"{pages[i].PageHref}\">{label}</a></li>");
        }

        return "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n" +
            "<!DOCTYPE html>\n" +
            "<html xmlns=\"http://www.w3.org/1999/xhtml\" xmlns:epub=\"http://www.idpf.org/2007/ops\">\n" +
            $"<head><title>{enc}</title></head>\n" +
            "<body>\n" +
            $"<nav epub:type=\"toc\" id=\"toc\"><h1>{enc}</h1><ol>{items}</ol></nav>\n" +
            "</body>\n</html>";
    }

    private static string BuildOpf(
        List<EpubPage> pages,
        ComicMetadata? meta,
        string? languageIso,
        bool rightToLeft,
        string title,
        string imageMediaType)
    {
        XNamespace pkg = "http://www.idpf.org/2007/opf";
        XNamespace dc = "http://purl.org/dc/elements/1.1/";
        // SRC-07: ComicInfo.xml puede traer caracteres de control ilegales en XML 1.0.
        title = SanitizeXml(title);
        string lang = string.IsNullOrWhiteSpace(languageIso) ? "en" : SanitizeXml(languageIso.Trim());

        var metadata = new XElement(pkg + "metadata",
            new XElement(dc + "identifier", new XAttribute("id", "pub-id"), "urn:uuid:" + Guid.NewGuid().ToString("D")),
            new XElement(dc + "title", title),
            new XElement(dc + "language", lang),
            new XElement(pkg + "meta", new XAttribute("property", "dcterms:modified"),
                DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)),
            new XElement(pkg + "meta", new XAttribute("property", "rendition:layout"), "pre-paginated"),
            new XElement(pkg + "meta", new XAttribute("property", "rendition:spread"), "none"),
            new XElement(pkg + "meta", new XAttribute("property", "rendition:orientation"), "auto"));

        if (meta is not null)
        {
            // SRC-05: EPUB 3 eliminó opf:role — los creadores llevan id y un meta
            // refines con property="role" scheme="marc:relators".
            if (!string.IsNullOrWhiteSpace(meta.Writer))
            {
                metadata.Add(new XElement(dc + "creator", new XAttribute("id", "creator-aut"), SanitizeXml(meta.Writer)));
                metadata.Add(new XElement(pkg + "meta",
                    new XAttribute("refines", "#creator-aut"),
                    new XAttribute("property", "role"),
                    new XAttribute("scheme", "marc:relators"), "aut"));
            }
            if (!string.IsNullOrWhiteSpace(meta.Penciller))
            {
                metadata.Add(new XElement(dc + "creator", new XAttribute("id", "creator-art"), SanitizeXml(meta.Penciller)));
                metadata.Add(new XElement(pkg + "meta",
                    new XAttribute("refines", "#creator-art"),
                    new XAttribute("property", "role"),
                    new XAttribute("scheme", "marc:relators"), "art"));
            }
            if (!string.IsNullOrWhiteSpace(meta.Publisher))
                metadata.Add(new XElement(dc + "publisher", SanitizeXml(meta.Publisher)));
            if (meta.Year is >= 1 and <= 9999)
                metadata.Add(new XElement(dc + "date", meta.Year.Value.ToString(CultureInfo.InvariantCulture)));
            if (!string.IsNullOrWhiteSpace(meta.Summary))
                metadata.Add(new XElement(dc + "description", SanitizeXml(meta.Summary)));
            if (!string.IsNullOrWhiteSpace(meta.Series))
            {
                string series = SanitizeXml(meta.Series);
                metadata.Add(new XElement(pkg + "meta",
                    new XAttribute("property", "belongs-to-collection"), new XAttribute("id", "series-col"), series));
                metadata.Add(new XElement(pkg + "meta",
                    new XAttribute("refines", "#series-col"), new XAttribute("property", "collection-type"), "series"));
                if (!string.IsNullOrWhiteSpace(meta.Number))
                    metadata.Add(new XElement(pkg + "meta",
                        new XAttribute("refines", "#series-col"), new XAttribute("property", "group-position"), SanitizeXml(meta.Number)));
            }
        }

        var manifest = new XElement(pkg + "manifest",
            new XElement(pkg + "item",
                new XAttribute("id", "nav"), new XAttribute("href", "nav.xhtml"),
                new XAttribute("media-type", "application/xhtml+xml"), new XAttribute("properties", "nav")));

        var spine = new XElement(pkg + "spine",
            new XAttribute("page-progression-direction", rightToLeft ? "rtl" : "ltr"));

        for (int i = 0; i < pages.Count; i++)
        {
            string imgId = $"img{i + 1:0000}";
            string pageId = $"page{i + 1:0000}";
            var imgItem = new XElement(pkg + "item",
                new XAttribute("id", imgId), new XAttribute("href", pages[i].ImgHref),
                new XAttribute("media-type", imageMediaType));
            if (i == 0)
                imgItem.Add(new XAttribute("properties", "cover-image"));
            manifest.Add(imgItem);
            manifest.Add(new XElement(pkg + "item",
                new XAttribute("id", pageId), new XAttribute("href", pages[i].PageHref),
                new XAttribute("media-type", "application/xhtml+xml")));
            spine.Add(new XElement(pkg + "itemref", new XAttribute("idref", pageId)));
        }

        var package = new XElement(pkg + "package",
            // SRC-05: namespace por defecto (sin prefijo opf:) — el OPF canónico de
            // EPUB 3 declara xmlns="http://www.idpf.org/2007/opf" y preserva dc: para Dublin.
            new XAttribute("xmlns", pkg.NamespaceName),
            new XAttribute(XNamespace.Xmlns + "dc", dc.NamespaceName),
            new XAttribute("version", "3.0"),
            new XAttribute("unique-identifier", "pub-id"),
            new XAttribute(XNamespace.Xml + "lang", lang),
            metadata, manifest, spine);

        return "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n" + package;
    }

    // SRC-07: elimina caracteres ilegales en XML 1.0 (controles C0 salvo \t \n \r,
    // y los no-caracteres) que ComicInfo.xml podría traer desde el origen.
    private static string SanitizeXml(string s)
    {
        if (string.IsNullOrEmpty(s)) return s;
        var sb = new StringBuilder(s.Length);
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (i + 1 < s.Length &&
                char.IsHighSurrogate(c) &&
                char.IsLowSurrogate(s[i + 1]) &&
                XmlConvert.IsXmlSurrogatePair(s[i + 1], c))
            {
                sb.Append(c);
                sb.Append(s[i + 1]);
                i++;
            }
            else if (XmlConvert.IsXmlChar(c))
            {
                sb.Append(c);
            }
        }
        return sb.ToString();
    }
}
