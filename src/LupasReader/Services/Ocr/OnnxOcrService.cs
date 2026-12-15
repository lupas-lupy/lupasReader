using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using SkiaSharp;

namespace LupasReader.Services.Ocr;

/// <summary>
/// Cross-platform neural OCR engine powered by ONNX Runtime and PaddleOCR / RapidOCR models.
/// </summary>
public sealed class OnnxOcrService : IOcrService, IDisposable
{
    private readonly object _sync = new();
    private readonly Func<OcrModelInventory> _inventoryProvider;

    private OcrModelInventory? _cachedInventory;
    private InferenceSession? _detSession;
    private string? _loadedDetPath;
    private readonly Dictionary<string, (InferenceSession Session, IReadOnlyList<string> Charset)> _recSessions =
        new(StringComparer.OrdinalIgnoreCase);

    public OnnxOcrService(Func<OcrModelInventory>? inventoryProvider = null)
    {
        _inventoryProvider = inventoryProvider ?? (() => OcrModelDiscovery.DiscoverModels());
    }

    public bool IsSupported => GetInventory().IsReady;

    public OcrModelInventory GetInventory()
    {
        lock (_sync)
        {
            _cachedInventory ??= _inventoryProvider();
            return _cachedInventory;
        }
    }

    public void RefreshModels()
    {
        lock (_sync)
        {
            _cachedInventory = null;
            _detSession?.Dispose();
            _detSession = null;
            _loadedDetPath = null;
            foreach (var entry in _recSessions.Values)
                entry.Session.Dispose();
            _recSessions.Clear();
        }
    }

    public IReadOnlyList<OcrLanguageOption> GetAvailableLanguages(string systemLanguageLabel)
    {
        var inv = GetInventory();
        var list = new List<OcrLanguageOption>
        {
            new(OcrLanguageOption.SystemLanguageTag, systemLanguageLabel)
        };

        foreach (var rec in inv.RecModels)
            list.Add(new OcrLanguageOption(rec.Tag, rec.DisplayName));

        return list;
    }

    public async Task<OcrRecognitionResult> RecognizeAsync(SKBitmap bitmap, string? languageTag, CancellationToken ct = default)
    {
        if (bitmap.Width <= 0 || bitmap.Height <= 0)
            return new OcrRecognitionResult(false, "");

        var inv = GetInventory();
        if (!inv.IsReady || string.IsNullOrEmpty(inv.DetModelPath))
            return new OcrRecognitionResult(false, "", "No ONNX OCR models found.");

        var recModel = SelectRecModel(inv.RecModels, languageTag);
        if (recModel is null)
            return new OcrRecognitionResult(false, "", "No ONNX recognition model available.");

        using var snapshot = bitmap.Copy();
        if (snapshot is null)
            return new OcrRecognitionResult(false, "");

        return await Task.Run(() => RecognizeInternal(snapshot, inv.DetModelPath!, recModel, ct), ct).ConfigureAwait(false);
    }

    private OcrRecognitionResult RecognizeInternal(
        SKBitmap bitmap,
        string detPath,
        DiscoveredOcrRecModel recModel,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        var (detSession, recSession, charset) = EnsureSessions(detPath, recModel);
        var boxes = DetectTextBoxes(detSession, bitmap, ct);
        if (boxes.Count == 0 && Math.Max(bitmap.Width, bitmap.Height) < 280)
            boxes.Add(new SKRectI(0, 0, bitmap.Width, bitmap.Height));

        if (boxes.Count == 0)
            return new OcrRecognitionResult(false, "");

        var lines = new List<(string Text, OcrTextRegion? Rect)>();
        var regions = new List<OcrTextRegion>();
        var textLines = new List<OcrTextLine>();

        foreach (var box in boxes)
        {
            ct.ThrowIfCancellationRequested();
            if (box.Width < 3 || box.Height < 3)
                continue;

            string text = RecognizeBox(recSession, charset, bitmap, box);
            text = OcrTextPostProcessor.CleanLine(text);
            if (string.IsNullOrWhiteSpace(text))
                continue;

            var region = new OcrTextRegion(box.Left, box.Top, box.Width, box.Height);
            lines.Add((text, region));
            regions.Add(region);
            textLines.Add(new OcrTextLine(text, region));
        }

        string joined = OcrTextPostProcessor.JoinLinesWithParagraphBreaks(lines);
        return new OcrRecognitionResult(
            !string.IsNullOrWhiteSpace(joined),
            joined,
            Regions: regions,
            Lines: textLines);
    }

