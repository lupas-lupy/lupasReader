using System.Text;
using System.Text.RegularExpressions;
using LupasReader.Models;

namespace LupasReader.Services.Epub;

public static partial class TextBookParser
{
    private const int ChunkParagraphLimit = 80;

    public static EpubBook Open(string filePath)
    {
        string raw;
        using (var sr = new StreamReader(filePath, Encoding.UTF8, detectEncodingFromByteOrderMarks: true))
            raw = sr.ReadToEnd();

        raw = raw.Replace("\r\n", "\n").Replace('\r', '\n');
        string fallbackTitle = Path.GetFileNameWithoutExtension(filePath);

        // Separar en párrafos por líneas en blanco; si no hay líneas en blanco, separar por línea
        var rawParagraphs = BlankLineSplitRegex().Split(raw)
            .Select(p => p.Trim())
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .ToList();

        if (rawParagraphs.Count == 1 && raw.Contains('\n'))
        {
            var byLine = raw.Split('\n')
                .Select(l => l.Trim())
                .Where(l => !string.IsNullOrWhiteSpace(l))
                .ToList();
            if (byLine.Count > 1)
                rawParagraphs = byLine;
        }

        // Detectar capítulos explícitos si existen >= 2 encabezados de capítulo
        var headingIndices = new List<int>();
        for (int i = 0; i < rawParagraphs.Count; i++)
        {
            if (IsChapterHeading(rawParagraphs[i]))
                headingIndices.Add(i);
        }

        var chapters = new List<EpubChapterInfo>();
        var toc = new List<EpubTocItem>();
        var chapterBlocks = new List<IReadOnlyList<EpubContentBlock>>();

        if (headingIndices.Count >= 2)
        {
            if (headingIndices[0] > 0)
            {
                var intro = BuildBlocks(rawParagraphs.Take(headingIndices[0]));
                if (intro.Count > 0)
                {
                    chapters.Add(new EpubChapterInfo(0, "txt-ch-0", "txt://chapter/0", fallbackTitle));
                    toc.Add(new EpubTocItem(fallbackTitle, "txt://chapter/0", 0));
                    chapterBlocks.Add(intro);
                }
            }

            for (int h = 0; h < headingIndices.Count; h++)
            {
                int start = headingIndices[h];
                int end = h + 1 < headingIndices.Count ? headingIndices[h + 1] : rawParagraphs.Count;
                string title = SpaceRegex().Replace(rawParagraphs[start], " ").Trim();

                var blocks = new List<EpubContentBlock>
                {
                    new(EpubBlockKind.Heading1, [new EpubInlineSpan(title, Bold: true)])
                };
                blocks.AddRange(BuildBlocks(rawParagraphs.Skip(start + 1).Take(end - start - 1)));

                int chIdx = chapters.Count;
                chapters.Add(new EpubChapterInfo(chIdx, $"txt-ch-{chIdx}", $"txt://chapter/{chIdx}", title));
                toc.Add(new EpubTocItem(title, $"txt://chapter/{chIdx}", chIdx));
                chapterBlocks.Add(blocks);
            }
        }
        else if (rawParagraphs.Count > ChunkParagraphLimit)
        {
            for (int offset = 0; offset < rawParagraphs.Count; offset += ChunkParagraphLimit)
            {
                int chIdx = chapters.Count;
                string title = rawParagraphs.Count > ChunkParagraphLimit ? $"{fallbackTitle} ({chIdx + 1})" : fallbackTitle;
                var blocks = BuildBlocks(rawParagraphs.Skip(offset).Take(ChunkParagraphLimit));
                chapters.Add(new EpubChapterInfo(chIdx, $"txt-ch-{chIdx}", $"txt://chapter/{chIdx}", title));
                toc.Add(new EpubTocItem(title, $"txt://chapter/{chIdx}", chIdx));
                chapterBlocks.Add(blocks);
            }
        }
        else
        {
            var blocks = BuildBlocks(rawParagraphs);
            chapters.Add(new EpubChapterInfo(0, "txt-ch-0", "txt://chapter/0", fallbackTitle));
            toc.Add(new EpubTocItem(fallbackTitle, "txt://chapter/0", 0));
            chapterBlocks.Add(blocks);
        }

        if (chapters.Count == 0)
        {
            chapters.Add(new EpubChapterInfo(0, "txt-ch-0", "txt://chapter/0", fallbackTitle));
            toc.Add(new EpubTocItem(fallbackTitle, "txt://chapter/0", 0));
            chapterBlocks.Add([]);
        }

        return EpubBook.CreatePrebuilt(
            filePath,
            fallbackTitle,
            new ComicMetadata { Title = fallbackTitle },
            coverBytes: null,
            chapters,
            toc,
            chapterBlocks);
    }

    private static List<EpubContentBlock> BuildBlocks(IEnumerable<string> paragraphs)
    {
        var blocks = new List<EpubContentBlock>();
        foreach (var raw in paragraphs)
        {
            if (DividerRegex().IsMatch(raw.Trim()))
            {
                blocks.Add(new EpubContentBlock(EpubBlockKind.Divider, []));
                continue;
            }

            var clean = SpaceRegex().Replace(raw, " ").Trim();
            if (!string.IsNullOrWhiteSpace(clean))
                blocks.Add(new EpubContentBlock(EpubBlockKind.Paragraph, [new EpubInlineSpan(clean)]));
        }
        return blocks;
    }

    private static bool IsChapterHeading(string paragraph)
    {
        if (paragraph.Contains('\n') || paragraph.Length > 90)
            return false;
        return ChapterHeadingRegex().IsMatch(paragraph.Trim());
    }

    [GeneratedRegex(@"\n\s*\n+")]
    private static partial Regex BlankLineSplitRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex SpaceRegex();

    [GeneratedRegex(@"^(?:\*\s*){3,}$|^(?:-\s*){3,}$|^(?:=\s*){3,}$")]
    private static partial Regex DividerRegex();

    [GeneratedRegex(@"^(?:(?:cap[íi]tulo|chapter|parte|part|libro|book|secci[óo]n|section)\s+[0-9IVXLCDMivxlcdm]+(?:\s*[:.\-–—].*)?|pr[óo]logo|prologue|ep[íi]logo|epilogue|introducci[óo]n|introduction)$", RegexOptions.IgnoreCase)]
    private static partial Regex ChapterHeadingRegex();
}
