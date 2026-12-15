using System.Net;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace LupasReader.Services.Epub;

public enum EpubBlockKind
{
    Heading1,
    Heading2,
    Heading3,
    Paragraph,
    Quote,
    ListItem,
    Image,
    Divider,
    Table
}

public enum EpubTableAlignment
{
    Left,
    Center,
    Right
}

public sealed record EpubTableCell(
    IReadOnlyList<EpubInlineSpan> Inlines,
    EpubTableAlignment Alignment = EpubTableAlignment.Left);

public sealed record EpubTableRow(
    IReadOnlyList<EpubTableCell> Cells,
    bool IsHeader = false);

public sealed record EpubInlineSpan(string Text, bool Bold = false, bool Italic = false, bool Code = false, bool Underline = false);

public sealed record EpubContentBlock(
    EpubBlockKind Kind,
    IReadOnlyList<EpubInlineSpan> Inlines,
    string? ImagePath = null,
    string? AltText = null,
    bool ContinuesOnNextPage = false,
    IReadOnlyList<string>? AnchorIds = null,
    IReadOnlyList<EpubTableRow>? TableRows = null);

public static partial class EpubHtmlParser
{
    private static readonly Dictionary<string, string> HtmlNamedEntities = new(StringComparer.Ordinal)
    {
        ["nbsp"] = "&#160;",
        ["mdash"] = "&#8212;",
        ["ndash"] = "&#8211;",
        ["hellip"] = "&#8230;",
        ["ldquo"] = "&#8220;",
        ["rdquo"] = "&#8221;",
        ["lsquo"] = "&#8216;",
        ["rsquo"] = "&#8217;",
        ["laquo"] = "&#171;",
        ["raquo"] = "&#187;",
        ["copy"] = "&#169;",
        ["reg"] = "&#174;",
        ["trade"] = "&#8482;",
        ["bull"] = "&#8226;",
        ["middot"] = "&#183;",
        ["times"] = "&#215;",
        ["divide"] = "&#247;",
        ["euro"] = "&#8364;"
    };

    public static IReadOnlyList<EpubContentBlock> Parse(string html, string chapterHref)
    {
        if (string.IsNullOrWhiteSpace(html))
            return [];

        var doc = TryLoadXDocument(html);
        if (doc?.Root is not null)
        {
            var body = doc.Descendants().FirstOrDefault(e => e.Name.LocalName.Equals("body", StringComparison.OrdinalIgnoreCase))
                       ?? doc.Root;
            var blocks = new List<EpubContentBlock>();
            var pendingAnchors = new List<string>();
            ExtractBlocks(body, chapterHref, blocks, inQuote: false, pendingAnchors);
            if (blocks.Count > 0)
                return blocks;
        }

        // Plain-text fallback for malformed HTML
        var stripped = BodyOnlyRegex().Match(html) is { Success: true } m ? m.Groups[1].Value : html;
        stripped = ScriptStyleRegex().Replace(stripped, "");
        var rawParagraphs = ParagraphSplitRegex().Split(stripped);
        var fallback = new List<EpubContentBlock>();
        foreach (var raw in rawParagraphs)
        {
            var clean = NormalizeText(WebUtility.HtmlDecode(TagRegex().Replace(raw, " ")));
            if (!string.IsNullOrWhiteSpace(clean))
                fallback.Add(new EpubContentBlock(EpubBlockKind.Paragraph, [new EpubInlineSpan(clean)]));
        }
        return fallback;
    }

