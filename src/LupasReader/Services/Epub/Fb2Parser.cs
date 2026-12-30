using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using LupasReader.Models;

namespace LupasReader.Services.Epub;

public static partial class Fb2Parser
{
    // SEC-10 / EPUB-32: tope por binario decodificado y presupuesto agregado en RAM (decodificación lazy).
    internal const long MaxBinaryBytes = 64L * 1024 * 1024;
    internal const long MaxTotalBinaryBytes = 256L * 1024 * 1024;

    internal static string ExtractBinaryId(string? rawId)
    {
        if (string.IsNullOrWhiteSpace(rawId)) return "";
        int hash = rawId.LastIndexOf('#');
        return (hash >= 0 ? rawId[(hash + 1)..] : rawId).Trim();
    }

    public static EpubBook Open(string filePath) => Open(filePath, MaxBinaryBytes);

    internal static EpubBook Open(string filePath, long maxBinaryBytes)
    {
        var xmlBytes = ReadFb2Bytes(filePath);
        var doc = LoadXml(xmlBytes)
            ?? throw new InvalidDataException("No se pudo leer el contenido XML del archivo FB2.");

        var root = doc.Root
            ?? throw new InvalidDataException("El archivo FB2 está vacío.");

        // 1. Recursos binarios indexados en Base64 (decodificación lazy bajo demanda)
        var rawBinaries = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var decodedCache = new System.Collections.Concurrent.ConcurrentDictionary<string, byte[]?>(StringComparer.OrdinalIgnoreCase);
        long totalDecodedBytes = 0;

        foreach (var bin in root.Elements().Where(e => e.Name.LocalName == "binary"))
        {
            var id = ExtractBinaryId((string?)bin.Attribute("id"));
            if (string.IsNullOrEmpty(id)) continue;
            var cleanB64 = WhitespaceRegex().Replace(bin.Value, "");
            if (!string.IsNullOrEmpty(cleanB64) && (long)cleanB64.Length * 3 / 4 <= maxBinaryBytes)
                rawBinaries[id] = cleanB64;
        }

        byte[]? DecodeBinaryLazy(string id)
        {
            var key = ExtractBinaryId(id);
            if (string.IsNullOrEmpty(key)) return null;
            return decodedCache.GetOrAdd(key, k =>
            {
                if (!rawBinaries.TryGetValue(k, out var b64)) return null;
                long estBytes = (long)b64.Length * 3 / 4;
                if (estBytes > maxBinaryBytes) return null;
                if (Interlocked.Read(ref totalDecodedBytes) + estBytes > MaxTotalBinaryBytes) return null;
                try
                {
                    var bytes = Convert.FromBase64String(b64);
                    if (Interlocked.Add(ref totalDecodedBytes, bytes.Length) > MaxTotalBinaryBytes)
                    {
                        Interlocked.Add(ref totalDecodedBytes, -bytes.Length);
                        return null;
                    }
                    return bytes;
                }
                catch
                {
                    return null;
                }
            });
        }

        // 2. Metadatos
        var fallbackTitle = GetBaseFileName(filePath);
        var (metadata, coverId, language) = ParseMetadata(root, fallbackTitle);
        byte[]? coverBytes = !string.IsNullOrEmpty(coverId) ? DecodeBinaryLazy(coverId) : null;

        // 3. Cuerpo y capítulos
        var bodies = root.Elements().Where(e => e.Name.LocalName == "body").ToList();
        var mainBody = bodies.FirstOrDefault(b => string.IsNullOrEmpty((string?)b.Attribute("name")))
                       ?? bodies.FirstOrDefault();

        var chapters = new List<EpubChapterInfo>();
        var toc = new List<EpubTocItem>();
        var chapterBlocks = new List<IReadOnlyList<EpubContentBlock>>();

        if (mainBody is not null)
        {
            var sections = mainBody.Elements().Where(e => e.Name.LocalName == "section").ToList();
            var introBlocks = new List<EpubContentBlock>();
            foreach (var child in mainBody.Elements())
            {
                if (child.Name.LocalName == "section") continue;
                ParseElementBlocks(child, introBlocks, headingLevel: 1);
            }

            if (introBlocks.Count > 0)
            {
                int chIdx = chapters.Count;
                string introTitle = metadata.Title ?? fallbackTitle;
                chapters.Add(new EpubChapterInfo(chIdx, $"fb2-ch-{chIdx}", $"fb2://chapter/{chIdx}", introTitle));
                toc.Add(new EpubTocItem(introTitle, $"fb2://chapter/{chIdx}", chIdx));
                chapterBlocks.Add(TrimDividers(introBlocks));
            }

            foreach (var sec in sections)
            {
                int chIdx = chapters.Count;
                var blocks = new List<EpubContentBlock>();
                string chTitle = ExtractSectionTitle(sec) ?? $"Capítulo {chIdx + 1}";
                var tocItem = new EpubTocItem(chTitle, $"fb2://chapter/{chIdx}", chIdx);

                var secAnchors = new List<string>();
                AddIdAnchor(sec, secAnchors);
                ParseSection(sec, blocks, headingLevel: 1, parentToc: tocItem, chapterIndex: chIdx, pendingAnchors: secAnchors);

                if (blocks.Count == 0 && tocItem.Children.Count == 0)
                    continue;

                chapters.Add(new EpubChapterInfo(chIdx, $"fb2-ch-{chIdx}", $"fb2://chapter/{chIdx}", chTitle));
                toc.Add(tocItem);
                chapterBlocks.Add(TrimDividers(blocks));
            }

            // Notas al pie u otros bodies secundarios (p. ej. name="notes")
            foreach (var extraBody in bodies)
            {
                if (ReferenceEquals(extraBody, mainBody)) continue;
                int chIdx = chapters.Count;
                var blocks = new List<EpubContentBlock>();
                string extraTitle = ExtractSectionTitle(extraBody)
                    ?? (string?)extraBody.Attribute("name")
                    ?? $"Notas {chIdx + 1}";
                var tocItem = new EpubTocItem(extraTitle, $"fb2://chapter/{chIdx}", chIdx);

                var bodyAnchors = new List<string>();
                AddIdAnchor(extraBody, bodyAnchors);
                foreach (var child in extraBody.Elements())
                {
                    if (child.Name.LocalName == "section")
                    {
                        AddIdAnchor(child, bodyAnchors);
                        ParseSection(child, blocks, headingLevel: 2, parentToc: tocItem, chapterIndex: chIdx, pendingAnchors: bodyAnchors);
                    }
                    else
                    {
                        ParseElementBlocks(child, blocks, headingLevel: 1, pendingAnchors: bodyAnchors);
                    }
                }

                if (blocks.Count > 0)
                {
                    chapters.Add(new EpubChapterInfo(chIdx, $"fb2-ch-{chIdx}", $"fb2://chapter/{chIdx}", extraTitle));
                    toc.Add(tocItem);
                    chapterBlocks.Add(TrimDividers(blocks));
                }
            }
        }

        if (chapters.Count == 0)
        {
            chapters.Add(new EpubChapterInfo(0, "fb2-ch-0", "fb2://chapter/0", metadata.Title ?? fallbackTitle));
            toc.Add(new EpubTocItem(metadata.Title ?? fallbackTitle, "fb2://chapter/0", 0));
            chapterBlocks.Add([]);
        }

        string bookTitle = !string.IsNullOrWhiteSpace(metadata.Title) ? metadata.Title! : fallbackTitle;
        return EpubBook.CreatePrebuilt(
            filePath,
            bookTitle,
            metadata,
            coverBytes,
            chapters,
            toc,
            chapterBlocks,
            resourceResolver: DecodeBinaryLazy,
            language: language);
    }

