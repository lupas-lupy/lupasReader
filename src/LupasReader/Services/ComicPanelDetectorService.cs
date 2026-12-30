using SkiaSharp;

namespace LupasReader.Services;

public sealed class ComicPanelDetectorService
{
    private const int AnalysisMaxDim = 1200;

    public IReadOnlyList<SKRectI> DetectPanels(SKBitmap bitmap, bool mangaMode)
    {
        if (bitmap.Width <= 0 || bitmap.Height <= 0)
            return [];

        var fullPage = new SKRectI(0, 0, bitmap.Width, bitmap.Height);
        if (bitmap.Width < 120 || bitmap.Height < 120)
            return [fullPage];

        // Tiras Webtoon muy altas: escalar por ancho y detectar franjas horizontales
        // separadas por calles continuas para no aplastar el contenido en AnalysisMaxDim.
        if (bitmap.Height > bitmap.Width * 2.5)
            return DetectPanelsForTallStrip(bitmap);

        // 1. Preprocesado con SkiaSharp: reescalado + escala de grises + suavizado gaussiano ligero
        double scale = Math.Min(1.0, (double)AnalysisMaxDim / Math.Max(bitmap.Width, bitmap.Height));
        int aw = Math.Max(1, (int)Math.Round(bitmap.Width * scale));
        int ah = Math.Max(1, (int)Math.Round(bitmap.Height * scale));

        byte[] gray = RenderGrayscale(bitmap, aw, ah);

        // 2. Estimación del fondo (gutter), imagen integral (umbral adaptativo) y mapa de gradientes (Sobel)
        bool darkGutter = DetectGutterPolarity(gray, aw, ah, out int medianBorderLum);
        long[] integral = BuildIntegralImage(gray, aw, ah);
        bool[] isContent = BuildAdaptiveContentMask(gray, integral, aw, ah, darkGutter, medianBorderLum);

        // 3. Flood Fill desde bordes y calles internas directamente sobre isContent (sin erosionar gutters estrechos)
        bool[] reachedGutter = FloodFillGutters(isContent, aw, ah);

        // Todo lo NO alcanzado por el Flood Fill pertenece al interior de viñetas
        bool[] panelMask = new bool[aw * ah];
        for (int i = 0; i < panelMask.Length; i++)
            panelMask[i] = !reachedGutter[i];

        // 4. Connected Components Labeling (CCL)
        var components = ExtractConnectedComponents(panelMask, aw, ah);

        int minW = Math.Max(20, (int)(aw * 0.06));
        int minH = Math.Max(20, (int)(ah * 0.06));
        double minArea = aw * ah * 0.015;

        var valid = new List<SKRectI>();
        foreach (var c in components)
        {
            if (c.Width < minW || c.Height < minH) continue;
            if ((double)c.Width * c.Height < minArea) continue;
            valid.Add(c);
        }

        // Respaldo híbrido: si una sola caja cubre casi toda la página (viñetas sin marco cerrado),
        // intentar dividirla mediante cortes por valles de proyección sobre isContent.
        bool usedFallback = false;
        if (valid.Count == 1 && (double)valid[0].Width * valid[0].Height > aw * ah * 0.72)
        {
            var splitFallback = new List<SKRectI>();
            SplitByProjectionValleys(isContent, aw, ah, valid[0], splitFallback, depth: 0);
            var filteredFallback = splitFallback
                .Where(r => r.Width >= minW && r.Height >= minH && (double)r.Width * r.Height >= minArea)
                .ToList();
            if (filteredFallback.Count >= 2)
            {
                valid = filteredFallback;
                usedFallback = true;
            }
        }
        else if (valid.Count == 0)
        {
            var splitFallback = new List<SKRectI>();
            SplitByProjectionValleys(isContent, aw, ah, new SKRectI(0, 0, aw, ah), splitFallback, depth: 0);
            valid = splitFallback
                .Where(r => r.Width >= minW && r.Height >= minH && (double)r.Width * r.Height >= minArea)
                .ToList();
            usedFallback = valid.Count > 0;
        }

        // Dividir componentes puenteados por bocadillos que cruzan el gutter
        // usando la máscara correspondiente (isContent cuando vino del fallback por proyección).
        bool[] activeMask = usedFallback ? isContent : panelMask;
        valid = SplitBridgedComponents(activeMask, aw, ah, valid, minW, minH, minArea);

        // Fusionar cajas contenidas o con solapamiento alto
        valid = MergeContainedAndOverlapping(valid);

        if (valid.Count < 2)
            return [fullPage];

        // 5. Reescalar a coordenadas originales con margen de seguridad
        int padX = Math.Max(3, (int)Math.Round(4.0 / scale));
        int padY = Math.Max(3, (int)Math.Round(4.0 / scale));
        var scaledPanels = new List<SKRectI>(valid.Count);
        foreach (var r in valid)
        {
            int l = Math.Max(0, (int)Math.Floor(r.Left / scale) - padX);
            int t = Math.Max(0, (int)Math.Floor(r.Top / scale) - padY);
            int ri = Math.Min(bitmap.Width, (int)Math.Ceiling(r.Right / scale) + padX);
            int b = Math.Min(bitmap.Height, (int)Math.Ceiling(r.Bottom / scale) + padY);
            if (ri - l > 20 && b - t > 20)
                scaledPanels.Add(new SKRectI(l, t, ri, b));
        }

        if (scaledPanels.Count < 2)
            return [fullPage];

        // 6. Ordenación jerárquica de viñetas (Normal / Manga)
        return SortReadingOrder(scaledPanels, mangaMode);
    }

