using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using SkiaSharp;

namespace LupasReader.Services.Ocr;

public static partial class OcrTextPostProcessor
{
    public static string CleanLine(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return "";

        string text = MultiSpaceRegex().Replace(raw.Trim(), " ");

        // Discard pure artwork/border noise (no letters or digits)
        bool hasAlphaNum = false;
        foreach (char c in text)
        {
            if (char.IsLetterOrDigit(c))
            {
                hasAlphaNum = true;
                break;
            }
        }
        if (!hasAlphaNum)
            return "";

        // Fix common comic-font confusion where '|' is misread for 'I'
        text = PipeToIRegex().Replace(text, "I");

        // Remove stray spaces before punctuation for cleaner display & TTS prosody
        text = SpaceBeforePunctRegex().Replace(text, "$1");

        return text.Trim();
    }

    public static string JoinLinesWithParagraphBreaks(IReadOnlyList<(string Text, OcrTextRegion? Rect)> lines)
    {
        if (lines.Count == 0) return "";

        var cleaned = new List<(string Text, OcrTextRegion? Rect)>(lines.Count);
        foreach (var item in lines)
        {
            string c = CleanLine(item.Text);
            if (!string.IsNullOrEmpty(c))
                cleaned.Add((c, item.Rect));
        }

        if (cleaned.Count == 0) return "";
        if (cleaned.Count == 1) return cleaned[0].Text;

        var sb = new StringBuilder(cleaned[0].Text);
        for (int i = 1; i < cleaned.Count; i++)
        {
            var prevRect = cleaned[i - 1].Rect;
            var currRect = cleaned[i].Rect;
            bool isNewParagraph = false;

            if (prevRect is not null && currRect is not null)
            {
                double maxH = Math.Max(prevRect.Height, currRect.Height);
                double vGap = currRect.Y - (prevRect.Y + prevRect.Height);
                double hOverlap = Math.Min(prevRect.X + prevRect.Width, currRect.X + currRect.Width)
                                - Math.Max(prevRect.X, currRect.X);
                bool jumpedUp = (currRect.Y + currRect.Height * 0.5) < prevRect.Y;

                isNewParagraph = vGap > maxH * 0.45 || hOverlap <= 0 || jumpedUp;
            }

            if (isNewParagraph)
            {
                sb.Append(Environment.NewLine).Append(Environment.NewLine).Append(cleaned[i].Text);
            }
            else if (TryDehyphenateAppend(sb, cleaned[i].Text))
            {
                // Appended without hyphen
            }
            else
            {
                sb.Append(Environment.NewLine).Append(cleaned[i].Text);
            }
        }

        return sb.ToString();
    }

    public static string JoinBlockLinesForSpeech(IReadOnlyList<string> lines)
    {
        if (lines.Count == 0) return "";

        var sb = new StringBuilder();
        foreach (var raw in lines)
        {
            string c = CleanLine(raw);
            if (string.IsNullOrEmpty(c)) continue;

            if (sb.Length == 0)
            {
                sb.Append(c);
            }
            else if (!TryDehyphenateAppend(sb, c))
            {
                sb.Append(' ').Append(c);
            }
        }

        return sb.ToString();
    }

    public static string FormatScannedBubbleText(string? rawText)
    {
        if (string.IsNullOrWhiteSpace(rawText))
            return "";

        string normalized = rawText.Replace("\r\n", "\n", StringComparison.Ordinal)
                                   .Replace('\r', '\n');
        var rawParagraphs = normalized.Split(["\n\n"], StringSplitOptions.RemoveEmptyEntries);
        var formatted = new List<string>(rawParagraphs.Length);

        foreach (var para in rawParagraphs)
        {
            var lines = para.Split('\n', StringSplitOptions.RemoveEmptyEntries);
            string joined = JoinBlockLinesForSpeech(lines);
            if (!string.IsNullOrEmpty(joined))
                formatted.Add(joined.ToLower(CultureInfo.CurrentCulture));
        }

        return string.Join(Environment.NewLine + Environment.NewLine, formatted);
    }

    private static bool TryDehyphenateAppend(StringBuilder sb, string nextLine)
    {
        if (sb.Length < 2 || string.IsNullOrEmpty(nextLine))
            return false;

        if (sb[^1] == '-' && char.IsLetter(sb[^2]) && char.IsLetter(nextLine[0]))
        {
            sb.Length -= 1;
            sb.Append(nextLine);
            return true;
        }
        return false;
    }

    [GeneratedRegex(@"\s{2,}")]
    private static partial Regex MultiSpaceRegex();

    [GeneratedRegex(@"(?<=^|\s)\|(?=\s|[A-Za-zÀ-ÿ'’]|$)|(?<=[A-Za-zÀ-ÿ])\|(?=[A-Za-zÀ-ÿ\s]|$)")]
    private static partial Regex PipeToIRegex();

    [GeneratedRegex(@"\s+([?!,.;:])")]
    private static partial Regex SpaceBeforePunctRegex();

