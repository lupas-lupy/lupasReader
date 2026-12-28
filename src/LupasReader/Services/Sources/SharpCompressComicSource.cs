using System.Collections.Concurrent;
using System.Diagnostics;
using LupasReader.Models;
using SharpCompress.Archives;
using SharpCompress.Readers;
using SkiaSharp;

namespace LupasReader.Services.Sources;

/// <summary>
/// Soporte unificado para archivos RAR/CBR y 7z/CB7 sin carpeta temporal:
/// - No sólidos: lectura bajo demanda por entrada en memoria.
/// - Sólidos: streaming progresivo en background que entrega la página 0 en cuanto aparece.
/// </summary>
public abstract class SharpCompressComicSource : IComicSource
{
    private const long MaxSolidCacheBytes = 256L * 1024 * 1024;

    private IArchive? _archive;
    private readonly SemaphoreSlim _ioLock = new(1, 1);
    private readonly Dictionary<string, int> _relToIndex;
    private readonly Dictionary<string, IArchiveEntry>? _entriesByKey;
    private readonly ConcurrentDictionary<int, byte[]> _solidCache = new();
    private readonly ConcurrentQueue<(int Index, int Length)> _solidCacheOrder = new();
    private readonly ConcurrentDictionary<int, byte> _evictedSolidPages = new();
    private readonly ConcurrentDictionary<int, TaskCompletionSource<byte[]?>> _solidWaiters = new();
    private readonly CancellationTokenSource _bgCts = new();
    private readonly Task? _bgTask;
    private long _solidCacheBytes;
    private volatile bool _bgFinished;
    private volatile bool _disposed;
    private int _resourcesDisposed;

    private volatile byte[]? _comicInfoBytes;
    private volatile string? _comicInfoRelPath;
    private volatile ComicMetadata? _metadata;
    // EXP-02: señal de "metadata disponible" (sólidos la leen en background).
    private readonly TaskCompletionSource<bool> _metadataReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public string FilePath { get; }
    public IReadOnlyList<ComicPage> Pages { get; }
    public IReadOnlyList<ChapterInfo> Chapters { get; }
    public ComicMetadata? Metadata => _metadata;
    public bool IsSolidStream { get; }
    internal Exception? LastSolidReadError { get; private set; }
    public string? ComicInfoRelativePath => _comicInfoRelPath;
    public byte[]? GetComicInfoXmlBytes() => _comicInfoBytes;

    protected SharpCompressComicSource(string filePath, IArchive archive)
    {
        FilePath = filePath;
        _archive = archive;
        try
        {
            IsSolidStream = archive.IsSolid;

            if (!IsSolidStream)
            {
                var xmlEntry = archive.Entries.FirstOrDefault(e =>
                    !e.IsDirectory &&
                    !string.IsNullOrEmpty(e.Key) &&
                    string.Equals(Path.GetFileName(e.Key), "ComicInfo.xml", StringComparison.OrdinalIgnoreCase));
                if (xmlEntry is not null)
                {
                    try
                    {
                        using var xs = xmlEntry.OpenEntryStream();
                        _comicInfoBytes = ComicSourceHelpers.ReadBounded(xs, ComicInfoParser.MaxXmlBytes);
                        _comicInfoRelPath = ComicSourceHelpers.NormalizeRelativePath(xmlEntry.Key!);
                        _metadata = ComicInfoParser.Parse(_comicInfoBytes);
                    }
                    catch (Exception ex)
                    {
                        Trace.TraceWarning($"[SharpCompressComicSource] Error leyendo ComicInfo.xml en '{filePath}': {ex.Message}");
                    }
                }
            }

            var rawEntries = archive.Entries
                .Where(e => !e.IsDirectory && !string.IsNullOrEmpty(e.Key) && ComicSourceHelpers.IsImageFile(e.Key))
                .Select(e => (Entry: e, Rel: ComicSourceHelpers.NormalizeRelativePath(e.Key!)))
                .Where(x => !ComicSourceHelpers.IsMacOsMetadataPath(x.Rel))
                .OrderBy(x => x.Rel, NaturalSortComparer.Instance)
                .ToList();

            var pages = new List<ComicPage>(rawEntries.Count);
            _relToIndex = new Dictionary<string, int>(rawEntries.Count, StringComparer.OrdinalIgnoreCase);
            if (!IsSolidStream)
                _entriesByKey = new Dictionary<string, IArchiveEntry>(rawEntries.Count, StringComparer.Ordinal);

            for (int i = 0; i < rawEntries.Count; i++)
            {
                var (entry, rel) = rawEntries[i];
                pages.Add(new ComicPage(
                    i,
                    ComicSourceHelpers.GetFileName(rel),
                    rel,
                    ComicSourceHelpers.GetFolder(rel),
                    entry.Key!));
                _relToIndex[rel] = i;
                _entriesByKey?.TryAdd(entry.Key!, entry);
            }

            Pages = pages;
            Chapters = ComicSourceHelpers.BuildChapters(pages);

            // Solid archives reopen their own sequential reader stream/archive on demand,
            // so release the initial archive handle immediately after indexing.
            if (IsSolidStream)
            {
                try { _archive.Dispose(); } catch { }
                _archive = null;

                if (pages.Count > 0)
                    _bgTask = Task.Run(() => RunSolidBackgroundReader(_bgCts.Token));
                else
                    _metadataReady.TrySetResult(true); // sin páginas → sin fondo que reseed metadata
            }
            else
            {
                _metadataReady.TrySetResult(true); // no sólido: metadata ya leída en el constructor
            }
        }
        catch
        {
            try { _archive?.Dispose(); } catch { }
            _archive = null;
            try { _ioLock.Dispose(); } catch { }
            try { _bgCts.Dispose(); } catch { }
            throw;
        }
    }