    private static IReadOnlyList<SKRectI> DetectPanelsForTallStrip(SKBitmap bitmap)
    {
        var fullPage = new SKRectI(0, 0, bitmap.Width, bitmap.Height);
        double scale = Math.Min(1.0, 400.0 / bitmap.Width);
        int aw = Math.Max(1, (int)Math.Round(bitmap.Width * scale));
        int ah = Math.Max(1, (int)Math.Round(bitmap.Height * scale));
        if (ah > 24000)
        {
            scale *= 24000.0 / ah;
            aw = Math.Max(1, (int)Math.Round(bitmap.Width * scale));
            ah = Math.Max(1, (int)Math.Round(bitmap.Height * scale));
        }

        byte[] gray = RenderGrayscale(bitmap, aw, ah);
        bool darkGutter = DetectGutterPolarity(gray, aw, ah, out int medianBorderLum);
        const int bgTolerance = 18;

        bool[] rowHasContent = new bool[ah];
        int minContentPerRow = Math.Max(2, (int)(aw * 0.015));
        for (int y = 0; y < ah; y++)
        {
            int rowOff = y * aw;
            int content = 0;
            for (int x = 0; x < aw; x++)
            {
                int lum = gray[rowOff + x];
                bool isInk = darkGutter
                    ? lum > medianBorderLum + bgTolerance
                    : lum < medianBorderLum - bgTolerance;
                if (isInk && ++content >= minContentPerRow)
                {
                    rowHasContent[y] = true;
                    break;
                }
            }
        }

        int minGutterRows = Math.Max(4, aw / 40);
        int minPanelH = Math.Max(20, (int)(aw * 0.12));
        int minPanelW = Math.Max(20, (int)(aw * 0.10));
        var bands = new List<SKRectI>();

        int yIdx = 0;
        while (yIdx < ah)
        {
            while (yIdx < ah && !rowHasContent[yIdx]) yIdx++;
            if (yIdx >= ah) break;
            int startY = yIdx;
            int gutterRun = 0;
            int endY = yIdx;
            while (yIdx < ah)
            {
                if (rowHasContent[yIdx])
                {
                    endY = yIdx;
                    gutterRun = 0;
                }
                else if (++gutterRun >= minGutterRows)
                {
                    break;
                }
                yIdx++;
            }

            if (endY - startY + 1 < minPanelH) continue;

            // Trim left/right gutter columns inside this vertical band
            int minX = aw, maxX = -1;
            int minContentPerCol = Math.Max(2, (int)((endY - startY + 1) * 0.015));
            for (int x = 0; x < aw; x++)
            {
                int content = 0;
                for (int y = startY; y <= endY; y++)
                {
                    int lum = gray[y * aw + x];
                    bool isInk = darkGutter
                        ? lum > medianBorderLum + bgTolerance
                        : lum < medianBorderLum - bgTolerance;
                    if (isInk && ++content >= minContentPerCol)
                    {
                        if (x < minX) minX = x;
                        if (x > maxX) maxX = x;
                        break;
                    }
                }
            }

            if (maxX >= minX && maxX - minX + 1 >= minPanelW)
                bands.Add(new SKRectI(minX, startY, maxX + 1, endY + 1));
        }

        if (bands.Count < 2)
            return [fullPage];

        int padX = Math.Max(3, (int)Math.Round(4.0 / scale));
        int padY = Math.Max(3, (int)Math.Round(4.0 / scale));
        var scaled = new List<SKRectI>(bands.Count);
        foreach (var r in bands)
        {
            int l = Math.Max(0, (int)Math.Floor(r.Left / scale) - padX);
            int t = Math.Max(0, (int)Math.Floor(r.Top / scale) - padY);
            int ri = Math.Min(bitmap.Width, (int)Math.Ceiling(r.Right / scale) + padX);
            int b = Math.Min(bitmap.Height, (int)Math.Ceiling(r.Bottom / scale) + padY);
            if (ri - l > 20 && b - t > 20)
                scaled.Add(new SKRectI(l, t, ri, b));
        }

        return scaled.Count >= 2 ? scaled : [fullPage];
    }