    private (InferenceSession Det, InferenceSession Rec, IReadOnlyList<string> Charset) EnsureSessions(
        string detPath,
        DiscoveredOcrRecModel recModel)
    {
        lock (_sync)
        {
            if (_detSession is null || !string.Equals(_loadedDetPath, detPath, StringComparison.OrdinalIgnoreCase))
            {
                _detSession?.Dispose();
                _detSession = CreateSession(detPath);
                _loadedDetPath = detPath;
            }

            if (!_recSessions.TryGetValue(recModel.ModelPath, out var recEntry))
            {
                var session = CreateSession(recModel.ModelPath);
                var charset = LoadCharset(session, recModel.DictPath);
                recEntry = (session, charset);
                _recSessions[recModel.ModelPath] = recEntry;
            }

            return (_detSession, recEntry.Session, recEntry.Charset);
        }
    }

    private static InferenceSession CreateSession(string modelPath)
    {
        var opts = new SessionOptions
        {
            GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
            IntraOpNumThreads = Math.Clamp(Environment.ProcessorCount / 2, 1, 4)
        };
        return new InferenceSession(modelPath, opts);
    }

    private static IReadOnlyList<string> LoadCharset(InferenceSession session, string? dictPath)
    {
        var list = new List<string>();
        if (session.ModelMetadata.CustomMetadataMap.TryGetValue("dictionary", out var embedded) &&
            !string.IsNullOrEmpty(embedded))
        {
            using var sr = new StringReader(embedded);
            string? line;
            while ((line = sr.ReadLine()) is not null)
            {
                if (line.Length > 0)
                    list.Add(line);
            }
        }
        else if (!string.IsNullOrEmpty(dictPath) && File.Exists(dictPath))
        {
            foreach (var raw in File.ReadLines(dictPath, Encoding.UTF8))
            {
                string line = raw.TrimEnd('\r');
                if (line.Length > 0)
                    list.Add(line);
            }
        }

        return list;
    }

    private static DiscoveredOcrRecModel? SelectRecModel(IReadOnlyList<DiscoveredOcrRecModel> models, string? languageTag)
    {
        if (models.Count == 0)
            return null;

        string target = string.IsNullOrWhiteSpace(languageTag) ||
                        string.Equals(languageTag, OcrLanguageOption.SystemLanguageTag, StringComparison.OrdinalIgnoreCase)
            ? CultureInfo.CurrentUICulture.TwoLetterISOLanguageName
            : languageTag.Trim();

        var exact = models.FirstOrDefault(m => string.Equals(m.Tag, target, StringComparison.OrdinalIgnoreCase));
        if (exact is not null)
            return exact;

        int dash = target.IndexOfAny(['-', '_']);
        string shortCode = dash > 0 ? target[..dash] : target;
        var prefixMatch = models.FirstOrDefault(m => string.Equals(m.Tag, shortCode, StringComparison.OrdinalIgnoreCase));
        if (prefixMatch is not null)
            return prefixMatch;

        return models.FirstOrDefault(m => string.Equals(m.Tag, "en", StringComparison.OrdinalIgnoreCase))
            ?? models.FirstOrDefault(m => string.Equals(m.Tag, "multi", StringComparison.OrdinalIgnoreCase))
            ?? models[0];
    }

