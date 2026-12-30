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
/// Thread-safe reference-counted wrapper keeping a native ONNX session alive until all in-flight leases finish.
/// </summary>
internal sealed class RefCountedSession<TSession> where TSession : class, IDisposable
{
    private TSession? _value;
    private int _refCount = 1;

    public RefCountedSession(TSession value)
    {
        _value = value ?? throw new ArgumentNullException(nameof(value));
    }

    public TSession? Value => Volatile.Read(ref _value);

    /// <summary>CONC-07: 1 = solo el pin del pool (sin leases) → evictable.</summary>
    internal int Count => Volatile.Read(ref _refCount);

    public bool TryAddRef()
    {
        while (true)
        {
            int current = Volatile.Read(ref _refCount);
            if (current <= 0)
                return false;
            if (Interlocked.CompareExchange(ref _refCount, current + 1, current) == current)
                return true;
        }
    }

    public void Release()
    {
        int remaining = Interlocked.Decrement(ref _refCount);
        if (remaining == 0)
        {
            Interlocked.Exchange(ref _value, null)?.Dispose();
        }
        else if (remaining < 0)
        {
            Interlocked.Increment(ref _refCount);
        }
    }
}

internal readonly struct SessionLease<TSession> : IDisposable where TSession : class, IDisposable
{
    private readonly RefCountedSession<TSession>? _holder;
    private readonly TSession? _value;

    public SessionLease(RefCountedSession<TSession> holder, TSession value)
    {
        _holder = holder;
        _value = value;
    }

    public TSession Value => _value ?? throw new ObjectDisposedException(nameof(SessionLease<TSession>));

    internal bool TryClone(out SessionLease<TSession> clone)
    {
        if (_holder is not null && _value is not null && _holder.TryAddRef())
        {
            clone = new SessionLease<TSession>(_holder, _value);
            return true;
        }
        clone = default;
        return false;
    }

    public void Dispose()
    {
        _holder?.Release();
    }
}

/// <summary>
/// Coordinates lifetime of cached detector and recognizer sessions so Refresh/Dispose never
/// frees a native session while an inference call holds a lease.
/// </summary>
internal sealed class OnnxSessionPool<TSession> : IDisposable where TSession : class, IDisposable
{
    // CONC-07: máximo de recognizers cacheados; los sin leases activos se evictan.
    internal const int MaxCachedRecSessions = 2;

    private readonly object _sync = new();
    private bool _disposed;
    private RefCountedSession<TSession>? _detSession;
    private string? _loadedDetPath;
    private readonly Dictionary<string, (RefCountedSession<TSession> Session, IReadOnlyList<string> Charset)> _recSessions =
        new(StringComparer.OrdinalIgnoreCase);

    public bool IsDisposed
    {
        get
        {
            lock (_sync)
                return _disposed;
        }
    }

    public (SessionLease<TSession> Det, SessionLease<TSession> Rec, IReadOnlyList<string> Charset) Acquire(
        string detPath,
        string recPath,
        Func<string, TSession> detFactory,
        Func<string, (TSession Session, IReadOnlyList<string> Charset)> recFactory)
    {
        while (true)
        {
            // Camino rápido: todo cacheado → solo refs bajo el lock (sin trabajo nativo).
            lock (_sync)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);

                if (_detSession is not null &&
                    string.Equals(_loadedDetPath, detPath, StringComparison.OrdinalIgnoreCase) &&
                    _recSessions.TryGetValue(recPath, out var cachedRec) &&
                    TryAddLeasesLocked(_detSession, cachedRec.Session, out var fastDet, out var fastRec))
                {
                    return (new SessionLease<TSession>(_detSession, fastDet),
                            new SessionLease<TSession>(cachedRec.Session, fastRec),
                            cachedRec.Charset);
                }
            }

