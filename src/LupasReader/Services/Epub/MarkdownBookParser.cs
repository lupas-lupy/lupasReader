using System.Text;
using System.Net;
using System.Text.RegularExpressions;
using LupasReader.Models;

namespace LupasReader.Services.Epub;

public static partial class MarkdownBookParser
{
    public static EpubBook Open(string filePath)
    {
        var fi = new FileInfo(filePath);
        if (fi.Length > TextBookParser.MaxTextFileBytes)
            throw new InvalidDataException($"El archivo Markdown excede el tamaño máximo permitido ({TextBookParser.MaxTextFileBytes / (1024 * 1024)} MB).");

        string raw = TextBookParser.DecodeTextBytes(File.ReadAllBytes(filePath));

        raw = raw.Replace("\r\n", "\n").Replace('\r', '\n');
        var lines = raw.Split('\n');

        string fallbackTitle = Path.GetFileNameWithoutExtension(filePath);
        string? docTitle = null;

        // Parsear todo el documento en elementos intermedios con su nivel de encabezado
        var blocksWithLevel = new List<(EpubContentBlock Block, int HeadingLevel, string? HeadingText)>();
        ParseLines(lines, blocksWithLevel, ref docTitle);

        int h1Count = blocksWithLevel.Count(x => x.HeadingLevel == 1);
        int h2Count = blocksWithLevel.Count(x => x.HeadingLevel == 2);
        int splitLevel = h1Count >= 2 ? 1 : (h1Count <= 1 && h2Count >= 2 ? 2 : 0);

        var chapters = new List<EpubChapterInfo>();
        var toc = new List<EpubTocItem>();
        var chapterBlocks = new List<IReadOnlyList<EpubContentBlock>>();

        if (splitLevel == 0)
        {
            string title = docTitle ?? fallbackTitle;
            var allBlocks = blocksWithLevel.Select(x => x.Block).ToList();
            chapters.Add(new EpubChapterInfo(0, "md-ch-0", "md://chapter/0", title));
            var rootToc = new EpubTocItem(title, "md://chapter/0", 0);
            foreach (var item in blocksWithLevel.Where(x => x.HeadingLevel is 2 or 3 && !string.IsNullOrWhiteSpace(x.HeadingText)))
                rootToc.Children.Add(new EpubTocItem(item.HeadingText!, "md://chapter/0", 0));
            toc.Add(rootToc);
            chapterBlocks.Add(allBlocks);
        }
        else
        {
            var currentBlocks = new List<EpubContentBlock>();
            string currentTitle = splitLevel == 1 ? fallbackTitle : (docTitle ?? fallbackTitle);
            EpubTocItem? currentToc = null;

            void FlushChapter()
            {
                if (currentBlocks.Count == 0) return;
                int chIdx = chapters.Count;
                chapters.Add(new EpubChapterInfo(chIdx, $"md-ch-{chIdx}", $"md://chapter/{chIdx}", currentTitle));
                if (currentToc is null)
                    currentToc = new EpubTocItem(currentTitle, $"md://chapter/{chIdx}", chIdx);
                toc.Add(currentToc);
                chapterBlocks.Add(currentBlocks.ToList());
                currentBlocks.Clear();
                currentToc = null;
            }

            foreach (var (block, level, hText) in blocksWithLevel)
            {
                if (level == splitLevel && !string.IsNullOrWhiteSpace(hText))
                {
                    FlushChapter();
                    currentTitle = hText!;
                    int nextIdx = chapters.Count;
                    currentToc = new EpubTocItem(currentTitle, $"md://chapter/{nextIdx}", nextIdx);
                    currentBlocks.Add(block);
                }
                else
                {
                    if (level > splitLevel && !string.IsNullOrWhiteSpace(hText))
                    {
                        int curIdx = chapters.Count;
                        currentToc ??= new EpubTocItem(currentTitle, $"md://chapter/{curIdx}", curIdx);
                        currentToc.Children.Add(new EpubTocItem(hText!, $"md://chapter/{curIdx}", curIdx));
                    }
                    currentBlocks.Add(block);
                }
            }

            FlushChapter();
        }

        if (chapters.Count == 0)
        {
            chapters.Add(new EpubChapterInfo(0, "md-ch-0", "md://chapter/0", fallbackTitle));
            toc.Add(new EpubTocItem(fallbackTitle, "md://chapter/0", 0));
            chapterBlocks.Add([]);
        }

        string bookTitle = !string.IsNullOrWhiteSpace(docTitle) ? docTitle! : fallbackTitle;
        var metadata = new ComicMetadata { Title = bookTitle };
        string baseDir = Path.GetDirectoryName(filePath) ?? "";

        return EpubBook.CreatePrebuilt(
            filePath,
            bookTitle,
            metadata,
            coverBytes: null,
            chapters,
            toc,
            chapterBlocks,
            resourceResolver: relPath => ResolveLocalImage(baseDir, relPath));
    }

