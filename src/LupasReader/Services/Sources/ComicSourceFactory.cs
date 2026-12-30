using System.Diagnostics;

namespace LupasReader.Services.Sources;

public static class ComicSourceFactory
{
    public static IComicSource Open(string filePath)
    {
        if (Directory.Exists(filePath))
            return new FolderComicSource(filePath);

        var ext = Path.GetExtension(filePath).ToLowerInvariant();
        if (ext == ".epub")
            return OpenEpubAsComic(filePath);

        string? detected = DetectArchiveFormat(filePath);
        if (detected is not null)
        {
            return detected switch
            {
                "zip" => new ZipComicSource(filePath),
                "rar" => new RarComicSource(filePath),
                "7z"  => new SevenZipComicSource(filePath),
                "tar" => new TarComicSource(filePath),
                "pdf" when OperatingSystem.IsWindows() || OperatingSystem.IsLinux() || OperatingSystem.IsMacOS() => new PdfComicSource(filePath),
                "pdf" => throw new PlatformNotSupportedException("PDF rendering is only supported on Windows, Linux, and macOS."),
                _ => throw new NotSupportedException($"Formato no soportado: {detected}")
            };
        }

        return ext switch
        {
            ".cbz" or ".zip" => new ZipComicSource(filePath),
            ".cbr" or ".rar" => new RarComicSource(filePath),
            ".cb7" or ".7z"  => new SevenZipComicSource(filePath),
            ".cbt" or ".tar" => new TarComicSource(filePath),
            ".pdf" when OperatingSystem.IsWindows() || OperatingSystem.IsLinux() || OperatingSystem.IsMacOS() => new PdfComicSource(filePath),
            ".pdf" => throw new PlatformNotSupportedException("PDF rendering is only supported on Windows, Linux, and macOS."),
            _ => throw new NotSupportedException($"Formato no soportado: {ext}")
        };
    }

    /// <summary>
    /// Detecta el formato real de un archivo por su cabecera (magic bytes),
    /// permitiendo abrir archivos cuya extensión sea incorrecta (p. ej. un ZIP renombrado a .cbr).
    /// </summary>
    public static string? DetectArchiveFormat(string filePath)
    {
        try
        {
            Span<byte> header = stackalloc byte[512];
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            int read = fs.ReadAtLeast(header, header.Length, throwOnEndOfStream: false);
            if (read < 4) return null;

            // ZIP: PK\x03\x04, PK\x05\x06, PK\x07\x08
            if (header[0] == 0x50 && header[1] == 0x4B &&
                ((header[2] == 0x03 && header[3] == 0x04) ||
                 (header[2] == 0x05 && header[3] == 0x06) ||
                 (header[2] == 0x07 && header[3] == 0x08)))
                return "zip";

            // RAR (v4 y v5): Rar!\x1A\x07
            if (read >= 6 &&
                header[0] == 0x52 && header[1] == 0x61 && header[2] == 0x72 &&
                header[3] == 0x21 && header[4] == 0x1A && header[5] == 0x07)
                return "rar";

            // 7z: 37 7A BC AF 27 1C
            if (read >= 6 &&
                header[0] == 0x37 && header[1] == 0x7A && header[2] == 0xBC &&
                header[3] == 0xAF && header[4] == 0x27 && header[5] == 0x1C)
                return "7z";

            // PDF: %PDF-
            if (read >= 5 &&
                header[0] == 0x25 && header[1] == 0x50 && header[2] == 0x44 &&
                header[3] == 0x46 && header[4] == 0x2D)
                return "pdf";

            // TAR (POSIX ustar en offset 257)
            if (read >= 262 &&
                header[257] == 0x75 && header[258] == 0x73 && header[259] == 0x74 &&
                header[260] == 0x61 && header[261] == 0x72)
                return "tar";

            // TAR (legacy GNU/v7 validando checksum octal en cabecera de 512 bytes)
            if (read >= 512 && HasValidLegacyTarHeader(header))
                return "tar";

            var ext = Path.GetExtension(filePath);
            if (ext.Equals(".tar", StringComparison.OrdinalIgnoreCase) ||
                ext.Equals(".cbt", StringComparison.OrdinalIgnoreCase))
                return "tar";

            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            Trace.TraceWarning($"[ComicSourceFactory] No se pudo detectar la cabecera de '{filePath}': {ex.Message}");
            return null;
        }
    }

    internal static bool HasValidLegacyTarHeader(ReadOnlySpan<byte> header)
    {
        if (header.Length < 512 || header[0] == 0)
            return false;

        int i = 148;
        while (i < 156 && header[i] == (byte)' ')
            i++;

        bool hasDigit = false;
        long parsedChecksum = 0;
        for (; i < 156; i++)
        {
            byte b = header[i];
            if (b == 0 || b == (byte)' ')
                break;
            if (b < (byte)'0' || b > (byte)'7')
                return false;
            hasDigit = true;
            parsedChecksum = (parsedChecksum << 3) + (b - (byte)'0');
        }

        if (!hasDigit)
            return false;

        long unsignedSum = 0;
        long signedSum = 0;
        for (int idx = 0; idx < 512; idx++)
        {
            byte b = idx is >= 148 and < 156 ? (byte)' ' : header[idx];
            unsignedSum += b;
            signedSum += (sbyte)b;
        }

        return parsedChecksum == unsignedSum || parsedChecksum == signedSum;
    }

    private static EpubComicSource OpenEpubAsComic(string filePath)
    {
        var book = Epub.EpubBook.Open(filePath);
        if (!book.IsComicLike)
        {
            book.Dispose();
            throw new NotSupportedException("El archivo EPUB contiene texto y debe abrirse en el lector de libros.");
        }
        return new EpubComicSource(book);
    }
}