    private static unsafe byte[] RenderGrayscale(SKBitmap bitmap, int w, int h)
    {
        using var surface = new SKBitmap(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(surface))
        {
            canvas.Clear(SKColors.White);
            using var paint = new SKPaint { IsAntialias = true };
            using var img = SKImage.FromBitmap(bitmap);
            if (img is not null)
            {
                canvas.DrawImage(
                    img,
                    new SKRect(0, 0, bitmap.Width, bitmap.Height),
                    new SKRect(0, 0, w, h),
                    new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None),
                    paint);
            }
        }

        var gray = new byte[w * h];
        IntPtr pixels = surface.GetPixels();
        if (pixels == IntPtr.Zero)
            return gray;

        byte* ptr = (byte*)pixels.ToPointer();
        int rowBytes = surface.RowBytes;
        for (int y = 0; y < h; y++)
        {
            byte* row = ptr + y * rowBytes;
            int rowOff = y * w;
            for (int x = 0; x < w; x++)
            {
                int b = row[x * 4 + 0];
                int g = row[x * 4 + 1];
                int r = row[x * 4 + 2];
                gray[rowOff + x] = (byte)((r * 299 + g * 587 + b * 114) / 1000);
            }
        }

        return gray;
    }

    private static bool DetectGutterPolarity(byte[] gray, int w, int h, out int medianBorderLum)
    {
        int stripX = Math.Max(2, w / 40);
        int stripY = Math.Max(2, h / 40);
        var samples = new List<int>(w * 2 + h * 2);

        for (int x = 0; x < w; x += 2)
        {
            samples.Add(gray[x]);
            samples.Add(gray[(h - 1) * w + x]);
            if (stripY < h)
            {
                samples.Add(gray[stripY * w + x]);
                samples.Add(gray[(h - 1 - stripY) * w + x]);
            }
        }
        for (int y = 0; y < h; y += 2)
        {
            samples.Add(gray[y * w]);
            samples.Add(gray[y * w + (w - 1)]);
            if (stripX < w)
            {
                samples.Add(gray[y * w + stripX]);
                samples.Add(gray[y * w + (w - 1 - stripX)]);
            }
        }

        samples.Sort();
        medianBorderLum = samples.Count > 0 ? samples[samples.Count / 2] : 255;
        return medianBorderLum < 128;
    }

    private static long[] BuildIntegralImage(byte[] gray, int w, int h)
    {
        int iw = w + 1;
        var integral = new long[iw * (h + 1)];
        for (int y = 0; y < h; y++)
        {
            long rowSum = 0;
            int srcOff = y * w;
            int dstOff = (y + 1) * iw;
            int prevOff = y * iw;
            for (int x = 0; x < w; x++)
            {
                rowSum += gray[srcOff + x];
                integral[dstOff + x + 1] = integral[prevOff + x + 1] + rowSum;
            }
        }
        return integral;
    }

    private static bool[] BuildAdaptiveContentMask(
        byte[] gray,
        long[] integral,
        int w,
        int h,
        bool darkGutter,
        int medianBorderLum)
    {
        var isContent = new bool[w * h];
        int iw = w + 1;
        int radius = Math.Max(12, Math.Min(w, h) / 28);

        int globalLightThresh = Math.Clamp(medianBorderLum - 32, 145, 228);
        int globalDarkThresh = Math.Clamp(medianBorderLum + 32, 32, 110);
        const int edgeGradThresh = 48;

        for (int y = 0; y < h; y++)
        {
            int y0 = Math.Max(0, y - radius);
            int y1 = Math.Min(h - 1, y + radius);
            int rowOff = y * w;

            for (int x = 0; x < w; x++)
            {
                int idx = rowOff + x;
                int lum = gray[idx];

                // Gradiente Sobel rápido para proteger líneas finas de marcos
                int grad = 0;
                if (x > 0 && x < w - 1 && y > 0 && y < h - 1)
                {
                    int tl = gray[(y - 1) * w + (x - 1)];
                    int tc = gray[(y - 1) * w + x];
                    int tr = gray[(y - 1) * w + (x + 1)];
                    int ml = gray[rowOff + (x - 1)];
                    int mr = gray[rowOff + (x + 1)];
                    int bl = gray[(y + 1) * w + (x - 1)];
                    int bc = gray[(y + 1) * w + x];
                    int br = gray[(y + 1) * w + (x + 1)];

                    int gx = -tl + tr - 2 * ml + 2 * mr - bl + br;
                    int gy = -tl - 2 * tc - tr + bl + 2 * bc + br;
                    grad = Math.Abs(gx) + Math.Abs(gy);
                }

                if (grad >= edgeGradThresh)
                {
                    bool notPureGutter = darkGutter
                        ? lum > medianBorderLum + 12
                        : lum < medianBorderLum - 12;
                    if (notPureGutter)
                    {
                        isContent[idx] = true;
                        continue;
                    }
                }

                int x0 = Math.Max(0, x - radius);
                int x1 = Math.Min(w - 1, x + radius);
                long sum = integral[(y1 + 1) * iw + (x1 + 1)]
                         - integral[y0 * iw + (x1 + 1)]
                         - integral[(y1 + 1) * iw + x0]
                         + integral[y0 * iw + x0];
                int area = (x1 - x0 + 1) * (y1 - y0 + 1);
                int localMean = (int)(sum / area);

                if (darkGutter)
                {
                    bool brighterThanGlobal = lum > globalDarkThresh;
                    bool brighterThanLocal = lum > localMean + 18 && lum > 28;
                    isContent[idx] = brighterThanGlobal || brighterThanLocal;
                }
                else
                {
                    bool darkerThanGlobal = lum < globalLightThresh;
                    bool darkerThanLocal = lum < localMean - 18 && lum < 235;
                    isContent[idx] = darkerThanGlobal || darkerThanLocal;
                }
            }
        }

        return isContent;
    }

    private static bool[] FloodFillGutters(bool[] sealedContent, int w, int h)
    {
        var visited = new bool[w * h];
        var queue = new Queue<int>(w * 2 + h * 2);

        void TryEnqueue(int x, int y)
        {
            int idx = y * w + x;
            if (!visited[idx] && !sealedContent[idx])
            {
                visited[idx] = true;
                queue.Enqueue(idx);
            }
        }

        // Semillas en los 4 bordes exteriores
        for (int x = 0; x < w; x++)
        {
            TryEnqueue(x, 0);
            TryEnqueue(x, h - 1);
        }
        for (int y = 0; y < h; y++)
        {
            TryEnqueue(0, y);
            TryEnqueue(w - 1, y);
        }

        // Semillas en calles internas largas (para viñetas a sangre / full bleed que bloquean el borde)
        int minHRun = (int)(w * 0.45);
        int minVRun = (int)(h * 0.45);
        for (int y = 2; y < h - 2; y += 3)
        {
            int run = 0;
            for (int x = 0; x < w; x++)
            {
                if (!sealedContent[y * w + x])
                {
                    run++;
                }
                else
                {
                    if (run >= minHRun)
                    {
                        for (int sx = x - run; sx < x; sx += 4)
                            TryEnqueue(sx, y);
                    }
                    run = 0;
                }
            }
            if (run >= minHRun)
            {
                for (int sx = w - run; sx < w; sx += 4)
                    TryEnqueue(sx, y);
            }
        }

        for (int x = 2; x < w - 2; x += 3)
        {
            int run = 0;
            for (int y = 0; y < h; y++)
            {
                if (!sealedContent[y * w + x])
                {
                    run++;
                }
                else
                {
                    if (run >= minVRun)
                    {
                        for (int sy = y - run; sy < y; sy += 4)
                            TryEnqueue(x, sy);
                    }
                    run = 0;
                }
            }
            if (run >= minVRun)
            {
                for (int sy = h - run; sy < h; sy += 4)
                    TryEnqueue(x, sy);
            }
        }

        // BFS 4-vecinos
        while (queue.Count > 0)
        {
            int idx = queue.Dequeue();
            int x = idx % w;
            int y = idx / w;

            if (x > 0) TryEnqueue(x - 1, y);
            if (x + 1 < w) TryEnqueue(x + 1, y);
            if (y > 0) TryEnqueue(x, y - 1);
            if (y + 1 < h) TryEnqueue(x, y + 1);
        }

        return visited;
    }

    private static List<SKRectI> ExtractConnectedComponents(bool[] panelMask, int w, int h)
    {
        var visited = new bool[w * h];
        var boxes = new List<SKRectI>();
        var queue = new Queue<int>(256);

        for (int y = 0; y < h; y++)
        {
            int rowOff = y * w;
            for (int x = 0; x < w; x++)
            {
                int startIdx = rowOff + x;
                if (!panelMask[startIdx] || visited[startIdx])
                    continue;

                visited[startIdx] = true;
                queue.Enqueue(startIdx);

                int minX = x, maxX = x, minY = y, maxY = y;
                while (queue.Count > 0)
                {
                    int idx = queue.Dequeue();
                    int cx = idx % w;
                    int cy = idx / w;

                    if (cx < minX) minX = cx;
                    if (cx > maxX) maxX = cx;
                    if (cy < minY) minY = cy;
                    if (cy > maxY) maxY = cy;

                    if (cx > 0)
                    {
                        int n = idx - 1;
                        if (panelMask[n] && !visited[n]) { visited[n] = true; queue.Enqueue(n); }
                    }
                    if (cx + 1 < w)
                    {
                        int n = idx + 1;
                        if (panelMask[n] && !visited[n]) { visited[n] = true; queue.Enqueue(n); }
                    }
                    if (cy > 0)
                    {
                        int n = idx - w;
                        if (panelMask[n] && !visited[n]) { visited[n] = true; queue.Enqueue(n); }
                    }
                    if (cy + 1 < h)
                    {
                        int n = idx + w;
                        if (panelMask[n] && !visited[n]) { visited[n] = true; queue.Enqueue(n); }
                    }
                }

                boxes.Add(new SKRectI(minX, minY, maxX + 1, maxY + 1));
            }
        }

        return boxes;
    }

    private static List<SKRectI> SplitBridgedComponents(
        bool[] panelMask,
        int totalW,
        int totalH,
        List<SKRectI> components,
        int minW,
        int minH,
        double minArea)
    {
        var result = new List<SKRectI>(components.Count);
        foreach (var c in components)
            SplitBridgedRecursive(panelMask, totalW, totalH, c, result, minW, minH, minArea, depth: 0);
        return result;
    }

    private static void SplitBridgedRecursive(
        bool[] panelMask,
        int totalW,
        int totalH,
        SKRectI region,
        List<SKRectI> output,
        int minW,
        int minH,
        double minArea,
        int depth)
    {
        var trimmed = TrimGutter(panelMask, totalW, region);
        if (trimmed.Width < minW || trimmed.Height < minH || (double)trimmed.Width * trimmed.Height < minArea)
            return;

        if (depth >= 4)
        {
            output.Add(trimmed);
            return;
        }

        int minGapH = Math.Max(2, (int)(totalH * 0.003));
        int minGapW = Math.Max(2, (int)(totalW * 0.003));

        var hSubs = FindBridgedHorizontalSplits(panelMask, totalW, trimmed, minGapH)
            .Where(r => r.Width >= minW && r.Height >= minH && (double)r.Width * r.Height >= minArea)
            .ToList();
        if (hSubs.Count >= 2)
        {
            foreach (var sub in hSubs)
                SplitBridgedRecursive(panelMask, totalW, totalH, sub, output, minW, minH, minArea, depth + 1);
            return;
        }

        var vSubs = FindBridgedVerticalSplits(panelMask, totalW, trimmed, minGapW)
            .Where(r => r.Width >= minW && r.Height >= minH && (double)r.Width * r.Height >= minArea)
            .ToList();
        if (vSubs.Count >= 2)
        {
            foreach (var sub in vSubs)
                SplitBridgedRecursive(panelMask, totalW, totalH, sub, output, minW, minH, minArea, depth + 1);
            return;
        }

        output.Add(trimmed);
    }

    private static List<SKRectI> FindBridgedHorizontalSplits(bool[] mask, int stride, SKRectI r, int minGap)
    {
        int tol = (int)(r.Width * 0.28);
        var result = new List<SKRectI>();
        int startY = r.Top;
        int gapRun = 0;

        for (int y = r.Top; y < r.Bottom; y++)
        {
            if (CountRowContent(mask, stride, r.Left, r.Right, y) <= tol)
            {
                gapRun++;
            }
            else
            {
                if (gapRun >= minGap && y - gapRun > startY)
                {
                    result.Add(new SKRectI(r.Left, startY, r.Right, y - gapRun));
                    startY = y;
                }
                gapRun = 0;
            }
        }

        if (r.Bottom - gapRun > startY)
            result.Add(new SKRectI(r.Left, startY, r.Right, r.Bottom - gapRun));

        return result;
    }

    private static List<SKRectI> FindBridgedVerticalSplits(bool[] mask, int stride, SKRectI r, int minGap)
    {
        int tol = (int)(r.Height * 0.28);
        var result = new List<SKRectI>();
        int startX = r.Left;
        int gapRun = 0;

        for (int x = r.Left; x < r.Right; x++)
        {
            if (CountColContent(mask, stride, x, r.Top, r.Bottom) <= tol)
            {
                gapRun++;
            }
            else
            {
                if (gapRun >= minGap && x - gapRun > startX)
                {
                    result.Add(new SKRectI(startX, r.Top, x - gapRun, r.Bottom));
                    startX = x;
                }
                gapRun = 0;
            }
        }

        if (r.Right - gapRun > startX)
            result.Add(new SKRectI(startX, r.Top, r.Right - gapRun, r.Bottom));

        return result;
    }

    private static List<SKRectI> MergeContainedAndOverlapping(List<SKRectI> boxes)
    {
        if (boxes.Count <= 1) return boxes;
        var list = boxes.OrderByDescending(b => (long)b.Width * b.Height).ToList();
        var merged = new List<SKRectI>();

        foreach (var b in list)
        {
            bool absorbed = false;
            for (int i = 0; i < merged.Count; i++)
            {
                var m = merged[i];
                int ix0 = Math.Max(m.Left, b.Left);
                int iy0 = Math.Max(m.Top, b.Top);
                int ix1 = Math.Min(m.Right, b.Right);
                int iy1 = Math.Min(m.Bottom, b.Bottom);
                if (ix1 > ix0 && iy1 > iy0)
                {
                    double interArea = (double)(ix1 - ix0) * (iy1 - iy0);
                    double bArea = (double)b.Width * b.Height;
                    if (interArea >= bArea * 0.72)
                    {
                        merged[i] = new SKRectI(
                            Math.Min(m.Left, b.Left),
                            Math.Min(m.Top, b.Top),
                            Math.Max(m.Right, b.Right),
                            Math.Max(m.Bottom, b.Bottom));
                        absorbed = true;
                        break;
                    }
                }
            }
            if (!absorbed)
                merged.Add(b);
        }

        return merged;
    }

    private static void SplitByProjectionValleys(bool[] mask, int totalW, int totalH, SKRectI region, List<SKRectI> output, int depth)
    {
        var trimmed = TrimGutter(mask, totalW, region);
        if (trimmed.Width <= 4 || trimmed.Height <= 4)
            return;

        if (depth >= 6)
        {
            output.Add(trimmed);
            return;
        }

        int minGapH = Math.Max(2, (int)(totalH * 0.003));
        int minGapW = Math.Max(2, (int)(totalW * 0.003));

        var hBands = FindHorizontalSplits(mask, totalW, trimmed, minGapH);
        if (hBands.Count > 1)
        {
            foreach (var band in hBands)
                SplitByProjectionValleys(mask, totalW, totalH, band, output, depth + 1);
            return;
        }

        var vBands = FindVerticalSplits(mask, totalW, trimmed, minGapW);
        if (vBands.Count > 1)
        {
            foreach (var band in vBands)
                SplitByProjectionValleys(mask, totalW, totalH, band, output, depth + 1);
            return;
        }

        output.Add(trimmed);
    }

    private static SKRectI TrimGutter(bool[] mask, int stride, SKRectI r)
    {
        int rowTol = Math.Max(1, r.Width / 80);
        int colTol = Math.Max(1, r.Height / 80);

        int top = r.Top;
        while (top < r.Bottom && CountRowContent(mask, stride, r.Left, r.Right, top) <= rowTol) top++;
        int bottom = r.Bottom;
        while (bottom > top && CountRowContent(mask, stride, r.Left, r.Right, bottom - 1) <= rowTol) bottom--;

        int left = r.Left;
        while (left < r.Right && CountColContent(mask, stride, left, top, bottom) <= colTol) left++;
        int right = r.Right;
        while (right > left && CountColContent(mask, stride, right - 1, top, bottom) <= colTol) right--;

        return new SKRectI(left, top, right, bottom);
    }

    private static List<SKRectI> FindHorizontalSplits(bool[] mask, int stride, SKRectI r, int minGap)
    {
        int tol = Math.Max(1, r.Width / 60);
        var result = new List<SKRectI>();
        int startY = r.Top;
        int gapRun = 0;

        for (int y = r.Top; y < r.Bottom; y++)
        {
            if (CountRowContent(mask, stride, r.Left, r.Right, y) <= tol)
            {
                gapRun++;
            }
            else
            {
                if (gapRun >= minGap && y - gapRun > startY)
                {
                    result.Add(new SKRectI(r.Left, startY, r.Right, y - gapRun));
                    startY = y;
                }
                gapRun = 0;
            }
        }

        if (r.Bottom - gapRun > startY)
            result.Add(new SKRectI(r.Left, startY, r.Right, r.Bottom - gapRun));

        return result;
    }

    private static List<SKRectI> FindVerticalSplits(bool[] mask, int stride, SKRectI r, int minGap)
    {
        int tol = Math.Max(1, r.Height / 60);
        var result = new List<SKRectI>();
        int startX = r.Left;
        int gapRun = 0;

        for (int x = r.Left; x < r.Right; x++)
        {
            if (CountColContent(mask, stride, x, r.Top, r.Bottom) <= tol)
            {
                gapRun++;
            }
            else
            {
                if (gapRun >= minGap && x - gapRun > startX)
                {
                    result.Add(new SKRectI(startX, r.Top, x - gapRun, r.Bottom));
                    startX = x;
                }
                gapRun = 0;
            }
        }

        if (r.Right - gapRun > startX)
            result.Add(new SKRectI(startX, r.Top, r.Right - gapRun, r.Bottom));

        return result;
    }

    private static int CountRowContent(bool[] mask, int stride, int left, int right, int y)
    {
        int count = 0;
        int off = y * stride;
        for (int x = left; x < right; x++)
            if (mask[off + x]) count++;
        return count;
    }

    private static int CountColContent(bool[] mask, int stride, int x, int top, int bottom)
    {
        int count = 0;
        for (int y = top; y < bottom; y++)
            if (mask[y * stride + x]) count++;
        return count;
    }

    public static IReadOnlyList<SKRectI> SortReadingOrder(List<SKRectI> panels, bool mangaMode)
    {
        if (panels.Count <= 1) return panels;
        var output = new List<SKRectI>(panels.Count);
        SortHierarchical(panels, mangaMode, output);
        return output;
    }

    private static void SortHierarchical(List<SKRectI> panels, bool mangaMode, List<SKRectI> output)
    {
        if (panels.Count == 0) return;
        if (panels.Count == 1)
        {
            output.Add(panels[0]);
            return;
        }

        // 1. Intentar corte horizontal limpio (arriba -> abajo)
        var byBottom = panels.OrderBy(p => p.Bottom).ToList();
        for (int i = 0; i < byBottom.Count - 1; i++)
        {
            int splitY = byBottom[i].Bottom;
            var above = new List<SKRectI>();
            var below = new List<SKRectI>();
            bool clean = true;

            foreach (var p in panels)
            {
                int tol = (int)(p.Height * 0.12);
                if (p.Bottom <= splitY + tol)
                    above.Add(p);
                else if (p.Top >= splitY - tol)
                    below.Add(p);
                else
                {
                    clean = false;
                    break;
                }
            }

            if (clean && above.Count > 0 && below.Count > 0)
            {
                SortHierarchical(above, mangaMode, output);
                SortHierarchical(below, mangaMode, output);
                return;
            }
        }

        // 2. Intentar corte vertical limpio (izquierda -> derecha en normal, derecha -> izquierda en manga)
        var byRight = panels.OrderBy(p => p.Right).ToList();
        for (int i = 0; i < byRight.Count - 1; i++)
        {
            int splitX = byRight[i].Right;
            var left = new List<SKRectI>();
            var right = new List<SKRectI>();
            bool clean = true;

            foreach (var p in panels)
            {
                int tol = (int)(p.Width * 0.12);
                if (p.Right <= splitX + tol)
                    left.Add(p);
                else if (p.Left >= splitX - tol)
                    right.Add(p);
                else
                {
                    clean = false;
                    break;
                }
            }

            if (clean && left.Count > 0 && right.Count > 0)
            {
                if (mangaMode)
                {
                    SortHierarchical(right, mangaMode, output);
                    SortHierarchical(left, mangaMode, output);
                }
                else
                {
                    SortHierarchical(left, mangaMode, output);
                    SortHierarchical(right, mangaMode, output);
                }
                return;
            }
        }

        // 3. Fallback por bandas verticales (cuando hay solapamientos irregulares sin corte guillotina)
        var byTop = panels.OrderBy(p => p.Top).ThenBy(p => p.Left).ToList();
        var rows = new List<List<SKRectI>>();
        foreach (var p in byTop)
        {
            List<SKRectI>? targetRow = null;
            foreach (var row in rows)
            {
                int rowTop = row.Min(x => x.Top);
                int rowBottom = row.Max(x => x.Bottom);
                int overlap = Math.Min(rowBottom, p.Bottom) - Math.Max(rowTop, p.Top);
                int minH = Math.Min(rowBottom - rowTop, p.Height);
                if (minH > 0 && overlap >= minH * 0.35)
                {
                    targetRow = row;
                    break;
                }
            }
            if (targetRow is not null) targetRow.Add(p);
            else rows.Add([p]);
        }

        foreach (var row in rows)
        {
            if (mangaMode)
                output.AddRange(row.OrderByDescending(p => p.Right).ThenBy(p => p.Top));
            else
                output.AddRange(row.OrderBy(p => p.Left).ThenBy(p => p.Top));
        }
    }
}