            // Camino lento (CONC-06): las factories crean sesiones nativas FUERA del
            // lock (tardan segundos); el lock solo protege publicación y refs.
            bool detMiss;
            bool recMiss;
            lock (_sync)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                detMiss = _detSession is null || !string.Equals(_loadedDetPath, detPath, StringComparison.OrdinalIgnoreCase);
                recMiss = !_recSessions.ContainsKey(recPath);
            }

            TSession? newDet = null;
            TSession? newRec = null;
            IReadOnlyList<string>? newCharset = null;

            if (detMiss) newDet = detFactory(detPath);
            try
            {
                if (recMiss) (newRec, newCharset) = recFactory(recPath);
            }
            catch
            {
                // recFactory lanzó: la det recién creada nunca se publicó; liberarla.
                try { newDet?.Dispose(); } catch { }
                throw;
            }

            RefCountedSession<TSession>? oldDetToRelease = null;
            List<TSession> orphans = [];
            List<RefCountedSession<TSession>> toEvict = [];
            RefCountedSession<TSession>? detHolder = null;
            RefCountedSession<TSession>? recHolder = null;
            TSession detValue = null!;
            TSession recValue = null!;
            IReadOnlyList<string> charset = [];
            bool acquired = false;

            try
            {
                lock (_sync)
                {
                    ObjectDisposedException.ThrowIf(_disposed, this);

                    if (newDet is not null)
                    {
                        if (_detSession is null || !string.Equals(_loadedDetPath, detPath, StringComparison.OrdinalIgnoreCase))
                        {
                            oldDetToRelease = _detSession;
                            _detSession = new RefCountedSession<TSession>(newDet);
                            _loadedDetPath = detPath;
                        }
                        else
                        {
                            orphans.Add(newDet); // otra thread publicó la det de esta ruta
                        }
                        newDet = null;
                    }

                    if (newRec is not null)
                    {
                        if (!_recSessions.ContainsKey(recPath))
                            _recSessions[recPath] = (new RefCountedSession<TSession>(newRec), newCharset!);
                        else
                            orphans.Add(newRec); // otra thread publicó el rec de esta ruta
                        newRec = null;
                    }

                    // AI-03: Refresh() o una evicción pueden haber quitado det/rec entre
                    // el check y la publicación; si falta alguno, reintentar el bucle.
                    if (_detSession is not null &&
                        string.Equals(_loadedDetPath, detPath, StringComparison.OrdinalIgnoreCase) &&
                        _recSessions.TryGetValue(recPath, out var recEntry) &&
                        TryAddLeasesLocked(_detSession, recEntry.Session, out detValue, out recValue))
                    {
                        detHolder = _detSession;
                        recHolder = recEntry.Session;
                        charset = recEntry.Charset;
                        acquired = true;

                        // CONC-07: evicción LRU simple — conservar como máximo MaxCachedRecSessions
                        // recognizers; solo se evictan los que no tienen leases activos (Count==1).
                        if (_recSessions.Count > MaxCachedRecSessions)
                        {
                            foreach (var kv in _recSessions.ToList())
                            {
                                if (_recSessions.Count <= MaxCachedRecSessions) break;
                                if (ReferenceEquals(kv.Value.Session, recHolder)) continue;
                                if (kv.Value.Session.Count != 1) continue; // leases activos: no tocar
                                toEvict.Add(kv.Value.Session);
                                _recSessions.Remove(kv.Key);
                            }
                        }
                    }
                }
            }
            catch
            {
                // AI-02: liberar cualquier sesión aún no transferida (p. ej. si Dispose()
                // corrió mientras las factories estaban fuera del lock), oldDet y huérfanas.
                try { newDet?.Dispose(); } catch { }
                try { newRec?.Dispose(); } catch { }
                oldDetToRelease?.Release();
                foreach (var orphan in orphans)
                {
                    try { orphan.Dispose(); } catch { }
                }
                throw;
            }

            oldDetToRelease?.Release();
            foreach (var orphan in orphans)
            {
                try { orphan.Dispose(); } catch { }
            }
            foreach (var evicted in toEvict)
                evicted.Release();

            if (acquired)
                return (new SessionLease<TSession>(detHolder!, detValue), new SessionLease<TSession>(recHolder!, recValue), charset);
        }
    }

    /// <summary>Toma refs de ambas sesiones bajo el lock; ante fallo libera
    /// parcialmente lo tomado (semántica original de Acquire).</summary>
    private bool TryAddLeasesLocked(
        RefCountedSession<TSession> detHolder,
        RefCountedSession<TSession> recHolder,
        out TSession detValue,
        out TSession recValue)
    {
        detValue = null!;
        recValue = null!;

        if (!detHolder.TryAddRef()) return false;
        detValue = detHolder.Value ?? throw new ObjectDisposedException(nameof(OnnxSessionPool<TSession>));

        if (!recHolder.TryAddRef())
        {
            detHolder.Release();
            return false;
        }

        var value = recHolder.Value;
        if (value is null)
        {
            recHolder.Release();
            detHolder.Release();
            return false;
        }
        recValue = value;
        return true;
    }

    public void Refresh()
    {
        List<RefCountedSession<TSession>> toRelease;
        lock (_sync)
        {
            toRelease = DetachAllLocked();
        }

        foreach (var holder in toRelease)
            holder.Release();
    }

    public void Dispose()
    {
        List<RefCountedSession<TSession>> toRelease;
        lock (_sync)
        {
            if (_disposed)
                return;
            _disposed = true;
            toRelease = DetachAllLocked();
        }

        foreach (var holder in toRelease)
            holder.Release();
    }

    private List<RefCountedSession<TSession>> DetachAllLocked()
    {
        var list = new List<RefCountedSession<TSession>>(_recSessions.Count + 1);
        if (_detSession is not null)
        {
            list.Add(_detSession);
            _detSession = null;
            _loadedDetPath = null;
        }

        foreach (var entry in _recSessions.Values)
            list.Add(entry.Session);
        _recSessions.Clear();
        return list;
    }
}

