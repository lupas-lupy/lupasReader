using System.Diagnostics;
using LupasReader.Models;
using SkiaSharp;

namespace LupasReader.Services.Sources;

public static class ComicSourceHelpers
{
    /// <summary>
    /// Techo de bytes descomprimidos por entrada de página (protección SEC-01
    /// contra bombas de descompresión: el copy real se acota, sin confiar en el
    /// tamaño declarado de la entrada).
    /// </summary>
    public const int MaxPageBytes = 256 * 1024 * 1024;

    /// <summary>SEC-02: límites de decodificación contra image-bombs (un PNG
    /// pequeño puede declarar dimensiones enormes). Validar antes de asignar
    /// memoria: W×H×4 bytes en Bgra8888.</summary>
    public const int MaxImageDimension = 20000;
    public const long MaxDecodedPixels = 100_000_000;

    /// <summary>Tope de archivo al importar portadas custom (SEC-02).</summary>
    public const int MaxCoverImportBytes = 50 * 1024 * 1024;

    public static bool IsWithinPixelLimits(int width, int height)
        => width > 0 && height > 0
           && width <= MaxImageDimension && height <= MaxImageDimension
           && (long)width * height <= MaxDecodedPixels;

    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".webp", ".gif"
    };

    public static readonly HashSet<string> SupportedArchiveExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".cbz", ".zip", ".cbr", ".rar", ".cb7", ".7z", ".cbt", ".tar", ".pdf",
        ".epub", ".fb2", ".md", ".markdown", ".txt"
    };

    private static readonly HashSet<string> EbookExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".epub", ".fb2", ".md", ".markdown", ".txt"
    };

    public static bool IsImageFile(string path)
    {
        var ext = Path.GetExtension(path);
        return !string.IsNullOrEmpty(ext) && ImageExtensions.Contains(ext);
    }

    public static bool IsMacOsMetadataPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        var norm = path.Replace('\\', '/');
        var segments = norm.Split('/', StringSplitOptions.RemoveEmptyEntries);
        foreach (var seg in segments)
        {
            if (string.Equals(seg, "__MACOSX", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        var fileName = segments.Length > 0 ? segments[^1] : "";
        return fileName.StartsWith("._", StringComparison.Ordinal);
    }

    public static bool IsValidImageBytes(byte[]? bytes)
    {
        if (bytes is null || bytes.Length == 0) return false;
        try
        {
            using var ms = new MemoryStream(bytes, writable: false);
            using var codec = SKCodec.Create(ms);
            return codec is not null && codec.Info.Width > 0 && codec.Info.Height > 0;
        }
        catch (Exception ex)
        {
            Trace.TraceWarning($"[ComicSourceHelpers] Error validando bytes de imagen: {ex.Message}");
            return false;
        }
    }

    public static bool IsSupportedComicFile(string path)
    {
        var ext = Path.GetExtension(path);
        return !string.IsNullOrEmpty(ext) && SupportedArchiveExtensions.Contains(ext);
    }

    public static bool IsEbookFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        if (path.EndsWith(".fb2.zip", StringComparison.OrdinalIgnoreCase))
            return true;
        var ext = Path.GetExtension(path);
        return !string.IsNullOrEmpty(ext) && EbookExtensions.Contains(ext);
    }

    public static string? FindSiblingComic(string currentPath, int delta)
    {
        if (string.IsNullOrWhiteSpace(currentPath) || delta == 0) return null;
        try
        {
            string normalized = currentPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string? parentDir = Path.GetDirectoryName(normalized);
            if (string.IsNullOrEmpty(parentDir) || !Directory.Exists(parentDir)) return null;

            var siblings = Directory.EnumerateFiles(parentDir)
                .Where(IsSupportedComicFile)
                .OrderBy(p => Path.GetFileName(p) ?? p, NaturalSortComparer.Instance)
                .ToList();

            int idx = siblings.FindIndex(p => string.Equals(p, normalized, StringComparison.OrdinalIgnoreCase));
            if (idx < 0) return null;

            int nextIdx = idx + (delta > 0 ? 1 : -1);
            return nextIdx >= 0 && nextIdx < siblings.Count ? siblings[nextIdx] : null;
        }
        catch (Exception ex)
        {
            Trace.TraceWarning($"[ComicSourceHelpers] Error buscando cómic hermano para '{currentPath}': {ex.Message}");
            return null;
        }
    }

    public static string NormalizeRelativePath(string rawPath)
    {
        return rawPath.Replace('\\', '/').TrimStart('/');
    }

    public static string GetFolder(string normalizedRelativePath)
    {
        var idx = normalizedRelativePath.LastIndexOf('/');
        return idx <= 0 ? "" : normalizedRelativePath[..idx];
    }

    public static string GetFileName(string normalizedRelativePath)
    {
        var idx = normalizedRelativePath.LastIndexOf('/');
        return idx < 0 ? normalizedRelativePath : normalizedRelativePath[(idx + 1)..];
    }

    public static IReadOnlyList<ChapterInfo> BuildChapters(IReadOnlyList<ComicPage> pages)
    {
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        var result = new List<ChapterInfo>();

        for (int i = 0; i < pages.Count; i++)
        {
            var folder = pages[i].Folder;
            if (!seen.ContainsKey(folder))
            {
                seen[folder] = i;
                result.Add(new ChapterInfo(folder, i, string.IsNullOrEmpty(folder)));
            }
        }

        return result;
    }

    /// <summary>
    /// Copia un stream a memoria con techo de bytes en el copy real (no en el
    /// tamaño declarado, que es spoofeable). Lanza InvalidDataException si se
    /// supera <paramref name="maxBytes"/>.
    /// </summary>
    public static byte[] ReadBounded(Stream src, int maxBytes)
    {
        // SEC-07: usar los bytes RESTANTES (no src.Length, spoofeable) y preasignar
        // de forma moderada; el techo real se aplica en el copy.
        long remaining = src.CanSeek ? Math.Max(0, src.Length - src.Position) : 0;
        int initCap = (int)Math.Clamp(remaining, 0, 4 * 1024 * 1024);
        if (initCap == 0) initCap = 65536;
        using var ms = new MemoryStream(initCap);
        var buffer = new byte[81920];
        long total = 0;
        int read;
        while ((read = src.Read(buffer, 0, buffer.Length)) > 0)
        {
            total += read;
            if (total > maxBytes)
                throw new InvalidDataException($"Entry exceeds maximum allowed size ({maxBytes} bytes). Decompression limit reached; the file may be malicious.");
            ms.Write(buffer, 0, read);
        }
        return ms.ToArray();
    }

    public static async Task<byte[]> ReadBoundedAsync(Stream src, int maxBytes, CancellationToken ct)
    {
        // SEC-07: bytes restantes + preasignación moderada (ver ReadBounded).
        long remaining = src.CanSeek ? Math.Max(0, src.Length - src.Position) : 0;
        int initCap = (int)Math.Clamp(remaining, 0, 4 * 1024 * 1024);
        if (initCap == 0) initCap = 65536;
        using var ms = new MemoryStream(initCap);
        var buffer = new byte[81920];
        long total = 0;
        int read;
        while ((read = await src.ReadAsync(buffer.AsMemory(), ct).ConfigureAwait(false)) > 0)
        {
            ct.ThrowIfCancellationRequested();
            total += read;
            if (total > maxBytes)
                throw new InvalidDataException($"Entry exceeds maximum allowed size ({maxBytes} bytes). Decompression limit reached; the file may be malicious.");
            ms.Write(buffer, 0, read);
        }
        return ms.ToArray();
    }

    public static SKBitmap? DecodeBitmap(byte[] bytes)
    {
        if (bytes.Length == 0) return null;
        try
        {
            // SEC-02: validar dimensiones (solo header) antes de materializar píxeles.
            var bounds = SKBitmap.DecodeBounds(bytes);
            if (!IsWithinPixelLimits(bounds.Width, bounds.Height))
            {
                Trace.TraceWarning($"[ComicSourceHelpers] Imagen demasiado grande ({bounds.Width}×{bounds.Height}); decodificación rechazada.");
                return null;
            }
            return SKBitmap.Decode(bytes);
        }
        catch (Exception ex)
        {
            Trace.TraceWarning($"[ComicSourceHelpers] Error decodificando imagen: {ex.Message}");
            return null;
        }
    }

    public static ImageMetadataInfo? IdentifyImage(byte[] bytes)
    {
        if (bytes.Length == 0) return null;
        try
        {
            using var ms = new MemoryStream(bytes, writable: false);
            using var codec = SKCodec.Create(ms);
            if (codec is null) return null;
            var info = codec.Info;
            return new ImageMetadataInfo(
                info.Width,
                info.Height,
                info.BytesPerPixel * 8,
                codec.EncodedFormat.ToString().ToUpperInvariant());
        }
        catch (Exception ex)
        {
            Trace.TraceWarning($"[ComicSourceHelpers] Error identificando imagen: {ex.Message}");
            return null;
        }
    }
}
