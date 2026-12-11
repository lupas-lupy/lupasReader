using System.Collections.Concurrent;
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
    private readonly IArchive _archive;
    private readonly SemaphoreSlim _ioLock = new(1, 1);
    private readonly Dictionary<string, int> _relToIndex;
    private readonly ConcurrentDictionary<int, byte[]> _solidCache = new();
    private readonly ConcurrentDictionary<int, TaskCompletionSource<byte[]?>> _solidWaiters = new();
    private readonly CancellationTokenSource _bgCts = new();
    private readonly Task? _bgTask;
    private bool _disposed;

    private readonly byte[]? _comicInfoBytes;
    private readonly string? _comicInfoRelPath;
    public string FilePath { get; }
    public IReadOnlyList<ComicPage> Pages { get; }
    public IReadOnlyList<ChapterInfo> Chapters { get; }
    public ComicMetadata? Metadata { get; }
    public bool IsSolidStream { get; }
    public string? ComicInfoRelativePath => _comicInfoRelPath;
    public byte[]? GetComicInfoXmlBytes() => _comicInfoBytes;

    protected SharpCompressComicSource(string filePath, IArchive archive)
    {
        FilePath = filePath;
        _archive = archive;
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
                    using var ms = new MemoryStream();
                    xs.CopyTo(ms);
                    _comicInfoBytes = ms.ToArray();
                    _comicInfoRelPath = ComicSourceHelpers.NormalizeRelativePath(xmlEntry.Key!);
                    Metadata = ComicInfoParser.Parse(_comicInfoBytes);
                }
                catch { }
            }
        }

        var rawEntries = archive.Entries
            .Where(e => !e.IsDirectory && !string.IsNullOrEmpty(e.Key) && ComicSourceHelpers.IsImageFile(e.Key))
            .Select(e => (Entry: e, Rel: ComicSourceHelpers.NormalizeRelativePath(e.Key!)))
            .OrderBy(x => x.Rel, NaturalSortComparer.Instance)
            .ToList();

        var pages = new List<ComicPage>(rawEntries.Count);
        _relToIndex = new Dictionary<string, int>(rawEntries.Count, StringComparer.OrdinalIgnoreCase);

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
        }

        Pages = pages;
        Chapters = ComicSourceHelpers.BuildChapters(pages);

        if (IsSolidStream && pages.Count > 0)
        {
            _bgTask = Task.Run(() => RunSolidBackgroundReader(_bgCts.Token));
        }
    }

    protected abstract IReader OpenSequentialReader(Stream stream);

    private void RunSolidBackgroundReader(CancellationToken ct)
    {
        try
        {
            using var fs = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var reader = OpenSequentialReader(fs);

            while (!ct.IsCancellationRequested && reader.MoveToNextEntry())
            {
                if (reader.Entry.IsDirectory || string.IsNullOrEmpty(reader.Entry.Key))
                    continue;

                var rel = ComicSourceHelpers.NormalizeRelativePath(reader.Entry.Key);
                if (!_relToIndex.TryGetValue(rel, out int pageIndex))
                    continue;

                using var entryStream = reader.OpenEntryStream();
                using var ms = new MemoryStream(reader.Entry.Size > 0 && reader.Entry.Size < int.MaxValue ? (int)reader.Entry.Size : 65536);
                entryStream.CopyTo(ms);
                var bytes = ms.ToArray();

                _solidCache[pageIndex] = bytes;
                if (_solidWaiters.TryRemove(pageIndex, out var tcs))
                    tcs.TrySetResult(bytes);
            }
        }
        catch (OperationCanceledException)
        {
            // Normal al cerrar pestaña o salir
        }
        catch
        {
            // Liberar waiters pendientes si el archivo está corrupto o termina antes
        }
        finally
        {
            foreach (var kv in _solidWaiters)
            {
                if (_solidWaiters.TryRemove(kv.Key, out var tcs))
                    tcs.TrySetResult(_solidCache.GetValueOrDefault(kv.Key));
            }
        }
    }

    public async Task<byte[]?> GetPageBytesAsync(int index, CancellationToken ct = default)
    {
        if (_disposed || index < 0 || index >= Pages.Count) return null;

        if (IsSolidStream)
        {
            if (_solidCache.TryGetValue(index, out var cached))
                return cached;

            var waiter = _solidWaiters.GetOrAdd(index, _ => new TaskCompletionSource<byte[]?>(TaskCreationOptions.RunContinuationsAsynchronously));
            if (_solidCache.TryGetValue(index, out cached))
                return cached;

            if (_bgTask is { IsCompleted: true })
                return _solidCache.GetValueOrDefault(index);

            using var reg = ct.Register(() => waiter.TrySetCanceled(ct));
            return await waiter.Task.ConfigureAwait(false);
        }

        var entryKey = Pages[index].EntryKey;
        await _ioLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_disposed) return null;
            var entry = _archive.Entries.FirstOrDefault(e => !e.IsDirectory && string.Equals(e.Key, entryKey, StringComparison.Ordinal));
            if (entry is null) return null;

            await using var entryStream = entry.OpenEntryStream();
            using var ms = new MemoryStream(entry.Size > 0 && entry.Size < int.MaxValue ? (int)entry.Size : 65536);
            await entryStream.CopyToAsync(ms, ct).ConfigureAwait(false);
            return ms.ToArray();
        }
        finally
        {
            _ioLock.Release();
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

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _bgCts.Cancel();
        foreach (var kv in _solidWaiters)
        {
            if (_solidWaiters.TryRemove(kv.Key, out var tcs))
                tcs.TrySetCanceled();
        }

        _ioLock.Wait();
        try
        {
            _archive.Dispose();
        }
        finally
        {
            _ioLock.Release();
            _ioLock.Dispose();
            _bgCts.Dispose();
        }
    }
}