/// <summary>
/// Cross-platform neural OCR engine powered by ONNX Runtime and PaddleOCR / RapidOCR models.
/// </summary>
public sealed class OnnxOcrService : IOcrService, IDisposable
{
    private readonly object _sync = new();
    private readonly Func<OcrModelInventory> _inventoryProvider;
    private readonly OnnxSessionPool<InferenceSession> _sessionPool = new();

    private volatile OcrModelInventory? _cachedInventory;
    private int _inventoryVersion;
    private string? _preferredDetector;

    public string? PreferredDetector
    {
        get => _preferredDetector;
        set
        {
            if (string.Equals(_preferredDetector, value, StringComparison.OrdinalIgnoreCase))
                return;
            _preferredDetector = value;
            Interlocked.Increment(ref _inventoryVersion);
            _cachedInventory = null;
        }
    }

    public OnnxOcrService(Func<OcrModelInventory>? inventoryProvider = null)
    {
        _inventoryProvider = inventoryProvider ?? (() => OcrModelDiscovery.DiscoverModelsWithPreference(_preferredDetector));
    }

    public bool IsSupported => GetInventory().IsReady;

    public OcrModelInventory GetInventory()
    {
        if (_sessionPool.IsDisposed)
            return new OcrModelInventory(null, null, Array.Empty<DiscoveredOcrRecModel>(), 0);

        // AI-21: lectura sin lock para no bloquear la UI durante E/S de descubrimiento de modelos.
        var cached = _cachedInventory;
        if (cached is not null)
            return cached;

        int version = Volatile.Read(ref _inventoryVersion);
        var fresh = _inventoryProvider();
        if (Volatile.Read(ref _inventoryVersion) == version)
            _cachedInventory = fresh;
        return fresh;
    }

    public Task<OcrModelInventory> GetInventoryAsync(CancellationToken ct = default)
    {
        var cached = _cachedInventory;
        if (cached is not null)
            return Task.FromResult(cached);
        return Task.Run(GetInventory, ct);
    }