    public static IReadOnlyList<IReadOnlyList<EpubContentBlock>> PaginateBlocks(
        IReadOnlyList<EpubContentBlock> blocks,
        double usableHeight,
        double contentWidth,
        double fontSize,
        double lineHeight,
        Func<IReadOnlyList<EpubContentBlock>, double>? measurePageHeight = null)
    {
        if (blocks.Count == 0)
            return [[]];

        double targetHeight = Math.Max(140, usableHeight - 2);
        double usableWidth = Math.Max(260, contentWidth);

        double MeasurePage(IReadOnlyList<EpubContentBlock> candidate)
        {
            if (measurePageHeight is not null)
                return measurePageHeight(candidate);

            double sum = 0;
            for (int i = 0; i < candidate.Count; i++)
                sum += EstimateBlockHeight(candidate[i], usableWidth, fontSize, lineHeight, targetHeight) + (i > 0 ? 12 : 0);
            return sum;
        }

        var pages = new List<IReadOnlyList<EpubContentBlock>>();
        var currentPage = new List<EpubContentBlock>();

        var queue = new Queue<EpubContentBlock>(blocks);
        while (queue.Count > 0)
        {
            var block = queue.Dequeue();
            var withBlock = new List<EpubContentBlock>(currentPage.Count + 1);
            withBlock.AddRange(currentPage);
            withBlock.Add(block);

            double newHeight = MeasurePage(withBlock);
            if (newHeight <= targetHeight)
            {
                currentPage.Add(block);
                continue;
            }

            double curHeight = currentPage.Count > 0 ? MeasurePage(currentPage) : 0;
            double remaining = targetHeight - curHeight;
            if (block.Kind == EpubBlockKind.Paragraph &&
                remaining >= fontSize * lineHeight * 1.4 &&
                TrySplitParagraphToFit(currentPage, block, targetHeight, MeasurePage, out var head, out var tail))
            {
                currentPage.Add(head);
                pages.Add(currentPage);
                currentPage = [];

                var nextQueue = new Queue<EpubContentBlock>();
                nextQueue.Enqueue(tail);
                while (queue.Count > 0) nextQueue.Enqueue(queue.Dequeue());
                queue = nextQueue;
                continue;
            }

            if (block.Kind == EpubBlockKind.Table &&
                TrySplitTableToFit(currentPage, block, targetHeight, MeasurePage, out var tableHead, out var tableTail))
            {
                currentPage.Add(tableHead);
                pages.Add(currentPage);
                currentPage = [];

                var nextQueue = new Queue<EpubContentBlock>();
                nextQueue.Enqueue(tableTail);
                while (queue.Count > 0) nextQueue.Enqueue(queue.Dequeue());
                queue = nextQueue;
                continue;
            }

            if (currentPage.Count > 0)
            {
                pages.Add(currentPage);
                currentPage = [];

                if (block.Kind == EpubBlockKind.Paragraph &&
                    MeasurePage([block]) > targetHeight &&
                    TrySplitParagraphToFit(currentPage, block, targetHeight, MeasurePage, out var pageHead, out var pageTail))
                {
                    currentPage.Add(pageHead);
                    pages.Add(currentPage);
                    currentPage = [];
                    var nextQueue = new Queue<EpubContentBlock>();
                    nextQueue.Enqueue(pageTail);
                    while (queue.Count > 0) nextQueue.Enqueue(queue.Dequeue());
                    queue = nextQueue;
                }
                else if (block.Kind == EpubBlockKind.Table &&
                         MeasurePage([block]) > targetHeight &&
                         TrySplitTableToFit(currentPage, block, targetHeight, MeasurePage, out var pageTableHead, out var pageTableTail))
                {
                    currentPage.Add(pageTableHead);
                    pages.Add(currentPage);
                    currentPage = [];
                    var nextQueue = new Queue<EpubContentBlock>();
                    nextQueue.Enqueue(pageTableTail);
                    while (queue.Count > 0) nextQueue.Enqueue(queue.Dequeue());
                    queue = nextQueue;
                }
                else
                {
                    currentPage.Add(block);
                }
            }
            else
            {
                currentPage.Add(block);
            }
        }

        if (currentPage.Count > 0)
            pages.Add(currentPage);

        return pages;
    }

    private static bool TrySplitParagraphToFit(
        IReadOnlyList<EpubContentBlock> existingBlocks,
        EpubContentBlock block,
        double maxPageHeight,
        Func<IReadOnlyList<EpubContentBlock>, double> measurePage,
        out EpubContentBlock head,
        out EpubContentBlock tail)
    {
        head = block;
        tail = block;

        // Flatten words preserving inline styling
        var tokens = new List<(string Text, EpubInlineSpan Style)>();
        foreach (var span in block.Inlines)
        {
            int i = 0;
            while (i < span.Text.Length)
            {
                int start = i;
                bool isSpace = char.IsWhiteSpace(span.Text[i]);
                while (i < span.Text.Length && char.IsWhiteSpace(span.Text[i]) == isSpace)
                    i++;
                tokens.Add((span.Text[start..i], span));
            }
        }

        if (tokens.Count < 4) return false;

        int lo = 1;
        int hi = tokens.Count - 1;
        int best = 0;

        while (lo <= hi)
        {
            int mid = (lo + hi) / 2;
            var candidateBlock = BuildBlockFromTokens(tokens, 0, mid);
            var candidatePage = new List<EpubContentBlock>(existingBlocks.Count + 1);
            candidatePage.AddRange(existingBlocks);
            candidatePage.Add(candidateBlock);

            if (measurePage(candidatePage) <= maxPageHeight)
            {
                best = mid;
                lo = mid + 1;
            }
            else
            {
                hi = mid - 1;
            }
        }

        if (best <= 0 || best >= tokens.Count)
            return false;

        // Avoid splitting right before a whitespace token if possible
        while (best > 1 && string.IsNullOrWhiteSpace(tokens[best - 1].Text))
            best--;

        var hBlock = BuildBlockFromTokens(tokens, 0, best);
        var tBlock = BuildBlockFromTokens(tokens, best, tokens.Count);
        if (hBlock.Inlines.Count == 0 || tBlock.Inlines.Count == 0)
            return false;

        head = hBlock with { ContinuesOnNextPage = true };
        tail = tBlock;
        return true;
    }

