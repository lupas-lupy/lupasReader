using System.Net;
using System.Text;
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

public sealed record EpubInlineSpan(
    string Text,
    bool Bold = false,
    bool Italic = false,
    bool Code = false,
    bool Underline = false,
    string? ColorHex = null,
    string? BackgroundHex = null,
    bool Strikethrough = false,
    bool SmallCaps = false,
    double? FontScale = null,
    string? LinkHref = null,
    bool IsFootnoteRef = false,
    bool IsSuperscript = false);

public sealed record EpubContentBlock(
    EpubBlockKind Kind,
    IReadOnlyList<EpubInlineSpan> Inlines,
    string? ImagePath = null,
    string? AltText = null,
    bool ContinuesOnNextPage = false,
    IReadOnlyList<string>? AnchorIds = null,
    IReadOnlyList<EpubTableRow>? TableRows = null,
    bool ContinuesFromPreviousPage = false,
    EpubBlockStyle? Style = null,
    int SourceBlockIndex = -1,
    int SourceCharOffset = 0);

public static partial class EpubHtmlParser
{
    private static readonly HashSet<string> XmlPredefinedEntities = new(StringComparer.Ordinal)
    {
        "amp", "lt", "gt", "quot", "apos"
    };

    public static IReadOnlyList<EpubContentBlock> Parse(string html, string chapterHref, EpubStylesheet? stylesheet = null)
    {
        if (string.IsNullOrWhiteSpace(html))
            return [];

        var doc = TryLoadXDocument(html);
        if (doc?.Root is not null)
        {
            // Merge any inline <style> blocks with the external stylesheet
            var inlineStyleTexts = doc.Descendants()
                .Where(e => e.Name.LocalName.Equals("style", StringComparison.OrdinalIgnoreCase))
                .Select(e => e.Value)
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .ToList();

            EpubStylesheet? effectiveSheet = stylesheet;
            if (inlineStyleTexts.Count > 0)
            {
                if (effectiveSheet is null)
                {
                    effectiveSheet = EpubStylesheet.Parse(string.Join("\n", inlineStyleTexts));
                }
                else
                {
                    effectiveSheet.MergeFrom(string.Join("\n", inlineStyleTexts));
                }
            }

            var body = doc.Descendants().FirstOrDefault(e => e.Name.LocalName.Equals("body", StringComparison.OrdinalIgnoreCase))
                       ?? doc.Root;
            var blocks = new List<EpubContentBlock>();
            var pendingAnchors = new List<string>();
            var ancestors = new List<XElement>();
            ExtractBlocks(body, chapterHref, blocks, inQuote: false, pendingAnchors, effectiveSheet, ancestors, inheritedBox: null);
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
        Func<IReadOnlyList<EpubContentBlock>, double>? measurePageHeight = null,
        bool avoidWidowsOrphans = true)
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

        var stack = new Stack<EpubContentBlock>(blocks.Count);
        for (int i = blocks.Count - 1; i >= 0; i--)
        {
            var tagged = blocks[i].SourceBlockIndex < 0
                ? blocks[i] with { SourceBlockIndex = i, SourceCharOffset = 0 }
                : blocks[i];
            stack.Push(tagged);
        }

        while (stack.Count > 0)
        {
            var block = stack.Pop();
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
            double minSplitRemaining = fontSize * lineHeight * (avoidWidowsOrphans ? 2.1 : 1.4);
            if (block.Kind is EpubBlockKind.Paragraph or EpubBlockKind.Quote or EpubBlockKind.ListItem &&
                remaining >= minSplitRemaining &&
                TrySplitParagraphToFit(currentPage, block, targetHeight, MeasurePage, out var head, out var tail))
            {
                // Avoid leaving a tiny 1-line widow on the next page when deferring the whole paragraph works
                double tailHeight = MeasurePage([tail]);
                double oneLineThreshold = fontSize * lineHeight * 1.3;
                if (avoidWidowsOrphans && currentPage.Count > 0 && tailHeight < oneLineThreshold && MeasurePage([block]) <= targetHeight)
                {
                    // Defer trailing headings along with the paragraph
                    var deferred = PopTrailingHeadings(currentPage);
                    pages.Add(currentPage);
                    currentPage = [];
                    stack.Push(block);
                    for (int i = deferred.Count - 1; i >= 0; i--)
                        stack.Push(deferred[i]);
                    continue;
                }

                currentPage.Add(head);
                pages.Add(currentPage);
                currentPage = [];
                stack.Push(tail);
                continue;
            }

            if (block.Kind == EpubBlockKind.Table &&
                TrySplitTableToFit(currentPage, block, targetHeight, MeasurePage, out var tableHead, out var tableTail))
            {
                currentPage.Add(tableHead);
                pages.Add(currentPage);
                currentPage = [];
                stack.Push(tableTail);
                continue;
            }

            if (currentPage.Count > 0)
            {
                var deferredHeadings = avoidWidowsOrphans ? PopTrailingHeadings(currentPage) : [];
                if (currentPage.Count > 0)
                {
                    pages.Add(currentPage);
                    currentPage = [];
                }

                if (deferredHeadings.Count > 0)
                {
                    foreach (var dh in deferredHeadings)
                        currentPage.Add(dh);
                }

                if (block.Kind is EpubBlockKind.Paragraph or EpubBlockKind.Quote or EpubBlockKind.ListItem &&
                    MeasurePage([.. currentPage, block]) > targetHeight &&
                    TrySplitParagraphToFit(currentPage, block, targetHeight, MeasurePage, out var pageHead, out var pageTail))
                {
                    currentPage.Add(pageHead);
                    pages.Add(currentPage);
                    currentPage = [];
                    stack.Push(pageTail);
                }
                else if (block.Kind == EpubBlockKind.Table &&
                         MeasurePage([.. currentPage, block]) > targetHeight &&
                         TrySplitTableToFit(currentPage, block, targetHeight, MeasurePage, out var pageTableHead, out var pageTableTail))
                {
                    currentPage.Add(pageTableHead);
                    pages.Add(currentPage);
                    currentPage = [];
                    stack.Push(pageTableTail);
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

        // Flatten words preserving inline styling (splitting CJK ideograms so long CJK paragraphs paginate)
        var tokens = new List<(string Text, EpubInlineSpan Style)>();
        foreach (var span in block.Inlines)
        {
            int i = 0;
            while (i < span.Text.Length)
            {
                char ch = span.Text[i];
                if (LupasReader.Controls.JustifiedParagraphControl.IsCjkBreakable(ch))
                {
                    int len = (i + 1 < span.Text.Length && char.IsSurrogatePair(ch, span.Text[i + 1])) ? 2 : 1;
                    tokens.Add((span.Text.Substring(i, len), span));
                    i += len;
                    continue;
                }
                int start = i;
                bool isSpace = char.IsWhiteSpace(ch);
                while (i < span.Text.Length &&
                       char.IsWhiteSpace(span.Text[i]) == isSpace &&
                       !LupasReader.Controls.JustifiedParagraphControl.IsCjkBreakable(span.Text[i]))
                    i++;
                tokens.Add((span.Text[start..i], span));
            }
        }

        if (tokens.Count < 4) return false;

        // EBOOK-03: medir la base una sola vez; cada sonda mide solo la candidata.
        // El panel es aditivo (StackPanel + spacing 12): página = base + candidato + hueco.
        double baseHeight = existingBlocks.Count > 0 ? measurePage(existingBlocks) : 0;
        double gap = existingBlocks.Count > 0 ? 12 : 0;

        int lo = 1;
        int hi = tokens.Count - 1;
        int best = 0;

        while (lo <= hi)
        {
            int mid = (lo + hi) / 2;
            var candidateBlock = BuildBlockFromTokens(tokens, 0, mid, block.Kind) with
            {
                ContinuesOnNextPage = true,
                ContinuesFromPreviousPage = block.ContinuesFromPreviousPage,
                Style = block.Style
            };
            double candidateHeight = measurePage([candidateBlock]);

            if (baseHeight + gap + candidateHeight <= maxPageHeight)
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

        var hBlock = BuildBlockFromTokens(tokens, 0, best, block.Kind);
        var tBlock = BuildBlockFromTokens(tokens, best, tokens.Count, block.Kind);
        if (hBlock.Inlines.Count == 0 || tBlock.Inlines.Count == 0)
            return false;

        int tailStartOffset = 0;
        for (int k = 0; k < best; k++)
            tailStartOffset += tokens[k].Text.Length;
        for (int k = best; k < tokens.Count && string.IsNullOrWhiteSpace(tokens[k].Text); k++)
            tailStartOffset += tokens[k].Text.Length;

        head = hBlock with
        {
            ContinuesOnNextPage = true,
            ContinuesFromPreviousPage = block.ContinuesFromPreviousPage,
            Style = block.Style,
            AnchorIds = block.AnchorIds,
            SourceBlockIndex = block.SourceBlockIndex,
            SourceCharOffset = block.SourceCharOffset
        };
        tail = tBlock with
        {
            ContinuesFromPreviousPage = true,
            Style = block.Style,
            AnchorIds = null,
            SourceBlockIndex = block.SourceBlockIndex,
            SourceCharOffset = block.SourceCharOffset + tailStartOffset
        };
        return true;
    }

    private static List<EpubContentBlock> PopTrailingHeadings(List<EpubContentBlock> page)
    {
        var result = new List<EpubContentBlock>();
        while (page.Count > 0 && page[^1].Kind is EpubBlockKind.Heading1 or EpubBlockKind.Heading2 or EpubBlockKind.Heading3)
        {
            result.Insert(0, page[^1]);
            page.RemoveAt(page.Count - 1);
        }
        // Only pop if there's content before the heading (otherwise the page would be emptied for no gain)
        if (page.Count == 0 && result.Count > 0)
        {
            page.AddRange(result);
            result.Clear();
        }
        return result;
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
        int end,
        EpubBlockKind kind = EpubBlockKind.Paragraph)
    {
        var list = new List<EpubInlineSpan>();
        for (int i = start; i < end; i++)
        {
            var (text, style) = tokens[i];
            list.Add(style with { Text = text });
        }
        return new EpubContentBlock(kind, TrimInlines(list));
    }

    internal static double EstimateBlocksHeight(
        IReadOnlyList<EpubContentBlock> blocks,
        double usableWidth,
        double fontSize,
        double lineHeight,
        double usableHeight)
    {
        if (blocks.Count == 0) return 0;
        double safeWidth = Math.Max(260, usableWidth);
        double safeHeight = Math.Max(140, usableHeight);
        double sum = 0;
        for (int i = 0; i < blocks.Count; i++)
            sum += EstimateBlockHeight(blocks[i], safeWidth, fontSize, lineHeight, safeHeight) + (i > 0 ? 12 : 0);
        return sum;
    }

    internal static double EstimateBlockHeight(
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
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Ignore,
                XmlResolver = null,
                MaxCharactersFromEntities = 1024
            };
            using var sr = new StringReader(html);
            using var xr = XmlReader.Create(sr, settings);
            return XDocument.Load(xr, LoadOptions.None);
        }
        catch
        {
            try
            {
                string sanitized = SanitizeHtmlToXml(html);
                var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Ignore,
                XmlResolver = null,
                MaxCharactersFromEntities = 1024
            };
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

    internal static string SanitizeHtmlToXml(string html)
    {
        html = DoctypeRegex().Replace(html, "");
        html = EntityRegex().Replace(html, m =>
        {
            var name = m.Groups[1].Value;
            if (XmlPredefinedEntities.Contains(name))
                return m.Value;

            string decoded = WebUtility.HtmlDecode(m.Value);
            if (string.Equals(decoded, m.Value, StringComparison.Ordinal))
                return " ";

            var sb = new StringBuilder(decoded.Length * 7);
            foreach (var rune in decoded.EnumerateRunes())
            {
                int cp = rune.Value;
                if (cp < 0x20 && cp != '\t' && cp != '\r' && cp != '\n')
                    continue;
                sb.Append("&#x").Append(cp.ToString("X", System.Globalization.CultureInfo.InvariantCulture)).Append(';');
            }
            return sb.Length > 0 ? sb.ToString() : " ";
        });
        html = VoidTagRegex().Replace(html, m =>
        {
            var tag = m.Value;
            return tag.TrimEnd().EndsWith("/>", StringComparison.Ordinal) ? tag : tag[..^1] + " />";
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
        List<string> pendingAnchors,
        EpubStylesheet? stylesheet,
        List<XElement> ancestors,
        EpubBlockStyle? inheritedBox)
    {
        CollectElementAnchor(parent, pendingAnchors);
        var pendingInlines = new List<EpubInlineSpan>();

        void AddBlock(EpubContentBlock block, XElement? sourceEl = null)
        {
            if (pendingAnchors.Count > 0)
            {
                block = block with { AnchorIds = pendingAnchors.ToArray() };
                pendingAnchors.Clear();
            }
            if (sourceEl is not null)
            {
                var decls = stylesheet is not null
                    ? stylesheet.ResolveElementDeclarations(sourceEl, ancestors)
                    : EpubStylesheet.ParseDeclarations(sourceEl.Attribute("style")?.Value ?? "");
                var style = EpubStylesheet.BuildBlockStyle(decls, inheritedBox);
                if (style is not null)
                    block = block with { Style = style };
            }
            else if (inheritedBox is not null)
            {
                block = block with { Style = inheritedBox };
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

        ancestors.Add(parent);
        try
        {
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
                        var hInlines = CollectInlines(el, stylesheet, ancestors, chapterHref);
                        if (hInlines.Count > 0)
                        {
                            var kind = name == "h1" ? EpubBlockKind.Heading1
                                : name == "h2" ? EpubBlockKind.Heading2
                                : EpubBlockKind.Heading3;
                            AddBlock(new EpubContentBlock(kind, hInlines), el);
                        }
                        break;

                    case "blockquote":
                        FlushPending();
                        var bqDecls = stylesheet is not null
                            ? stylesheet.ResolveElementDeclarations(el, ancestors)
                            : EpubStylesheet.ParseDeclarations(el.Attribute("style")?.Value ?? "");
                        var bqStyle = EpubStylesheet.BuildBlockStyle(bqDecls, inheritedBox);
                        ExtractBlocks(el, chapterHref, blocks, inQuote: true, pendingAnchors, stylesheet, ancestors, bqStyle);
                        break;

                    case "li":
                        FlushPending();
                        CollectSubtreeAnchors(el, pendingAnchors);
                        var liImgs = el.Descendants().Where(d =>
                            d.Name.LocalName.Equals("img", StringComparison.OrdinalIgnoreCase) ||
                            d.Name.LocalName.Equals("image", StringComparison.OrdinalIgnoreCase)).ToList();
                        var liInlines = CollectInlines(el, stylesheet, ancestors, chapterHref);
                        if (liInlines.Count > 0)
                            AddBlock(new EpubContentBlock(EpubBlockKind.ListItem, liInlines), el);
                        foreach (var imgEl in liImgs)
                            TryAddImageBlock(imgEl, chapterHref, blocks, pendingAnchors);
                        break;

                    case "hr":
                        FlushPending();
                        CollectElementAnchor(el, pendingAnchors);
                        AddBlock(new EpubContentBlock(EpubBlockKind.Divider, []), el);
                        break;

                    case "table":
                        FlushPending();
                        CollectSubtreeAnchors(el, pendingAnchors);
                        var htmlTableRows = ParseHtmlTableRows(el, stylesheet, ancestors, chapterHref);
                        if (htmlTableRows.Count > 0)
                            AddBlock(new EpubContentBlock(EpubBlockKind.Table, [], TableRows: htmlTableRows), el);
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
                        var pInlines = CollectInlines(el, stylesheet, ancestors, chapterHref);
                        if (pInlines.Count > 0)
                            AddBlock(new EpubContentBlock(inQuote ? EpubBlockKind.Quote : EpubBlockKind.Paragraph, pInlines), el);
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
                        var cDecls = stylesheet is not null
                            ? stylesheet.ResolveElementDeclarations(el, ancestors)
                            : EpubStylesheet.ParseDeclarations(el.Attribute("style")?.Value ?? "");
                        var cBox = EpubStylesheet.BuildBlockStyle(cDecls, inheritedBox);
                        // Only propagate box/color/align decoration down to child blocks
                        var propagate = cBox is not null && (cBox.HasBoxDecoration || cBox.TextAlign != EpubTextAlign.Inherit || cBox.ColorHex is not null || cBox.FontScale is not null)
                            ? cBox
                            : inheritedBox;
                        ExtractBlocks(el, chapterHref, blocks, inQuote, pendingAnchors, stylesheet, ancestors, propagate);
                        break;

                    default:
                        // Inline element at block level
                        CollectSubtreeAnchors(el, pendingAnchors);
                        var inlineImgs = el.Descendants().Where(d =>
                            d.Name.LocalName.Equals("img", StringComparison.OrdinalIgnoreCase) ||
                            d.Name.LocalName.Equals("image", StringComparison.OrdinalIgnoreCase)).ToList();
                        var inl = CollectInlines(el, stylesheet, ancestors, chapterHref);
                        if (inl.Count > 0)
                            pendingInlines.AddRange(inl);
                        if (inlineImgs.Count > 0)
                        {
                            FlushPending();
                            foreach (var imgEl in inlineImgs)
                                TryAddImageBlock(imgEl, chapterHref, blocks, pendingAnchors);
                        }
                        break;
                }
            }

            FlushPending();
        }
        finally
        {
            ancestors.RemoveAt(ancestors.Count - 1);
        }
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

    private static List<EpubTableRow> ParseHtmlTableRows(
        XElement tableEl,
        EpubStylesheet? stylesheet = null,
        List<XElement>? ancestors = null,
        string? chapterHref = null)
    {
        var rows = new List<EpubTableRow>();
        ancestors?.Add(tableEl);
        try
        {
            foreach (var child in tableEl.Elements())
            {
                string name = child.Name.LocalName.ToLowerInvariant();
                if (name == "tr")
                {
                    AddHtmlTableRow(child, isHeaderSection: false, stylesheet, ancestors, chapterHref, rows);
                }
                else if (name is "thead" or "tbody" or "tfoot")
                {
                    bool isThead = name == "thead";
                    ancestors?.Add(child);
                    try
                    {
                        foreach (var tr in child.Elements().Where(e => e.Name.LocalName.Equals("tr", StringComparison.OrdinalIgnoreCase)))
                            AddHtmlTableRow(tr, isThead, stylesheet, ancestors, chapterHref, rows);
                    }
                    finally
                    {
                        if (ancestors is { Count: > 0 })
                            ancestors.RemoveAt(ancestors.Count - 1);
                    }
                }
            }
        }
        finally
        {
            if (ancestors is { Count: > 0 })
                ancestors.RemoveAt(ancestors.Count - 1);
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

    private static void AddHtmlTableRow(
        XElement tr,
        bool isHeaderSection,
        EpubStylesheet? stylesheet,
        List<XElement>? ancestors,
        string? chapterHref,
        List<EpubTableRow> rows)
    {
        var cells = new List<EpubTableCell>();
        bool isHeaderRow = isHeaderSection;
        ancestors?.Add(tr);
        try
        {
            foreach (var cellEl in tr.Elements().Where(e =>
                e.Name.LocalName.Equals("th", StringComparison.OrdinalIgnoreCase) ||
                e.Name.LocalName.Equals("td", StringComparison.OrdinalIgnoreCase)))
            {
                if (cellEl.Name.LocalName.Equals("th", StringComparison.OrdinalIgnoreCase))
                    isHeaderRow = true;
                var inlines = CollectInlines(cellEl, stylesheet, ancestors, chapterHref);
                cells.Add(new EpubTableCell(inlines));
            }
        }
        finally
        {
            if (ancestors is { Count: > 0 })
                ancestors.RemoveAt(ancestors.Count - 1);
        }
        if (cells.Count > 0)
            rows.Add(new EpubTableRow(cells, isHeaderRow));
    }

    private static List<EpubInlineSpan> CollectInlines(
        XElement root,
        EpubStylesheet? stylesheet = null,
        List<XElement>? ancestors = null,
        string? chapterHref = null)
    {
        var list = new List<EpubInlineSpan>();
        var initDecls = stylesheet is not null && ancestors is not null
            ? stylesheet.ResolveElementDeclarations(root, ancestors)
            : EpubStylesheet.ParseDeclarations(root.Attribute("style")?.Value ?? "");
        var initCss = EpubStylesheet.BuildInlineStyle(initDecls);
        WalkInlines(
            root,
            bold: initCss.Bold ?? false,
            italic: initCss.Italic ?? false,
            code: false,
            underline: initCss.Underline ?? false,
            colorHex: initCss.ColorHex,
            bgHex: initCss.BackgroundHex,
            strikethrough: initCss.Strikethrough ?? false,
            smallCaps: initCss.SmallCaps ?? false,
            fontScale: initCss.FontScale,
            linkHref: null,
            isFootnoteRef: false,
            isSuperscript: false,
            chapterHref: chapterHref ?? "",
            stylesheet,
            ancestors,
            list);
        return TrimInlines(list);
    }

    private static void WalkInlines(
        XElement el,
        bool bold,
        bool italic,
        bool code,
        bool underline,
        string? colorHex,
        string? bgHex,
        bool strikethrough,
        bool smallCaps,
        double? fontScale,
        string? linkHref,
        bool isFootnoteRef,
        bool isSuperscript,
        string chapterHref,
        EpubStylesheet? stylesheet,
        List<XElement>? ancestors,
        List<EpubInlineSpan> list)
    {
        ancestors?.Add(el);
        try
        {
            foreach (var node in el.Nodes())
            {
                if (node is XText txt)
                {
                    var norm = NormalizeInlineText(txt.Value);
                    if (!string.IsNullOrEmpty(norm))
                        list.Add(new EpubInlineSpan(norm, bold, italic, code, underline, colorHex, bgHex, strikethrough, smallCaps, fontScale, linkHref, isFootnoteRef, isSuperscript));
                }
                else if (node is XElement child)
                {
                    string tag = child.Name.LocalName.ToLowerInvariant();
                    if (tag is "img" or "image" or "script" or "style") continue;
                    if (tag == "br")
                    {
                        list.Add(new EpubInlineSpan("\n", bold, italic, code, underline, colorHex, bgHex, strikethrough, smallCaps, fontScale, linkHref, isFootnoteRef, isSuperscript));
                        continue;
                    }

                    var cDecls = stylesheet is not null && ancestors is not null
                        ? stylesheet.ResolveElementDeclarations(child, ancestors)
                        : EpubStylesheet.ParseDeclarations(child.Attribute("style")?.Value ?? "");
                    var css = EpubStylesheet.BuildInlineStyle(cDecls);

                    bool b = css.Bold ?? (bold || tag is "b" or "strong");
                    bool i = css.Italic ?? (italic || tag is "i" or "em" or "cite");
                    bool c = code || tag is "code" or "kbd" or "samp";
                    bool u = css.Underline ?? (underline || tag == "u");
                    bool s = css.Strikethrough ?? (strikethrough || tag is "s" or "del" or "strike");
                    bool sc = css.SmallCaps ?? smallCaps;
                    string? fg = css.ColorHex ?? colorHex;
                    string? bg = css.BackgroundHex ?? bgHex;
                    double? fs = css.FontScale ?? fontScale;
                    bool sup = isSuperscript || tag == "sup";
                    string? nextHref = linkHref;
                    bool nextFn = isFootnoteRef;

                    if (tag == "a")
                    {
                        string? rawHref = child.Attribute("href")?.Value?.Trim();
                        if (!string.IsNullOrEmpty(rawHref) && !rawHref.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase))
                        {
                            nextHref = ResolveLinkHref(chapterHref, rawHref, out string? frag);
                            nextFn = !IsExternalUrl(nextHref) && DetectFootnoteRef(child, sup, frag);
                        }
                    }

                    WalkInlines(child, b, i, c, u, fg, bg, s, sc, fs, nextHref, nextFn, sup, chapterHref, stylesheet, ancestors, list);
                }
            }
        }
        finally
        {
            if (ancestors is not null && ancestors.Count > 0)
                ancestors.RemoveAt(ancestors.Count - 1);
        }
    }

    public static bool IsExternalUrl(string? href)
    {
        if (string.IsNullOrWhiteSpace(href)) return false;
        return href.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
               href.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
               href.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase);
    }

    private static string ResolveLinkHref(string chapterHref, string rawHref, out string? fragment)
    {
        fragment = null;
        if (IsExternalUrl(rawHref))
            return rawHref;

        int hashIdx = rawHref.IndexOf('#');
        string filePart = hashIdx >= 0 ? rawHref[..hashIdx] : rawHref;
        fragment = hashIdx >= 0 && hashIdx + 1 < rawHref.Length
            ? EpubBook.SafeUnescapeDataString(rawHref[(hashIdx + 1)..])
            : null;

        if (string.IsNullOrWhiteSpace(filePart))
            return string.IsNullOrEmpty(fragment) ? "#" : "#" + fragment;

        string resolved = string.IsNullOrEmpty(chapterHref)
            ? EpubBook.SafeUnescapeDataString(filePart)
            : EpubBook.ResolveRelativePath(chapterHref, filePart);

        return string.IsNullOrEmpty(fragment) ? resolved : $"{resolved}#{fragment}";
    }

    private static bool DetectFootnoteRef(XElement anchorEl, bool insideSup, string? fragment)
    {
        // EPUB 3 explicit markers
        string? epubType = anchorEl.Attributes()
            .FirstOrDefault(a => a.Name.LocalName.Equals("type", StringComparison.OrdinalIgnoreCase))?.Value;
        if (!string.IsNullOrEmpty(epubType) && epubType.Contains("noteref", StringComparison.OrdinalIgnoreCase))
            return true;

        string? role = anchorEl.Attribute("role")?.Value;
        if (!string.IsNullOrEmpty(role) && role.Contains("doc-noteref", StringComparison.OrdinalIgnoreCase))
            return true;

        // EPUB 2 heuristics
        if (insideSup) return true;

        string text = anchorEl.Value.Trim();
        if (text.Length is > 0 and <= 6 &&
            (text.All(c => char.IsDigit(c) || c is '[' or ']' or '(' or ')' or '*' or '†' or '‡' or '§')))
            return true;

        if (!string.IsNullOrEmpty(fragment))
        {
            string fl = fragment.ToLowerInvariant();
            if (fl.Contains("note") || fl.Contains("nota") || fl.StartsWith("fn") ||
                fl.Contains("_fn") || fl.Contains("-fn") || fl.Contains("ftn") ||
                fl.Contains("endnote") || fl.Contains("footnote"))
                return true;
        }

        return false;
    }

    public static (string? Text, bool IsExplicitFootnote) ExtractFootnoteText(string html, string fragmentId)
    {
        if (string.IsNullOrWhiteSpace(html) || string.IsNullOrWhiteSpace(fragmentId))
            return (null, false);

        var doc = TryLoadXDocument(html);
        if (doc?.Root is null) return (null, false);

        var target = doc.Descendants().FirstOrDefault(e =>
            string.Equals(e.Attribute("id")?.Value?.Trim(), fragmentId, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(e.Attribute("name")?.Value?.Trim(), fragmentId, StringComparison.OrdinalIgnoreCase));
        if (target is null) return (null, false);

        bool isExplicit = false;
        XElement container = target;

        // If target is an empty anchor (<a id="fn1"/>) or inline element inside a paragraph/aside/li, climb to container
        string tTag = target.Name.LocalName.ToLowerInvariant();
        if (tTag is "a" or "span" or "sup" && target.Parent is not null && target.Parent.Name.LocalName.ToLowerInvariant() is "p" or "li" or "div" or "aside" or "dd")
            container = target.Parent;

        string? epubType = container.Attributes()
            .FirstOrDefault(a => a.Name.LocalName.Equals("type", StringComparison.OrdinalIgnoreCase))?.Value;
        string? role = container.Attribute("role")?.Value;
        string? cls = container.Attribute("class")?.Value;

        if (container.Name.LocalName.Equals("aside", StringComparison.OrdinalIgnoreCase) ||
            (!string.IsNullOrEmpty(epubType) && (epubType.Contains("footnote", StringComparison.OrdinalIgnoreCase) || epubType.Contains("endnote", StringComparison.OrdinalIgnoreCase))) ||
            (!string.IsNullOrEmpty(role) && (role.Contains("doc-footnote", StringComparison.OrdinalIgnoreCase) || role.Contains("doc-endnote", StringComparison.OrdinalIgnoreCase))) ||
            (!string.IsNullOrEmpty(cls) && (cls.Contains("footnote", StringComparison.OrdinalIgnoreCase) || cls.Contains("endnote", StringComparison.OrdinalIgnoreCase) || cls.Contains("nota", StringComparison.OrdinalIgnoreCase))))
        {
            isExplicit = true;
        }

        // Collect text from paragraphs if multi-paragraph container, else inline text
        var paragraphs = container.Elements()
            .Where(e => e.Name.LocalName.ToLowerInvariant() is "p" or "div")
            .ToList();

        string rawText;
        if (paragraphs.Count > 0)
        {
            var parts = new List<string>(paragraphs.Count);
            foreach (var p in paragraphs)
            {
                string pt = CleanFootnoteText(p.Value);
                if (!string.IsNullOrWhiteSpace(pt))
                    parts.Add(pt);
            }
            rawText = string.Join("\n\n", parts);
        }
        else
        {
            rawText = CleanFootnoteText(container.Value);
        }

        return (string.IsNullOrWhiteSpace(rawText) ? null : rawText, isExplicit);
    }

    private static string CleanFootnoteText(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        string norm = NormalizeText(raw);
        // Strip common trailing return-link symbols
        string[] backMarkers = ["↩", "↩︎", "↩️", "←", "↑", "▲", "[back]", "[volver]", "[return]", "[tornar]", "[retour]"];
        foreach (var marker in backMarkers)
        {
            if (norm.EndsWith(marker, StringComparison.OrdinalIgnoreCase))
                norm = norm[..^marker.Length].TrimEnd();
        }
        return norm;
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
                if (prev.Bold == s.Bold && prev.Italic == s.Italic && prev.Code == s.Code &&
                    prev.Underline == s.Underline && prev.ColorHex == s.ColorHex &&
                    prev.BackgroundHex == s.BackgroundHex && prev.Strikethrough == s.Strikethrough &&
                    prev.SmallCaps == s.SmallCaps && prev.FontScale == s.FontScale &&
                    prev.LinkHref == s.LinkHref && prev.IsFootnoteRef == s.IsFootnoteRef &&
                    prev.IsSuperscript == s.IsSuperscript)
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

    public static string ExtractPlainText(EpubContentBlock block)
    {
        if (block.Kind == EpubBlockKind.Table && block.TableRows is { Count: > 0 } rows)
        {
            var lines = new List<string>(rows.Count);
            foreach (var row in rows)
            {
                var cellTexts = row.Cells
                    .Select(c => string.Concat(c.Inlines.Select(s => s.Text)).Trim())
                    .Where(t => !string.IsNullOrEmpty(t));
                string line = string.Join(" | ", cellTexts);
                if (!string.IsNullOrEmpty(line))
                    lines.Add(line);
            }
            return string.Join("\n", lines);
        }
        if (block.Inlines.Count == 0) return "";
        return string.Concat(block.Inlines.Select(s => s.Text)).Trim();
    }

    private static string NormalizeInlineText(string text)
        => InlineSpaceRegex().Replace(text, " ");

    private static string NormalizeText(string text)
        => InlineSpaceRegex().Replace(text, " ").Trim();

    [GeneratedRegex(@"\s+")]
    private static partial Regex InlineSpaceRegex();

    [GeneratedRegex(@"<!DOCTYPE[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex DoctypeRegex();

    [GeneratedRegex(@"&([a-zA-Z][a-zA-Z0-9]*);")]
    private static partial Regex EntityRegex();

    [GeneratedRegex(@"<(area|base|br|col|embed|hr|img|input|link|meta|param|source|track|wbr)\b(?:[^>""']|""[^""]*""|'[^']*')*>", RegexOptions.IgnoreCase)]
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
