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
    private readonly SemaphoreSlim _ioLock = new(1, 1);
    private bool _disposed;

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
        _stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        _archive = new ZipArchive(_stream, ZipArchiveMode.Read, leaveOpen: false);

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
            catch { }
        }

        var rawEntries = _archive.Entries
            .Where(e => !string.IsNullOrEmpty(e.Name) && ComicSourceHelpers.IsImageFile(e.FullName))
            .Select(e => (Entry: e, Rel: ComicSourceHelpers.NormalizeRelativePath(e.FullName)))
            .OrderBy(x => x.Rel, NaturalSortComparer.Instance)
            .ToList();

        var pages = new List<ComicPage>(rawEntries.Count);
        for (int i = 0; i < rawEntries.Count; i++)
        {
            var (entry, rel) = rawEntries[i];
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

    public async Task<byte[]?> GetPageBytesAsync(int index, CancellationToken ct = default)
    {
        if (_disposed || index < 0 || index >= Pages.Count) return null;
        var entryKey = Pages[index].EntryKey;

        await _ioLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_disposed) return null;
            var entry = _archive.GetEntry(entryKey);
            if (entry is null) return null;

            await using var entryStream = entry.Open();
            using var ms = new MemoryStream(entry.Length > 0 && entry.Length < int.MaxValue ? (int)entry.Length : 65536);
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
        _ioLock.Wait();
        try
        {
            _archive.Dispose();
        }
        finally
        {
            _ioLock.Release();
            _ioLock.Dispose();
        }
    }
}