    private static bool TrySplitTableToFit(
        IReadOnlyList<EpubContentBlock> existingBlocks,
        EpubContentBlock block,
        double maxPageHeight,
        Func<IReadOnlyList<EpubContentBlock>, double> measurePage,
        out EpubContentBlock head,
        out EpubContentBlock tail)
    {
        head = block;
        tail = block;

        var rows = block.TableRows;
        if (rows is null || rows.Count < 2)
            return false;

        bool hasHeader = rows[0].IsHeader;
        // Evitar dejar una cabecera huérfana sin filas de datos al final de una página con contenido previo.
        int minRows = hasHeader ? 2 : 1;
        if (rows.Count <= minRows && existingBlocks.Count > 0)
            return false;

        int lo = existingBlocks.Count == 0 ? 1 : minRows;
        int hi = rows.Count - 1;
        int best = 0;

        while (lo <= hi)
        {
            int mid = (lo + hi) / 2;
            var candidateBlock = block with { TableRows = rows.Take(mid).ToList() };
            var candidatePage = new List<EpubContentBlock>(existingBlocks.Count + 1);
            candidatePage.AddRange(existingBlocks);
            candidatePage.Add(candidateBlock);

            if (measurePage(candidatePage) <= maxPageHeight)
            {
                best = mid;
                lo = mid + 1;
            }
            else
            {
                hi = mid - 1;
            }
        }

        if (best < (existingBlocks.Count == 0 ? 1 : minRows) || best >= rows.Count)
            return false;

        // Si la página estaba vacía y solo cupo la cabecera, evitar repetir cabecera en tail (garantiza progreso).
        bool repeatHeader = hasHeader && best >= 2;
        var headRows = rows.Take(best).ToList();
        var tailRows = new List<EpubTableRow>((repeatHeader ? 1 : 0) + (rows.Count - best));
        if (repeatHeader)
            tailRows.Add(rows[0]);
        for (int i = best; i < rows.Count; i++)
            tailRows.Add(rows[i]);

        head = block with { TableRows = headRows, ContinuesOnNextPage = true };
        tail = block with { TableRows = tailRows, AnchorIds = null };
        return true;
    }

    private static EpubContentBlock BuildBlockFromTokens(
        List<(string Text, EpubInlineSpan Style)> tokens,
        int start,
        int end)
    {
        var list = new List<EpubInlineSpan>();
        for (int i = start; i < end; i++)
        {
            var (text, style) = tokens[i];
            list.Add(style with { Text = text });
        }
        return new EpubContentBlock(EpubBlockKind.Paragraph, TrimInlines(list));
    }

    private static double EstimateBlockHeight(
        EpubContentBlock block,
        double usableWidth,
        double fontSize,
        double lineHeight,
        double usableHeight)
    {
        if (block.Kind == EpubBlockKind.Image)
            return Math.Min(420, usableHeight * 0.65) + 16;

        if (block.Kind == EpubBlockKind.Divider)
            return 26;

        if (block.Kind == EpubBlockKind.Table && block.TableRows is { Count: > 0 } rows)
            return rows.Count * (fontSize * lineHeight * 1.15 + 14) + 12;

        double scale = block.Kind switch
        {
            EpubBlockKind.Heading1 => 1.55,
            EpubBlockKind.Heading2 => 1.32,
            EpubBlockKind.Heading3 => 1.15,
            _ => 1.0
        };

        double effectiveFont = fontSize * scale;
        double avgCharWidth = effectiveFont * 0.52;
        double indent = block.Kind is EpubBlockKind.Quote or EpubBlockKind.ListItem ? 24 : 0;
        int charsPerLine = Math.Max(18, (int)((usableWidth - indent) / avgCharWidth));

        int totalChars = 0;
        foreach (var span in block.Inlines)
            totalChars += span.Text.Length;

        int explicitBreaks = block.Inlines.Sum(s => s.Text.Count(c => c == '\n'));
        int lines = Math.Max(1, (int)Math.Ceiling(Math.Max(1, totalChars) / (double)charsPerLine) + explicitBreaks);
        double textHeight = lines * (effectiveFont * lineHeight);
        double spacing = block.Kind is EpubBlockKind.Heading1 or EpubBlockKind.Heading2 or EpubBlockKind.Heading3 ? 20 : 12;
        return textHeight + spacing;
    }