    public void RefreshModels()
    {
        Interlocked.Increment(ref _inventoryVersion);
        _cachedInventory = null;

        _sessionPool.Refresh();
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

        if (_sessionPool.IsDisposed)
            return new OcrRecognitionResult(false, "", "OCR service is disposed.");

        var inv = GetInventory();
        if (!inv.IsReady || string.IsNullOrEmpty(inv.DetModelPath))
            return new OcrRecognitionResult(false, "", "No ONNX OCR models found.");

        var recModel = SelectRecModel(inv.RecModels, languageTag);
        if (recModel is null)
            return new OcrRecognitionResult(false, "", "No ONNX recognition model available.");

        using var snapshot = bitmap.Copy();
        if (snapshot is null)
            return new OcrRecognitionResult(false, "");
        snapshot.SetImmutable();

        try
        {
            return await Task.Run(() => RecognizeInternal(snapshot, inv.DetModelPath!, recModel, ct), ct).ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
            return new OcrRecognitionResult(false, "", "OCR service is disposed.");
        }
    }

    // CONC-08: timeout por Run para que un Run patológico no ocupe el worker indefinidamente.
    internal static readonly TimeSpan OcrRunTimeout = TimeSpan.FromSeconds(120);

    private static IDisposableReadOnlyCollection<DisposableNamedOnnxValue> RunWithTimeout(
        SessionLease<InferenceSession> sessionLease, IReadOnlyCollection<NamedOnnxValue> feeds, string label)
    {
        // AI-19: ejecutar en el propio hilo OCR usando RunOptions.Terminate para no duplicar hilos en el ThreadPool.
        using var runOptions = new RunOptions();
        using var timeoutCts = new CancellationTokenSource(OcrRunTimeout);
        using var reg = timeoutCts.Token.Register(() =>
        {
            try { runOptions.Terminate = true; } catch { }
        });
        try
        {
            return sessionLease.Value.Run(feeds, sessionLease.Value.OutputNames, runOptions);
        }
        catch (OnnxRuntimeException) when (timeoutCts.IsCancellationRequested)
        {
            throw new TimeoutException($"La inferencia OCR ({label}) superó {OcrRunTimeout.TotalSeconds:0} s.");
        }
    }

    /// <summary>
    /// AI-01: clona el lease para que la sesión nativa permanezca viva hasta que el
    /// Run termine, incluso si el timeout expira y el llamador dispone su propio lease.
    /// </summary>
    internal static bool TryRunWithTimeout<TSession, TResult>(
        SessionLease<TSession> lease,
        Func<TSession, TResult> action,
        TimeSpan timeout,
        out TResult result) where TSession : class, IDisposable
    {
        if (!lease.TryClone(out var runLease))
            throw new ObjectDisposedException(nameof(SessionLease<TSession>));

        var task = Task.Run(() =>
        {
            try { return action(runLease.Value); }
            finally { runLease.Dispose(); }
        });
        result = default!;
        if (!task.Wait(timeout))
        {
            task.ContinueWith(t =>
            {
                if (t.Exception is null && t.Result is IDisposable disposable)
                    try { disposable.Dispose(); } catch { }
            }, TaskScheduler.Default);
            return false;
        }
        result = task.Result;
        return true;
    }

    /// <summary>Corre <paramref name="action"/> con timeout; si expira, best effort
    /// dispose del resultado tardío (si es IDisposable) y false.</summary>
    internal static bool TryRunWithTimeout<TResult>(Func<TResult> action, TimeSpan timeout, out TResult result)
    {
        var task = Task.Run(action);
        result = default!;
        if (!task.Wait(timeout))
        {
            task.ContinueWith(t =>
            {
                if (t.Exception is null && t.Result is IDisposable disposable)
                    try { disposable.Dispose(); } catch { }
            }, TaskScheduler.Default);
            return false;
        }
        result = task.Result;
        return true;
    }

    private OcrRecognitionResult RecognizeInternal(
        SKBitmap bitmap,
        string detPath,
        DiscoveredOcrRecModel recModel,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        var (detLease, recLease, charset) = _sessionPool.Acquire(
            detPath,
            recModel.ModelPath,
            CreateSession,
            path => LoadRecSession(path, recModel.DictPath));

        using (detLease)
        using (recLease)
        {
            using var sourceImage = SKImage.FromBitmap(bitmap);
            if (sourceImage is null)
                return new OcrRecognitionResult(false, "");

            var boxes = DetectTextBoxes(detLease, sourceImage, bitmap.Width, bitmap.Height, ct);
            if (boxes.Count == 0 && Math.Max(bitmap.Width, bitmap.Height) < 280)
                boxes.Add(new SKRectI(0, 0, bitmap.Width, bitmap.Height));

            if (boxes.Count == 0)
                return new OcrRecognitionResult(false, "");

            return RecognizeBoxesCore(boxes, box => RecognizeBox(recLease, charset, sourceImage, box), ct);
        }
    }

