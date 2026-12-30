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
    private readonly object _solidCacheLock = new();
    // SRC-03: en modo sólido se mapea rel → cola de índices de página. Las rutas que
    // difieren solo en casing comparten clave (OrdinalIgnoreCase); el reader de fondo
    // dequeuea en orden de ocurrencia para no perder ninguna página.
    private readonly Dictionary<string, Queue<int>>? _relToQueues;
    private readonly Dictionary<string, IArchiveEntry>? _entriesByKey;
    private readonly ConcurrentDictionary<int, byte[]> _solidCache = new();
    private readonly ConcurrentQueue<(int Index, int Length)> _solidCacheOrder = new();
    private readonly ConcurrentDictionary<int, byte> _evictedSolidPages = new();
    private readonly ConcurrentDictionary<int, TaskCompletionSource<byte[]?>> _solidWaiters = new();
    private readonly CancellationTokenSource _bgCts = new();
    private readonly Task? _bgTask;
    private long _solidCacheBytes; // protegido por _solidCacheLock (SRC-02)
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
                    string.Equals(ComicSourceHelpers.GetFileName(ComicSourceHelpers.NormalizeRelativePath(e.Key)), "ComicInfo.xml", StringComparison.OrdinalIgnoreCase));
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
            if (IsSolidStream)
                _relToQueues = new Dictionary<string, Queue<int>>(rawEntries.Count, StringComparer.Ordinal);
            else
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

                // SRC-03: encolar TODA ocurrencia de la clave; un diccionario simple
                // sobrescribiría y la página perdedora quedaría null permanentemente.
                if (IsSolidStream)
                {
                    if (!_relToQueues!.TryGetValue(rel, out var queue))
                        _relToQueues[rel] = queue = new Queue<int>();
                    queue.Enqueue(i);
                }
                else
                    _entriesByKey!.TryAdd(entry.Key!, entry);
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
        // SEC-07: la capacidad inicial es solo una optimización; el Size declarado es
        // spoofeable, así que se preasigna de forma moderada (4 KB–4 MB). El techo real
        // (maxBytes) se aplica durante la copia, entrada a entrada.
        int initCap = reader.Entry.Size > 0
            ? (int)Math.Clamp(reader.Entry.Size, 4096, 4 * 1024 * 1024)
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
                    string.Equals(ComicSourceHelpers.GetFileName(rel), "ComicInfo.xml", StringComparison.OrdinalIgnoreCase))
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

                // SRC-03: dequeuea el índice correspondiente a esta ocurrencia (rutas
                // que difieren solo en casing comparten la clave del diccionario).
                if (_relToQueues is null ||
                    !_relToQueues.TryGetValue(rel, out var queue) ||
                    queue.Count == 0)
                    continue;
                int pageIndex = queue.Dequeue();

                var bytes = ReadEntryBytes(reader, ct);

                StoreSolidPage(pageIndex, bytes);
                // SRC-01: completar el waiter compartido; TrySetResult es idempotente,
                // por lo que un llamador concurrente que ya lo completó+removió es inocuo.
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

    // SRC-01: completar SIEMPRE el TCS compartido antes de removerlo. TrySetResult es
    // idempotente, así que la carrera con el reader de fondo (que también completa el
    // waiter al almacenar la página) es inocua en cualquier orden.
    private void CompleteAndRemoveSolidWaiter(int index, TaskCompletionSource<byte[]?> waiter, byte[]? value)
    {
        waiter.TrySetResult(value);
        // GetOrAdd garantiza que la instancia registrada es la misma que `waiter`
        // (nadie la reemplaza), así que la remoción por clave es segura.
        _solidWaiters.TryRemove(index, out _);
    }

    private void StoreSolidPage(int pageIndex, byte[] bytes)
    {
        // SRC-02: lock dedicado que (a) sincroniza la caché con TryFinalizeDispose para
        // que el reader de fondo no reinserte buffers tras el Dispose, y (b) resta el
        // tamaño de la entrada previa al sobrescribir — si no, _solidCacheBytes queda
        // inflado permanentemente y provoca expulsiones/re-lecturas constantes.
        lock (_solidCacheLock)
        {
            if (_disposed) return;

            if (_solidCache.TryGetValue(pageIndex, out var previous))
                _solidCacheBytes -= previous.Length;

            _solidCache[pageIndex] = bytes;
            _evictedSolidPages.TryRemove(pageIndex, out _);
            _solidCacheOrder.Enqueue((pageIndex, bytes.Length));
            _solidCacheBytes += bytes.Length;

            while (_solidCacheBytes > MaxSolidCacheBytes &&
                   _solidCacheOrder.TryDequeue(out var old))
            {
                if (old.Index == pageIndex)
                    continue;

                // La tupla obsoleta en la cola es inocua: se resta el tamaño REAL de lo
                // eliminado (removed.Length) y un TryRemove fallido no resta nada.
                if (_solidCache.TryRemove(old.Index, out var removed))
                {
                    _solidCacheBytes -= removed.Length;
                    _evictedSolidPages[old.Index] = 1;
                }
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
                    if (!string.Equals(rel, targetRel, StringComparison.Ordinal))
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

            // SRC-01: cada remoción del TCS compartido debe completarlo; si no, los
            // llamadores concurrentes que ya esperan en waiter.Task quedan bloqueados
            // para siempre (reteniendo un permiso de _loadGate en PageCacheManager).
            if (_solidCache.TryGetValue(index, out cached))
            {
                CompleteAndRemoveSolidWaiter(index, waiter, cached);
                return cached;
            }

            if (_evictedSolidPages.ContainsKey(index))
            {
                // Completar con null: otros waiters caen en la rama evicted y extraen por su cuenta.
                CompleteAndRemoveSolidWaiter(index, waiter, null);
                return await ExtractEvictedSolidPageAsync(index, ct).ConfigureAwait(false);
            }

            if (_bgFinished || _disposed)
            {
                var cachedOrMissing = _solidCache.GetValueOrDefault(index);
                CompleteAndRemoveSolidWaiter(index, waiter, cachedOrMissing);
                return cachedOrMissing;
            }

            // COM-26: si ct se cancela, el waiter queda registrado — el bloque finally
            // del reader de fondo (y Dispose) garantizan completar todos los waiters
            // restantes, así que la acumulación está acotada por Pages.Count.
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
        ct.ThrowIfCancellationRequested();

        if (!IsSolidStream || _comicInfoBytes is not null || _metadataReady.Task.IsCompleted)
            return;

        try
        {
            await _metadataReady.Task.WaitAsync(TimeSpan.FromSeconds(30), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is TimeoutException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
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
            // SRC-02: sincronizado con StoreSolidPage para que el reader de fondo no
            // reinserte buffers hasta 256 MB después de limpiar la caché.
            lock (_solidCacheLock)
            {
                _solidCache.Clear();
                while (_solidCacheOrder.TryDequeue(out _)) { }
                _evictedSolidPages.Clear();
                _solidCacheBytes = 0;
            }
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