    /// <summary>
    /// Isolates the clean interior of a speech bubble around <paramref name="seedRect"/>
    /// by flood-filling the light bubble background and masking out exterior artwork and the curved bubble border.
    /// Returns null if the region is not a light-background bubble (caller should fall back to rectangular crop).
    /// </summary>
    public static unsafe SKBitmap? ExtractCleanBubbleBitmap(SKBitmap panelCrop, SKRect seedRect)
    {
        if (panelCrop.Width <= 0 || panelCrop.Height <= 0 || seedRect.IsEmpty)
            return null;

        int marginX = Math.Max(32, (int)(seedRect.Width * 0.25));
        int marginY = Math.Max(48, (int)(seedRect.Height * 0.55));
        int left = Math.Max(0, (int)Math.Floor(seedRect.Left) - marginX);
        int top = Math.Max(0, (int)Math.Floor(seedRect.Top) - marginY);
        int right = Math.Min(panelCrop.Width, (int)Math.Ceiling(seedRect.Right) + marginX);
        int bottom = Math.Min(panelCrop.Height, (int)Math.Ceiling(seedRect.Bottom) + marginY);

        int w = right - left;
        int h = bottom - top;
        if (w < 16 || h < 16)
            return null;

        using var sub = new SKBitmap(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul));
        using (var c = new SKCanvas(sub))
        {
            c.Clear(SKColors.White);
            using var img = SKImage.FromBitmap(panelCrop);
            if (img is null) return null;
            c.DrawImage(img, new SKRect(left, top, right, bottom), new SKRect(0, 0, w, h));
            c.Flush();
        }

        IntPtr srcPixels = sub.GetPixels();
        if (srcPixels == IntPtr.Zero)
            return null;

        byte* srcPtr = (byte*)srcPixels.ToPointer();
        int rowBytes = sub.RowBytes;
        int total = w * h;
        var isLight = new bool[total];

        for (int y = 0; y < h; y++)
        {
            byte* row = srcPtr + y * rowBytes;
            int off = y * w;
            for (int x = 0; x < w; x++)
            {
                int b = row[x * 4 + 0];
                int g = row[x * 4 + 1];
                int r = row[x * 4 + 2];
                int lum = (r * 299 + g * 587 + b * 114) / 1000;
                isLight[off + x] = lum >= 200;
            }
        }

        int sx0 = Math.Clamp((int)Math.Floor(seedRect.Left) - left, 0, w - 1);
        int sy0 = Math.Clamp((int)Math.Floor(seedRect.Top) - top, 0, h - 1);
        int sx1 = Math.Clamp((int)Math.Ceiling(seedRect.Right) - left, sx0 + 1, w);
        int sy1 = Math.Clamp((int)Math.Ceiling(seedRect.Bottom) - top, sy0 + 1, h);

        int seedArea = (sx1 - sx0) * (sy1 - sy0);
        int lightInSeed = 0;
        for (int y = sy0; y < sy1; y++)
            for (int x = sx0; x < sx1; x++)
                if (isLight[y * w + x]) lightInSeed++;

        if (seedArea <= 0 || lightInSeed < seedArea * 0.10)
            return null;

        // Flood Fill 1: expand across the light speech-bubble interior
        var bubbleBg = new bool[total];
        var queue = new Queue<int>(1024);
        for (int y = sy0; y < sy1; y++)
        {
            for (int x = sx0; x < sx1; x++)
            {
                int idx = y * w + x;
                if (isLight[idx] && !bubbleBg[idx])
                {
                    bubbleBg[idx] = true;
                    queue.Enqueue(idx);
                }
            }
        }

        while (queue.Count > 0)
        {
            int idx = queue.Dequeue();
            int x = idx % w;
            int y = idx / w;
            if (x > 0) { int n = idx - 1; if (isLight[n] && !bubbleBg[n]) { bubbleBg[n] = true; queue.Enqueue(n); } }
            if (x + 1 < w) { int n = idx + 1; if (isLight[n] && !bubbleBg[n]) { bubbleBg[n] = true; queue.Enqueue(n); } }
            if (y > 0) { int n = idx - w; if (isLight[n] && !bubbleBg[n]) { bubbleBg[n] = true; queue.Enqueue(n); } }
            if (y + 1 < h) { int n = idx + w; if (isLight[n] && !bubbleBg[n]) { bubbleBg[n] = true; queue.Enqueue(n); } }
        }

        // Flood Fill 2: mark outer artwork and bubble outline starting from outer edges on !bubbleBg
        var isExterior = new bool[total];
        void TryExt(int x, int y)
        {
            int idx = y * w + x;
            if (!bubbleBg[idx] && !isExterior[idx])
            {
                isExterior[idx] = true;
                queue.Enqueue(idx);
            }
        }

        for (int x = 0; x < w; x++) { TryExt(x, 0); TryExt(x, h - 1); }
        for (int y = 0; y < h; y++) { TryExt(0, y); TryExt(w - 1, y); }

