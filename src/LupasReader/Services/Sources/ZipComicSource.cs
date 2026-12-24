using System.Diagnostics;
using System.IO.Compression;
using LupasReader.Models;
using SkiaSharp;

namespace LupasReader.Services.Sources;

/// <summary>
/// Lectura bajo demanda O(1) sobre CBZ/ZIP sin extraer nada a disco.
/// </summary>
public sealed class ZipComicSource : IComicSource
{
    private readonly FileStream _stream;
    private readonly ZipArchive _archive;
    private readonly ZipArchiveEntry[] _pageEntries;
    private readonly SemaphoreSlim _ioLock = new(1, 1);
    private volatile bool _disposed;
    private int _resourcesDisposed;

    private readonly byte[]? _comicInfoBytes;
    private readonly string? _comicInfoRelPath;
    public string FilePath { get; }
    public IReadOnlyList<ComicPage> Pages { get; }
    public IReadOnlyList<ChapterInfo> Chapters { get; }
    public ComicMetadata? Metadata { get; }
    public bool IsSolidStream => false;
    public string? ComicInfoRelativePath => _comicInfoRelPath;
    public byte[]? GetComicInfoXmlBytes() => _comicInfoBytes;

    public ZipComicSource(string filePath)
    {
        FilePath = filePath;
        _stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        ZipArchive? archive = null;
        try
        {
            archive = new ZipArchive(_stream, ZipArchiveMode.Read, leaveOpen: false);
            _archive = archive;

            var xmlEntry = _archive.Entries.FirstOrDefault(e =>
                !string.IsNullOrEmpty(e.Name) &&
                string.Equals(e.Name, "ComicInfo.xml", StringComparison.OrdinalIgnoreCase));
            if (xmlEntry is not null)
            {
                try
                {
                    using var xs = xmlEntry.Open();
                    using var ms = new MemoryStream();
                    xs.CopyTo(ms);
                    _comicInfoBytes = ms.ToArray();
                    _comicInfoRelPath = ComicSourceHelpers.NormalizeRelativePath(xmlEntry.FullName);
                    Metadata = ComicInfoParser.Parse(_comicInfoBytes);
                }
                catch (Exception ex)
                {
                    Trace.TraceWarning($"[ZipComicSource] Error leyendo ComicInfo.xml en '{filePath}': {ex.Message}");
                }
            }

            var rawEntries = _archive.Entries
                .Where(e => !string.IsNullOrEmpty(e.Name) && ComicSourceHelpers.IsImageFile(e.FullName))
                .Select(e => (Entry: e, Rel: ComicSourceHelpers.NormalizeRelativePath(e.FullName)))
                .Where(x => !ComicSourceHelpers.IsMacOsMetadataPath(x.Rel))
                .OrderBy(x => x.Rel, NaturalSortComparer.Instance)
                .ToList();

            var pages = new List<ComicPage>(rawEntries.Count);
            _pageEntries = new ZipArchiveEntry[rawEntries.Count];
            for (int i = 0; i < rawEntries.Count; i++)
            {
                var (entry, rel) = rawEntries[i];
                _pageEntries[i] = entry;
                pages.Add(new ComicPage(
                    i,
                    ComicSourceHelpers.GetFileName(rel),
                    rel,
                    ComicSourceHelpers.GetFolder(rel),
                    entry.FullName));
            }

            Pages = pages;
            Chapters = ComicSourceHelpers.BuildChapters(pages);
        }
        catch
        {
            try { archive?.Dispose(); } catch { }
            try { _stream.Dispose(); } catch { }
            try { _ioLock.Dispose(); } catch { }
            throw;
        }
    }

    public async Task<byte[]?> GetPageBytesAsync(int index, CancellationToken ct = default)
    {
        if (_disposed || index < 0 || index >= Pages.Count) return null;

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
            var entry = _pageEntries[index];

            await using var entryStream = entry.Open();
            using var ms = new MemoryStream(entry.Length > 0 && entry.Length < int.MaxValue ? (int)entry.Length : 65536);
            await entryStream.CopyToAsync(ms, ct).ConfigureAwait(false);
            return ms.ToArray();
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

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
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
            _archive.Dispose();
        }
        catch (Exception ex)
        {
            Trace.TraceWarning($"[ZipComicSource] Error al cerrar '{FilePath}': {ex.Message}");
        }
        finally
        {
            try { _ioLock.Release(); } catch (ObjectDisposedException) { }
            try { _ioLock.Dispose(); } catch (ObjectDisposedException) { }
        }
    }
}