    internal static OcrRecognitionResult RecognizeBoxesCore(
        IReadOnlyList<SKRectI> boxes,
        Func<SKRectI, string> recognizeBox,
        CancellationToken ct)
    {
        var lines = new List<(string Text, OcrTextRegion? Rect)>();
        var regions = new List<OcrTextRegion>();
        var textLines = new List<OcrTextLine>();

        foreach (var box in boxes)
        {
            ct.ThrowIfCancellationRequested();
            if (box.Width < 3 || box.Height < 3)
                continue;

            string text;
            try
            {
                text = recognizeBox(box);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                System.Diagnostics.Trace.TraceWarning($"[OnnxOcrService] Error al reconocer box ({box.Left},{box.Top},{box.Width}x{box.Height}): {ex.Message}");
                continue;
            }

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

    private static (InferenceSession Session, IReadOnlyList<string> Charset) LoadRecSession(string modelPath, string? dictPath)
    {
        var session = CreateSession(modelPath);
        try
        {
            var charset = LoadCharset(session, dictPath);
            return (session, charset);
        }
        catch
        {
            session.Dispose();
            throw;
        }
    }

    private static InferenceSession CreateSession(string modelPath)
    {
        using var opts = new SessionOptions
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

    internal static DiscoveredOcrRecModel? SelectRecModel(IReadOnlyList<DiscoveredOcrRecModel> models, string? languageTag)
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

        bool isCjk = shortCode.Equals("zh", StringComparison.OrdinalIgnoreCase) ||
                     shortCode.Equals("ja", StringComparison.OrdinalIgnoreCase) ||
                     shortCode.Equals("ko", StringComparison.OrdinalIgnoreCase);

        if (isCjk)
        {
            return models.FirstOrDefault(m => string.Equals(m.Tag, "multi", StringComparison.OrdinalIgnoreCase))
                ?? models.FirstOrDefault(m => string.Equals(m.Tag, "latin", StringComparison.OrdinalIgnoreCase))
                ?? models.FirstOrDefault(m => string.Equals(m.Tag, "en", StringComparison.OrdinalIgnoreCase))
                ?? models[0];
        }

        return models.FirstOrDefault(m => string.Equals(m.Tag, "latin", StringComparison.OrdinalIgnoreCase))
            ?? models.FirstOrDefault(m => string.Equals(m.Tag, "en", StringComparison.OrdinalIgnoreCase))
            ?? models.FirstOrDefault(m => string.Equals(m.Tag, "multi", StringComparison.OrdinalIgnoreCase))
            ?? models[0];
    }

    private static unsafe List<SKRectI> DetectTextBoxes(SessionLease<InferenceSession> detLease, SKImage sourceImage, int srcW, int srcH, CancellationToken ct)
    {
        const int pad = 16;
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
            canvas.DrawImage(
                sourceImage,
                new SKRect(0, 0, srcW, srcH),
                new SKRect(pad * scale, pad * scale, (pad + srcW) * scale, (pad + srcH) * scale),
                new SKSamplingOptions(SKCubicResampler.Mitchell));
            canvas.Flush();
        }

        var tensor = new DenseTensor<float>([1, 3, targetH, targetW]);
        var span = tensor.Buffer.Span;
        int hw = targetW * targetH;

        IntPtr canvasPixels = canvasBmp.GetPixels();
        if (canvasPixels == IntPtr.Zero)
            return [];

        byte* ptr = (byte*)canvasPixels.ToPointer();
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
        string inputName = detLease.Value.InputMetadata.Keys.First();
        using var results = RunWithTimeout(detLease, [NamedOnnxValue.CreateFromTensor(inputName, tensor)], "detector");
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

        return SortBoxesReadingOrder(boxes);
    }

    internal static List<SKRectI> SortBoxesReadingOrder(List<SKRectI> boxes)
    {
        if (boxes.Count <= 1)
            return boxes;

        // First sort by strict total order so band grouping is deterministic and never throws ArgumentException.
        var byCenterY = new List<SKRectI>(boxes);
        byCenterY.Sort((a, b) =>
        {
            int cyA = a.Top + a.Height / 2;
            int cyB = b.Top + b.Height / 2;
            int cmp = cyA.CompareTo(cyB);
            if (cmp != 0) return cmp;
            cmp = a.Top.CompareTo(b.Top);
            return cmp != 0 ? cmp : a.Left.CompareTo(b.Left);
        });

        var bands = new List<(double SumTop, double SumBottom, double SumCy, List<SKRectI> Items)>();
        foreach (var box in byCenterY)
        {
            double boxCy = box.Top + box.Height / 2.0;
            if (bands.Count > 0)
            {
                var last = bands[^1];
                int count = last.Items.Count;
                double avgTop = last.SumTop / count;
                double avgBottom = last.SumBottom / count;
                double bandH = Math.Max(1.0, avgBottom - avgTop);
                double minH = Math.Min(bandH, box.Height);
                double overlap = Math.Min(avgBottom, box.Bottom) - Math.Max(avgTop, box.Top);

                if (overlap > minH * 0.45)
                {
                    last.Items.Add(box);
                    bands[^1] = (last.SumTop + box.Top, last.SumBottom + box.Bottom, last.SumCy + boxCy, last.Items);
                    continue;
                }
            }

            bands.Add((box.Top, box.Bottom, boxCy, [box]));
        }

        bands.Sort((a, b) =>
        {
            int cmp = (a.SumCy / a.Items.Count).CompareTo(b.SumCy / b.Items.Count);
            if (cmp != 0) return cmp;
            cmp = a.Items[0].Top.CompareTo(b.Items[0].Top);
            return cmp != 0 ? cmp : a.Items[0].Left.CompareTo(b.Items[0].Left);
        });

        var sorted = new List<SKRectI>(boxes.Count);
        foreach (var band in bands)
        {
            band.Items.Sort((a, b) =>
            {
                int cmp = a.Left.CompareTo(b.Left);
                return cmp != 0 ? cmp : a.Top.CompareTo(b.Top);
            });
            sorted.AddRange(band.Items);
        }

        return sorted;
    }

    private static unsafe string RecognizeBox(
        SessionLease<InferenceSession> recLease,
        IReadOnlyList<string> charset,
        SKImage sourceImage,
        SKRectI box)
    {
        const int targetH = 48;
        int targetW = Math.Clamp((int)Math.Ceiling(targetH * (double)box.Width / Math.Max(1, box.Height)), 16, 640);

        using var cropBmp = new SKBitmap(new SKImageInfo(targetW, targetH, SKColorType.Bgra8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(cropBmp))
        {
            canvas.Clear(SKColors.White);
            canvas.DrawImage(
                sourceImage,
                new SKRect(box.Left, box.Top, box.Right, box.Bottom),
                new SKRect(0, 0, targetW, targetH),
                new SKSamplingOptions(SKCubicResampler.Mitchell));
            canvas.Flush();
        }

        var tensor = new DenseTensor<float>([1, 3, targetH, targetW]);
        var span = tensor.Buffer.Span;
        int hw = targetW * targetH;

        IntPtr cropPixels = cropBmp.GetPixels();
        if (cropPixels == IntPtr.Zero)
            return "";

        byte* ptr = (byte*)cropPixels.ToPointer();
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

        string inputName = recLease.Value.InputMetadata.Keys.First();
        using var results = RunWithTimeout(recLease, [NamedOnnxValue.CreateFromTensor(inputName, tensor)], "recognizer");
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

    public void Dispose()
    {
        lock (_sync)
        {
            _cachedInventory = null;
        }

        _sessionPool.Dispose();
    }
}
