using LupasReader.Models;
using SkiaSharp;

namespace LupasReader.Services;

public sealed class ImageProcessingService
{
    private const int AutoCropBgThreshold = 15;

    // ═══════════════════════════════════════════════════════════════
    // VISOR EN TIEMPO REAL (SkiaSharp)
    // ═══════════════════════════════════════════════════════════════

    public SKBitmap ApplyAutoLevels(SKBitmap source)
    {
        var info = new SKImageInfo(source.Width, source.Height, SKColorType.Bgra8888, SKAlphaType.Unpremul);
        var result = new SKBitmap(info);

        using var srcConverted = source.ColorType == SKColorType.Bgra8888
            ? null
            : source.Copy(SKColorType.Bgra8888);
        var src = srcConverted ?? source;

        var pixels = src.GetPixelSpan();
        int totalPx = src.Width * src.Height;
        if (totalPx == 0)
        {
            src.CopyTo(result);
            return result;
        }

        var hR = new int[256];
        var hG = new int[256];
        var hB = new int[256];

        for (int i = 0; i < pixels.Length; i += 4)
        {
            hB[pixels[i]]++;
            hG[pixels[i + 1]]++;
            hR[pixels[i + 2]]++;
        }

        int clip = (int)(totalPx * 0.005);
        var lutR = BuildLut(hR, clip);
        var lutG = BuildLut(hG, clip);
        var lutB = BuildLut(hB, clip);

        var dst = result.GetPixelSpan();
        for (int i = 0; i < pixels.Length; i += 4)
        {
            dst[i] = lutB[pixels[i]];
            dst[i + 1] = lutG[pixels[i + 1]];
            dst[i + 2] = lutR[pixels[i + 2]];
            dst[i + 3] = pixels[i + 3];
        }

        return result;
    }

    private static byte[] BuildLut(int[] hist, int clip)
    {
        int lo = 0, hi = 255, sum = 0;
        for (int i = 0; i < 256; i++)
        {
            sum += hist[i];
            if (sum > clip) { lo = i; break; }
        }

        sum = 0;
        for (int i = 255; i >= 0; i--)
        {
            sum += hist[i];
            if (sum > clip) { hi = i; break; }
        }

        hi = Math.Max(hi, lo + 1);
        float range = hi - lo;
        var lut = new byte[256];
        for (int i = 0; i < 256; i++)
        {
            float t = Math.Clamp((i - lo) / range, 0f, 1f);
            lut[i] = (byte)Math.Round(t * 255f);
        }
        return lut;
    }

    public SKBitmap ApplyAutoCrop(SKBitmap source)
    {
        using var srcConverted = source.ColorType == SKColorType.Bgra8888
            ? null
            : source.Copy(SKColorType.Bgra8888);
        var src = srcConverted ?? source;

        int sw = src.Width;
        int sh = src.Height;
        if (sw < 10 || sh < 10) return source.Copy();

        var pixels = src.GetPixelSpan();
        int stride = sw * 4;

        // Muestrear 3 esquinas (B, G, R)
        int iTL = 0;
        int iTR = (sw - 1) * 4;
        int iBL = (sh - 1) * stride;

        int bgB = (int)Math.Round((pixels[iTL] + pixels[iTR] + pixels[iBL]) / 3.0);
        int bgG = (int)Math.Round((pixels[iTL + 1] + pixels[iTR + 1] + pixels[iBL + 1]) / 3.0);
        int bgR = (int)Math.Round((pixels[iTL + 2] + pixels[iTR + 2] + pixels[iBL + 2]) / 3.0);

        static bool IsBgRow(ReadOnlySpan<byte> px, int y, int sw, int stride, int bgB, int bgG, int bgR)
        {
            int rowOff = y * stride;
            for (int x = 0; x < sw; x++)
            {
                int i = rowOff + x * 4;
                if (Math.Abs(px[i] - bgB) > AutoCropBgThreshold ||
                    Math.Abs(px[i + 1] - bgG) > AutoCropBgThreshold ||
                    Math.Abs(px[i + 2] - bgR) > AutoCropBgThreshold)
                    return false;
            }
            return true;
        }

        static bool IsBgCol(ReadOnlySpan<byte> px, int x, int sh, int stride, int bgB, int bgG, int bgR)
        {
            int colOff = x * 4;
            for (int y = 0; y < sh; y++)
            {
                int i = y * stride + colOff;
                if (Math.Abs(px[i] - bgB) > AutoCropBgThreshold ||
                    Math.Abs(px[i + 1] - bgG) > AutoCropBgThreshold ||
                    Math.Abs(px[i + 2] - bgR) > AutoCropBgThreshold)
                    return false;
            }
            return true;
        }

        int top = 0, bottom = sh - 1, left = 0, right = sw - 1;
        while (top < sh && IsBgRow(pixels, top, sw, stride, bgB, bgG, bgR)) top++;
        while (bottom > top && IsBgRow(pixels, bottom, sw, stride, bgB, bgG, bgR)) bottom--;
        while (left < sw && IsBgCol(pixels, left, sh, stride, bgB, bgG, bgR)) left++;
        while (right > left && IsBgCol(pixels, right, sh, stride, bgB, bgG, bgR)) right--;

        int cropW = right - left + 1;
        int cropH = bottom - top + 1;
        if (cropW < 10 || cropH < 10 || (cropW == sw && cropH == sh))
            return source.Copy();

        var cropped = new SKBitmap(cropW, cropH, src.ColorType, src.AlphaType);
        using var canvas = new SKCanvas(cropped);
        canvas.DrawBitmap(src, new SKRect(left, top, right + 1, bottom + 1), new SKRect(0, 0, cropW, cropH));
        return cropped;
    }

