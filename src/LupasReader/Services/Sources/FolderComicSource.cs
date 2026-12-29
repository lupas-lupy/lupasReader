using System.Diagnostics;
using LupasReader.Models;
using SkiaSharp;

namespace LupasReader.Services.Sources;

/// <summary>
/// Lectura bajo demanda de una carpeta de imágenes sueltas (y ComicInfo.xml opcional).
/// </summary>
public sealed class FolderComicSource : IComicSource
{
    public string FilePath { get; }
    private readonly byte[]? _comicInfoBytes;
    public IReadOnlyList<ComicPage> Pages { get; }
    public IReadOnlyList<ChapterInfo> Chapters { get; }
    public ComicMetadata? Metadata { get; }
    public bool IsSolidStream => false;
    public string? ComicInfoRelativePath => _comicInfoBytes is not null ? "ComicInfo.xml" : null;
    public byte[]? GetComicInfoXmlBytes() => _comicInfoBytes;

    internal static string NormalizeFolderPath(string folderPath)
    {
        string full = Path.GetFullPath(folderPath);
        string? root = Path.GetPathRoot(full);
        return string.Equals(full, root, StringComparison.Ordinal)
            ? full
            : full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    public FolderComicSource(string folderPath)
    {
        FilePath = NormalizeFolderPath(folderPath);

        var comicInfoPath = Directory.EnumerateFiles(
                FilePath,
                "*",
                new EnumerationOptions { RecurseSubdirectories = false, IgnoreInaccessible = true })
            .FirstOrDefault(f => string.Equals(Path.GetFileName(f), "ComicInfo.xml", StringComparison.OrdinalIgnoreCase));
        if (comicInfoPath is not null)
        {
            try
            {
                // SEC-08: lectura acotada a ComicInfoParser.MaxXmlBytes (1 MB); un XML
                // gigante degrada a "sin metadatos" en vez de agotar la RAM.
                using var fs = new FileStream(comicInfoPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                _comicInfoBytes = ComicSourceHelpers.ReadBounded(fs, ComicInfoParser.MaxXmlBytes);
                Metadata = ComicInfoParser.Parse(_comicInfoBytes);
            }
            catch (Exception ex)
            {
                Trace.TraceWarning($"[FolderComicSource] Error leyendo ComicInfo.xml en '{comicInfoPath}': {ex.Message}");
            }
        }

        var enumOpts = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true
        };
        var rawFiles = Directory.EnumerateFiles(FilePath, "*.*", enumOpts)
            .Where(ComicSourceHelpers.IsImageFile)
            .Select(full => (Full: full, Rel: ComicSourceHelpers.NormalizeRelativePath(Path.GetRelativePath(FilePath, full))))
            .Where(x => !ComicSourceHelpers.IsMacOsMetadataPath(x.Rel))
            .OrderBy(x => x.Rel, NaturalSortComparer.Instance)
            .ToList();

        var pages = new List<ComicPage>(rawFiles.Count);
        for (int i = 0; i < rawFiles.Count; i++)
        {
            var (full, rel) = rawFiles[i];
            pages.Add(new ComicPage(
                i,
                ComicSourceHelpers.GetFileName(rel),
                rel,
                ComicSourceHelpers.GetFolder(rel),
                full));
        }

        Pages = pages;
        Chapters = ComicSourceHelpers.BuildChapters(pages);
    }

    public async Task<byte[]?> GetPageBytesAsync(int index, CancellationToken ct = default)
    {
        if (index < 0 || index >= Pages.Count) return null;
        var fullPath = Pages[index].EntryKey;
        if (!File.Exists(fullPath)) return null;
        // SEC-08: lectura acotada a MaxPageBytes (256 MB); FileShare.ReadWrite|Delete
        // replica el comportamiento de las demás fuentes (no bloquea borrado/movido).
        await using var fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return await ComicSourceHelpers.ReadBoundedAsync(fs, ComicSourceHelpers.MaxPageBytes, ct).ConfigureAwait(false);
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
    }
}
