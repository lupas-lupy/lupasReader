using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using LupasReader.Models;

namespace LupasReader.Services.Epub;

public static partial class Fb2Parser
{
    public static EpubBook Open(string filePath)
    {
        var xmlBytes = ReadFb2Bytes(filePath);
        var doc = LoadXml(xmlBytes)
            ?? throw new InvalidDataException("No se pudo leer el contenido XML del archivo FB2.");

        var root = doc.Root
            ?? throw new InvalidDataException("El archivo FB2 está vacío.");

        // 1. Recursos binarios (portada e ilustraciones en Base64)
        var binaries = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var bin in root.Elements().Where(e => e.Name.LocalName == "binary"))
        {
            var id = ((string?)bin.Attribute("id") ?? "").TrimStart('#').Trim();
            if (string.IsNullOrEmpty(id)) continue;
            try
            {
                var cleanB64 = WhitespaceRegex().Replace(bin.Value, "");
                if (!string.IsNullOrEmpty(cleanB64))
                    binaries[id] = Convert.FromBase64String(cleanB64);
            }
            catch
            {
                // Ignorar binarios malformados
            }
        }

        // 2. Metadatos
        var fallbackTitle = GetBaseFileName(filePath);
        var (metadata, coverId) = ParseMetadata(root, fallbackTitle);
        byte[]? coverBytes = null;
        if (!string.IsNullOrEmpty(coverId))
            binaries.TryGetValue(coverId.TrimStart('#'), out coverBytes);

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
                ParseElementBlocks(child, introBlocks, headingLevel: 1, subToc: null, chapterIndex: 0);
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

                ParseSection(sec, blocks, headingLevel: 1, parentToc: tocItem, chapterIndex: chIdx);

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