    private static void ParseLines(
        string[] lines,
        List<(EpubContentBlock Block, int HeadingLevel, string? HeadingText)> output,
        ref string? docTitle)
    {
        var paraBuf = new List<string>();

        void FlushParagraph()
        {
            if (paraBuf.Count == 0) return;
            var joined = string.Join(" ", paraBuf.Select(l => l.Trim())).Trim();
            paraBuf.Clear();
            if (string.IsNullOrWhiteSpace(joined)) return;
            output.Add((new EpubContentBlock(EpubBlockKind.Paragraph, ParseInlines(joined)), 0, null));
        }

        int i = 0;
        while (i < lines.Length)
        {
            string line = lines[i];
            string trimmed = line.Trim();

            if (string.IsNullOrWhiteSpace(trimmed))
            {
                FlushParagraph();
                i++;
                continue;
            }

            // Comentarios HTML (<!-- ... -->)
            if (trimmed.StartsWith("<!--", StringComparison.Ordinal))
            {
                FlushParagraph();
                if (!trimmed.Contains("-->", StringComparison.Ordinal))
                {
                    i++;
                    while (i < lines.Length && !lines[i].Contains("-->", StringComparison.Ordinal))
                        i++;
                }
                i++;
                continue;
            }

            // Bloque HTML (<tag>...</tag>, <hr>, <img ...>, <style>/<script>)
            var htmlStart = HtmlBlockStartRegex().Match(trimmed);
            if (htmlStart.Success)
            {
                string tag = htmlStart.Groups["tag"].Value.ToLowerInvariant();
                if (IsHtmlBlockTag(tag))
                {
                    FlushParagraph();
                    int nextIdx = ConsumeHtmlBlock(lines, i, tag, output, ref docTitle);
                    i = nextIdx;
                    continue;
                }
            }

            // Bloque de código vallado (``` o ~~~)
            if (trimmed.StartsWith("```", StringComparison.Ordinal) || trimmed.StartsWith("~~~", StringComparison.Ordinal))
            {
                FlushParagraph();
                string fence = trimmed[..3];
                var codeLines = new List<string>();
                i++;
                while (i < lines.Length && !lines[i].TrimStart().StartsWith(fence, StringComparison.Ordinal))
                {
                    codeLines.Add(lines[i]);
                    i++;
                }
                if (i < lines.Length) i++;
                var codeText = string.Join("\n", codeLines);
                if (!string.IsNullOrEmpty(codeText))
                    output.Add((new EpubContentBlock(EpubBlockKind.Quote, [new EpubInlineSpan(codeText, Code: true)]), 0, null));
                continue;
            }

            // Encabezado ATX (# .. ######)
            var atx = AtxHeadingRegex().Match(trimmed);
            if (atx.Success)
            {
                FlushParagraph();
                int level = atx.Groups[1].Value.Length;
                string rawHeading = Regex.Replace(atx.Groups[2].Value.Trim(), @"\s+#+\s*$", "").Trim();
                string hText = StripInlineMarkers(rawHeading);
                docTitle ??= level == 1 ? hText : null;
                var kind = level == 1 ? EpubBlockKind.Heading1 : level == 2 ? EpubBlockKind.Heading2 : EpubBlockKind.Heading3;
                output.Add((new EpubContentBlock(kind, ParseInlines(atx.Groups[2].Value.Trim())), level, hText));
                i++;
                continue;
            }

            // Encabezado Setext (=== o --- en la línea siguiente)
            if (i + 1 < lines.Length)
            {
                string nextTrimmed = lines[i + 1].Trim();
                if (SetextH1Regex().IsMatch(nextTrimmed))
                {
                    FlushParagraph();
                    string hText = StripInlineMarkers(trimmed);
                    docTitle ??= hText;
                    output.Add((new EpubContentBlock(EpubBlockKind.Heading1, ParseInlines(trimmed)), 1, hText));
                    i += 2;
                    continue;
                }
                if (SetextH2Regex().IsMatch(nextTrimmed) && paraBuf.Count == 0)
                {
                    FlushParagraph();
                    string hText = StripInlineMarkers(trimmed);
                    output.Add((new EpubContentBlock(EpubBlockKind.Heading2, ParseInlines(trimmed)), 2, hText));
                    i += 2;
                    continue;
                }
            }

            // Regla horizontal (---, ***, ___)
            if (HrRegex().IsMatch(trimmed))
            {
                FlushParagraph();
                output.Add((new EpubContentBlock(EpubBlockKind.Divider, []), 0, null));
                i++;
                continue;
            }

            // Imagen independiente ![alt](ruta)
            var imgMatch = StandaloneImageRegex().Match(trimmed);
            if (imgMatch.Success)
            {
                FlushParagraph();
                string alt = imgMatch.Groups["alt"].Value.Trim();
                string src = imgMatch.Groups["src"].Value.Trim();
                if (!string.IsNullOrEmpty(src) && !src.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !src.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                    output.Add((new EpubContentBlock(EpubBlockKind.Image, [], src, string.IsNullOrEmpty(alt) ? null : alt), 0, null));
                i++;
                continue;
            }

            // Citas (> ...)
            if (trimmed.StartsWith('>'))
            {
                FlushParagraph();
                var quoteLines = new List<string>();
                while (i < lines.Length && lines[i].TrimStart().StartsWith('>'))
                {
                    quoteLines.Add(lines[i].TrimStart()[1..].TrimStart());
                    i++;
                }
                string quoteText = string.Join(" ", quoteLines).Trim();
                if (!string.IsNullOrWhiteSpace(quoteText))
                    output.Add((new EpubContentBlock(EpubBlockKind.Quote, ParseInlines(quoteText)), 0, null));
                continue;
            }

            // Listas (-, *, +, 1.)
            var listMatch = ListItemRegex().Match(line);
            if (listMatch.Success)
            {
                FlushParagraph();
                string itemText = listMatch.Groups["text"].Value.Trim();
                if (!string.IsNullOrWhiteSpace(itemText))
                    output.Add((new EpubContentBlock(EpubBlockKind.ListItem, ParseInlines(itemText)), 0, null));
                i++;
                continue;
            }

            // Tablas Markdown (GFM): cabecera con '|' + fila separadora '|---|---|'
            if (i + 1 < lines.Length &&
                trimmed.Contains('|') &&
                TryParseTableSeparator(lines[i + 1], out var alignments))
            {
                var headerRawCells = SplitTableCells(trimmed);
                if (headerRawCells.Count > 0 && (headerRawCells.Count == alignments.Count || alignments.Count > 1))
                {
                    FlushParagraph();
                    int colCount = Math.Max(headerRawCells.Count, alignments.Count);
                    var tableRows = new List<EpubTableRow>();
                    tableRows.Add(BuildTableRow(headerRawCells, alignments, colCount, isHeader: true));

                    i += 2;
                    while (i < lines.Length)
                    {
                        string rowTrimmed = lines[i].Trim();
                        if (string.IsNullOrWhiteSpace(rowTrimmed) || !rowTrimmed.Contains('|'))
                            break;
                        if (rowTrimmed.StartsWith("```", StringComparison.Ordinal) ||
                            rowTrimmed.StartsWith("~~~", StringComparison.Ordinal) ||
                            AtxHeadingRegex().IsMatch(rowTrimmed) ||
                            HrRegex().IsMatch(rowTrimmed) ||
                            rowTrimmed.StartsWith('>'))
                            break;

                        var rowCells = SplitTableCells(rowTrimmed);
                        tableRows.Add(BuildTableRow(rowCells, alignments, colCount, isHeader: false));
                        i++;
                    }

                    output.Add((new EpubContentBlock(EpubBlockKind.Table, [], TableRows: tableRows), 0, null));
                    continue;
                }
            }

            paraBuf.Add(line);
            i++;
        }

        FlushParagraph();
    }

    private static EpubTableRow BuildTableRow(
        IReadOnlyList<string> rawCells,
        IReadOnlyList<EpubTableAlignment> alignments,
        int colCount,
        bool isHeader)
    {
        var cells = new List<EpubTableCell>(colCount);
        for (int c = 0; c < colCount; c++)
        {
            string cellText = c < rawCells.Count ? rawCells[c] : "";
            var align = c < alignments.Count ? alignments[c] : EpubTableAlignment.Left;
            cells.Add(new EpubTableCell(ParseInlines(cellText), align));
        }
        return new EpubTableRow(cells, isHeader);
    }

    private static bool TryParseTableSeparator(string line, out List<EpubTableAlignment> alignments)
    {
        alignments = new List<EpubTableAlignment>();
        string trimmed = line.Trim();
        if (!trimmed.Contains('-') || !trimmed.Contains('|'))
            return false;

        var raw = SplitTableCells(trimmed);
        if (raw.Count == 0) return false;

        foreach (var cell in raw)
        {
            string s = cell.Trim();
            if (s.Length == 0) return false;

            bool leftColon = s.StartsWith(':');
            bool rightColon = s.EndsWith(':');
            int start = leftColon ? 1 : 0;
            int end = rightColon ? s.Length - 1 : s.Length;
            if (end <= start) return false;

            for (int k = start; k < end; k++)
            {
                if (s[k] != '-') return false;
            }

            alignments.Add((leftColon, rightColon) switch
            {
                (true, true) => EpubTableAlignment.Center,
                (false, true) => EpubTableAlignment.Right,
                _ => EpubTableAlignment.Left
            });
        }
        return true;
    }

    private static List<string> SplitTableCells(string line)
    {
        string s = line.Trim();
        if (s.StartsWith('|')) s = s[1..];
        if (s.EndsWith('|') && (s.Length < 2 || s[^2] != '\\')) s = s[..^1];

        var cells = new List<string>();
        var sb = new System.Text.StringBuilder();
        bool inCode = false;

        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c == '\\' && i + 1 < s.Length && s[i + 1] == '|')
            {
                sb.Append('|');
                i++;
                continue;
            }
            if (c == '`')
            {
                inCode = !inCode;
                sb.Append(c);
                continue;
            }
            if (c == '|' && !inCode)
            {
                cells.Add(sb.ToString().Trim());
                sb.Clear();
                continue;
            }
            sb.Append(c);
        }
        cells.Add(sb.ToString().Trim());
        return cells;
    }

    private static readonly HashSet<string> HtmlBlockTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "p", "div", "section", "article", "header", "footer", "aside", "main", "nav",
        "h1", "h2", "h3", "h4", "h5", "h6", "table", "thead", "tbody", "tfoot",
        "ul", "ol", "blockquote", "pre", "figure", "figcaption", "details", "summary",
        "hr", "br", "img", "style", "script"
    };

    private static bool IsHtmlBlockTag(string tag) => HtmlBlockTags.Contains(tag);

    private static int ConsumeHtmlBlock(
        string[] lines,
        int startIndex,
        string tag,
        List<(EpubContentBlock Block, int HeadingLevel, string? HeadingText)> output,
        ref string? docTitle)
    {
        string firstTrimmed = lines[startIndex].Trim();

        // <style> / <script>: descartar contenido
        if (tag is "style" or "script")
        {
            string closeTag = $"</{tag}>";
            int k = startIndex;
            if (!firstTrimmed.Contains(closeTag, StringComparison.OrdinalIgnoreCase))
            {
                k++;
                while (k < lines.Length && !lines[k].Contains(closeTag, StringComparison.OrdinalIgnoreCase))
                    k++;
            }
            return Math.Min(k + 1, lines.Length);
        }

        // Etiquetas vacías en una línea (<hr>, <br>, <img ...> o autocierre />)
        bool selfClosing = tag is "hr" or "br" or "img" || firstTrimmed.EndsWith("/>", StringComparison.Ordinal);
        string closeMarker = $"</{tag}>";
        var htmlBuf = new List<string> { lines[startIndex] };
        int i = startIndex + 1;

        if (!selfClosing)
        {
            string openPrefix = $"<{tag}";
            int depth = CountTagOccurrences(firstTrimmed, openPrefix) - CountTagOccurrences(firstTrimmed, closeMarker);
            while (i < lines.Length && depth > 0)
            {
                string cur = lines[i];
                if (string.IsNullOrWhiteSpace(cur))
                    break;
                htmlBuf.Add(cur);
                depth += CountTagOccurrences(cur, openPrefix) - CountTagOccurrences(cur, closeMarker);
                i++;
            }
        }

        string rawHtml = NormalizeHtmlVoidTags(string.Join("\n", htmlBuf));
        string wrapped = $"<html><body>{rawHtml}</body></html>";
        var parsedBlocks = EpubHtmlParser.Parse(wrapped, "");
        foreach (var blk in parsedBlocks)
        {
            int level = blk.Kind switch
            {
                EpubBlockKind.Heading1 => 1,
                EpubBlockKind.Heading2 => 2,
                EpubBlockKind.Heading3 => 3,
                _ => 0
            };
            string? hText = level > 0
                ? string.Concat(blk.Inlines.Select(s => s.Text)).Trim()
                : null;
            if (level == 1 && docTitle is null && !string.IsNullOrWhiteSpace(hText))
                docTitle = hText;
            output.Add((blk, level, hText));
        }

        return i;
    }

    private static int CountTagOccurrences(string line, string token)
    {
        int count = 0;
        int idx = 0;
        while ((idx = line.IndexOf(token, idx, StringComparison.OrdinalIgnoreCase)) >= 0)
        {
            int after = idx + token.Length;
            if (token.StartsWith("</", StringComparison.Ordinal))
            {
                count++;
                idx = after;
                continue;
            }
            if (after >= line.Length || line[after] is ' ' or '\t' or '>' or '/')
            {
                int gt = line.IndexOf('>', after);
                bool isSelfClosed = gt > idx && line[gt - 1] == '/';
                if (!isSelfClosed)
                    count++;
            }
            idx = after;
        }
        return count;
    }

    private static string NormalizeHtmlVoidTags(string html)
    {
        html = HtmlVoidBrHrRegex().Replace(html, m => $"<{m.Groups[1].Value} />");
        html = HtmlVoidImgRegex().Replace(html, m => m.Value.EndsWith("/>", StringComparison.Ordinal) ? m.Value : m.Value[..^1] + " />");
        return html;
    }

    public static List<EpubInlineSpan> ParseInlines(string text)
    {
        var result = new List<EpubInlineSpan>();
        int pos = 0;

        foreach (Match m in InlineTokenRegex().Matches(text))
        {
            if (m.Index > pos)
                AppendHtmlInlineSegment(result, text[pos..m.Index], bold: false, italic: false, underline: false);

            if (m.Groups["code"].Success)
                result.Add(new EpubInlineSpan(m.Groups["code"].Value, Code: true));
            else if (m.Groups["imgAlt"].Success || m.Groups["imgSrc"].Success)
            {
                string alt = m.Groups["imgAlt"].Value;
                if (!string.IsNullOrEmpty(alt))
                    result.Add(new EpubInlineSpan(DecodeEntitiesIfAny(alt), Italic: true));
            }
            else if (m.Groups["bi"].Success)
                AppendHtmlInlineSegment(result, m.Groups["bi"].Value, bold: true, italic: true, underline: false);
            else if (m.Groups["bold"].Success)
                AppendHtmlInlineSegment(result, m.Groups["bold"].Value, bold: true, italic: false, underline: false);
            else if (m.Groups["bold2"].Success)
                AppendHtmlInlineSegment(result, m.Groups["bold2"].Value, bold: true, italic: false, underline: false);
            else if (m.Groups["italic"].Success)
                AppendHtmlInlineSegment(result, m.Groups["italic"].Value, bold: false, italic: true, underline: false);
            else if (m.Groups["italic2"].Success)
                AppendHtmlInlineSegment(result, m.Groups["italic2"].Value, bold: false, italic: true, underline: false);
            else if (m.Groups["link"].Success)
            {
                string? url = m.Groups["linkUrl"].Success ? m.Groups["linkUrl"].Value : null;
                AppendHtmlInlineSegment(result, m.Groups["link"].Value, bold: false, italic: false, underline: true, linkHref: url);
            }

            pos = m.Index + m.Length;
        }

        if (pos < text.Length)
            AppendHtmlInlineSegment(result, text[pos..], bold: false, italic: false, underline: false);

        return result.Count == 0 ? [new EpubInlineSpan(DecodeEntitiesIfAny(text))] : result;
    }

    private static void AppendHtmlInlineSegment(
        List<EpubInlineSpan> output,
        string segment,
        bool bold,
        bool italic,
        bool underline,
        string? linkHref = null)
    {
        if (string.IsNullOrEmpty(segment)) return;

        if (!segment.Contains('<'))
        {
            string decoded = DecodeEntitiesIfAny(segment);
            if (!string.IsNullOrEmpty(decoded))
                output.Add(new EpubInlineSpan(decoded, Bold: bold, Italic: italic, Underline: underline, LinkHref: linkHref));
            return;
        }

        int pos = 0;
        bool b = bold;
        bool it = italic;
        bool u = underline;
        bool c = false;
        string? activeHref = linkHref;

        foreach (Match m in InlineHtmlTagRegex().Matches(segment))
        {
            if (m.Index > pos)
            {
                string plain = DecodeEntitiesIfAny(segment[pos..m.Index]);
                if (!string.IsNullOrEmpty(plain))
                    output.Add(new EpubInlineSpan(plain, Bold: b, Italic: it, Code: c, Underline: u, LinkHref: activeHref));
            }

            bool isClosing = m.Groups["close"].Success;
            string tag = m.Groups["tag"].Value.ToLowerInvariant();
            switch (tag)
            {
                case "b":
                case "strong":
                    b = !isClosing || bold;
                    break;
                case "i":
                case "em":
                    it = !isClosing || italic;
                    break;
                case "u":
                case "ins":
                    u = !isClosing || underline;
                    break;
                case "code":
                    c = !isClosing;
                    break;
                case "a":
                    if (isClosing)
                    {
                        u = underline;
                        activeHref = linkHref;
                    }
                    else
                    {
                        u = true;
                        var hm = HtmlHrefAttrRegex().Match(m.Value);
                        if (hm.Success)
                            activeHref = DecodeEntitiesIfAny(hm.Groups[1].Success ? hm.Groups[1].Value : hm.Groups[2].Value);
                    }
                    break;
                case "br":
                    output.Add(new EpubInlineSpan("\n", Bold: b, Italic: it, Code: c, Underline: u, LinkHref: activeHref));
                    break;
            }

            pos = m.Index + m.Length;
        }

        if (pos < segment.Length)
        {
            string tail = DecodeEntitiesIfAny(segment[pos..]);
            if (!string.IsNullOrEmpty(tail))
                output.Add(new EpubInlineSpan(tail, Bold: b, Italic: it, Code: c, Underline: u, LinkHref: activeHref));
        }
    }

    private static string DecodeEntitiesIfAny(string s)
        => s.Contains('&') ? WebUtility.HtmlDecode(s) : s;

    private static string StripInlineMarkers(string text)
        => string.Concat(ParseInlines(text).Select(s => s.Text)).Trim();

    private const long MaxLocalImageBytes = 50L * 1024 * 1024;

    private static readonly HashSet<string> AllowedLocalImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".webp", ".gif", ".bmp"
    };

    internal static byte[]? ResolveLocalImage(string baseDir, string relPath)
    {
        if (string.IsNullOrWhiteSpace(baseDir) || string.IsNullOrWhiteSpace(relPath))
            return null;
        try
        {
            string decoded = EpubBook.SafeUnescapeDataString(relPath).Trim().Trim('<', '>');
            if (string.IsNullOrWhiteSpace(decoded))
                return null;

            // Reject URL schemes, UNC paths, rooted paths, and Windows drive-relative paths (e.g. "C:foo.png").
            if (decoded.Contains("://", StringComparison.Ordinal) ||
                decoded.StartsWith(@"\\", StringComparison.Ordinal) ||
                decoded.StartsWith("//", StringComparison.Ordinal) ||
                Path.IsPathRooted(decoded) ||
                (decoded.Length >= 2 && decoded[1] == ':'))
                return null;

            string baseFull = Path.GetFullPath(baseDir);
            string baseWithSep = baseFull.EndsWith(Path.DirectorySeparatorChar)
                ? baseFull
                : baseFull + Path.DirectorySeparatorChar;

            string full = Path.GetFullPath(Path.Combine(baseFull, decoded));
            var comparison = OperatingSystem.IsWindows()
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal;
            if (!full.StartsWith(baseWithSep, comparison))
                return null;

            string ext = Path.GetExtension(full);
            if (!AllowedLocalImageExtensions.Contains(ext) || !File.Exists(full))
                return null;

            var info = new FileInfo(full);
            if (info.Length <= 0 || info.Length > MaxLocalImageBytes)
                return null;

            using var fs = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var ms = new MemoryStream((int)Math.Min(info.Length, 1024 * 1024));
            byte[] buffer = new byte[81920];
            long total = 0;
            int read;
            while ((read = fs.Read(buffer, 0, buffer.Length)) > 0)
            {
                total += read;
                if (total > MaxLocalImageBytes)
                    return null;
                ms.Write(buffer, 0, read);
            }
            return ms.ToArray();
        }
        catch
        {
            return null;
        }
    }

    [GeneratedRegex(@"^(#{1,6})\s+(.+)$")]
    private static partial Regex AtxHeadingRegex();

    [GeneratedRegex(@"^={3,}$")]
    private static partial Regex SetextH1Regex();

    [GeneratedRegex(@"^-{3,}$")]
    private static partial Regex SetextH2Regex();

    [GeneratedRegex(@"^(?:-\s*){3,}$|^(?:\*\s*){3,}$|^(?:_\s*){3,}$")]
    private static partial Regex HrRegex();

    [GeneratedRegex(@"^!\[(?<alt>[^\]]*)\]\((?<src>[^)\s]+)(?:\s+""[^""]*"")?\)$")]
    private static partial Regex StandaloneImageRegex();

    [GeneratedRegex(@"^\s*(?:[-*+]|\d+\.)\s+(?<text>.+)$")]
    private static partial Regex ListItemRegex();

    [GeneratedRegex(@"`(?<code>[^`]+)`|!\[(?<imgAlt>[^\]]*)\]\((?<imgSrc>[^)\s]+)(?:\s+""[^""]*"")?\)|\*\*\*(?<bi>[^*]+)\*\*\*|\*\*(?<bold>[^*]+)\*\*|(?<!\w)__(?<bold2>[^_]+)__(?!\w)|\*(?<italic>[^*]+)\*|(?<!\w)_(?<italic2>[^_]+)_(?!\w)|\[(?<link>[^\]]+)\]\((?<linkUrl>[^\s)]+)(?:\s+""[^""]*"")?\)")]
    private static partial Regex InlineTokenRegex();

    [GeneratedRegex(@"href\s*=\s*(?:""([^""]*)""|'([^']*)')", RegexOptions.IgnoreCase)]
    private static partial Regex HtmlHrefAttrRegex();

    [GeneratedRegex(@"^<(?<tag>[a-zA-Z][a-zA-Z0-9]*)(?:\s|>|/>|$)")]
    private static partial Regex HtmlBlockStartRegex();

    [GeneratedRegex(@"<(br|hr)\s*/?>", RegexOptions.IgnoreCase)]
    private static partial Regex HtmlVoidBrHrRegex();

    [GeneratedRegex(@"<img\b[^>]*?>", RegexOptions.IgnoreCase)]
    private static partial Regex HtmlVoidImgRegex();

    [GeneratedRegex(@"<(?<close>/)?(?<tag>[a-zA-Z][a-zA-Z0-9]*)(?:\s[^>]*)?>")]
    private static partial Regex InlineHtmlTagRegex();
}