    public byte[] CreateCoverJpeg(SKBitmap source, int maxW = 540, int maxH = 720, int quality = 85)
    {
        float ratio = Math.Min(1f, Math.Min((float)maxW / source.Width, (float)maxH / source.Height));
        int w = Math.Max(1, (int)Math.Round(source.Width * ratio));
        int h = Math.Max(1, (int)Math.Round(source.Height * ratio));

        using var resized = source.Resize(new SKImageInfo(w, h), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        var scaled = resized ?? source;

        if (source.Width > source.Height)
        {
            using var letterboxed = new SKBitmap(maxW, maxH, SKColorType.Rgba8888, SKAlphaType.Opaque);
            using var canvas = new SKCanvas(letterboxed);
            canvas.Clear(SKColors.Black);
            float x = (maxW - scaled.Width) / 2f;
            float y = (maxH - scaled.Height) / 2f;
            canvas.DrawBitmap(scaled, x, y);

            using var lbImg = SKImage.FromBitmap(letterboxed);
            using var lbData = lbImg.Encode(SKEncodedImageFormat.Jpeg, quality);
            return lbData.ToArray();
        }

        using var img = SKImage.FromBitmap(scaled);
        using var data = img.Encode(SKEncodedImageFormat.Jpeg, quality);
        return data.ToArray();
    }

    public SKBitmap CreateThumbnail(SKBitmap source, int maxW, int maxH)
    {
        float ratio = Math.Min(1f, Math.Min((float)maxW / source.Width, (float)maxH / source.Height));
        int w = Math.Max(1, (int)Math.Round(source.Width * ratio));
        int h = Math.Max(1, (int)Math.Round(source.Height * ratio));

        return source.Resize(new SKImageInfo(w, h), new SKSamplingOptions(SKFilterMode.Linear)) ?? source.Copy();
    }

    // ═══════════════════════════════════════════════════════════════
    // EXPORTACIÓN A CBZ (SkiaSharp + C# puro)
    // ═══════════════════════════════════════════════════════════════

    public byte[] ProcessForExport(byte[] rawBytes, ExportOptions options)
    {
        using var decoded = SKBitmap.Decode(rawBytes)
            ?? throw new InvalidOperationException("No se pudo decodificar la imagen.");

        SKBitmap current = decoded.ColorType == SKColorType.Bgra8888 && decoded.AlphaType == SKAlphaType.Unpremul
            ? decoded.Copy()
            : decoded.Copy(SKColorType.Bgra8888);

        try
        {
            var filters = options.Filters;
            int brightness = Math.Clamp(filters.Brightness, 0, 200);
            int contrast = Math.Clamp(filters.Contrast, 0, 200);
            int sharpLevel = Math.Clamp(filters.Sharp, 0, 10);

            // 1. Niveles automáticos (0.5% por canal)
            if (filters.AutoLevels)
            {
                var next = ApplyAutoLevels(current);
                current.Dispose();
                current = next;
            }

            // 2. Escalado (CatmullRom / bicúbico de alta calidad, sin agrandar en maxWidth/maxHeight)
            var (targetW, targetH) = ComputeExportSize(current.Width, current.Height, options.ScaleMode, options.ScaleValue);
            if (targetW != current.Width || targetH != current.Height)
            {
                var targetInfo = new SKImageInfo(targetW, targetH, SKColorType.Bgra8888, current.AlphaType);
                var resized = current.Resize(targetInfo, new SKSamplingOptions(SKCubicResampler.CatmullRom));
                if (resized is not null)
                {
                    current.Dispose();
                    current = resized;
                }
            }

            // 3. Brillo y contraste (preservando canal alfa)
            if (brightness != 100 || contrast != 100)
            {
                ApplyBrightnessContrastInPlace(current, brightness, contrast);
            }

            // 4. Filtro Sharp 3x3 después del escalado
            if (sharpLevel > 0)
            {
                var sharpened = ApplyConvolveSharp(current, sharpLevel);
                current.Dispose();
                current = sharpened;
            }

            // 5. Codificación de salida (WebP o PNG)
            int quality = Math.Clamp(options.Quality, 1, 100);
            var outFormat = string.Equals(options.Format, "png", StringComparison.OrdinalIgnoreCase)
                ? SKEncodedImageFormat.Png
                : SKEncodedImageFormat.Webp;

            using var image = SKImage.FromBitmap(current);
            using var data = image.Encode(outFormat, quality);
            return data.ToArray();
        }
        finally
        {
            current.Dispose();
        }
    }

    private static (int W, int H) ComputeExportSize(int origW, int origH, string scaleMode, int scaleValue)
    {
        if (scaleValue <= 0) return (origW, origH);

        if (string.Equals(scaleMode, "percent", StringComparison.OrdinalIgnoreCase))
        {
            if (scaleValue >= 100) return (origW, origH);
            return (
                Math.Max(1, (int)Math.Round(origW * (scaleValue / 100.0))),
                Math.Max(1, (int)Math.Round(origH * (scaleValue / 100.0))));
        }

        if (string.Equals(scaleMode, "maxWidth", StringComparison.OrdinalIgnoreCase) && origW > scaleValue)
        {
            return (scaleValue, Math.Max(1, (int)Math.Round(origH * (scaleValue / (double)origW))));
        }

        if (string.Equals(scaleMode, "maxHeight", StringComparison.OrdinalIgnoreCase) && origH > scaleValue)
        {
            return (Math.Max(1, (int)Math.Round(origW * (scaleValue / (double)origH))), scaleValue);
        }

        return (origW, origH);
    }

    private static void ApplyBrightnessContrastInPlace(SKBitmap bmp, int brightness, int contrast)
    {
        float b = brightness / 100f;
        float c = contrast / 100f;
        float slope = b * c;
        float intercept = 127.5f * (1f - c);

        var lut = new byte[256];
        for (int i = 0; i < 256; i++)
        {
            lut[i] = (byte)Math.Clamp((int)Math.Round(i * slope + intercept), 0, 255);
        }

        var pixels = bmp.GetPixelSpan();
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = lut[pixels[i]];
            pixels[i + 1] = lut[pixels[i + 1]];
            pixels[i + 2] = lut[pixels[i + 2]];
        }
    }