                foreach (var child in extraBody.Elements())
                {
                    if (child.Name.LocalName == "section")
                        ParseSection(child, blocks, headingLevel: 2, parentToc: tocItem, chapterIndex: chIdx);
                    else
                        ParseElementBlocks(child, blocks, headingLevel: 1, subToc: tocItem, chapterIndex: chIdx);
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
            resourceResolver: id =>
            {
                var key = id.Trim().TrimStart('#');
                return binaries.TryGetValue(key, out var bytes) ? bytes : null;
            });
    }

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
            using var ms = new MemoryStream((int)Math.Max(1024, entry.Length));
            s.CopyTo(ms);
            return ms.ToArray();
        }

        return File.ReadAllBytes(filePath);
    }

    private static XDocument? LoadXml(byte[] bytes)
    {
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore };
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

    private static (ComicMetadata Metadata, string? CoverId) ParseMetadata(XElement root, string fallbackTitle)
    {
        var desc = root.Elements().FirstOrDefault(e => e.Name.LocalName == "description");
        var titleInfo = desc?.Elements().FirstOrDefault(e => e.Name.LocalName == "title-info");
        var publishInfo = desc?.Elements().FirstOrDefault(e => e.Name.LocalName == "publish-info");

        string? title = titleInfo?.Elements().FirstOrDefault(e => e.Name.LocalName == "book-title")?.Value.Trim();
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

        return (metadata, coverHref);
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
        int chapterIndex)
    {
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
                ParseSection(child, blocks, Math.Min(3, headingLevel + 1), subToc ?? parentToc, chapterIndex);
            }
            else
            {
                ParseElementBlocks(child, blocks, headingLevel, parentToc, chapterIndex);
            }
        }
    }

    private static void ParseElementBlocks(
        XElement el,
        List<EpubContentBlock> blocks,
        int headingLevel,
        EpubTocItem? subToc,
        int chapterIndex)
    {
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
                    blocks.Add(new EpubContentBlock(kind, [new EpubInlineSpan(text, Bold: true)]));
                break;
            }

            case "subtitle":
            {
                var inlines = CollectInlines(el);
                if (inlines.Count > 0)
                    blocks.Add(new EpubContentBlock(EpubBlockKind.Heading3, inlines));
                break;
            }

            case "p":
            {
                var inlines = CollectInlines(el);
                if (inlines.Count > 0)
                    blocks.Add(new EpubContentBlock(EpubBlockKind.Paragraph, inlines));
                foreach (var img in el.Descendants().Where(d => d.Name.LocalName == "image"))
                    TryAddImage(img, blocks);
                break;
            }

            case "epigraph":
            case "cite":
            {
                foreach (var child in el.Elements())
                {
                    if (child.Name.LocalName == "p" || child.Name.LocalName == "text-author")
                    {
                        var inlines = CollectInlines(child);
                        if (inlines.Count > 0)
                            blocks.Add(new EpubContentBlock(EpubBlockKind.Quote, inlines));
                    }
                    else if (child.Name.LocalName == "poem")
                    {
                        ParsePoem(child, blocks);
                    }
                }
                break;
            }

            case "poem":
                ParsePoem(el, blocks);
                break;

            case "text-author":
            {
                var inlines = CollectInlines(el);
                if (inlines.Count > 0)
                    blocks.Add(new EpubContentBlock(EpubBlockKind.Quote, inlines));
                break;
            }

            case "empty-line":
                if (blocks.Count > 0 && blocks[^1].Kind != EpubBlockKind.Divider)
                    blocks.Add(new EpubContentBlock(EpubBlockKind.Divider, []));
                break;

            case "image":
                TryAddImage(el, blocks);
                break;
        }
    }

    private static void ParsePoem(XElement poem, List<EpubContentBlock> blocks)
    {
        foreach (var stanza in poem.Elements().Where(e => e.Name.LocalName == "stanza"))
        {
            var stanzaInlines = new List<EpubInlineSpan>();
            var verses = stanza.Elements().Where(e => e.Name.LocalName == "v").ToList();
            for (int i = 0; i < verses.Count; i++)
            {
                var vInlines = CollectInlines(verses[i]);
                if (vInlines.Count > 0)
                {
                    if (stanzaInlines.Count > 0)
                        stanzaInlines.Add(new EpubInlineSpan("\n", Italic: true));
                    stanzaInlines.AddRange(vInlines);
                }
            }
            if (stanzaInlines.Count > 0)
                blocks.Add(new EpubContentBlock(EpubBlockKind.Quote, stanzaInlines));
        }
    }

    private static void TryAddImage(XElement imgEl, List<EpubContentBlock> blocks)
    {
        var href = GetHrefAttribute(imgEl);
        if (string.IsNullOrWhiteSpace(href)) return;
        var id = href.Trim().TrimStart('#');
        if (string.IsNullOrEmpty(id)) return;
        string? alt = (string?)imgEl.Attribute("alt");
        blocks.Add(new EpubContentBlock(EpubBlockKind.Image, [], id, alt));
    }

    private static string? GetHrefAttribute(XElement? el)
    {
        if (el is null) return null;
        return el.Attributes().FirstOrDefault(a => a.Name.LocalName == "href")?.Value;
    }

    private static List<EpubInlineSpan> CollectInlines(XElement root)
    {
        var list = new List<EpubInlineSpan>();
        WalkInlines(root, false, false, false, false, list);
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
        List<EpubInlineSpan> list)
    {
        foreach (var node in el.Nodes())
        {
            if (node is XText txt)
            {
                var norm = SpaceRegex().Replace(txt.Value, " ");
                if (!string.IsNullOrEmpty(norm))
                    list.Add(new EpubInlineSpan(norm, bold, italic, code, underline));
            }
            else if (node is XElement child)
            {
                string tag = child.Name.LocalName.ToLowerInvariant();
                if (tag == "image") continue;
                bool b = bold || tag is "strong" or "b";
                bool i = italic || tag is "emphasis" or "i" or "em";
                bool c = code || tag is "code";
                bool u = underline || tag is "a";
                WalkInlines(child, b, i, c, u, list);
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