        while (queue.Count > 0)
        {
            int idx = queue.Dequeue();
            int x = idx % w;
            int y = idx / w;
            if (x > 0) TryExt(x - 1, y);
            if (x + 1 < w) TryExt(x + 1, y);
            if (y > 0) TryExt(x, y - 1);
            if (y + 1 < h) TryExt(x, y + 1);
        }

        int minX = w, minY = h, maxX = -1, maxY = -1;
        for (int y = 0; y < h; y++)
        {
            int off = y * w;
            for (int x = 0; x < w; x++)
            {
                if (!isExterior[off + x])
                {
                    if (x < minX) minX = x;
                    if (x > maxX) maxX = x;
                    if (y < minY) minY = y;
                    if (y > maxY) maxY = y;
                }
            }
        }

        int outW = maxX - minX + 1;
        int outH = maxY - minY + 1;
        if (maxX < minX || outW < 12 || outH < 10)
            return null;

        var clean = new SKBitmap(new SKImageInfo(outW, outH, SKColorType.Bgra8888, SKAlphaType.Premul));
        using (var c = new SKCanvas(clean))
            c.Clear(SKColors.White);

        IntPtr dstPixels = clean.GetPixels();
        if (dstPixels == IntPtr.Zero)
        {
            clean.Dispose();
            return null;
        }

        byte* dstPtr = (byte*)dstPixels.ToPointer();
        int dstRowBytes = clean.RowBytes;
        for (int y = 0; y < outH; y++)
        {
            int sy = minY + y;
            byte* sRow = srcPtr + sy * rowBytes;
            byte* dRow = dstPtr + y * dstRowBytes;
            int off = sy * w;
            for (int x = 0; x < outW; x++)
            {
                int sx = minX + x;
                if (!isExterior[off + sx])
                {
                    dRow[x * 4 + 0] = sRow[sx * 4 + 0];
                    dRow[x * 4 + 1] = sRow[sx * 4 + 1];
                    dRow[x * 4 + 2] = sRow[sx * 4 + 2];
                    dRow[x * 4 + 3] = 255;
                }
            }
        }

        return clean;
    }

    public static unsafe SKBitmap? ExtractMissedInkStrip(SKBitmap cleanBubble, int yStart, int yEnd)
    {
        if (cleanBubble is null || cleanBubble.Width <= 0 || cleanBubble.Height <= 0)
            return null;

        SKBitmap? converted = null;
        try
        {
            SKBitmap bgra = cleanBubble;
            if (cleanBubble.ColorType != SKColorType.Bgra8888)
            {
                converted = cleanBubble.Copy(SKColorType.Bgra8888);
                if (converted is null)
                    return null;
                bgra = converted;
            }

            int w = bgra.Width;
            int h = bgra.Height;
            int ys = Math.Clamp(yStart, 0, h);
            int ye = Math.Clamp(yEnd, 0, h);
            if (ye - ys < 6 || w < 10) return null;

            IntPtr pixels = bgra.GetPixels();
            if (pixels == IntPtr.Zero)
                return null;

            byte* ptr = (byte*)pixels.ToPointer();
            int rowBytes = bgra.RowBytes;
            int minX = w, minY = ye, maxX = -1, maxY = -1;
            int inkCount = 0;

            for (int y = ys; y < ye; y++)
            {
                byte* row = ptr + y * rowBytes;
                for (int x = 0; x < w; x++)
                {
                    int lum = (row[x * 4 + 2] * 299 + row[x * 4 + 1] * 587 + row[x * 4 + 0] * 114) / 1000;
                    if (lum < 170)
                    {
                        inkCount++;
                        if (x < minX) minX = x;
                        if (x > maxX) maxX = x;
                        if (y < minY) minY = y;
                        if (y > maxY) maxY = y;
                    }
                }
            }

            if (inkCount < 15 || maxX < minX || (maxX - minX + 1) < 10 || (maxY - minY + 1) < 5)
                return null;

            int left = Math.Max(0, minX - 2);
            int top = Math.Max(ys, minY - 2);
            int right = Math.Min(w, maxX + 3);
            int bottom = Math.Min(ye, maxY + 3);
            int cw = right - left;
            int ch = bottom - top;
            if (cw < 10 || ch < 6) return null;

            const int margin = 6;
            var strip = new SKBitmap(new SKImageInfo(cw + margin * 2, ch + margin * 2, SKColorType.Bgra8888, SKAlphaType.Premul));
            using (var c = new SKCanvas(strip))
            {
                c.Clear(SKColors.White);
                using var img = SKImage.FromBitmap(bgra);
                if (img is not null)
                    c.DrawImage(img, new SKRect(left, top, right, bottom), new SKRect(margin, margin, margin + cw, margin + ch));
                c.Flush();
            }
            return strip;
        }
        finally
        {
            converted?.Dispose();
        }
    }
}
