using LupasReader.Services.Sources;
using SkiaSharp;

namespace LupasReader.Services.Epub;

/// <summary>
/// Renderiza la primera página de un libro electrónico como portada JPEG cuando el archivo no incluye portada propia.
/// </summary>
public static class EpubCoverRenderer
{
    public static byte[]? RenderFirstPageCover(EpubBook book, int width = 540, int height = 720)
    {
        if (width <= 0 || height <= 0 || book.Chapters.Count == 0)
            return null;

        IReadOnlyList<EpubContentBlock> blocks = [];
        int maxProbe = Math.Min(3, book.Chapters.Count);
        for (int i = 0; i < maxProbe; i++)
        {
            var candidate = book.ReadChapterBlocks(i);
            if (HasRenderableContent(candidate))
            {
                blocks = candidate;
                break;
            }
        }

        if (blocks.Count == 0)
            return null;

        using var surfaceBmp = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(surfaceBmp);
        canvas.Clear(new SKColor(250, 249, 245)); // Papel claro #FAF9F5

        using var borderPaint = new SKPaint
        {
            Color = new SKColor(220, 216, 206),
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 2,
            IsAntialias = true
        };
        canvas.DrawRect(1, 1, width - 2, height - 2, borderPaint);

        const float padX = 36f;
        const float padTop = 40f;
        const float padBottom = 36f;
        float contentWidth = width - padX * 2f;
        float maxY = height - padBottom;
        float y = padTop;
        bool isFirstBlock = true;

        foreach (var block in blocks)
        {
            if (y >= maxY - 12f)
                break;

            if (block.Kind == EpubBlockKind.Image && !string.IsNullOrWhiteSpace(block.ImagePath))
            {
                byte[]? imgBytes = book.ReadResourceBytes(block.ImagePath);
                if (imgBytes is { Length: > 0 })
                {
                    using var imgBmp = ComicSourceHelpers.DecodeBitmap(imgBytes);
                    if (imgBmp is { Width: > 0, Height: > 0 })
                    {
                        float availH = isFirstBlock ? (maxY - y) : Math.Min(maxY - y, height * 0.45f);
                        if (availH >= 40f)
                        {
                            float scale = Math.Min(contentWidth / imgBmp.Width, availH / imgBmp.Height);
                            if (scale > 1f && !isFirstBlock)
                                scale = 1f;

                            float drawW = imgBmp.Width * scale;
                            float drawH = imgBmp.Height * scale;
                            float drawX = padX + (contentWidth - drawW) / 2f;
                            var dest = new SKRect(drawX, y, drawX + drawW, y + drawH);

                            using var imgPaint = new SKPaint { IsAntialias = true };
                            using var img = SKImage.FromBitmap(imgBmp);
                            if (img is not null)
                            {
                                canvas.DrawImage(img, dest, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear), imgPaint);
                                y += drawH + 14f;
                                isFirstBlock = false;
                                continue;
                            }
                        }
                    }
                }
            }

            if (block.Kind == EpubBlockKind.Divider)
            {
                using var divPaint = new SKPaint
                {
                    Color = new SKColor(200, 195, 184),
                    StrokeWidth = 1.5f,
                    IsAntialias = true
                };
                float lineY = y + 8f;
                canvas.DrawLine(padX + contentWidth * 0.2f, lineY, padX + contentWidth * 0.8f, lineY, divPaint);
                y += 20f;
                isFirstBlock = false;
                continue;
            }

            string text = ExtractBlockText(block);
            if (string.IsNullOrWhiteSpace(text))
                continue;

            var (fontSize, style, color, indent, extraTop, paraGap) = block.Kind switch
            {
                EpubBlockKind.Heading1 => (26f, SKFontStyle.Bold, new SKColor(27, 27, 34), 0f, isFirstBlock ? 0f : 10f, 14f),
                EpubBlockKind.Heading2 => (21f, SKFontStyle.Bold, new SKColor(34, 34, 44), 0f, isFirstBlock ? 0f : 8f, 12f),
                EpubBlockKind.Heading3 => (18f, SKFontStyle.Bold, new SKColor(42, 42, 53), 0f, isFirstBlock ? 0f : 6f, 10f),
                EpubBlockKind.Quote => (15.5f, SKFontStyle.Italic, new SKColor(74, 74, 88), 16f, 2f, 10f),
                EpubBlockKind.ListItem => (15.5f, SKFontStyle.Normal, new SKColor(31, 31, 36), 14f, 0f, 8f),
                _ => (16f, SKFontStyle.Normal, new SKColor(31, 31, 36), 0f, 0f, 10f)
            };

            if (block.Kind == EpubBlockKind.ListItem)
                text = "• " + text.TrimStart();

            y += extraTop;
            if (y >= maxY - fontSize)
                break;

            using var typeface = SKTypeface.FromFamilyName(null, style);
            using var font = new SKFont(typeface, fontSize) { Subpixel = true };
            using var textPaint = new SKPaint
            {
                Color = color,
                IsAntialias = true
            };

            float lineHeight = fontSize * 1.42f;
            float blockStartY = y;
            float drawWidth = contentWidth - indent;
            var lines = WrapText(text, font, drawWidth);

            foreach (var line in lines)
            {
                if (y + lineHeight > maxY)
                    break;

                canvas.DrawText(line, padX + indent, y + fontSize, SKTextAlign.Left, font, textPaint);
                y += lineHeight;
            }

            if (block.Kind == EpubBlockKind.Quote && y > blockStartY)
            {
                using var quoteBar = new SKPaint
                {
                    Color = new SKColor(184, 178, 166),
                    StrokeWidth = 3f,
                    IsAntialias = true
                };
                canvas.DrawLine(padX + 4f, blockStartY + 2f, padX + 4f, y - 4f, quoteBar);
            }

            y += paraGap;
            isFirstBlock = false;
        }

        using var outImg = SKImage.FromBitmap(surfaceBmp);
        if (outImg is null) return null;
        using var data = outImg.Encode(SKEncodedImageFormat.Jpeg, 88);
        return data?.ToArray();
    }

    private static bool HasRenderableContent(IReadOnlyList<EpubContentBlock> blocks)
    {
        foreach (var b in blocks)
        {
            if (b.Kind == EpubBlockKind.Image && !string.IsNullOrWhiteSpace(b.ImagePath))
                return true;
            if (!string.IsNullOrWhiteSpace(ExtractBlockText(b)))
                return true;
        }
        return false;
    }

    private static string ExtractBlockText(EpubContentBlock block)
    {
        if (block.Kind == EpubBlockKind.Table && block.TableRows is { Count: > 0 })
        {
            return string.Join("\n", block.TableRows.Take(6).Select(r =>
                string.Join(" | ", r.Cells.Select(c => string.Concat(c.Inlines.Select(i => i.Text)).Trim()))));
        }

        return string.Concat(block.Inlines.Select(i => i.Text)).Trim();
    }

    private static List<string> WrapText(string text, SKFont font, float maxWidth)
    {
        var result = new List<string>();
        foreach (var rawParagraph in text.Split('\n'))
        {
            var words = rawParagraph.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 0)
            {
                result.Add("");
                continue;
            }

            string current = words[0];
            for (int i = 1; i < words.Length; i++)
            {
                string candidate = current + " " + words[i];
                if (font.MeasureText(candidate) <= maxWidth)
                {
                    current = candidate;
                }
                else
                {
                    result.Add(current);
                    current = words[i];
                }
            }
            result.Add(current);
        }
        return result;
    }
}