    private static SKBitmap ApplyConvolveSharp(SKBitmap src, int sharpLevel)
    {
        int w = src.Width;
        int h = src.Height;
        if (w < 2 || h < 2) return src.Copy();

        float k = sharpLevel * 0.15f;
        float center = 1f + 4f * k;

        var dst = new SKBitmap(new SKImageInfo(w, h, SKColorType.Bgra8888, src.AlphaType));
        var srcPx = src.GetPixelSpan();
        var dstPx = dst.GetPixelSpan();
        int stride = w * 4;

        for (int y = 0; y < h; y++)
        {
            int yTop = Math.Max(0, y - 1) * stride;
            int yMid = y * stride;
            int yBot = Math.Min(h - 1, y + 1) * stride;

            for (int x = 0; x < w; x++)
            {
                int xL = Math.Max(0, x - 1) * 4;
                int xC = x * 4;
                int xR = Math.Min(w - 1, x + 1) * 4;

                int iC = yMid + xC;
                int iT = yTop + xC;
                int iB = yBot + xC;
                int iL = yMid + xL;
                int iR = yMid + xR;

                for (int ch = 0; ch < 3; ch++)
                {
                    float val = srcPx[iC + ch] * center
                              - k * (srcPx[iT + ch] + srcPx[iB + ch] + srcPx[iL + ch] + srcPx[iR + ch]);
                    dstPx[iC + ch] = (byte)Math.Clamp((int)Math.Round(val), 0, 255);
                }
                dstPx[iC + 3] = srcPx[iC + 3];
            }
        }

        return dst;
    }
}
