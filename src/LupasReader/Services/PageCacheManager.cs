using System.Collections.Concurrent;
using LupasReader.Models;
using LupasReader.Services.Sources;
using SkiaSharp;

namespace LupasReader.Services;

/// <summary>
/// Caché de páginas en RAM con ventana deslizante y precarga en segundo plano.
/// Utiliza SharedBitmap con conteo de referencias para evitar liberar bitmaps en uso por Skia.
/// </summary>
public sealed class PageCacheManager : IDisposable
{
    private readonly IComicSource _source;
    private readonly ImageProcessingService _imgProc;
    private readonly ConcurrentDictionary<int, SharedBitmap> _rawBitmaps = new();
    private readonly ConcurrentDictionary<int, SharedBitmap> _processedBitmaps = new();
    private readonly ConcurrentDictionary<int, (int W, int H)> _sizeCache = new();
    private readonly ConcurrentDictionary<int, ImageMetadataInfo> _infoCache = new();
    private readonly SemaphoreSlim _loadGate = new(2, 2);

    private CancellationTokenSource? _precacheCts;
    private bool _disposed;

    public PageCacheManager(IComicSource source, ImageProcessingService imgProc)
    {
        _source = source;
        _imgProc = imgProc;
    }

    public bool TryGetSize(int index, out (int W, int H) size)
        => _sizeCache.TryGetValue(index, out size);

    /// <summary>
    /// Devuelve un SharedBitmap con su contador incrementado; el llamador debe invocar Release().
    /// </summary>
    public async Task<SharedBitmap?> GetPageBitmapAsync(int index, bool autoLevels, bool autoCrop, CancellationToken ct = default)
    {
        if (_disposed || index < 0 || index >= _source.Pages.Count) return null;

        bool needsProcessing = autoLevels || autoCrop;
        if (needsProcessing && _processedBitmaps.TryGetValue(index, out var procBmp) && procBmp.TryAddRef())
            return procBmp;

        if (!needsProcessing && _rawBitmaps.TryGetValue(index, out var rawBmp) && rawBmp.TryAddRef())
            return rawBmp;

        await _loadGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_disposed || ct.IsCancellationRequested) return null;

            if (!_rawBitmaps.TryGetValue(index, out rawBmp) || !rawBmp.TryAddRef())
            {
                var decoded = await _source.DecodePageAsync(index, ct).ConfigureAwait(false);
                if (decoded is null) return null;
                rawBmp = new SharedBitmap(decoded);
                if (!_rawBitmaps.TryAdd(index, rawBmp))
                {
                    rawBmp.Release();
                    if (!_rawBitmaps.TryGetValue(index, out rawBmp) || !rawBmp.TryAddRef())
                        return null;
                }
                else
                {
                    _sizeCache[index] = (rawBmp.Width, rawBmp.Height);
                    rawBmp.TryAddRef(); // ref para el llamador (la inicial pertenece al diccionario)
                }
            }

            if (!needsProcessing)
                return rawBmp;

            // Tenemos rawBmp con ref adquirida; si ya existe procesado, usar ese
            if (_processedBitmaps.TryGetValue(index, out procBmp) && procBmp.TryAddRef())
            {
                rawBmp.Release();
                return procBmp;
            }

            try
            {
                var rawSk = rawBmp.Bitmap;
                if (rawSk is null) return null;

                SKBitmap current = rawSk;
                SKBitmap? step1 = null;
                if (autoLevels)
                {
                    step1 = _imgProc.ApplyAutoLevels(current);
                    current = step1;
                }

                if (autoCrop)
                {
                    var step2 = _imgProc.ApplyAutoCrop(current);
                    step1?.Dispose();
                    current = step2;
                }
                else if (step1 is null)
                {
                    current = rawSk.Copy();
                }

                procBmp = new SharedBitmap(current);
                if (!_processedBitmaps.TryAdd(index, procBmp))
                {
                    procBmp.Release();
                    if (_processedBitmaps.TryGetValue(index, out procBmp) && procBmp.TryAddRef())
                        return procBmp;
                    return null;
                }

                procBmp.TryAddRef(); // ref para el llamador
                return procBmp;
            }
            finally
            {
                rawBmp.Release();
            }
        }
        finally
        {
            _loadGate.Release();
        }
    }

    public async Task<ImageMetadataInfo?> GetPageInfoAsync(int index, CancellationToken ct = default)
    {
        if (_disposed || index < 0 || index >= _source.Pages.Count) return null;
        if (_infoCache.TryGetValue(index, out var cached)) return cached;

        var info = await _source.GetPageInfoAsync(index, ct).ConfigureAwait(false);
        if (info is not null)
        {
            _infoCache[index] = info;
            _sizeCache.TryAdd(index, (info.Width, info.Height));
        }
        return info;
    }

    public void InvalidateProcessedCache()
    {
        foreach (var kv in _processedBitmaps)
        {
            if (_processedBitmaps.TryRemove(kv.Key, out var bmp))
                bmp.Release();
        }
    }

    public void StartPrecache(int currentIndex, int precacheCount, bool autoLevels, bool autoCrop)
    {
        if (_disposed) return;

        _precacheCts?.Cancel();
        _precacheCts?.Dispose();
        _precacheCts = new CancellationTokenSource();
        var ct = _precacheCts.Token;

        int total = _source.Pages.Count;
        if (total == 0) return;

        int ahead = Math.Clamp(precacheCount, 5, 200);
        int behind = 5;

        int minKeep = Math.Max(0, currentIndex - behind - 5);
        int maxKeep = Math.Min(total - 1, currentIndex + ahead + 5);
        EvictOutside(minKeep, maxKeep);

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(250, ct).ConfigureAwait(false);
                var indices = new List<int>(ahead + behind);
                for (int i = 1; i <= ahead && currentIndex + i < total; i++) indices.Add(currentIndex + i);
                for (int i = 1; i <= behind && currentIndex - i >= 0; i++) indices.Add(currentIndex - i);

                foreach (int idx in indices)
                {
                    if (ct.IsCancellationRequested || _disposed) break;
                    var bmp = await GetPageBitmapAsync(idx, autoLevels, autoCrop, ct).ConfigureAwait(false);
                    bmp?.Release();
                }
            }
            catch (OperationCanceledException)
            {
            }
        }, ct);
    }

    private void EvictOutside(int minKeep, int maxKeep)
    {
        foreach (var key in _rawBitmaps.Keys)
        {
            if (key < minKeep || key > maxKeep)
            {
                if (_rawBitmaps.TryRemove(key, out var bmp))
                    bmp.Release();
            }
        }
        foreach (var key in _processedBitmaps.Keys)
        {
            if (key < minKeep || key > maxKeep)
            {
                if (_processedBitmaps.TryRemove(key, out var bmp))
                    bmp.Release();
            }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _precacheCts?.Cancel();
        _precacheCts?.Dispose();

        foreach (var kv in _processedBitmaps)
        {
            if (_processedBitmaps.TryRemove(kv.Key, out var bmp))
                bmp.Release();
        }

        foreach (var kv in _rawBitmaps)
        {
            if (_rawBitmaps.TryRemove(kv.Key, out var bmp))
                bmp.Release();
        }

        _loadGate.Dispose();
    }
}
