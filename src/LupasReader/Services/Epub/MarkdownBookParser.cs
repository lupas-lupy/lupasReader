using System.Text;
using System.Text.RegularExpressions;
using LupasReader.Models;

namespace LupasReader.Services.Epub;

public static partial class MarkdownBookParser
{
    public static EpubBook Open(string filePath)
    {
        string raw;
        using (var sr = new StreamReader(filePath, Encoding.UTF8, detectEncodingFromByteOrderMarks: true))
            raw = sr.ReadToEnd();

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
            string currentTitle = docTitle ?? fallbackTitle;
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
                string hText = StripInlineMarkers(atx.Groups[2].Value.Trim().TrimEnd('#').Trim());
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

            paraBuf.Add(line);
            i++;
        }

        FlushParagraph();
    }

    public static List<EpubInlineSpan> ParseInlines(string text)
    {
        var result = new List<EpubInlineSpan>();
        int pos = 0;

        foreach (Match m in InlineTokenRegex().Matches(text))
        {
            if (m.Index > pos)
                result.Add(new EpubInlineSpan(text[pos..m.Index]));

            if (m.Groups["code"].Success)
                result.Add(new EpubInlineSpan(m.Groups["code"].Value, Code: true));
            else if (m.Groups["bi"].Success)
                result.Add(new EpubInlineSpan(m.Groups["bi"].Value, Bold: true, Italic: true));
            else if (m.Groups["bold"].Success)
                result.Add(new EpubInlineSpan(m.Groups["bold"].Value, Bold: true));
            else if (m.Groups["bold2"].Success)
                result.Add(new EpubInlineSpan(m.Groups["bold2"].Value, Bold: true));
            else if (m.Groups["italic"].Success)
                result.Add(new EpubInlineSpan(m.Groups["italic"].Value, Italic: true));
            else if (m.Groups["italic2"].Success)
                result.Add(new EpubInlineSpan(m.Groups["italic2"].Value, Italic: true));
            else if (m.Groups["link"].Success)
                result.Add(new EpubInlineSpan(m.Groups["link"].Value, Underline: true));

            pos = m.Index + m.Length;
        }

        if (pos < text.Length)
            result.Add(new EpubInlineSpan(text[pos..]));

        return result.Count == 0 ? [new EpubInlineSpan(text)] : result;
    }

    private static string StripInlineMarkers(string text)
        => string.Concat(ParseInlines(text).Select(s => s.Text)).Trim();

    private static byte[]? ResolveLocalImage(string baseDir, string relPath)
    {
        if (string.IsNullOrWhiteSpace(baseDir) || string.IsNullOrWhiteSpace(relPath))
            return null;
        try
        {
            var decoded = Uri.UnescapeDataString(relPath).Trim().Trim('<', '>');
            if (Path.IsPathRooted(decoded))
                return File.Exists(decoded) ? File.ReadAllBytes(decoded) : null;

            var full = Path.GetFullPath(Path.Combine(baseDir, decoded));
            return File.Exists(full) ? File.ReadAllBytes(full) : null;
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

    [GeneratedRegex(@"`(?<code>[^`]+)`|\*\*\*(?<bi>[^*]+)\*\*\*|\*\*(?<bold>[^*]+)\*\*|__(?<bold2>[^_]+)__|\*(?<italic>[^*]+)\*|_(?<italic2>[^_]+)_|\[(?<link>[^\]]+)\]\([^)]+\)")]
    private static partial Regex InlineTokenRegex();
}
