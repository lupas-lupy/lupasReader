using LupasReader.Models;
using LupasReader.Services.Sources;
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
        if (source.Width <= 0 || source.Height <= 0)
            return new SKBitmap();

        var info = new SKImageInfo(source.Width, source.Height, SKColorType.Bgra8888, SKAlphaType.Unpremul);
        var result = new SKBitmap(info);
        try
        {
            // PeekPixels + ReadPixels converts ColorType and un-premultiplies alpha into Unpremul BGRA natively.
            using var srcPixmap = source.PeekPixels();
            if (srcPixmap is null || !srcPixmap.ReadPixels(info, result.GetPixels(), result.RowBytes, 0, 0))
            {
                result.Dispose();
                return source.Copy() ?? new SKBitmap();
            }

            var pixels = result.GetPixelSpan();
            int totalPx = result.Width * result.Height;
            if (totalPx == 0)
                return result;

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

            for (int i = 0; i < pixels.Length; i += 4)
            {
                pixels[i] = lutB[pixels[i]];
                pixels[i + 1] = lutG[pixels[i + 1]];
                pixels[i + 2] = lutR[pixels[i + 2]];
            }

            return result;
        }
        catch
        {
            result.Dispose();
            throw;
        }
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

    private static SKBitmap CloneOrThrow(SKBitmap bmp)
        => bmp.Copy() ?? throw new InvalidOperationException("No se pudo copiar la imagen.");

    private static SKBitmap EnsureBgra8888(SKBitmap source, out SKBitmap? owned)
    {
        if (source.ColorType == SKColorType.Bgra8888)
        {
            owned = null;
            return source;
        }

        owned = source.Copy(SKColorType.Bgra8888);
        if (owned is not null)
            return owned;

        owned = new SKBitmap(source.Width, source.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(owned);
        canvas.Clear(SKColors.Transparent);
        canvas.DrawBitmap(source, 0, 0);
        return owned;
    }

    private static SKBitmap CompositeOnWhite(SKBitmap source)
    {
        var flattened = new SKBitmap(source.Width, source.Height, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using var canvas = new SKCanvas(flattened);
        canvas.Clear(SKColors.White);
        canvas.DrawBitmap(source, 0, 0);
        return flattened;
    }

    public SKBitmap ApplyAutoCrop(SKBitmap source)
    {
        int sw = source.Width;
        int sh = source.Height;
        if (sw < 10 || sh < 10) return CloneOrThrow(source);

        var src = EnsureBgra8888(source, out var srcConverted);
        using var _ = srcConverted;

        var pixels = src.GetPixelSpan();
        int stride = sw * 4;
        if (pixels.Length < (long)sh * stride)
            return CloneOrThrow(source);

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
            return CloneOrThrow(source);

        var cropped = new SKBitmap(cropW, cropH, src.ColorType, src.AlphaType);
        using var canvas = new SKCanvas(cropped);
        canvas.DrawBitmap(src, new SKRect(left, top, right + 1, bottom + 1), new SKRect(0, 0, cropW, cropH));
        return cropped;
    }

    public byte[] CreateCoverJpeg(SKBitmap source, int maxW = 540, int maxH = 720, int quality = 85)
    {
        if (source.Width <= 0 || source.Height <= 0 || maxW <= 0 || maxH <= 0)
            return [];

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
            using var lbData = lbImg?.Encode(SKEncodedImageFormat.Jpeg, quality);
            return lbData?.ToArray() ?? [];
        }

        if (scaled.AlphaType != SKAlphaType.Opaque)
        {
            using var flattened = CompositeOnWhite(scaled);
            using var fImg = SKImage.FromBitmap(flattened);
            using var fData = fImg?.Encode(SKEncodedImageFormat.Jpeg, quality);
            return fData?.ToArray() ?? [];
        }

        using var img = SKImage.FromBitmap(scaled);
        using var data = img?.Encode(SKEncodedImageFormat.Jpeg, quality);
        return data?.ToArray() ?? [];
    }

    public SKBitmap CreateThumbnail(SKBitmap source, int maxW, int maxH)
    {
        if (source.Width <= 0 || source.Height <= 0 || maxW <= 0 || maxH <= 0)
            return new SKBitmap();

        float ratio = Math.Min(1f, Math.Min((float)maxW / source.Width, (float)maxH / source.Height));
        int w = Math.Max(1, (int)Math.Round(source.Width * ratio));
        int h = Math.Max(1, (int)Math.Round(source.Height * ratio));

        return source.Resize(new SKImageInfo(w, h), new SKSamplingOptions(SKFilterMode.Linear))
               ?? source.Copy()
               ?? new SKBitmap();
    }

    // ═══════════════════════════════════════════════════════════════
    // EXPORTACIÓN A CBZ / EPUB / PDF (SkiaSharp + C# puro)
    // ═══════════════════════════════════════════════════════════════

    public SKBitmap ProcessForExportBitmap(byte[] rawBytes, ExportOptions options, int? pageIndex = null)
    {
        // SEC-02: validar dimensiones (solo header) antes de materializar píxeles.
        var bounds = SKBitmap.DecodeBounds(rawBytes);
        if (!ComicSourceHelpers.IsWithinPixelLimits(bounds.Width, bounds.Height))
            throw new InvalidOperationException($"Imagen demasiado grande ({bounds.Width}×{bounds.Height}).");

        using var decoded = SKBitmap.Decode(rawBytes)
            ?? throw new InvalidOperationException("No se pudo decodificar la imagen.");
        if (decoded.Width <= 0 || decoded.Height <= 0)
            throw new InvalidOperationException("La imagen tiene dimensiones inválidas.");

        SKBitmap current = (decoded.ColorType == SKColorType.Bgra8888 && decoded.AlphaType == SKAlphaType.Unpremul
            ? decoded.Copy()
            : decoded.Copy(SKColorType.Bgra8888))
            ?? throw new InvalidOperationException("No se pudo preparar la imagen para exportar.");

        var ownedFilters = new List<SKColorFilter>();
        bool ownershipTransferred = false;
        try
        {
            var filters = options.Filters;
            int sharpLevel = Math.Clamp(filters.Sharp, 0, 10);

            // 1. Niveles automáticos (0.5% por canal)
            if (filters.AutoLevels)
            {
                var next = ApplyAutoLevels(current);
                current.Dispose();
                current = next;
            }

            // 2. Autorecorte de bordes
            if (filters.AutoCrop)
            {
                var next = ApplyAutoCrop(current);
                current.Dispose();
                current = next;
            }

            // 3. Rotación efectiva (por página si existe override, o global del cómic)
            int rawRot = pageIndex.HasValue ? filters.GetEffectiveRotation(pageIndex.Value) : filters.Rotation;
            int rot = ((rawRot % 360) + 360) % 360;
            if (rot != 0)
            {
                var rotated = ApplyRotation(current, rot);
                current.Dispose();
                current = rotated;
            }

            // 4. Escalado (CatmullRom / bicúbico de alta calidad, sin agrandar en maxWidth/maxHeight)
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

            // 5. Filtros de color (Brillo, Contraste, Exposición, Gamma, Temperatura, Saturación, Filtros rápidos)
            var colorFilter = BuildColorFilter(filters, ownedFilters);
            if (colorFilter is not null)
            {
                var filtered = new SKBitmap(current.Width, current.Height, current.ColorType, current.AlphaType);
                using (var canvas = new SKCanvas(filtered))
                using (var paint = new SKPaint { IsAntialias = true, ColorFilter = colorFilter })
                {
                    canvas.DrawBitmap(current, 0, 0, paint);
                }
                current.Dispose();
                current = filtered;
            }

            // 6. Filtro Sharp 3x3 después del escalado
            if (sharpLevel > 0)
            {
                var sharpened = ApplyConvolveSharp(current, sharpLevel);
                current.Dispose();
                current = sharpened;
            }

            ownershipTransferred = true;
            return current;
        }
        finally
        {
            foreach (var f in ownedFilters)
                f.Dispose();
            if (!ownershipTransferred)
                current.Dispose();
        }
    }

    public byte[] ProcessForExport(byte[] rawBytes, ExportOptions options, int? pageIndex = null)
    {
        using var current = ProcessForExportBitmap(rawBytes, options, pageIndex);

        // 7. Codificación de salida (WebP, PNG o JPG)
        int quality = Math.Clamp(options.Quality, 1, 100);
        var outFormat = options.Format.ToLowerInvariant() switch
        {
            "png" => SKEncodedImageFormat.Png,
            "jpg" or "jpeg" => SKEncodedImageFormat.Jpeg,
            _ => SKEncodedImageFormat.Webp
        };

        // SRC-11: componer sobre blanco antes de codificar a JPEG para no volver negra la transparencia.
        if (outFormat == SKEncodedImageFormat.Jpeg && current.AlphaType != SKAlphaType.Opaque)
        {
            using var flattened = CompositeOnWhite(current);
            using var fImage = SKImage.FromBitmap(flattened)
                ?? throw new InvalidOperationException("No se pudo crear la imagen para codificar.");
            using var fData = fImage.Encode(outFormat, quality)
                ?? throw new InvalidOperationException("No se pudo codificar la imagen exportada.");
            return fData.ToArray();
        }

        using var image = SKImage.FromBitmap(current)
            ?? throw new InvalidOperationException("No se pudo crear la imagen para codificar.");
        using var data = image.Encode(outFormat, quality)
            ?? throw new InvalidOperationException("No se pudo codificar la imagen exportada.");
        return data.ToArray();
    }

    public static SKColorFilter? BuildColorFilter(ComicImageSettings filters, List<SKColorFilter> ownedFilters)
    {
        SKColorFilter? colorFilter = null;
        SKColorFilter? Compose(SKColorFilter? inner, SKColorFilter? outer)
        {
            if (outer is null) return inner;
            ownedFilters.Add(outer);
            if (inner is null) return outer;
            var composed = SKColorFilter.CreateCompose(outer, inner);
            if (composed is not null)
                ownedFilters.Add(composed);
            return composed ?? outer;
        }

        if (filters.Brightness != 100 || filters.Contrast != 100)
        {
            float b = filters.Brightness / 100f;
            float c = filters.Contrast / 100f;
            float slope = b * c;
            float intercept = 0.5f * (1f - c);
            float[] matrix =
            [
                slope, 0, 0, 0, intercept,
                0, slope, 0, 0, intercept,
                0, 0, slope, 0, intercept,
                0, 0, 0, 1, 0
            ];
            colorFilter = Compose(colorFilter, SKColorFilter.CreateColorMatrix(matrix));
        }

        if (filters.BlackLevel != 0 || filters.Exposure != 0)
        {
            float black = filters.BlackLevel / 100f;
            float gain = MathF.Pow(2f, filters.Exposure / 10f);
            float intercept = -black * gain;
            float[] expMatrix =
            [
                gain, 0, 0, 0, intercept,
                0, gain, 0, 0, intercept,
                0, 0, gain, 0, intercept,
                0, 0, 0, 1, 0
            ];
            colorFilter = Compose(colorFilter, SKColorFilter.CreateColorMatrix(expMatrix));
        }

        if (filters.Gamma != 100)
        {
            float g = Math.Clamp(filters.Gamma / 100f, 0.3f, 2.5f);
            float invG = 1f / g;
            var alphaLut = new byte[256];
            var lut = new byte[256];
            for (int i = 0; i < 256; i++)
            {
                alphaLut[i] = (byte)i;
                lut[i] = (byte)Math.Clamp((int)Math.Round(Math.Pow(i / 255.0, invG) * 255.0), 0, 255);
            }
            colorFilter = Compose(colorFilter, SKColorFilter.CreateTable(alphaLut, lut, lut, lut));
        }

        if (filters.TempOriginal != filters.TempIntended)
        {
            var (or, og, ob) = KelvinToRgb(filters.TempOriginal);
            var (ir, ig, ib) = KelvinToRgb(filters.TempIntended);
            float sr = ir / MathF.Max(0.05f, or);
            float sg = ig / MathF.Max(0.05f, og);
            float sb = ib / MathF.Max(0.05f, ob);
            float lum = 0.299f * sr + 0.587f * sg + 0.114f * sb;
            if (lum > 0.01f)
            {
                sr /= lum;
                sg /= lum;
                sb /= lum;
            }
            float[] tempMatrix =
            [
                sr, 0, 0, 0, 0,
                0, sg, 0, 0, 0,
                0, 0, sb, 0, 0,
                0, 0, 0, 1, 0
            ];
            colorFilter = Compose(colorFilter, SKColorFilter.CreateColorMatrix(tempMatrix));
        }

        if (filters.Saturation != 100)
        {
            float s = Math.Clamp(filters.Saturation / 100f, 0f, 2f);
            float inv = 1f - s;
            float rw = 0.2126f * inv;
            float gw = 0.7152f * inv;
            float bw = 0.0722f * inv;
            float[] satMatrix =
            [
                rw + s, gw,     bw,     0, 0,
                rw,     gw + s, bw,     0, 0,
                rw,     gw,     bw + s, 0, 0,
                0,      0,      0,      1, 0
            ];
            colorFilter = Compose(colorFilter, SKColorFilter.CreateColorMatrix(satMatrix));
        }

        if (filters.GrayscaleCleanFilter)
        {
            float[] grayClean =
            [
                0.299f * 1.15f, 0.587f * 1.15f, 0.114f * 1.15f, 0, -0.03f,
                0.299f * 1.15f, 0.587f * 1.15f, 0.114f * 1.15f, 0, -0.03f,
                0.299f * 1.15f, 0.587f * 1.15f, 0.114f * 1.15f, 0, -0.03f,
                0, 0, 0, 1, 0
            ];
            colorFilter = Compose(colorFilter, SKColorFilter.CreateColorMatrix(grayClean));
        }

        if (filters.WarmPaperFilter)
        {
            float[] warm =
            [
                1.00f, 0, 0, 0, 0,
                0, 0.95f, 0, 0, 0,
                0, 0, 0.84f, 0, 0,
                0, 0, 0, 1, 0
            ];
            colorFilter = Compose(colorFilter, SKColorFilter.CreateColorMatrix(warm));
        }

        if (filters.InvertColorsFilter)
        {
            float[] invert =
            [
                -1, 0, 0, 0, 1,
                0, -1, 0, 0, 1,
                0, 0, -1, 0, 1,
                0, 0, 0, 1, 0
            ];
            colorFilter = Compose(colorFilter, SKColorFilter.CreateColorMatrix(invert));
        }

        return colorFilter;
    }

    private static (float R, float G, float B) KelvinToRgb(int kelvin)
    {
        double temp = Math.Clamp(kelvin, 1000, 40000) / 100.0;
        double r, g, b;

        if (temp <= 66.0)
        {
            r = 255.0;
            g = 99.4708025861 * Math.Log(temp) - 161.1195681661;
            b = temp <= 19.0 ? 0.0 : 138.5177312231 * Math.Log(temp - 10.0) - 305.0447927307;
        }
        else
        {
            r = 329.698727446 * Math.Pow(temp - 60.0, -0.1332047592);
            g = 288.1221695283 * Math.Pow(temp - 60.0, -0.0755148492);
            b = 255.0;
        }

        return (
            (float)(Math.Clamp(r, 0, 255) / 255.0),
            (float)(Math.Clamp(g, 0, 255) / 255.0),
            (float)(Math.Clamp(b, 0, 255) / 255.0));
    }

    private static SKBitmap ApplyRotation(SKBitmap source, int degrees)
    {
        bool swap = degrees is 90 or 270;
        int w = swap ? source.Height : source.Width;
        int h = swap ? source.Width : source.Height;
        var rotated = new SKBitmap(w, h, source.ColorType, source.AlphaType);
        using var canvas = new SKCanvas(rotated);
        canvas.Translate(w / 2f, h / 2f);
        canvas.RotateDegrees(degrees);
        canvas.Translate(-source.Width / 2f, -source.Height / 2f);
        canvas.DrawBitmap(source, 0, 0);
        return rotated;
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

    internal static SKBitmap ApplyConvolveSharp(SKBitmap source, int sharpLevel)
    {
        int w = source.Width;
        int h = source.Height;
        if (w < 2 || h < 2) return CloneOrThrow(source);

        var src = EnsureBgra8888(source, out var srcConverted);
        using var _ = srcConverted;

        float k = sharpLevel * 0.15f;
        float center = 1f + 4f * k;

        var dst = new SKBitmap(new SKImageInfo(w, h, SKColorType.Bgra8888, src.AlphaType));
        var srcPx = src.GetPixelSpan();
        var dstPx = dst.GetPixelSpan();
        int stride = w * 4;
        if (srcPx.Length < (long)h * stride || dstPx.Length < (long)h * stride)
            return CloneOrThrow(source);

        bool isPremul = src.AlphaType == SKAlphaType.Premul;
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

                byte alpha = srcPx[iC + 3];
                int maxChannel = isPremul ? alpha : 255;
                for (int ch = 0; ch < 3; ch++)
                {
                    float val = srcPx[iC + ch] * center
                              - k * (srcPx[iT + ch] + srcPx[iB + ch] + srcPx[iL + ch] + srcPx[iR + ch]);
                    dstPx[iC + ch] = (byte)Math.Clamp((int)Math.Round(val), 0, maxChannel);
                }
                dstPx[iC + 3] = alpha;
            }
        }

        return dst;
    }
}