    private const long MaxFb2Bytes = 150L * 1024 * 1024;

    private static byte[] ReadFb2Bytes(string filePath)
    {
        if (filePath.EndsWith(".fb2.zip", StringComparison.OrdinalIgnoreCase))
        {
            using var archive = ZipFile.OpenRead(filePath);
            var entry = archive.Entries.FirstOrDefault(e =>
                            !string.IsNullOrEmpty(e.Name) && e.Name.EndsWith(".fb2", StringComparison.OrdinalIgnoreCase))
                        ?? archive.Entries.FirstOrDefault(e =>
                            !string.IsNullOrEmpty(e.Name) && e.Name.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
                        ?? throw new InvalidDataException("El archivo .fb2.zip no contiene ningún fichero .fb2.");

            using var s = entry.Open();
            return ReadStreamBounded(s, MaxFb2Bytes, entry.Length);
        }

        var fi = new FileInfo(filePath);
        if (fi.Length > MaxFb2Bytes)
            throw new InvalidDataException("El archivo FB2 supera el tamaño máximo permitido.");
        return File.ReadAllBytes(filePath);
    }

    private static byte[] ReadStreamBounded(Stream stream, long maxBytes, long lengthHint)
    {
        int initCap = (int)Math.Clamp(lengthHint, 1024, 1024 * 1024);
        using var ms = new MemoryStream(initCap);
        byte[] buffer = new byte[81920];
        long total = 0;
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            total += read;
            if (total > maxBytes)
                throw new InvalidDataException("El contenido descomprimido del archivo FB2 supera el tamaño máximo permitido.");
            ms.Write(buffer, 0, read);
        }
        return ms.ToArray();
    }

