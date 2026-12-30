using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using Microsoft.ML.Tokenizers;

namespace LupasReader.Services.Translation;

/// <summary>
/// Offline neural machine translation using ONNX Runtime (Opus-MT Int8 and NLLB-200 Int8).
/// Keeps at most one model loaded in memory at a time and caches recent segment translations.
/// </summary>
public sealed class OnnxTranslationService : ITranslationService
{
    private const int MaxCacheEntries = 256;
    private const int MaxInputTokensPerSegment = 480;
    private const int MaxGeneratedTokens = 512;

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly int _maxCacheEntries;
    private readonly Dictionary<string, LinkedListNode<(string Key, string Value)>> _cache = new(StringComparer.Ordinal);
    private readonly LinkedList<(string Key, string Value)> _cacheOrder = new();
    private readonly LogService? _log;

    public OnnxTranslationService(LogService? log = null)
        : this(log, MaxCacheEntries)
    {
    }

    internal OnnxTranslationService(LogService? log, int maxCacheEntries)
    {
        _log = log;
        _maxCacheEntries = Math.Max(1, maxCacheEntries);
    }

    private LoadedTranslationModel? _loaded;
    private int _disposed;
    private int _activeUsers;
    private int _gateDisposed;
    private int _unloadRequested; // CONC-09: unload pospuesto mientras hay traducción activa

    private bool IsDisposed => Volatile.Read(ref _disposed) != 0;

    private bool TryEnterGateUser()
    {
        if (IsDisposed) return false;
        Interlocked.Increment(ref _activeUsers);
        if (IsDisposed)
        {
            ExitGateUser();
            return false;
        }
        return true;
    }

    private void ExitGateUser()
    {
        if (Interlocked.Decrement(ref _activeUsers) == 0 && IsDisposed)
            TryFinalizeDispose();
    }

    private void TryFinalizeDispose()
    {
        if (!IsDisposed || Volatile.Read(ref _activeUsers) != 0)
            return;
        if (Interlocked.Exchange(ref _gateDisposed, 1) != 0)
            return;

        try
        {
            _loaded?.Dispose();
            _loaded = null;
        }
        finally
        {
            try { _gate.Dispose(); } catch (ObjectDisposedException) { }
        }
    }

