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
    private readonly record struct ProcessedCacheEntry(SharedBitmap Bitmap, bool AutoLevels, bool AutoCrop);

    private readonly IComicSource _source;
    private readonly ImageProcessingService _imgProc;
    private readonly LogService? _log;
    private readonly ConcurrentDictionary<int, SharedBitmap> _rawBitmaps = new();
    private readonly ConcurrentDictionary<int, ProcessedCacheEntry> _processedBitmaps = new();
    private readonly ConcurrentDictionary<int, (int W, int H)> _sizeCache = new();
    private readonly ConcurrentDictionary<int, ImageMetadataInfo> _infoCache = new();
    private readonly SemaphoreSlim _loadGate = new(2, 2);
    private readonly object _precacheLock = new();

    private CancellationTokenSource? _precacheCts;
    private int _processedGeneration;
    private int _disposed;
    private int _activeLoaders;
    private int _gateDisposed;

    private bool IsDisposed => Volatile.Read(ref _disposed) != 0;

    public PageCacheManager(IComicSource source, ImageProcessingService imgProc, LogService? log = null)
    {
        _source = source;
        _imgProc = imgProc;
        _log = log;
    }

    public bool TryGetSize(int index, out (int W, int H) size)
        => _sizeCache.TryGetValue(index, out size);

    private bool TryEnterLoader()
    {
        if (IsDisposed) return false;
        Interlocked.Increment(ref _activeLoaders);
        if (IsDisposed)
        {
            ExitLoader();
            return false;
        }
        return true;
    }

    private void ExitLoader()
    {
        if (Interlocked.Decrement(ref _activeLoaders) == 0 && IsDisposed)
            TryDisposeGate();
    }

    private void TryDisposeGate()
    {
        if (Interlocked.Exchange(ref _gateDisposed, 1) == 0)
        {
            try { _loadGate.Dispose(); } catch (ObjectDisposedException) { }
        }
    }

    /// <summary>
    /// Devuelve un SharedBitmap con su contador incrementado; el llamador debe invocar Release().
    /// </summary>
    public async Task<SharedBitmap?> GetPageBitmapAsync(int index, bool autoLevels, bool autoCrop, CancellationToken ct = default)
    {
        if (IsDisposed || index < 0 || index >= _source.Pages.Count) return null;

        bool needsProcessing = autoLevels || autoCrop;
        if (needsProcessing &&
            _processedBitmaps.TryGetValue(index, out var procEntry) &&
            procEntry.AutoLevels == autoLevels &&
            procEntry.AutoCrop == autoCrop &&
            procEntry.Bitmap.TryAddRef())
            return procEntry.Bitmap;

        if (!needsProcessing && _rawBitmaps.TryGetValue(index, out var rawBmp) && rawBmp.TryAddRef())
            return rawBmp;

        if (!TryEnterLoader())
            return null;

        bool gateAcquired = false;
        try
        {
            await _loadGate.WaitAsync(ct).ConfigureAwait(false);
            gateAcquired = true;

            if (IsDisposed || ct.IsCancellationRequested) return null;

            if (!_rawBitmaps.TryGetValue(index, out rawBmp) || !rawBmp.TryAddRef())
            {
                var decoded = await _source.DecodePageAsync(index, ct).ConfigureAwait(false);
                if (decoded is null) return null;

                if (IsDisposed || ct.IsCancellationRequested)
                {
                    decoded.Dispose();
                    return null;
                }

                // Adquirir ambas referencias antes de publicar: 1 para la caché, 1 para el llamador.
                rawBmp = new SharedBitmap(decoded, initialRefCount: 2);
                if (!_rawBitmaps.TryAdd(index, rawBmp))
                {
                    rawBmp.Release();
                    rawBmp.Release();
                    if (IsDisposed || !_rawBitmaps.TryGetValue(index, out rawBmp) || !rawBmp.TryAddRef())
                        return null;
                }
                else
                {
                    _sizeCache[index] = (rawBmp.Width, rawBmp.Height);
                    if (IsDisposed)
                    {
                        if (_rawBitmaps.TryRemove(new KeyValuePair<int, SharedBitmap>(index, rawBmp)))
                            rawBmp.Release();
                        rawBmp.Release();
                        return null;
                    }
                }
            }

            if (!needsProcessing)
                return rawBmp;

            // Tenemos rawBmp con ref adquirida; si ya existe procesado con los mismos flags, usar ese
            if (_processedBitmaps.TryGetValue(index, out procEntry) &&
                procEntry.AutoLevels == autoLevels &&
                procEntry.AutoCrop == autoCrop &&
                procEntry.Bitmap.TryAddRef())
            {
                rawBmp.Release();
                return procEntry.Bitmap;
            }

            try
            {
                var rawSk = rawBmp.Bitmap;
                if (rawSk is null || IsDisposed || ct.IsCancellationRequested) return null;

                int procGen = Volatile.Read(ref _processedGeneration);
                SKBitmap current = rawSk;
                SKBitmap? step1 = null;
                try
                {
                    if (autoLevels)
                    {
                        step1 = _imgProc.ApplyAutoLevels(current);
                        current = step1;
                    }

                    if (autoCrop)
                    {
                        var step2 = _imgProc.ApplyAutoCrop(current);
                        step1?.Dispose();
                        step1 = null;
                        current = step2;
                    }
                }
                catch
                {
                    step1?.Dispose();
                    throw;
                }

                if (IsDisposed || ct.IsCancellationRequested)
                {
                    current.Dispose();
                    return null;
                }

                // If InvalidateProcessedCache() ran while we were processing, return the
                // bitmap to the caller without poisoning _processedBitmaps.
                if (procGen != Volatile.Read(ref _processedGeneration))
                    return new SharedBitmap(current, initialRefCount: 1);

                var procBmp = new SharedBitmap(current, initialRefCount: 2);
                var newEntry = new ProcessedCacheEntry(procBmp, autoLevels, autoCrop);
                if (!_processedBitmaps.TryAdd(index, newEntry))
                {
                    if (_processedBitmaps.TryGetValue(index, out var existing))
                    {
                        if (existing.AutoLevels == autoLevels && existing.AutoCrop == autoCrop)
                        {
                            procBmp.Release();
                            procBmp.Release();
                            if (!IsDisposed && existing.Bitmap.TryAddRef())
                                return existing.Bitmap;
                            return null;
                        }

                        if (_processedBitmaps.TryUpdate(index, newEntry, existing))
                        {
                            existing.Bitmap.Release();
                        }
                        else
                        {
                            procBmp.Release();
                            if (IsDisposed)
                            {
                                procBmp.Release();
                                return null;
                            }
                            return procBmp;
                        }
                    }
                    else
                    {
                        procBmp.Release();
                        if (IsDisposed)
                        {
                            procBmp.Release();
                            return null;
                        }
                        return procBmp;
                    }
                }

                if (IsDisposed)
                {
                    if (_processedBitmaps.TryRemove(new KeyValuePair<int, ProcessedCacheEntry>(index, newEntry)))
                        procBmp.Release();
                    procBmp.Release();
                    return null;
                }

                if (procGen != Volatile.Read(ref _processedGeneration))
                {
                    if (_processedBitmaps.TryRemove(new KeyValuePair<int, ProcessedCacheEntry>(index, newEntry)))
                        procBmp.Release();
                    return procBmp;
                }

                return procBmp;
            }
            finally
            {
                rawBmp.Release();
            }
        }
        catch (ObjectDisposedException)
        {
            return null;
        }
        finally
        {
            if (gateAcquired)
            {
                try { _loadGate.Release(); } catch (ObjectDisposedException) { }
            }
            ExitLoader();
        }
    }

    public async Task<ImageMetadataInfo?> GetPageInfoAsync(int index, CancellationToken ct = default)
    {
        if (IsDisposed || index < 0 || index >= _source.Pages.Count) return null;
        if (_infoCache.TryGetValue(index, out var cached)) return cached;

        var info = await _source.GetPageInfoAsync(index, ct).ConfigureAwait(false);
        if (info is not null && !IsDisposed)
        {
            _infoCache[index] = info;
            _sizeCache.TryAdd(index, (info.Width, info.Height));
        }
        return info;
    }

    public void InvalidateProcessedCache()
    {
        Interlocked.Increment(ref _processedGeneration);
        foreach (var kv in _processedBitmaps)
        {
            if (_processedBitmaps.TryRemove(kv.Key, out var entry))
                entry.Bitmap.Release();
        }
    }

    public void StartPrecache(int currentIndex, int precacheCount, bool autoLevels, bool autoCrop)
    {
        if (IsDisposed) return;

        CancellationToken ct;
        lock (_precacheLock)
        {
            if (IsDisposed) return;
            _precacheCts?.Cancel();
            _precacheCts?.Dispose();
            _precacheCts = new CancellationTokenSource();
            ct = _precacheCts.Token;
        }

        int total = _source.Pages.Count;
        if (total == 0) return;

        int ahead = Math.Clamp(precacheCount, 0, 200);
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
                    if (ct.IsCancellationRequested || IsDisposed) break;
                    var bmp = await GetPageBitmapAsync(idx, autoLevels, autoCrop, ct).ConfigureAwait(false);
                    bmp?.Release();
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                if (_log is not null)
                    _log.Warn("PageCache", $"Error en precarga de página: {ex.Message}", ex);
                else
                    System.Diagnostics.Trace.TraceWarning($"[PageCacheManager] Error en precarga de página: {ex.Message}");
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
                if (_processedBitmaps.TryRemove(key, out var entry))
                    entry.Bitmap.Release();
            }
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

        lock (_precacheLock)
        {
            _precacheCts?.Cancel();
            _precacheCts?.Dispose();
            _precacheCts = null;
        }

        foreach (var kv in _processedBitmaps)
        {
            if (_processedBitmaps.TryRemove(kv.Key, out var entry))
                entry.Bitmap.Release();
        }

        foreach (var kv in _rawBitmaps)
        {
            if (_rawBitmaps.TryRemove(kv.Key, out var bmp))
                bmp.Release();
        }

        if (Volatile.Read(ref _activeLoaders) == 0)
            TryDisposeGate();
    }
}