    protected sealed class SequentialReaderScope : IDisposable
    {
        private readonly IDisposable? _owner;

        public SequentialReaderScope(IReader reader, IDisposable? owner = null)
        {
            Reader = reader;
            _owner = owner;
        }

        public IReader Reader { get; }

        public void Dispose()
        {
            Reader.Dispose();
            _owner?.Dispose();
        }
    }

    protected virtual IReader OpenSequentialReader(Stream stream)
        => throw new NotSupportedException($"{GetType().Name} must override OpenSequentialReader or OpenSequentialReaderScope.");

    protected virtual SequentialReaderScope OpenSequentialReaderScope()
    {
        var fs = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        try
        {
            var reader = OpenSequentialReader(fs);
            return new SequentialReaderScope(reader, fs);
        }
        catch
        {
            fs.Dispose();
            throw;
        }
    }

    private static byte[] ReadEntryBytes(IReader reader, CancellationToken ct, int maxBytes = ComicSourceHelpers.MaxPageBytes)
    {
        int initCap = reader.Entry.Size > 0 && reader.Entry.Size < maxBytes && reader.Entry.Size < int.MaxValue
            ? (int)reader.Entry.Size
            : 65536;
        using var es = reader.OpenEntryStream();
        using var ms = new MemoryStream(initCap);
        var buffer = new byte[81920];
        long total = 0;
        int read;
        while ((read = es.Read(buffer, 0, buffer.Length)) > 0)
        {
            ct.ThrowIfCancellationRequested();
            total += read;
            if (total > maxBytes)
                throw new InvalidDataException($"Entry exceeds maximum allowed size ({maxBytes} bytes).");
            ms.Write(buffer, 0, read);
        }
        return ms.ToArray();
    }

    private void RunSolidBackgroundReader(CancellationToken ct)
    {
        try
        {
            using var scope = OpenSequentialReaderScope();
            var reader = scope.Reader;

            while (!ct.IsCancellationRequested && reader.MoveToNextEntry())
            {
                if (reader.Entry.IsDirectory || string.IsNullOrEmpty(reader.Entry.Key))
                    continue;

                var rel = ComicSourceHelpers.NormalizeRelativePath(reader.Entry.Key);
                if (_comicInfoBytes is null &&
                    string.Equals(Path.GetFileName(rel), "ComicInfo.xml", StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        var xmlBytes = ReadEntryBytes(reader, ct, ComicInfoParser.MaxXmlBytes);
                        _comicInfoRelPath = rel;
                        _comicInfoBytes = xmlBytes;
                        _metadata = ComicInfoParser.Parse(xmlBytes);
                        _metadataReady.TrySetResult(true); // EXP-02: metadata ya disponible
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex)
                    {
                        Trace.TraceWarning($"[SharpCompressComicSource] Error leyendo ComicInfo.xml sólido en '{FilePath}': {ex.Message}");
                    }
                    continue;
                }

                if (!_relToIndex.TryGetValue(rel, out int pageIndex))
                    continue;

                var bytes = ReadEntryBytes(reader, ct);

                StoreSolidPage(pageIndex, bytes);
                if (_solidWaiters.TryRemove(pageIndex, out var tcs))
                    tcs.TrySetResult(bytes);
            }
        }
        catch (OperationCanceledException)
        {
            // Normal al cerrar pestaña o salir
        }
        catch (Exception ex)
        {
            LastSolidReadError = ex;
            Trace.TraceWarning($"[SharpCompressComicSource] Error leyendo archivo sólido '{FilePath}': {ex}");
        }
        finally
        {
            _bgFinished = true;
            _metadataReady.TrySetResult(true); // EXP-02: el fondo terminó (haya o no encontrado XML)
            foreach (var kv in _solidWaiters)
            {
                if (_solidWaiters.TryRemove(kv.Key, out var tcs))
                    tcs.TrySetResult(_solidCache.GetValueOrDefault(kv.Key));
            }
        }
    }