    private static XDocument? LoadXml(byte[] bytes)
    {
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Ignore,
            XmlResolver = null,
            MaxCharactersFromEntities = 1024
        };
        try
        {
            using var ms = new MemoryStream(bytes, writable: false);
            using var xr = XmlReader.Create(ms, settings);
            return XDocument.Load(xr, LoadOptions.None);
        }
        catch
        {
            // Fallback para codificaciones declaradas no registradas (p. ej. windows-1251)
            try
            {
                Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
                using var ms = new MemoryStream(bytes, writable: false);
                using var xr = XmlReader.Create(ms, settings);
                return XDocument.Load(xr, LoadOptions.None);
            }
            catch
            {
                try
                {
                    var text = Encoding.UTF8.GetString(bytes);
                    text = XmlEncodingAttrRegex().Replace(text, "");
                    using var sr = new StringReader(text);
                    using var xr = XmlReader.Create(sr, settings);
                    return XDocument.Load(xr, LoadOptions.None);
                }
                catch
                {
                    return null;
                }
            }
        }
    }

    private static (ComicMetadata Metadata, string? CoverId, string? Language) ParseMetadata(XElement root, string fallbackTitle)
    {
        var desc = root.Elements().FirstOrDefault(e => e.Name.LocalName == "description");
        var titleInfo = desc?.Elements().FirstOrDefault(e => e.Name.LocalName == "title-info");
        var publishInfo = desc?.Elements().FirstOrDefault(e => e.Name.LocalName == "publish-info");

        string? title = titleInfo?.Elements().FirstOrDefault(e => e.Name.LocalName == "book-title")?.Value.Trim();
        string? lang = titleInfo?.Elements().FirstOrDefault(e => e.Name.LocalName == "lang")?.Value.Trim();
        if (string.IsNullOrWhiteSpace(lang)) lang = null;
        var authors = titleInfo?.Elements()
            .Where(e => e.Name.LocalName == "author")
            .Select(a =>
            {
                var parts = new[]
                {
                    a.Elements().FirstOrDefault(x => x.Name.LocalName == "first-name")?.Value.Trim(),
                    a.Elements().FirstOrDefault(x => x.Name.LocalName == "middle-name")?.Value.Trim(),
                    a.Elements().FirstOrDefault(x => x.Name.LocalName == "last-name")?.Value.Trim()
                }.Where(p => !string.IsNullOrEmpty(p));
                var full = string.Join(" ", parts);
                if (string.IsNullOrEmpty(full))
                    full = a.Elements().FirstOrDefault(x => x.Name.LocalName == "nickname")?.Value.Trim() ?? "";
                return full;
            })
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .ToList();

        string? publisher = publishInfo?.Elements().FirstOrDefault(e => e.Name.LocalName == "publisher")?.Value.Trim();
        int? year = null;
        var yearText = publishInfo?.Elements().FirstOrDefault(e => e.Name.LocalName == "year")?.Value.Trim()
                       ?? titleInfo?.Elements().FirstOrDefault(e => e.Name.LocalName == "date")?.Value.Trim();
        if (!string.IsNullOrWhiteSpace(yearText) && yearText.Length >= 4 && int.TryParse(yearText[..4], out int y))
            year = y;

        var annotation = titleInfo?.Elements().FirstOrDefault(e => e.Name.LocalName == "annotation");
        string? summary = annotation is not null ? NormalizeWhitespace(annotation.Value) : null;

        var coverImg = titleInfo?.Elements().FirstOrDefault(e => e.Name.LocalName == "coverpage")?
            .Descendants().FirstOrDefault(e => e.Name.LocalName == "image");
        string? coverHref = GetHrefAttribute(coverImg);

        var metadata = new ComicMetadata
        {
            Title = !string.IsNullOrWhiteSpace(title) ? title : fallbackTitle,
            Writer = authors is { Count: > 0 } ? string.Join(", ", authors) : null,
            Publisher = publisher,
            Year = year,
            Summary = summary
        };

        return (metadata, coverHref, lang);
    }

    private static void AddIdAnchor(XElement el, List<string>? pendingAnchors)
    {
        if (pendingAnchors is null) return;
        string? id = (string?)el.Attribute("id");
        if (!string.IsNullOrWhiteSpace(id) && !pendingAnchors.Contains(id.Trim(), StringComparer.OrdinalIgnoreCase))
            pendingAnchors.Add(id.Trim());
    }

    private static IReadOnlyList<string>? ConsumeAnchors(List<string>? pendingAnchors)
    {
        if (pendingAnchors is not { Count: > 0 }) return null;
        var arr = pendingAnchors.ToArray();
        pendingAnchors.Clear();
        return arr;
    }

    private static string? ExtractSectionTitle(XElement sectionOrBody)
    {
        var titleEl = sectionOrBody.Elements().FirstOrDefault(e => e.Name.LocalName == "title");
        if (titleEl is null) return null;
        var text = NormalizeWhitespace(string.Join(" ", titleEl.Elements().Select(e => e.Value)));
        if (string.IsNullOrWhiteSpace(text))
            text = NormalizeWhitespace(titleEl.Value);
        return string.IsNullOrWhiteSpace(text) ? null : text;
    }

    private static void ParseSection(
        XElement sec,
        List<EpubContentBlock> blocks,
        int headingLevel,
        EpubTocItem? parentToc,
        int chapterIndex,
        List<string>? pendingAnchors = null)
    {
        pendingAnchors ??= [];
        AddIdAnchor(sec, pendingAnchors);
        foreach (var child in sec.Elements())
        {
            if (child.Name.LocalName == "section")
            {
                string? subTitle = ExtractSectionTitle(child);
                EpubTocItem? subToc = null;
                if (!string.IsNullOrWhiteSpace(subTitle) && parentToc is not null)
                {
                    subToc = new EpubTocItem(subTitle, $"fb2://chapter/{chapterIndex}", chapterIndex);
                    parentToc.Children.Add(subToc);
                }
                ParseSection(child, blocks, Math.Min(3, headingLevel + 1), subToc ?? parentToc, chapterIndex, pendingAnchors);
            }
            else
            {
                ParseElementBlocks(child, blocks, headingLevel, pendingAnchors);
            }
        }
    }

    private static void ParseElementBlocks(
        XElement el,
        List<EpubContentBlock> blocks,
        int headingLevel,
        List<string>? pendingAnchors = null)
    {
        pendingAnchors ??= [];
        AddIdAnchor(el, pendingAnchors);

        switch (el.Name.LocalName)
        {
            case "title":
            {
                var kind = headingLevel switch
                {
                    <= 1 => EpubBlockKind.Heading1,
                    2 => EpubBlockKind.Heading2,
                    _ => EpubBlockKind.Heading3
                };
                var text = NormalizeWhitespace(string.Join(" ", el.Elements().Select(e => e.Value)));
                if (string.IsNullOrWhiteSpace(text))
                    text = NormalizeWhitespace(el.Value);
                if (!string.IsNullOrWhiteSpace(text))
                    blocks.Add(new EpubContentBlock(kind, [new EpubInlineSpan(text, Bold: true)], AnchorIds: ConsumeAnchors(pendingAnchors)));
                break;
            }

            case "subtitle":
            {
                var inlines = CollectInlines(el);
                if (inlines.Count > 0)
                    blocks.Add(new EpubContentBlock(EpubBlockKind.Heading3, inlines, AnchorIds: ConsumeAnchors(pendingAnchors)));
                break;
            }

            case "p":
            {
                var inlines = CollectInlines(el);
                if (inlines.Count > 0)
                    blocks.Add(new EpubContentBlock(EpubBlockKind.Paragraph, inlines, AnchorIds: ConsumeAnchors(pendingAnchors)));
                foreach (var img in el.Descendants().Where(d => d.Name.LocalName == "image"))
                    TryAddImage(img, blocks, pendingAnchors);
                break;
            }

            case "epigraph":
            case "cite":
            {
                foreach (var child in el.Elements())
                {
                    AddIdAnchor(child, pendingAnchors);
                    if (child.Name.LocalName is "p" or "text-author" or "subtitle")
                    {
                        var inlines = CollectInlines(child);
                        if (inlines.Count > 0)
                            blocks.Add(new EpubContentBlock(EpubBlockKind.Quote, inlines, AnchorIds: ConsumeAnchors(pendingAnchors)));
                    }
                    else if (child.Name.LocalName == "poem")
                    {
                        ParsePoem(child, blocks, pendingAnchors);
                    }
                    else if (child.Name.LocalName == "table")
                    {
                        ParseFb2Table(child, blocks, pendingAnchors);
                    }
                    else if (child.Name.LocalName == "empty-line" && blocks.Count > 0 && blocks[^1].Kind != EpubBlockKind.Divider)
                    {
                        blocks.Add(new EpubContentBlock(EpubBlockKind.Divider, []));
                    }
                }
                break;
            }

            case "poem":
                ParsePoem(el, blocks, pendingAnchors);
                break;

            case "table":
                ParseFb2Table(el, blocks, pendingAnchors);
                break;

            case "text-author":
            {
                var inlines = CollectInlines(el);
                if (inlines.Count > 0)
                    blocks.Add(new EpubContentBlock(EpubBlockKind.Quote, inlines, AnchorIds: ConsumeAnchors(pendingAnchors)));
                break;
            }

            case "empty-line":
                if (blocks.Count > 0 && blocks[^1].Kind != EpubBlockKind.Divider)
                    blocks.Add(new EpubContentBlock(EpubBlockKind.Divider, []));
                break;

            case "image":
                TryAddImage(el, blocks, pendingAnchors);
                break;
        }
    }

    private static void ParsePoem(XElement poem, List<EpubContentBlock> blocks, List<string>? pendingAnchors = null)
    {
        AddIdAnchor(poem, pendingAnchors);
        foreach (var child in poem.Elements())
        {
            string name = child.Name.LocalName;
            AddIdAnchor(child, pendingAnchors);
            if (name == "title")
            {
                var text = NormalizeWhitespace(string.Join(" ", child.Elements().Select(e => e.Value)));
                if (string.IsNullOrWhiteSpace(text))
                    text = NormalizeWhitespace(child.Value);
                if (!string.IsNullOrWhiteSpace(text))
                    blocks.Add(new EpubContentBlock(EpubBlockKind.Heading3, [new EpubInlineSpan(text, Bold: true)], AnchorIds: ConsumeAnchors(pendingAnchors)));
            }
            else if (name == "epigraph")
            {
                foreach (var ec in child.Elements())
                {
                    if (ec.Name.LocalName is "p" or "text-author")
                    {
                        var ei = CollectInlines(ec);
                        if (ei.Count > 0)
                            blocks.Add(new EpubContentBlock(EpubBlockKind.Quote, ei, AnchorIds: ConsumeAnchors(pendingAnchors)));
                    }
                }
            }
            else if (name == "stanza")
            {
                foreach (var sc in child.Elements())
                {
                    if (sc.Name.LocalName is "title" or "subtitle")
                    {
                        var si = CollectInlines(sc);
                        if (si.Count > 0)
                            blocks.Add(new EpubContentBlock(EpubBlockKind.Heading3, si, AnchorIds: ConsumeAnchors(pendingAnchors)));
                    }
                }

                var stanzaInlines = new List<EpubInlineSpan>();
                var verses = child.Elements().Where(e => e.Name.LocalName == "v").ToList();
                for (int i = 0; i < verses.Count; i++)
                {
                    AddIdAnchor(verses[i], pendingAnchors);
                    var vInlines = CollectInlines(verses[i]);
                    if (vInlines.Count > 0)
                    {
                        if (stanzaInlines.Count > 0)
                            stanzaInlines.Add(new EpubInlineSpan("\n", Italic: true));
                        stanzaInlines.AddRange(vInlines);
                    }
                }
                if (stanzaInlines.Count > 0)
                    blocks.Add(new EpubContentBlock(EpubBlockKind.Quote, stanzaInlines, AnchorIds: ConsumeAnchors(pendingAnchors)));
            }
            else if (name is "text-author" or "date")
            {
                var inlines = CollectInlines(child);
                if (inlines.Count > 0)
                    blocks.Add(new EpubContentBlock(EpubBlockKind.Quote, inlines, AnchorIds: ConsumeAnchors(pendingAnchors)));
            }
        }
    }

    private static void ParseFb2Table(XElement tableEl, List<EpubContentBlock> blocks, List<string>? pendingAnchors = null)
    {
        AddIdAnchor(tableEl, pendingAnchors);
        var rows = new List<EpubTableRow>();
        foreach (var tr in tableEl.Elements().Where(e => e.Name.LocalName == "tr"))
        {
            var cells = new List<EpubTableCell>();
            bool isHeaderRow = false;
            foreach (var cell in tr.Elements().Where(e => e.Name.LocalName is "th" or "td"))
            {
                if (cell.Name.LocalName == "th") isHeaderRow = true;
                var alignAttr = ((string?)cell.Attribute("align") ?? "").Trim().ToLowerInvariant();
                var align = alignAttr switch
                {
                    "center" => EpubTableAlignment.Center,
                    "right" => EpubTableAlignment.Right,
                    _ => EpubTableAlignment.Left
                };
                cells.Add(new EpubTableCell(CollectInlines(cell), align));
            }
            if (cells.Count > 0)
                rows.Add(new EpubTableRow(cells, isHeaderRow));
        }

        if (rows.Count == 0) return;
        int maxCols = rows.Max(r => r.Cells.Count);
        for (int i = 0; i < rows.Count; i++)
        {
            if (rows[i].Cells.Count < maxCols)
            {
                var padded = new List<EpubTableCell>(rows[i].Cells);
                while (padded.Count < maxCols)
                    padded.Add(new EpubTableCell([]));
                rows[i] = rows[i] with { Cells = padded };
            }
        }
        blocks.Add(new EpubContentBlock(EpubBlockKind.Table, [], TableRows: rows, AnchorIds: ConsumeAnchors(pendingAnchors)));
    }

    private static void TryAddImage(XElement imgEl, List<EpubContentBlock> blocks, List<string>? pendingAnchors = null)
    {
        var href = GetHrefAttribute(imgEl);
        if (string.IsNullOrWhiteSpace(href)) return;
        var id = href.Trim().TrimStart('#');
        if (string.IsNullOrEmpty(id)) return;
        string? alt = (string?)imgEl.Attribute("alt");
        blocks.Add(new EpubContentBlock(EpubBlockKind.Image, [], id, alt, AnchorIds: ConsumeAnchors(pendingAnchors)));
    }

    private static string? GetHrefAttribute(XElement? el)
    {
        if (el is null) return null;
        return el.Attributes().FirstOrDefault(a => a.Name.LocalName == "href")?.Value;
    }

    private static List<EpubInlineSpan> CollectInlines(XElement root)
    {
        var list = new List<EpubInlineSpan>();
        WalkInlines(root, false, false, false, false, null, false, false, list);
        if (list.Count > 0)
            list[0] = list[0] with { Text = list[0].Text.TrimStart() };
        if (list.Count > 0)
            list[^1] = list[^1] with { Text = list[^1].Text.TrimEnd() };
        return list.Where(s => !string.IsNullOrEmpty(s.Text)).ToList();
    }

    private static void WalkInlines(
        XElement el,
        bool bold,
        bool italic,
        bool code,
        bool underline,
        string? linkHref,
        bool isFootnoteRef,
        bool isSuperscript,
        List<EpubInlineSpan> list)
    {
        foreach (var node in el.Nodes())
        {
            if (node is XText txt)
            {
                var norm = SpaceRegex().Replace(txt.Value, " ");
                if (!string.IsNullOrEmpty(norm))
                    list.Add(new EpubInlineSpan(norm, bold, italic, code, underline, LinkHref: linkHref, IsFootnoteRef: isFootnoteRef, IsSuperscript: isSuperscript));
            }
            else if (node is XElement child)
            {
                string tag = child.Name.LocalName.ToLowerInvariant();
                if (tag == "image") continue;
                bool b = bold || tag is "strong" or "b";
                bool i = italic || tag is "emphasis" or "i" or "em";
                bool c = code || tag is "code";
                bool u = underline || tag is "a";
                bool sup = isSuperscript || tag is "sup";
                string? href = linkHref;
                bool noteRef = isFootnoteRef;
                if (tag == "a")
                {
                    var rawHref = GetHrefAttribute(child);
                    if (!string.IsNullOrWhiteSpace(rawHref))
                        href = rawHref.Trim();
                    string? aType = (string?)child.Attribute("type");
                    if (string.Equals(aType, "note", StringComparison.OrdinalIgnoreCase))
                        noteRef = true;
                }
                WalkInlines(child, b, i, c, u, href, noteRef, sup, list);
            }
        }
    }

    private static List<EpubContentBlock> TrimDividers(List<EpubContentBlock> blocks)
    {
        while (blocks.Count > 0 && blocks[0].Kind == EpubBlockKind.Divider)
            blocks.RemoveAt(0);
        while (blocks.Count > 0 && blocks[^1].Kind == EpubBlockKind.Divider)
            blocks.RemoveAt(blocks.Count - 1);
        return blocks;
    }

    private static string GetBaseFileName(string filePath)
    {
        if (filePath.EndsWith(".fb2.zip", StringComparison.OrdinalIgnoreCase))
            return Path.GetFileName(filePath)[..^".fb2.zip".Length];
        return Path.GetFileNameWithoutExtension(filePath);
    }

    private static string NormalizeWhitespace(string text)
        => SpaceRegex().Replace(text, " ").Trim();

    [GeneratedRegex(@"\s+")]
    private static partial Regex SpaceRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRegex();

    [GeneratedRegex(@"encoding\s*=\s*[""'][^""']*[""']", RegexOptions.IgnoreCase)]
    private static partial Regex XmlEncodingAttrRegex();
}