    private static unsafe List<SKRectI> DetectTextBoxes(InferenceSession detSession, SKBitmap bitmap, CancellationToken ct)
    {
        const int pad = 16;
        int srcW = bitmap.Width;
        int srcH = bitmap.Height;
        int paddedW = srcW + pad * 2;
        int paddedH = srcH + pad * 2;

        float scale = 1.0f;
        int maxSide = Math.Max(paddedW, paddedH);
        if (maxSide > 960)
            scale = 960f / maxSide;
        else if (maxSide < 160)
            scale = Math.Min(2.0f, 160f / maxSide);

        int targetW = Math.Max(32, ((int)Math.Ceiling(paddedW * scale) + 31) / 32 * 32);
        int targetH = Math.Max(32, ((int)Math.Ceiling(paddedH * scale) + 31) / 32 * 32);

        using var canvasBmp = new SKBitmap(new SKImageInfo(targetW, targetH, SKColorType.Bgra8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(canvasBmp))
        {
            canvas.Clear(SKColors.White);
            using var img = SKImage.FromBitmap(bitmap);
            if (img is not null)
            {
                canvas.DrawImage(
                    img,
                    new SKRect(0, 0, srcW, srcH),
                    new SKRect(pad * scale, pad * scale, (pad + srcW) * scale, (pad + srcH) * scale),
                    new SKSamplingOptions(SKCubicResampler.Mitchell));
            }
            canvas.Flush();
        }

        var tensor = new DenseTensor<float>([1, 3, targetH, targetW]);
        var span = tensor.Buffer.Span;
        int hw = targetW * targetH;

        byte* ptr = (byte*)canvasBmp.GetPixels().ToPointer();
        int rowBytes = canvasBmp.RowBytes;

        const float meanR = 0.485f, meanG = 0.456f, meanB = 0.406f;
        const float stdR = 0.229f, stdG = 0.224f, stdB = 0.225f;

        for (int y = 0; y < targetH; y++)
        {
            byte* row = ptr + y * rowBytes;
            int rowOff = y * targetW;
            for (int x = 0; x < targetW; x++)
            {
                float b = row[x * 4 + 0] / 255f;
                float g = row[x * 4 + 1] / 255f;
                float r = row[x * 4 + 2] / 255f;
                int idx = rowOff + x;
                span[idx] = (r - meanR) / stdR;
                span[hw + idx] = (g - meanG) / stdG;
                span[2 * hw + idx] = (b - meanB) / stdB;
            }
        }

        ct.ThrowIfCancellationRequested();
        string inputName = detSession.InputMetadata.Keys.First();
        using var results = detSession.Run([NamedOnnxValue.CreateFromTensor(inputName, tensor)]);
        var outTensor = results[0].AsTensor<float>();
        var probMap = outTensor.ToArray();
        if (probMap.Length < targetW * targetH)
            return [];

        return ExtractBoxesFromProbMap(probMap, targetW, targetH, pad, scale, srcW, srcH);
    }

    private static List<SKRectI> ExtractBoxesFromProbMap(
        float[] probMap,
        int w,
        int h,
        int pad,
        float scale,
        int srcW,
        int srcH)
    {
        const float threshold = 0.30f;
        const float minBoxScore = 0.45f;

        int total = w * h;
        var visited = new bool[total];
        var queue = new Queue<int>(256);
        var boxes = new List<SKRectI>();

        for (int y = 0; y < h; y++)
        {
            int rowOff = y * w;
            for (int x = 0; x < w; x++)
            {
                int start = rowOff + x;
                if (visited[start] || probMap[start] <= threshold)
                    continue;

                visited[start] = true;
                queue.Enqueue(start);

                int minX = x, maxX = x, minY = y, maxY = y;
                int count = 0;
                float scoreSum = 0;

                while (queue.Count > 0)
                {
                    int idx = queue.Dequeue();
                    int cx = idx % w;
                    int cy = idx / w;
                    count++;
                    scoreSum += probMap[idx];

                    if (cx < minX) minX = cx;
                    if (cx > maxX) maxX = cx;
                    if (cy < minY) minY = cy;
                    if (cy > maxY) maxY = cy;

                    if (cx > 0) { int n = idx - 1; if (!visited[n] && probMap[n] > threshold) { visited[n] = true; queue.Enqueue(n); } }
                    if (cx + 1 < w) { int n = idx + 1; if (!visited[n] && probMap[n] > threshold) { visited[n] = true; queue.Enqueue(n); } }
                    if (cy > 0) { int n = idx - w; if (!visited[n] && probMap[n] > threshold) { visited[n] = true; queue.Enqueue(n); } }
                    if (cy + 1 < h) { int n = idx + w; if (!visited[n] && probMap[n] > threshold) { visited[n] = true; queue.Enqueue(n); } }
                }

                int bw = maxX - minX + 1;
                int bh = maxY - minY + 1;
                if (count < 8 || bw < 4 || bh < 3 || (scoreSum / count) < minBoxScore)
                    continue;

                // Unclip DBNet shrunk text region
                float padX = Math.Max(4f, bh * 0.40f);
                float padY = Math.Max(3f, bh * 0.35f);

                int x0 = Math.Clamp((int)Math.Floor((minX - padX) / scale - pad), 0, srcW - 1);
                int y0 = Math.Clamp((int)Math.Floor((minY - padY) / scale - pad), 0, srcH - 1);
                int x1 = Math.Clamp((int)Math.Ceiling((maxX + 1 + padX) / scale - pad), x0 + 1, srcW);
                int y1 = Math.Clamp((int)Math.Ceiling((maxY + 1 + padY) / scale - pad), y0 + 1, srcH);

                if (x1 - x0 >= 3 && y1 - y0 >= 3)
                    boxes.Add(new SKRectI(x0, y0, x1, y1));
            }
        }

        // Sort in reading order: top-to-bottom bands, left-to-right within band
        boxes.Sort((a, b) =>
        {
            int minH = Math.Min(a.Height, b.Height);
            int overlap = Math.Min(a.Bottom, b.Bottom) - Math.Max(a.Top, b.Top);
            if (overlap > minH * 0.45f)
                return a.Left.CompareTo(b.Left);
            int cyA = a.Top + a.Height / 2;
            int cyB = b.Top + b.Height / 2;
            return cyA.CompareTo(cyB);
        });

        return boxes;
    }

    private static unsafe string RecognizeBox(
        InferenceSession recSession,
        IReadOnlyList<string> charset,
        SKBitmap source,
        SKRectI box)
    {
        const int targetH = 48;
        int targetW = Math.Clamp((int)Math.Ceiling(targetH * (double)box.Width / Math.Max(1, box.Height)), 16, 640);

        using var cropBmp = new SKBitmap(new SKImageInfo(targetW, targetH, SKColorType.Bgra8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(cropBmp))
        {
            canvas.Clear(SKColors.White);
            using var img = SKImage.FromBitmap(source);
            if (img is not null)
            {
                canvas.DrawImage(
                    img,
                    new SKRect(box.Left, box.Top, box.Right, box.Bottom),
                    new SKRect(0, 0, targetW, targetH),
                    new SKSamplingOptions(SKCubicResampler.Mitchell));
            }
            canvas.Flush();
        }

        var tensor = new DenseTensor<float>([1, 3, targetH, targetW]);
        var span = tensor.Buffer.Span;
        int hw = targetW * targetH;

        byte* ptr = (byte*)cropBmp.GetPixels().ToPointer();
        int rowBytes = cropBmp.RowBytes;
        for (int y = 0; y < targetH; y++)
        {
            byte* row = ptr + y * rowBytes;
            int rowOff = y * targetW;
            for (int x = 0; x < targetW; x++)
            {
                int idx = rowOff + x;
                span[idx] = (row[x * 4 + 2] / 255f - 0.5f) / 0.5f;
                span[hw + idx] = (row[x * 4 + 1] / 255f - 0.5f) / 0.5f;
                span[2 * hw + idx] = (row[x * 4 + 0] / 255f - 0.5f) / 0.5f;
            }
        }

        string inputName = recSession.InputMetadata.Keys.First();
        using var results = recSession.Run([NamedOnnxValue.CreateFromTensor(inputName, tensor)]);
        var outTensor = results[0].AsTensor<float>();
        var dims = outTensor.Dimensions;

        int timeSteps;
        int numClasses;
        if (dims.Length == 3)
        {
            timeSteps = dims[1];
            numClasses = dims[2];
        }
        else if (dims.Length == 2)
        {
            timeSteps = dims[0];
            numClasses = dims[1];
        }
        else
        {
            return "";
        }

        var logits = outTensor.ToArray();
        return DecodeCtcGreedy(logits, timeSteps, numClasses, charset);
    }

    public static string DecodeCtcGreedy(
        ReadOnlySpan<float> logits,
        int timeSteps,
        int numClasses,
        IReadOnlyList<string> charset)
    {
        if (timeSteps <= 0 || numClasses <= 1 || logits.Length < timeSteps * numClasses)
            return "";

        var sb = new StringBuilder(timeSteps);
        int prevIdx = 0;

        for (int t = 0; t < timeSteps; t++)
        {
            int offset = t * numClasses;
            int bestIdx = 0;
            float bestVal = logits[offset];
            for (int c = 1; c < numClasses; c++)
            {
                float v = logits[offset + c];
                if (v > bestVal)
                {
                    bestVal = v;
                    bestIdx = c;
                }
            }

            if (bestIdx != 0 && bestIdx != prevIdx)
            {
                int charIdx = bestIdx - 1;
                if (charIdx < charset.Count)
                    sb.Append(charset[charIdx]);
                else if (charIdx == charset.Count)
                    sb.Append(' ');
            }

            prevIdx = bestIdx;
        }

        return sb.ToString();
    }

    public void Dispose() => RefreshModels();
}