    private void StoreSolidPage(int pageIndex, byte[] bytes)
    {
        if (_disposed) return;

        _solidCache[pageIndex] = bytes;
        _evictedSolidPages.TryRemove(pageIndex, out _);
        _solidCacheOrder.Enqueue((pageIndex, bytes.Length));
        Interlocked.Add(ref _solidCacheBytes, bytes.Length);

        while (Interlocked.Read(ref _solidCacheBytes) > MaxSolidCacheBytes &&
               _solidCacheOrder.TryDequeue(out var old))
        {
            if (old.Index == pageIndex)
                continue;

            if (_solidCache.TryRemove(old.Index, out var removed))
            {
                Interlocked.Add(ref _solidCacheBytes, -removed.Length);
                _evictedSolidPages[old.Index] = 1;
            }
        }
    }

    private async Task<byte[]?> ExtractEvictedSolidPageAsync(int index, CancellationToken ct)
    {
        if (_disposed || index < 0 || index >= Pages.Count) return null;
        string targetRel = Pages[index].RelativePath;

        try
        {
            await _ioLock.WaitAsync(ct).ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
            return null;
        }

        bool released = false;
        try
        {
            if (_disposed || ct.IsCancellationRequested) return null;
            return await Task.Run(() =>
            {
                if (_disposed || ct.IsCancellationRequested) return null;
                using var scope = OpenSequentialReaderScope();
                var reader = scope.Reader;
                while (!ct.IsCancellationRequested && !_disposed && reader.MoveToNextEntry())
                {
                    if (reader.Entry.IsDirectory || string.IsNullOrEmpty(reader.Entry.Key))
                        continue;

                    var rel = ComicSourceHelpers.NormalizeRelativePath(reader.Entry.Key);
                    if (!string.Equals(rel, targetRel, StringComparison.OrdinalIgnoreCase))
                        continue;

                    var bytes = ReadEntryBytes(reader, ct);
                    StoreSolidPage(index, bytes);
                    return bytes;
                }
                return null;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            try
            {
                _ioLock.Release();
                released = true;
            }
            catch (ObjectDisposedException) { }

            if (released && _disposed)
                TryFinalizeDispose();
        }
    }

    public async Task<byte[]?> GetPageBytesAsync(int index, CancellationToken ct = default)
    {
        if (_disposed || index < 0 || index >= Pages.Count) return null;

        if (IsSolidStream)
        {
            if (_solidCache.TryGetValue(index, out var cached))
                return cached;

            if (_evictedSolidPages.ContainsKey(index))
                return await ExtractEvictedSolidPageAsync(index, ct).ConfigureAwait(false);

            if (_bgFinished)
                return _solidCache.GetValueOrDefault(index);

            var waiter = _solidWaiters.GetOrAdd(index, _ => new TaskCompletionSource<byte[]?>(TaskCreationOptions.RunContinuationsAsynchronously));

            if (_solidCache.TryGetValue(index, out cached))
            {
                _solidWaiters.TryRemove(index, out _);
                return cached;
            }

            if (_evictedSolidPages.ContainsKey(index))
            {
                _solidWaiters.TryRemove(index, out _);
                return await ExtractEvictedSolidPageAsync(index, ct).ConfigureAwait(false);
            }

            if (_bgFinished || _disposed)
            {
                _solidWaiters.TryRemove(index, out _);
                return _solidCache.GetValueOrDefault(index);
            }

            var result = await waiter.Task.WaitAsync(ct).ConfigureAwait(false);
            if (result is null && _evictedSolidPages.ContainsKey(index) && !_disposed)
                return await ExtractEvictedSolidPageAsync(index, ct).ConfigureAwait(false);
            return result;
        }

        var entryKey = Pages[index].EntryKey;
        try
        {
            await _ioLock.WaitAsync(ct).ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
            return null;
        }

        bool released = false;
        try
        {
            if (_disposed) return null;
            if (_entriesByKey is null || !_entriesByKey.TryGetValue(entryKey, out var entry))
                return null;

            await using var entryStream = entry.OpenEntryStream();
            return await ComicSourceHelpers.ReadBoundedAsync(entryStream, ComicSourceHelpers.MaxPageBytes, ct).ConfigureAwait(false);
        }
        finally
        {
            try
            {
                _ioLock.Release();
                released = true;
            }
            catch (ObjectDisposedException) { }

            if (released && _disposed)
                TryFinalizeDispose();
        }
    }

    public async Task<SKBitmap?> DecodePageAsync(int index, CancellationToken ct = default)
    {
        var bytes = await GetPageBytesAsync(index, ct).ConfigureAwait(false);
        if (bytes is null || ct.IsCancellationRequested) return null;
        return ComicSourceHelpers.DecodeBitmap(bytes);
    }

    public async Task<ImageMetadataInfo?> GetPageInfoAsync(int index, CancellationToken ct = default)
    {
        var bytes = await GetPageBytesAsync(index, ct).ConfigureAwait(false);
        return bytes is null ? null : ComicSourceHelpers.IdentifyImage(bytes);
    }

    // EXP-02: los exports esperan a que el fondo reseed ComicInfo.xml (tope 30 s;
    // al expirar continua sin metadata, igual que el comportamiento anterior).
    public async Task WaitForMetadataAsync(CancellationToken ct = default)
    {
        if (!IsSolidStream || _comicInfoBytes is not null || _metadataReady.Task.IsCompleted)
            return;

        try
        {
            await _metadataReady.Task.WaitAsync(TimeSpan.FromSeconds(30), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is OperationCanceledException or TimeoutException)
        {
            Trace.TraceWarning($"[SharpCompressComicSource] Espera de ComicInfo.xml cancelada/agotada en '{FilePath}'.");
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _bgCts.Cancel(); } catch (ObjectDisposedException) { }
        _metadataReady.TrySetResult(true); // EXP-02: desbloquea waits antes de cerrar

        foreach (var kv in _solidWaiters)
        {
            if (_solidWaiters.TryRemove(kv.Key, out var tcs))
                tcs.TrySetResult(null);
        }

        if (_bgTask is not null && !_bgTask.IsCompleted)
        {
            _ = _bgTask.ContinueWith(_ =>
            {
                try { _bgCts.Dispose(); } catch (ObjectDisposedException) { }
            }, TaskScheduler.Default);
        }
        else
        {
            try { _bgCts.Dispose(); } catch (ObjectDisposedException) { }
        }

        TryFinalizeDispose();
    }

    private void TryFinalizeDispose()
    {
        if (!_disposed || Volatile.Read(ref _resourcesDisposed) != 0) return;

        bool lockTaken;
        try
        {
            lockTaken = _ioLock.Wait(0);
        }
        catch (ObjectDisposedException)
        {
            return;
        }

        if (!lockTaken) return;

        if (Interlocked.Exchange(ref _resourcesDisposed, 1) != 0)
        {
            try { _ioLock.Release(); } catch (ObjectDisposedException) { }
            return;
        }

        try
        {
            _solidCache.Clear();
            while (_solidCacheOrder.TryDequeue(out _)) { }
            _evictedSolidPages.Clear();
            Interlocked.Exchange(ref _solidCacheBytes, 0);
            _archive?.Dispose();
            _archive = null;
        }
        catch (Exception ex)
        {
            Trace.TraceWarning($"[SharpCompressComicSource] Error al cerrar '{FilePath}': {ex.Message}");
        }
        finally
        {
            try { _ioLock.Release(); } catch (ObjectDisposedException) { }
            try { _ioLock.Dispose(); } catch (ObjectDisposedException) { }
        }
    }
}
