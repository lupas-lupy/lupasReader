using LupasReader.Models;
using LupasReader.Services.Epub;
using SkiaSharp;

namespace LupasReader.Services.Sources;

/// <summary>
/// Adapta un EPUB compuesto por imágenes (manga/cómic) como fuente de páginas para el visor de cómics.
/// </summary>
public sealed class EpubComicSource : IComicSource
{
    private readonly EpubBook _book;
    private readonly IReadOnlyList<string> _entries;
    private volatile bool _disposed;

    public string FilePath => _book.FilePath;
    public IReadOnlyList<ComicPage> Pages { get; }
    public IReadOnlyList<ChapterInfo> Chapters { get; }
    public ComicMetadata? Metadata => _book.Metadata;
    public bool IsSolidStream => false;

    public EpubComicSource(EpubBook book)
    {
        _book = book;
        _entries = book.ComicImageEntries;

        var pages = new List<ComicPage>(_entries.Count);
        for (int i = 0; i < _entries.Count; i++)
        {
            var rel = ComicSourceHelpers.NormalizeRelativePath(_entries[i]);
            pages.Add(new ComicPage(
                i,
                ComicSourceHelpers.GetFileName(rel),
                rel,
                ComicSourceHelpers.GetFolder(rel),
                _entries[i]));
        }

        Pages = pages;
        Chapters = ComicSourceHelpers.BuildChapters(Pages);
    }

    public Task<byte[]?> GetPageBytesAsync(int index, CancellationToken ct = default)
    {
        if (_disposed || index < 0 || index >= _entries.Count)
            return Task.FromResult<byte[]?>(null);

        string entryKey = _entries[index];
        return Task.Run(() =>
        {
            if (_disposed || ct.IsCancellationRequested)
                return null;
            return _book.ReadResourceBytes(entryKey);
        }, ct);
    }

    public async Task<SKBitmap?> DecodePageAsync(int index, CancellationToken ct = default)
    {
        var bytes = await GetPageBytesAsync(index, ct).ConfigureAwait(false);
        return bytes is null ? null : ComicSourceHelpers.DecodeBitmap(bytes);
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
        _book.Dispose();
    }
}