    public async Task<string> TranslateAsync(
        TranslationRequest request,
        IProgress<TranslationProgress>? progress = null,
        CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        ArgumentNullException.ThrowIfNull(request);

        if (string.IsNullOrWhiteSpace(request.Text))
            return string.Empty;

        if (request.BridgePair is { } bridge)
            return await TranslateBridgeAsync(request.Text, bridge, progress, ct).ConfigureAwait(false);

        if (request.DirectModel is null)
            throw new ArgumentException("Se requiere un modelo directo o puente para traducir.", nameof(request));

        return await TranslateWithSingleModelAsync(
            request.Text,
            request.DirectModel,
            request.NllbSourceCode,
            request.NllbTargetCode,
            progress,
            ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Descarga el modelo cargado. Puede bloquear hasta ~3 s si hay una traducción en curso;
    /// preferir <see cref="UnloadCurrentModelAsync"/> fuera de hilos en segundo plano.
    /// </summary>
    public void UnloadCurrentModel()
    {
        if (!TryEnterGateUser())
            return;

        bool gateAcquired = false;
        try
        {
            // CONC-09: espera acotada; si hay traducción en curso, se pospone
            // (la descarga la hará el final de la traducción o el Dispose).
            if (_gate.Wait(TimeSpan.FromSeconds(3)))
            {
                gateAcquired = true;
                _loaded?.Dispose();
                _loaded = null;
                Interlocked.Exchange(ref _unloadRequested, 0);
            }
            else
            {
                Interlocked.Exchange(ref _unloadRequested, 1);
                _log?.Warn("Translation", "UnloadCurrentModel pospuesto: el modelo está en uso por una traducción.");
            }
        }
        catch (ObjectDisposedException)
        {
        }
        finally
        {
            if (gateAcquired)
            {
                try { _gate.Release(); } catch (ObjectDisposedException) { }
            }
            ExitGateUser();
        }
    }

    public async Task UnloadCurrentModelAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (!TryEnterGateUser())
            return;

        bool gateAcquired = false;
        try
        {
            if (await _gate.WaitAsync(TimeSpan.FromSeconds(3), ct).ConfigureAwait(false))
            {
                gateAcquired = true;
                _loaded?.Dispose();
                _loaded = null;
                Interlocked.Exchange(ref _unloadRequested, 0);
            }
            else
            {
                Interlocked.Exchange(ref _unloadRequested, 1);
                _log?.Warn("Translation", "UnloadCurrentModelAsync pospuesto: el modelo está en uso por una traducción.");
            }
        }
        catch (ObjectDisposedException)
        {
        }
        finally
        {
            if (gateAcquired)
            {
                try { _gate.Release(); } catch (ObjectDisposedException) { }
            }
            ExitGateUser();
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        TryFinalizeDispose();
    }

    private sealed class SyncProgress<T>(Action<T> onReport) : IProgress<T>
    {
        public void Report(T value) => onReport(value);
    }

    internal static async Task<string> ExecuteBridgeAsync(
        string text,
        Func<string, IProgress<TranslationProgress>?, CancellationToken, Task<string>> runHop1,
        Func<string, IProgress<TranslationProgress>?, CancellationToken, Task<string>> runHop2,
        IProgress<TranslationProgress>? progress,
        CancellationToken ct)
    {
        var hop1Segments = SplitIntoSegments(text);
        if (hop1Segments.Count == 0)
            return string.Empty;

        int estimatedTotal = hop1Segments.Count * 2;
        var hop1Progress = progress is null
            ? null
            : new SyncProgress<TranslationProgress>(p =>
                progress.Report(new TranslationProgress(p.CompletedSegments, estimatedTotal, p.PartialText)));

        string intermediate = await runHop1(text, hop1Progress, ct).ConfigureAwait(false);

        var hop2Segments = SplitIntoSegments(intermediate);
        if (hop2Segments.Count == 0)
        {
            progress?.Report(new TranslationProgress(hop1Segments.Count, hop1Segments.Count, string.Empty));
            return string.Empty;
        }

        int exactTotal = hop1Segments.Count + hop2Segments.Count;
        var hop2Progress = progress is null
            ? null
            : new SyncProgress<TranslationProgress>(p =>
                progress.Report(new TranslationProgress(hop1Segments.Count + p.CompletedSegments, exactTotal, p.PartialText)));

        return await runHop2(intermediate, hop2Progress, ct).ConfigureAwait(false);
    }

    private Task<string> TranslateBridgeAsync(
        string text,
        DiscoveredBridgePair bridge,
        IProgress<TranslationProgress>? progress,
        CancellationToken ct)
        => ExecuteBridgeAsync(
            text,
            (src, p, token) => TranslateWithSingleModelAsync(src, bridge.FirstHop, null, null, p, token),
            (mid, p, token) => TranslateWithSingleModelAsync(mid, bridge.SecondHop, null, null, p, token),
            progress,
            ct);

    private async Task<string> TranslateWithSingleModelAsync(
        string text,
        DiscoveredTranslationModel modelInfo,
        string? nllbSrc,
        string? nllbTgt,
        IProgress<TranslationProgress>? progress,
        CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);

        var segments = SplitIntoSegments(text);
        if (segments.Count == 0)
            return string.Empty;

        if (!TryEnterGateUser())
            throw new ObjectDisposedException(nameof(OnnxTranslationService));

        try
        {
            return await Task.Run(async () =>
            {
                bool gateAcquired = false;
                try
                {
                    await _gate.WaitAsync(ct).ConfigureAwait(false);
                    gateAcquired = true;

                    ct.ThrowIfCancellationRequested();
                    ObjectDisposedException.ThrowIf(IsDisposed, this);

                    var loaded = EnsureModelLoaded(modelInfo);

                    var sb = new StringBuilder();
                    int completed = 0;

                    foreach (var seg in segments)
                    {
                        ct.ThrowIfCancellationRequested();
                        ObjectDisposedException.ThrowIf(IsDisposed, this);

                        if (seg.IsLineBreak)
                        {
                            sb.AppendLine();
                            completed++;
                            progress?.Report(new TranslationProgress(completed, segments.Count, sb.ToString()));
                            continue;
                        }

                        string cacheKey = $"{modelInfo.Descriptor.Id}|{nllbSrc}|{nllbTgt}|{seg.Text}";
                        if (!TryGetFromCache(cacheKey, out string translated))
                        {
                            translated = TranslateSegment(loaded, seg.Text, nllbSrc, nllbTgt, ct);
                            AddToCache(cacheKey, translated);
                        }

                        if (sb.Length > 0 && sb[^1] != '\n' && sb[^1] != '\r' && !string.IsNullOrEmpty(translated))
                            sb.Append(' ');
                        sb.Append(translated);

                        completed++;
                        progress?.Report(new TranslationProgress(completed, segments.Count, sb.ToString()));
                    }

                    return sb.ToString().Trim();
                }
                finally
                {
                    if (gateAcquired)
                    {
                        // AI-12: descargar bajo el mismo _gate antes de liberarlo para evitar
                        // tanto _unloadRequested atascado como descargas prematuras tras re-adquirir.
                        if (IsDisposed || Interlocked.Exchange(ref _unloadRequested, 0) != 0)
                        {
                            _loaded?.Dispose();
                            _loaded = null;
                        }
                        try { _gate.Release(); } catch (ObjectDisposedException) { }
                    }
                }
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            ExitGateUser();
        }
    }

    internal bool IsUnloadRequestedForTest => Volatile.Read(ref _unloadRequested) != 0;
    internal void SetUnloadRequestedForTest() => Interlocked.Exchange(ref _unloadRequested, 1);

    // AI-29: timeout por Run para que un modelo colgado no retenga _gate indefinidamente.
    internal static readonly TimeSpan TranslationRunTimeout = TimeSpan.FromSeconds(120);

    private static IDisposableReadOnlyCollection<DisposableNamedOnnxValue> RunSessionWithTimeout(
        InferenceSession session,
        IReadOnlyCollection<NamedOnnxValue> inputs,
        CancellationToken ct,
        TimeSpan timeout,
        string label)
    {
        using var runOptions = new RunOptions();
        using var timeoutCts = new CancellationTokenSource(timeout);
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token);
        using var reg = linkedCts.Token.Register(() =>
        {
            try { runOptions.Terminate = true; } catch { }
        });
        try
        {
            return session.Run(inputs, session.OutputNames, runOptions);
        }
        catch (OnnxRuntimeException) when (timeoutCts.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            throw new TimeoutException($"La inferencia de traducción ({label}) superó {timeout.TotalSeconds:0} s.");
        }
        catch (OnnxRuntimeException) when (ct.IsCancellationRequested)
        {
            throw new OperationCanceledException(ct);
        }
    }

    private LoadedTranslationModel EnsureModelLoaded(DiscoveredTranslationModel modelInfo)
    {
        if (_loaded is not null &&
            string.Equals(_loaded.Model.FolderPath, modelInfo.FolderPath, StringComparison.OrdinalIgnoreCase))
        {
            return _loaded;
        }

        _loaded?.Dispose();
        _loaded = null;
        _loaded = LoadedTranslationModel.Load(modelInfo, _log);
        return _loaded;
    }

    internal bool TryGetFromCache(string key, out string value)
    {
        lock (_cache)
        {
            if (_cache.TryGetValue(key, out var node))
            {
                _cacheOrder.Remove(node);
                _cacheOrder.AddLast(node);
                value = node.Value.Value;
                return true;
            }
            value = string.Empty;
            return false;
        }
    }

    internal void AddToCache(string key, string value)
    {
        lock (_cache)
        {
            if (_cache.TryGetValue(key, out var existing))
            {
                existing.Value = (key, value);
                _cacheOrder.Remove(existing);
                _cacheOrder.AddLast(existing);
                return;
            }

            while (_cache.Count >= _maxCacheEntries && _cacheOrder.First is { } oldest)
            {
                _cacheOrder.RemoveFirst();
                _cache.Remove(oldest.Value.Key);
            }

            var node = _cacheOrder.AddLast((key, value));
            _cache[key] = node;
        }
    }

    private static string TranslateSegment(
        LoadedTranslationModel model,
        string text,
        string? nllbSrc,
        string? nllbTgt,
        CancellationToken ct)
    {
        long[] inputIds = model.EncodeInput(text, nllbSrc);
        if (inputIds.Length == 0)
            return string.Empty;

        long[] attentionMask = new long[inputIds.Length];
        Array.Fill(attentionMask, 1L);

        var inputIdsTensor = new DenseTensor<long>(inputIds, [1, inputIds.Length]);
        var attnMaskTensor = new DenseTensor<long>(attentionMask, [1, attentionMask.Length]);

        var encoderInputs = new List<NamedOnnxValue>
        {
            NamedOnnxValue.CreateFromTensor("input_ids", inputIdsTensor),
            NamedOnnxValue.CreateFromTensor("attention_mask", attnMaskTensor)
        };

        using var encoderResults = RunSessionWithTimeout(model.Encoder, encoderInputs, ct, TranslationRunTimeout, "encoder");
        var hidden = encoderResults.First(r =>
            string.Equals(r.Name, "last_hidden_state", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(r.Name, "encoder_hidden_states", StringComparison.OrdinalIgnoreCase));
        Tensor<float> encoderHiddenStates = hidden.AsTensor<float>();

        List<long> generated = model.CreateInitialDecoderIds(nllbTgt);
        int prefixCount = generated.Count;

        bool hasUseCacheBranch = model.DecoderInputNames.Contains("use_cache_branch");
        string decInputName = model.DecoderInputNames.Contains("input_ids") ? "input_ids" : "decoder_input_ids";

        Dictionary<string, Tensor<float>>? pastDecoder = null;
        Dictionary<string, DenseTensor<float>>? cachedEncoder = null;

        if (hasUseCacheBranch)
        {
            pastDecoder = new Dictionary<string, Tensor<float>>(StringComparer.Ordinal);
            foreach (var kv in model.CreateEmptyPastTensors())
                pastDecoder[kv.Key] = kv.Value;
        }

        int maxSteps = Math.Min(MaxGeneratedTokens, Math.Max(32, inputIds.Length * 3 + 16));
        long lastToken = -1;
        int repeatCount = 0;

        var decoderInputs = new List<NamedOnnxValue>(model.DecoderInputNames.Count);
        IDisposableReadOnlyCollection<DisposableNamedOnnxValue>? prevDecoderResults = null;
        try
        {
            for (int step = 0; step < maxSteps; step++)
            {
                ct.ThrowIfCancellationRequested();

                bool useCache = hasUseCacheBranch && step > 0;
                long[] stepIds = useCache
                    ? [generated[^1]]
                    : generated.ToArray();

                decoderInputs.Clear();
                decoderInputs.Add(NamedOnnxValue.CreateFromTensor(decInputName, new DenseTensor<long>(stepIds, [1, stepIds.Length])));

                if (model.DecoderInputNames.Contains("encoder_hidden_states"))
                    decoderInputs.Add(NamedOnnxValue.CreateFromTensor("encoder_hidden_states", encoderHiddenStates));

                if (model.DecoderInputNames.Contains("encoder_attention_mask"))
                    decoderInputs.Add(NamedOnnxValue.CreateFromTensor("encoder_attention_mask", attnMaskTensor));

                if (hasUseCacheBranch)
                {
                    decoderInputs.Add(NamedOnnxValue.CreateFromTensor(
                        "use_cache_branch",
                        new DenseTensor<bool>(new[] { useCache }, [1])));

                    foreach (var pastName in model.PastKeyValueNames)
                    {
                        Tensor<float> tensor;
                        if (useCache && pastName.Contains(".encoder.", StringComparison.Ordinal) &&
                            cachedEncoder is not null && cachedEncoder.TryGetValue(pastName, out var encKv))
                        {
                            tensor = encKv;
                        }
                        else if (pastDecoder is not null && pastDecoder.TryGetValue(pastName, out var decKv))
                        {
                            tensor = decKv;
                        }
                        else
                        {
                            tensor = model.CreateEmptyPastTensor(pastName);
                        }

                        decoderInputs.Add(NamedOnnxValue.CreateFromTensor(pastName, tensor));
                    }
                }

                long nextToken;
                var currentResults = RunSessionWithTimeout(model.Decoder, decoderInputs, ct, TranslationRunTimeout, "decoder");
                bool transferred = false;
                try
                {
                    var logitsTensor = currentResults.First(r =>
                        string.Equals(r.Name, "logits", StringComparison.OrdinalIgnoreCase)).AsTensor<float>();
                    nextToken = ArgMaxLastPosition(logitsTensor);

                    if (hasUseCacheBranch)
                    {
                        pastDecoder ??= new Dictionary<string, Tensor<float>>(StringComparer.Ordinal);
                        if (step == 0)
                            cachedEncoder = new Dictionary<string, DenseTensor<float>>(StringComparer.Ordinal);

                        foreach (var res in currentResults)
                        {
                            if (!res.Name.StartsWith("present.", StringComparison.Ordinal))
                                continue;

                            string pastKey = "past_key_values." + res.Name["present.".Length..];
                            if (res.Name.Contains(".encoder.", StringComparison.Ordinal))
                            {
                                if (step == 0 && cachedEncoder is not null)
                                    cachedEncoder[pastKey] = CloneTensor(res.AsTensor<float>());
                            }
                            else
                            {
                                pastDecoder[pastKey] = res.AsTensor<float>();
                            }
                        }

                        // Keep currentResults alive so pastDecoder tensors stay backed by native memory
                        // until the next Decoder.Run completes (zero-copy double buffering).
                        prevDecoderResults?.Dispose();
                        prevDecoderResults = currentResults;
                        transferred = true;
                    }
                }
                finally
                {
                    if (!transferred)
                        currentResults.Dispose();
                }

                if (nextToken == model.EosTokenId)
                    break;

                if (nextToken == lastToken)
                {
                    repeatCount++;
                    if (repeatCount >= 12)
                        break;
                }
                else
                {
                    lastToken = nextToken;
                    repeatCount = 0;
                }

                generated.Add(nextToken);
            }
        }
        finally
        {
            prevDecoderResults?.Dispose();
        }

        var outputIds = generated.Skip(prefixCount);
        return model.DecodeOutput(outputIds);
    }

    private static long ArgMaxLastPosition(Tensor<float> logits)
    {
        var dims = logits.Dimensions;
        int seqLen = dims[1];
        int vocabSize = dims[2];
        int lastPos = seqLen - 1;

        int bestIdx = 0;
        float bestVal = float.NegativeInfinity;

        if (logits is DenseTensor<float> dense)
        {
            var span = dense.Buffer.Span;
            int offset = lastPos * vocabSize;
            for (int i = 0; i < vocabSize; i++)
            {
                float v = span[offset + i];
                if (v > bestVal)
                {
                    bestVal = v;
                    bestIdx = i;
                }
            }
        }
        else
        {
            for (int i = 0; i < vocabSize; i++)
            {
                float v = logits[0, lastPos, i];
                if (v > bestVal)
                {
                    bestVal = v;
                    bestIdx = i;
                }
            }
        }

        return bestIdx;
    }

    private static DenseTensor<float> CloneTensor(Tensor<float> source)
    {
        int[] dims = source.Dimensions.ToArray();
        if (source is DenseTensor<float> dense)
        {
            var copy = new float[dense.Length];
            dense.Buffer.Span.CopyTo(copy);
            return new DenseTensor<float>(copy, dims);
        }

        var flat = source.ToArray();
        return new DenseTensor<float>(flat, dims);
    }

    internal readonly record struct TextSegment(string Text, bool IsLineBreak);

    internal static List<TextSegment> SplitIntoSegments(string input)
    {
        var result = new List<TextSegment>();
        if (string.IsNullOrWhiteSpace(input))
            return result;

        var lines = input.Replace("\r\n", "\n", StringComparison.Ordinal)
                         .Replace('\r', '\n')
                         .Split('\n');

        bool firstNonEmptySeen = false;
        foreach (var rawLine in lines)
        {
            string line = rawLine.Trim();
            if (string.IsNullOrEmpty(line))
                continue;

            if (firstNonEmptySeen)
                result.Add(new TextSegment("\n", IsLineBreak: true));
            firstNonEmptySeen = true;

            if (line.Length <= 320)
            {
                result.Add(new TextSegment(line, IsLineBreak: false));
                continue;
            }

            const int hardMaxSegmentChars = 320;
            int start = 0;
            for (int i = 0; i < line.Length; i++)
            {
                char c = line[i];
                bool isCjkBoundary = c is '。' or '！' or '？' or '；' or '｡';
                bool isAsciiBoundary = (c == '.' || c == '!' || c == '?' || c == '…' || c == ';') &&
                                       (i + 1 >= line.Length || char.IsWhiteSpace(line[i + 1]));
                bool isBoundary = isCjkBoundary || isAsciiBoundary;

                if (isBoundary)
                {
                    if (isCjkBoundary)
                    {
                        while (i + 1 < line.Length && line[i + 1] is '」' or '』' or '”' or '）' or '】' or '》')
                            i++;
                    }

                    int len = i - start + 1;
                    if (len >= 40 || isCjkBoundary || i + 1 >= line.Length)
                    {
                        string chunk = line.Substring(start, len).Trim();
                        if (!string.IsNullOrEmpty(chunk))
                            result.Add(new TextSegment(chunk, IsLineBreak: false));
                        start = i + 1;
                    }
                    continue;
                }

                if (i - start + 1 >= hardMaxSegmentChars)
                {
                    int cutEnd = i + 1;
                    int minPreferred = start + hardMaxSegmentChars / 2;
                    int softCut = -1;
                    for (int k = i; k >= minPreferred; k--)
                    {
                        char kc = line[k];
                        if (char.IsWhiteSpace(kc) || kc is ',' or '、' or '，')
                        {
                            softCut = k + 1;
                            break;
                        }
                    }

                    if (softCut > start)
                        cutEnd = softCut;
                    else if (cutEnd < line.Length && char.IsHighSurrogate(line[cutEnd - 1]))
                        cutEnd--;

                    string chunk = line.Substring(start, cutEnd - start).Trim();
                    if (!string.IsNullOrEmpty(chunk))
                        result.Add(new TextSegment(chunk, IsLineBreak: false));
                    start = cutEnd;
                    i = cutEnd - 1;
                }
            }

            if (start < line.Length)
            {
                string tail = line[start..].Trim();
                if (!string.IsNullOrEmpty(tail))
                    result.Add(new TextSegment(tail, IsLineBreak: false));
            }
        }

        return result;
    }

    internal static string DecodePieces(IEnumerable<string> pieces, ISet<string>? specialTokens = null)
    {
        var sb = new StringBuilder();
        foreach (var piece in pieces)
        {
            if (string.IsNullOrEmpty(piece))
                continue;
            if (specialTokens is not null && specialTokens.Contains(piece))
                continue;
            sb.Append(piece);
        }

        return sb.ToString()
            .Replace('\u2581', ' ')
            .Trim();
    }

    private sealed class LoadedTranslationModel : IDisposable
    {
        public DiscoveredTranslationModel Model { get; }
        public InferenceSession Encoder { get; }
        public InferenceSession Decoder { get; }
        public HashSet<string> DecoderInputNames { get; }
        public List<string> PastKeyValueNames { get; }
        public long PadTokenId { get; }
        public long EosTokenId { get; }
        public long DecoderStartTokenId { get; }

        private readonly Func<string, IReadOnlyList<string>> _encodePieces;
        private readonly Dictionary<string, int> _tokenToId;
        private readonly Dictionary<int, string> _idToToken;
        private readonly HashSet<string> _specialTokens;
        private readonly int _unkTokenId;
        private readonly int _numHeads;
        private readonly int _headDim;

        private LoadedTranslationModel(
            DiscoveredTranslationModel model,
            InferenceSession encoder,
            InferenceSession decoder,
            Func<string, IReadOnlyList<string>> encodePieces,
            Dictionary<string, int> tokenToId,
            Dictionary<int, string> idToToken,
            HashSet<string> specialTokens,
            long padTokenId,
            long eosTokenId,
            long decoderStartTokenId,
            int numHeads,
            int headDim)
        {
            Model = model;
            Encoder = encoder;
            Decoder = decoder;
            _encodePieces = encodePieces;
            _tokenToId = tokenToId;
            _idToToken = idToToken;
            _specialTokens = specialTokens;
            PadTokenId = padTokenId;
            EosTokenId = eosTokenId;
            DecoderStartTokenId = decoderStartTokenId;
            _numHeads = numHeads;
            _headDim = headDim;

            _unkTokenId = tokenToId.TryGetValue("<unk>", out int unk) ? unk : 1;
            DecoderInputNames = new HashSet<string>(decoder.InputMetadata.Keys, StringComparer.Ordinal);
            PastKeyValueNames = decoder.InputMetadata.Keys
                .Where(k => k.StartsWith("past_key_values.", StringComparison.Ordinal))
                .ToList();
        }

        public static LoadedTranslationModel Load(DiscoveredTranslationModel model, LogService? log = null)
        {
            using var sessionOptions = new SessionOptions
            {
                IntraOpNumThreads = Math.Clamp(Environment.ProcessorCount / 2, 2, 6),
                InterOpNumThreads = 1,
                ExecutionMode = ExecutionMode.ORT_SEQUENTIAL,
                GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL
            };

            var encoder = new InferenceSession(model.EncoderPath, sessionOptions);
            InferenceSession? decoder = null;
            try
            {
                decoder = new InferenceSession(model.DecoderPath, sessionOptions);
                var (padId, eosId, decStartId, numHeads, headDim) = ReadConfig(model.FolderPath);

                Func<string, IReadOnlyList<string>> encodePieces;
                Dictionary<string, int> tokenToId;
                Dictionary<int, string> idToToken;
                var specialTokens = new HashSet<string>(StringComparer.Ordinal)
                {
                    "<pad>", "</s>", "<s>", "<unk>"
                };

                if (model.Descriptor.Kind == TranslationModelKind.OpusMt)
                {
                    encodePieces = LoadSubwordEncoder(Path.Combine(model.FolderPath, "source.spm"), log);
                    (tokenToId, idToToken) = LoadOpusVocab(Path.Combine(model.FolderPath, "vocab.json"));
                }
                else
                {
                    encodePieces = LoadSubwordEncoder(Path.Combine(model.FolderPath, "sentencepiece.bpe.model"), log);
                    (tokenToId, idToToken) = LoadNllbTokenizerJson(
                        Path.Combine(model.FolderPath, "tokenizer.json"),
                        specialTokens);
                }

                return new LoadedTranslationModel(
                    model, encoder, decoder, encodePieces, tokenToId, idToToken, specialTokens,
                    padId, eosId, decStartId, numHeads, headDim);
            }
            catch
            {
                decoder?.Dispose();
                encoder.Dispose();
                throw;
            }
        }

        private static Func<string, IReadOnlyList<string>> LoadSubwordEncoder(string spmPath, LogService? log)
        {
            try
            {
                using var bpeStream = File.OpenRead(spmPath);
                var llama = LlamaTokenizer.Create(
                    bpeStream,
                    addBeginOfSentence: false,
                    addEndOfSentence: false);
                return text => llama.EncodeToTokens(text, out _).Select(t => t.Value).ToList();
            }
            catch (Exception ex) when (ex is not IOException and not UnauthorizedAccessException)
            {
                if (log is not null)
                    log.Info("OnnxTranslation", $"Fallback a SentencePiece Unigram para '{spmPath}': {ex.Message}");
                else
                    Trace.TraceInformation($"[OnnxTranslation] Fallback a SentencePiece Unigram para '{spmPath}': {ex.Message}");
                using var unigramStream = File.OpenRead(spmPath);
                var unigram = SentencePieceUnigramTokenizer.Load(unigramStream);
                return unigram.EncodeToPieces;
            }
        }

        public long[] EncodeInput(string text, string? nllbSourceCode)
        {
            var pieces = _encodePieces(text);
            var ids = new List<long>(pieces.Count + 2);

            if (Model.Descriptor.Kind == TranslationModelKind.Nllb200 &&
                !string.IsNullOrWhiteSpace(nllbSourceCode) &&
                _tokenToId.TryGetValue(nllbSourceCode, out int srcLangId))
            {
                ids.Add(srcLangId);
            }

            foreach (var piece in pieces)
            {
                if (ids.Count >= MaxInputTokensPerSegment - 1)
                    break;

                if (_tokenToId.TryGetValue(piece, out int id))
                    ids.Add(id);
                else
                    ids.Add(_unkTokenId);
            }

            ids.Add(EosTokenId);
            return ids.ToArray();
        }

        public List<long> CreateInitialDecoderIds(string? nllbTargetCode)
        {
            var ids = new List<long> { DecoderStartTokenId };
            if (Model.Descriptor.Kind == TranslationModelKind.Nllb200 &&
                !string.IsNullOrWhiteSpace(nllbTargetCode) &&
                _tokenToId.TryGetValue(nllbTargetCode, out int tgtLangId))
            {
                ids.Add(tgtLangId);
            }
            return ids;
        }

        public string DecodeOutput(IEnumerable<long> tokenIds)
        {
            var pieces = new List<string>();
            foreach (long id in tokenIds)
            {
                if (id == PadTokenId || id == EosTokenId || id == DecoderStartTokenId)
                    continue;
                if (_idToToken.TryGetValue((int)id, out var piece))
                    pieces.Add(piece);
            }
            return DecodePieces(pieces, _specialTokens);
        }

        public Dictionary<string, DenseTensor<float>> CreateEmptyPastTensors()
        {
            var dict = new Dictionary<string, DenseTensor<float>>(StringComparer.Ordinal);
            foreach (var name in PastKeyValueNames)
                dict[name] = CreateEmptyPastTensor(name);
            return dict;
        }

        public DenseTensor<float> CreateEmptyPastTensor(string pastName)
        {
            int heads = _numHeads;
            int headDim = _headDim;
            if (Decoder.InputMetadata.TryGetValue(pastName, out var meta) && meta.Dimensions.Length == 4)
            {
                if (meta.Dimensions[1] > 0) heads = meta.Dimensions[1];
                if (meta.Dimensions[3] > 0) headDim = meta.Dimensions[3];
            }
            return new DenseTensor<float>([1, heads, 0, headDim]);
        }

        public void Dispose()
        {
            Decoder.Dispose();
            Encoder.Dispose();
        }

        private static (long PadId, long EosId, long DecStartId, int NumHeads, int HeadDim) ReadConfig(string folder)
        {
            long padId = 1;
            long eosId = 2;
            long? decStartId = null;
            int dModel = 512;
            int numHeads = 8;

            void MergeFile(string fileName)
            {
                string path = Path.Combine(folder, fileName);
                if (!File.Exists(path)) return;
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                var root = doc.RootElement;
                if (root.TryGetProperty("pad_token_id", out var p) && p.TryGetInt64(out long pv)) padId = pv;
                if (root.TryGetProperty("eos_token_id", out var e) && e.TryGetInt64(out long ev)) eosId = ev;
                if (root.TryGetProperty("decoder_start_token_id", out var ds) && ds.TryGetInt64(out long dsv)) decStartId = dsv;
                if (root.TryGetProperty("d_model", out var dm) && dm.TryGetInt32(out int dmv)) dModel = dmv;
                if (root.TryGetProperty("decoder_attention_heads", out var dah) && dah.TryGetInt32(out int dahv)) numHeads = dahv;
                else if (root.TryGetProperty("num_attention_heads", out var nah) && nah.TryGetInt32(out int nahv)) numHeads = nahv;
            }

            MergeFile("config.json");
            MergeFile("generation_config.json");

            int headDim = Math.Max(1, dModel / Math.Max(1, numHeads));
            return (padId, eosId, decStartId ?? padId, numHeads, headDim);
        }

        private static (Dictionary<string, int> TokenToId, Dictionary<int, string> IdToToken) LoadOpusVocab(string vocabPath)
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(vocabPath));
            var t2i = new Dictionary<string, int>(StringComparer.Ordinal);
            var i2t = new Dictionary<int, string>();

            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                if (prop.Value.TryGetInt32(out int id))
                {
                    t2i[prop.Name] = id;
                    i2t.TryAdd(id, prop.Name);
                }
            }
            return (t2i, i2t);
        }

        private static (Dictionary<string, int> TokenToId, Dictionary<int, string> IdToToken) LoadNllbTokenizerJson(
            string tokenizerPath,
            HashSet<string> specialTokens)
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(tokenizerPath));
            var t2i = new Dictionary<string, int>(StringComparer.Ordinal);
            var i2t = new Dictionary<int, string>();