    private static XDocument? TryLoadXDocument(string html)
    {
        try
        {
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore };
            using var sr = new StringReader(html);
            using var xr = XmlReader.Create(sr, settings);
            return XDocument.Load(xr, LoadOptions.None);
        }
        catch
        {
            try
            {
                string sanitized = SanitizeHtmlToXml(html);
                var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore };
                using var sr = new StringReader(sanitized);
                using var xr = XmlReader.Create(sr, settings);
                return XDocument.Load(xr, LoadOptions.None);
            }
            catch
            {
                return null;
            }
        }
    }

    private static string SanitizeHtmlToXml(string html)
    {
        html = DoctypeRegex().Replace(html, "");
        html = EntityRegex().Replace(html, m =>
        {
            var name = m.Groups[1].Value;
            return HtmlNamedEntities.TryGetValue(name, out var numeric) ? numeric : " ";
        });
        html = VoidTagRegex().Replace(html, m =>
        {
            var tag = m.Value;
            return tag.EndsWith("/>", StringComparison.Ordinal) ? tag : tag[..^1] + " />";
        });
        return html;
    }

    private static void CollectElementAnchor(XElement el, List<string> anchors)
    {
        var id = (string?)el.Attribute("id") ?? (string?)el.Attribute("name");
        if (!string.IsNullOrWhiteSpace(id) && !anchors.Contains(id, StringComparer.OrdinalIgnoreCase))
            anchors.Add(id.Trim());
    }

    private static void CollectSubtreeAnchors(XElement root, List<string> anchors)
    {
        CollectElementAnchor(root, anchors);
        foreach (var desc in root.Descendants())
            CollectElementAnchor(desc, anchors);
    }

    private static void ExtractBlocks(
        XElement parent,
        string chapterHref,
        List<EpubContentBlock> blocks,
        bool inQuote,
        List<string> pendingAnchors)
    {
        CollectElementAnchor(parent, pendingAnchors);
        var pendingInlines = new List<EpubInlineSpan>();

        void AddBlock(EpubContentBlock block)
        {
            if (pendingAnchors.Count > 0)
            {
                block = block with { AnchorIds = pendingAnchors.ToArray() };
                pendingAnchors.Clear();
            }
            blocks.Add(block);
        }

        void FlushPending()
        {
            if (pendingInlines.Count == 0) return;
            var cleaned = TrimInlines(pendingInlines);
            if (cleaned.Count > 0)
                AddBlock(new EpubContentBlock(inQuote ? EpubBlockKind.Quote : EpubBlockKind.Paragraph, cleaned));
            pendingInlines.Clear();
        }

        foreach (var node in parent.Nodes())
        {
            if (node is XText txt)
            {
                var norm = NormalizeInlineText(txt.Value);
                if (!string.IsNullOrEmpty(norm))
                    pendingInlines.Add(new EpubInlineSpan(norm));
                continue;
            }

            if (node is not XElement el) continue;
            string name = el.Name.LocalName.ToLowerInvariant();

            switch (name)
            {
                case "script":
                case "style":
                case "head":
                    continue;

                case "h1":
                case "h2":
                case "h3":
                case "h4":
                case "h5":
                case "h6":
                    FlushPending();
                    CollectSubtreeAnchors(el, pendingAnchors);
                    var hInlines = CollectInlines(el);
                    if (hInlines.Count > 0)
                    {
                        var kind = name == "h1" ? EpubBlockKind.Heading1
                            : name == "h2" ? EpubBlockKind.Heading2
                            : EpubBlockKind.Heading3;
                        AddBlock(new EpubContentBlock(kind, hInlines));
                    }
                    break;

                case "blockquote":
                    FlushPending();
                    ExtractBlocks(el, chapterHref, blocks, inQuote: true, pendingAnchors);
                    break;

                case "li":
                    FlushPending();
                    CollectSubtreeAnchors(el, pendingAnchors);
                    var liInlines = CollectInlines(el);
                    if (liInlines.Count > 0)
                        AddBlock(new EpubContentBlock(EpubBlockKind.ListItem, liInlines));
                    break;

                case "hr":
                    FlushPending();
                    CollectElementAnchor(el, pendingAnchors);
                    AddBlock(new EpubContentBlock(EpubBlockKind.Divider, []));
                    break;

                case "table":
                    FlushPending();
                    CollectElementAnchor(el, pendingAnchors);
                    var htmlTableRows = ParseHtmlTableRows(el);
                    if (htmlTableRows.Count > 0)
                        AddBlock(new EpubContentBlock(EpubBlockKind.Table, [], TableRows: htmlTableRows));
                    break;

                case "img":
                case "image":
                    FlushPending();
                    CollectElementAnchor(el, pendingAnchors);
                    TryAddImageBlock(el, chapterHref, blocks, pendingAnchors);
                    break;

                case "p":
                    FlushPending();
                    CollectSubtreeAnchors(el, pendingAnchors);
                    var pImgs = el.Descendants().Where(d =>
                        d.Name.LocalName.Equals("img", StringComparison.OrdinalIgnoreCase) ||
                        d.Name.LocalName.Equals("image", StringComparison.OrdinalIgnoreCase)).ToList();
                    var pInlines = CollectInlines(el);
                    if (pInlines.Count > 0)
                        AddBlock(new EpubContentBlock(inQuote ? EpubBlockKind.Quote : EpubBlockKind.Paragraph, pInlines));
                    foreach (var imgEl in pImgs)
                        TryAddImageBlock(imgEl, chapterHref, blocks, pendingAnchors);
                    break;

                case "div":
                case "section":
                case "article":
                case "main":
                case "aside":
                case "ul":
                case "ol":
                case "figure":
                case "figcaption":
                case "svg":
                    FlushPending();
                    ExtractBlocks(el, chapterHref, blocks, inQuote, pendingAnchors);
                    break;

                default:
                    // Inline element at block level
                    CollectSubtreeAnchors(el, pendingAnchors);
                    var inl = CollectInlines(el);
                    if (inl.Count > 0)
                        pendingInlines.AddRange(inl);
                    break;
            }
        }

        FlushPending();
    }

    private static void TryAddImageBlock(XElement el, string chapterHref, List<EpubContentBlock> blocks, List<string>? pendingAnchors = null)
    {
        string? src = (string?)el.Attribute("src")
            ?? el.Attributes().FirstOrDefault(a => a.Name.LocalName == "href")?.Value;
        if (string.IsNullOrWhiteSpace(src) || src.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            return;

        string resolved = EpubBook.ResolveRelativePath(chapterHref, src);
        string? alt = (string?)el.Attribute("alt");
        IReadOnlyList<string>? anchors = null;
        if (pendingAnchors is { Count: > 0 })
        {
            anchors = pendingAnchors.ToArray();
            pendingAnchors.Clear();
        }
        blocks.Add(new EpubContentBlock(EpubBlockKind.Image, [], resolved, alt, AnchorIds: anchors));
    }

    private static List<EpubTableRow> ParseHtmlTableRows(XElement tableEl)
    {
        var rows = new List<EpubTableRow>();
        foreach (var tr in tableEl.Descendants().Where(e => e.Name.LocalName.Equals("tr", StringComparison.OrdinalIgnoreCase)))
        {
            var cells = new List<EpubTableCell>();
            bool isHeaderRow = tr.Parent?.Name.LocalName.Equals("thead", StringComparison.OrdinalIgnoreCase) == true;
            foreach (var cellEl in tr.Elements().Where(e =>
                e.Name.LocalName.Equals("th", StringComparison.OrdinalIgnoreCase) ||
                e.Name.LocalName.Equals("td", StringComparison.OrdinalIgnoreCase)))
            {
                if (cellEl.Name.LocalName.Equals("th", StringComparison.OrdinalIgnoreCase))
                    isHeaderRow = true;
                var inlines = TrimInlines(CollectInlines(cellEl));
                cells.Add(new EpubTableCell(inlines));
            }
            if (cells.Count > 0)
                rows.Add(new EpubTableRow(cells, isHeaderRow));
        }

        if (rows.Count == 0) return rows;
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
        return rows;
    }

    private static List<EpubInlineSpan> CollectInlines(XElement root)
    {
        var list = new List<EpubInlineSpan>();
        WalkInlines(root, false, false, false, false, list);
        return TrimInlines(list);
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
                var norm = NormalizeInlineText(txt.Value);
                if (!string.IsNullOrEmpty(norm))
                    list.Add(new EpubInlineSpan(norm, bold, italic, code, underline));
            }
            else if (node is XElement child)
            {
                string tag = child.Name.LocalName.ToLowerInvariant();
                if (tag is "img" or "image" or "script" or "style") continue;
                if (tag == "br")
                {
                    list.Add(new EpubInlineSpan("\n", bold, italic, code, underline));
                    continue;
                }

                bool b = bold || tag is "b" or "strong";
                bool i = italic || tag is "i" or "em" or "cite";
                bool c = code || tag is "code" or "kbd" or "samp";
                bool u = underline || tag == "u";
                WalkInlines(child, b, i, c, u, list);
            }
        }
    }

    private static List<EpubInlineSpan> TrimInlines(List<EpubInlineSpan> spans)
    {
        if (spans.Count == 0) return [];
        var merged = new List<EpubInlineSpan>();
        foreach (var s in spans)
        {
            if (string.IsNullOrEmpty(s.Text)) continue;
            if (merged.Count > 0)
            {
                var prev = merged[^1];
                if (prev.Bold == s.Bold && prev.Italic == s.Italic && prev.Code == s.Code && prev.Underline == s.Underline)
                {
                    merged[^1] = prev with { Text = prev.Text + s.Text };
                    continue;
                }
            }
            merged.Add(s);
        }

        if (merged.Count > 0)
            merged[0] = merged[0] with { Text = merged[0].Text.TrimStart() };
        if (merged.Count > 0)
            merged[^1] = merged[^1] with { Text = merged[^1].Text.TrimEnd() };

        return merged.Where(s => !string.IsNullOrEmpty(s.Text)).ToList();
    }

    public static (IReadOnlyList<EpubInlineSpan> Head, IReadOnlyList<EpubInlineSpan> Tail) SplitInlinesAtCharIndex(
        IReadOnlyList<EpubInlineSpan> inlines,
        int charIndex,
        string? prefix = null)
    {
        var all = new List<EpubInlineSpan>();
        if (!string.IsNullOrEmpty(prefix))
            all.Add(new EpubInlineSpan(prefix));
        all.AddRange(inlines);

        var head = new List<EpubInlineSpan>();
        var tail = new List<EpubInlineSpan>();
        int remaining = Math.Max(0, charIndex);

        foreach (var span in all)
        {
            if (remaining <= 0)
            {
                tail.Add(span);
            }
            else if (remaining >= span.Text.Length)
            {
                head.Add(span);
                remaining -= span.Text.Length;
            }
            else
            {
                var hText = span.Text[..remaining];
                var tText = span.Text[remaining..];
                if (!string.IsNullOrEmpty(hText))
                    head.Add(span with { Text = hText });
                if (!string.IsNullOrEmpty(tText))
                    tail.Add(span with { Text = tText });
                remaining = 0;
            }
        }

        if (head.Count > 0)
            head[^1] = head[^1] with { Text = head[^1].Text.TrimEnd() };
        if (tail.Count > 0)
            tail[0] = tail[0] with { Text = tail[0].Text.TrimStart() };

        return (head.Where(s => !string.IsNullOrEmpty(s.Text)).ToList(),
                tail.Where(s => !string.IsNullOrEmpty(s.Text)).ToList());
    }

    private static string NormalizeInlineText(string text)
        => InlineSpaceRegex().Replace(text, " ");

    private static string NormalizeText(string text)
        => InlineSpaceRegex().Replace(text, " ").Trim();

    [GeneratedRegex(@"\s+")]
    private static partial Regex InlineSpaceRegex();

    [GeneratedRegex(@"<!DOCTYPE[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex DoctypeRegex();

    [GeneratedRegex(@"&([a-zA-Z]+);")]
    private static partial Regex EntityRegex();

    [GeneratedRegex(@"<(br|hr|img|meta|link)\b[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex VoidTagRegex();

    [GeneratedRegex(@"<body\b[^>]*>(.*?)</body>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex BodyOnlyRegex();

    [GeneratedRegex(@"<(script|style)\b[^>]*>.*?</\1>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex ScriptStyleRegex();

    [GeneratedRegex(@"</(?:p|div|h[1-6]|li|blockquote|br)\s*>", RegexOptions.IgnoreCase)]
    private static partial Regex ParagraphSplitRegex();

    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex TagRegex();
}