            if (doc.RootElement.TryGetProperty("model", out var modelEl) &&
                modelEl.TryGetProperty("vocab", out var vocabEl))
            {
                if (vocabEl.ValueKind == JsonValueKind.Array)
                {
                    int idx = 0;
                    foreach (var entry in vocabEl.EnumerateArray())
                    {
                        if (entry.ValueKind == JsonValueKind.Array && entry.GetArrayLength() >= 1)
                        {
                            string? tok = entry[0].GetString();
                            if (tok is not null)
                            {
                                t2i[tok] = idx;
                                i2t.TryAdd(idx, tok);
                            }
                        }
                        idx++;
                    }
                }
                else if (vocabEl.ValueKind == JsonValueKind.Object)
                {
                    foreach (var prop in vocabEl.EnumerateObject())
                    {
                        if (prop.Value.TryGetInt32(out int id))
                        {
                            t2i[prop.Name] = id;
                            i2t.TryAdd(id, prop.Name);
                        }
                    }
                }
            }

            if (doc.RootElement.TryGetProperty("added_tokens", out var addedEl) &&
                addedEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var tokEl in addedEl.EnumerateArray())
                {
                    if (tokEl.TryGetProperty("id", out var idEl) && idEl.TryGetInt32(out int id) &&
                        tokEl.TryGetProperty("content", out var contentEl) && contentEl.GetString() is { } content)
                    {
                        t2i[content] = id;
                        i2t[id] = content;
                        if (tokEl.TryGetProperty("special", out var spEl) && spEl.ValueKind == JsonValueKind.True)
                            specialTokens.Add(content);
                    }
                }
            }

            return (t2i, i2t);
        }
    }
}
